// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Globalization;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using DumpMiner.Dumps;
using Microsoft.Diagnostics.Runtime;

namespace DumpMiner.Analysis;

/// <summary>
/// The stacks of all live managed threads, read once per analysis and grouped by identical stack. Rules cite the
/// groups as evidence, so the same group has the same evidence ID in every finding that cites it.
/// </summary>
public sealed class ThreadStacks
{
    private readonly Dictionary<ulong, ThreadGroupEvidence> _groupByThread = [];
    private readonly Dictionary<ulong, ThreadActivity> _activityByThread = [];

    internal ThreadStacks(ClrRuntime runtime, DacProcess? dac, CancellationToken cancellationToken)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        Span<byte> digest = stackalloc byte[SHA256.HashSizeInBytes];
        var groups = new Dictionary<string, (List<ThreadRef> Threads, List<ClrThread> Members, ClrMapping.Stack Stack)>(StringComparer.Ordinal);
        List<ThreadActivity> activities = [];
        foreach (ClrThread thread in runtime.Threads)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!thread.IsAlive)
            {
                continue;
            }

            List<ClrStackFrame> innermost = [];
            ClrMapping.Stack stack = ClrMapping.ReadStack(KeepInnermost(ThreadWalk.Frames(thread, maxFrames: ClrMapping.MaxStackDepth + 1), innermost), hash, dac);
            ThreadActivity activity = ThreadActivity.Create(thread, innermost);
            activities.Add(activity);
            _activityByThread.Add(thread.Address, activity);
            string signature = Signature(hash, digest);
            if (!groups.TryGetValue(signature, out var group))
            {
                group = ([], [], stack);
                groups.Add(signature, group);
            }

            group.Threads.Add(ClrMapping.Thread(thread));
            group.Members.Add(thread);
        }

        List<ThreadGroupEvidence> ordered = [];
        foreach (var (signature, group) in groups.OrderByDescending(g => g.Value.Threads.Count).ThenBy(g => g.Value.Threads[0].ManagedThreadId))
        {
            var evidence = new ThreadGroupEvidence
            {
                Title = Title(group.Threads, group.Stack.Frames),
                StackSignature = signature,
                Threads = group.Threads,
                Frames = group.Stack.Frames,
                FrameCount = group.Stack.FrameCount,
                FrameCountIsLowerBound = group.Stack.FrameCountIsLowerBound,
            };
            ordered.Add(evidence);
            foreach (ClrThread member in group.Members)
            {
                _groupByThread[member.Address] = evidence;
            }
        }

        LostThreads = dac?.LostThreads(runtime) ?? 0;
        LostExceptions = activities.Count(static a => a.Thread.LostItsException);
        bool isWindows = runtime.DataTarget.DataReader.TargetPlatform == OSPlatform.Windows;
        LostStacks = activities.Count(a => ThreadWalk.IsLost(a.Thread) || (!isWindows
            && a.Frames.Any(static f => f.FrameName == HeapGraph.NativeCallFrame) && !a.Frames.Any(static f => f.Kind == ClrStackFrameKind.ManagedMethod)));
        UnnamedMethods = activities.SelectMany(static a => a.Frames).Select(static f => f.Method).OfType<ClrMethod>()
            .Where(static m => !ClrMapping.IsNamed(m)).Select(static m => m.MethodDesc).Distinct().Count();
        Groups = ordered;
        Activities = activities;
    }

    /// <summary>How many managed threads the dump does not list (see <see cref="DacProcess.LostThreads"/>).</summary>
    internal int LostThreads { get; }

    /// <summary>The threads whose last exception a damaged dump lost.</summary>
    internal int LostExceptions { get; }

    /// <summary>
    /// The threads whose stack a damaged dump lost, and those that called native code from managed code, as the runtime marked
    /// on their stacks, and on which no managed method is found: the dump then lacks what the runtime keeps to find the method
    /// of a code address. The latter is not told on Windows, where a whole heap dump can lack that of some methods.
    /// </summary>
    internal int LostStacks { get; }

    /// <summary>
    /// The methods on the stacks that the dump gives no name, though it should: a damaged dump lacks the metadata of their
    /// modules. A check that looks for a method by its name misses them.
    /// </summary>
    internal int UnnamedMethods { get; }

    /// <summary>Groups of threads with identical stacks, largest first.</summary>
    public IReadOnlyList<ThreadGroupEvidence> Groups { get; }

    /// <summary>Returns the group a live thread belongs to; <see langword="null"/> for a thread that is not alive.</summary>
    public ThreadGroupEvidence? GroupOf(ClrThread thread)
    {
        ArgumentNullException.ThrowIfNull(thread);
        return _groupByThread.GetValueOrDefault(thread.Address);
    }

    /// <summary>What each live thread is doing, in the runtime's thread order.</summary>
    internal IReadOnlyList<ThreadActivity> Activities { get; }

    /// <summary>What a live thread is doing; <see langword="null"/> for a thread that is not alive.</summary>
    internal ThreadActivity? ActivityOf(ClrThread thread) => _activityByThread.GetValueOrDefault(thread.Address);

    /// <summary>The signature of a live thread's stack, as the group it is in has it when read with the same <paramref name="dac"/>.</summary>
    internal static string SignatureOf(ClrThread thread, DacProcess? dac)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        ClrMapping.ReadStack(ThreadWalk.Frames(thread, maxFrames: ClrMapping.MaxStackDepth + 1), hash, dac);
        return Signature(hash, stackalloc byte[SHA256.HashSizeInBytes]);
    }

    private static string Signature(IncrementalHash hash, Span<byte> digest)
    {
        hash.GetHashAndReset(digest);
        return Convert.ToHexStringLower(digest[..8]);
    }

    private static IEnumerable<ClrStackFrame> KeepInnermost(IEnumerable<ClrStackFrame> frames, List<ClrStackFrame> innermost)
    {
        foreach (ClrStackFrame frame in frames)
        {
            if (innermost.Count < ThreadActivity.MaxClassifiedFrames)
            {
                innermost.Add(frame);
            }

            yield return frame;
        }
    }

    private static string Title(List<ThreadRef> threads, IReadOnlyList<Frame> frames)
    {
        string where = frames.FirstOrDefault(f => f.Kind == FrameKind.Managed)?.Name ?? "no managed code";
        return threads.Count == 1
            ? string.Create(CultureInfo.InvariantCulture, $"Thread {threads[0].ManagedThreadId} in {where}")
            : string.Create(CultureInfo.InvariantCulture, $"{threads.Count} threads in {where}");
    }
}
