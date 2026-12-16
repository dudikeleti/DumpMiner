// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using DumpMiner.Analysis;
using Microsoft.Diagnostics.Runtime;

namespace DumpMiner.Tests.Analysis;

public sealed class ClrMappingTests
{
    [Theory]
    [InlineData(3, 3, false)]
    [InlineData(300, 300, false)]
    [InlineData(ClrMapping.MaxStackDepth, ClrMapping.MaxStackDepth, false)]
    [InlineData(ClrMapping.MaxStackDepth + 1, ClrMapping.MaxStackDepth, true)]
    [InlineData(100_000, ClrMapping.MaxStackDepth, true)]
    public void Stack_keeps_the_innermost_frames_and_flags_a_cut_count(int depth, int frameCount, bool lowerBound)
    {
        ClrMapping.Stack stack = ClrMapping.ReadStack(Frames(depth), signature: null);

        Assert.Equal((frameCount, lowerBound), (stack.FrameCount, stack.FrameCountIsLowerBound));
        Assert.Equal(Math.Min(depth, ClrMapping.MaxFrames), stack.Frames.Count);
        Assert.Equal("0x0", stack.Frames[0].InstructionPointer);
    }

    [Fact]
    public void Frames_that_are_neither_managed_nor_runtime_are_not_counted()
    {
        ClrStackFrame unknown = new(null!, [], 0x10, 0, ClrStackFrameKind.Unknown, null!, null!);

        ClrMapping.Stack stack = ClrMapping.ReadStack([unknown, .. Frames(2)], signature: null);

        Assert.Equal(2, stack.FrameCount);
    }

    private static IEnumerable<ClrStackFrame> Frames(int count)
    {
        for (int i = 0; i < count; i++)
        {
            yield return new ClrStackFrame(null!, [], (ulong)i, 0, ClrStackFrameKind.Runtime, null!, "frame");
        }
    }

    [Fact]
    public void Published_limits_match_the_code()
    {
        using var reader = new StreamReader(PublishedSchema.AnalysisReport.Open());
        string schema = reader.ReadToEnd();

        Assert.Contains($"at most the innermost {ClrMapping.MaxFrames} frames", schema, StringComparison.Ordinal);
        Assert.Contains($"reading stopped at {ClrMapping.MaxStackDepth} frames", schema, StringComparison.Ordinal);
        Assert.Contains($"cut after {ClrMapping.MaxInnerExceptionDepth} inner exceptions", schema, StringComparison.Ordinal);
        using var stack = new StreamReader(PublishedSchema.StackReport.Open());
        Assert.Contains($"walk of the stack stopped at {ClrMapping.MaxStackDepth} frames", stack.ReadToEnd(), StringComparison.Ordinal);
    }
}
