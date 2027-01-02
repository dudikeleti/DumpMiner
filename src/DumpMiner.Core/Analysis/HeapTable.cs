// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Runtime.InteropServices;
using System.Text.Json.Serialization;
using DumpMiner.Serialization;
using Microsoft.Diagnostics.Runtime;

namespace DumpMiner.Analysis;

/// <summary>
/// Which objects a report counts or lists: those a root reaches, those none reaches, or both. A heap walk without a
/// liveness check, as SOS's <c>dumpheap</c> without <c>-live</c>, lists both.
/// </summary>
[JsonConverter(typeof(KebabCaseEnumConverter<Liveness>))]
public enum Liveness
{
    /// <summary>The live objects: a static or thread-static field, a GC handle, a thread's stack or the finalization queue reaches them.</summary>
    Live,

    /// <summary>
    /// The dead objects: no root reaches them, so the next collection of their generation frees them, unless they are in
    /// a frozen segment, which is never collected.
    /// </summary>
    Dead,

    /// <summary>Every object on the heap, live and dead.</summary>
    All,
}

/// <summary>A number of objects and the bytes they take, each counted by its own size.</summary>
/// <param name="Count">Number of objects.</param>
/// <param name="Bytes">Bytes they take.</param>
public sealed record ObjectTally(long Count, long Bytes);

/// <summary>
/// The objects of a heap, or of one part of it, by whether a root reaches them, and the free space between them, as a
/// walk of every segment finds them.
/// </summary>
/// <param name="Live">The live objects.</param>
/// <param name="Dead">The dead objects, which no root reaches.</param>
/// <param name="Free">
/// The free space between objects: gaps the collector left, each a free object, which SOS's <c>dumpheap -stat</c> lists
/// as the type <c>Free</c>.
/// </param>
/// <param name="Segments">Number of segments or regions walked.</param>
public sealed record HeapTally(ObjectTally Live, ObjectTally Dead, ObjectTally Free, int Segments);

/// <summary>
/// Every object of a heap counted by method table and part of the heap, live and dead, and the free space between them:
/// a walk of every segment, with liveness from a <see cref="HeapGraph"/> of the same heap.
/// </summary>
internal sealed class HeapTable
{
    private readonly Dictionary<(ulong MethodTable, ObjectGeneration Generation), Counts> _counts;
    private readonly Dictionary<ObjectGeneration, Counts> _free;
    private readonly Dictionary<ulong, (string Name, string? Module)> _types;

    private HeapTable(
        Dictionary<(ulong, ObjectGeneration), Counts> counts, Dictionary<ObjectGeneration, Counts> free, Dictionary<ulong, (string, string?)> types, Dictionary<ObjectGeneration, int> segments)
    {
        _counts = counts;
        _free = free;
        _types = types;
        Segments = segments;
    }

    // Objects and segments whose part of the heap is not known, as an ephemeral segment of generations 0 to 2, count as Unknown.
    private Dictionary<ObjectGeneration, int> Segments { get; }

    /// <summary>Walks every segment of <paramref name="heap"/>, with the liveness <paramref name="graph"/> marked.</summary>
    public static HeapTable Take(ClrHeap heap, HeapGraph graph, CancellationToken cancellationToken)
    {
        Dictionary<(ulong, ObjectGeneration), Counts> counts = [];
        Dictionary<ObjectGeneration, Counts> free = [];
        Dictionary<ulong, (string, string?)> types = [];
        Dictionary<ObjectGeneration, int> segments = [];
        foreach (HeapObjectWalk.Item item in HeapObjectWalk.Of(heap, generation: null, cancellationToken))
        {
            ObjectGeneration part = item.Generation ?? ObjectGeneration.Unknown;
            if (item.Object is null)
            {
                CollectionsMarshal.GetValueRefOrAddDefault(segments, part, out _)++;
                continue;
            }

            ClrObject obj = item.Object.Value;
            ClrType type = obj.Type!;
            long size = (long)obj.Size;
            if (type.IsFree)
            {
                CollectionsMarshal.GetValueRefOrAddDefault(free, part, out _).Add(live: false, size);
                continue;
            }

            if (!types.ContainsKey(type.MethodTable))
            {
                types.Add(type.MethodTable, (type.DisplayName ?? HeapGraph.UnknownType, ClrMapping.FileName(type.Module?.Name)));
            }

            CollectionsMarshal.GetValueRefOrAddDefault(counts, (type.MethodTable, part), out _).Add(graph.IsLive(obj.Address), size);
        }

        return new HeapTable(counts, free, types, segments);
    }

    /// <summary>The name and module file name of the type whose method table is at <paramref name="methodTable"/>, when the walk met it.</summary>
    public (string Name, string? Module)? TypeOf(ulong methodTable) => _types.TryGetValue(methodTable, out (string, string?) type) ? type : null;

    /// <summary>
    /// The live and dead objects of <paramref name="generation"/> (every part when null) by method table, and the tally
    /// of every object there with the free space. An ephemeral segment counts as a segment of each of its generations.
    /// </summary>
    public (IReadOnlyDictionary<ulong, (ObjectTally Live, ObjectTally Dead)> Types, HeapTally Tally) Count(ObjectGeneration? generation)
    {
        Dictionary<ulong, Counts> byType = [];
        Counts all = default;
        foreach (((ulong methodTable, ObjectGeneration part), Counts counts) in _counts)
        {
            if (generation is null || part == generation)
            {
                CollectionsMarshal.GetValueRefOrAddDefault(byType, methodTable, out _).Add(counts);
                all.Add(counts);
            }
        }

        Counts free = default;
        foreach ((ObjectGeneration part, Counts counts) in _free)
        {
            if (generation is null || part == generation)
            {
                free.Add(counts);
            }
        }

        int segments = Segments.Where(s => generation is null || s.Key == generation || (s.Key == ObjectGeneration.Unknown && generation is ObjectGeneration.Gen0 or ObjectGeneration.Gen1 or ObjectGeneration.Gen2)).Sum(s => s.Value);
        return (
            byType.ToDictionary(t => t.Key, t => (t.Value.LiveTally, t.Value.DeadTally)),
            new HeapTally(all.LiveTally, all.DeadTally, free.DeadTally, segments));
    }

    private struct Counts
    {
        public long LiveCount;
        public long LiveBytes;
        public long DeadCount;
        public long DeadBytes;

        public readonly ObjectTally LiveTally => new(LiveCount, LiveBytes);

        public readonly ObjectTally DeadTally => new(DeadCount, DeadBytes);

        public void Add(bool live, long size)
        {
            if (live)
            {
                LiveCount++;
                LiveBytes += size;
            }
            else
            {
                DeadCount++;
                DeadBytes += size;
            }
        }

        public void Add(Counts other)
        {
            LiveCount += other.LiveCount;
            LiveBytes += other.LiveBytes;
            DeadCount += other.DeadCount;
            DeadBytes += other.DeadBytes;
        }
    }
}

/// <summary>A walk of a heap's segments, one part of the heap or all, object by object as the segments lay them out.</summary>
internal static class HeapObjectWalk
{
    /// <summary>A segment as the walk starts it (no object), or an object of it with the part of the heap it is in.</summary>
    public readonly record struct Item(ClrSegment Segment, ClrObject? Object, ObjectGeneration? Generation);

    /// <summary>
    /// The objects of every segment that holds part of <paramref name="generation"/> (every segment when null), each with
    /// its part, objects of other parts left out, free objects included; before each segment's objects, the segment.
    /// Objects whose type the dump does not describe end the walk of their segment, as the size of the next one is unknown.
    /// </summary>
    public static IEnumerable<Item> Of(ClrHeap heap, ObjectGeneration? generation, CancellationToken cancellationToken)
    {
        foreach (ClrSegment segment in heap.Segments)
        {
            if (generation is { } wanted && !Holds(segment, wanted))
            {
                continue;
            }

            yield return new Item(segment, null, SegmentPart(segment));
            long seen = 0;
            foreach (ClrObject obj in segment.EnumerateObjects(carefully: true))
            {
                if ((++seen & 0xFFF) == 0)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                }

                if (obj.Type is null || !ObjectReader.FitsIn(segment, obj))
                {
                    continue;
                }

                ObjectGeneration? part = ObjectReader.Generation(segment, obj.Address);
                if (generation is null || part == generation)
                {
                    yield return new Item(segment, obj, part);
                }
            }
        }
    }

    /// <summary>The part of the heap a whole segment holds; null for an ephemeral segment, which holds generations 0 to 2.</summary>
    private static ObjectGeneration? SegmentPart(ClrSegment segment) => segment.Kind switch
    {
        GCSegmentKind.Generation0 => ObjectGeneration.Gen0,
        GCSegmentKind.Generation1 => ObjectGeneration.Gen1,
        GCSegmentKind.Generation2 => ObjectGeneration.Gen2,
        GCSegmentKind.Large => ObjectGeneration.Large,
        GCSegmentKind.Pinned => ObjectGeneration.Pinned,
        GCSegmentKind.Frozen => ObjectGeneration.Frozen,
        _ => null,
    };

    private static bool Holds(ClrSegment segment, ObjectGeneration generation) => segment.Kind switch
    {
        GCSegmentKind.Ephemeral => generation is ObjectGeneration.Gen0 or ObjectGeneration.Gen1 or ObjectGeneration.Gen2,
        _ => SegmentPart(segment) is not { } part || part == generation,
    };
}
