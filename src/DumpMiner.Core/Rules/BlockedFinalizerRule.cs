// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Collections.Frozen;
using System.Globalization;
using System.Text;
using DumpMiner.Analysis;
using Microsoft.Diagnostics.Runtime;

namespace DumpMiner.Rules;

/// <summary>DM0005: the finalizer thread is blocked inside a finalizer.</summary>
internal sealed class BlockedFinalizerRule : IRule
{
    private const int MaxWaiters = 5;

    public RuleDescriptor Descriptor { get; } = new()
    {
        Id = "DM0005",
        Title = "Blocked finalizer",
        Problem = "blocked-finalizer",
        Cost = RuleCost.Stacks,
        HeapAccess = HeapAccess.Objects,
        ReadsWaits = true,
        Description =
            "Reports a finalizer thread that is blocked in a finalizer, waiting for a lock, an event, a task or another "
            + "thread, in managed code or in native code that it called. The runtime runs all finalizers on that one "
            + "thread, so while it waits no other finalizer runs, and every object queued for finalization stays in "
            + "memory with everything it references. A finalizer that calls Thread.Sleep with no timeout, as its code "
            + "shows, is reported too, and so is one that waits for the other side of a network connection or a pipe to "
            + "answer with no timeout that the dump shows; one that is only slow, such as one that sleeps for a while, is not.",
        MessageFormat = CompositeFormat.Parse("The finalizer thread is blocked in {0}, waiting for {1}, so no other finalizer can run."),
    };

    public RuleResult Evaluate(RuleContext context, CancellationToken cancellationToken)
    {
        if (context.Stacks.Activities.FirstOrDefault(a => a.Thread.IsFinalizer) is not { } finalizer)
        {
            // A damaged dump can have lost it; the rule then does not rule its problem out.
            const string none = "The dump has no live finalizer thread.";
            return context.Stacks.LostThreads > 0 ? new RuledOut(none) : new NotApplicable(none);
        }

        Subject finalizerThread = Subject.Thread(finalizer.Thread.ManagedThreadId);

        // .NET's own code sleeps between two looks at something that other code has to change, so that sleep is a wait. So is
        // such a look.
        bool looks = finalizer is { Blocking: Blocking.Sleep, WaitsFor: WaitTarget.Signal } || LooksAtSocket(finalizer);
        SleepCheck? sleep = !looks && context.Session is { } session ? finalizer.CheckSleep(session) : null;
        if (sleep is { ForGood: null })
        {
            return new Inconclusive(
                OutcomeReason.ImageNotFound,
                $"The finalizer thread sleeps in Thread.Sleep, called from {ClrMapping.MethodName(sleep.Caller)}, and neither the dump nor this machine "
                + $"has the code of {SleepEvidence.FileName(sleep.Caller)}, so whether it sleeps for good, which blocks every other finalizer, was not checked.");
        }

        NativeWait? native = finalizer is { WaitsFor: WaitTarget.NativeCode, Caller: not null } && context.Session is { } dump
            ? NativeWait.Read(dump, finalizer.Thread.OSThreadId, cancellationToken)
            : null;
        if (native is null && finalizer is { WaitsFor: WaitTarget.NativeCode, Caller: { } caller } && context.Session is { } unread && !NativeWait.CanRead(unread))
        {
            return new Inconclusive(
                OutcomeReason.PlatformNotSupported,
                $"The finalizer thread is in native code that {ClrMapping.MethodName(caller)} called. DumpMiner reads the native frames of x64 Windows and x64 Linux dumps only, "
                + "so whether the thread waits there, which blocks every other finalizer, was not checked.");
        }

        if (RuleSupport.RunsUnseenCode(context, finalizer, cancellationToken))
        {
            return RuleSupport.UnseenCode(context, "The finalizer thread runs", "whether it is blocked, which blocks every other finalizer,");
        }

        PeerWait? peer = PeerWait.Of(finalizer);
        if (sleep is not { ForGood: true } && native is null && peer is null or { TimeoutMs: > 0 } && (!(finalizer.IsBlocked || looks) || finalizer.Caller is null))
        {
            string reason = finalizer switch
            {
                { Caller: { } waiting } when peer is { TimeoutMs: { } timeout } => string.Create(
                    CultureInfo.InvariantCulture,
                    $"The finalizer thread is running {ClrMapping.MethodName(waiting)}, which waits for {peer.WaitsFor}, not blocked: the socket's timeout of {timeout:N0} ms ends the wait."),
                { Caller: { } running, Blocking: Blocking.Sleep } when sleep is not null =>
                    $"The finalizer thread is running {ClrMapping.MethodName(running)}, which sleeps, not blocked: nowhere does its code pass Thread.Sleep the infinite timeout as a constant.",
                { Caller: { } running } => $"The finalizer thread is running {ClrMapping.MethodName(running)}{(finalizer.Blocking == Blocking.Sleep ? ", which sleeps" : "")}, not blocked.",
                _ when finalizer.Frames.Any(f => f.Method is not null) => "The finalizer thread is in the core library, not in a finalizer of the application.",
                _ => "The finalizer thread is idle, waiting for objects to finalize.",
            };
            return new RuledOut(reason) { Subjects = [finalizerThread] };
        }

        string stackId = context.AddStackOf(finalizer.Thread) ?? throw new InvalidOperationException("A live thread has no stack group.");
        (string finalizerName, List<Subject> subjects) = Name(finalizer);
        subjects.Add(finalizerThread);
        List<string> evidenceIds = [stackId];
        (string waitsFor, string waitEvidenceId, ClrThread? waitedFor) = native is not null
            ? NativeWaitOf(context, finalizer, native, subjects, evidenceIds)
            : peer is not null
                ? (peer.WaitsFor, stackId, null)
                : WaitOf(context, finalizer, sleep, stackId, subjects, evidenceIds);
        AddWaitersFor(context, finalizer.Thread, subjects, evidenceIds);

        Finding finding = context.CreateFinding(
            FindingRole.Cause,
            Severity.High,
            peer is null ? Confidence.High : Confidence.Medium,
            arguments:
            [
                new MessageArgument { Text = finalizerName, EvidenceId = stackId },
                new MessageArgument { Text = waitsFor, EvidenceId = waitEvidenceId },
            ],
            subjects: subjects,
            evidenceIds: evidenceIds,
            doubt: peer?.Doubt);

        // A deadlock that holds what the finalizer waits for is why the finalizer is blocked.
        Subject? owner = waitedFor is null ? null : Subject.Thread(waitedFor.ManagedThreadId);
        return new Detected([finding])
        {
            Links =
            [
                .. context.PriorFindings
                    .Where(f => owner is not null && f.Problem == "deadlock" && f.Subjects.Contains(owner))
                    .LinkTo(finding),
            ],
        };
    }

    /// <summary>What the finalizer thread waits for in managed code, with the evidence that shows it and the thread it waits for, when one is known.</summary>
    private static (string WaitsFor, string EvidenceId, ClrThread? Thread) WaitOf(
        RuleContext context, ThreadActivity finalizer, SleepCheck? sleep, string stackId, List<Subject> subjects, List<string> evidenceIds)
    {
        if (context.Locks.WaitedBy(finalizer.Thread) is { } waited)
        {
            string lockId = context.AddEvidence(new LockTableEvidence { Title = "Lock the finalizer thread waits for", Locks = [waited.ToEntry()] });
            evidenceIds.Add(lockId);
            subjects.AddRange(waited.Type is { } type ? [Subject.Type(type)] : []);
            string held = $"a lock on {waited.Type ?? ContendedLock.UnknownType}";
            if (waited.Owner is { } owner)
            {
                held += $" held by thread {RuleSupport.Id(owner)}";
                AddThread(context, owner, subjects, evidenceIds);
            }

            return (held, lockId, waited.Owner);
        }

        if (sleep is { ForGood: true })
        {
            evidenceIds.AddRange(SleepEvidence.ReadOutsideTheDump(context, [sleep]));
            return ("a sleep with no timeout to end", stackId, null);
        }

        if (context.Waits.Of(finalizer.Thread) is [var wait, ..] waits && TextOf(wait) is { } text)
        {
            AddThread(context, wait.On, subjects, evidenceIds);
            return (waits.Count > 1 ? $"{text}, among others" : text, stackId, wait.On);
        }

        string waitsFor = finalizer switch
        {
            { WaitsForTask: true } => "a task",
            { Blocking: Blocking.Lock } => "a lock",
            { Blocking: Blocking.Join } => "another thread to end",
            { Blocking: Blocking.Sleep or Blocking.None } when ClosesSocket(finalizer) => "every call that uses the socket it closes to end",
            { Blocking: Blocking.Sleep } => "what it checks between short sleeps to change",
            _ => "a signal",
        };
        return (waitsFor, stackId, null);
    }

    private static string? TextOf(ThreadWait wait) => wait.Kind switch
    {
        WaitKind.Thread => $"thread {RuleSupport.Id(wait.On)} to end",
        WaitKind.Task => $"a task that thread {RuleSupport.Id(wait.On)} runs",
        WaitKind.ReaderWriterLock => $"a reader-writer lock held by thread {RuleSupport.Id(wait.On)}",
        WaitKind.WaitingWriter => $"a reader-writer lock that thread {RuleSupport.Id(wait.On)} waits to write",
        WaitKind.CancellationCallback => $"a cancellation callback that thread {RuleSupport.Id(wait.On)} runs",
        WaitKind.StaticConstructor => $"a static constructor that thread {RuleSupport.Id(wait.On)} runs",
        WaitKind.Signal => $"a signal that only code on thread {RuleSupport.Id(wait.On)} gives",
        _ => null,
    };

    /// <summary>What the finalizer thread waits for in the native code it called, with the evidence that shows it and the thread that holds the lock, when it is a thread of .NET.</summary>
    private static (string WaitsFor, string EvidenceId, ClrThread? Thread) NativeWaitOf(
        RuleContext context, ThreadActivity finalizer, NativeWait wait, List<Subject> subjects, List<string> evidenceIds)
    {
        string what = wait.Kind switch
        {
            NativeWaitKind.Lock => "a lock",
            NativeWaitKind.Thread => "a native thread to end",
            _ => "a signal",
        };
        string where = wait.Kind == NativeWaitKind.Lock ? $"inside {wait.Library}" : $"in {wait.Library}";
        ClrThread? owner = wait.OwnerId is { } id ? context.Runtime.Threads.FirstOrDefault(t => t.IsAlive && t.OSThreadId == id) : null;
        string holder = (owner, wait.OwnerId) switch
        {
            ({ } thread, _) => $" held by thread {RuleSupport.Id(thread)}",
            (null, { } native) => $" held by a native thread, 0x{native:x}",
            _ => "",
        };
        string evidenceId = context.AddEvidence(new CounterEvidence
        {
            Title = $"The native frames of thread {RuleSupport.Id(finalizer.Thread)} show that it waits for {what} {where}{(wait.Function is { } function ? $", in {function}" : "")}"
                + (wait.OwnerId is null ? "" : $"; the lock's memory names thread 0x{wait.OwnerId:x} as its holder"),
            Name = "native-waits",
            Value = 1,
            Unit = CounterUnit.Count,
        });
        evidenceIds.Add(evidenceId);
        subjects.Add(Subject.Module(wait.Library));
        if (owner is not null)
        {
            AddThread(context, owner, subjects, evidenceIds);
        }

        return ($"{what} {where}{holder}", evidenceId, owner);
    }

    /// <summary>Adds the locks that the finalizer thread holds while it waits and that other threads wait for: what they need may be what it waits for.</summary>
    private static void AddWaitersFor(RuleContext context, ClrThread finalizer, List<Subject> subjects, List<string> evidenceIds)
    {
        List<ContendedLock> held = [.. context.Locks.Locks.Where(l => l.Owner?.Address == finalizer.Address)];
        if (held.Count == 0)
        {
            return;
        }

        evidenceIds.Add(context.AddEvidence(new LockTableEvidence
        {
            Title = $"{(held.Count == 1 ? "Lock" : "Locks")} the finalizer thread holds while it waits, and the threads that wait for {(held.Count == 1 ? "it" : "them")}",
            Locks = [.. held.Select(static l => l.ToEntry())],
        }));
        foreach (ClrThread waiter in held.SelectMany(static l => l.Waiters).Take(MaxWaiters))
        {
            AddThread(context, waiter, subjects, evidenceIds);
        }
    }

    private static void AddThread(RuleContext context, ClrThread thread, List<Subject> subjects, List<string> evidenceIds)
    {
        Subject subject = Subject.Thread(thread.ManagedThreadId);
        if (!subjects.Contains(subject))
        {
            subjects.Add(subject);
            evidenceIds.AddRange(context.AddStacksOf([thread]).Except(evidenceIds));
        }
    }

    // Closing a socket waits until no call uses its handle any more, on .NET and on .NET Framework.
    private static bool ClosesSocket(ThreadActivity finalizer) =>
        finalizer.Frames.Any(static f => f.Method is { Name: "CloseAsIs", Type.Name: "System.Net.Sockets.SafeSocketHandle" or "System.Net.Sockets.SafeCloseSocket" });

    // While a call still uses the handle, closing the socket tries again and again to end that call, and spins, yields or
    // sleeps in between.
    private static bool LooksAtSocket(ThreadActivity finalizer) =>
        ClosesSocket(finalizer) && finalizer.Frames.Any(static f => f.Method is { Name: "TryUnblockSocket" } or { Type.Name: "System.Threading.SpinWait" });

    /// <summary>
    /// The finalizer on the stack, as the finding names it: the outermost <c>Finalize</c> above the runtime's call into
    /// finalizers, or, when only the core library's is there, as for a <c>SafeHandle</c>, the method it called. An
    /// inherited finalizer says nothing of the object, so the type whose code it runs is named too.
    /// </summary>
    private static (string Name, List<Subject> Subjects) Name(ThreadActivity finalizer)
    {
        List<ClrMethod> methods = [.. finalizer.Frames.Select(static f => f.Method).OfType<ClrMethod>().Where(static m => !ClrMapping.IsCoreLibrary(m))];
        int at = methods.FindLastIndex(static m => m.Name == "Finalize");
        ClrMethod method = methods[at < 0 ? ^1 : at];
        string name = ClrMapping.MethodName(method);
        ClrType type = method.Type;
        for (int i = at - 1; i >= 0 && Derives(methods[i].Type, type); i--)
        {
            type = methods[i].Type;
        }

        return at < 0 || type.MethodTable == method.Type.MethodTable || type.Name is null
            ? (name, [Subject.Method(name)])
            : ($"{name} of {type.Name}", [Subject.Method(name), Subject.Type(type.Name)]);
    }

    /// <summary>Whether <paramref name="type"/> is <paramref name="ancestor"/> or derives from it.</summary>
    private static bool Derives(ClrType type, ClrType ancestor)
    {
        for (ClrType? t = type; t is not null; t = t.BaseType)
        {
            if (t.MethodTable == ancestor.MethodTable)
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>A wait for the other side of a network connection or a pipe. Only that side, or a timeout, ends it.</summary>
    /// <param name="WaitsFor">What the wait is for, as the message says it.</param>
    /// <param name="TimeoutMs">The timeout that ends it; null when there is none, or the dump does not show it.</param>
    /// <param name="Doubt">Why the finding is not certain.</param>
    private sealed record PeerWait(string WaitsFor, int? TimeoutMs, string Doubt)
    {
        private const string Socket = "System.Net.Sockets.Socket";

        private static readonly FrozenDictionary<(string Type, string Method), string> Calls = new Dictionary<(string, string), string>
        {
            [(Socket, "Receive")] = "the other side of a network connection to answer",
            [(Socket, "ReceiveFrom")] = "a network message to arrive",
            [(Socket, "ReceiveMessageFrom")] = "a network message to arrive",
            [(Socket, "Accept")] = "another program to connect",
            [("System.IO.Pipes.PipeStream", "ReadCore")] = "the other side of a pipe to answer",
            [("System.IO.Pipes.PipeStream", "Read")] = "the other side of a pipe to answer",
            [("System.IO.Pipes.PipeStream", "ReadByte")] = "the other side of a pipe to answer",
            [("System.IO.Pipes.NamedPipeServerStream", "WaitForConnection")] = "another program to connect to a pipe",
        }.ToFrozenDictionary();

        /// <summary>The wait of a finalizer's synchronous call; null when it does not wait for another side.</summary>
        public static PeerWait? Of(ThreadActivity finalizer)
        {
            // HttpClient ends a synchronous call of its own accord.
            if (finalizer is not { WaitsFor: WaitTarget.Io, Caller: not null } || finalizer.Frames.Any(static f => f.Method?.Type.Name == "System.Net.Http.HttpMessageInvoker"))
            {
                return null;
            }

            string? waitsFor = finalizer.Frames
                .Take(finalizer.CallerIndex)
                .Select(static f => f.Method is { Name: { } name, Type.Name: { } type } ? Calls.GetValueOrDefault((type, name)) : null)
                .FirstOrDefault(static c => c is not null);
            if (waitsFor is null)
            {
                return null;
            }

            // Outside Windows .NET itself keeps a socket's timeout; Windows keeps it in the operating system, out of the dump.
            const string open = "One dump cannot show how long the other side takes";
            int? timeout = finalizer.CalledObject(Socket) is { } socket && socket.TryReadObjectField("_handle", out ClrObject handle)
                && handle.TryReadField("_receiveTimeout", out int read) ? read : null;
            return timeout is null && waitsFor.Contains("network", StringComparison.Ordinal)
                ? new PeerWait(waitsFor, null, $"{open}, and this one does not show whether the socket has a timeout that ends the wait.")
                : new PeerWait(waitsFor, timeout > 0 ? timeout : null, $"{open}.");
        }
    }
}
