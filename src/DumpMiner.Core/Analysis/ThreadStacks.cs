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

    internal ThreadStacks(ClrRuntime runtime, DacProcess? dac, CancellationToken cancellationToken, bool hasHeap = false)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        Span<byte> digest = stackalloc byte[SHA256.HashSizeInBytes];
        var groups = new Dictionary<string, (List<ThreadRef> Threads, List<ClrThread> Members, ClrMapping.Stack Stack)>(StringComparer.Ordinal);
        List<ThreadActivity> activities = [];
        bool isWindows = runtime.DataTarget.DataReader.TargetPlatform == OSPlatform.Windows;
        foreach (ClrThread thread in runtime.Threads)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!thread.IsAlive)
            {
                continue;
            }

            List<ClrStackFrame> innermost = [];
            ulong passed = 0;
            ClrMapping.Stack stack = ClrMapping.ReadStack(Walk(), hash, dac);
            bool isLost = ThreadWalk.IsLost(thread) || (!isWindows && (HasNoMethod(innermost)
                || (hasHeap && (LacksAMethod(innermost, dac) || (!stack.FrameCountIsLowerBound && HasRegisters(thread) && dac?.RuntimeFrames(thread) is [.., var outermost] && outermost != passed)))));
            LostStacks += isLost ? 1 : 0;
            ThreadActivity activity = ThreadActivity.Create(thread, innermost) with { LacksFrames = isLost };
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

            IEnumerable<ClrStackFrame> Walk()
            {
                foreach (ClrStackFrame frame in ThreadWalk.Frames(thread, maxFrames: ClrMapping.MaxStackDepth + 1))
                {
                    if (innermost.Count < ThreadActivity.MaxClassifiedFrames)
                    {
                        innermost.Add(frame);
                    }

                    passed = frame.Kind == ClrStackFrameKind.Runtime ? frame.StackPointer : passed;
                    yield return frame;
                }
            }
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
        FilesOfNames = activities.SelectMany(static a => a.Frames).Select(static f => f.Method).OfType<ClrMethod>().Select(MetadataNames.MissingFileOf).OfType<string>().ToHashSet(StringComparer.OrdinalIgnoreCase);
        Groups = ordered;
        Activities = activities;
    }

    /// <summary>How many managed threads the dump does not list (see <see cref="DacProcess.LostThreads"/>).</summary>
    internal int LostThreads { get; }

    /// <summary>The threads whose last exception a damaged dump lost.</summary>
    internal int LostExceptions { get; }

    /// <summary>
    /// The threads whose stack a damaged dump lost, and those of which it lacks what the runtime keeps to find or to describe
    /// the methods: a thread called native code from managed code, as the runtime marked, and no method is found, or in a dump
    /// with the heap a method has no name, or the walk ends before the outermost of the runtime's own frames. A
    /// whole minidump can lack that of some threads, and on Windows, where only the first is told, a heap dump of some methods.
    /// </summary>
    internal int LostStacks { get; }

    /// <summary>The files that would name methods on the stacks, which neither the dump nor this machine has.</summary>
    internal IReadOnlySet<string> FilesOfNames { get; }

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

    // Whether a thread called native code from managed code, as the runtime marked on its stack, and no managed method is found.
    private static bool HasNoMethod(List<ClrStackFrame> frames) =>
        frames.Exists(static f => f.FrameName == HeapGraph.NativeCallFrame) && !frames.Exists(static f => f.Kind == ClrStackFrameKind.ManagedMethod);

    // Whether a managed frame has no method, or one without a name, and is not of a dynamic method, which ClrMD describes none of.
    private static bool LacksAMethod(List<ClrStackFrame> frames, DacProcess? dac) =>
        frames.Exists(f => f is { Kind: ClrStackFrameKind.ManagedMethod, Method: null } && !StackReport.IsDynamicMethod(StackReport.DynamicMethodAt(dac, f)?.Name));

    // A whole dump lacks the registers of a thread that ended while it was written, and nothing walks such a thread's stack.
    private static bool HasRegisters(ClrThread thread) =>
        ThreadRegisters.Pointers(thread.Runtime.DataTarget.DataReader, thread.OSThreadId, new byte[ThreadRegisters.ContextSize]) is not null;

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

    private static string Title(List<ThreadRef> threads, IReadOnlyList<Frame> frames)
    {
        string where = frames.FirstOrDefault(f => f.Kind == FrameKind.Managed)?.Name ?? "no managed code";
        return threads.Count == 1
            ? string.Create(CultureInfo.InvariantCulture, $"Thread {threads[0].ManagedThreadId} in {where}")
            : string.Create(CultureInfo.InvariantCulture, $"{threads.Count} threads in {where}");
    }
}
