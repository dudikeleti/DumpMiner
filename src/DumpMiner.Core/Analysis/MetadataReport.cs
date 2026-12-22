// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Collections.Immutable;
using System.Globalization;
using System.Reflection;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using System.Text.Json.Serialization;
using DumpMiner.Dumps;
using DumpMiner.Modules;
using DumpMiner.Serialization;
using ICSharpCode.Decompiler;
using ICSharpCode.Decompiler.CSharp.OutputVisitor;
using ICSharpCode.Decompiler.Metadata;
using ICSharpCode.Decompiler.Output;
using ICSharpCode.Decompiler.TypeSystem;
using Microsoft.Diagnostics.Runtime;

namespace DumpMiner.Analysis;

/// <summary>
/// The metadata of a module of a dump, or of one of its types: what the module defines and references, and each type's
/// members with their tokens, declarations and attributes, read from the module's image as the dump holds it, or from
/// the same build of its file.
/// </summary>
public sealed record MetadataReport
{
    /// <summary>Version of the JSON format, shared by every JSON document DumpMiner writes.</summary>
    public required string SchemaVersion { get; init; }

    /// <summary>The DumpMiner build that read the metadata.</summary>
    public required ToolInfo Tool { get; init; }

    /// <summary>The dump.</summary>
    public required DumpSummary Dump { get; init; }

    /// <summary>Complete, partial when another runtime in the dump could not be opened, or failed when none could.</summary>
    public required AnalysisStatus Status { get; init; }

    /// <summary>Why the metadata was not read, such as <c>image-not-found</c>; null when it was.</summary>
    public required OutcomeReason? ReasonCode { get; init; }

    /// <summary>The target asked for.</summary>
    public required string Target { get; init; }

    /// <summary>What the target was found to be, a module or a type; null when the dump's runtime could not be read.</summary>
    public required CodeItem? Item { get; init; }

    /// <summary>Where the module's image came from; null when it was not found.</summary>
    public required ModuleFileSource? Source { get; init; }

    /// <summary>The module; null when its image was not found.</summary>
    public required ModuleMetadata? Module { get; init; }

    /// <summary>The assemblies the module references; null for a type.</summary>
    public required IReadOnlyList<MetadataAssemblyReference>? References { get; init; }

    /// <summary>The module's types the request asked for, in metadata order; null for a type.</summary>
    public required MetadataTypeList? Types { get; init; }

    /// <summary>The type with the members the request asked for; null for a module.</summary>
    public required MetadataType? Type { get; init; }

    /// <summary>String constants and string arguments of attributes replaced by <c>"&lt;withheld&gt;"</c>; 0 when they are shown.</summary>
    public required int WithheldStrings { get; init; }

    /// <summary>What the metadata may lack and why, such as referenced assemblies that neither the dump nor this machine holds.</summary>
    public required IReadOnlyList<string> Notes { get; init; }

    /// <summary>The types a module lists by default.</summary>
    public const int DefaultTop = 100;

    /// <summary>Reads the metadata of <paramref name="target"/> in an open dump.</summary>
    /// <param name="session">The open dump; it stays open.</param>
    /// <param name="target">A module's file name, or a type as <see cref="DecompileReport.Read"/> takes it.</param>
    /// <param name="options">Which types of a module, or members of a type, to list, and whether to withhold strings.</param>
    /// <param name="cancellationToken">Stops the reading between types.</param>
    /// <exception cref="UnknownTypeException">No module of the dump has that name, or defines a type of that name.</exception>
    /// <exception cref="ArgumentException">The target is a method, malformed or ambiguous, or an option is negative.</exception>
    public static MetadataReport Read(DumpSession session, string target, MetadataOptions? options = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(session);
        ArgumentException.ThrowIfNullOrWhiteSpace(target);
        options ??= new MetadataOptions();
        if (options.Skip < 0 || options.Top < 0 || options.MemberSkip < 0 || options.MemberTop < 0)
        {
            throw new ArgumentException("skip and top must be 0 or more.", nameof(options));
        }

        if (target.TrimStart().StartsWith("0x", StringComparison.OrdinalIgnoreCase))
        {
            throw new ArgumentException($"{target} is an address: give a module or a type, or read the method at an address with the method command.", nameof(target));
        }

        DumpSummary dump = session.Summary with { SymbolNotes = session.SymbolNotes };
        var report = new MetadataReport
        {
            SchemaVersion = AnalysisReport.CurrentSchemaVersion,
            Tool = ToolInfo.Current,
            Dump = dump,
            Status = AnalysisStatus.Failed,
            ReasonCode = OutcomeReason.NoRuntime,
            Target = target,
            Item = null,
            Source = null,
            Module = null,
            References = null,
            Types = null,
            Type = null,
            WithheldStrings = 0,
            Notes = [],
        };
        if (session.Runtime is not { } runtime)
        {
            return report;
        }

        CodeTarget found = CodeTarget.Find(session, runtime, target);
        if (found.Item.Kind == CodeItemKind.Method)
        {
            throw new ArgumentException($"{target} is a method: give its type, or read the method with the method command.", nameof(target));
        }

        (PEFile? file, ModuleFileSource? source, string? note) = DumpAssemblies.Open(session, found.Module);
        if (file is null)
        {
            return report with { ReasonCode = OutcomeReason.ImageNotFound, Item = found.Item, Notes = [note!] };
        }

        using (file)
        {
            ModuleFile? moduleFile = new ModuleSources(session, found.Module).File();
            string? otherSystem = source is ModuleFileSource.Dump ? null : moduleFile?.OtherSystem;
            var references = new DumpAssemblies(session, runtime, moduleFile, referenceFolder: null);
            var typeSystem = new DecompilerTypeSystem(file, references, new DecompilerSettings { ThrowOnAssemblyResolveErrors = false });
            var reader = new Reader(runtime, found.Module, file.Metadata, typeSystem.MainModule, hasRvas: otherSystem is null, options.WithholdStrings, cancellationToken);
            report = report with
            {
                Status = RetainedAnalysis.StatusOf(dump, measured: true),
                ReasonCode = null,
                Item = found.Item,
                Source = source,
                Module = reader.Module(),
            };
            report = found.Item.Kind == CodeItemKind.Module
                ? report with { References = reader.References(), Types = reader.Types(options) }
                : report with { Type = reader.Type((TypeDefinitionHandle)found.Handle!.Value, options.MemberSkip, options.MemberTop) };
            string[] elsewhere = otherSystem is null ? [] : [$"The metadata was read from the module's build for {otherSystem}, which is the same but for where the methods are in the file, so their RVAs are left out."];
            return report with { WithheldStrings = reader.Withheld, Notes = [.. elsewhere, .. references.Notes()] };
        }
    }

    // Reads one module's metadata, through the decompiler's type system so that signatures and attribute values resolve.
    private sealed class Reader(ClrRuntime runtime, ClrModule module, MetadataReader metadata, ICSharpCode.Decompiler.TypeSystem.MetadataModule typeSystem, bool hasRvas, bool withhold, CancellationToken cancellationToken)
    {
        private static readonly CSharpAmbience Declarations = new() { ConversionFlags = ConversionFlags.StandardConversionFlags & ~ConversionFlags.ShowBody };
        private Dictionary<int, ulong>? _methodTables;

        public int Withheld { get; private set; }

        public ModuleMetadata Module()
        {
            ModuleDefinition definition = metadata.GetModuleDefinition();
            AssemblyName? assembly = metadata.IsAssembly ? metadata.GetAssemblyDefinition().GetAssemblyName() : null;
            return new ModuleMetadata
            {
                Name = CodeTarget.FileName(module),
                AssemblyName = assembly?.FullName,
                Version = assembly?.Version?.ToString(),
                Mvid = metadata.GetGuid(definition.Mvid).ToString(),
                ImageBase = Hex.Address(module.ImageBase),
                Attributes = assembly is null ? [] : Attributes(typeSystem.GetAssemblyAttributes()),
            };
        }

        public List<MetadataAssemblyReference> References()
        {
            HashSet<string> loaded = new(runtime.EnumerateModules().Select(DumpAssemblies.NameOf).OfType<string>(), StringComparer.OrdinalIgnoreCase);
            return [.. metadata.AssemblyReferences.Select(handle =>
            {
                AssemblyName name = metadata.GetAssemblyReference(handle).GetAssemblyName();
                return new MetadataAssemblyReference(
                    ILNames.Token(MetadataTokens.GetToken(handle)),
                    name.Name ?? string.Empty,
                    name.Version?.ToString(),
                    string.IsNullOrEmpty(name.CultureName) ? null : name.CultureName,
                    name.GetPublicKeyToken() is { Length: > 0 } token ? Convert.ToHexStringLower(token) : null,
                    name.Name is { } simple && loaded.Contains(simple));
            })];
        }

        public MetadataTypeList Types(MetadataOptions options)
        {
            List<MetadataTypeEntry> items = [];
            int total = 0;
            foreach (TypeDefinitionHandle handle in metadata.TypeDefinitions)
            {
                cancellationToken.ThrowIfCancellationRequested();
                string name = CodeTarget.FullName(metadata, handle);
                if (options.Name is { Length: > 0 } filter && !name.Contains(filter, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                total++;
                if (total <= options.Skip || (options.Top > 0 && items.Count >= options.Top))
                {
                    continue;
                }

                TypeDefinition definition = metadata.GetTypeDefinition(handle);
                ITypeDefinition? type = typeSystem.GetDefinition(handle);
                items.Add(new MetadataTypeEntry
                {
                    Token = ILNames.Token(MetadataTokens.GetToken(handle)),
                    Name = name,
                    Kind = KindOf(type),
                    Declaration = type is null ? name : Declarations.ConvertSymbol(type),
                    BaseType = BaseTypeOf(type),
                    MethodTable = MethodTableOf(handle),
                    Fields = definition.GetFields().Count,
                    Methods = definition.GetMethods().Count,
                    Properties = definition.GetProperties().Count,
                    Events = definition.GetEvents().Count,
                    NestedTypes = definition.GetNestedTypes().Length,
                });
            }

            ListPage page = ListPage.Of(total, options.Skip, options.Top);
            return new MetadataTypeList(page.Total, page.Skip, page.Truncated, items);
        }

        // The members from skip on, at most top of them (0 for all), in the order fields, methods, properties, events
        // and nested types; only those listed are read.
        public MetadataType Type(TypeDefinitionHandle handle, int skip, int top)
        {
            TypeDefinition definition = metadata.GetTypeDefinition(handle);
            ITypeDefinition? type = typeSystem.GetDefinition(handle);
            string name = CodeTarget.FullName(metadata, handle);
            ClrType? loaded = MethodTableOf(handle) is { } methodTable ? runtime.GetTypeByMethodTable(Address(methodTable)) : null;
            TypeLayout layout = definition.GetLayout();
            FieldDefinitionHandle[] fields = [.. definition.GetFields()];
            MethodDefinitionHandle[] methods = [.. definition.GetMethods()];
            PropertyDefinitionHandle[] properties = [.. definition.GetProperties()];
            EventDefinitionHandle[] events = [.. definition.GetEvents()];
            ImmutableArray<TypeDefinitionHandle> nested = definition.GetNestedTypes();
            ListPage members = ListPage.Of(fields.Length + methods.Length + properties.Length + events.Length + nested.Length, skip, top);
            var page = new MemberPage(members);
            return new MetadataType
            {
                Token = ILNames.Token(MetadataTokens.GetToken(handle)),
                Name = name,
                Kind = KindOf(type),
                Declaration = type is null ? name : Declarations.ConvertSymbol(type),
                BaseType = BaseTypeOf(type),
                Interfaces = type is null ? [] : [.. type.DirectBaseTypes.Where(static t => t.Kind == TypeKind.Interface).Select(static t => t.ReflectionName)],
                Attributes = type is null ? [] : Attributes(type.GetAttributes()),
                Layout = new MetadataLayout(
                    (definition.Attributes & TypeAttributes.LayoutMask) switch
                    {
                        TypeAttributes.SequentialLayout => MetadataLayoutKind.Sequential,
                        TypeAttributes.ExplicitLayout => MetadataLayoutKind.Explicit,
                        _ => MetadataLayoutKind.Auto,
                    },
                    layout.PackingSize,
                    layout.Size),
                MethodTable = MethodTableOf(handle),
                Members = new MetadataMembers(
                    members.Total,
                    members.Skip,
                    members.Truncated,
                    [.. page.Take(fields).Select(Field)],
                    [.. page.Take(methods).Select(h => Method(h, loaded))],
                    [.. page.Take(properties).Select(Property)],
                    [.. page.Take(events).Select(Event)],
                    [.. page.Take(nested).Select(n => new MetadataNestedType(ILNames.Token(MetadataTokens.GetToken(n)), CodeTarget.FullName(metadata, n)))]),
            };
        }

        // One page of a type's members, taken from each kind of member in turn: the members it has still to skip and the
        // room it has left carry over from one kind to the next.
        private sealed class MemberPage(ListPage page)
        {
            private int _start = page.Skip;
            private int _left = page.Count;

            public T[] Take<T>(IReadOnlyList<T> members)
            {
                T[] taken = [.. members.Skip(_start).Take(_left)];
                _start = Math.Max(0, _start - members.Count);
                _left -= taken.Length;
                return taken;
            }
        }

        private MetadataField Field(FieldDefinitionHandle handle)
        {
            FieldDefinition definition = metadata.GetFieldDefinition(handle);
            IField? field = typeSystem.GetDefinition(handle);
            int offset = definition.GetOffset();
            return new MetadataField
            {
                Token = ILNames.Token(MetadataTokens.GetToken(handle)),
                Name = metadata.GetString(definition.Name),
                Declaration = field is null ? metadata.GetString(definition.Name) : Declarations.ConvertSymbol(field),
                Constant = field is { IsConst: true } ? Literal(field.GetConstantValue()) : null,
                Offset = offset >= 0 ? offset : null,
                Attributes = field is null ? [] : Attributes(field.GetAttributes()),
            };
        }

        private MetadataMethod Method(MethodDefinitionHandle handle, ClrType? loaded)
        {
            MethodDefinition definition = metadata.GetMethodDefinition(handle);
            IMethod? method = typeSystem.GetDefinition(handle);
            int token = MetadataTokens.GetToken(handle);
            ClrMethod? runtimeMethod = loaded?.DefinedMethod(token);
            return new MetadataMethod
            {
                Token = ILNames.Token(token),
                Name = metadata.GetString(definition.Name),
                Declaration = method switch
                {
                    null => metadata.GetString(definition.Name),
                    { IsAccessor: true, AccessorOwner: { } owner } => $"{Declarations.ConvertSymbol(owner)} {{ {AccessorKeyword(method.AccessorKind)}; }}",
                    _ => Declarations.ConvertSymbol(method),
                },
                Rva = !hasRvas || definition.RelativeVirtualAddress == 0 ? null : Hex.Address((ulong)definition.RelativeVirtualAddress),
                Attributes = method is null ? [] : Attributes(method.GetAttributes()),
                MethodDesc = runtimeMethod is { MethodDesc: not 0 } ? Hex.Address(runtimeMethod.MethodDesc) : null,
                Compiled = runtimeMethod is null ? null : runtimeMethod.CompilationType != MethodCompilationType.None,
            };
        }

        private MetadataProperty Property(PropertyDefinitionHandle handle)
        {
            PropertyDefinition definition = metadata.GetPropertyDefinition(handle);
            IProperty? property = typeSystem.GetDefinition(handle);
            PropertyAccessors accessors = definition.GetAccessors();
            return new MetadataProperty
            {
                Token = ILNames.Token(MetadataTokens.GetToken(handle)),
                Name = metadata.GetString(definition.Name),
                Declaration = property is null ? metadata.GetString(definition.Name) : Declarations.ConvertSymbol(property),
                Getter = TokenOf(accessors.Getter),
                Setter = TokenOf(accessors.Setter),
                Attributes = property is null ? [] : Attributes(property.GetAttributes()),
            };
        }

        private MetadataEvent Event(EventDefinitionHandle handle)
        {
            EventDefinition definition = metadata.GetEventDefinition(handle);
            IEvent? @event = typeSystem.GetDefinition(handle);
            EventAccessors accessors = definition.GetAccessors();
            return new MetadataEvent
            {
                Token = ILNames.Token(MetadataTokens.GetToken(handle)),
                Name = metadata.GetString(definition.Name),
                Declaration = @event is null ? metadata.GetString(definition.Name) : Declarations.ConvertSymbol(@event),
                Adder = TokenOf(accessors.Adder),
                Remover = TokenOf(accessors.Remover),
                Attributes = @event is null ? [] : Attributes(@event.GetAttributes()),
            };
        }

        private List<AttributeUse> Attributes(IEnumerable<IAttribute> attributes) =>
            [.. attributes.Select(a => new AttributeUse(
                a.AttributeType.ReflectionName,
                string.Join(", ", a.FixedArguments.Select(Argument).Concat(a.NamedArguments.Select(n => $"{n.Name} = {Argument(new CustomAttributeTypedArgument<IType>(n.Type, n.Value))}")))))];

        private string Argument(CustomAttributeTypedArgument<IType> argument) => argument.Value switch
        {
            null => "null",
            IType type => $"typeof({type.ReflectionName})",
            ImmutableArray<CustomAttributeTypedArgument<IType>> elements => $"new[] {{ {string.Join(", ", elements.Select(Argument))} }}",
            var value when argument.Type.Kind == TypeKind.Enum => EnumMember(argument.Type, value),
            var value => Literal(value) ?? "null",
        };

        private static string EnumMember(IType type, object value) =>
            type.GetDefinition()?.Fields.FirstOrDefault(f => f.IsConst && Equals(f.GetConstantValue(), value)) is { } member
                ? $"{type.Name}.{member.Name}"
                : string.Create(CultureInfo.InvariantCulture, $"({type.Name}){value}");

        private string? Literal(object? value)
        {
            if (value is string && withhold)
            {
                Withheld++;
                return $"\"{DecompileReport.WithheldString}\"";
            }

            return value is null ? null : TextWriterTokenWriter.PrintPrimitiveValue(value);
        }

        private string? MethodTableOf(TypeDefinitionHandle handle)
        {
            _methodTables ??= module.EnumerateTypeDefToMethodTableMap().GroupBy(static p => p.Token).ToDictionary(static g => g.Key, static g => g.First().MethodTable);
            return _methodTables.TryGetValue(MetadataTokens.GetToken(handle), out ulong methodTable) ? Hex.Address(methodTable) : null;
        }

        private static string AccessorKeyword(MethodSemanticsAttributes kind) => kind switch
        {
            MethodSemanticsAttributes.Getter => "get",
            MethodSemanticsAttributes.Setter => "set",
            MethodSemanticsAttributes.Adder => "add",
            MethodSemanticsAttributes.Remover => "remove",
            _ => "raise",
        };

        private static string? TokenOf(MethodDefinitionHandle handle) => handle.IsNil ? null : ILNames.Token(MetadataTokens.GetToken(handle));

        private static string? BaseTypeOf(ITypeDefinition? type) =>
            type?.DirectBaseTypes.FirstOrDefault(static t => t.Kind != TypeKind.Interface)?.ReflectionName;

        private static MetadataTypeKind KindOf(ITypeDefinition? type) => type?.Kind switch
        {
            TypeKind.Interface => MetadataTypeKind.Interface,
            TypeKind.Struct => MetadataTypeKind.Struct,
            TypeKind.Enum => MetadataTypeKind.Enum,
            TypeKind.Delegate => MetadataTypeKind.Delegate,
            _ => MetadataTypeKind.Class,
        };

        private static ulong Address(string hex) => ulong.Parse(hex.AsSpan(2), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture);
    }
}

/// <summary>Which types of a module, or members of a type, <see cref="MetadataReport.Read"/> lists, and what it withholds.</summary>
public sealed record MetadataOptions
{
    /// <summary>Only types whose full name contains this text, ignoring case; null for all.</summary>
    public string? Name { get; init; }

    /// <summary>Matching types to leave out before the first one listed.</summary>
    public int Skip { get; init; }

    /// <summary>Most types listed; 0 for all.</summary>
    public int Top { get; init; } = MetadataReport.DefaultTop;

    /// <summary>
    /// Members of a type to leave out before the first one listed, counted as one list of its fields, methods,
    /// properties, events and nested types, in that order.
    /// </summary>
    public int MemberSkip { get; init; }

    /// <summary>Most members of a type listed, from that list; 0 for all.</summary>
    public int MemberTop { get; init; }

    /// <summary>Whether to replace string constants and string arguments of attributes, which are the program's data, by a placeholder.</summary>
    public bool WithholdStrings { get; init; }
}

/// <summary>A module as its metadata describes it.</summary>
public sealed record ModuleMetadata
{
    /// <summary>The module's file name.</summary>
    public required string Name { get; init; }

    /// <summary>The assembly's display name, such as <c>App, Version=1.0.0.0, Culture=neutral, PublicKeyToken=null</c>; null for a module that is not an assembly's manifest module.</summary>
    public required string? AssemblyName { get; init; }

    /// <summary>The assembly's version; null for a module that is not an assembly's manifest module.</summary>
    public required string? Version { get; init; }

    /// <summary>The module version ID, which identifies this build of the module.</summary>
    public required string Mvid { get; init; }

    /// <summary>Where the runtime loaded the module.</summary>
    public required string ImageBase { get; init; }

    /// <summary>The assembly's custom attributes.</summary>
    public required IReadOnlyList<AttributeUse> Attributes { get; init; }
}

/// <summary>An assembly a module references.</summary>
/// <param name="Token">Its metadata token (<c>0x23…</c>).</param>
/// <param name="Name">Its simple name.</param>
/// <param name="Version">The version referenced.</param>
/// <param name="Culture">Its culture; null for neutral.</param>
/// <param name="PublicKeyToken">Its public key token in hexadecimal; null for none.</param>
/// <param name="Loaded">Whether the dumped process had loaded an assembly of that name.</param>
public sealed record MetadataAssemblyReference(string Token, string Name, string? Version, string? Culture, string? PublicKeyToken, bool Loaded);

/// <summary>Types of a module.</summary>
/// <param name="Total">How many types match the request, listed or not.</param>
/// <param name="Skip">How many of the matching types, in metadata order, come before the first one listed; at most <see cref="Total"/>.</param>
/// <param name="Truncated">
/// Whether matching types follow those listed: <see cref="Skip"/> and the number of <see cref="Items"/> add up to less
/// than <see cref="Total"/>.
/// </param>
/// <param name="Items">The types listed.</param>
public sealed record MetadataTypeList(int Total, int Skip, bool Truncated, IReadOnlyList<MetadataTypeEntry> Items);

/// <summary>A type of a module, with how many members of each kind it defines.</summary>
public sealed record MetadataTypeEntry
{
    /// <summary>Its metadata token (<c>0x02…</c>).</summary>
    public required string Token { get; init; }

    /// <summary>Its full name as reflection writes it.</summary>
    public required string Name { get; init; }

    /// <summary>What kind of type it is.</summary>
    public required MetadataTypeKind Kind { get; init; }

    /// <summary>Its declaration in C#, without its members.</summary>
    public required string Declaration { get; init; }

    /// <summary>Its base type's full name; null for an interface, <c>System.Object</c> itself and a type whose base type is unknown.</summary>
    public required string? BaseType { get; init; }

    /// <summary>The runtime's method table of the type; null when the runtime never loaded it.</summary>
    public required string? MethodTable { get; init; }

    /// <summary>Fields it defines.</summary>
    public required int Fields { get; init; }

    /// <summary>Methods it defines, accessors and constructors included.</summary>
    public required int Methods { get; init; }

    /// <summary>Properties it defines.</summary>
    public required int Properties { get; init; }

    /// <summary>Events it defines.</summary>
    public required int Events { get; init; }

    /// <summary>Types nested in it.</summary>
    public required int NestedTypes { get; init; }
}

/// <summary>A type with its members: all of them, or the page the request asked for.</summary>
public sealed record MetadataType
{
    /// <summary>Its metadata token (<c>0x02…</c>).</summary>
    public required string Token { get; init; }

    /// <summary>Its full name as reflection writes it.</summary>
    public required string Name { get; init; }

    /// <summary>What kind of type it is.</summary>
    public required MetadataTypeKind Kind { get; init; }

    /// <summary>Its declaration in C#, without its members.</summary>
    public required string Declaration { get; init; }

    /// <summary>Its base type's full name; null for an interface and <c>System.Object</c> itself.</summary>
    public required string? BaseType { get; init; }

    /// <summary>The interfaces it implements directly.</summary>
    public required IReadOnlyList<string> Interfaces { get; init; }

    /// <summary>Its custom attributes.</summary>
    public required IReadOnlyList<AttributeUse> Attributes { get; init; }

    /// <summary>How the runtime lays out its fields.</summary>
    public required MetadataLayout Layout { get; init; }

    /// <summary>The runtime's method table of the type; null when the runtime never loaded it.</summary>
    public required string? MethodTable { get; init; }

    /// <summary>Its members, as one list in metadata order: its fields, then its methods, properties, events and nested types.</summary>
    public required MetadataMembers Members { get; init; }
}

/// <summary>
/// A type's members, as one list in metadata order: its fields, then its methods, properties, events and nested types.
/// A page of them keeps each kind in its own list.
/// </summary>
/// <param name="Total">Number of members of every kind.</param>
/// <param name="Skip">Number of members before the first one listed; at most <see cref="Total"/>.</param>
/// <param name="Truncated">Whether members follow those listed.</param>
/// <param name="Fields">Its fields, those of the page.</param>
/// <param name="Methods">Its methods, accessors and constructors included, those of the page.</param>
/// <param name="Properties">Its properties, those of the page.</param>
/// <param name="Events">Its events, those of the page.</param>
/// <param name="NestedTypes">The types nested in it, those of the page.</param>
public sealed record MetadataMembers(
    int Total,
    int Skip,
    bool Truncated,
    IReadOnlyList<MetadataField> Fields,
    IReadOnlyList<MetadataMethod> Methods,
    IReadOnlyList<MetadataProperty> Properties,
    IReadOnlyList<MetadataEvent> Events,
    IReadOnlyList<MetadataNestedType> NestedTypes);

/// <summary>How a type's fields are laid out.</summary>
/// <param name="Kind">Automatic, sequential or explicit.</param>
/// <param name="Packing">The packing size the type gives; 0 for the default.</param>
/// <param name="Size">The size the type gives; 0 for the size its fields take.</param>
public sealed record MetadataLayout(MetadataLayoutKind Kind, int Packing, int Size);

/// <summary>A field.</summary>
public sealed record MetadataField
{
    /// <summary>Its metadata token (<c>0x04…</c>).</summary>
    public required string Token { get; init; }

    /// <summary>Its name.</summary>
    public required string Name { get; init; }

    /// <summary>Its declaration in C#.</summary>
    public required string Declaration { get; init; }

    /// <summary>Its value in C# when it is a constant; null otherwise.</summary>
    public required string? Constant { get; init; }

    /// <summary>Its offset in bytes in a type with explicit layout; null otherwise.</summary>
    public required int? Offset { get; init; }

    /// <summary>Its custom attributes.</summary>
    public required IReadOnlyList<AttributeUse> Attributes { get; init; }
}

/// <summary>A method.</summary>
public sealed record MetadataMethod
{
    /// <summary>Its metadata token (<c>0x06…</c>).</summary>
    public required string Token { get; init; }

    /// <summary>Its name.</summary>
    public required string Name { get; init; }

    /// <summary>Its declaration in C#.</summary>
    public required string Declaration { get; init; }

    /// <summary>Where its IL starts, relative to the image; null for a method with no IL, and when the notes say that the file read does not tell.</summary>
    public required string? Rva { get; init; }

    /// <summary>Its custom attributes.</summary>
    public required IReadOnlyList<AttributeUse> Attributes { get; init; }

    /// <summary>Its method descriptor, for <c>method</c> and <c>decompile</c>; null when the runtime never loaded its type.</summary>
    public required string? MethodDesc { get; init; }

    /// <summary>Whether the JIT compiler or ahead-of-time compilation gave it native code; null when the runtime never loaded its type.</summary>
    public required bool? Compiled { get; init; }
}

/// <summary>A property.</summary>
public sealed record MetadataProperty
{
    /// <summary>Its metadata token (<c>0x17…</c>).</summary>
    public required string Token { get; init; }

    /// <summary>Its name.</summary>
    public required string Name { get; init; }

    /// <summary>Its declaration in C#.</summary>
    public required string Declaration { get; init; }

    /// <summary>The metadata token of its getter; null for none.</summary>
    public required string? Getter { get; init; }

    /// <summary>The metadata token of its setter; null for none.</summary>
    public required string? Setter { get; init; }

    /// <summary>Its custom attributes.</summary>
    public required IReadOnlyList<AttributeUse> Attributes { get; init; }
}

/// <summary>An event.</summary>
public sealed record MetadataEvent
{
    /// <summary>Its metadata token (<c>0x14…</c>).</summary>
    public required string Token { get; init; }

    /// <summary>Its name.</summary>
    public required string Name { get; init; }

    /// <summary>Its declaration in C#.</summary>
    public required string Declaration { get; init; }

    /// <summary>The metadata token of its add method; null for none.</summary>
    public required string? Adder { get; init; }

    /// <summary>The metadata token of its remove method; null for none.</summary>
    public required string? Remover { get; init; }

    /// <summary>Its custom attributes.</summary>
    public required IReadOnlyList<AttributeUse> Attributes { get; init; }
}

/// <summary>A type nested in another.</summary>
/// <param name="Token">Its metadata token (<c>0x02…</c>).</param>
/// <param name="Name">Its full name as reflection writes it.</param>
public sealed record MetadataNestedType(string Token, string Name);

/// <summary>A custom attribute.</summary>
/// <param name="Type">The attribute's type, as reflection writes it.</param>
/// <param name="Arguments">Its arguments in C#, positional first, then <c>Name = value</c>; empty for none.</param>
public sealed record AttributeUse(string Type, string Arguments);

/// <summary>What kind of type a type is. New kinds may be added; treat an unknown one as opaque.</summary>
[JsonConverter(typeof(KebabCaseEnumConverter<MetadataTypeKind>))]
public enum MetadataTypeKind
{
    /// <summary>A value this version does not know, read from a document of a later version. Never written.</summary>
    Unknown = -1,

    /// <summary>A class.</summary>
    Class,

    /// <summary>A value type.</summary>
    Struct,

    /// <summary>An interface.</summary>
    Interface,

    /// <summary>An enum.</summary>
    Enum,

    /// <summary>A delegate.</summary>
    Delegate,
}

/// <summary>How the runtime lays out a type's fields.</summary>
[JsonConverter(typeof(KebabCaseEnumConverter<MetadataLayoutKind>))]
public enum MetadataLayoutKind
{
    /// <summary>The runtime chooses the order.</summary>
    Auto,

    /// <summary>In the order the fields are declared.</summary>
    Sequential,

    /// <summary>At the offset each field gives.</summary>
    Explicit,
}
