// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Globalization;
using System.Text;
using DumpMiner.Analysis;
using Microsoft.Diagnostics.Runtime;
using static DumpMiner.Rules.HeapFindings;

namespace DumpMiner.Rules;

/// <summary>
/// A full channel that calls of the program wait to write to, and that no async call, thread or timer that can still run
/// reads. Found from the channel back to what references it: code reads a channel through the channel or its reader, which
/// it holds itself or in an object that it works on, a few objects away, as when a worker reads from a queue of the program
/// that wraps the channel. What holds only the channel's writer does not count, nor what references the waiting writes, as
/// a cancellation token does.
/// </summary>
internal sealed class UnreadChannel : BlockedResource
{
    public static readonly CompositeFormat Calls =
        CompositeFormat.Parse("{0} of {1} may wait forever: each awaits room in the full channel {2}, which no async call, thread or timer that can still run reads.");

    public static readonly CompositeFormat OneCall =
        CompositeFormat.Parse("{0} of {1} may wait forever: it awaits room in the full channel {2}, which no async call, thread or timer that can still run reads.");

    public static readonly CompositeFormat CallsAndEnd =
        CompositeFormat.Parse("{0} of {1} may wait forever: each awaits room in the full channel {2}, which no async call, thread or timer that can still run reads; {3} {4}.");

    public static readonly CompositeFormat OneCallAndEnd =
        CompositeFormat.Parse("{0} of {1} may wait forever: it awaits room in the full channel {2}, which no async call, thread or timer that can still run reads; {3} {4}.");

    // A token leads to every call that registered with it.
    private const string Registration = ClrHosts.CallbackType;

    // Of how many channels the search looks for what keeps them alive.
    private const int MaxPaths = 20;

    // The fields of a channel with what a program can hold in its place.
    private static readonly string[] Parts = ["<Reader>k__BackingField", "<Writer>k__BackingField"];

    private UnreadChannel(ClrObject channel, IReadOnlyList<(ClrObject Write, AsyncHangRule.WaitChain Chain)> waits)
    {
        Channel = channel;
        Waits = waits;
        Waiting = new HashSet<ulong>([.. waits.SelectMany(static w => w.Chain.Objects), .. waits.Select(static w => w.Write.Address)]);
    }

    public ClrObject Channel { get; }

    public override IReadOnlySet<ulong> Waiting { get; }

    /// <summary>The writes that calls of the program wait for, each with what waits for it.</summary>
    public IReadOnlyList<(ClrObject Write, AsyncHangRule.WaitChain Chain)> Waits { get; }

    /// <summary>The field that holds the channel, the program's first, as a field subject names it; null when no field does.</summary>
    public string? Field { get; private set; }

    /// <summary>What shows that the code that read the channel is over; null when nothing does.</summary>
    public EndedReader? Reader { get; private set; }

    /// <summary>What to call the channel: the field that holds it, or its type.</summary>
    public string Name => Field ?? Channel.Type?.DisplayName ?? HeapGraph.UnknownType;

    // A chain of references from a root to it.
    private RootChain? Path { get; set; }

    /// <summary>
    /// The full channels that nothing which can still run reads: those to report, and those that are not, since code that
    /// does not run now can look the channel up, as a request does that asks for the next item, and nothing shows that a
    /// reader is over.
    /// </summary>
    /// <param name="context">The dump.</param>
    /// <param name="waits">What waits for each source of a <c>ValueTask</c> that code which can still run reaches.</param>
    /// <param name="cannotRun">Objects that wait forever for something else.</param>
    /// <param name="quietStacks">The stacks of threads that run no code of the program, or sleep for good.</param>
    /// <param name="references">Who references each object of the heap.</param>
    /// <param name="cancellationToken">Stops the search.</param>
    public static (List<UnreadChannel> Unread, List<UnreadChannel> Open) Find(
        RuleContext context, IReadOnlyDictionary<ulong, (ClrObject Source, AsyncHangRule.WaitChain Chain)> waits, IReadOnlySet<ulong> cannotRun, Func<HashSet<string>> quietStacks, Func<HeapHolders> references, CancellationToken cancellationToken)
    {
        if (!waits.Values.Any(static w => w.Source.Type?.DisplayName is { } type && ClrChannels.IsOperation(type)))
        {
            return ([], []);
        }

        List<UnreadChannel> channels = [];
        foreach (ClrObject channel in context.Instances.Of(InstanceKind.BoundedChannel).Where(c => context.Heap.IsLive(c.Address)))
        {
            cancellationToken.ThrowIfCancellationRequested();
            (ClrObject, AsyncHangRule.WaitChain)[] writes = [.. ClrChannels.BlockedWrites(channel).Where(waits.ContainsKey).Select(w => waits[w])];
            if (writes.Length > 0)
            {
                channels.Add(new UnreadChannel(channel, writes));
            }
        }

        if (channels.Count == 0)
        {
            return ([], []);
        }

        HeapHolders holders = references();
        Search(context, holders, [.. channels.Select(static c => (c, (IReadOnlyList<ulong>)[c.Channel.Address]))], cannotRun, quietStacks, cancellationToken);
        UnreadChannel[] unread = [.. channels.Where(static c => !c.IsServed)];
        foreach ((int index, UnreadChannel channel) in unread.Index())
        {
            channel.Field = Parts.Select(part => channel.Channel.TryReadObjectField(part, out ClrObject held) ? held.Address : 0).Prepend(channel.Channel.Address)
                .SelectMany(holders.Of).Select(static h => h.Field).FirstOrDefault(static f => ClrTasks.IsProgramMethod(f) && !f.Contains("+<", StringComparison.Ordinal));
            channel.Path = index < MaxPaths ? holders.ChainTo(channel.Channel.Address, around: Registration) : null;
        }

        bool hasServices = context.Instances.Of(InstanceKind.ServiceScope).Count > 0;
        ILookup<bool, UnreadChannel> open = unread.ToLookup(c => c.Reader is null && (c.IsOpen || hasServices));
        return ([.. open[false]], [.. open[true]]);
    }

    /// <summary>The calls of each method that wait to write to channels of one name, the method with the most calls first.</summary>
    public static List<UnreadCalls> Groups(IEnumerable<UnreadChannel> channels) =>
        [
            .. channels
                .SelectMany(static c => c.Waits.SelectMany(w => w.Chain.Calls.Select(call => (Call: call, w.Write, Channel: c))))
                .GroupBy(static c => (c.Call.Method, c.Channel.Name))
                .Select(static g => new UnreadCalls(g.Key.Method, g.Key.Name, [.. g.DistinctBy(static c => c.Call.Address)]))
                .OrderByDescending(static g => g.Calls.Count)
                .ThenBy(static g => g.Method, StringComparer.Ordinal),
        ];

    /// <summary>
    /// The finding on calls of one method that wait to write to channels of one name, with medium confidence: code that has
    /// not run yet may read the channel. The evidence is the calls, what keeps a channel alive, and the end of its reader,
    /// which <paramref name="links"/> gets as the cause when an earlier finding is about it.
    /// </summary>
    public static Finding Report(RuleContext context, UnreadCalls group, string[] caveatIds, List<CausalLink> links)
    {
        bool one = group.Calls.Count == 1;
        string count = RuleSupport.Count(group.Calls.Count, "call", "calls");
        string countId = context.AddEvidence(AsyncHangRule.Calls(
            context,
            group.Method,
            [.. group.Calls.Select(static c => (c.Call, c.Write))],
            $"{count} of {group.Method} that {(one ? "awaits" : "await")} room in the full channel {group.Channel}, which no async call, thread or timer that can still run reads"));

        UnreadChannel channel = group.Calls.Select(static c => c.Channel)
            .OrderByDescending(static c => c.Reader is { Exception: not null }).ThenByDescending(static c => c.Reader is not null).ThenByDescending(static c => c.Path is not null).First();
        string? pathId = channel.Path is { } chain ? context.AddEvidence(context.Heap.DescribePath(chain.Root, chain.Path, $"What keeps the channel {group.Channel} alive")) : null;

        List<Subject> subjects = [Subject.Method(group.Method), channel.Field is { } field ? Subject.Field(field) : Subject.Type(group.Channel)];
        string? endId = null;
        MessageArgument[] end = [];
        if (channel.Reader is { } reader)
        {
            string ended = "has ended";
            if (reader.Exception is { } exception)
            {
                ExceptionDetail detail = context.Describe(exception);
                endId = context.AddEvidence(new ExceptionEvidence { Title = $"{detail.Type}, with which {reader.Who} failed", Exception = detail });
                ended = $"failed with {detail.Type}";
                subjects.Add(Subject.Type(detail.Type));
            }
            else
            {
                endId = context.AddEvidence(new CounterEvidence
                {
                    Title = $"{Capital(reader.Who)} has ended, and {reader.Holder} leads to the channel",
                    Name = "ended-readers",
                    Value = 1,
                    Unit = CounterUnit.Count,
                    Objects = FirstObjects(context.Runtime.Heap, [reader.Task]),
                });
            }

            subjects.Add(reader.Method is { } method ? Subject.Method(method) : Subject.Field(reader.Field!));
            end = [new MessageArgument { Text = reader.Who, EvidenceId = endId }, new MessageArgument { Text = ended, EvidenceId = endId }];
        }

        Finding finding = context.CreateFinding(
            FindingRole.Cause,
            Severity.High,
            GivenStackGaps(Confidence.Medium, context.Heap.UnscannedThreads.Count),
            arguments:
            [
                new MessageArgument { Text = count, EvidenceId = countId },
                new MessageArgument { Text = group.Method, EvidenceId = countId },
                new MessageArgument { Text = group.Channel, EvidenceId = pathId ?? countId },
                .. end,
            ],
            subjects: subjects,
            evidenceIds: [countId, .. new[] { pathId, endId }.OfType<string>(), .. caveatIds],
            messageFormat: (one, end.Length == 0) switch
            {
                (true, true) => OneCall,
                (true, false) => OneCallAndEnd,
                (false, true) => Calls,
                (false, false) => CallsAndEnd,
            },
            doubt: DoubtGivenStackGaps(
                "Code that did not run when the dump was taken may still read the channel, such as the handler of an event or of a later request; the dump cannot show such code.",
                context.Heap.UnscannedThreads.Count));
        if (channel.Reader is { Exception: not null, Method: { } failed })
        {
            links.AddRange(context.PriorFindings
                .Where(f => f.Problem == "unobserved-task-exception" && f.Subjects.Contains(Subject.Method(failed)) && f.Subjects.Any(s => s.Kind == SubjectKind.Type && subjects.Contains(s)))
                .LinkTo(finding));
        }

        return finding;
    }

    /// <summary>The full channels that are not reported because code that does not run now can look them up: as a sentence for a message and as evidence.</summary>
    public static string[] NotReported(RuleContext context, List<UnreadChannel> open, out string sentence)
    {
        List<UnreadCalls> groups = Groups(open);
        int calls = groups.SelectMany(static g => g.Calls).DistinctBy(static c => c.Call.Address).Count();
        sentence = groups.Count == 0
            ? string.Empty
            : string.Create(CultureInfo.InvariantCulture, $" {(calls == 1 ? "1 call awaits" : $"{Count(calls)} calls await")} room in a full channel that no async call, thread or timer reads now, ")
                + $"but code that runs later can look the channel up, so {(calls == 1 ? "it is" : "they are")} not reported.";
        return
        [
            .. groups.Select(g => context.AddEvidence(new CounterEvidence
            {
                Title = $"{RuleSupport.Count(g.Calls.Count, "call", "calls")} of {g.Method} {(g.Calls.Count == 1 ? "awaits" : "await")} room in the full channel {g.Channel}, which no async call, thread or timer reads now: "
                    + "not reported, since code that runs later can look the channel up in a static field or a service provider",
                Name = "full-channels-not-reported",
                Value = g.Calls.Count,
                Unit = CounterUnit.Count,
            })),
        ];
    }

    private static string Capital(string text) => string.Concat(text[..1].ToUpperInvariant(), text.AsSpan(1));

    // Task.Run and a call that runtime async ran name no method once they are over; the exception's stack does: the
    // outermost method of the object that holds the task, else of the program. What awaited the task is outside of both.
    private static string? OutermostMethod(RuleContext context, ClrException exception, string holder)
    {
        string[] methods = [.. context.RuntimeAsync.MethodsOf(exception).OfType<string>().Select(static m => Subject.Method(m).Id).Where(ClrTasks.IsProgramMethod)];
        return Array.Find(methods, m => IsOf(m, holder)) ?? methods.FirstOrDefault();
    }

    private static bool IsOf(string method, string type) => method.StartsWith($"{ClrTasks.WithoutTypeArguments(type)}.", StringComparison.Ordinal);

    // A task of an object on the way to the channel that failed, or an async method of that object's own type that is
    // over: what read the channel, most likely. The nearest to the channel is met first; one that failed says more.
    protected override void Met(RuleContext context, ClrObject holder)
    {
        if (Reader is { Exception: not null } || holder is not { IsArray: false, Type: { DisplayName: { } name } type } || OnlyHolds(name))
        {
            return;
        }

        foreach (ClrObject task in holder.EnumerateReferences(carefully: true))
        {
            if (task.Type is not { DisplayName: { } taskType } || !ClrTasks.IsTask(task.Type) || ClrTasks.State(task) is not { } state || (state & ClrTasks.Completed) == 0)
            {
                continue;
            }

            ClrException? exception = ClrTasks.Fault(task);
            string? method = ClrTasks.AsyncMethod(taskType) ?? (exception is null ? null : OutermostMethod(context, exception, name));
            if (exception is null && (Reader is not null || method is null || !IsOf(method, name)))
            {
                continue;
            }

            string? field = ClrTasks.IsTask(type) ? null : context.Heap.FieldId(holder.Address, task.Address);
            if (method is not null || field is not null)
            {
                Reader = new EndedReader(task.Address, method, field, name, exception);
                if (exception is not null)
                {
                    return;
                }
            }
        }
    }
}

/// <summary>A task that is over and that an object on the way to a channel holds, so what read the channel is over.</summary>
/// <param name="Task">Its address.</param>
/// <param name="Method">The async method it ran; null when its type does not say.</param>
/// <param name="Field">The field that holds it, as a field subject names it; null when none does.</param>
/// <param name="Holder">The type of the object that holds it.</param>
/// <param name="Exception">What it failed with; null when it did not fail.</param>
internal sealed record EndedReader(ulong Task, string? Method, string? Field, string Holder, ClrException? Exception)
{
    /// <summary>What to call it in a sentence.</summary>
    public string Who => Method ?? $"the task in {Field}";
}

/// <summary>The calls of one method that wait to write to channels of one name, each with its write and the channel.</summary>
internal sealed record UnreadCalls(string Method, string Channel, IReadOnlyList<(AsyncHangRule.Call Call, ClrObject Write, UnreadChannel Channel)> Calls);
