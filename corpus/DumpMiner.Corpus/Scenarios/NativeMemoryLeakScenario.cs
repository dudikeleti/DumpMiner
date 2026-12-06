// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Globalization;
using System.Text.Json.Nodes;
using DumpMiner.Corpus.Scenarios.Thumbnails;

namespace DumpMiner.Corpus.Scenarios;

/// <summary>Native memory that a decoder allocated and never freed: memory outside the managed heap that nothing accounts for.</summary>
internal sealed class NativeMemoryLeakScenario : Scenario
{
    private const int Images = 64;
    private const int Width = 1024;
    private const int Height = 1024;
    private const int BufferBytes = Width * Height * 4;

    public override string Name => "native-memory-leak";

    public override string Title => "256 MiB of native buffers that a decoder never freed";

    public override string Description =>
        "ThumbnailDecoder.TryDecode allocates a 4 MiB pixel buffer with NativeMemory.Alloc for each of 64 images and " +
        "writes every pixel, but frees the buffer only when the codec succeeds, which it never does here. 256 MiB of " +
        "native memory stays committed, referenced by nothing: no managed object, GC structure, runtime heap or thread " +
        "stack accounts for it. A correct analysis reports the native memory nothing accounts for.";

    public override string Problem => "native-memory";

    public override JsonObject Arrange(ScenarioContext context)
    {
        var lost = new JsonArray();
        for (int i = 0; i < Images; i++)
        {
            if (!ThumbnailDecoder.TryDecode(Width, Height, out nint buffer))
            {
                lost.Add(string.Create(CultureInfo.InvariantCulture, $"0x{buffer:x}"));
            }
        }

        return new JsonObject
        {
            ["bufferBytes"] = BufferBytes,
            ["fill"] = ThumbnailDecoder.Fill,
            ["leakedBuffers"] = lost,
            ["leakedBytes"] = (long)lost.Count * BufferBytes,
            ["allocatedBy"] = "DumpMiner.Corpus.Scenarios.Thumbnails.ThumbnailDecoder.TryDecode",
        };
    }

    public override IReadOnlyList<ExpectedFinding> Expected(JsonObject facts) => [new("native-memory", [])];
}
