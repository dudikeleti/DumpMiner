// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Text;
using DumpMiner.Analysis;
using Microsoft.Diagnostics.Runtime;
using static DumpMiner.Rules.HeapFindings;

namespace DumpMiner.Rules;

/// <summary>
/// Async calls that wait for something that can no longer come, though what would bring it is alive: a Dataflow block whose
/// first item no block takes, and the answer to a request whose text never left the program.
/// </summary>
internal static class EndlessWaits
{
    public static readonly CompositeFormat ManyBehindItem = CompositeFormat.Parse(
        "{0} of {1} may wait forever: they wait for {2}, a Dataflow block that keeps {3} items, since every block it is linked to declined the first of them.");

    public static readonly CompositeFormat OneBehindItem = CompositeFormat.Parse(
        "{0} of {1} may wait forever: it waits for {2}, a Dataflow block that keeps {3} items, since every block it is linked to declined the first of them.");

    public static readonly CompositeFormat ManyUnsent = CompositeFormat.Parse(
        "{0} of {1} may wait forever: each reads the answer from a stream, while {2} characters written to the same stream are still in {3}, which nothing flushed.");

    public static readonly CompositeFormat OneUnsent = CompositeFormat.Parse(
        "{0} of {1} may wait forever: it reads the answer from a stream, while {2} characters written to the same stream are still in {3}, which nothing flushed.");

    private const string NetworkStreamType = "System.Net.Sockets.NetworkStream";

    // The streams around another one that are followed, such as a buffer around a connection.
    private const int MaxStreams = 4;

    /// <summary>What reports each group of such calls, the one with the most calls first of each kind.</summary>
    /// <param name="context">The dump.</param>
    /// <param name="budget">How many more objects the search for what awaits a task may visit.</param>
    /// <param name="holders">Who references an object.</param>
    /// <param name="cancellationToken">Cancels the search.</param>
    public static List<Func<string[], Finding>> Find(RuleContext context, int budget, Func<HeapHolders> holders, CancellationToken cancellationToken)
    {
        HeapGraph heap = context.Heap;
        List<Func<string[], Finding>> found = [];
        foreach (ClrObject source in context.Instances.Of(InstanceKind.DataflowSource).Where(s => heap.IsLive(s.Address)))
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (ClrDataflow.Stuck(source) is var (block, links, items))
            {
                foreach (IGrouping<string, Wait> group in ByMethod(ClrDataflow.TasksWaitingFor(block).SelectMany(WaitsFor)))
                {
                    found.Add(ids => ReportItem(context, group.Key, [.. group], block, links, items, holders(), ids));
                }
            }
        }

        // A writer that nothing holds any more counts too: nobody can flush it, and disposing it would have.
        ILookup<ulong, ClrObject> unsent = context.Instances.Of(InstanceKind.StreamWriter)
            .Where(w => w.TryReadField("_charPos", out int length) && length > 0 && Connection(w) != 0)
            .ToLookup(Connection);
        if (unsent.Count > 0)
        {
            ClrObject[] readers = [.. context.Instances.Of(InstanceKind.StreamReader).Where(r => heap.IsLive(r.Address) && unsent.Contains(Connection(r)))];
            var waits = ReadsOf(context, readers)
                .SelectMany(r => (CallIn(r.Read) is { } own ? [own] : WaitsFor(r.Read)).Select(w => (Wait: w, Writer: unsent[Connection(r.Reader)].First())))
                .ToArray();
            foreach (var group in waits.GroupBy(static w => w.Wait.Call.Method).OrderByDescending(static g => g.Count()).ThenBy(static g => g.Key, StringComparer.Ordinal))
            {
                found.Add(ids => ReportUnsent(context, group.Key, [.. group], holders(), ids));
            }
        }

        return found;

        // A method of the program that runtime async runs is part of the call it waits for.
        Wait? CallIn(ClrObject task) => AsyncHangRule.CallsOf(task, context.RuntimeAsync, []) is [var (call, _), ..] ? new Wait(call, task) : null;

        IEnumerable<Wait> WaitsFor(ClrObject task) =>
            AsyncHangRule.Chain(task, context.RuntimeAsync, context.ValueTaskWaits, ref budget, cancellationToken)?.Calls.Select(c => new Wait(c, task)) ?? [];
    }

    // The reads that wait, by their tasks. A reader keeps its last one, but from .NET 11 on only when it has a state machine:
    // of one that runtime async runs, the reader's own method, which waits in the call, leads to the reader.
    private static IEnumerable<(ClrObject Reader, ClrObject Read)> ReadsOf(RuleContext context, ClrObject[] readers)
    {
        Dictionary<ulong, ClrObject> inProgress = [];
        foreach (ClrObject reader in readers)
        {
            if (reader.TryReadObjectField("_asyncReadTask", out ClrObject read) && read.IsValid && ClrTasks.State(read) is { } state && (state & ClrTasks.Completed) == 0)
            {
                yield return (reader, read);
            }
            else if (reader.TryReadField("_asyncIOInProgress", out bool isInProgress) && isInProgress)
            {
                inProgress.Add(reader.Address, reader);
            }
        }

        if (inProgress.Count == 0)
        {
            yield break;
        }

        foreach (ClrObject task in context.Instances.Of(InstanceKind.Task).Where(static t => ClrTasks.IsRuntimeAsyncTask(t.Type!)))
        {
            ClrObject? reader = context.RuntimeAsync.Of(task)?.Methods
                .Where(static m => m.Name?.StartsWith("System.IO.StreamReader.", StringComparison.Ordinal) == true)
                .SelectMany(static m => m.Continuation.EnumerateReferenceAddresses(carefully: true, considerDependantHandles: false))
                .Where(inProgress.ContainsKey)
                .Select(a => (ClrObject?)inProgress[a])
                .FirstOrDefault();
            if (reader is { } found)
            {
                yield return (found, task);
            }
        }
    }

    private static IEnumerable<IGrouping<string, Wait>> ByMethod(IEnumerable<Wait> waits) =>
        waits.DistinctBy(static w => w.Call.Address).GroupBy(static w => w.Call.Method, StringComparer.Ordinal).OrderByDescending(static g => g.Count()).ThenBy(static g => g.Key, StringComparer.Ordinal);

    // What a reader or a writer works on: the socket of a connection, or the stream under any buffers. 0 when the dump
    // does not tell.
    private static ulong Connection(ClrObject user)
    {
        ClrObject current = user;
        for (int i = 0; i < MaxStreams && current.TryReadObjectField("_stream", out ClrObject stream) && stream.IsValid; i++)
        {
            current = stream;
            if (stream.Type?.DisplayName != "System.IO.BufferedStream")
            {
                break;
            }
        }

        return current.Address == user.Address ? 0
            : current.Type?.DisplayName == NetworkStreamType && current.TryReadObjectField("_streamSocket", out ClrObject socket) && socket.IsValid ? socket.Address
            : current.Address;
    }

    private static Finding ReportItem(RuleContext context, string method, Wait[] waits, ClrObject block, int links, int items, HeapHolders holders, string[] caveatIds)
    {
        bool one = waits.Length == 1;
        string waiting = RuleSupport.Count(waits.Length, "call", "calls");
        (string name, ProgramPlace? place, string[] pathIds) = PlaceOf(context, block, holders, "the Dataflow block");
        string callsId = context.AddEvidence(AsyncHangRule.Calls(context, method, [.. waits.Select(static w => (w.Call, w.Task))], $"{waiting} of {method} that {(one ? "waits" : "wait")} for the block"));
        string itemsId = context.AddEvidence(new CounterEvidence
        {
            Title = $"Items that {name} keeps, the first of which {(links == 1 ? "the one block" : $"each of the {Count(links)} blocks")} that it is linked to declined",
            Name = "items-not-taken",
            Value = items,
            Unit = CounterUnit.Count,
        });
        return context.CreateFinding(
            FindingRole.Cause,
            Severity.High,
            Confidence.Medium,
            arguments:
            [
                new MessageArgument { Text = waiting, EvidenceId = callsId },
                new MessageArgument { Text = method, EvidenceId = callsId },
                new MessageArgument { Text = name, EvidenceId = pathIds.FirstOrDefault() ?? itemsId },
                new MessageArgument { Text = Count(items), EvidenceId = itemsId },
            ],
            subjects: [Subject.Method(method), .. place is null ? [] : new[] { place.Subject }, .. ProgramPlace.TypeIn(block.Type!.DisplayName!, place)],
            evidenceIds: [callsId, itemsId, .. pathIds, .. caveatIds],
            messageFormat: one ? OneBehindItem : ManyBehindItem,
            doubt: "The program could still take the item with a call of its own, or link the block to another one.");
    }

    private static Finding ReportUnsent(RuleContext context, string method, (Wait Wait, ClrObject Writer)[] waits, HeapHolders holders, string[] caveatIds)
    {
        bool one = waits.Length == 1;
        string waiting = RuleSupport.Count(waits.Length, "call", "calls");
        ClrObject[] writers = [.. waits.Select(static w => w.Writer).DistinctBy(static w => w.Address)];
        (string name, ProgramPlace? place, string[] pathIds) = PlaceOf(context, writers[0], holders, "the StreamWriter");
        long characters = writers.Sum(static w => (long)w.ReadField<int>("_charPos"));
        string callsId = context.AddEvidence(AsyncHangRule.Calls(context, method, [.. waits.Select(static w => (w.Wait.Call, w.Wait.Task))], $"{waiting} of {method} that {(one ? "reads" : "read")} from the stream"));
        string textId = context.AddEvidence(new CounterEvidence
        {
            Title = $"Characters in {(writers.Length == 1 ? "a StreamWriter" : $"{Count(writers.Length)} StreamWriter objects")} that {(writers.Length == 1 ? "was" : "were")} not flushed, on the stream that the call reads from",
            Name = "unsent-characters",
            Value = characters,
            Unit = CounterUnit.Count,
        });
        return context.CreateFinding(
            FindingRole.Cause,
            Severity.High,
            Confidence.Medium,
            arguments:
            [
                new MessageArgument { Text = waiting, EvidenceId = callsId },
                new MessageArgument { Text = method, EvidenceId = callsId },
                new MessageArgument { Text = Count(characters), EvidenceId = textId },
                new MessageArgument { Text = name, EvidenceId = pathIds.FirstOrDefault() ?? textId },
            ],
            subjects: [Subject.Method(method), .. place is null ? [] : new[] { place.Subject }, .. ProgramPlace.TypeIn(writers[0].Type!.DisplayName!, place)],
            evidenceIds: [callsId, textId, .. pathIds, .. caveatIds],
            messageFormat: one ? OneUnsent : ManyUnsent,
            doubt: "The other end may send something without having received the text, or another part of the program may still write and flush.");
    }

    private static (string Name, ProgramPlace? Place, string[] PathIds) PlaceOf(RuleContext context, ClrObject obj, HeapHolders holders, string what)
    {
        string type = obj.Type!.DisplayName!;
        if (holders.ChainTo(obj.Address) is not { } chain)
        {
            return (type, null, []);
        }

        ProgramPlace? place = ProgramPlace.On(context.Heap, chain);
        return (ProgramPlace.NameOf(type, place, chain.Root), place, [context.AddEvidence(context.Heap.DescribePath(chain.Root, chain.Path, $"How {chain.Root.Name} reaches {what}"))]);
    }

    /// <param name="Call">An async call of the program.</param>
    /// <param name="Task">What it waits for, itself or through other calls.</param>
    private readonly record struct Wait(AsyncHangRule.Call Call, ClrObject Task);
}
