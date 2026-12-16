// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Globalization;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using System.Text.Json.Serialization;
using DumpMiner.Dumps;
using DumpMiner.Modules;
using DumpMiner.Serialization;
using ICSharpCode.Decompiler;
using ICSharpCode.Decompiler.CSharp;
using ICSharpCode.Decompiler.CSharp.ProjectDecompiler;
using ICSharpCode.Decompiler.CSharp.Syntax;
using ICSharpCode.Decompiler.CSharp.Transforms;
using ICSharpCode.Decompiler.Metadata;
using ICSharpCode.Decompiler.TypeSystem;
using Microsoft.Diagnostics.Runtime;

namespace DumpMiner.Analysis;

/// <summary>
/// C# of a method, a type or a whole module of a dump, decompiled from the module's image as the dump holds it, or from
/// the same build of its file.
/// </summary>
public sealed record DecompileReport
{
    /// <summary>Version of the JSON format, shared by every JSON document DumpMiner writes.</summary>
    public required string SchemaVersion { get; init; }

    /// <summary>The tool that wrote the report.</summary>
    public required ToolInfo Tool { get; init; }

    /// <summary>The dump.</summary>
    public required DumpSummary Dump { get; init; }

    /// <summary>Complete; partial when another runtime in the dump could not be opened; failed when nothing was decompiled.</summary>
    public required AnalysisStatus Status { get; init; }

    /// <summary>Why nothing was decompiled, such as <c>no-runtime</c> or <c>image-not-found</c>; null when it was.</summary>
    public required OutcomeReason? ReasonCode { get; init; }

    /// <summary>What was asked for, as given.</summary>
    public required string Target { get; init; }

    /// <summary>What the target was found to be; null when the dump has no runtime.</summary>
    public required CodeItem? Item { get; init; }

    /// <summary>Where the module's image was read: the dump, or the same build of its file found elsewhere; null when it was not found.</summary>
    public required ModuleFileSource? Source { get; init; }

    /// <summary>The decompiler and its version.</summary>
    public required DecompilerInfo Decompiler { get; init; }

    /// <summary>The C# code; null when a project was written instead, or nothing was decompiled.</summary>
    public required string? Code { get; init; }

    /// <summary>The project written for a module; null otherwise.</summary>
    public required DecompiledProject? Project { get; init; }

    /// <summary>String literals of the code replaced by <c>"&lt;withheld&gt;"</c> because the caller withholds the program's data; 0 when they are shown.</summary>
    public required int WithheldStrings { get; init; }

    /// <summary>What the code may lack and why, such as referenced assemblies that neither the dump nor this machine holds.</summary>
    public required IReadOnlyList<string> Notes { get; init; }

    /// <summary>
    /// The names in <see cref="Code"/> that open a type's or a method's code in the same dump, in the order of the code:
    /// the types it uses and the methods it calls, from modules the dump holds. Empty when there is no code.
    /// </summary>
    public IReadOnlyList<CodeLink> Links { get; init; } = [];

    /// <summary>
    /// For a method, the lines of <see cref="Code"/> that each piece of its IL became, in the order of the IL, so that a
    /// frame's IL offset finds its line. The IL the compiler added that no line holds is left out. The call that takes a
    /// lock statement's lock, which the C# does not write, is on the lock statement. Empty for a type, and when there is
    /// no code.
    /// </summary>
    public IReadOnlyList<CodeSequencePoint> SequencePoints { get; init; } = [];

    /// <summary>
    /// The assemblies the decompiler needed that the process had not loaded, read on this machine instead: where each
    /// was read, why the module needs it, and the types it forwards. Empty when every assembly came from the dump.
    /// </summary>
    public IReadOnlyList<LocalAssembly> ReadOnThisMachine { get; init; } = [];

    /// <summary>What <see cref="Code"/> says in place of a withheld string literal.</summary>
    public const string WithheldString = "<withheld>";

    /// <summary>The hint for an address that is no method, a name that is no type and a module the dump lacks.</summary>
    public const string TargetHint = CodeTarget.Hint;

    /// <summary>Whether <paramref name="target"/> names a whole module, which decompiles only into a project.</summary>
    public static bool IsModuleTarget(string target) => CodeTarget.IsModule(target.Trim());

    /// <summary>Decompiles <paramref name="target"/> in an open dump.</summary>
    /// <param name="session">The open dump; it stays open.</param>
    /// <param name="target">
    /// A method: its descriptor or an address in its native code, as <c>0x</c> and hexadecimal digits. A type: its full
    /// name, optionally after its module's file name and <c>!</c>. A module: its file name, only with
    /// <see cref="DecompileOptions.ProjectFolder"/>.
    /// </param>
    /// <param name="options">Where to write a project, and whether to withhold string literals.</param>
    /// <param name="cancellationToken">Stops the decompiler.</param>
    /// <exception cref="UnknownMethodException">The address is neither a method descriptor nor in a method's native code.</exception>
    /// <exception cref="UnknownTypeException">No module of the dump defines a type of that name, or the dump has no module of that name.</exception>
    /// <exception cref="ArgumentException">The target is ambiguous, or names a module without a project folder.</exception>
    public static DecompileReport Read(DumpSession session, string target, DecompileOptions? options = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(session);
        ArgumentException.ThrowIfNullOrWhiteSpace(target);
        options ??= new DecompileOptions();
        DumpSummary dump = session.Summary with { SymbolNotes = session.SymbolNotes };
        var report = new DecompileReport
        {
            SchemaVersion = AnalysisReport.CurrentSchemaVersion,
            Tool = ToolInfo.Current,
            Dump = dump,
            Status = AnalysisStatus.Failed,
            ReasonCode = OutcomeReason.NoRuntime,
            Target = target,
            Item = null,
            Source = null,
            Decompiler = DecompilerInfo.Current,
            Code = null,
            Project = null,
            WithheldStrings = 0,
            Notes = [],
        };
        if (session.Runtime is not { } runtime)
        {
            return report;
        }

        (ClrModule module, CodeItem item, EntityHandle? handle) = CodeTarget.Find(session, runtime, target);
        if (item.Kind == CodeItemKind.Module && options.ProjectFolder is null)
        {
            throw new ArgumentException($"{target} is a module: a module decompiles into a project, so give a folder for it.", nameof(target));
        }

        (PEFile? file, ModuleFileSource? source, string? note) = DumpAssemblies.Open(session, module);
        if (file is null)
        {
            return report with { ReasonCode = OutcomeReason.ImageNotFound, Item = item, Notes = [note!] };
        }

        var sources = new ModuleSources(session, module);
        var settings = new DecompilerSettings { ThrowOnAssemblyResolveErrors = false };
        using (file)
        {
            if (item.Kind == CodeItemKind.Module)
            {
                return WriteProject(report, session, runtime, file, sources.File(), options.ProjectFolder!, settings, item, source, cancellationToken);
            }

            var references = new DumpAssemblies(session, runtime, sources.File(), referenceFolder: null);
            var decompiler = new CSharpDecompiler(file, references, settings) { CancellationToken = cancellationToken };
            var withheld = new StringLiteralWithholder();
            if (options.WithholdStrings)
            {
                decompiler.AstTransforms.Add(withheld);
            }

            SyntaxTree tree = item.Kind == CodeItemKind.Method
                ? decompiler.Decompile(handle!.Value)
                : decompiler.DecompileType(new FullTypeName(item.Name));
            (string code, IReadOnlyList<CodeLink> links) = new CodeLinks(runtime).Write(tree, settings, cancellationToken);
            return report with
            {
                Status = RetainedAnalysis.StatusOf(dump, measured: true),
                ReasonCode = null,
                Item = item,
                Source = source,
                Code = code,
                Links = links,
                SequencePoints = item.Kind == CodeItemKind.Method ? SequencePointsOf(decompiler, tree, file, code) : [],
                ReadOnThisMachine = references.ReadOnThisMachine(file),
                WithheldStrings = withheld.Count,
                Notes = references.Notes(),
            };
        }
    }

    // The writer has placed every node of the tree, so the decompiler can say where each piece of IL went. The body of an
    // async method or an iterator is its state machine's MoveNext, whose IL the offsets are in.
    private static List<CodeSequencePoint> SequencePointsOf(CSharpDecompiler decompiler, SyntaxTree tree, PEFile file, string code)
    {
        List<CodeSequencePoint> points =
        [
            .. from function in decompiler.CreateSequencePoints(tree)
               let method = function.Key.MoveNextMethod ?? function.Key.Method
               where method is not null && !method.MetadataToken.IsNil
               let token = MetadataTokens.GetToken(method.MetadataToken)
               from point in function.Value
               where !point.IsHidden
               orderby token, point.Offset
               select new CodeSequencePoint(ILNames.Token(token), point.Offset, point.EndOffset, point.StartLine, point.StartColumn, point.EndLine, point.EndColumn),
        ];
        string[] lines = code.Split('\n');
        foreach (int token in points.Select(static p => int.Parse(p.Method.AsSpan(2), NumberStyles.HexNumber, CultureInfo.InvariantCulture)).Distinct().ToArray())
        {
            if (MetadataTokens.EntityHandle(token) is { Kind: HandleKind.MethodDefinition } handle
                && file.Metadata.GetMethodDefinition((MethodDefinitionHandle)handle).RelativeVirtualAddress is > 0 and var rva)
            {
                IReadOnlyList<ILInstruction> il = ILDecoder.Decode(file.Reader.GetMethodBody(rva).GetILBytes() ?? [], new ILNames(file.Metadata, token));
                LocksOnTheirStatements(points, ILNames.Token(token), il, lines);
            }
        }

        return points;
    }

    // C# writes no call where a lock statement takes its lock, so the decompiler gives that call to the first statement
    // inside the lock, and a thread waiting for the lock would show on a line it has not reached. The call goes to its
    // lock statement instead: the nearest before it, since the IL evaluates the statement's object just before the call.
    private static void LocksOnTheirStatements(List<CodeSequencePoint> points, string method, IReadOnlyList<ILInstruction> il, string[] lines)
    {
        for (int i = 0; i < il.Count; i++)
        {
            if (LockTaken(il[i]) is not { } call)
            {
                continue;
            }

            int start = il[i].Offset;
            int end = i + 1 < il.Count ? il[i + 1].Offset : start + 1;
            int holding = points.FindIndex(p => p.Method == method && p.IlOffset <= start && start < p.EndIlOffset);
            CodeSequencePoint? statement = points.LastOrDefault(p => p.Method == method && p.EndIlOffset <= start && LineOf(p).TrimStart().StartsWith("lock (", StringComparison.Ordinal));
            // Where the C# makes the call itself, as in a using statement over Lock.EnterScope, the decompiler is right.
            if (holding < 0 || statement is null || LineOf(points[holding]).Contains(call, StringComparison.Ordinal))
            {
                continue;
            }

            CodeSequencePoint inside = points[holding];
            end = Math.Min(end, inside.EndIlOffset);
            points.RemoveAt(holding);
            points.InsertRange(holding, [
                .. start > inside.IlOffset ? [inside with { EndIlOffset = start }] : Array.Empty<CodeSequencePoint>(),
                statement with { IlOffset = start, EndIlOffset = end },
                .. end < inside.EndIlOffset ? [inside with { IlOffset = end }] : Array.Empty<CodeSequencePoint>(),
            ]);
        }

        string LineOf(CodeSequencePoint point) => point.Line <= lines.Length ? lines[point.Line - 1] : "";
    }

    // The C# a call that takes a lock is written as when the code makes it; null for any other instruction.
    private static string? LockTaken(ILInstruction instruction) =>
        instruction.OpCode is not ("call" or "callvirt") || instruction.Operand is not { } callee ? null
        : callee.Contains("System.Threading.Monitor::Enter(", StringComparison.Ordinal) ? "Enter("
        : callee.Contains("System.Threading.Monitor::ReliableEnter(", StringComparison.Ordinal) ? "ReliableEnter("
        : callee.Contains("System.Threading.Lock::Enter(", StringComparison.Ordinal) ? "Enter("
        : callee.Contains("System.Threading.Lock::EnterScope(", StringComparison.Ordinal) ? "EnterScope("
        : null;

    private static DecompileReport WriteProject(DecompileReport report, DumpSession session, ClrRuntime runtime, PEFile file, ModuleFile? moduleFile, string folder, DecompilerSettings settings, CodeItem item, ModuleFileSource? source, CancellationToken cancellationToken)
    {
        string root = Path.GetFullPath(folder);
        if (Directory.Exists(root) && Directory.EnumerateFileSystemEntries(root).Any())
        {
            throw new ArgumentException($"The project folder {root} is not empty.", nameof(folder));
        }

        Directory.CreateDirectory(root);
        var references = new DumpAssemblies(session, runtime, moduleFile, Path.Combine(root, "references"));
        var project = new WholeProjectDecompiler(settings, references, projectWriter: null, references, debugInfoProvider: null)
        {
            // The dump reader and the decompiler's own caches are read by one thread at a time.
            MaxDegreeOfParallelism = 1,
        };
        project.DecompileProject(file, root, cancellationToken);
        string[] files = [.. Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories)
            .Select(f => Path.GetRelativePath(root, f).Replace('\\', '/'))
            .Order(StringComparer.Ordinal)];
        string projectFile = files.First(f => f.EndsWith(".csproj", StringComparison.OrdinalIgnoreCase));
        RunNoSourceGenerators(Path.Combine(root, projectFile));
        return report with
        {
            Status = RetainedAnalysis.StatusOf(report.Dump, measured: true),
            ReasonCode = null,
            Item = item,
            Source = source,
            Project = new DecompiledProject(root, projectFile, files),
            Notes = references.Notes(),
        };
    }

    /// <summary>
    /// Keeps the project's build from running source generators. The module's code already holds what they wrote
    /// when it was built, and the attributes that ask for it are still on the decompiled members: a method marked
    /// <c>[LibraryImport]</c> is decompiled as the extern method or the marshalling stub the generator made of it,
    /// which the generator would refuse as not partial, and a <c>[JsonSerializable]</c> context would get its members twice.
    /// </summary>
    private static void RunNoSourceGenerators(string projectFile)
    {
        const string End = "</Project>";
        const string Target = """
              <!-- The decompiled code already holds what the source generators wrote when the module was built. -->
              <Target Name="RunNoSourceGenerators" BeforeTargets="CoreCompile">
                <ItemGroup>
                  <Analyzer Remove="@(Analyzer)" />
                </ItemGroup>
              </Target>

            """;
        string text = File.ReadAllText(projectFile);
        int end = text.LastIndexOf(End, StringComparison.Ordinal);
        File.WriteAllText(projectFile, string.Concat(text.AsSpan(0, end), Target, text.AsSpan(end)));
    }

    /// <summary>Replaces each string literal and the text of each interpolated string with a placeholder, and counts them.</summary>
    private sealed class StringLiteralWithholder : IAstTransform
    {
        public int Count { get; private set; }

        public void Run(AstNode rootNode, TransformContext context)
        {
            foreach (AstNode node in rootNode.Descendants)
            {
                switch (node)
                {
                    case PrimitiveExpression { Value: string } literal:
                        literal.Value = WithheldString;
                        Count++;
                        break;
                    case InterpolatedStringText { Text.Length: > 0 } text:
                        text.Text = WithheldString;
                        Count++;
                        break;
                }
            }
        }
    }
}

/// <summary>How to decompile.</summary>
public sealed record DecompileOptions
{
    /// <summary>A new or empty folder to write a module's project into; needed for a module, and not used for a method or type.</summary>
    public string? ProjectFolder { get; init; }

    /// <summary>Whether to replace string literals, which are the program's data, by a placeholder.</summary>
    public bool WithholdStrings { get; init; }
}

/// <summary>What the target of a code view (decompile, metadata) was found to be.</summary>
/// <param name="Kind">A method, a type or a module.</param>
/// <param name="Name">The method's name, the type's full name as reflection writes it, or the module's assembly name.</param>
/// <param name="Module">The module's file name.</param>
/// <param name="MetadataToken">The method's or type's metadata token; null for a module.</param>
/// <param name="Method">The method; null for a type, a module, and a method named by its token whose type the runtime never loaded.</param>
public sealed record CodeItem(CodeItemKind Kind, string Name, string Module, string? MetadataToken, MethodRef? Method);

/// <summary>What a code view names: a method, a type or a module. New kinds may be added; treat an unknown one as opaque.</summary>
[JsonConverter(typeof(KebabCaseEnumConverter<CodeItemKind>))]
public enum CodeItemKind
{
    /// <summary>A value this version does not know, read from a document of a later version. Never written.</summary>
    Unknown = -1,

    /// <summary>One method.</summary>
    Method,

    /// <summary>One type, with its members and nested types.</summary>
    Type,

    /// <summary>A whole module, as a project.</summary>
    Module,
}

/// <summary>A name in decompiled C# that opens a type's or a method's code.</summary>
/// <param name="Start">Where the name starts in the code, in UTF-16 code units from its start.</param>
/// <param name="Length">The name's length, in UTF-16 code units.</param>
/// <param name="Kind">Whether the name is a type's or a method's.</param>
/// <param name="Target">
/// What <c>decompile</c> takes for its code: a method the runtime made as its descriptor, <c>0x</c> and hexadecimal digits,
/// which <c>method</c> takes too; another method as its module's file name, <c>!</c> and its metadata token; a type as its
/// module's file name, <c>!</c> and its full name. Where two modules have the same file name, the assembly's name takes
/// its place.
/// </param>
public sealed record CodeLink(int Start, int Length, CodeLinkKind Kind, string Target);

/// <summary>The lines of decompiled C# that a piece of a method's IL became.</summary>
/// <param name="Method">The metadata token of the method whose IL it is: the decompiled method, a lambda or local function in it, or the MoveNext of its state machine.</param>
/// <param name="IlOffset">Where the IL starts.</param>
/// <param name="EndIlOffset">Where the IL ends: the offset of the first instruction after it.</param>
/// <param name="Line">The first line of the code, counted from 1.</param>
/// <param name="Column">The column the code starts at on its first line, counted from 1.</param>
/// <param name="EndLine">The last line of the code.</param>
/// <param name="EndColumn">The column just after the code on its last line.</param>
public sealed record CodeSequencePoint(string Method, int IlOffset, int EndIlOffset, int Line, int Column, int EndLine, int EndColumn);

/// <summary>What a name in decompiled code names. New kinds may be added; treat an unknown one as opaque.</summary>
[JsonConverter(typeof(KebabCaseEnumConverter<CodeLinkKind>))]
public enum CodeLinkKind
{
    /// <summary>A value this version does not know, read from a document of a later version. Never written.</summary>
    Unknown = -1,

    /// <summary>A type: a class, struct, interface, enum or delegate.</summary>
    Type,

    /// <summary>A method, a constructor or an operator.</summary>
    Method,
}

/// <summary>An assembly the decompiler needed that the process had not loaded, read on this machine.</summary>
/// <param name="Name">The assembly's name.</param>
/// <param name="Version">The version of the file read; null when the file is a module and not an assembly.</param>
/// <param name="RequestedVersion">The version the reference that led to it asks for; null when it names none.</param>
/// <param name="Path">The file read.</param>
/// <param name="Folder">
/// Where it was found: the folder of the decompiled module's file, or the folder of the runtime, which this machine
/// has in the same build as the dump's.
/// </param>
/// <param name="Direct">Whether the decompiled module references it itself, and not only through other assemblies.</param>
/// <param name="ReferencedBy">The other assemblies the decompiler read that reference it, not the decompiled module.</param>
/// <param name="ForwardedTypes">How many types it forwards to other assemblies: a facade forwards all of its types.</param>
/// <param name="ForwardsTo">The assemblies it forwards types to, those it forwards most to first.</param>
/// <param name="ForwardedTypesUsed">The types the decompiled module names in it that it forwards, each with the assembly that defines it.</param>
public sealed record LocalAssembly(
    string Name, string? Version, string? RequestedVersion, string Path, LocalAssemblyFolder Folder, bool Direct, IReadOnlyList<string> ReferencedBy,
    int ForwardedTypes, IReadOnlyList<string> ForwardsTo, IReadOnlyList<ForwardedType> ForwardedTypesUsed);

/// <summary>A type an assembly forwards to the assembly that defines it.</summary>
/// <param name="Type">The type's full name.</param>
/// <param name="To">The assembly that defines it.</param>
public sealed record ForwardedType(string Type, string To);

/// <summary>The folder an assembly read on this machine was found in.</summary>
[JsonConverter(typeof(KebabCaseEnumConverter<LocalAssemblyFolder>))]
public enum LocalAssemblyFolder
{
    /// <summary>A value this version does not know, read from a document of a later version. Never written.</summary>
    Unknown = -1,

    /// <summary>The folder of the decompiled module's file.</summary>
    Module,

    /// <summary>The runtime's folder, the same build as the dump's runtime.</summary>
    Runtime,
}

/// <summary>The decompiler DumpMiner uses.</summary>
/// <param name="Name">Its name.</param>
/// <param name="Version">Its version.</param>
public sealed record DecompilerInfo(string Name, string Version)
{
    /// <summary>ICSharpCode.Decompiler, the engine of ILSpy, as this build of DumpMiner ships it.</summary>
    public static DecompilerInfo Current { get; } = new(
        "ICSharpCode.Decompiler",
        typeof(CSharpDecompiler).Assembly.GetName().Version?.ToString() ?? "unknown");
}

/// <summary>A C# project written for a module.</summary>
/// <param name="Folder">The project's folder.</param>
/// <param name="ProjectFile">The project file, relative to the folder.</param>
/// <param name="Files">Every file written, relative to the folder, with <c>/</c> between folders: the project file, a C# file per type and namespace folder, and in <c>references/</c> the referenced assemblies the project builds against.</param>
public sealed record DecompiledProject(string Folder, string ProjectFile, IReadOnlyList<string> Files);

/// <summary>No module of the dump defines a type of the name given, or the dump has no module of that name.</summary>
public sealed class UnknownTypeException : Exception
{
    /// <summary>Creates the exception for <paramref name="target"/>.</summary>
    public UnknownTypeException(string target, string message)
        : base(message) => Target = target;

    /// <summary>Gets what to give instead, for messages; null for <see cref="DecompileReport.TargetHint"/>.</summary>
    public string? Hint { get; init; }

    /// <inheritdoc/>
    public UnknownTypeException()
    {
    }

    /// <inheritdoc/>
    public UnknownTypeException(string message)
        : base(message)
    {
    }

    /// <inheritdoc/>
    public UnknownTypeException(string message, Exception innerException)
        : base(message, innerException)
    {
    }

    /// <summary>The target as given.</summary>
    public string? Target { get; }
}
