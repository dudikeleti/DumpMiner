// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Runtime.CompilerServices;
using DumpMiner.CrashContract;

namespace DumpMiner.CrashPrograms.Shapes;

/// <summary>
/// Statements that take a value back out of a task that was made with it. Optimized code needs no task for that: it goes on
/// with the value, and can find only then that the object is missing that the method was called on which made the task.
/// </summary>
public sealed class TaskShapes : ShapeSet
{
    private static readonly ValueSource s_link = Element("TaskShapes+Chain.Links[1]").AsKey();

    public override IReadOnlyList<CrashShape> All { get; }

    public TaskShapes() => All =
    [
        Async(nameof(AwaitedDone), static c => AwaitedDone(c), s_link),
        Async(nameof(AwaitedReady), static c => AwaitedReady(c), s_link),
        Async(nameof(AwaitedSettled), static c => AwaitedSettled(c), s_link),
        Async(nameof(ConfiguredDone), static c => ConfiguredDone(c), s_link),
        Async(nameof(ConfiguredReady), static c => ConfiguredReady(c), s_link),
        Async(nameof(ConfiguredSettled), static c => ConfiguredSettled(c), s_link),
        Async(nameof(ReadyAsTask), static c => ReadyAsTask(c), s_link),
        Async(nameof(AwaitedOwn), static c => AwaitedOwn(c), s_link),
        Async(nameof(AwaitedEither), static c => AwaitedEither(c, 1), s_link),
        Async(nameof(AwaitedNext), static c => AwaitedNext(c), Return("TaskShapes+Link.GetNext").AsKey(), Field("TaskShapes+Link.Next")),
        Async(nameof(ResultOfDone), static c => Task.FromResult(ResultOfDone(c)), s_link),
        Async(nameof(ResultOfReady), static c => Task.FromResult(ResultOfReady(c)), s_link),
        Async(nameof(ResultOfSettled), static c => Task.FromResult(ResultOfSettled(c)), s_link),
        Async(nameof(GotOfDone), static c => Task.FromResult(GotOfDone(c)), s_link),
        Async(nameof(GotOfReady), static c => Task.FromResult(GotOfReady(c)), s_link),
        Async(nameof(GotOfConfigured), static c => Task.FromResult(GotOfConfigured(c)), s_link),
        Async(nameof(ResultOfNext), static c => Task.FromResult(ResultOfNext(c)), Return("TaskShapes+Link.GetNext").AsKey(), Field("TaskShapes+Link.Next")),
    ];

    private CrashShape Async(string method, Func<Chain, Task> run, params IReadOnlyList<ValueSource> sources) =>
        Null(method, () => run(new()).GetAwaiter().GetResult(), sources) with { HeldAtThrow = true };

    private static async Task<string> AwaitedDone(Chain chain)
    {
        await Task.Yield();
        return "" + (await chain.Links[1].Done()).Me.Name + chain.Spare.Name;
    }

    private static async Task<string> AwaitedReady(Chain chain)
    {
        await Task.Yield();
        return "" + (await chain.Links[1].Ready()).Me.Name + chain.Spare.Name;
    }

    private static async Task<string> AwaitedSettled(Chain chain)
    {
        await Task.Yield();
        return "" + (await chain.Links[1].Settled()).Me.Name + chain.Spare.Name;
    }

    private static async Task<string> ConfiguredDone(Chain chain)
    {
        await Task.Yield();
        return "" + (await chain.Links[1].Done().ConfigureAwait(false)).Me.Name + chain.Spare.Name;
    }

    private static async Task<string> ConfiguredReady(Chain chain)
    {
        await Task.Yield();
        return "" + (await chain.Links[1].Ready().ConfigureAwait(false)).Me.Name + chain.Spare.Name;
    }

    private static async Task<string> ConfiguredSettled(Chain chain)
    {
        await Task.Yield();
        return "" + (await chain.Links[1].Settled().ConfigureAwait(false)).Me.Name + chain.Spare.Name;
    }

    private static async Task<string> ReadyAsTask(Chain chain)
    {
        await Task.Yield();
        return "" + (await chain.Links[1].Ready().AsTask()).Me.Name + chain.Spare.Name;
    }

    private static async Task<string> AwaitedOwn(Chain chain)
    {
        await Task.Yield();
        return "" + (await Task.FromResult(chain.Links[1].Me)).Name + chain.Spare.Name;
    }

    private static async Task<string> AwaitedEither(Chain chain, int at)
    {
        await Task.Yield();
        return "" + (await chain.Links[1].DoneOrKept(at)).Me.Name + chain.Spare.Name;
    }

    private static async Task<string> AwaitedNext(Chain chain)
    {
        await Task.Yield();
        return "" + (await chain.Spare.GetNext()).Me.Name + chain.Spare.Name;
    }

    [MethodImpl(OnTheStack)]
    private static string ResultOfDone(Chain chain) => "" + chain.Links[1].Done().Result.Me.Name + chain.Spare.Name;

    [MethodImpl(OnTheStack)]
    private static string ResultOfReady(Chain chain) => "" + chain.Links[1].Ready().Result.Me.Name + chain.Spare.Name;

    [MethodImpl(OnTheStack)]
    private static string ResultOfSettled(Chain chain) => "" + chain.Links[1].Settled().Result.Me.Name + chain.Spare.Name;

    [MethodImpl(OnTheStack)]
    private static string GotOfDone(Chain chain) => "" + chain.Links[1].Done().GetAwaiter().GetResult().Me.Name + chain.Spare.Name;

    [MethodImpl(OnTheStack)]
    private static string GotOfReady(Chain chain) => "" + chain.Links[1].Ready().GetAwaiter().GetResult().Me.Name + chain.Spare.Name;

    [MethodImpl(OnTheStack)]
    private static string GotOfConfigured(Chain chain) => "" + chain.Links[1].Ready().ConfigureAwait(false).GetAwaiter().GetResult().Me.Name + chain.Spare.Name;

    [MethodImpl(OnTheStack)]
    private static string ResultOfNext(Chain chain) => "" + chain.Spare.GetNext().Result.Me.Name + chain.Spare.Name;

    private sealed class Chain
    {
        public readonly Link[] Links = [new(), null];
        public readonly Link Spare = new();
    }

    private sealed class Link
    {
        private static readonly Task<Link> s_kept = Task.FromResult(new Link());

        public readonly string Name = "a";
        public readonly Link Next;

        public Link Me => this;

        public Task<Link> Done() => Task.FromResult(this);

        public ValueTask<Link> Ready() => new(this);

        public ValueTask<Link> Settled() => ValueTask.FromResult(this);

        public Task<Link> DoneOrKept(int at) => at > 0 ? Task.FromResult(this) : s_kept;

        public ValueTask<Link> GetNext() => new(Next);
    }
}
