// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using DumpMiner.Analysis;
using DumpMiner.Dumps;
using DumpMiner.Symbols;
using Microsoft.Diagnostics.Runtime;

namespace DumpMiner.Tests.Corpus;

/// <summary>
/// Where the GC information of each method on a corpus stack lets the runtime stop its code, checked against the stacks
/// themselves: a frame that waits for a call to return waits at a safe point, or in code compiled to be interruptible,
/// and the frame a thread runs is marked exactly when it runs elsewhere.
/// </summary>
public sealed class GcStopPointTests
{
    public static TheoryData<string> Cases => CorpusCase.Ids();

    [Theory]
    [MemberData(nameof(Cases))]
    public void Frames_wait_at_the_stop_points_read_and_only_a_running_frame_stopped_elsewhere_is_marked(string id)
    {
        var corpusCase = CorpusCase.Load(id);
        using DumpSession session = DumpSession.Open(corpusCase.DumpPath, corpusCase.OpenOptions with { Symbols = new SymbolStoreOptions { Offline = true } }, TestContext.Current.CancellationToken);
        ClrRuntime runtime = session.Runtime!;
        if (runtime.DataTarget.DataReader.Architecture is not (System.Runtime.InteropServices.Architecture.X64 or System.Runtime.InteropServices.Architecture.Arm64))
        {
            Assert.Skip($"DumpMiner reads the GC information of x64 and Arm64 code; this dump is of {runtime.DataTarget.DataReader.Architecture} code.");
        }

        // DumpMiner reads GC information through an instance of the runtime's data access library of its own, which it
        // makes for .NET 5 and later.
        if (session.Dac is null)
        {
            Assert.Skip($"DumpMiner made no instance of the runtime's data access library of its own: {session.DacFailure ?? "the runtime is older than .NET 5"}.");
        }

        Assert.NotNull(GcInfoHeader.VersionOf(session, runtime));
        IDataReader memory = runtime.DataTarget.DataReader;
        int atSafePoints = 0;
        bool sleepsAnywhere = false;
        List<string> unread = [];
        foreach (ClrThread thread in runtime.Threads.Where(t => t.IsAlive).DistinctBy(t => t.ManagedThreadId))
        {
            // The runtime takes the frame its walk starts at for the one that runs.
            if (ThreadRegisters.WalkStart(memory, thread.OSThreadId, new byte[ThreadRegisters.ContextSize]) is not var (ip, sp))
            {
                continue;
            }

            StackReport report = StackReport.Read(session, thread.ManagedThreadId, new StackOptions { Top = 0 }, TestContext.Current.CancellationToken);
            ThreadFrame[] frames = [.. report.Frames?.Items ?? []];
            foreach (ThreadFrame frame in frames.Where(f => f.Kind == FrameKind.Managed && f.Method?.MethodDesc is not null))
            {
                ulong at = Convert.ToUInt64(frame.InstructionPointer, 16);
                if (GcInfoHeader.Of(session, runtime, at) is not var (reading, offset))
                {
                    if (CorpusCase.LacksItsCode(thread))
                    {
                        unread.Add(frame.Name);
                        continue;
                    }

                    Assert.Fail($"The runtime finds no code of frame {frame.Index} ({frame.Name}).");
                    continue;
                }

                // A Windows heap dump lacks the GC information of code compiled while the process ran, which no file holds;
                // the runtime then reports nothing of the frame, and the report says why.
                if (reading.Missing)
                {
                    Assert.Equal(report.RootsNote is null ? FrameRootsNote.GCInformationMissing : null, frame.RootsNote);
                    Assert.True(frame.Roots is null or [], $"Frame {frame.Index} ({frame.Name}) lacks its GC information, yet the runtime reports {frame.Roots?.Count} references of it.");
                    unread.Add(frame.Name);
                    continue;
                }

                Assert.True(reading.Header is not null, $"The GC information of frame {frame.Index} ({frame.Name}) does not read as GC information.");
                GcInfoHeader gc = reading.Header;

                bool running = (at, Convert.ToUInt64(frame.StackPointer, 16)) == (ip, sp);
                string where = $"thread {thread.ManagedThreadId}, frame {frame.Index} ({frame.Name}) at +0x{offset:x}: safe points [{string.Join(' ', gc.SafePoints.Select(p => p.ToString("x")))}], ranges [{string.Join(' ', gc.InterruptibleRanges.Select(r => $"{r.Start:x}-{r.End:x}"))}]";
                if (running)
                {
                    // Only the frame the thread runs can stand outside, and the report marks it exactly then.
                    Assert.True(
                        (frame.RootsNote == FrameRootsNote.StoppedOutsideSafePoint) == (report.RootsNote is null && !gc.ReportsRunningCodeAt(offset)),
                        $"The running frame's note is {frame.RootsNote?.ToString() ?? "none"}: {where}");
                    continue;
                }

                // A frame that waits for a call is not the one the thread runs, whose report the note is about.
                Assert.True(frame.RootsNote is null, $"A frame that waits for a call is marked: {where}");

                // Code compiled to be interruptible can be stopped where it faulted or at any of its calls, whose return address
                // can be the end of the range. Code stopped only at calls records the return address of a call only where a
                // register or a slot the compiler tracks holds a reference across it, and the runtime reports only the slots it
                // does not track at the others; so a frame of such code can wait at a call that is no safe point.
                bool atSafePoint = Array.BinarySearch(gc.SafePoints, offset) >= 0;
                Assert.True(
                    atSafePoint || gc.InterruptibleRanges.Length == 0 || gc.InterruptibleRanges.Any(r => offset >= r.Start && offset <= r.End),
                    $"A frame waits for a call outside the interruptible code of its method: {where}");
                atSafePoints += atSafePoint ? 1 : 0;
                sleepsAnywhere |= frame.Name == "System.Threading.Thread.Sleep" && gc.InterruptibleRanges.Length > 0;
            }
        }

        // The safe points read are return addresses: frames that wait for a call stand at them. A program of its own can
        // have no frame but those of unoptimized code, which records none. In a program of the corpus the main thread
        // sleeps, and the library's code of that has safe points only, until so many calls that it is compiled again.
        Assert.True(atSafePoints > 0 || sleepsAnywhere || !corpusCase.IsCorpusProgram, $"No frame waits at a safe point; the GC information of {unread.Count} frames was not read: {string.Join(", ", unread.Distinct())}.");
        Assert.True(unread.Count == 0 || OperatingSystem.IsWindows(), $"The GC information of {string.Join(", ", unread.Distinct())} was not read.");
    }
}
