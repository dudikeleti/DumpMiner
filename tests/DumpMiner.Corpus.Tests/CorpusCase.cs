// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Globalization;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using DumpMiner.Analysis;
using DumpMiner.Code;
using DumpMiner.Dumps;
using DumpMiner.Evaluation;
using DumpMiner.Memory;
using DumpMiner.Native;
using DumpMiner.Rules;
using DumpMiner.Symbols;
using Microsoft.Diagnostics.Runtime;

namespace DumpMiner.Tests.Corpus;

/// <summary>One generated corpus case: a dump and its labels.</summary>
public sealed class CorpusCase
{
    public const string EnvironmentVariable = CorpusFolder.Variable;
    public const string NoCorpus = CorpusFolder.NoCase;
    public const string NoVariants = "(no dump variants)";
    public const string NoCrashes = "(no crash programs)";

    private const string RuntimeAsyncSuffix = "-runtime-async";

    private CorpusCase(string directory, JsonObject labels, CaseLabels parsed)
    {
        Directory = directory;
        Labels = labels;
        Parsed = parsed;
    }

    public string Directory { get; }

    public JsonObject Labels { get; }

    /// <summary>The labels as the evaluation reads them.</summary>
    public CaseLabels Parsed { get; }

    public string Id => Labels["case"]!.GetValue<string>();

    public string Scenario => Labels["scenario"]!["name"]!.GetValue<string>();

    public string Problem => Parsed.Scenario.Problem;

    public JsonObject Facts => Labels["facts"]!.AsObject();

    public IReadOnlyList<LabelledFinding> Expected => Parsed.Expected;

    public IReadOnlyList<LabelledFinding> Tolerated => Parsed.Tolerated;

    public int RuntimeMajorVersion => Version.Parse(Labels["runtime"]!["version"]!.GetValue<string>()).Major;

    public string TargetFramework => Labels["runtime"]!["targetFramework"]!.GetValue<string>();

    /// <summary>The assembly of the program that was dumped: the corpus's own, which runs the scenario, or that of the scenario.</summary>
    public string Program => Labels["dump"]!["program"]!.GetValue<string>();

    /// <summary>The file of <see cref="Program"/>: an executable on .NET Framework.</summary>
    public string ProgramFile => Program + (IsNetFramework ? ".exe" : ".dll");

    /// <summary>Whether the corpus's own program ran the scenario, and waited or crashed in it.</summary>
    public bool IsCorpusProgram => Program == "DumpMiner.Corpus";

    /// <summary>The processor architecture of the program, such as <c>x64</c>.</summary>
    public string Architecture => Labels["dump"]!["architecture"]!.GetValue<string>();

    /// <summary>Whether .NET 11's runtime async ran the program's async methods, which then have no state machines.</summary>
    public bool RuntimeAsync => TargetFramework.EndsWith(RuntimeAsyncSuffix, StringComparison.Ordinal);

    /// <summary>The ID of the case that ran the same scenario on the same runtime with state machines; null when this one did.</summary>
    public string? StateMachineCase => RuntimeAsync ? Id[..^RuntimeAsyncSuffix.Length] : null;

    /// <summary>Whether the case ran on .NET Framework, whose target framework monikers have no dot (net48, unlike net10.0).</summary>
    public bool IsNetFramework => !TargetFramework.Contains('.', StringComparison.Ordinal);

    /// <summary>
    /// Whether to run ClrMD's own DAC signature check, which rejects the genuine DAC of some .NET Framework 4.8 builds.
    /// Without it, the DAC still has to match the dumped runtime's build identity.
    /// </summary>
    public bool VerifyDacSignature => !IsNetFramework;

    /// <summary>How DumpMiner should open this case's dump.</summary>
    public DumpOpenOptions OpenOptions => new() { VerifyDacSignature = VerifyDacSignature };

    public string DumpPath => Path.Combine(Directory, Labels["dump"]!["file"]!.GetValue<string>());

    /// <summary>Other dumps of the same process at the same moment, such as a minidump.</summary>
    public IReadOnlyList<DumpVariant> Variants =>
    [
        .. Labels["dump"]!["variants"]!.AsArray().Select(v => new DumpVariant(
            Path.Combine(Directory, v!["file"]!.GetValue<string>()),
            v["type"]!.GetValue<string>())),
    ];

    public static string? CorpusDirectory => CorpusFolder.Root;

    /// <summary>Case IDs for xUnit theories; a single placeholder when no corpus is configured, so the theory is skipped rather than empty.</summary>
    public static TheoryData<string> Ids() => CorpusFolder.Rows(CaseIds());

    /// <summary>The same for the cases that <paramref name="apply"/> chooses.</summary>
    public static TheoryData<string> Ids(Func<CorpusCase, bool> apply) => CorpusFolder.Rows(CaseIds().Where(id => apply(Load(id))));

    /// <summary>The IDs of one scenario's cases, one for each framework it ran on; its name alone when there are none, whose test is then skipped.</summary>
    public static IReadOnlyList<string> IdsOf(string scenario) => CorpusFolder.CasesOf(scenario, LabelledCorpus.LabelsFileName);

    /// <summary>The IDs of the cases whose program .NET 11's runtime async ran; a single placeholder when no corpus is configured.</summary>
    public static TheoryData<string> RuntimeAsyncIds() =>
        CorpusFolder.Rows(CaseIds().Where(static id => id.EndsWith(RuntimeAsyncSuffix, StringComparison.Ordinal)));

    /// <summary>The IDs of the cases of crash programs, which are generated on demand; a single placeholder when there are none.</summary>
    /// <param name="scenarios">How the names of their scenarios start.</param>
    public static TheoryData<string> CrashIds(string scenarios = "") =>
        CorpusDirectory is not null ? OrNoCrashes(CaseIds().Where(id => id.StartsWith(scenarios, StringComparison.Ordinal)).Select(Load).Where(static c => c.HasCrashes).Select(static c => c.Id)) : [NoCorpus];

    /// <summary>IDs of the form <c>case/file</c> for every dump variant of these cases; a single placeholder when there are none.</summary>
    public static TheoryData<string> CrashVariantIds() => CorpusDirectory is not null
        ? OrNoCrashes(CaseIds().Select(Load).Where(static c => c.HasCrashes).SelectMany(static c => c.Variants, static (c, v) => $"{c.Id}/{Path.GetFileName(v.Path)}"))
        : [NoCorpus];

    /// <summary>IDs of the form <c>case/file</c> for every dump variant; a single placeholder when there are none.</summary>
    public static TheoryData<string> VariantIds()
    {
        var data = new TheoryData<string>();
        if (CorpusDirectory is null)
        {
            data.Add(NoCorpus);
            return data;
        }

        foreach (string id in CaseIds())
        {
            foreach (var variant in Load(id).Variants)
            {
                data.Add($"{id}/{Path.GetFileName(variant.Path)}");
            }
        }

        if (data.Count == 0)
        {
            data.Add(NoVariants);
        }

        return data;
    }

    public static (CorpusCase Case, DumpVariant Variant) LoadVariant(string id)
    {
        if (id == NoVariants)
        {
            Assert.Skip("No case in the corpus has a dump variant; the .NET Framework cases, generated on Windows, have one.");
        }

        string[] parts = id.Split('/');
        var corpusCase = Load(parts[0]);
        return (corpusCase, Assert.Single(corpusCase.Variants, v => Path.GetFileName(v.Path) == parts[^1]));
    }

    public static CorpusCase Load(string id)
    {
        if (id == NoCrashes)
        {
            Assert.Skip("No case in the corpus is of crash programs: generate the scenarios crash-programs-*.");
        }

        string path = CorpusFolder.File(id, LabelledCorpus.LabelsFileName);
        return new CorpusCase(Path.GetDirectoryName(path)!, JsonNode.Parse(File.ReadAllText(path))!.AsObject(), LabelledCorpus.ReadLabels(path));
    }

    /// <summary>Opens the dump's single runtime with a DAC verified by build identity.</summary>
    public OpenDump Open() => Open(DumpPath);

    /// <summary>Opens another dump of this case, such as a variant, the same way.</summary>
    public OpenDump Open(string path) => OpenDump.Load(path, IsNetFramework, VerifyDacSignature, RuntimeMajorVersion);

    /// <summary>Opens this case through another reader of its dump, such as one that hides a part of it.</summary>
    public OpenDump Open(IDataReader reader) =>
        OpenDump.Load(new DataTarget(reader, new DataTargetOptions { VerifyDacOnWindows = VerifyDacSignature }), IsNetFramework, RuntimeMajorVersion);

    /// <summary>
    /// The dump's modules without their files, read from <paramref name="memory"/>, each as large as DumpMiner takes it for:
    /// on Linux, ClrMD can take an assembly for so large that memory of the runtime after it is in it. With
    /// <paramref name="files"/>, what the dump lacks comes from the files on this machine, as it does in DumpMiner: a dump of
    /// Windows lacks how the functions of the runtime's own library are unwound.
    /// </summary>
    internal NativeModuleSet NativeModules(ClrRuntime runtime, IDataReader memory, bool files = false)
    {
        DumpMemoryMap? map = DumpMemoryMap.Read(DumpPath);
        return new([.. runtime.DataTarget.EnumerateModules()], memory, m => files ? LoadedImageFile.Open(m.FileName) : null, size: m => ModuleImage.Size(m, runtime.DataTarget.DataReader, map));
    }

    public override string ToString() => Id;

    private bool HasCrashes => Parsed.Facts?.Crashes is [_, ..];

    private static TheoryData<string> OrNoCrashes(IEnumerable<string> ids) => ids.ToList() is [_, ..] some ? [.. some] : [NoCrashes];

    private static IEnumerable<string> CaseIds() => CorpusFolder.Cases(LabelledCorpus.LabelsFileName);

    /// <summary>
    /// Whether a rule could not decide because it needs native frames, which DumpMiner does not read on macOS: DM0005 when the
    /// finalizer thread is in native code, and both rules when a thread stopped in a short native call, as for the clock.
    /// </summary>
    public static bool NeedsNativeFrames(RuleRun run) =>
        OperatingSystem.IsMacOS() && run is { RuleId: "DM0005" or "DM0011", Outcome: RuleOutcome.Inconclusive, ReasonCode: OutcomeReason.PlatformNotSupported };

    /// <summary>
    /// Whether no frame shows which method of the program a thread runs. It stopped in native code that managed code called
    /// without a mark on the stack. Only native frames lead from there to the method, and DumpMiner does not read those on
    /// macOS; on Windows the dump can lack the code they lead to (see <see cref="LacksItsCode"/>), or that of a caller
    /// further out, where the walk then ends: at managed code, which starts no thread but the main one.
    /// </summary>
    public static bool StoppedWhereNoFrameShows(ClrThread thread)
    {
        ClrStackFrame[] frames = [.. ThreadWalk.Frames(thread)];
        return (OperatingSystem.IsMacOS() || LacksItsCode(thread))
            && (!frames.Any(static f => f.Method is { } method && RuleSupport.IsProgramFrame(ClrMapping.MethodName(method), Path.GetFileName(method.Type.Module.Name)))
                || LacksItsCode(thread) && frames[^1].Kind == ClrStackFrameKind.ManagedMethod);
    }

    /// <summary>
    /// Whether the dump of a slow finalizer caught its thread between two finalizers. The thread's next instruction is then
    /// the runtime's own or managed code, and not in the system's library, where it waits in each of them.
    /// </summary>
    public bool IsBetweenFinalizers()
    {
        using OpenDump dump = Open();
        ClrRuntime runtime = dump.Runtime;
        uint finalizer = Assert.Single(runtime.Threads, static t => t.IsFinalizer).OSThreadId;
        ModuleInfo clr = runtime.ClrInfo.ModuleInfo;
        return ThreadRegisters.Pointers(runtime.DataTarget.DataReader, finalizer, new byte[ThreadRegisters.ContextSize]) is { InstructionPointer: var next }
            && (next - clr.ImageBase < (ulong)clr.ImageSize || runtime.GetMethodByInstructionPointer(next) is not null);
    }

    /// <summary>
    /// Whether the dump can lack what the runtime keeps about the code that a thread runs. Up to .NET 10 a heap dump of
    /// Windows holds that for the methods that the runtime's own walk of the stacks lists, and for some others, but not for
    /// generic methods compiled while the process ran. The walk lists none of a thread that stopped in native code which
    /// managed code called without a mark on the stack. It can also list none of one that stopped in managed code: the dump
    /// then does not even hold the instruction that the thread stopped at.
    /// </summary>
    public static bool LacksItsCode(ClrThread thread) =>
        thread.Runtime.DataTarget.DataReader is WalkContextReader reader && reader.TargetPlatform == OSPlatform.Windows
        && thread.Runtime.ClrInfo.Version.Major <= 10 && (reader.ManagedCaller(thread.OSThreadId) is not null || LacksItsInstruction(reader, thread));

    private static bool LacksItsInstruction(WalkContextReader memory, ClrThread thread) =>
        ThreadRegisters.Pointers(memory, thread.OSThreadId, new byte[ThreadRegisters.ContextSize]) is { InstructionPointer: var next } && !memory.Read(next, out byte _);

    /// <summary>
    /// Where the machine code at an address starts when a method was compiled again into it before .NET 9; null for any
    /// other code. A heap dump that .NET 8 writes on Windows has only for a method's first code which IL it is of.
    /// </summary>
    internal static ulong? LaterCode(DumpSession session, ulong address, ulong methodDesc) =>
        session is { Dac: { } dac, Runtime.ClrInfo: var clr } && ObjectHeaders.MajorVersion(DumpSession.ProductVersion(clr.ModuleInfo.FileName), clr.Version) < 9
            && dac.CodeHeaderAt(address) is { Start: var start } && dac.CodeVersions(methodDesc) is [{ Start: var first }, ..] && start != first
            ? start
            : null;

    /// <summary>
    /// The code of each method that a thread's frame stopped in, but for the bytes next to where: as many as .NET 8 and
    /// .NET 10 write into a heap dump on Windows, or for each frame a number of its own.
    /// </summary>
    /// <param name="session">The dump that has the code.</param>
    /// <param name="before">How many bytes each frame has at least and at most before where it stopped, chosen at random; null for as many as on Windows.</param>
    /// <param name="after">The same for the bytes from there on.</param>
    internal static List<(ulong Start, ulong End)> CodeAwayFromFrames(DumpSession session, (int Least, int Most)? before = null, (int Least, int Most)? after = null)
    {
        (int Least, int Most) kept = (15, 15);
        ulong[] stops = [.. session.Runtime!.Threads.SelectMany(static t => ThreadWalk.Frames(t)).Where(static f => f.Method is not null).Select(static f => f.InstructionPointer).Distinct().Order()];
        List<(ulong, ulong)> away = [];
        foreach ((ulong start, ulong size) in stops.SelectMany(s => NativeCode.Regions(session, s)).Distinct())
        {
            ulong from = start;
            foreach (ulong stop in stops.Where(s => s - start < size))
            {
                // The same for each dump of a program, wherever its code is.
                var random = new Random((int)(stop - start));
                ulong keptBefore = Size(before ?? kept);
                ulong keptAfter = Size(after ?? kept);
                if (stop - keptBefore > from)
                {
                    away.Add((from, stop - keptBefore));
                }

                from = Math.Max(from, stop + keptAfter);

                ulong Size((int Least, int Most) of) => (ulong)random.Next(of.Least, of.Most);
            }

            if (from < start + size)
            {
                away.Add((from, start + size));
            }
        }

        return away;
    }

    /// <summary>The cells that the methods on the threads' stacks call other methods through, each with its address, in order.</summary>
    internal static IReadOnlyCollection<ulong> CellsOfCalls(DumpSession session) => new SortedSet<ulong>(FramesOfThreads(session)
        .SelectMany(f => NativeCodeOf(session, f, returns: true) is { } code ? Enumerable.Range(0, code.Instructions.Count).Where(code.IsCall).Select(i => CellOf(code, i)) : []).OfType<ulong>());

    /// <summary>
    /// The cells through which the methods that threw the threads' exceptions made the last call before the throw, or would have
    /// made the next one. Those that a call on a stack went through are left out, by which the frames under that call are known.
    /// </summary>
    internal static IReadOnlyCollection<ulong> CellsAtThrows(DumpSession session, bool next)
    {
        ClrStackFrame[] throwing =
        [
            .. session.Runtime!.Threads.Select(static t => t.LastThrown).OfType<ClrException>()
                .Select(static e => ExceptionStack.Frames(e).FirstOrDefault(static f => f.Method?.Type is not null)).OfType<ClrStackFrame>().DistinctBy(static f => f.InstructionPointer),
        ];
        HashSet<ulong> methods = [.. throwing.Select(static f => f.Method!.MethodDesc)];
        HashSet<ulong?> ofOthers = [.. FramesOfThreads(session).Where(f => !methods.Contains(f.Method!.MethodDesc)).Select(f => LastCell(f, returns: true))];
        return new SortedSet<ulong>(throwing.Select(f => next ? NextCell(f) : LastCell(f, returns: false)).Where(c => !ofOthers.Contains(c)).OfType<ulong>());

        ulong? LastCell(ClrStackFrame frame, bool returns) => NativeCodeOf(session, frame, returns) is { } code
            && Enumerable.Range(0, code.Instructions.Count).LastOrDefault(i => code.Instructions[i].NextIP <= frame.InstructionPointer && code.IsCall(i), -1) is >= 0 and var at ? CellOf(code, at) : null;

        ulong? NextCell(ClrStackFrame frame) => NativeCodeOf(session, frame, returns: false) is { } code
            && Enumerable.Range(0, code.Instructions.Count).FirstOrDefault(i => code.Instructions[i].IP >= frame.InstructionPointer && code.IsCall(i), -1) is >= 0 and var at ? CellOf(code, at) : null;
    }

    private static IEnumerable<ClrStackFrame> FramesOfThreads(DumpSession session) => session.Runtime!.Threads.SelectMany(static t => ThreadWalk.Frames(t))
        .Where(static f => f.Method?.Type is not null).DistinctBy(static f => f.InstructionPointer);

    private static NativeCode? NativeCodeOf(DumpSession session, ClrStackFrame frame, bool returns) => NativeCode.At(session, session.Runtime!, frame.Method!.Type.Module, frame.InstructionPointer, returns);

    private static ulong? CellOf(NativeCode code, int call) =>
        code.Target(call)?.Cell is { } cell ? ulong.Parse(cell.AsSpan(2), NumberStyles.HexNumber, CultureInfo.InvariantCulture) : null;

    /// <summary>The IL of the program's methods that no thread is in, which a dump has only by chance: where it shares a page with other memory.</summary>
    internal static List<(ulong Start, ulong End)> IntermediateCodeAwayFromFrames(DumpSession session)
    {
        HashSet<(ulong, int)> running = [.. session.Runtime!.Threads.SelectMany(static t => ThreadWalk.Frames(t)).Select(static f => f.Method)
            .Where(static m => m is not null).Select(static m => (m!.Type.Module.Address, m.MetadataToken))];
        return [.. from module in session.Runtime.EnumerateModules()
            where CodeReader.IsOfProgram(module)
            from type in module.EnumerateTypeDefToMethodTableMap()
            from method in session.Runtime.GetTypeByMethodTable(type.MethodTable)?.Methods ?? []
            where !running.Contains((module.Address, method.MetadataToken))
            let body = method.GetILInfo()
            where body is { Address: not 0, Length: > 0 }
            select (body.Address, body.Address + (ulong)body.Length)];
    }
}

/// <summary>Another dump of a case's process, written right after the main one.</summary>
public sealed record DumpVariant(string Path, string Type);

/// <summary>How a lock records its owner.</summary>
public enum LockMechanism
{
    /// <summary>A <c>Monitor</c> sync block (.NET 10 and earlier).</summary>
    SyncBlock,

    /// <summary>A <c>System.Threading.Lock</c>, used directly or behind <c>Monitor</c> on .NET 11.</summary>
    Lock,
}

/// <summary>A thread waits for a lock that another thread owns.</summary>
public readonly record struct LockWait(int OwnerManagedThreadId, ulong LockAddress, LockMechanism Mechanism);

public sealed partial class OpenDump(DataTarget target, ClrRuntime runtime, int runtimeMajorVersion, DataTarget? walked = null) : IDisposable
{
    private Dictionary<ulong, int>? _monitorOwners;
    private Dictionary<ulong, string>? _suspendedMethods;

    /// <summary>
    /// Opens a corpus dump's single runtime with a DAC that matches its build identity, with the modules that DumpMiner lists,
    /// and with the registers that it walks the stacks from.
    /// </summary>
    public static OpenDump Load(string path, bool isNetFramework, bool verifyDacSignature, int runtimeMajorVersion)
    {
        var options = new DataTargetOptions { VerifyDacOnWindows = verifyDacSignature };
        DataTarget target = MachOThreadStates.LoadDump(path, options);
        DumpMemoryMap? map = DumpMemoryMap.Read(path);
        DumpModules.LeaveOutParts(target.DataReader, map);
        OpenDump dump = Load(target, isNetFramework, runtimeMajorVersion);
        try
        {
            using var symbols = new SymbolStore(new SymbolStoreOptions { Offline = true });
            var files = new SymbolStoreFileLocator(symbols, TestContext.Current.CancellationToken);
            files.SetDump([], target.EnumerateModules(), target.DataReader.Read);
            if (DumpSession.WithWalkContexts(dump.Runtime, target, options, () => new NativeModuleSet(target, map, files), TestContext.Current.CancellationToken) is not { } walked)
            {
                return dump;
            }

            dump.Runtime.Dispose();
            return new OpenDump(target, CreateRuntime(walked, isNetFramework), runtimeMajorVersion, walked);
        }
        catch
        {
            dump.Dispose();
            throw;
        }
    }

    /// <summary>Opens the single runtime of <paramref name="target"/>, which the open dump disposes.</summary>
    public static OpenDump Load(DataTarget target, bool isNetFramework, int runtimeMajorVersion)
    {
        try
        {
            return new OpenDump(target, CreateRuntime(target, isNetFramework), runtimeMajorVersion);
        }
        catch
        {
            target.Dispose();
            throw;
        }
    }

    private static ClrRuntime CreateRuntime(DataTarget target, bool isNetFramework)
    {
        ClrInfo clr = Assert.Single(target.ClrVersions);
        var identity = new ModuleIdentity(Convert.ToHexString(clr.BuildId.AsSpan()), clr.IndexTimeStamp, clr.IndexFileSize);
        var os = OperatingSystem.IsWindows() ? DumpOS.Windows : OperatingSystem.IsMacOS() ? DumpOS.MacOS : DumpOS.Linux;
        var kind = isNetFramework ? RuntimeKind.Framework : RuntimeKind.Core;
        var lookup = DacLocator.CreateDefault().Locate(new DacRequest(os, kind, clr.ModuleInfo.FileName, identity));
        ClrRuntime runtime = lookup.Dac?.Path is { } dac ? clr.CreateRuntime(dac, ignoreMismatch: true) : clr.CreateRuntime();
        StaticFlags.Assume(runtime);
        return runtime;
    }

    // Before .NET 10 the runtime's library ends the process that asks it for some of what ClrMD does (see MethodTableCheck).
    private readonly FieldRecords? _guard = runtimeMajorVersion < 10 && !OperatingSystem.IsWindows() ? FieldRecords.Read(runtime) : null;

    public ClrRuntime Runtime { get; } = runtime;

    public int RuntimeMajorVersion { get; } = runtimeMajorVersion;

    public ClrHeap Heap => Runtime.Heap;

    public int ProcessId => target.DataReader.ProcessId;

    /// <summary>Where the runtime module is loaded, which address space layout randomization changes for every process.</summary>
    public ulong RuntimeBase => Runtime.ClrInfo.ModuleInfo.ImageBase;

    public void Dispose()
    {
        _guard?.Dispose();
        Runtime.Dispose();
        walked?.Dispose();
        target.Dispose();
    }

    /// <summary>Returns the managed thread with the given <see cref="Environment.CurrentManagedThreadId"/>.</summary>
    public ClrThread Thread(int managedThreadId) => Assert.Single(Runtime.Threads, t => t.ManagedThreadId == managedThreadId);

    /// <summary>Returns the source names (<see cref="SourceName"/>) of the methods on a thread's stack, innermost first.</summary>
    public static IReadOnlyList<string> Frames(ClrThread thread) => Frames(ThreadWalk.Frames(thread));

    /// <summary>Returns the source names (<see cref="SourceName"/>) of the methods in a stack trace, innermost first.</summary>
    public static IReadOnlyList<string> Frames(IEnumerable<ClrStackFrame> frames) =>
        [.. frames.Select(f => f.Method is { } m ? SourceName(m) : null).OfType<string>()];

    /// <summary>
    /// <c>Namespace.Type.Method</c> as the method is written in source: the <c>MoveNext</c> of a compiler-generated
    /// async or iterator state machine is named after the method that declares it.
    /// </summary>
    public static string SourceName(ClrMethod method) =>
        method.Name == "MoveNext" && StateMachine().Match(method.Type.DisplayName ?? string.Empty) is { Success: true } match
            ? $"{match.Groups["type"].Value}.{match.Groups["method"].Value}"
            : $"{method.Type.DisplayName}.{method.Name}";

    public IEnumerable<ClrObject> Objects(string typeName) =>
        AllObjects().Where(o => o.IsValid && o.Type?.DisplayName == typeName);

    /// <summary>
    /// The boxed state machines on the heap of an async method named <c>Namespace.Type.Method</c>, one per call. The state
    /// machine of an async iterator is a class, which its box references: only the box counts. The name leaves out the type
    /// arguments of a generic type, and names a lambda, a local function and an explicit implementation of an interface as
    /// the compiler does.
    /// </summary>
    public IEnumerable<ClrObject> AsyncStateMachines(string methodId)
    {
        var (type, method) = SplitMember(methodId);
        string stateMachine = $"{type}+<{method}>d__";
        return AllObjects().Where(o => o.IsValid && o.Type is { DisplayName: { } name } t && (ClrTasks.AsyncMethod(name) == methodId ||
            (name.Contains(stateMachine, StringComparison.Ordinal) && (t.IsValueType || !name.StartsWith(stateMachine, StringComparison.Ordinal)))));
    }

    /// <summary>
    /// The objects that keep the calls of an async method named <c>Namespace.Type.Method</c>, one per call: its boxed state
    /// machines, and the continuations of its calls that .NET 11's runtime async runs, which are those that wait.
    /// </summary>
    public IEnumerable<ClrObject> AsyncCalls(string methodId)
    {
        var (type, method) = SplitMember(methodId);
        string stateMachine = $"{type}+<{method}>d__";
        return AsyncStateMachines(methodId).Concat(SuspendedMethods.Where(m => m.Value == stateMachine && !IsAwait(Heap.GetObject(m.Key))).Select(m => Heap.GetObject(m.Key)));
    }

    /// <summary>
    /// The type name of an object; for what a runtime-async call keeps while it waits, <c>Namespace.Type+&lt;Method&gt;d__</c>,
    /// as the state machine of the method that waits would be named.
    /// </summary>
    public string? HolderName(ClrObject obj) => SuspendedMethods.GetValueOrDefault(obj.Address) ?? obj.Type?.DisplayName;

    // By the address of each continuation of a runtime-async call, the method that waits: for one that says how the call
    // awaits, the method that does.
    private Dictionary<ulong, string> SuspendedMethods => _suspendedMethods ??= ReadSuspendedMethods();

    private Dictionary<ulong, string> ReadSuspendedMethods()
    {
        var calls = new RuntimeAsyncCalls(Runtime, session: null);
        Dictionary<ulong, string> methods = [];
        foreach (ClrObject continuation in AllObjects().Where(static o => o is { IsValid: true, Type: { } type } && ClrTasks.IsRuntimeAsyncContinuation(type)))
        {
            if (calls.Method(IsAwait(continuation) ? continuation.ReadObjectField("Next") : continuation).Name is { } name)
            {
                var (type, method) = SplitMember(name);
                methods.Add(continuation.Address, $"{type}+<{method}>d__");
            }
        }

        return methods;
    }

    private static bool IsAwait(ClrObject continuation) =>
        continuation.Type?.DisplayName is ClrTasks.RuntimeAsyncTaskContinuation or ClrTasks.RuntimeAsyncValueTaskContinuation;

    /// <summary>The distinct types of the objects that hold a reference to an object of <paramref name="typeName"/>.</summary>
    public IReadOnlyCollection<ClrType> ReferrerTypes(string typeName)
    {
        var targets = Objects(typeName).Select(o => o.Address).ToHashSet();
        return AllObjects()
            .Where(o => o.IsValid && o.EnumerateReferences().Any(r => targets.Contains(r.Address)))
            .Select(o => o.Type!)
            .DistinctBy(t => t.MethodTable)
            .ToList();
    }

    /// <summary>
    /// Every object on the heap, walked as the rules walk it: a macOS dump can lack a range that the process never touched,
    /// and a plain walk ends its segment there, missing the objects after it.
    /// </summary>
    public IEnumerable<ClrObject> AllObjects() => Heap.EnumerateObjects(carefully: true);

    public static bool IsDelegate(ClrType type) =>
        type.BaseType is { } baseType && (baseType.DisplayName == "System.MulticastDelegate" || IsDelegate(baseType));

    /// <summary>
    /// The number of methods a delegate calls. A multicast delegate keeps its invocation list in <c>_invocationList</c> and
    /// the count in <c>_invocationCount</c> up to .NET 10, and in <c>_helperObject</c> and <c>_extraData</c> from .NET 11.
    /// </summary>
    public static long InvocationCount(ClrObject @delegate)
    {
        if (@delegate.IsNull)
        {
            return 0;
        }

        var (list, count) = @delegate.Type!.GetFieldByName("_invocationList") is null
            ? ("_helperObject", "_extraData")
            : ("_invocationList", "_invocationCount");
        return @delegate.ReadObjectField(list) is { IsNull: false, IsArray: true } ? @delegate.ReadField<nint>(count) : 1;
    }

    public ClrType? Type(string fullName) =>
        Runtime.EnumerateModules().Select(m => m.GetTypeByName(fullName)).FirstOrDefault(t => t is not null);

    /// <summary>Reads the object in a static field named <c>Namespace.Type.Field</c>.</summary>
    public ClrObject StaticObject(string fieldId) => StaticField(fieldId).ReadObject(Runtime.AppDomains.Single());

    /// <summary>
    /// Reads the value in a static field named <c>Namespace.Type.Field</c>; null when the dump lacks the memory that holds
    /// it, where ClrMD reads 0.
    /// </summary>
    public T? StaticValue<T>(string fieldId)
        where T : unmanaged
    {
        ulong address = StaticField(fieldId).GetAddress(Runtime.AppDomains.Single());
        Span<byte> value = stackalloc byte[Unsafe.SizeOf<T>()];
        return address != 0 && Runtime.DataTarget.DataReader.Read(address, value) == value.Length ? MemoryMarshal.Read<T>(value) : null;
    }

    /// <summary>Whether a labelled subject names something that exists in this dump.</summary>
    public bool Contains(Subject subject) => subject.Kind switch
    {
        SubjectKind.Thread => Runtime.Threads.Any(t => t.ManagedThreadId.ToString(CultureInfo.InvariantCulture) == subject.Id),
        SubjectKind.Type => Type(subject.Id) is not null || Objects(subject.Id).Any(),
        // The runtime's method list can miss a method that is on a stack (seen for a finalizer in a Windows .NET 10 dump).
        SubjectKind.Method => SplitMember(subject.Id) is var (type, method) && Type(type)?.Methods.Any(m => m.Name == method) == true ||
                              Runtime.Threads.Any(t => Frames(t).Contains(subject.Id)) || AsyncCalls(subject.Id).Any(),
        SubjectKind.Field => SplitMember(subject.Id) is var (type, field) &&
                             (Type(type) is { } t ? HasFieldOrProperty(t, field) : Instantiations(type).Any(i => HasFieldOrProperty(i, field))),
        _ => false,
    };

    private static bool HasFieldOrProperty(ClrType type, string name) =>
        type.GetStaticFieldByName(name) is not null || type.ThreadStaticFields.Any(f => f.Name == name) ||
        // The compiler keeps the value of a property, and the parameter of a primary constructor, in a field of its own.
        ((string[])[name, $"<{name}>k__BackingField", $"<{name}>P"]).Any(f => type.GetFieldByName(f) is not null || type.GetStaticFieldByName(f) is not null) ||
        type.Methods.Any(m => m.Name == $"get_{name}");

    /// <summary>
    /// The instantiations of a generic type, named with its type parameters as in <c>List&lt;T&gt;</c>, that an object on
    /// the heap is of, derives from or has a field of; of a static class, which has no objects, the definition.
    /// </summary>
    private IEnumerable<ClrType> Instantiations(string definition)
    {
        if (!definition.Contains('<', StringComparison.Ordinal))
        {
            return [];
        }

        string name = TypeArguments().Replace(definition, string.Empty);
        return AllObjects().Select(static o => o.Type).OfType<ClrType>().DistinctBy(static t => t.MethodTable)
            .SelectMany(static t => t.Fields.Select(static f => f.Type).Append(t.ComponentType).Append(t.BaseType).Append(t))
            .Concat(Runtime.EnumerateModules().SelectMany(static m => m.EnumerateTypeDefToMethodTableMap()).Select(t => Runtime.GetTypeByMethodTable(t.MethodTable)))
            .OfType<ClrType>()
            .Where(t => t.DisplayName is { } displayed && TypeArguments().Replace(displayed, string.Empty) == name);
    }

    [GeneratedRegex(@"<(?>[^<>]+|(?<open><)|(?<-open>>))*(?(open)(?!))>")]
    private static partial Regex TypeArguments();

    /// <summary>
    /// The locks <paramref name="thread"/> waits for, taken as the locks referenced from its stack that another thread owns.
    /// </summary>
    public IReadOnlyList<LockWait> LockWaits(ClrThread thread)
    {
        _monitorOwners ??= MonitorOwners();
        var waits = new List<LockWait>();
        foreach (ClrObject obj in thread.EnumerateStackRoots().Select(r => r.Object).DistinctBy(o => o.Address))
        {
            if (_monitorOwners.TryGetValue(obj.Address, out int owner) && owner != thread.ManagedThreadId)
            {
                waits.Add(new LockWait(owner, obj.Address, LockMechanism.SyncBlock));
            }
            else if (RuntimeMajorVersion >= 9 && obj.Type?.DisplayName == "System.Threading.Lock" && LockOwner(obj) is { } lockOwner && lockOwner != thread.ManagedThreadId)
            {
                waits.Add(new LockWait(lockOwner, obj.Address, LockMechanism.Lock));
            }
        }

        return waits;
    }

    /// <summary>
    /// The managed thread ID of the thread that owns a <c>System.Threading.Lock</c>, or null when it is free. .NET 10
    /// records the owner's OS thread ID, .NET 11 its managed thread ID.
    /// </summary>
    private int? LockOwner(ClrObject lockObject)
    {
        if (RuntimeMajorVersion >= 11)
        {
            int id = lockObject.ReadField<int>("_owningThreadId");
            return id == 0 ? null : id;
        }

        uint osId = lockObject.ReadField<uint>("_owningThreadId");
        return osId == 0 ? null : Runtime.Threads.SingleOrDefault(t => t.OSThreadId == osId)?.ManagedThreadId;
    }

    private Dictionary<ulong, int> MonitorOwners()
    {
        var threadIds = Runtime.Threads.ToDictionary(t => t.Address, t => t.ManagedThreadId);
        return Heap.EnumerateSyncBlocks()
            .Where(s => s.IsMonitorHeld && threadIds.ContainsKey(s.HoldingThreadAddress))
            .ToDictionary(s => s.Object, s => threadIds[s.HoldingThreadAddress]);
    }

    /// <summary>The <c>[ThreadStatic]</c> field named <c>Namespace.Type.Field</c>.</summary>
    public ClrThreadStaticField ThreadStaticField(string fieldId)
    {
        var (type, member) = SplitMember(fieldId);
        ClrType clrType = Type(type) ?? throw new InvalidOperationException($"Type {type} is not in the dump.");
        return clrType.ThreadStaticFields.SingleOrDefault(f => f.Name == member) ?? throw new InvalidOperationException($"{type} has no thread-static field {member}.");
    }

    private ClrStaticField StaticField(string fieldId)
    {
        var (type, member) = SplitMember(fieldId);
        ClrType clrType = Type(type) ?? throw new InvalidOperationException($"Type {type} is not in the dump.");
        return clrType.GetStaticFieldByName(member) ?? clrType.GetStaticFieldByName($"<{member}>k__BackingField") ?? throw new InvalidOperationException($"{type} has no static field {member}.");
    }

    /// <summary>
    /// Splits <c>Namespace.Type.Member</c> into the type and the member name, at the last dot outside angle brackets, so
    /// that a lambda in a constructor, <c>&lt;.ctor&gt;b__0</c>, stays one member.
    /// </summary>
    public static (string Type, string Member) SplitMember(string id)
    {
        int depth = 0;
        for (int i = id.Length - 1; i >= 0; i--)
        {
            switch (id[i])
            {
                case '>':
                    depth++;
                    break;
                case '<':
                    depth--;
                    break;
                case '.' when depth == 0:
                    return (id[..i], id[(i + 1)..]);
            }
        }

        throw new FormatException($"'{id}' names no member of a type.");
    }

    [GeneratedRegex(@"^(?<type>.+)\+<(?<method>[^>]+)>d__\d+$")]
    private static partial Regex StateMachine();
}
