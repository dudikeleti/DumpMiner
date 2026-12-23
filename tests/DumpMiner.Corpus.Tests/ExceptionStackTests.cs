// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using DumpMiner.Analysis;
using DumpMiner.Dumps;
using DumpMiner.Symbols;
using Microsoft.Diagnostics.Runtime;

namespace DumpMiner.Tests.Corpus;

/// <summary>
/// The stacks that exceptions were thrown through. ClrMD lacks some of their methods, depending on which pages of the
/// modules' files a dump holds, so the way they are found without it is checked on every method it reads.
/// </summary>
public sealed class ExceptionStackTests
{
    [Theory]
    [MemberData(nameof(CorpusCase.Ids), MemberType = typeof(CorpusCase))]
    public void An_exceptions_stack_has_every_frame_the_runtime_recorded(string id)
    {
        using DumpSession session = Open(id);
        foreach (ClrException exception in Exceptions(session))
        {
            int recorded = exception.EnumerateExceptionStackTrace().Take(ClrMapping.MaxStackDepth).Count();

            ExceptionDetail detail = ClrMapping.Exception(exception, session.Dac);

            Assert.True(recorded == detail.FrameCount, $"{detail.Type} at {detail.Address}: {recorded} frames recorded, {detail.FrameCount} listed.");
            Assert.All(detail.Frames, f => Assert.False(session.Dac is not null && f.Name == ExceptionFrame.Unnamed, $"{detail.Type} at {detail.Address}: no name for {f.InstructionPointer} of {f.Module}."));
        }
    }

    [Theory]
    [MemberData(nameof(CorpusCase.Ids), MemberType = typeof(CorpusCase))]
    public void A_method_found_by_what_the_runtime_recorded_is_the_one_ClrMD_reads(string id)
    {
        using DumpSession session = Open(id);
        Assert.SkipWhen(session.Dac is null, session.DacFailure ?? "No data access library.");
        ClrRuntime runtime = session.Runtime!;
        // Earlier runtimes lay out a descriptor's chunk in other ways, and the module is then that of the code's image.
        bool chunks = runtime.ClrInfo is { Flavor: ClrFlavor.Core, Version.Major: 0 or >= 8 };
        HashSet<ulong> seen = [];
        foreach (ClrException exception in Exceptions(session))
        {
            ulong[] recorded = ExceptionStack.Recorded(exception);
            foreach (ClrStackFrame frame in exception.EnumerateExceptionStackTrace().Take(ClrMapping.MaxFrames))
            {
                if (frame.Method is not { } method || StackReport.DynamicMethodAt(session.Dac, frame) is not null)
                {
                    continue;
                }

                ulong methodDesc = ExceptionStack.MethodDescOf(recorded, frame.InstructionPointer, frame.StackPointer);
                Assert.Equal(Hex.Address(method.MethodDesc), Hex.Address(methodDesc));
                if (seen.Add(methodDesc))
                {
                    (string name, string? module) = ExceptionStack.Described(runtime, session.Dac, methodDesc);
                    Assert.Equal(chunks ? ClrMapping.FileName(method.Type.Module.Name) : null, module);
                    // ClrMD leaves the interface out of the name of a method that implements one explicitly when the type
                    // is generic: IValueTaskSource<TResult>.GetResult is GetResult.
                    string type = $"{method.Type.DisplayName}.";
                    Assert.True(
                        name == type + method.Name || (name.StartsWith(type, StringComparison.Ordinal) && name.EndsWith($".{method.Name}", StringComparison.Ordinal) && method.Signature!.Contains($".{name[type.Length..]}(", StringComparison.Ordinal)),
                        $"The runtime names it {name}, ClrMD {type}{method.Name}: {method.Signature}");
                }
            }
        }
    }

    private static IEnumerable<ClrException> Exceptions(DumpSession session) =>
        session.Runtime!.Heap.EnumerateObjects().Where(static o => o.IsException).Select(static o => o.AsException()).OfType<ClrException>();

    private static DumpSession Open(string id)
    {
        var corpusCase = CorpusCase.Load(id);
        return DumpSession.Open(corpusCase.DumpPath, corpusCase.OpenOptions with { Symbols = new SymbolStoreOptions { Offline = true } }, TestContext.Current.CancellationToken);
    }
}
