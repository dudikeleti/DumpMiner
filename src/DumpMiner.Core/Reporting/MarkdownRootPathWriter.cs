// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Globalization;
using DumpMiner.Analysis;
using static DumpMiner.Reporting.Markdown;

namespace DumpMiner.Reporting;

/// <summary>Writes a root path report as Markdown, for people: the object, then each root with its chain of references.</summary>
public static class MarkdownRootPathWriter
{
    private static readonly CultureInfo Invariant = CultureInfo.InvariantCulture;

    /// <summary>Writes <paramref name="report"/> to <paramref name="writer"/>.</summary>
    public static void Write(RootPathReport report, TextWriter writer)
    {
        ArgumentNullException.ThrowIfNull(report);
        ArgumentNullException.ThrowIfNull(writer);

        writer.WriteLine(report.Target is { } target
            ? $"# Roots of {Escape(target.Type)} at {target.Address}"
            : $"# Roots of an object in {Escape(Path.GetFileName(report.Dump.Path))}");
        writer.WriteLine();
        writer.WriteLine($"- Dump: {Escape(report.Dump.Path)} ({report.Dump.OS}, {report.Dump.Architecture})");
        writer.WriteLine($"- Status: {Words(report.Status)}{(report.ReasonCode is { } reason ? $", {Words(reason)}" : string.Empty)}");
        if (report.Target is { } heapObject)
        {
            writer.WriteLine($"- Size: {SizeAndPlace(heapObject)}");
        }

        if (report.Roots is { } roots)
        {
            string shown = (roots.Skip, roots.Items.Count) switch
            {
                (0, _) when !roots.Truncated => string.Empty,
                (0, var count) => string.Create(Invariant, $"; the {count:N0} nearest are shown"),
                (var skip, 0) => string.Create(Invariant, $"; none is shown after the {skip:N0} nearest"),
                (var skip, var count) => string.Create(Invariant, $"; roots {skip + 1:N0} to {skip + count:N0}, nearest first, are shown"),
            };
            writer.WriteLine((report.Live, report.Target?.Generation) switch
            {
                (true, _) => string.Create(Invariant, $"- Live: yes, {roots.Total:N0} {(roots.Total == 1 ? "root reaches" : "roots reach")} it{shown}."),
                (null, _) => "- Live: not known. No root reaches it in what is left of the dump, and what kept it alive can be in the lost part.",
                (_, ObjectGeneration.Frozen) => "- Live: no root reaches it, but it is in a frozen segment, which the garbage collector never frees.",
                _ => "- Live: no. No root reaches it: it is garbage, which a collection of its generation frees, after running its finalizer if it has one.",
            });
            int slots = roots.Items.Sum(p => p.StackSlots?.Count ?? 0);
            if (slots > 0)
            {
                writer.WriteLine(string.Create(Invariant, $"- A thread's stack counts as one root: the {slots:N0} stack {(slots == 1 ? "slot or register" : "slots and registers")} of the frames listed hold it or an object that leads to it, each of which SOS's gcroot counts as a root."));
            }
        }

        if (report.UnscannedThreadStacks is > 0 and var unscanned)
        {
            writer.WriteLine(string.Create(Invariant, $"- Unscanned threads: {unscanned:N0}. Their stacks could not be read, so an object only their locals hold reads as not live."));
        }

        // A later page numbers its roots on from those before it.
        int number = report.Roots?.Skip ?? 0;
        foreach (RootPath path in report.Roots?.Items ?? [])
        {
            writer.WriteLine();
            writer.WriteLine(string.Create(Invariant, $"## {++number}. {MarkdownRetainedWriter.RootName(path.Root.Kind, path.Root.Name)}, {path.Length:N0} {(path.Length == 1 ? "step" : "steps")}"));
            writer.WriteLine();
            for (int i = 0; i < path.Steps.Count; i++)
            {
                if (i == path.OmittedAfter)
                {
                    int left = path.Length - path.Steps.Count;
                    writer.WriteLine(string.Create(Invariant, $"- ({left:N0} {(left == 1 ? "step" : "steps")} left out)"));
                }

                PathStep step = path.Steps[i];
                int position = path.OmittedAfter is { } omitted && i >= omitted ? path.Length - (path.Steps.Count - i) + 1 : i + 1;
                string field = step.Field is { } name ? $", referenced by field {Escape(name)}" : string.Empty;
                writer.WriteLine(string.Create(Invariant, $"{position}. {Escape(step.Type)} at {step.Address}{field}"));
            }

            writer.WriteLine();
            writer.WriteLine($"Signature `{path.Signature}`.");
            WriteStackSlots(path, writer);
        }

        writer.WriteLine();
        writer.WriteLine($"{report.Tool.Name} {report.Tool.Version}, report format {report.SchemaVersion}.");
    }

    // The frames of a thread's stack that hold a reference reaching the object, each slot or register once, as gcroot lists them.
    private static void WriteStackSlots(RootPath path, TextWriter writer)
    {
        if (path.StackSlotsNote is { } note)
        {
            writer.WriteLine();
            writer.WriteLine(note switch
            {
                StackRootsNote.ExceptionDispatch => "Which frames hold it was not read: the thread is throwing an exception, and this runtime's data access library crashes the process that reads them for such a thread.",
                StackRootsNote.NoThreadContext => "Which frames hold it was not read: the dump holds no registers for this thread.",
                StackRootsNote.StackNotInDump => "Which frames hold it was not read: the dump is damaged and does not hold this thread's stack.",
                _ => $"Which frames hold it was not read: {Words(note)}.",
            });
            return;
        }

        if (path.StackSlots is not { } slots)
        {
            return;
        }

        writer.WriteLine();
        string unreported = path.UnreportedFrames is { Count: > 0 } frames
            ? $"the runtime reports nothing of frame{(frames.Count == 1 ? string.Empty : "s")} {string.Join(", ", frames.Select(i => i.ToString("N0", Invariant)))}, as neither the dump nor the module's file holds the GC information of their code"
            : string.Empty;
        if (slots.Count == 0)
        {
            writer.WriteLine(unreported.Length == 0
                ? "No frame reports a reference that reaches it: the stack holds its address in a word that no frame uses any more, and a garbage collection can free it."
                : $"No frame reports a reference that reaches it, but {unreported}: one of them may hold it, or the stack holds its address in a word that no frame uses any more.");
            return;
        }

        writer.WriteLine(string.Create(Invariant, $"Held in {slots.Count:N0} {(slots.Count == 1 ? "slot or register" : "slots and registers")} of the thread's frames:"));
        writer.WriteLine();
        foreach (StackRootSlot slot in slots)
        {
            string method = slot.Method?.Signature ?? slot.Frame;
            string chain = slot.Length == 1 ? "the object itself" : string.Create(Invariant, $"{slot.Length:N0} objects on the chain");
            string slotNote = slot.RootsNote is { } rootsNote ? $". It may be wrong: {MarkdownStackWriter.RootsNoteText(rootsNote)}" : string.Empty;
            writer.WriteLine(string.Create(Invariant, $"- Frame {slot.FrameIndex:N0}, {Escape(method)}, sp {slot.StackPointer}: {MarkdownStackWriter.RootText(slot.Root)}, {chain}{slotNote}"));
        }

        if (unreported.Length > 0)
        {
            writer.WriteLine();
            writer.WriteLine($"Other frames may hold it too: {unreported}.");
        }
    }
}
