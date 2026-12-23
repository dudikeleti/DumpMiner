// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

#if !NETFRAMEWORK
using System.Collections.Immutable;
#endif
using System.Text.Json.Nodes;
using DumpMiner.Corpus.Scenarios.Shelves;
using static DumpMiner.Corpus.HeapQuestions;

namespace DumpMiner.Corpus.Scenarios;

/// <summary>
/// Control case for heap queries over collections: each kind of collection filled, thinned out, cleared or created too
/// large, and arrays of their own, with how many items each holds and has room for.
/// </summary>
internal sealed class CollectionShapesScenario : Scenario
{
    // The runtime and its libraries keep collections of their own, which the program cannot count.
    private const string Program = "DumpMiner.Corpus.Scenarios.Shelves.";

    private const string Field = Program + "Stockroom.";

    public override string Name => "collection-shapes";

    public override string Title => "Collections with known item counts and room (control)";

    public override string Description =>
        "Stockroom.Current keeps one collection of each kind .NET programs use, filled with a known number of items, and " +
        "collections and arrays with few items in much room: a list created for 20,000 items that holds 3, a dictionary " +
        "that was cleared, one whose items were removed, drained queues and stacks, and arrays that are mostly null or " +
        "zero. Near misses are a full list, one that is half full and an empty one with little room. The array inside a " +
        "list or dictionary is not one more nearly empty array. The facts list queries with the answers the program worked " +
        "out itself. Nothing is wrong.";

    public override string Problem => "none";

    public override IReadOnlyList<ExpectedFinding> Expected(JsonObject facts) => [];

    public override JsonObject Arrange(ScenarioContext context)
    {
        Stockroom room = Stockroom.Current = Fill(new Stockroom());
        GC.Collect();

        var questions = new HeapQuestions();

        // Many items: every collection of the stockroom from 1,000 items on, and its arrays of objects and structs; an
        // array of numbers is data, not a collection. The holder names the field, so a collection listed twice, or a
        // list's array beside it, shows.
        (string Holder, int Count)[] grown =
        [
            ("GrownList", room.GrownList.Count),
            ("GrownDictionary", room.GrownDictionary.Count),
            ("GrownSet", room.GrownSet.Count),
            ("GrownQueue", room.GrownQueue.Count),
            ("GrownStack", room.GrownStack.Count),
            ("GrownLinkedList", room.GrownLinkedList.Count),
            ("GrownSortedDictionary", room.GrownSortedDictionary.Count),
            ("GrownSortedSet", room.GrownSortedSet.Count),
            ("GrownSortedList", room.GrownSortedList.Count),
            ("GrownConcurrentDictionary", room.GrownConcurrentDictionary.Count),
            ("GrownConcurrentQueue", room.GrownConcurrentQueue.Count),
            ("GrownConcurrentStack", room.GrownConcurrentStack.Count),
            ("GrownConcurrentBag", room.GrownConcurrentBag.Count),
            ("GrownPartList", room.GrownPartList.Count),
            ("GrownArrayList", room.GrownArrayList.Count),
            ("GrownHashtable", room.GrownHashtable.Count),
#if !NETFRAMEWORK
            ("GrownPriorityQueue", room.GrownPriorityQueue.Count),
            ("GrownImmutableArray", room.GrownImmutableArray.Length),
            ("GrownImmutableList", room.GrownImmutableList.Count),
            ("GrownImmutableDictionary", room.GrownImmutableDictionary.Count),
            ("GrownImmutableSet", room.GrownImmutableSet.Count),
            ("GrownImmutableSortedDictionary", room.GrownImmutableSortedDictionary.Count),
            ("GrownImmutableSortedSet", room.GrownImmutableSortedSet.Count),
#endif
            ("FullList", room.FullList.Count),
            ("HalfList", room.HalfList.Count),
            ("SparseParts", room.SparseParts.Length),
            ("FullParts", room.FullParts.Length),
            ("SparseSlots", room.SparseSlots.Length),
            ("NoNames", room.NoNames.Length),
        ];
        questions.List("many-items", Query(["count()"], Where("count()", "ge", 1_000)), grown, static c => [c.Count], holders: Holders(grown.Select(static c => c.Holder)), among: Program);

        // Nearly empty: at least 1,000 places, at most a tenth of them in use.
        (string Holder, int Capacity, int Filled, int ItemBytes)[] sparse =
        [
            ("PresizedList", room.PresizedList.Capacity, room.PresizedList.Count, IntPtr.Size),
            ("PresizedStructList", room.PresizedStructList.Capacity, room.PresizedStructList.Count, 16),
            ("ClearedDictionary", Capacity(room.ClearedDictionary), room.ClearedDictionary.Count, 24),
            ("ThinnedDictionary", Capacity(room.ThinnedDictionary), room.ThinnedDictionary.Count, 24),
            ("ThinnedSet", Capacity(room.ThinnedSet), room.ThinnedSet.Count, 12),
            ("DrainedQueue", 9_000, room.DrainedQueue.Count, IntPtr.Size),
            ("DrainedStack", 8_000, room.DrainedStack.Count, sizeof(long)),
            ("SparseParts", room.SparseParts.Length, room.SparseParts.Count(static p => p is not null), IntPtr.Size),
            ("SparseNumbers", room.SparseNumbers.Length, room.SparseNumbers.Count(static n => n != 0), sizeof(int)),
            ("SparseSlots", room.SparseSlots.Length, room.SparseSlots.Count(static s => s is not { Bin: 0, Code: 0 }), 16),
            ("EmptyBuffer", room.EmptyBuffer.Length, 0, 1),
            ("NoNames", room.NoNames.Length, 0, IntPtr.Size),
            ("SparseGrid", room.SparseGrid.Length, room.SparseGrid.Cast<int>().Count(static n => n != 0), sizeof(int)),
        ];
        questions.List("nearly-empty", Query(["capacity()", "filled()"], Where("capacity()", "ge", 1_000), Where("fillPercent()", "le", 10)),
            sparse, static c => [c.Capacity, c.Filled], holders: Holders(sparse.Select(static c => c.Holder)), among: Program);

        JsonObject wasteful = Query(["unusedBytes()"], Where("capacity()", "ge", 1_000), Where("fillPercent()", "le", 10), Where("unusedBytes()", "ge", 60_000));
        wasteful["orderBy"] = "unusedBytes()";
        questions.List("unused-bytes", wasteful, sparse.Select(UnusedBytes).Where(static bytes => bytes >= 60_000).OrderByDescending(static bytes => bytes), static bytes => [bytes], ordered: true, among: Program);

        // The ready-made queries, whose defaults are higher: 10,000 items, and 1,000 places a tenth of which are in use.
        AskGrown("ready-biggest-collections", 10_000, Ready("biggest-collections"));
        AskGrown("ready-biggest-collections-all-given", 1_400, Ready("biggest-collections", ("items", 1_400)));
        AskSparse("ready-nearly-empty-collections", 1_000, 10, Ready("nearly-empty-collections"));
        AskSparse("ready-nearly-empty-collections-all-given", 9_000, 0, Ready("nearly-empty-collections", ("capacity", 9_000), ("fillPercent", 0)));
        void AskGrown(string name, int items, JsonObject query)
        {
            (string Holder, int Count)[] matches = [.. grown.Where(c => c.Count >= items)];
            questions.List(name, query, matches, static c => [c.Count], holders: Holders(matches.Select(static c => c.Holder)), among: Program);
        }

        void AskSparse(string name, int capacity, int fillPercent, JsonObject query)
        {
            (string Holder, int Capacity, int Filled, int ItemBytes)[] matches = [.. sparse.Where(c => c.Capacity >= capacity && c.Filled * 100.0 / c.Capacity <= fillPercent)];
            questions.List(name, query, matches, static c => [c.Capacity, c.Filled, UnusedBytes(c)], holders: Holders(matches.Select(static c => c.Holder)), among: Program);
        }

        return new JsonObject { ["queries"] = questions.ToJson() };

        static long UnusedBytes((string Holder, int Capacity, int Filled, int ItemBytes) c) => (long)(c.Capacity - c.Filled) * c.ItemBytes;
    }

    private static Stockroom Fill(Stockroom room)
    {
        for (int i = 0; i < 1_500; i++)
        {
            room.GrownList.Add(new Part(i));
            room.GrownDictionary.Add(i * 3, new Part(i));
            room.GrownSet.Add("part " + i);
            room.GrownQueue.Enqueue(new Part(i));
            room.GrownStack.Push(new Slot(i, 1));
            room.GrownLinkedList.AddLast(new Part(i));
            room.GrownSortedDictionary.Add(i, new Part(i));
            room.GrownSortedSet.Add(i);
            room.GrownSortedList.Add(i, new Part(i));
            room.GrownConcurrentDictionary.TryAdd(i, new Part(i));
            room.GrownConcurrentQueue.Enqueue(new Part(i));
            room.GrownConcurrentStack.Push(new Part(i));
            room.GrownConcurrentBag.Add(new Part(i));
            room.GrownPartList.Add(new Part(i));
            room.GrownArrayList.Add(new Part(i));
            room.GrownHashtable.Add(i, new Part(i));
#if !NETFRAMEWORK
            room.GrownPriorityQueue.Enqueue(new Part(i), -i);
#endif
        }

#if !NETFRAMEWORK
        room.GrownImmutableArray = [.. room.GrownList.Take(1_100)];
        room.GrownImmutableList = [.. room.GrownList.Take(1_200)];
        room.GrownImmutableDictionary = room.GrownList.Take(1_300).ToImmutableDictionary(static p => p.Number);
        room.GrownImmutableSet = [.. Enumerable.Range(0, 1_350)];
        room.GrownImmutableSortedDictionary = room.GrownList.Take(1_050).ToImmutableSortedDictionary(static p => p.Number, static p => p);
        room.GrownImmutableSortedSet = [.. Enumerable.Range(0, 1_150)];
#endif

        // Items added by another thread, some of which this one takes.
        ScenarioContext.StartThread("Restock", () =>
        {
            for (int i = 0; i < 50; i++)
            {
                room.GrownConcurrentBag.Add(new Part(i));
            }
        }).Join();
        for (int i = 0; i < 1_510; i++)
        {
            room.GrownConcurrentBag.TryTake(out _);
        }

        for (int i = 0; i < 1_000; i++)
        {
            room.GrownConcurrentBag.Add(new Part(i));
        }

        // Counts that differ, and items taken out again.
        for (int i = 0; i < 100; i++)
        {
            room.GrownDictionary.Remove(i * 3);
            room.GrownQueue.Dequeue();
            room.GrownConcurrentDictionary.TryRemove(i, out _);
            room.GrownConcurrentQueue.TryDequeue(out _);
            room.GrownStack.Pop();
            room.GrownHashtable.Remove(i);
        }

        // Items at both ends of the queue's array.
        for (int i = 0; i < 700; i++)
        {
            room.GrownQueue.Enqueue(new Part(i));
        }

        room.PresizedList.AddRange([new Part(1), new Part(2), new Part(3)]);
        room.PresizedStructList.Add(new Slot(1, 1));
        for (int i = 0; i < 6_000; i++)
        {
            room.ClearedDictionary.Add(i, new Part(i));
            room.ThinnedDictionary.Add(i, i);
            room.ThinnedSet.Add(i);
            room.DrainedQueue.Enqueue(new Part(i));
            room.DrainedStack.Push(i);
            room.DrainedConcurrentQueue.Enqueue(new Part(i));
        }

        room.ClearedDictionary.Clear();
        for (int i = 0; i < 5_950; i++)
        {
            room.ThinnedDictionary.Remove(i);
            room.ThinnedSet.Remove(i);
            room.DrainedQueue.Dequeue();
            room.DrainedStack.Pop();
            room.DrainedConcurrentQueue.TryDequeue(out _);
        }

        for (int i = 0; i < 4_000; i++)
        {
            room.FullList.Add(new Part(i));
            if (i % 2 == 0)
            {
                room.HalfList.Add(new Part(i));
            }
        }

        for (int i = 0; i < 12_000; i += 100)
        {
            room.SparseParts[i] = new Part(i);
        }

        for (int i = 0; i < room.FullParts.Length; i++)
        {
            room.FullParts[i] = new Part(i);
        }

        // The last element of each, where a scan that stops early would miss it.
        room.SparseNumbers[room.SparseNumbers.Length - 1] = -1;
        room.SparseSlots[room.SparseSlots.Length - 1] = new Slot(0, 5);
        room.SparseGrid[59, 49] = 1;
        return room;
    }

    // Room for items is not public everywhere; the array behind a dictionary or a set is, by reflection.
    private static int Capacity(object collection)
    {
        const System.Reflection.BindingFlags Private = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic;
        foreach (string name in new[] { "_entries", "entries", "_slots", "m_slots" })
        {
            if (collection.GetType().GetField(name, Private)?.GetValue(collection) is Array entries)
            {
                return entries.Length;
            }
        }

        throw new InvalidOperationException($"{collection.GetType()} has no array this scenario knows.");
    }

    private static Dictionary<string, int> Holders(IEnumerable<string> fields) => fields.ToDictionary(static f => Field + f, static _ => 1);

    // A query over the objects of every type.
    private static JsonObject Query(string[] show, params JsonObject[] conditions) => new()
    {
        ["where"] = new JsonArray([.. conditions]),
        ["show"] = new JsonArray([.. show.Select(static s => (JsonNode)s)]),
        ["holders"] = true,
    };
}
