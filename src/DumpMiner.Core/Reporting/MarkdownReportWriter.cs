// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Globalization;
using DumpMiner.Analysis;
using DumpMiner.Dumps;
using static DumpMiner.Reporting.Markdown;

namespace DumpMiner.Reporting;

/// <summary>Writes a report as Markdown, for people: the verdict, each finding with its evidence, and every rule's outcome.</summary>
public static class MarkdownReportWriter
{
    /// <summary>The most pieces of evidence of one kind shown under a finding.</summary>
    private const int MostAlike = 10;

    private static readonly CultureInfo Invariant = CultureInfo.InvariantCulture;

    /// <summary>Writes <paramref name="report"/> to <paramref name="writer"/>.</summary>
    public static void Write(AnalysisReport report, TextWriter writer)
    {
        ArgumentNullException.ThrowIfNull(report);
        ArgumentNullException.ThrowIfNull(writer);

        writer.WriteLine($"# DumpMiner analysis of {Escape(Path.GetFileName(report.Dump.Path))}");
        writer.WriteLine();
        writer.WriteLine(Escape(report.Verdict.Text));
        writer.WriteLine();
        writer.WriteLine($"- Dump: {Escape(report.Dump.Path)} ({report.Dump.OS}, {report.Dump.Architecture})");
        if (report.Dump.EntryAssembly is { } app)
        {
            writer.WriteLine($"- App: {Escape(app)}");
        }

        if (report.Dump.CapturedAt is { } captured)
        {
            writer.WriteLine(string.Create(Invariant, $"- Written: {captured.UtcDateTime:yyyy-MM-dd HH:mm:ss} UTC"));
        }

        if (ProgramFilesText.Of(report.Dump.ProgramFiles) is { } programFiles)
        {
            writer.WriteLine($"- Program files: {Escape(programFiles)}");
        }

        foreach (RuntimeSummary runtime in report.Dump.Runtimes)
        {
            string state = runtime.Error is null
                ? string.Create(Invariant, $"opened; managed heap {runtime.ManagedHeapBytes:N0} bytes, {HeapState.Of(runtime)}")
                : $"not opened: {Escape(runtime.Error)}";
            writer.WriteLine($"- Runtime: {RuntimeName(runtime)}, {state}");
        }

        writer.WriteLine($"- Status: {Words(report.Status)}");
        WriteFindings(report, writer);
        WriteRules(report, writer);
        writer.WriteLine();
        writer.WriteLine(string.Create(Invariant, $"{report.Tool.Name} {report.Tool.Version}, report format {report.SchemaVersion}. Analysed in {report.Timing.TotalMs:0} ms."));
    }

    /// <summary>How a runtime's version reads to a person: the product version, else the file version.</summary>
    public static string VersionText(RuntimeSummary runtime) =>
        runtime.Version ?? (runtime.FileVersion is { } file ? $"(file version {file})" : "(version unknown)");

    /// <summary>How a runtime reads to a person: its kind and version, such as <c>.NET 10.0.15</c>.</summary>
    public static string RuntimeName(RuntimeSummary runtime) =>
        $"{(runtime.Kind == RuntimeKind.Framework ? ".NET Framework" : ".NET")} {VersionText(runtime)}";

    private static void WriteFindings(AnalysisReport report, TextWriter writer)
    {
        if (report.Findings.Count == 0)
        {
            return;
        }

        Dictionary<string, string> shownUnder = new(StringComparer.Ordinal);
        Dictionary<string, RuleRun> rules = report.Rules.ToDictionary(r => r.RuleId, StringComparer.Ordinal);
        writer.WriteLine();
        writer.WriteLine("## Findings");
        foreach (Finding finding in report.Findings)
        {
            string title = rules.TryGetValue(finding.RuleId, out RuleRun? rule) ? $"[{Escape(rule.Title)}]({rule.HelpUri})" : finding.RuleId;
            writer.WriteLine();
            writer.WriteLine($"### {finding.Id}. {Escape(finding.Message.Text)}");
            writer.WriteLine();
            writer.WriteLine($"{finding.RuleId} {title}: {Words(finding.Role)}, {Words(finding.Severity)} severity, {Words(finding.Confidence)} confidence.");
            foreach (CausalLink link in report.Links.Where(l => l.From == finding.Id))
            {
                writer.WriteLine($"It {(link.Relation == CausalRelation.Causes ? "causes" : "contributes to")} {link.To}.");
            }

            string[] shown = ReportExcerpt.FirstEvidence(report, finding.EvidenceIds, MostAlike);
            foreach (string id in shown)
            {
                writer.WriteLine();
                if (shownUnder.TryGetValue(id, out string? first))
                {
                    writer.WriteLine($"**{id}.** {Escape(report.Evidence[id].Title)}: shown under {first}.");
                    continue;
                }

                shownUnder.Add(id, finding.Id);
                WriteEvidence(id, report.Evidence[id], report.Dump.Path, writer);
            }

            if (finding.EvidenceIds.Count > shown.Length)
            {
                int more = finding.EvidenceIds.Count - shown.Length;
                writer.WriteLine();
                writer.WriteLine(string.Create(Invariant, $"{more:N0} more {(more == 1 ? "piece" : "pieces")} of evidence like {(more == 1 ? "this" : "these")}: the JSON report (`--format json`) has {(more == 1 ? "it" : "them")}."));
            }
        }
    }

    private static void WriteEvidence(string id, Evidence evidence, string dumpPath, TextWriter writer)
    {
        writer.WriteLine($"**{id}.** {Escape(evidence.Title)}");
        switch (evidence)
        {
            case ThreadGroupEvidence group:
                writer.WriteLine();
                writer.WriteLine($"Threads: {string.Join(", ", group.Threads.Select(Thread))}.");
                WriteStack(group.Frames, group.FrameCount, group.FrameCountIsLowerBound, header: null, writer);
                break;
            case ExceptionEvidence exception:
                if (exception.Thread is { } thread)
                {
                    writer.WriteLine();
                    writer.WriteLine($"Thrown on thread {Thread(thread)}.");
                }

                if (exception.CaughtBy is { } caught)
                {
                    writer.WriteLine();
                    writer.WriteLine(string.Create(Invariant, $"Caught by `catch ({Escape(caught.CatchType)}){(caught.FilterOffset is null ? "" : " when (...)")}` in {Escape(caught.Method)}: the exception passed through IL_{caught.PassedAt:x4}, inside the try block from IL_{caught.TryOffset:x4} up to IL_{caught.TryOffset + caught.TryLength:x4}, and the thread runs IL_{caught.RunsAt:x4}, inside the handler from IL_{caught.HandlerOffset:x4} up to IL_{caught.HandlerOffset + caught.HandlerLength:x4}{(caught.Source is { } source ? $", {Escape(source.File)}:{source.Line}" : "")}."));
                }

                if (exception.RunsFinally is { } run)
                {
                    writer.WriteLine();
                    writer.WriteLine(string.Create(Invariant, $"The thread runs the finally block in {Escape(run.Method)}, before the catch block in {Escape(run.CatchMethod)}: the exception passed through IL_{run.PassedAt:x4}, inside the try block from IL_{run.TryOffset:x4} up to IL_{run.TryOffset + run.TryLength:x4}, and the thread runs IL_{run.RunsAt:x4}, inside the finally block from IL_{run.HandlerOffset:x4} up to IL_{run.HandlerOffset + run.HandlerLength:x4}{(run.Source is { } at ? $", {Escape(at.File)}:{at.Line}" : "")}."));
                }

                string inner = "";
                for (ExceptionDetail? detail = exception.Exception; detail is not null; detail = detail.InnerException)
                {
                    string header = string.Create(Invariant, $"{detail.Type}: {detail.Message ?? "(no message)"} (HRESULT 0x{detail.HResult:x8})");
                    WriteException(detail, detail == exception.Exception ? header : $"{inner}{header}", writer);
                    inner = Inner(detail);
                    if (detail.FaultingValue is { } missing)
                    {
                        FaultingValueText.Write(missing, writer);
                    }
                }

                break;
            case LockTableEvidence table:
                WriteLocks(table.Locks, writer);
                break;
            case ObjectPathEvidence path:
                writer.WriteLine();
                writer.WriteLine($"Root: {Words(path.Root.Kind)}, {Escape(path.Root.Name)}.");
                WriteCode([.. path.Steps.Select(s => s.Field is null ? $"{s.Type} at {s.Address}" : $".{s.Field} -> {s.Type} at {s.Address}")], writer);
                break;
            case CounterEvidence counter:
                writer.WriteLine();
                writer.WriteLine(string.Create(Invariant, $"{counter.Name}: {counter.Value:#,0.###} {Words(counter.Unit)}"));
                if (counter.Objects is { Count: > 0 } objects)
                {
                    writer.WriteLine();
                    writer.WriteLine(objects.Count < counter.Value ? string.Create(Invariant, $"The first {objects.Count} by address:") : "Each of them:");
                    writer.WriteLine();
                    foreach (ObjectRef obj in objects)
                    {
                        writer.WriteLine($"- {Escape(obj.Type)} at {obj.Address}");
                    }
                }

                if (counter.Allocations is { Count: > 0 } allocations)
                {
                    writer.WriteLine();
                    writer.WriteLine(allocations.Count < CounterEvidence.MaxAllocations ? "Each allocation:" : string.Create(Invariant, $"The first {allocations.Count} allocations by address:"));
                    writer.WriteLine();
                    foreach (NativeAllocationRef allocation in allocations)
                    {
                        writer.WriteLine(string.Create(Invariant, $"- {allocation.Address}, {allocation.SizeBytes:#,0} bytes from {allocation.Start}"));
                    }
                }

                break;
            case AsyncCallsEvidence calls:
                writer.WriteLine();
                writer.WriteLine("| Call | Awaits | Waits at |");
                writer.WriteLine("|---|---|---|");
                foreach (AsyncCall call in calls.Calls)
                {
                    writer.WriteLine($"| {Escape(call.Call.Type)} at {call.Call.Address} | {Escape(call.Awaits.Type)} at {call.Awaits.Address} | {WaitsAt(call.WaitsAt)} |");
                }

                if (calls.Count > calls.Calls.Count)
                {
                    writer.WriteLine();
                    writer.WriteLine(string.Create(Invariant, $"And {calls.Count - calls.Calls.Count:N0} more calls."));
                }

                break;
            case ActivityEvidence activity:
                writer.WriteLine();
                writer.WriteLine(string.Create(
                    Invariant,
                    $"Span {activity.SpanId}, {(activity.ParentSpanId is { } parent ? $"parent span {parent}" : "no known parent span")}, operation {(activity.OperationName is { } name ? Escape(name) : "unknown")}{(activity.StartTime is { } start ? $", started {start.ToString("yyyy-MM-dd HH:mm:ss.fffffff", Invariant)} UTC" : "")}, on thread {Thread(activity.Thread)}."));
                break;
            case FatalErrorEvidence fatal:
                writer.WriteLine();
                writer.WriteLine(string.Create(Invariant, $"Error: {Words(fatal.Error)}, on {(fatal.Thread is { } on ? $"thread {Thread(on)}" : $"OS thread 0x{fatal.OSThreadId:x}")}."));
                if (fatal.Recursion.Count > 0)
                {
                    writer.WriteLine();
                    writer.WriteLine($"Cycle of calls: {Escape(string.Join(" -> ", fatal.Recursion))}.");
                    if (fatal is { RecursionSource: RecursionSource.ReturnAddresses, ReturnAddresses: { } returnAddresses })
                    {
                        writer.WriteLine();
                        writer.WriteLine(string.Create(Invariant, $"Read from {returnAddresses:N0} return addresses on the stack: the stack walk stopped before the recursion."));
                    }
                }

                if (fatal.Caller is { } caller)
                {
                    writer.WriteLine();
                    writer.WriteLine($"Caller: {Escape(caller.Name)}.");
                }

                if (fatal.NativeMethod is { } native)
                {
                    writer.WriteLine();
                    writer.WriteLine($"Native method: {Escape(native.Name)}.");
                }

                if (fatal.Message is { } message)
                {
                    WriteCode([$"Message: {message}"], writer);
                }

                if (fatal.FaultLocation is { } fault)
                {
                    writer.WriteLine();
                    writer.WriteLine($"{(fatal.Fault?.CxxException is null ? "Faulted at" : "Thrown at")}: {Escape(fault.ToString())}{(fault.ToString() == fault.Address ? string.Empty : $" ({fault.Address})")}{(fault.InRuntime ? ", in the .NET runtime's own code" : string.Empty)}.");
                }

                if (fatal.DuringGarbageCollection == true)
                {
                    writer.WriteLine();
                    writer.WriteLine("A garbage collection was in progress when the dump was written.");
                }

                if (fatal.AbortMessage is { } abort)
                {
                    WriteCode([$"C library message: {abort}"], writer);
                }

                if (fatal.Fault is { } faultDetail)
                {
                    WriteFault(faultDetail, writer);
                }

                break;
            case ValueComparisonEvidence comparison:
                ValueComparisonText.Write(comparison, dumpPath, writer);
                break;
            case MemberUsageEvidence { Usage: var usage }:
                MemberUsageText.Write(usage, writer);
                break;
            case CrashEvidence { RecordedIn: CrashRecordSource.ThreadStack } crash:
                writer.WriteLine();
                writer.WriteLine(crash.ExceptionCode == "0xe06d7363"
                    ? "The dump file holds no crash record: this one was read from the thread's stack, where the code that raised the exception and Windows' dispatch of it left copies."
                    : "The dump file holds no crash record: this one was read from the thread's stack, where the operating system saved it when it dispatched the fault.");
                break;
            case GcStateEvidence gc:
                writer.WriteLine();
                writer.WriteLine(string.Create(Invariant, $"{(gc.IsServerGC ? "Server" : "Workstation")} GC, {gc.HeapCount} heaps."));
                writer.WriteLine();
                writer.WriteLine("| Generation | Bytes |");
                writer.WriteLine("|---|---:|");
                foreach (GenerationSize generation in gc.Generations)
                {
                    writer.WriteLine(string.Create(Invariant, $"| {Words(generation.Generation)} | {generation.SizeBytes:N0} |"));
                }

                break;
        }
    }

    internal static void WriteLocks(IReadOnlyList<LockEntry> locks, TextWriter writer)
    {
        writer.WriteLine();
        writer.WriteLine("| Lock | Kind | Owner | Waiters |");
        writer.WriteLine("|---|---|---|---|");
        foreach (LockEntry entry in locks)
        {
            string waiters = entry.Waiters.Count == 0 ? "none" : string.Join(", ", entry.Waiters.Select(Thread));
            writer.WriteLine($"| {Escape(entry.LockObject.Type)} at {entry.LockObject.Address} | {Words(entry.Kind)} | {(entry.Owner is { } owner ? Thread(owner) : "none")} | {waiters} |");
        }
    }

    internal static void WriteStack(IReadOnlyList<Frame> frames, int frameCount, bool lowerBound, string? header, TextWriter writer)
    {
        List<string> lines = header is null ? [] : [header];
        lines.AddRange(StackLines(frames, frameCount, lowerBound));
        WriteCode(lines, writer);
    }

    private static IEnumerable<string> StackLines(IReadOnlyList<Frame> frames, int frameCount, bool lowerBound)
    {
        foreach (Frame frame in frames)
        {
            yield return frame.Kind == FrameKind.Managed ? $"   at {frame.Name} ({frame.Module ?? "?"})" : $"   [{frame.Name}]";
        }

        if (frameCount > frames.Count || lowerBound)
        {
            yield return string.Create(Invariant, $"   ... {(lowerBound ? "at least " : "")}{frameCount - frames.Count} more frames");
        }
    }

    /// <summary>What stands before the exception inside <paramref name="exception"/>.</summary>
    internal static string Inner(ExceptionDetail exception) =>
        exception.InnerExceptionCount is { } count ? string.Create(Invariant, $"Inner, the first of {count:N0}: ") : "Inner: ";

    /// <summary>Writes an exception's stack under <paramref name="header"/>: the part that .NET kept as text, then the frames.</summary>
    internal static void WriteException(ExceptionDetail exception, string header, TextWriter writer)
    {
        if (exception.KeptStack is not { } kept)
        {
            WriteStack(exception.Frames, exception.FrameCount, exception.FrameCountIsLowerBound, header, writer);
            return;
        }

        List<string> lines = [header, .. kept.Lines.Select(static line => $"   {line}")];
        if (kept.LineCount > kept.Lines.Count || kept.LineCountIsLowerBound)
        {
            lines.Add(kept.LineCount == kept.Lines.Count ? "   ... more lines"
                : string.Create(Invariant, $"   ... {(kept.LineCountIsLowerBound ? "at least " : "")}{kept.LineCount - kept.Lines.Count:N0} more lines"));
        }

        lines.AddRange(StackLines(exception.Frames, exception.FrameCount, exception.FrameCountIsLowerBound));
        WriteCode(lines, writer);
        writer.WriteLine();
        writer.WriteLine(exception.FrameCount == 0
            ? "The dump has this stack as text, which .NET keeps when it throws an exception again."
            : string.Create(Invariant, $"The first {kept.LineCount:N0} {(kept.LineCount == 1 ? "line is" : "lines are")} text, which .NET keeps when it throws an exception again."));
    }

    // Why the instruction faulted, then the instruction and the registers as a debugger shows them.
    private static void WriteFault(NativeFault fault, TextWriter writer)
    {
        foreach (string sentence in fault.Explanation)
        {
            writer.WriteLine();
            writer.WriteLine(Escape(sentence));
        }

        List<string> lines = [];
        if (fault.CxxException is { } thrown)
        {
            if (thrown.Types.Count > 0)
            {
                lines.Add($"C++ type: {string.Join(", ", thrown.Types)}");
            }

            if (thrown.Message is { } message)
            {
                lines.Add($"Message: {message}");
            }

            lines.Add($"Thrown object: {thrown.ObjectAddress}, by {thrown.Module}");
        }

        if (fault.FailFast is { } reason)
        {
            lines.Add(string.Create(Invariant, $"Fail-fast reason: {reason.Code}{(reason.Name is { } name ? $" ({name})" : string.Empty)}"));
        }

        if (fault.HeapFailure is { } failure)
        {
            lines.Add($"Heap failure: {failure.Type}, block {failure.Block}, heap {failure.Heap}");
        }

        if (fault.Instruction is { } instruction)
        {
            lines.Add($"{instruction.Address} {instruction.Bytes} {instruction.Text}");
        }

        if (fault.Registers.Count > 0)
        {
            // Three to a line, padded as WinDbg pads them.
            string[] registers = [.. fault.Registers.Select(r => $"{r.Name,3}={ulong.Parse(r.Value.AsSpan(2), NumberStyles.HexNumber, Invariant):x16}")];
            lines.AddRange(registers.Chunk(3).Select(row => string.Join(' ', row)));
        }

        if (lines.Count > 0)
        {
            WriteCode(lines, writer);
        }

        string? from = (fault.RegistersFrom, fault.ContextAddress) switch
        {
            (SavedContextSource.ExceptionDispatch, { } at) => $"the exception dispatch saved on the thread's stack at {at}",
            (SavedContextSource.SignalFrame, { } at) => $"the signal frame saved on the thread's stack at {at}",
            (SavedContextSource.CrashRecord, _) => "the thread context of the dump's exception record",
            _ => null,
        };
        if (from is not null)
        {
            writer.WriteLine();
            writer.WriteLine($"Registers read from {from}.");
        }

        foreach (string limit in fault.Limits)
        {
            writer.WriteLine();
            writer.WriteLine($"Not shown: {Escape(limit)}");
        }
    }

    internal static void WriteCode(IReadOnlyList<string> lines, TextWriter writer)
    {
        // A fence must be longer than any run of backticks inside the block, which dump text could contain.
        string fence = new('`', Math.Max(3, LongestBacktickRun(lines) + 1));
        writer.WriteLine();
        writer.WriteLine($"{fence}text");
        foreach (string line in lines)
        {
            writer.WriteLine(line);
        }

        writer.WriteLine(fence);
    }

    private static int LongestBacktickRun(IReadOnlyList<string> lines)
    {
        int longest = 0;
        foreach (string line in lines)
        {
            int run = 0;
            foreach (char c in line)
            {
                run = c == '`' ? run + 1 : 0;
                longest = Math.Max(longest, run);
            }
        }

        return longest;
    }

    private static void WriteRules(AnalysisReport report, TextWriter writer)
    {
        writer.WriteLine();
        writer.WriteLine("## Rules");
        writer.WriteLine();
        if (report.Rules.Count == 0)
        {
            writer.WriteLine("No rules were run.");
            return;
        }

        writer.WriteLine("| Rule | Problem | Outcome | Detail |");
        writer.WriteLine("|---|---|---|---|");
        foreach (RuleRun run in report.Rules)
        {
            string detail = (run.Outcome, run.Message) switch
            {
                (RuleOutcome.Found, { } note) => $"{string.Join(", ", run.FindingIds)}: {Escape(note)}",
                (RuleOutcome.Found, null) => string.Join(", ", run.FindingIds),
                (_, var message) => Escape(message ?? ""),
            };
            writer.WriteLine($"| [{run.RuleId}]({run.HelpUri}) {Escape(run.Title)} | {run.Problem} | {Words(run.Outcome)} | {detail} |");
        }
    }

    // "await 1, Shop/Checkout.cs:41", or what is known of it.
    private static string WaitsAt(AwaitPoint? at) => at switch
    {
        null => "not known",
        { Source: { } source } => string.Create(Invariant, $"await {at.State}, {Escape(source.File)}:{source.Line}"),
        { IlOffset: null } => string.Create(Invariant, $"await {at.State}, IL offset not known"),
        { SourceNote: SourceNote.NoPdb } => string.Create(Invariant, $"await {at.State}, IL_{at.IlOffset:x4}, no PDB"),
        { SourceNote: SourceNote.PdbNotFound } => string.Create(Invariant, $"await {at.State}, IL_{at.IlOffset:x4}, PDB not found"),
        { SourceNote: SourceNote.WindowsPdb } => string.Create(Invariant, $"await {at.State}, IL_{at.IlOffset:x4}, Windows PDB, not read"),
        _ => string.Create(Invariant, $"await {at.State}, IL_{at.IlOffset:x4}, no source line"),
    };

    internal static string Thread(ThreadRef thread) => string.Create(Invariant, $"{thread.ManagedThreadId} (OS 0x{thread.OSThreadId:x})");
}
