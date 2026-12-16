// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

namespace DumpMiner.Tests;

/// <summary>
/// A deterministic damage to a corpus dump: a truncation, or blocks overwritten with random bytes or zeros, as dumps
/// arrive from crashed machines and broken uploads. The MCP server's tests and the desktop host's use the same ones.
/// </summary>
internal sealed record DamagedDump(string Name, string Case, string File, Action<FileStream, long> Damage)
{
    // A thread-rule dump and a heap-rule dump of the other runtime, both full; a minidump for the small format.
    private const string Threads = "deadlock.net11.0";
    private const string Heap = "event-handler-leak.net10.0";
    private const string Full = "dump.dmp";
    private const string Mini = "dump.mini.dmp";

    /// <summary>Fifty-eight variants: truncations at fixed lengths and seeded overwrites in the header, the first MiB and anywhere.</summary>
    public static IReadOnlyList<DamagedDump> All { get; } =
    [
        Truncated(Threads, Full, 0), Truncated(Threads, Full, 16), Truncated(Threads, Full, 4096), Truncated(Threads, Full, 65536),
        .. ((double[])[0.01, 0.1, 0.25, 0.5, 0.75, 0.9, 0.99]).Select(f => TruncatedShare(Threads, Full, f)),
        new($"{Threads}/{Full} without its last byte", Threads, Full, (s, length) => s.SetLength(length - 1)),
        .. ((double[])[0.05, 0.33, 0.66, 0.95]).Select(f => TruncatedShare(Heap, Full, f)),
        .. ((double[])[0.1, 0.5, 0.9]).Select(f => TruncatedShare(Threads, Mini, f)),
        .. Enumerable.Range(1, 4).Select(seed => Overwritten(Threads, Full, seed, blocks: 8, blockSize: 16, regionEnd: 4096)),
        .. Enumerable.Range(1, 4).Select(seed => Overwritten(Threads, Full, seed, blocks: 32, blockSize: 64, regionEnd: 1 << 20)),
        .. Enumerable.Range(1, 6).Select(seed => Overwritten(Threads, Full, seed, blocks: 256, blockSize: 64, regionEnd: null)),
        .. Enumerable.Range(1, 2).Select(seed => Overwritten(Heap, Full, seed, blocks: 8, blockSize: 16, regionEnd: 4096)),
        .. Enumerable.Range(1, 6).Select(seed => Overwritten(Heap, Full, seed, blocks: 256, blockSize: 64, regionEnd: null)),
        .. Enumerable.Range(1, 3).Select(seed => Zeroed(Threads, Full, seed)),
        .. Enumerable.Range(1, 3).Select(seed => Zeroed(Heap, Full, seed)),
        // Damage to a minidump's first page often leaves the runtime without its core library; four seeds make it likely
        // whatever bytes a regenerated corpus holds there.
        .. Enumerable.Range(1, 4).Select(seed => Overwritten(Threads, Mini, seed, blocks: 8, blockSize: 16, regionEnd: 4096)),
        .. Enumerable.Range(1, 2).Select(seed => Overwritten(Threads, Mini, seed, blocks: 64, blockSize: 64, regionEnd: null)),
        // Seeds that failed on a corpus: two entries of the auxiliary vector with one type, which ClrMD rejects with an
        // ArgumentException that was taken for invalid arguments, and GC segments of exabytes, whose pages were probed
        // one by one without end.
        .. ((int[])[131, 160]).Select(seed => Overwritten(Threads, Full, seed, blocks: 32, blockSize: 64, regionEnd: 1 << 20)),
        Overwritten(Heap, Full, 98, blocks: 32, blockSize: 64, regionEnd: 1 << 20),
        Overwritten(Threads, Full, 58, blocks: 8, blockSize: 16, regionEnd: 4096),
        Overwritten(Threads, Mini, 60, blocks: 8, blockSize: 16, regionEnd: 4096),
    ];

    /// <summary>The corpus file this variant damages, or null without a corpus.</summary>
    public string? Source() =>
        Environment.GetEnvironmentVariable("DUMPMINER_CORPUS") is { Length: > 0 } root && System.IO.File.Exists(Path.Combine(root, Case, File))
            ? Path.Combine(root, Case, File)
            : null;

    /// <summary>Copies <paramref name="source"/> to <paramref name="target"/> and damages the copy.</summary>
    public void Write(string source, string target)
    {
        System.IO.File.Copy(source, target);
        using FileStream stream = System.IO.File.Open(target, FileMode.Open, FileAccess.ReadWrite);
        Damage(stream, stream.Length);
    }

    private static DamagedDump Truncated(string id, string file, long length) =>
        new($"{id}/{file} cut to {length} bytes", id, file, (s, _) => s.SetLength(length));

    private static DamagedDump TruncatedShare(string id, string file, double share) =>
        new($"{id}/{file} cut to {share:P0}", id, file, (s, length) => s.SetLength((long)(length * share)));

    private static DamagedDump Overwritten(string id, string file, int seed, int blocks, int blockSize, long? regionEnd) =>
        new($"{id}/{file} with {blocks} random blocks of {blockSize} bytes {(regionEnd is { } end ? $"in the first {end} bytes" : "anywhere")}, seed {seed}", id, file, (s, length) =>
        {
            var random = new Random(seed);
            byte[] block = new byte[blockSize];
            long end = Math.Min(regionEnd ?? length, length) - blockSize;
            for (int i = 0; i < blocks; i++)
            {
                random.NextBytes(block);
                s.Position = random.NextInt64(end);
                s.Write(block);
            }
        });

    private static DamagedDump Zeroed(string id, string file, int seed) =>
        new($"{id}/{file} with a zeroed MiB, seed {seed}", id, file, (s, length) =>
        {
            byte[] zeros = new byte[1 << 20];
            s.Position = new Random(seed).NextInt64(length - zeros.Length);
            s.Write(zeros);
        });
}
