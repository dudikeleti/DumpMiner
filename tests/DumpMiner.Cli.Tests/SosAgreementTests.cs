// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Diagnostics;
using System.Globalization;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization.Metadata;
using System.Text.RegularExpressions;
using DumpMiner.Analysis;
using DumpMiner.Cli;
using DumpMiner.Dumps;
using DumpMiner.Modules;
using Microsoft.Diagnostics.Runtime;
using static DumpMiner.Tests.Cli.CliRunner;

namespace DumpMiner.Tests.Cli;

/// <summary>
/// The handles, finalization queues, heap segments, large objects, exceptions and held monitors that DumpMiner lists for
/// each corpus dump of .NET, the objects it counts by type, live and in all, and the method tables, type tokens, modules
/// and field offsets of objects it reads, are those SOS prints for it, as <c>dotnet-dump analyze</c> runs it. Skipped
/// unless <see cref="Variable"/> names a <c>dotnet-dump</c> executable and <c>DUMPMINER_CORPUS</c> a generated corpus.
/// </summary>
public sealed partial class SosAgreementTests
{
    /// <summary>The <c>dotnet-dump</c> executable to run.</summary>
    public const string Variable = "DUMPMINER_DOTNET_DUMP";

    // The large object heap's threshold: few objects on any dump, and all of them on some.
    private const long LargeObject = 85_000;

    // pe for this many exceptions per dump at most.
    private const int MaxExceptions = 25;

    // pe on Windows cuts a longer name of a method after this many characters.
    private const int CutName = 259;

    // dumpmt, and dumpobj where SOS can, for this many objects of different types per dump at most.
    private const int MaxObjects = 12;

    // dumpdelegate for this many delegates of single methods per dump at most.
    private const int MaxDelegates = 40;

    // ehinfo for this many methods of the stacks per dump at most.
    private const int MaxMethods = 30;

    // What a shell says of a process that signal 11 ended.
    private const int EndedByNullPointer = 139;

    // dumparray for this many elements of each array of structs.
    private const int StructElements = 4;

    public static TheoryData<string> Cases() => CorpusFolder.Rows(CorpusFolder.Cases());

    [Theory]
    [MemberData(nameof(Cases))]
    public void DumpMiner_lists_what_sos_prints(string id)
    {
        (string sos, string dump, RuntimeSummary runtime, string runtimeDirectory) = SosCase(id);
        using var walkable = new WalkableDump(dump);

        HandleReport handles = Read(AnalysisJsonContext.Default.HandleReport, "handles", dump, "--offline", "--top", "0");
        FinalizerQueueReport finalizer = Read(AnalysisJsonContext.Default.FinalizerQueueReport, "finalizer", dump, "--offline", "--top", "0");
        SegmentReport segments = Read(AnalysisJsonContext.Default.SegmentReport, "segments", dump, "--offline");
        ObjectListReport large = Read(AnalysisJsonContext.Default.ObjectListReport, "objects", dump, "--offline", "--min-bytes", LargeObject.ToString(CultureInfo.InvariantCulture), "--top", "0");
        ExceptionListReport exceptions = Read(AnalysisJsonContext.Default.ExceptionListReport, "exceptions", dump, "--offline", "--top", MaxExceptions.ToString(CultureInfo.InvariantCulture));

        TypeReport types = walkable.WithFillers(Read(AnalysisJsonContext.Default.TypeReport, "types", dump, "--offline", "--liveness", "all", "--by-method-table", "--top", "0"));

        // Objects of different types: what handles, the finalizer queue, exceptions and large objects point at.
        ObjectReport[] objects = [.. handles.Handles!.Items.Select(h => h.Target).OfType<ObjectRef>()
            .Concat(finalizer.Objects!.Items.Select(o => new ObjectRef { Address = o.Address, Type = o.Type }))
            .Concat(exceptions.Exceptions!.Items.Select(e => new ObjectRef { Address = e.Address, Type = e.Type }))
            .Concat(large.Objects!.Items.Select(o => new ObjectRef { Address = o.Address, Type = o.Type }))
            .DistinctBy(o => o.Type)
            .Take(MaxObjects)
            .Select(o => Read(AnalysisJsonContext.Default.ObjectReport, "object", dump, o.Address, "--offline", "--max-elements", "1"))];

        // dumpobj of this SOS crashes on .NET 10 dumps of Linux (a segmentation fault); dumpmt does not.
        bool dumpObj = runtime.Version is { } version && Version.Parse(version).Major >= 11;
        // So does dumpheap -live on some whose stacks run a method the dump lacks the data of, such as a compiled lambda of
        // ASP.NET Core, or where a thread throws an exception: it is left out on every such dump.
        bool live = dumpObj || !(RunsUnreadMethodOnLinux(dump) || ThrowsException(dump));
        // And so does pe where an exception went through a method that the program made as it ran: the library looks for that
        // method's object by a name that it reads in the runtime's file, which has no address there until it is loaded.
        (ExceptionEntry Exception, IReadOnlyList<Frame> ThrownThrough)[] thrown = [.. exceptions.Exceptions!.Items
            .Select(e => (e, e.FrameCount == 0 ? [] : Read(AnalysisJsonContext.Default.ObjectReport, "object", dump, e.Address, "--offline").Exception!.Frames))
            .Where(t => dumpObj || !OperatingSystem.IsLinux() || !t.Item2.Any(static f => f.Name.StartsWith("DynamicClass.", StringComparison.Ordinal)))];
        string[] commands =
        [
            "gchandles",
            "finalizequeue",
            "eeheap -gc",
            $"dumpheap -min {LargeObject} -short",
            "syncblk",
            "dumpheap -stat",
            .. live ? [$"dumpheap -live -min {LargeObject} -short", "dumpheap -stat -live"] : (string[])[],
            .. objects.Select(o => $"dumpmt {o.MethodTable}"),
            .. dumpObj ? objects.Select(o => $"dumpobj {o.Target!.Address}") : [],
            .. thrown.Select(t => $"pe {t.Exception.Address}"),
        ];
        string[] outputs = Sos(sos, walkable.DumpPath, runtimeDirectory, commands);

        AssertSameHandles(handles, outputs[0]);
        AssertSameFinalizationQueues(finalizer, outputs[1]);
        AssertSameSegments(segments, outputs[2]);
        // SOS's liveness misses thread-static roots, which DumpMiner reads itself: an object only a thread-static field
        // keeps alive is live here and dead to SOS. Every object SOS finds live is live here, and every one listed here
        // is on the heap SOS walks.
        HashSet<ulong> listed = [.. large.Objects!.Items.Select(o => Address(o.Address))];
        Assert.Subset(Addresses(outputs[3]).ToHashSet(), listed);
        AssertSameMonitors(outputs[4], HoldsMonitors(id), address => Read(AnalysisJsonContext.Default.ObjectReport, "object", dump, address, "--offline", "--max-elements", "1"));
        AssertSameStatistics(types, outputs[5]);
        int next = 6;
        if (live)
        {
            Assert.Subset(listed, Addresses(outputs[next++]).ToHashSet());
            AssertLiveToBoth(types, outputs[next++], dump);
        }

        foreach (ObjectReport obj in objects)
        {
            AssertSameType(obj, outputs[next++]);
        }

        foreach (ObjectReport obj in dumpObj ? objects : [])
        {
            AssertSameObject(obj, outputs[next++]);
        }

        using var session = DumpSession.Open(dump, cancellationToken: TestContext.Current.CancellationToken);
        foreach (((ExceptionEntry exception, IReadOnlyList<Frame> thrownThrough), string output) in thrown.Zip(outputs[next..]))
        {
            ClrMethod?[] recorded = [.. session.Runtime!.Heap.GetObject(Address(exception.Address)).AsException()!.EnumerateExceptionStackTrace().Select(static f => f.Method)];
            if (recorded.Length > 0)
            {
                Assert.Equal(recorded.Length, exception.FrameCount);
            }
            else
            {
                // Since .NET 9, ClrMD finds no frames when the exception went through a method that the program made as it ran.
                recorded = [.. thrownThrough.Select(f => session.Runtime.GetMethodByInstructionPointer(Address(f.InstructionPointer)))];
            }

            AssertSameException(exception, thrownThrough, recorded, output);
        }
    }

    [Theory]
    [MemberData(nameof(Cases))]
    public void Modules_have_the_addresses_layout_and_size_clrmodules_prints(string id)
    {
        (string sos, string dump, _, string runtimeDirectory) = SosCase(id);
        ModuleReport report = Read(AnalysisJsonContext.Default.ModuleReport, "modules", dump, "--offline");
        string output = Sos(sos, dump, runtimeDirectory, ["clrmodules -v"])[0];

        // clrmodules -v: one block of "Name: value" lines per module; those without an image are not listed here.
        var printed = new List<(ulong ImageBase, long Size, ulong Module, ulong Assembly, string Layout)>();
        foreach (string block in ModuleBlock().Split(output).Where(b => b.Contains("ModuleAddress:", StringComparison.Ordinal)))
        {
            Dictionary<string, string> fields = ModuleField().Matches(block).ToDictionary(m => m.Groups["name"].Value, m => m.Groups["value"].Value.Trim());
            if (fields["IsDynamic"] == "False" && Parse(fields["ImageBase"]) != 0)
            {
                printed.Add((Parse(fields["ImageBase"]), (long)Parse(fields["Size"]), Parse(fields["ModuleAddress"]), Parse(fields["AssemblyAddress"]), fields["Layout"]));
            }
        }

        // SOS prints an image once for each load context that loaded it.
        Assert.NotEmpty(printed);
        DumpModule[] managed = [.. report.Modules.Where(static m => m.InRuntimeList)];
        Assert.Equal(printed.CountBy(static p => p.ImageBase).OrderBy(static p => p.Key), managed.Select(static m => KeyValuePair.Create(Address(m.ImageBase), m.TimesLoaded)));
        Assert.All(managed, m => Assert.Contains((Address(m.ImageBase), m.Runtime!.SizeBytes, Address(m.Runtime.Address), Address(m.Runtime.AssemblyAddress ?? "0x0"), m.Runtime.Layout), printed));
        Assert.All(report.Modules.Where(static m => !m.InRuntimeList), static m => Assert.Equal(0, m.TimesLoaded));
    }

    [Theory]
    [MemberData(nameof(Cases))]
    public void Module_images_have_the_file_version_and_PDB_modules_v_prints(string id)
    {
        (string sos, string dump, _, string runtimeDirectory) = SosCase(id);
        ModuleReport report = Read(AnalysisJsonContext.Default.ModuleReport, "modules", dump, "--offline", "--image");
        string output = Sos(sos, dump, runtimeDirectory, ["modules -v"])[0];

        // modules -v: a block per module, "N path" and then "Name: value" lines; Version and PdbInfo are "<none>" when it reads none.
        Dictionary<ulong, ModuleImageInfo> images = report.Images.ToDictionary(i => Address(i.ImageBase));
        int compared = 0;
        foreach (string block in ModuleBlock().Split(output).Where(b => b.Contains("IsPEImage:       True", StringComparison.Ordinal)))
        {
            // PdbInfo comes once for each CodeView entry of the debug directory, which may name more than one PDB.
            ILookup<string, string> lines = ModuleField().Matches(block).ToLookup(m => m.Groups["name"].Value, m => m.Groups["value"].Value.Trim());
            Dictionary<string, string> fields = lines.ToDictionary(l => l.Key, l => l.First());
            // A part the dump lacks, with no file of the same build on this machine, is said to be missing, not read.
            if (!images.TryGetValue(Parse(fields["Address"]), out ModuleImageInfo? image) || image.Missing.Count > 0)
            {
                continue;
            }

            string where = $"{block.Split('\n')[0].Trim()} ({string.Join(" ", image.Notes)})";
            if (fields.TryGetValue("Version", out string? version) && version != "<none>")
            {
                Assert.True(version == image.Version?.FileVersion, $"{where}: modules -v prints version {version}, DumpMiner {image.Version?.FileVersion ?? "none"}.");
                compared++;
            }

            // On Windows dumps modules -v prints no PdbInfo line for some modules; "<none>" says the same.
            if (lines["PdbInfo"].Any(p => p != "<none>"))
            {
                string printedPdbs = string.Join(" | ", lines["PdbInfo"]);
                string expected = string.Join(" | ", image.Debug.Select(d => d.Pdb).OfType<PdbReference>().Select(pdb => $"{pdb.Signature} {pdb.Age}{(pdb.Portable ? " (portable)" : "")} {pdb.Path}"));
                Assert.True(printedPdbs == expected, $"{where}: modules -v prints PdbInfo {printedPdbs}, DumpMiner {expected}.");
                compared++;
            }
        }

        Assert.True(compared > 0, "modules -v printed no version or PDB of a module DumpMiner lists.");
        TestContext.Current.SendDiagnosticMessage($"{id}: {compared} versions and PDBs compared with modules -v.");
    }

    [Theory]
    [MemberData(nameof(Cases))]
    public void Delegates_call_the_methods_sos_names(string id)
    {
        (string sos, string dump, RuntimeSummary runtime, string runtimeDirectory) = SosCase(id);
        Assert.SkipWhen(
            runtime.Version is { } version && Version.Parse(version).Major >= 11,
            "dumpdelegate of this SOS lists no method for the delegates of .NET 11, whose invocation list moved to other fields.");
        using var session = DumpSession.Open(dump, cancellationToken: TestContext.Current.CancellationToken);
        // dumpdelegate of this SOS crashes on a delegate to a dynamic method, which DumpMiner leaves unnamed.
        ClrObject[] delegates = [.. session.Runtime!.Heap.EnumerateObjects()
            .Where(o => o is { IsValid: true, Type: { } type } && IsDelegate(type) && o.ReadObjectField("_methodBase").Type?.Name != "System.Reflection.Emit.DynamicMethod")];
        // Two of each delegate type, and the first two multicast delegates with every method of their invocation lists.
        ObjectReport[] reports = [.. delegates.GroupBy(d => d.Type!.MethodTable).SelectMany(g => g.Take(2)).Take(MaxDelegates)
            .Concat(delegates.Where(d => d.ReadObjectField(InvocationList(d.Type!)) is { IsValid: true, IsArray: true }).Take(2))
            .Select(d => ObjectReport.Read(session, d.Address, new ObjectOptions { MaxElements = 0 }, TestContext.Current.CancellationToken))];
        Assert.NotEmpty(reports);
        string[] outputs = Sos(sos, dump, runtimeDirectory, [.. reports.Select(r => $"dumpdelegate {r.Target!.Address}")]);

        foreach ((ObjectReport report, string output) in reports.Zip(outputs))
        {
            DelegateInvocations calls = report.Delegate!.Invocations;
            Assert.Equal(calls.Total, calls.Items.Count);
            // SOS names the delegate itself as the target of a static method that is bound to no argument, and lists the
            // methods of a multicast delegate last first. It prints "(unknown)" for a method it cannot name, as when a heap
            // dump of Windows lacks the stub the delegate calls through: then only the target is compared.
            (ulong Target, ulong? Method)[] sosRows = [.. DelegateRow().Matches(output)
                .Select(m => (Parse(m.Groups["target"].Value), m.Groups["method"].Value == UnknownMethod ? (ulong?)null : Parse(m.Groups["method"].Value))).Reverse()];
            (ulong Target, ulong Method)[] rows = [.. calls.Items.Select(i => (Address(i.Target?.Address ?? i.Delegate), i.Method?.MethodDesc is { } md ? Address(md) : 0UL))];
            Assert.True(
                sosRows.Length == rows.Length && sosRows.Zip(rows).All(r => r.First.Target == r.Second.Target && (r.First.Method ?? r.Second.Method) == r.Second.Method),
                $"{report.Target!.Address} ({report.Target.Type}): SOS printed\n{output}\nDumpMiner read\n{string.Join('\n', rows.Select(r => $"{r.Target:x16} {r.Method:x16}"))}");
        }
    }

    [Theory]
    [MemberData(nameof(Cases))]
    public void Struct_arrays_have_the_element_method_table_and_addresses_dumparray_prints(string id)
    {
        (string sos, string dump, _, string runtimeDirectory) = SosCase(id);
        using var session = DumpSession.Open(dump, cancellationToken: TestContext.Current.CancellationToken);
        // Two arrays of each struct type, such as the entries of a dictionary.
        ObjectReport[] reports = [.. session.Runtime!.Heap.EnumerateObjects()
            .Where(o => o is { IsValid: true, IsArray: true, Type.ComponentType: { IsValueType: true, IsEnum: false, ElementType: ClrElementType.Struct } } && o.AsArray().Length > 0)
            .GroupBy(o => o.Type!.MethodTable)
            .SelectMany(g => g.Take(2))
            .Take(MaxObjects)
            .Select(o => ObjectReport.Read(session, o.Address, new ObjectOptions { MaxElements = StructElements }, TestContext.Current.CancellationToken))];
        Assert.NotEmpty(reports);
        string[] outputs = Sos(sos, dump, runtimeDirectory, [.. reports.Select(r => $"dumparray -length {StructElements} {r.Target!.Address}")]);

        foreach ((ObjectReport report, string output) in reports.Zip(outputs))
        {
            ArrayElements elements = report.Elements!;
            Assert.Equal(Parse(ElementMethodTableLine().Match(output).Groups[1].Value), Address(elements.ElementMethodTable!));
            ulong[] printed = [.. ArrayElementLine().Matches(output).Select(m => Parse(m.Groups["address"].Value))];
            Assert.Equal(printed, elements.Items.Select(e => Address(e.Address!)));
        }
    }

    [Theory]
    [MemberData(nameof(Cases))]
    public void Thread_stacks_have_the_frames_and_source_lines_sos_prints(string id)
    {
        (string sos, string dump, _, string runtimeDirectory) = SosCase(id);
        // Neither looks a PDB up on a symbol server or in a symbol cache: both read the PDBs the build left on this machine.
        DirectoryInfo cache = Directory.CreateTempSubdirectory("dumpminer-sos-stack-");
        try
        {
            using var session = DumpSession.Open(dump, new DumpOpenOptions { Symbols = new() { Offline = true, CacheDirectory = cache.FullName } }, TestContext.Current.CancellationToken);
            string output = Sos(sos, dump, runtimeDirectory, ["setsymbolserver -disable", "clrstack -all"])[1];
            // SOS breaks the row of a method of a dynamic module with a warning before its name.
            string[] blocks = output.Replace("SOS Warning: Loading symbols for dynamic assemblies is not yet supported\n", string.Empty, StringComparison.Ordinal).Split("OS Thread Id: 0x")[1..];
            Assert.NotEmpty(blocks);
            int lines = 0;
            List<(ThreadFrame Frame, string Site)> callers = [];
            foreach (string block in blocks)
            {
                uint osThreadId = uint.Parse(block.AsSpan(0, block.IndexOf('\n', StringComparison.Ordinal)).Trim(), NumberStyles.HexNumber, CultureInfo.InvariantCulture);
                ClrThread thread = Assert.Single(session.Runtime!.Threads, t => t.IsAlive && t.OSThreadId == osThreadId);
                // clrstack lists no native frames.
                StackFrames read = StackReport.Read(session, thread.ManagedThreadId, new StackOptions { Top = 0 }, TestContext.Current.CancellationToken).Frames!;
                ThreadFrame[] frames = [.. read.Items.Where(f => f.Kind != FrameKind.Native)];
                Match[] rows = StackRow().Matches(block).ToArray();
                int missed = CalledWithoutAMark(read).Count();
                bool endsAtUnnamedCode = missed > 0 || read.Items is [.., { UnwindNote: UnwindNote.ManagedCodeNotListed }];
                if (rows.Length > 0 && endsAtUnnamedCode && missed == frames.Length && rows.All(static r => r.Groups["site"].Value.StartsWith('[')))
                {
                    // Nor does DumpMiner get to what clrstack prints then, where a heap dump of Windows lacks the code in between.
                    Assert.True(session.Runtime.DataTarget.DataReader.TargetPlatform == System.Runtime.InteropServices.OSPlatform.Windows, block);
                    continue;
                }

                bool startsLater = missed > 0 && rows.Length + missed == frames.Length;
                if (startsLater)
                {
                    frames = frames[^rows.Length..];
                }

                // DumpMiner stops the walk of a stack that overflowed, and says so; clrstack prints every frame. The
                // frames read are the innermost of those clrstack prints.
                Assert.True(
                    read.TotalIsLowerBound ? rows.Length > frames.Length : rows.Length == frames.Length,
                    $"Thread {thread.ManagedThreadId}: SOS printed {rows.Length} frames, DumpMiner read {frames.Length}{(read.TotalIsLowerBound ? " and stopped" : string.Empty)}:\n{(rows.Length > 200 ? string.Join('\n', rows.Take(200).Select(r => r.Value.TrimEnd())) : block)}\n{string.Join('\n', read.Items.Take(200).Select(static f => $"{f.StackPointer} {f.InstructionPointer} {f.Kind} {f.Name}"))}");
                foreach ((Match row, ThreadFrame frame) in rows.Zip(frames))
                {
                    string site = row.Groups["site"].Value.TrimEnd();
                    // A frame of the runtime has no instruction of its own. SOS prints where its walk stood, which on the first
                    // row is where the thread stopped, also when it missed the managed code that called the native code there.
                    Assert.Equal(
                        (Parse(row.Groups["sp"].Value), Parse(row.Groups["ip"].Value)),
                        (Address(frame.StackPointer), Address((startsLater && row == rows[0] ? read.Items[0] : frame).InstructionPointer)));
                    if (frame.Kind == FrameKind.Runtime)
                    {
                        Assert.StartsWith($"[{frame.Name}: ", site, StringComparison.Ordinal);
                        continue;
                    }

                    // SOS names the class of the runtime's IL stubs "ILStubClass"; ClrMD names it "(dynamicClass)", and that of
                    // a stub that reads or writes an element of an array with several dimensions by the array's type.
                    int stub = frame.Name.LastIndexOf(".IL_STUB_Array_", StringComparison.Ordinal);
                    string name = frame.Name.StartsWith(DynamicClass, StringComparison.Ordinal) ? $"ILStubClass.{frame.Name[DynamicClass.Length..]}"
                        : stub > 0 ? $"ILStubClass{frame.Name[stub..]}"
                        : frame.Name;
                    // SOS names an explicit interface implementation as its metadata defines it, Type.Interface.Method;
                    // ClrMD names it Type.Method.
                    string expected = WithoutGenericArguments(name);
                    string printed = WithoutGenericArguments(site) is var plain && plain.IndexOf('(', StringComparison.Ordinal) is >= 0 and var open ? plain[..open] : plain;
                    int dot = expected.LastIndexOf('.');
                    Assert.True(
                        printed == expected || (dot > 0 && printed.StartsWith(expected[..(dot + 1)], StringComparison.Ordinal) && printed.EndsWith(expected[dot..], StringComparison.Ordinal)),
                        $"Thread {thread.ManagedThreadId}, frame {frame.Index}: SOS printed {site}, DumpMiner named {frame.Name}.");
                    // "[/src/Shop/Account.cs @ 28]" after the signature when SOS finds the line. When the runtime maps no IL
                    // to the instruction, as when a heap dump of Windows lacks the map of the code that replaced a loop that
                    // runs long, SOS takes IL offset 0 and prints the method's first line; DumpMiner prints none.
                    // A method whose own instruction the processor refused stands at that instruction. SOS reads the line of
                    // the one before it, as if the method had called, which can be another statement's or none. Of the first
                    // row it reads the line of the instruction itself, also when the method called native code: the next one's.
                    int position = Array.IndexOf(frames, frame);
                    bool otherLine = position > 0 ? frames[position - 1] is { Kind: FrameKind.Runtime, Name: "FaultingExceptionFrame" } : read.Items[0].Kind == FrameKind.Native;
                    Match line = SourceLine().Match(site);
                    bool agree = otherLine && (!line.Success || frame.Source is null || frame.Source.File == line.Groups["file"].Value) || (line.Success
                        ? frame.Source is { } source && source.File == line.Groups["file"].Value && source.Line == int.Parse(line.Groups["line"].Value, CultureInfo.InvariantCulture)
                            || frame is { Source: null, IlOffset: null, Method.MethodDesc: { } md } && FirstLine(session.Runtime!.GetMethodByHandle(Address(md))) == int.Parse(line.Groups["line"].Value, CultureInfo.InvariantCulture)
                        : frame.Source is null);
                    // A caller's line is that of the instruction before the one it returns to. The runtime's data access library
                    // can give SOS another instance of a generic method for the caller. When that instance's code begins later,
                    // SOS takes the line of the instruction it returns to: the next statement's. ip2md then tells both lines.
                    if (!agree && position > 0 && line.Success && frame.Source is not null && site.Contains("[[", StringComparison.Ordinal))
                    {
                        callers.Add((frame, site));
                        continue;
                    }

                    Assert.True(agree, $"Thread {thread.ManagedThreadId}, frame {frame.Index}: SOS printed {site}, DumpMiner read {frame.Source} at IL offset {frame.IlOffset}.");
                    lines += line.Success ? 1 : 0;
                }
            }

            string[] at = callers.Count == 0 ? [] : Sos(sos, dump, runtimeDirectory, ["setsymbolserver -disable", .. callers.SelectMany(static c => (string[])[$"ip2md {Address(c.Frame.InstructionPointer):x}", $"ip2md {Address(c.Frame.InstructionPointer) - 1:x}"])])[1..];
            foreach (((ThreadFrame frame, string site), string[] printed) in callers.Zip(at.Chunk(2)))
            {
                Match returnsTo = SourceFileLine().Match(printed[0]), calls = SourceFileLine().Match(printed[1]);
                Assert.True(
                    site.EndsWith($" [{returnsTo.Groups["file"].Value} @ {returnsTo.Groups["line"].Value}]", StringComparison.Ordinal)
                        && (frame.Source!.File, $"{frame.Source.Line}") == (calls.Groups["file"].Value, calls.Groups["line"].Value),
                    $"Frame {frame.Index}: SOS printed {site}, DumpMiner read {frame.Source} at IL offset {frame.IlOffset}. ip2md printed\n{printed[0]}\nand for the instruction before\n{printed[1]}");
                lines++;
            }

            // The corpus program's frames have lines: the comparison covers them.
            Assert.True(lines > 0, $"SOS printed no source line for {id}.");
        }
        finally
        {
            cache.Delete(recursive: true);
        }
    }

    // The managed frames of a thread that a dump stopped in native code which managed code calls without a frame of the runtime
    // on the stack, such as the function that reads the clock: they follow the native frames directly. DumpMiner finds them from
    // the native frames; SOS's clrstack and gcroot start at the first frame of the runtime, so they miss them.
    private static IEnumerable<ThreadFrame> CalledWithoutAMark(StackFrames frames) =>
        frames.Items is [{ Kind: FrameKind.Native }, ..] ? frames.Items.SkipWhile(static f => f.Kind == FrameKind.Native).TakeWhile(static f => f.Kind != FrameKind.Runtime).Where(static f => f.Kind == FrameKind.Managed) : [];

    [Theory]
    [MemberData(nameof(Cases))]
    public void Thread_stacks_have_the_arguments_and_locals_sos_prints(string id)
    {
        (string sos, string dump, _, string runtimeDirectory) = SosCase(id);
        using var session = DumpSession.Open(dump, new DumpOpenOptions { Symbols = new() { Offline = true } }, TestContext.Current.CancellationToken);
        string output = Sos(sos, dump, runtimeDirectory, ["setsymbolserver -disable", "clrstack -a -all"])[1];
        string[] blocks = output.Replace("SOS Warning: Loading symbols for dynamic assemblies is not yet supported\n", string.Empty, StringComparison.Ordinal).Split("OS Thread Id: 0x")[1..];
        Assert.NotEmpty(blocks);
        bool windows = session.Runtime!.DataTarget.DataReader.TargetPlatform == System.Runtime.InteropServices.OSPlatform.Windows;
        // Whether the dump lacks a method's IL, as the dump of a stack that overflowed can lack that of the methods that
        // recursed: the library reads which locals a method has from its IL header, so DumpMiner reads none, while SOS
        // reads the header from the module's file on this machine.
        Dictionary<string, bool> ilNotInDump = [];
        bool LacksIL(string methodDesc) =>
            ilNotInDump.TryGetValue(methodDesc, out bool lacks) ? lacks
            : ilNotInDump[methodDesc] = MethodReport.Read(session, Address(methodDesc)).IL is { Source: not Modules.ModuleFileSource.Dump };
        int compared = 0;
        int unread = 0;
        foreach (string block in blocks)
        {
            uint osThreadId = uint.Parse(block.AsSpan(0, block.IndexOf('\n', StringComparison.Ordinal)).Trim(), NumberStyles.HexNumber, CultureInfo.InvariantCulture);
            ClrThread thread = Assert.Single(session.Runtime!.Threads, t => t.IsAlive && t.OSThreadId == osThreadId);
            StackReport report = StackReport.Read(session, thread.ManagedThreadId, new StackOptions { Top = 0 }, TestContext.Current.CancellationToken);
            if (report.VariablesNote is not null)
            {
                // DumpMiner reads the variables of x64 dumps of .NET 5 and later only.
                Assert.True(report.Dump.Architecture != "X64" || report.VariablesNote.Contains("which it does not use for this dump", StringComparison.Ordinal), report.VariablesNote);
                Assert.All(report.Frames!.Items, f => Assert.Null(f.Arguments));
                continue;
            }

            Dictionary<(ulong, ulong), ThreadFrame> frames = report.Frames!.Items.Where(f => f.Kind == FrameKind.Managed)
                .ToDictionary(f => (Address(f.StackPointer), Address(f.InstructionPointer)));
            foreach ((ulong sp, ulong ip, string site, string[] parameters, string[] locals, bool cut) in SosVariables(block))
            {
                // SOS prints no variables for a frame of the runtime, "[InlinedCallFrame: ...]", which can stand at a
                // method's instruction.
                if (site.StartsWith('[') || !frames.TryGetValue((sp, ip), out ThreadFrame? frame))
                {
                    continue;
                }

                string where = $"Thread {thread.ManagedThreadId}, frame {frame.Index} {frame.Name}";
                if (frame.VariablesNote is FrameVariablesNote.VariablesNotRead)
                {
                    // SOS stops at the variable the library fails to read; DumpMiner reports none of the frame's.
                    Assert.Equal((null, null), (frame.Arguments, frame.Locals));
                    unread++;
                    continue;
                }

                // SOS prints the locals of the method for the wrapper that runtime async makes around it, whose code does not
                // have them; DumpMiner reads the wrapper's arguments alone.
                bool wrapper = frame.VariablesNote is FrameVariablesNote.AsyncWrapper;
                Assert.True(wrapper || frame.VariablesNote is null or FrameVariablesNote.LocalsNotRead, $"{where}: {frame.VariablesNote}");
                // SOS stops at a variable of a basic type, such as int, in a dump that lacks the runtime's table of them, as the
                // heap dumps that .NET 10 writes on Windows do.
                bool stopped = windows && id.Contains(".net10.0", StringComparison.Ordinal) && locals.Length == 0 && parameters.Length < frame.Arguments!.Count;
                unread += stopped ? 1 : 0;
                Assert.True(stopped || parameters.Length == frame.Arguments!.Count, $"{where}: SOS printed {parameters.Length} parameters, DumpMiner read {frame.Arguments!.Count}:\n{string.Join('\n', parameters)}");
                // SOS stops at a local it fails to read, as at some of a method the runtime itself runs as async
                // (MethodImplOptions.Async), and prints those before it.
                Assert.True(
                    stopped || (wrapper ? frame.Locals is null
                        : cut ? locals.Length < (frame.Locals?.Count ?? 0)
                        : locals.Length == (frame.Locals?.Count ?? 0) || frame is { VariablesNote: FrameVariablesNote.LocalsNotRead, Method.MethodDesc: { } md } && LacksIL(md)),
                    $"{where}: SOS printed {locals.Length} locals{(cut ? " and stopped" : string.Empty)}, DumpMiner read {frame.Locals?.Count}:\n{string.Join('\n', locals)}");
                foreach ((string line, FrameVariable variable) in parameters.Zip(frame.Arguments))
                {
                    Match parameter = SosParameter().Match(line);
                    // On a Windows heap dump SOS can name a parameter that the library reads no name for in DumpMiner.
                    // A method emitted at run time (no module, as for hostile-names) can define a parameter without a
                    // name: SOS then prints an empty name, or a stray one ("a" in one Linux run), and DumpMiner none.
                    Assert.True(
                        parameter.Groups["name"].Value == (variable.Name ?? string.Empty) || variable.Name is null && (windows || frame.Module is null),
                        $"{where}: SOS printed {line}, DumpMiner read {variable}");
                    AssertSame(where, line, parameter, variable);
                }

                foreach ((string line, FrameVariable variable) in locals.Zip(frame.Locals ?? []))
                {
                    AssertSame(where, line, SosLocal().Match(line), variable);
                }

                compared += parameters.Length + locals.Length;
            }
        }

        // A program without threads of its own has so few frames that SOS can stop at the first variable of each.
        Assert.True(compared > 0 || unread > 0, $"SOS printed no variables for {id}:\n{string.Join('\n', output.Split('\n').Take(80))}");

        // SOS prints a variable's home when it has one place, then its first 1, 2, 4 or 8 bytes as a number.
        static void AssertSame(string where, string line, Match sos, FrameVariable variable)
        {
            string value = sos.Groups["value"].Value;
            bool available = value.StartsWith("0x", StringComparison.Ordinal);
            Assert.True(available == variable.Available, $"{where}: SOS printed {line}, DumpMiner read {variable}");
            if (!available)
            {
                return;
            }

            string location = sos.Groups["location"].Value;
            Assert.True(
                location switch
                {
                    "" => variable.Home is null,
                    "<CLR reg>" => variable is { Home: null, InRegister: true },
                    _ => variable.Home is { } home && Address(home) == Address(location),
                },
                $"{where}: SOS printed {line}, DumpMiner read {variable}");
            ulong printed = Address(value);
            if (variable.Type == "System.Boolean")
            {
                // SOS prints the slot or register the byte lives in; any byte but 0 is true.
                Assert.True(((byte)printed != 0) == (variable.Value == "true"), $"{where}: SOS printed {line}, DumpMiner read {variable}");
            }
            else if (Bits(variable) is { } bits)
            {
                // One side can hold more bytes than the other: a negative number sign-extended, or SOS's whole slot,
                // whose bytes past the value's are whatever the slot held before, also under a negative number.
                Assert.True(
                    printed == bits || printed == (uint)bits || printed == (ushort)bits || printed == (byte)bits || (uint)printed == bits || (ushort)printed == bits || (byte)printed == bits
                        || ((long)bits == (int)bits && (uint)printed == (uint)bits) || ((long)bits == (short)bits && (ushort)printed == (ushort)bits) || ((long)bits == (sbyte)bits && (byte)printed == (byte)bits),
                    $"{where}: SOS printed {line}, DumpMiner read {variable}");
            }
        }
    }

    // The frames of a thread block of clrstack -a, with the lines under PARAMETERS and LOCALS, and whether SOS stopped
    // listing the locals: it does at the first one it fails to read, on a line of the indent alone, where a frame's lines
    // otherwise end with an empty line.
    private static IEnumerable<(ulong Sp, ulong Ip, string Site, string[] Parameters, string[] Locals, bool LocalsCut)> SosVariables(string block)
    {
        (ulong Sp, ulong Ip, string Site, List<string> Parameters, List<string> Locals)? frame = null;
        List<string>? section = null;
        bool cut = false;
        foreach (string line in block.Split('\n'))
        {
            if (StackRow().Match(line) is { Success: true } row)
            {
                if (frame is { } done)
                {
                    yield return (done.Sp, done.Ip, done.Site, [.. done.Parameters], [.. done.Locals], cut);
                }

                frame = (Parse(row.Groups["sp"].Value), Parse(row.Groups["ip"].Value), row.Groups["site"].Value, [], []);
                section = null;
                cut = false;
            }
            else if (frame is { } current)
            {
                string trimmed = line.Trim();
                cut |= section == current.Locals && line == VariableIndent;
                section = trimmed == "PARAMETERS:" ? current.Parameters
                    : trimmed == "LOCALS:" ? current.Locals
                    : trimmed.Length == 0 ? null
                    : section;
                if (trimmed is not ("PARAMETERS:" or "LOCALS:" or ""))
                {
                    section?.Add(trimmed);
                }
            }
        }

        if (frame is { } last)
        {
            yield return (last.Sp, last.Ip, last.Site, [.. last.Parameters], [.. last.Locals], cut);
        }
    }

    // A variable's value as SOS prints it: a reference's address, a value's bits; null for a struct, whose first bytes
    // SOS prints only when its size is 1, 2, 4 or 8.
    private static ulong? Bits(FrameVariable variable) => variable switch
    {
        { Kind: ObjectValueKind.Reference } => variable.Address is { } address ? Address(address) : 0,
        { Kind: ObjectValueKind.Struct, Value: { } pointer } => Address(pointer),
        { Kind: ObjectValueKind.Value, Value: { } value } => value switch
        {
            "true" => 1,
            "false" => 0,
            _ when value.StartsWith("0x", StringComparison.Ordinal) => Address(value),
            _ when value.StartsWith("U+", StringComparison.Ordinal) => ulong.Parse(value.AsSpan(2), NumberStyles.HexNumber, CultureInfo.InvariantCulture),
            [var c] when !char.IsAsciiDigit(c) => c,
            _ when variable.Type == "System.Single" => BitConverter.SingleToUInt32Bits(float.Parse(value, CultureInfo.InvariantCulture)),
            _ when variable.Type == "System.Double" => BitConverter.DoubleToUInt64Bits(double.Parse(value, CultureInfo.InvariantCulture)),
            _ when value.StartsWith('-') => (ulong)long.Parse(value, CultureInfo.InvariantCulture),
            _ => ulong.Parse(value, CultureInfo.InvariantCulture),
        },
        _ => null,
    };

    [Theory]
    [MemberData(nameof(Cases))]
    public void Methods_have_the_versions_of_code_and_the_exception_clauses_sos_prints(string id)
    {
        (string sos, string dump, _, string runtimeDirectory) = SosCase(id);
        using var session = DumpSession.Open(dump, cancellationToken: TestContext.Current.CancellationToken);
        // A frame of each method of the stacks, those whose code has the most clauses first.
        MethodReport[] reports = [.. session.Runtime!.Threads
            .SelectMany(static t => t.EnumerateStackTrace().Take(1000))
            .Where(static f => f.Kind == ClrStackFrameKind.ManagedMethod && f.Method is not null && f.InstructionPointer != 0)
            .DistinctBy(static f => f.Method!.MethodDesc)
            .Select(f => MethodReport.Read(session, f.InstructionPointer))
            .OrderByDescending(static r => r.NativeExceptionClauses?.Count ?? 0)
            .Take(MaxMethods)];
        Assert.NotEmpty(reports);
        // A dump can lack the clauses, as heap dumps of Windows and macOS can: SOS's ehinfo then fails, and with it
        // every command of its run, so it is asked for those of the first such method alone.
        MethodReport[] withClauses = [.. reports.Where(static r => r.NativeExceptionClauses is not null)];
        MethodReport? lacking = reports.FirstOrDefault(static r => r.NativeExceptionClauses is null && r.Code.Count > 0);
        if (lacking is not null)
        {
            Assert.Equal("The dump lacks the exception handling clauses the runtime keeps of the method's native code.", lacking.NativeExceptionClausesNote);
            Assert.Contains("Failed to perform EHInfo traverse", SosFailure(sos, dump, runtimeDirectory, $"ehinfo {lacking.Address}"), StringComparison.Ordinal);
        }

        // gcinfo reads the GC information of the code it is given, the code the report describes; ehinfo that of the
        // method's current code whatever address it is given. A report without that code has no header by design.
        MethodReport[] described = [.. reports.Where(static r => r.Code.Count > 0)];
        string[] gcInfos = described.Length == 0 ? [] : Sos(sos, dump, runtimeDirectory, [.. described.Select(static r => $"gcinfo {r.Code[0].Start}")]);
        string[] outputs = withClauses.Length == 0 ? [] : Sos(sos, dump, runtimeDirectory, [.. withClauses.Select(static r => $"ehinfo {r.Address}")]);
        int stopPoints = 0;
        foreach ((MethodReport report, string gcInfo) in described.Zip(gcInfos))
        {
            // gcinfo: "GC info 00007F3DDFC78160", then "Code size: 9c" among the header's fields.
            Assert.Equal(
                GCInfoLine().Match(gcInfo) is { Success: true } line ? Parse(line.Groups[1].Value) : null,
                report.CodeHeader is { } header ? Address(header.GCInfo) : (ulong?)null);
            if (report.CodeHeader?.StopPoints is not { } stops)
            {
                continue;
            }

            // Then "00000032 is a safepoint:" for each safe point, the return address also where the runtime stores the byte
            // before it, as versions up to 3 do. An interruptible range starts at "00000033 interruptible" and ends at "00000233 not
            // interruptible"; ranges that touch print as one.
            string method = report.Method!.Name;
            Assert.Equal(
                [.. SafePointRow().Matches(gcInfo).Select(static m => (uint)Parse(m.Groups[1].Value))],
                stops.SafePoints.Select(p => CodeOffset(report, p)).ToArray());
            uint[] transitions = [.. InterruptibleRow().Matches(gcInfo).Select(static m => (uint)Parse(m.Groups[1].Value))];
            uint[] ranges = MergeTouching([.. stops.InterruptibleRanges.SelectMany(r => new[] { CodeOffset(report, r.Start), CodeOffset(report, r.End) })]);
            Assert.True(transitions.SequenceEqual(ranges), $"{method}: SOS prints the transitions [{string.Join(' ', transitions.Select(static t => t.ToString("x")))}], DumpMiner read the ranges [{string.Join(' ', stops.InterruptibleRanges.Select(static r => $"{r.Start}-{r.End}"))}]:\n{gcInfo}");
            stopPoints += stops.SafePoints.Count + stops.InterruptibleRanges.Count;
        }

        Assert.True(stopPoints > 0 || described.All(static r => r.CodeHeader?.StopPoints is null), $"No method of the stacks of {id} has a safe point or an interruptible range to compare.");

        int clauses = 0;
        foreach ((MethodReport report, string output) in withClauses.Zip(outputs))
        {
            string method = report.Method!.Name;
            // dumpmd's version history lists the code the method started with last, the report first.
            (ulong, string)[] printed = [.. CodeVersionRow().Matches(output).Select(static m => (Parse(m.Groups["start"].Value), m.Groups["tier"].Value)).Where(static v => v.Item1 != 0)];
            Assert.Equal(
                printed.Length == 0 ? printed : [printed[^1], .. printed[..^1]],
                report.CodeVersions!.Select(static v => (Address(v.Start), SosTier(v.Tier))));
            Match[] handlers = HandlerRows().Matches(output).ToArray();
            IReadOnlyList<NativeExceptionClause> native = report.NativeExceptionClauses!;
            Assert.True(handlers.Length == native.Count, $"{method}: SOS printed {handlers.Length} clauses, DumpMiner read {native.Count}:\n{output}");
            foreach ((Match row, NativeExceptionClause clause) in handlers.Zip(native))
            {
                Assert.Equal(row.Groups["kind"].Value, clause.Kind switch
                {
                    ExceptionClauseKind.Catch => "TYPED",
                    ExceptionClauseKind.Filter => "FILTER",
                    ExceptionClauseKind.Finally => "FINALLY",
                    ExceptionClauseKind.Fault => "FAULT",
                    _ => "UNKNOWN",
                });
                Assert.Equal(
                    (Pointer(row, "tryStart"), Pointer(row, "tryEnd"), Pointer(row, "handlerStart"), Pointer(row, "handlerEnd"), row.Groups["filter"].Success ? Pointer(row, "filter") : (ulong?)null),
                    (Address(clause.TryStart), Address(clause.TryEnd), Address(clause.HandlerStart), Address(clause.HandlerEnd), clause.FilterStart is { } filter ? Address(filter) : null));
                Assert.Equal(row.Groups["copy"].Success, clause.Duplicate);
                // SOS writes "..." for a handler of every exception, and "[*]" for one without a token, which catches
                // System.Exception. It cannot name a type the module only refers to, nor one that the runtime's own code
                // catches, which has no IL here: it writes what it named last, whole or in part, or nothing.
                bool named = report.IL is { } il && !il.ExceptionClauses.Any(c => c.CatchType?.EndsWith($"]{clause.CatchType}", StringComparison.Ordinal) == true);
                if (named && row.Groups["type"] is { Success: true, Value: var type })
                {
                    Assert.Equal(type == "[*]" ? "System.Exception" : WithoutGenericArguments(type), clause.CatchesAll ? "..." : WithoutGenericArguments(clause.CatchType!));
                }

                clauses++;
            }
        }

        Assert.True(clauses > 0 || lacking is not null || reports.All(static r => r.Code.Count == 0 || r.IL is { ExceptionClauses.Count: 0 }), $"No method of the stacks of {id} has an exception clause to compare.");

        static ulong Pointer(Match row, string group) => Parse(row.Groups[group].Value.Replace("`", string.Empty, StringComparison.Ordinal));
    }

    // The offset of an address in a method's code, its rarely run part counted as if it followed the rest at once, as
    // the GC information counts it.
    private static uint CodeOffset(MethodReport report, string address)
    {
        ulong at = Address(address);
        ulong hotSize = report.Code[0].SizeBytes;
        foreach (CodeRegion region in report.Code)
        {
            ulong start = Address(region.Start);
            if (at >= start && at <= start + region.SizeBytes)
            {
                return checked((uint)(region == report.Code[0] ? at - start : hotSize + (at - start)));
            }
        }

        throw new Xunit.Sdk.XunitException($"{address} is outside the code of {report.Method?.Name}.");
    }

    // The starts and ends of ranges, with an end and the next start that are the same left out, as one range.
    private static uint[] MergeTouching(uint[] bounds)
    {
        var merged = new List<uint>();
        for (int i = 0; i < bounds.Length; i += 2)
        {
            if (merged.Count > 0 && merged[^1] == bounds[i])
            {
                merged[^1] = bounds[i + 1];
            }
            else
            {
                merged.AddRange(bounds[i], bounds[i + 1]);
            }
        }

        return [.. merged];
    }

    // SOS's names of the tiers.
    private static string SosTier(CodeTier? tier) => tier switch
    {
        CodeTier.MinOpts => "MinOptJitted",
        CodeTier.Optimized => "Optimized",
        CodeTier.QuickJitted => "QuickJitted",
        CodeTier.QuickJittedInstrumented => "QuickJitted + Instrumented",
        CodeTier.Tier1 => "OptimizedTier1",
        CodeTier.Tier1Instrumented => "OptimizedTier1 + Instrumented",
        CodeTier.Tier1Osr => "OptimizedTier1OSR",
        CodeTier.ReadyToRun => "ReadyToRun",
        _ => "Unknown Tier",
    };

    // dotnet-dump reads dumps of .NET only, and needs the DAC of the very build that wrote the dump: the corpus is
    // written on the machine that tests it, so the runtime's own directory holds it.
    private static (string Sos, string Dump, RuntimeSummary Runtime, string RuntimeDirectory) SosCase(string id)
    {
        string? sos = Environment.GetEnvironmentVariable(Variable);
        Assert.SkipWhen(string.IsNullOrEmpty(sos), $"Set {Variable} to a dotnet-dump executable to compare with SOS.");
        string dump = CorpusDump(id);
        DumpInfo info = Read(AnalysisJsonContext.Default.DumpInfo, "info", dump, "--offline");
        RuntimeSummary runtime = Assert.Single(info.Dump.Runtimes);
        Assert.SkipWhen(runtime.Kind != RuntimeKind.Core, $"{id} is a dump of {runtime.Kind}, which dotnet-dump does not read.");
        string runtimeDirectory = Path.GetDirectoryName(runtime.RuntimeModulePath)!;
        Assert.SkipUnless(Directory.Exists(runtimeDirectory), $"The runtime of {id} is not installed in {runtimeDirectory}.");
        return (sos, dump, runtime, runtimeDirectory);
    }

    private static bool RunsUnreadMethodOnLinux(string dump)
    {
        using var session = DumpSession.Open(dump, cancellationToken: TestContext.Current.CancellationToken);
        return session.Runtime!.DataTarget.DataReader.TargetPlatform == System.Runtime.InteropServices.OSPlatform.Linux
            && session.Runtime.Threads.Any(static t => t.EnumerateStackTrace().Any(static f => f is { Kind: ClrStackFrameKind.ManagedMethod, Method: null }));
    }

    private static bool ThrowsException(string dump)
    {
        using var session = DumpSession.Open(dump, new DumpOpenOptions { Symbols = new() { Offline = true } }, TestContext.Current.CancellationToken);
        return Stacks(session).Any(static s => s.RootsNote == StackRootsNote.ExceptionDispatch);
    }

    // The stack of each live thread, every frame of it.
    private static StackReport[] Stacks(DumpSession session) =>
        [.. session.Runtime!.Threads.Where(t => t.IsAlive && t.OSThreadId != 0)
            .Select(t => StackReport.Read(session, t.ManagedThreadId, new StackOptions { Top = 0 }, TestContext.Current.CancellationToken))];

    private static bool IsDelegate(ClrType type)
    {
        for (ClrType? baseType = type.BaseType; baseType is not null; baseType = baseType.BaseType)
        {
            if (baseType.Name == "System.MulticastDelegate")
            {
                return true;
            }
        }

        return false;
    }

    // Up to .NET 10 the invocation list of a multicast delegate.
    private static string InvocationList(ClrType type) => type.GetFieldByName("_invocationList") is null ? "_helperObject" : "_invocationList";

    // syncblk: one row per held monitor: Index SyncBlock MonitorHeld Recursion, then the owner's Thread address, OS
    // thread ID and debugger thread number, then the object and its type. Recursion counts every entry: 1 is once.
    private static void AssertSameMonitors(string output, bool heldInScenario, Func<string, ObjectReport> read)
    {
        Match[] rows = SyncBlockRow().Matches(output).ToArray();
        foreach (Match row in rows)
        {
            ObjectReport report = read($"0x{row.Groups["object"].Value}");
            ObjectHeader header = report.Header!;
            Assert.Equal(HeaderContent.SyncBlock, header.Content);
            Assert.Equal(int.Parse(row.Groups["index"].Value, CultureInfo.InvariantCulture), header.SyncBlockIndex);
            ObjectMonitor monitor = Assert.IsType<ObjectMonitor>(header.Monitor);
            Assert.Equal(int.Parse(row.Groups["recursion"].Value, CultureInfo.InvariantCulture), monitor.Acquisitions);
            Assert.Equal(uint.Parse(row.Groups["os"].Value, NumberStyles.HexNumber, CultureInfo.InvariantCulture), monitor.Owner?.OSThreadId);
        }

        if (heldInScenario)
        {
            Assert.NotEmpty(rows);
        }
    }

    // Scenarios that hold monitors while the dump is written, so the comparison is not empty there: batch-in-progress
    // holds one that no thread waits for in a sync block. Others may hold some too, such as a finalizer waiting for a lock.
    private static bool HoldsMonitors(string id) => id.Split('.')[0] is "deadlock" or "busy-lock" or "deadlock-three-way" or "batch-in-progress";

    // dumpmt: the type's token and the file of its module.
    private static void AssertSameType(ObjectReport report, string output)
    {
        string[] lines = output.Split('\n');
        string Field(string name) => lines.Single(l => l.StartsWith($"{name}:", StringComparison.Ordinal))[(name.Length + 1)..].Trim();
        int token = unchecked((int)ulong.Parse(Field("mdToken"), NumberStyles.HexNumber, CultureInfo.InvariantCulture));
        Assert.Equal((token & 0xFFFFFF) == 0 ? null : $"0x{token:x8}", report.TypeToken);
        string file = Field("File");
        Assert.Equal(file[(file.LastIndexOfAny(['/', '\\']) + 1)..], report.TypeModule);
    }

    // dumpobj: the method table and size, and each instance field's token and offset, and the name as stored and the
    // declared type's method table of the field of that token. The fields of a struct held inline are listed by their
    // own tokens, so a struct field SOS prints is found by its offset, where its first field starts, and in the structs,
    // with the struct's address as its value.
    private static void AssertSameObject(ObjectReport report, string output)
    {
        Assert.Equal(Address(report.MethodTable!), Parse(MethodTableLine().Match(output).Groups[1].Value));
        Assert.Equal(report.Target!.Size, long.Parse(SizeLine().Match(output).Groups[1].Value, CultureInfo.InvariantCulture));
        Match[] fields = InstanceField().Matches(output).ToArray();
        // A string's or an array's own fields are its length and contents, which DumpMiner shows as its text or elements.
        Assert.True(report.Fields is not [_, ..] || fields.Length > 0, output);
        foreach (Match field in fields)
        {
            int offset = int.Parse(field.Groups["offset"].Value, NumberStyles.HexNumber, CultureInfo.InvariantCulture);
            string token = $"0x{field.Groups["token"].Value}";
            // A token is unique in its module only: a field the type declares and one a base type of another module
            // declares, or one of a struct held inline, can share it.
            ObjectField[] sameToken = [.. report.Fields!.Where(f => f.Token == token)];
            Assert.Contains(sameToken.Length > 0 ? sameToken : report.Fields!, f => f.Offset == offset);
            ulong methodTable = Parse(field.Groups["mt"].Value);
            if (sameToken.FirstOrDefault(f => f.Offset == offset && !f.Name.Contains('.', StringComparison.Ordinal)) is { } same)
            {
                Assert.Equal(field.Groups["name"].Value, same.StoredName ?? same.Name);
                if (same.TypeMethodTable is { } declared && methodTable != 0)
                {
                    Assert.Equal(methodTable, Address(declared));
                }
            }

            if (report.Structs?.FirstOrDefault(s => s.Token == token && s.Offset == offset && !s.Name.Contains('.', StringComparison.Ordinal)) is { } held)
            {
                Assert.Equal(field.Groups["name"].Value, held.StoredName ?? held.Name);
                Assert.Equal(Parse(field.Groups["value"].Value), Address(held.Address));
                if (held.TypeMethodTable is { } declared && methodTable != 0)
                {
                    Assert.Equal(methodTable, Address(declared));
                }
            }
        }
    }

    // gchandles: Handle Type Object Size [Data] Type, where Data is a dependent handle's dependent object or 0, and a
    // weak interior pointer handle's data: the address of the pointer it keeps up to date. The Type column holds 11
    // characters ("WeakInterio").
    private static void AssertSameHandles(HandleReport report, string output)
    {
        var printed = new List<(ulong Handle, string Kind, ulong Object, long Size, ulong? Data)>();
        foreach (string line in output.Split('\n'))
        {
            string[] parts = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (parts is [var handle, var kind, var target, var size, ..] && Hex64().IsMatch(handle) && Hex64().IsMatch(target) && long.TryParse(size, CultureInfo.InvariantCulture, out long bytes))
            {
                ulong? data = parts.Length > 4 && Hex64().IsMatch(parts[4]) ? ulong.Parse(parts[4], NumberStyles.HexNumber, CultureInfo.InvariantCulture) : null;
                printed.Add((Parse(handle), kind, Parse(target), bytes, data));
            }
        }

        Assert.NotEmpty(printed);
        var listed = report.Handles!.Items
            .Select(h => (Address(h.Address), h.Kind.ToString() is { Length: > 11 } kind ? kind[..11] : h.Kind.ToString(), Address(h.Target?.Address ?? "0x0"), h.TargetSize ?? 0, h.Kind switch
            {
                GCHandleKind.Dependent => Address(h.Dependent?.Address ?? "0x0"),
                GCHandleKind.WeakInteriorPointer => Address(h.Slot?.DataValue ?? "0x0"),
                _ => (ulong?)null,
            }))
            .ToList();
        Assert.Equal(printed.Order(), listed.Order());
    }

    // finalizequeue: each heap's "Ready for finalization N objects", then every finalizable object by address and size.
    private static void AssertSameFinalizationQueues(FinalizerQueueReport report, string output)
    {
        long ready = ReadyLine().Matches(output).Sum(m => long.Parse(m.Groups[1].Value, NumberStyles.AllowThousands, CultureInfo.InvariantCulture));
        int start = output.IndexOf("Statistics for all finalizable objects", StringComparison.Ordinal);
        int end = output.IndexOf("Statistics:", start + 1, StringComparison.Ordinal);
        Assert.True(start >= 0 && end > start, output);
        var printed = new List<(ulong Address, long Size)>();
        foreach (string line in output[start..end].Split('\n'))
        {
            if (line.Split(' ', StringSplitOptions.RemoveEmptyEntries) is [var address, var methodTable, var size] && HexAddress().IsMatch(address) && HexAddress().IsMatch(methodTable))
            {
                printed.Add((Parse(address), long.Parse(size, CultureInfo.InvariantCulture)));
            }
        }

        Assert.Equal(ready, report.Ready);
        Assert.Equal(printed.Order(), report.Objects!.Items.Select(o => (Address(o.Address), o.Size)).Order());

        // Each heap's ranges: "Ready for finalization" spans the critical and the other ready objects. SOS reads the
        // generations' ranges from the fill pointers as if there were no pinned object heap part, so on .NET 5 and later
        // its "generation N" is another part than DumpMiner's of that name: only the ranges are compared.
        MatchCollection headers = HeapHeader().Matches(output[..start]);
        (string Text, int Heap)[] heaps = headers.Count == 0 ? [(output[..start], 0)]
            : [.. headers.Select((h, i) => (output[h.Index..(i + 1 < headers.Count ? headers[i + 1].Index : start)], int.Parse(h.Groups["heap"].Value, CultureInfo.InvariantCulture)))];
        Assert.Equal(report.Queues!.Count, heaps.Length);
        foreach ((string text, int heap) in heaps)
        {
            FinalizationQueueRange[] parts = [.. report.Queues.Single(q => q.Heap == heap).Parts];
            Match range = ReadyRange().Match(text);
            Assert.True(range.Success, text);
            Assert.Equal(
                (Parse(range.Groups["start"].Value), Parse(range.Groups["end"].Value)),
                (Address(parts.Single(p => p.Part == FinalizationQueuePart.ReadyCritical).Start), Address(parts.Single(p => p.Part == FinalizationQueuePart.Ready).End)));
            Assert.All(GenerationRange().Matches(text), m => Assert.Contains(
                (Parse(m.Groups["start"].Value), Parse(m.Groups["end"].Value)),
                parts.Select(p => (Address(p.Start), Address(p.End)))));
        }
    }

    // eeheap -gc: under each heap's header, one row per segment: segment begin allocated committed and their sizes.
    private static void AssertSameSegments(SegmentReport report, string output)
    {
        var printed = new List<(ulong Segment, string Kind, ulong Begin, ulong Allocated, ulong Committed)>();
        string kind = "";
        foreach (string line in output.Split('\n'))
        {
            string text = line.Trim();
            kind = text switch
            {
                "generation 0:" => "Gen0",
                "generation 1:" => "Gen1",
                "generation 2:" => "Gen2",
                "Large object heap" => "Large",
                "Pinned object heap" => "Pinned",
                "NonGC heap" => "Frozen",
                _ => kind,
            };
            if (text.Split(' ', StringSplitOptions.RemoveEmptyEntries) is [var segment, var begin, var allocated, var committed, ..]
                && new[] { segment, begin, allocated, committed }.All(t => HexAddress().IsMatch(t)))
            {
                printed.Add((Parse(segment), kind, Parse(begin), Parse(allocated), Parse(committed)));
            }
        }

        Assert.NotEmpty(printed);
        Assert.Equal(
            printed.Order(),
            report.Segments.Items.Select(s => (Address(s.Address), s.Kind.ToString(), Address(s.Start), Address(s.Allocated), Address(s.Committed))).Order());
    }

    // pe: the exception's type, message, HRESULT and inner exception, and the frames of the stack it was thrown through. pe
    // leaves out, without a word, a frame whose method the data access library does not describe, as in some heap dumps of
    // .NET 10 on Windows. ClrMD asks the library the same and has no method for it. DumpMiner lists it.
    private static void AssertSameException(ExceptionEntry exception, IReadOnlyList<Frame> listed, ClrMethod?[] recorded, string output)
    {
        string[] lines = output.Split('\n');
        string Field(string name) => lines.Single(l => l.StartsWith($"{name}:", StringComparison.Ordinal))[(name.Length + 1)..].Trim();
        string[][] frames = [.. lines.Select(l => l.Split(' ', StringSplitOptions.RemoveEmptyEntries)).Where(p => p is [var sp, var ip, _, ..] && Hex64().IsMatch(sp) && Hex64().IsMatch(ip))];

        Assert.Equal(exception.Type, Field("Exception type"));
        // A message can have more than one line, and end with the end of one.
        string message = MessageText().Match(output.ReplaceLineEndings("\n")).Groups[1].Value;
        Assert.Equal((exception.Message ?? "<none>").ReplaceLineEndings("\n"), message);
        Assert.Equal(unchecked((uint)exception.HResult), uint.Parse(Field("HResult"), NumberStyles.HexNumber, CultureInfo.InvariantCulture));
        // "<none>", or "System.IO.IOException, Use printexception 00007FA3302EBE50 to see more."
        string inner = Field("InnerException");
        Assert.Equal(inner.StartsWith('<') ? null : Parse(InnerAddress().Match(inner).Groups[1].Value), exception.InnerException is { } address ? Address(address) : (ulong?)null);
        Assert.Equal(listed.Count == 0 ? null : listed[0], exception.ThrowSite);
        int printed = 0;
        foreach ((Frame frame, ClrMethod? method) in listed.Zip(recorded))
        {
            if (printed < frames.Length && IsPrinted(frame, method, frames[printed]))
            {
                printed++;
                continue;
            }

            Assert.True(method is null, $"pe does not print {frame.Name} of {frame.Module} at {frame.InstructionPointer}, but ClrMD reads its method:\n{output}");
        }

        Assert.True(printed == frames.Length || listed.Count < exception.FrameCount, $"DumpMiner does not list frame {printed} of pe:\n{output}");
    }

    private static bool IsPrinted(Frame frame, ClrMethod? method, string[] printed)
    {
        // pe prints the address the runtime recorded: for a call, its return address, which ClrMD moves back a byte into
        // the call unless the runtime already did, so that it is always in the frame's own method. A method that threw
        // while the runtime prepared it, as one whose IL the JIT rejected, has no code, and the address is 0.
        ulong at = Parse(printed[1]);
        ulong ip = Address(frame.InstructionPointer);
        // "Module!Type.Method(...)+0x29": the module's file name on Linux and macOS, without its extension on Windows.
        string site = string.Join(' ', printed[2..]);
        int bang = site.IndexOf('!', StringComparison.Ordinal);
        if (ip > at || at - ip > 1 || (frame.Module is not null && (bang <= 0 || WithoutExtension(frame.Module) != WithoutExtension(site[..bang]))))
        {
            return false;
        }

        string whole = site[(bang + 1)..(site.LastIndexOf("+0x", StringComparison.Ordinal) is > 0 and var offset ? offset : site.Length)];
        string name = WithoutGenericArguments(whole);
        // The type and the dot after it, where ClrMD tells the method's own name.
        string type = WithoutGenericArguments(method is { Name: { } own } ? frame.Name[..^own.Length] : frame.Name);
        return whole.Length == CutName
            ? name.StartsWith(type, StringComparison.Ordinal) || type.StartsWith(name, StringComparison.Ordinal)
            : name.StartsWith(WithoutGenericArguments($"{frame.Name}("), StringComparison.Ordinal)
                // ClrMD leaves the interface out of the name of a generic type's method that implements one explicitly.
                || (method is { Name: { } last } && name.StartsWith(type, StringComparison.Ordinal) && name.Contains(WithoutGenericArguments($".{last}("), StringComparison.Ordinal));
    }

    private static string WithoutExtension(string? module) =>
        module is not null && (module.EndsWith(".dll", StringComparison.OrdinalIgnoreCase) || module.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) ? module[..^4] : module ?? string.Empty;

    // Runs the commands in one session, each after a setclrpath, whose line splits the output.
    // What dotnet-dump prints when its one command fails.
    private static string SosFailure(string sos, string dump, string runtimeDirectory, string command)
    {
        var start = new ProcessStartInfo(sos) { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
        foreach (string argument in (string[])["analyze", dump, "--command", $"setclrpath \"{runtimeDirectory}\"", "--command", command, "--command", "exit"])
        {
            start.ArgumentList.Add(argument);
        }

        using Process process = Process.Start(start)!;
        Task<string> error = process.StandardError.ReadToEndAsync(TestContext.Current.CancellationToken);
        string output = process.StandardOutput.ReadToEnd();
        Assert.True(process.WaitForExit(TimeSpan.FromMinutes(5)), "dotnet-dump did not finish in 5 minutes.");
        Assert.True(process.ExitCode != 0, $"dotnet-dump did not fail: {output}");
        return $"{error.Result}\n{output}";
    }

    private static string[] Sos(string sos, string dump, string runtimeDirectory, string[] commands)
    {
        // Quoted: on Windows the runtime is under C:\Program Files, and dotnet-dump splits a command at spaces.
        string separator = $"setclrpath \"{runtimeDirectory}\"";
        var start = new ProcessStartInfo(sos) { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
        foreach (string argument in (string[])["analyze", dump, "--command", separator, .. commands.SelectMany(c => (string[])["--command", c, "--command", separator]), "--command", "exit"])
        {
            start.ArgumentList.Add(argument);
        }

        using Process process = Process.Start(start)!;
        Task<string> error = process.StandardError.ReadToEndAsync(TestContext.Current.CancellationToken);
        string output = process.StandardOutput.ReadToEnd();
        Assert.True(process.WaitForExit(TimeSpan.FromMinutes(5)), "dotnet-dump did not finish in 5 minutes.");
        Assert.SkipWhen(
            process.ExitCode == EndedByNullPointer && Version.TryParse(Path.GetFileName(runtimeDirectory), out Version? runtime) && runtime.Major < 9,
            $"SOS ended on {dump}: outside of Windows, the library of .NET 8 follows null pointers that later ones look out for.");
        Assert.True(process.ExitCode == 0, $"dotnet-dump exited with {process.ExitCode}: {error.Result}\n{output}");

        string marker = $"Set load path for DAC/DBI to '{runtimeDirectory}'";
        string[] parts = output.ReplaceLineEndings("\n").Split(marker);
        // The text before the first marker, then one part per command and the empty one after the last.
        Assert.True(parts.Length == commands.Length + 2, $"dotnet-dump printed {parts.Length - 2} of {commands.Length} outputs:\n{output}");
        return parts[1..^1];
    }

    // SOS writes a generic type's arguments as `1[[System.Int32, System.Private.CoreLib]], ClrMD as <System.Int32>: both
    // are dropped. A '<' after a letter, digit or '_' opens ClrMD's arguments; any other starts a compiler-generated name,
    // such as +<SendAsync>d__4.
    private static string WithoutGenericArguments(string name)
    {
        var text = new StringBuilder(name.Length);
        for (int i = 0; i < name.Length; i++)
        {
            char c = name[i];
            if (c == '`')
            {
                while (i + 1 < name.Length && char.IsAsciiDigit(name[i + 1]))
                {
                    i++;
                }
            }
            else if ((c == '[' && i + 1 < name.Length && name[i + 1] == '[') || (c == '<' && i > 0 && (char.IsAsciiLetterOrDigit(name[i - 1]) || name[i - 1] == '_')))
            {
                char close = c == '[' ? ']' : '>';
                for (int depth = 0; i < name.Length; i++)
                {
                    if (name[i] == c)
                    {
                        depth++;
                    }
                    else if (name[i] == close && --depth == 0)
                    {
                        break;
                    }
                }
            }
            else
            {
                text.Append(c);
            }
        }

        return text.ToString();
    }

    private static T Read<T>(JsonTypeInfo<T> type, params string[] args)
    {
        var (exitCode, json, error) = Run([.. args, "--json"]);
        Assert.True(exitCode == CliApp.Success, error);
        return JsonSerializer.Deserialize(json, type)!;
    }

    private static IEnumerable<ulong> Addresses(string output) =>
        output.Split('\n').Select(l => l.Trim()).Where(l => HexAddress().IsMatch(l)).Select(Parse);

    private static ulong Address(string text) => Convert.ToUInt64(text, 16);

    /// <summary>The line of the first visible sequence point of a method, from the portable PDB beside its module; null without one.</summary>
    private static int? FirstLine(ClrMethod? method)
    {
        string? pdb = method?.Type.Module.Name is { } module ? Path.ChangeExtension(module, ".pdb") : null;
        if (method is null || method.MetadataToken >> 24 != 0x06 || !File.Exists(pdb))
        {
            return null;
        }

        using MetadataReaderProvider provider = MetadataReaderProvider.FromPortablePdbStream(File.OpenRead(pdb));
        MethodDebugInformation debug = provider.GetMetadataReader().GetMethodDebugInformation(MetadataTokens.MethodDebugInformationHandle(method.MetadataToken & 0x00FFFFFF));
        return debug.GetSequencePoints().Where(static p => !p.IsHidden).Select(static p => (int?)p.StartLine).FirstOrDefault();
    }

    private static ulong Parse(string hex) => ulong.Parse(hex, NumberStyles.HexNumber, CultureInfo.InvariantCulture);

    // clrstack: Child SP, IP, then the call site: a method with its signature, or [RuntimeFrame: address].
    [GeneratedRegex(@"^(?<sp>[0-9A-Fa-f]{16}) (?<ip>[0-9A-Fa-f]{16}) (?<site>.+)$", RegexOptions.Multiline)]
    private static partial Regex StackRow();

    // clrstack -a, a parameter: "name (0x00007FFE1A2B3C40) = 0x00007f1d0dc0c3b8", "name (<CLR reg>) = 0x4", "name = <no data>".
    [GeneratedRegex(@"^(?:(?<name>[^\s(=<][^\s(=]*) )?(?:\((?<location>0x[0-9A-Fa-f]+|<CLR reg>)\) )?(?:= )?(?<value>.+)$")]
    private static partial Regex SosParameter();

    // clrstack -a, a local: "0x00007FFE1A2B3C40 = 0x0000000000000001", "<CLR reg> = 0x16", "<no data>".
    [GeneratedRegex(@"^(?:(?<location>0x[0-9A-Fa-f]+|<CLR reg>) = )?(?<value>.+)$")]
    private static partial Regex SosLocal();

    [GeneratedRegex(@" \[(?<file>.+) @ (?<line>\d+)\]$")]
    private static partial Regex SourceLine();

    [GeneratedRegex(@"^Source file:\s+(?<file>.+) @ (?<line>\d+)$", RegexOptions.Multiline)]
    private static partial Regex SourceFileLine();

    [GeneratedRegex(@"^GC info ([0-9a-fA-F]+)", RegexOptions.Multiline)]
    private static partial Regex GCInfoLine();

    // gcinfo: "00000032 is a safepoint:  +rax".
    [GeneratedRegex(@"^([0-9a-fA-F]{8}) is a safepoint:", RegexOptions.Multiline)]
    private static partial Regex SafePointRow();

    // gcinfo: "00000033 interruptible", "00000233 not interruptible".
    [GeneratedRegex(@"^([0-9a-fA-F]{8}) (?:not )?interruptible\s*$", RegexOptions.Multiline)]
    private static partial Regex InterruptibleRow();

    // dumpmd's version history: "     CodeAddr:           00007f3ddf4bef20  (QuickJitted)".
    [GeneratedRegex(@"^\s+CodeAddr:\s+(?<start>[0-9a-fA-F]+)\s+\((?<tier>[^)]+)\)", RegexOptions.Multiline)]
    private static partial Regex CodeVersionRow();

    // ehinfo: "EHHandler 0: TYPED catch(System.FormatException) ", then the protected code, the handler and a filter.
    [GeneratedRegex(
        @"^EHHandler \d+: (?<kind>[A-Z]+) (?:catch\((?<type>(?s:.*?))\) )?(?<copy>\((?:duplicate|cloned finally)\))?\s*\n" +
        @"Clause:\s+\[(?<tryStart>[0-9a-fA-F`]+), (?<tryEnd>[0-9a-fA-F`]+)\].*\n" +
        @"Handler:\s+\[(?<handlerStart>[0-9a-fA-F`]+), (?<handlerEnd>[0-9a-fA-F`]+)\].*\n" +
        @"(?:Filter:\s+\[(?<filter>[0-9a-fA-F`]+)\])?",
        RegexOptions.Multiline)]
    private static partial Regex HandlerRows();

    [GeneratedRegex(@"^(?<target>[0-9a-fA-F]{16})\s+(?<method>[0-9a-fA-F]{16}(?=\s+\S)|\(unknown\))", RegexOptions.Multiline)]
    private static partial Regex DelegateRow();

    private const string UnknownMethod = "(unknown)";

    private const string DynamicClass = "(dynamicClass).";

    private const string VariableIndent = "        ";

    [GeneratedRegex("^[0-9A-Fa-f]{16}$")]
    private static partial Regex Hex64();

    // A module's block of clrmodules -v starts with its unindented name.
    [GeneratedRegex(@"\n(?=\S)")]
    private static partial Regex ModuleBlock();

    [GeneratedRegex(@"^\s+(?<name>\w+):\s*(?<value>.*)$", RegexOptions.Multiline)]
    private static partial Regex ModuleField();

    [GeneratedRegex("^[0-9a-fA-F]{6,16}$")]
    private static partial Regex HexAddress();

    [GeneratedRegex("([0-9a-fA-F]{6,16}) to see more")]
    private static partial Regex InnerAddress();

    [GeneratedRegex(@"^Message: *(.*?)\nInnerException:", RegexOptions.Multiline | RegexOptions.Singleline)]
    private static partial Regex MessageText();

    [GeneratedRegex(@"Ready for finalization ([\d,]+) objects")]
    private static partial Regex ReadyLine();

    [GeneratedRegex(@"Ready for finalization [\d,]+ objects \((?<start>[0-9a-fA-F]+)->(?<end>[0-9a-fA-F]+)\)")]
    private static partial Regex ReadyRange();

    [GeneratedRegex(@"generation \d+ has [\d,]+ objects \((?<start>[0-9a-fA-F]+)->(?<end>[0-9a-fA-F]+)\)")]
    private static partial Regex GenerationRange();

    [GeneratedRegex(@"^Heap (?<heap>\d+)\s*$", RegexOptions.Multiline)]
    private static partial Regex HeapHeader();

    [GeneratedRegex(@"^\s*(?<index>\d+)\s+[0-9A-Fa-f]{16}\s+(?<held>\d+)\s+(?<recursion>\d+)\s+[0-9A-Fa-f]{16}\s+(?<os>[0-9a-fA-F]+)\s+\d+\s+(?<object>[0-9a-fA-F]{16})\s", RegexOptions.Multiline)]
    private static partial Regex SyncBlockRow();

    [GeneratedRegex(@"^Total\s+(\d+)", RegexOptions.Multiline)]
    private static partial Regex SyncBlockTotal();

    [GeneratedRegex(@"^Element Methodtable:\s+([0-9a-fA-F]+)", RegexOptions.Multiline)]
    private static partial Regex ElementMethodTableLine();

    [GeneratedRegex(@"^\[\d+\] (?<address>[0-9a-fA-F]{16})\s*$", RegexOptions.Multiline)]
    private static partial Regex ArrayElementLine();

    [GeneratedRegex(@"^MethodTable:\s+([0-9a-fA-F]+)", RegexOptions.Multiline)]
    private static partial Regex MethodTableLine();

    [GeneratedRegex(@"^Size:\s+(\d+)\(", RegexOptions.Multiline)]
    private static partial Regex SizeLine();

    [GeneratedRegex(@"^\s*(?<mt>[0-9a-fA-F]{16})\s+(?<token>[0-9a-fA-F]{8})\s+(?<offset>[0-9a-fA-F]+)\s.*\s(Yes|No)\s+instance\s+(?<value>\S+)\s+(?<name>\S+)\s*$", RegexOptions.Multiline)]
    private static partial Regex InstanceField();
}
