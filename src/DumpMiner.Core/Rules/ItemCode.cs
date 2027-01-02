// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Buffers.Binary;
using System.Collections.Immutable;
using System.Reflection;
using System.Reflection.Emit;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using DumpMiner.Analysis;
using DumpMiner.Code;
using DumpMiner.Dumps;
using Microsoft.Diagnostics.Runtime;

namespace DumpMiner.Rules;

/// <summary>What the program's code does with the items of a collection from which nothing takes any out.</summary>
/// <param name="AddedBy">The methods that add an item each time they run, by name.</param>
/// <param name="Unused">The methods that would take items out, but that no code calls, by name; empty when there are none.</param>
/// <param name="AddsWithin">Whether code also adds to what the collection holds, such as a list that is a value of a table.</param>
internal sealed record ItemUse(ImmutableArray<string> AddedBy, ImmutableArray<string> Unused, bool AddsWithin);

/// <summary>
/// Tells from the program's IL whether anything takes items out of a collection. Few collections record that, but the
/// code that does names the field that holds the collection, or a property, a method, an argument or another field that it
/// got the collection from. Where the collection goes on to code that this can't follow, it answers nothing.
/// </summary>
internal sealed class ItemCode(DumpSession session, ClrRuntime runtime)
{
    // The calls through which a collection is handed on from the code that has its field.
    private const int MaxCalls = 3;

    // The callers of callers that are looked at before a method counts as one that runs.
    private const int MaxCallers = 3;

    // The steps from an expression to the field it comes from.
    private const int MaxSteps = 6;

    private static readonly string[] Adding =
        ["Add", "TryAdd", "GetOrAdd", "AddOrUpdate", "set_Item", "SetItem", "Enqueue", "Push", "Append", "Insert", "UnionWith", "GetValueRefOrAddDefault", "ImportRow", "Write"];

    // What gives a view of the items that this doesn't follow counts as well.
    private static readonly string[] Taking =
    [
        "Remove", "TryRemove", "Clear", "Dequeue", "TryDequeue", "Pop", "TryPop", "TryTake", "Take", "ExceptWith", "IntersectWith", "SymmetricExceptWith", "SetLength", "SetCount", "Delete", "Reset",
        "EnqueueDequeue", "DequeueEnqueue", "GetConsumingEnumerable", "GetConsumingPartitioner", "RejectChanges", "Dispose", "GetAlternateLookup", "AsSpan",
    ];

    // A loop with one of these runs for as long as the program does, or goes round again only when another thread was
    // quicker: it does not go through what a table is filled with.
    private static readonly string[] Endless = ["get_IsCancellationRequested", "WaitForNextTickAsync", "ReadAllAsync", "WaitToReadAsync", "GetConsumingEnumerable", "CompareExchange"];

    // Library code that takes any object and only reads it. The compiler writes such calls for records.
    private static readonly string[] Reading =
        ["System.Collections.Generic.EqualityComparer<", "System.Text.", "System.String", "System.Console", "System.Linq.", "System.HashCode", "System.Object", "System.ArgumentNullException", "Microsoft.Extensions.Logging."];

    private readonly CodeReader _code = new(session, runtime);
    private readonly Dictionary<(ulong Module, int Method), ILFlow?> _flows = [];
    private readonly Dictionary<(ulong Module, int Method), ILMethod[]> _callers = [];
    private readonly Dictionary<ulong, ModuleCode?> _modules = [];

    /// <summary>
    /// What code does with the items of one collection; null when something takes items out or may do so, and when nothing
    /// adds one from time to time.
    /// </summary>
    /// <param name="fields">All fields of the program that hold the collection, as <c>Namespace.Type.Field</c>.</param>
    /// <param name="reason">Where the answer is null, why, as the end of a sentence on the collection.</param>
    public ItemUse? Of(IEnumerable<string> fields, out string? reason)
    {
        var search = new Search(this);
        foreach (string field in fields)
        {
            search.Follow(field);
        }

        reason = search.Reason();
        return reason is null ? search.Result() : null;
    }

    /// <summary>The method that puts a new object in a field, or takes items out of the collection it holds, by name; null when none does.</summary>
    /// <param name="field">The field, as <c>Namespace.Type.Field</c>.</param>
    public string? RenewedBy(string field)
    {
        var search = new Search(this);
        search.Follow(field);
        return search.RenewedBy;
    }

    /// <summary>
    /// The files whose code neither the dump nor this machine has and which can have code that uses a field of a type: its own
    /// module, or else those of the program that reference that one.
    /// </summary>
    public string[] MissingFiles(ClrType type)
    {
        if (!CodeReader.IsOfProgram(type.Module))
        {
            return [];
        }

        if (_code.Reader(type.Module) is not { } own || Code(type.Module) is not { IsWhole: true })
        {
            return [CodeTarget.FileName(type.Module)];
        }

        string name = own.IsAssembly ? own.GetString(own.GetAssemblyDefinition().Name) : string.Empty;
        return
        [
            .. runtime.EnumerateModules().Where(m => m.Address != type.Module.Address && CodeReader.IsOfProgram(m))
                .Where(m => _code.Reader(m) is not { } reader || (reader.AssemblyReferences.Any(r => reader.StringComparer.Equals(reader.GetAssemblyReference(r).Name, name)) && Code(m) is not { IsWhole: true }))
                .Select(CodeTarget.FileName),
        ];
    }

    // A property stands for its getter, its setter and the field that the compiler makes for it.
    private static string Id(CodeMember member) =>
        $"{ClrTasks.WithoutTypeArguments(member.Type)}.{member.PropertyName ?? (member.IsField ? HeapGraph.FieldName(member.Name) : IsSetter(member) ? member.Name["set_".Length..] : member.Name)}";

    private static bool IsSetter(CodeMember member) => !member.IsField && member.Name.StartsWith("set_", StringComparison.Ordinal);

    private static bool IsConstructor(ILMethod method) => method.Member.Name is ".ctor" or ".cctor";

    private static bool IsAny(string name, string[] beginnings) => Array.Exists(beginnings, b => name.StartsWith(b, StringComparison.Ordinal));

    private static bool IsOfLibrary(CodeMember member) => !ClrTasks.IsProgramMethod($"{member.Type}.");

    private static string NameOf(ILMethod method) => Subject.Method(SourceName.Of(ClrTasks.WithoutTypeArguments(method.Member.Type), method.Member.Name)).Id;

    private ILFlow? Flow(ILMethod method)
    {
        if (!_flows.TryGetValue((method.Module.Address, method.Token), out ILFlow? flow))
        {
            _flows.Add((method.Module.Address, method.Token), flow = ILFlow.Of(_code, method));
        }

        return flow;
    }

    private ModuleCode? Code(ClrModule module)
    {
        if (!_modules.TryGetValue(module.Address, out ModuleCode? code))
        {
            _modules.Add(module.Address, code = _code.Reader(module) is { } reader ? ModuleCode.Read(session, _code.Sources(module), reader) : null);
        }

        return code;
    }

    // The methods of the program with an operation that names a member of some type. The bytes of their code are looked
    // through first, since a large application has far more methods than this has to understand.
    private IEnumerable<ILMethod> Naming(HashSet<string> names, Func<CodeMember, bool> isIt)
    {
        foreach (ClrModule module in runtime.EnumerateModules().Where(CodeReader.IsOfProgram))
        {
            if (_code.Reader(module) is not { } reader)
            {
                continue;
            }

            HashSet<int> tokens =
            [
                .. reader.FieldDefinitions.Where(h => names.Contains(reader.GetString(reader.GetFieldDefinition(h).Name))).Select(static h => MetadataTokens.GetToken(h)),
                .. reader.MethodDefinitions.Where(h => names.Contains(reader.GetString(reader.GetMethodDefinition(h).Name))).Select(static h => MetadataTokens.GetToken(h)),
                .. reader.MemberReferences.Where(h => names.Contains(reader.GetString(reader.GetMemberReference(h).Name))).Select(static h => MetadataTokens.GetToken(h)),
            ];
            if (tokens.Count == 0 || Code(module) is not { } code)
            {
                continue;
            }

            for (int row = 1; row <= reader.GetTableRowCount(TableIndex.MethodSpec); row++)
            {
                MethodSpecificationHandle generic = MetadataTokens.MethodSpecificationHandle(row);
                if (tokens.Contains(MetadataTokens.GetToken(reader.GetMethodSpecification(generic).Method)))
                {
                    tokens.Add(MetadataTokens.GetToken(generic));
                }
            }

            foreach (MethodDefinitionHandle handle in code.Mentioning(tokens))
            {
                if (_code.Method(module, reader, handle) is { } method && method.Operations.Any(o =>
                    o.Code is { OperandType: OperandType.InlineField or OperandType.InlineMethod } && tokens.Contains((int)o.Operand) && _code.Member(method, (int)o.Operand) is { } member && isIt(member)))
                {
                    yield return method;
                }
            }
        }
    }

    // The methods that call a method, or make a delegate of it.
    private ILMethod[] Callers(ILMethod method)
    {
        var key = (method.Module.Address, method.Token);
        if (!_callers.TryGetValue(key, out ILMethod[]? callers))
        {
            _callers.Add(key, callers = [.. Naming([method.Member.Name], m => m.Is(method.Member) || (IsVirtual(method) && m.IsVirtual && m.Parameters.Length == method.Member.Parameters.Length)).Where(c => c.Token != method.Token || c.Module.Address != method.Module.Address)]);
        }

        return callers;
    }

    // Also a method that nothing can override, but that overrides one or is what a class has for an interface's.
    private static bool IsVirtual(ILMethod method) => (method.Reader.GetMethodDefinition(method.Handle).Attributes & MethodAttributes.Virtual) != 0;

    // Whether no code of the program comes to a method: nothing names it, or only methods to which that applies. What
    // a library can call without a name in the program's code counts as called: an override, a method with an attribute or of
    // a class that extends one of a library, such as a web page's handler, a middleware's method, and what the compiler made
    // of a lambda or an async method.
    private bool IsUnused(ILMethod method, int calls = 0)
    {
        MethodDefinition definition = method.Reader.GetMethodDefinition(method.Handle);
        if (IsVirtual(method) || IsConstructor(method) || ThreadTable.IsEntryPointName(method.Member.Name) || method.Member.Name is "Invoke" or "InvokeAsync" || definition.GetCustomAttributes().Count > 0 ||
            method.Reader.GetTypeDefinition(definition.GetDeclaringType()) is var type && (method.Reader.StringComparer.StartsWith(type.Name, "<") || ExtendsOther(method.Reader, type)))
        {
            return false;
        }

        ILMethod[] callers = Callers(method);
        return callers.Length == 0 || (calls < MaxCallers && callers.All(c => IsUnused(c, calls + 1)));
    }

    // Whether a class extends one of another module, other than object.
    private static bool ExtendsOther(MetadataReader reader, TypeDefinition type)
    {
        while (type.BaseType is { IsNil: false, Kind: HandleKind.TypeDefinition } parent)
        {
            type = reader.GetTypeDefinition((TypeDefinitionHandle)parent);
        }

        return !type.BaseType.IsNil && !(type.BaseType.Kind == HandleKind.TypeReference && reader.GetTypeReference((TypeReferenceHandle)type.BaseType) is var other
            && reader.StringComparer.Equals(other.Name, "Object") && reader.StringComparer.Equals(other.Namespace, "System"));
    }

    /// <summary>The bodies of a module's methods.</summary>
    /// <param name="Bodies">The IL of each method that has some.</param>
    /// <param name="IsWhole">Whether every method's was read.</param>
    private sealed record ModuleCode(List<(MethodDefinitionHandle Method, byte[] IL)> Bodies, bool IsWhole)
    {
        public static ModuleCode Read(DumpSession session, ModuleSources sources, MetadataReader reader)
        {
            List<(MethodDefinitionHandle, byte[])> bodies = [];
            bool isWhole = true;
            foreach (MethodDefinitionHandle method in reader.MethodDefinitions)
            {
                if (reader.GetMethodDefinition(method) is { RelativeVirtualAddress: 0 })
                {
                    continue;
                }

                if (MethodBodyReader.ReadCode(session, sources, reader, method) is { IL: var il })
                {
                    bodies.Add((method, il));
                }
                else
                {
                    isWhole = false;
                }
            }

            return new ModuleCode(bodies, isWhole);
        }

        /// <summary>The methods in whose code the bytes of one of some tokens are.</summary>
        public IEnumerable<MethodDefinitionHandle> Mentioning(HashSet<int> tokens) => Bodies.Where(b => Mentions(b.IL, tokens)).Select(static b => b.Method);

        private static bool Mentions(ReadOnlySpan<byte> il, HashSet<int> tokens)
        {
            for (int at = 1; at + sizeof(int) <= il.Length; at++)
            {
                // The last byte of a token is its table: of fields, methods, references to either, or generic methods.
                if (il[at + 3] is 0x04 or 0x06 or 0x0A or 0x2B && tokens.Contains(BinaryPrimitives.ReadInt32LittleEndian(il[at..])))
                {
                    return true;
                }
            }

            return false;
        }
    }

    /// <summary>What code does with one collection, through whatever it gets to it.</summary>
    private sealed class Search(ItemCode owner)
    {
        // The fields, properties and methods that give the collection.
        private readonly HashSet<string> _sources = new(StringComparer.Ordinal);
        private readonly HashSet<(ulong Module, int Method, int Argument)> _arguments = [];
        private readonly HashSet<string> _added = new(StringComparer.Ordinal);
        private readonly HashSet<string> _filling = new(StringComparer.Ordinal);
        private readonly HashSet<string> _counting = new(StringComparer.Ordinal);
        private readonly HashSet<string> _replacing = new(StringComparer.Ordinal);
        private readonly List<ILMethod> _taking = [];
        private bool _addsWithin;
        private bool _isLost;

        /// <summary>What an expression has to do with the collection.</summary>
        private enum Part
        {
            None,

            /// <summary>It is the collection.</summary>
            Whole,

            /// <summary>It comes from the collection, such as a list that is a value of a table, or the rows of a table.</summary>
            Inner,
        }

        public string? RenewedBy => First(_replacing.Concat(_taking.Select(NameOf)));

        public ItemUse Result() => new([.. _added.Order(StringComparer.Ordinal)], [.. _taking.Select(NameOf).Distinct().Order(StringComparer.Ordinal)], _addsWithin);

        /// <summary>Why the collection does not only grow, or why this can't tell; null when nothing speaks against it.</summary>
        public string? Reason() =>
            First(_taking.Where(m => !owner.IsUnused(m)).Select(NameOf)) is { } taking ? $"{taking} takes items out of it"
            : !_isLost && _added.Count == 0 && First(_counting) is { } counting ? $"{counting} looks at the number of items before it adds one"
            : !_isLost && _added.Count == 0 && First(_filling) is { } filling ? $"{filling} fills it in one go"
            : First(_replacing) is { } replacing ? $"each run of {replacing} starts a new one"
            : _isLost ? "it goes on to code that this check does not follow"
            : _added.Count == 0 ? "no code that adds to it was found"
            : null;

        private static string? First(IEnumerable<string> methods) => methods.Order(StringComparer.Ordinal).FirstOrDefault();

        /// <summary>Reads all code that names a field, property or method that gives the collection.</summary>
        public void Follow(string source)
        {
            int dot = source.LastIndexOf('.');
            string name = source[(dot + 1)..];
            string id = $"{ClrTasks.WithoutTypeArguments(source[..dot])}.{name}";
            if (!_sources.Add(id))
            {
                return;
            }

            HashSet<string> names = new(HeapGraph.StoredFieldNames(name), StringComparer.Ordinal) { $"get_{name}", $"set_{name}" };
            foreach (ILMethod method in owner.Naming(names, m => Id(m) == id))
            {
                Read(method, argument: -1, calls: 0);
            }
        }

        private void Read(ILMethod method, int argument, int calls)
        {
            if (owner.Flow(method) is not { } flow)
            {
                _isLost = true;
                return;
            }

            for (int i = 0; i < method.Operations.Count && !_isLost; i++)
            {
                ILOperation operation = method.Operations[i];
                if (operation.Code == OpCodes.Ret)
                {
                    if (flow.Inputs(i) is [var returned] && PartOf(flow, i, returned, argument) == Part.Whole)
                    {
                        Returned(method.Member);
                    }
                }
                else if (operation.Code == OpCodes.Stfld || operation.Code == OpCodes.Stsfld)
                {
                    if (flow.FieldAt(i) is { } field && flow.Inputs(i) is [.., var value])
                    {
                        Stored(flow, i, field, value, argument);
                    }
                }
                else if (flow.CallAt(i) is { } call)
                {
                    Called(flow, i, call, argument, calls);
                }
            }
        }

        // Whoever gets the collection from a method can take items out, unless the type that it gets has no way to.
        private void Returned(CodeMember method)
        {
            string type = method.ValueType.Name;
            if (!_sources.Contains(Id(method)) && !type.StartsWith("System.Collections.Generic.IReadOnly", StringComparison.Ordinal) && !type.StartsWith("System.Collections.Generic.IEnumer", StringComparison.Ordinal))
            {
                _isLost |= method.IsVirtual;
                Follow(Id(method));
            }
        }

        private void Stored(ILFlow flow, int at, CodeMember field, ILExpression value, int argument)
        {
            if (_sources.Contains(Id(field)))
            {
                Assigned(flow, at, value, argument);
            }
            else if (PartOf(flow, at, value, argument) == Part.Whole)
            {
                Follow(Id(field));
            }
        }

        // A constructor, a setter and code that finds the field empty give it its first object. An immutable collection grows
        // as one that was made of it takes its place.
        private void Assigned(ILFlow flow, int at, ILExpression value, int argument)
        {
            if (!IsConstructor(flow.Method) && !IsSetter(flow.Method.Member) && !IsMadeOfIt(flow, at, value, argument, 0) &&
                !flow.Conditions(at).Any(c => !c.IsSet && (c.Value.Unconverted is ILLocal || PartOf(flow, at, c.Value, argument) == Part.Whole)))
            {
                _replacing.Add(NameOf(flow.Method));
            }
        }

        private bool IsMadeOfIt(ILFlow flow, int at, ILExpression? value, int argument, int step) => step < MaxSteps && (PartOf(flow, at, value, argument) == Part.Whole || value?.Unconverted switch
        {
            ILCall { Arguments: [var from, ..] } => IsMadeOfIt(flow, at, from, argument, step + 1),
            ILLocal variable => flow.Values(variable, at).Any(v => v is not null && v.Unconverted is not ILLocal && IsMadeOfIt(flow, v.At, v, argument, step + 1)),
            ILChoice choice => choice.Values.Any(v => IsMadeOfIt(flow, at, v, argument, step + 1)),
            _ => false,
        });

        private void Called(ILFlow flow, int at, ILCall call, int argument, int calls)
        {
            if (IsSetter(call.Method) && _sources.Contains(Id(call.Method)) && call.Arguments is [.., var value])
            {
                Assigned(flow, at, value, argument);
                return;
            }

            for (int a = 0; a < call.Arguments.Length; a++)
            {
                Part part = PartOf(flow, at, call.Arguments[a], argument);
                if (part == Part.None)
                {
                    continue;
                }

                if (!IsOfLibrary(call.Method))
                {
                    if (part == Part.Whole)
                    {
                        HandedOn(call, a, calls);
                    }
                }
                else if (a == 0 && call.Creates && call.Arguments is [_, ILFunction { Method: var called }])
                {
                    Used(flow, at, called.Name, argument, part);
                }
                else if (a == 0 && !call.Creates)
                {
                    UsedByLibrary(flow, at, call, argument, part, calls);
                }
                else if (part == Part.Whole && !IsAny(call.Method.Type, Reading) && TakesAnything(call, a))
                {
                    // Such as the state of a timer's callback, or a service of the application.
                    _isLost = true;
                }
            }
        }

        private static bool TakesAnything(ILCall call, int argument) =>
            call.Method.Parameters.ElementAtOrDefault(argument - (call.Method.IsStatic || call.Creates ? 0 : 1)) is not { Type: var type } || type.Name == "System.Object" || type.NamesParameter && !type.Name.Contains('<');

        private void UsedByLibrary(ILFlow flow, int at, ILCall call, int argument, Part part, int calls)
        {
            if (call.Method is { Type: "System.Threading.Interlocked", Name: "Exchange" or "CompareExchange" })
            {
                // Code that makes the object when it is first needed expects null.
                if (!IsMadeOfIt(flow, at, call.Argument(1), argument, 0) && call.Argument(2)?.Unconverted is not ILConstant { Value: null })
                {
                    _replacing.Add(NameOf(flow.Method));
                }
            }
            else if (call.Method is { Type: "System.Collections.Immutable.ImmutableInterlocked", Name: "Update" })
            {
                // The new collection is made of the first argument of a lambda, which comes after the object of its class.
                if (FunctionOf(flow, at, call.Argument(1), 0) is { } lambda && owner._code.Method(lambda) is { } code)
                {
                    HandedTo(code, code.Member.IsStatic ? 0 : 1, calls);
                }
                else
                {
                    _isLost = true;
                }
            }
            else if (!call.Method.Type.StartsWith("System.Linq.", StringComparison.Ordinal))
            {
                // Those of LINQ make something new of the items and leave the collection as it is.
                Used(flow, at, call.Method.Name, argument, part);
            }
        }

        // The method that a delegate is made of, also one that the compiler keeps in a field once it is made.
        private static CodeMember? FunctionOf(ILFlow flow, int at, ILExpression? made, int step) => step >= MaxSteps ? null : made?.Unconverted switch
        {
            ILCall { Creates: true, Arguments: [_, ILFunction { Method: var method, ByObject: false }] } => method,
            ILChoice choice => choice.Values.Select(v => FunctionOf(flow, at, v, step + 1)).FirstOrDefault(static m => m is not null),
            ILLocal variable => flow.Values(variable, at).Select(v => v is null ? null : FunctionOf(flow, v.At, v, step + 1)).FirstOrDefault(static m => m is not null),
            _ => null,
        };

        private void Used(ILFlow flow, int at, string name, int argument, Part part)
        {
            if (IsAny(name, Taking))
            {
                _taking.Add(flow.Method);
            }
            else if (IsAny(name, Adding))
            {
                HashSet<string> adding = !AddsFromTimeToTime(flow, at) ? _filling : flow.Conditions(at).Any(c => Counts(flow, at, c.Value, argument, 0)) ? _counting : _added;
                adding.Add(NameOf(flow.Method));
                _addsWithin |= adding == _added && part == Part.Inner;
            }
        }

        // A table that a constructor fills, or a loop over what the table is made of, is filled once.
        private bool AddsFromTimeToTime(ILFlow flow, int at) =>
            !IsConstructor(flow.Method) && !IsInLoopWithEnd(flow, at) && owner.Callers(flow.Method) is var callers && (callers.Length == 0 || callers.Any(static c => !IsConstructor(c)));

        private static bool IsInLoopWithEnd(ILFlow flow, int at) =>
            flow.Reaches(at, at) && !Enumerable.Range(0, flow.Method.Operations.Count).Any(i => flow.CallAt(i) is { } call && Endless.Contains(call.Method.Name));

        // Code that looks at the number of items before it adds one can keep the collection from growing on.
        private bool Counts(ILFlow flow, int at, ILExpression? value, int argument, int step) => step < MaxSteps && value?.Unconverted switch
        {
            ILCall { Method.Name: "get_Count" or "Count" or "get_Length", Arguments: [var of, ..] } => PartOf(flow, at, of, argument) != Part.None,
            ILArithmetic arithmetic => Counts(flow, at, arithmetic.Left, argument, step + 1) || Counts(flow, at, arithmetic.Right, argument, step + 1),
            ILLocal variable => flow.Values(variable, at).Any(v => v is not null && v.Unconverted is not ILLocal && Counts(flow, v.At, v, argument, step + 1)),
            _ => false,
        };

        private void HandedOn(ILCall call, int argument, int calls)
        {
            // The compiler writes these for records, and they read.
            if (call.Method.Name is "PrintMembers" or "GetHashCode" or "Equals" or "ToString")
            {
                return;
            }

            if (calls < MaxCalls && !(call.ByObject && call.Method.IsVirtual) && owner._code.Method(call.Method) is { } code)
            {
                // The object that a constructor makes is an argument that the call lacks.
                HandedTo(code, call.Creates ? argument + 1 : argument, calls);
            }
            else
            {
                _isLost = true;
            }
        }

        private void HandedTo(ILMethod method, int argument, int calls)
        {
            if (_arguments.Add((method.Module.Address, method.Token, argument)))
            {
                Read(method, argument, calls + 1);
            }
        }

        private Part PartOf(ILFlow flow, int at, ILExpression? expression, int argument, int step = 0)
        {
            return step > MaxSteps ? Part.None : expression?.Unconverted switch
            {
                ILArgument passed => passed.Index == argument ? Part.Whole : Part.None,
                ILField field => _sources.Contains(Id(field.Field)) ? Part.Whole : Part.None,
                ILAddress address => PartOf(flow, at, address.Of, argument, step + 1),
                ILCast cast => PartOf(flow, at, cast.Value, argument, step + 1),
                ILCall { Creates: false } call when _sources.Contains(Id(call.Method)) && !IsSetter(call.Method) => Part.Whole,
                ILCall { Creates: false, Arguments: [var from, ..] } call when IsOfLibrary(call.Method) && (call.Method.PropertyName is not null || call.Method.Name is "GetOrAdd" or "GetEnumerator" or "GetValueOrDefault") => Inside(from),
                ILWritten { Call: { Method.Name: "TryGetValue", Arguments: [var from, ..] } } => Inside(from),
                ILChoice choice => First(choice.Values.Select(v => PartOf(flow, at, v, argument, step + 1))),
                ILLocal variable => First(flow.Values(variable, at).Where(static v => v is not null && v.Unconverted is not ILLocal).Select(v => PartOf(flow, v!.At, v, argument, step + 1))),
                _ => Part.None,
            };

            Part Inside(ILExpression from) => PartOf(flow, at, from, argument, step + 1) == Part.None ? Part.None : Part.Inner;

            static Part First(IEnumerable<Part> parts) => parts.FirstOrDefault(static p => p != Part.None);
        }
    }
}
