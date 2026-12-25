// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Buffers;
using DumpMiner.Analysis;
using DumpMiner.Dumps;
using Microsoft.Diagnostics.Runtime;

namespace DumpMiner.Tests.Corpus;

public sealed class ThreadWalkTests
{
    public static TheoryData<string> Cases => CorpusCase.Ids();

    // For a thread on whose stack the runtime's walk finds no frame, ClrMD gives what was last in a shared buffer. Here that
    // is always a method of another thread, as after a walk of the main thread, whose outermost frame is Main's. The
    // runtime's library, asked for the same walk, tells which method a thread is in, if any. It gives no walk of a thread whose
    // registers the dump lacks, as one that started while Windows wrote the dump.
    [Theory]
    [MemberData(nameof(Cases))]
    public void A_thread_shows_no_method_of_the_thread_walked_before_it(string id)
    {
        var corpusCase = CorpusCase.Load(id);
        using var session = DumpSession.Open(corpusCase.DumpPath, corpusCase.OpenOptions, TestContext.Current.CancellationToken);
        ClrRuntime runtime = session.Runtime!;
        ClrStackFrame? other = runtime.Threads.SelectMany(static t => ThreadWalk.Frames(t, includeContext: true)).FirstOrDefault(IsMethod);
        Assert.SkipWhen(other is null || session.Dac?.Frames(other.Thread!.OSThreadId, Position(other)) is null, $"{id}: no thread runs managed code, or the runtime's library is not asked for its walk.");

        using OpenDump dump = corpusCase.Open();
        foreach (ClrThread thread in dump.Runtime.Threads.Where(static t => t.IsAlive))
        {
            byte[] shared = ArrayPool<byte>.Shared.Rent(other.Context.Length);
            other.Context.CopyTo(shared);
            ArrayPool<byte>.Shared.Return(shared);

            (ulong, ulong)? found = ThreadWalk.Frames(thread).FirstOrDefault(IsMethod) is { } first ? Position(first) : null;

            (ulong, ulong)? expected = (session.Dac.Frames(thread.OSThreadId, found) ?? [])
                .Where(f => runtime.GetMethodByInstructionPointer(f.InstructionPointer) is not null)
                .Select(static f => ((ulong, ulong)?)(f.StackPointer, f.InstructionPointer)).FirstOrDefault();
            Assert.True(expected == found, $"Thread {thread.ManagedThreadId}: {found}, and the runtime's library says {expected}.");
        }

        static bool IsMethod(ClrStackFrame frame) => frame is { Kind: ClrStackFrameKind.ManagedMethod, Method: not null };

        static (ulong, ulong) Position(ClrStackFrame frame) => (frame.StackPointer, frame.InstructionPointer);
    }
}
