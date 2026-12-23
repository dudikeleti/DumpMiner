// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Collections;
using System.Collections.Concurrent;
#if !NETFRAMEWORK
using System.Collections.Immutable;
#endif

namespace DumpMiner.Corpus.Scenarios.Shelves;

/// <summary>An item kept in the collections; each is found by its number.</summary>
internal sealed class Part(int number)
{
    public int Number { get; } = number;
}

/// <summary>A struct item, whose size is not a pointer's.</summary>
internal struct Slot(long code, int bin)
{
    public long Code = code;
    public int Bin = bin;
}

/// <summary>A collection of the program's own that adds nothing to the one it derives from.</summary>
internal sealed class PartList : List<Part>;

/// <summary>Every collection the program keeps, each in a field of its own that says what is in it.</summary>
internal sealed class Stockroom
{
    public static Stockroom? Current { get; set; }

    // Filled as programs fill them.
    public List<Part> GrownList = [];
    public Dictionary<int, Part> GrownDictionary = [];
    public HashSet<string> GrownSet = [];
    public Queue<Part> GrownQueue = new();
    public Stack<Slot> GrownStack = new();
    public LinkedList<Part> GrownLinkedList = new();
    public SortedDictionary<int, Part> GrownSortedDictionary = [];
    public SortedSet<int> GrownSortedSet = [];
    public SortedList<int, Part> GrownSortedList = [];
    public ConcurrentDictionary<int, Part> GrownConcurrentDictionary = new();
    public ConcurrentQueue<Part> GrownConcurrentQueue = new();
    public ConcurrentStack<Part> GrownConcurrentStack = new();
    public ConcurrentBag<Part> GrownConcurrentBag = [];
    public PartList GrownPartList = [];
    public ArrayList GrownArrayList = [];
    public Hashtable GrownHashtable = [];
#if !NETFRAMEWORK
    public PriorityQueue<Part, int> GrownPriorityQueue = new();
    public ImmutableArray<Part> GrownImmutableArray = [];
    public ImmutableList<Part> GrownImmutableList = [];
    public ImmutableDictionary<int, Part> GrownImmutableDictionary = ImmutableDictionary<int, Part>.Empty;
    public ImmutableHashSet<int> GrownImmutableSet = [];
    public ImmutableSortedDictionary<int, Part> GrownImmutableSortedDictionary = ImmutableSortedDictionary<int, Part>.Empty;
    public ImmutableSortedSet<int> GrownImmutableSortedSet = [];
#endif

    // Few items in much room.
    public List<Part> PresizedList = new(20_000);
    public List<Slot> PresizedStructList = new(5_000);
    public Dictionary<int, Part> ClearedDictionary = [];
    public Dictionary<int, long> ThinnedDictionary = [];
    public HashSet<int> ThinnedSet = [];
    public Queue<Part> DrainedQueue = new(9_000);
    public Stack<long> DrainedStack = new(8_000);
    public ConcurrentQueue<Part> DrainedConcurrentQueue = new();

    // Near misses.
    public List<Part> FullList = new(4_000);
    public List<Part> HalfList = new(4_000);
    public List<Part> SmallEmptyList = new(30);

    // Arrays that belong to no collection.
    public Part?[] SparseParts = new Part?[12_000];
    public Part?[] FullParts = new Part?[3_000];
    public int[] SparseNumbers = new int[7_000];
    public Slot[] SparseSlots = new Slot[2_500];
    public byte[] EmptyBuffer = new byte[60_000];
    public string?[] NoNames = new string?[2_000];
    public int[,] SparseGrid = new int[60, 50];
}
