// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Diagnostics;
using DumpMiner.Dumps;
using Microsoft.Diagnostics.Runtime;

namespace DumpMiner.Analysis;

/// <summary>
/// A <see cref="HeapQuery"/> answered over a whole heap, from which reports of different pages are listed: an engine
/// keeps the last one while its dump is open, so that a host pages through the answer without walking the heap again.
/// What there may be millions of (the objects, the groups) is memory-mapped when large; dispose the run to release it.
/// </summary>
internal sealed class HeapQueryRun : IDisposable
{
    /// <summary>Objects of each type that every condition is asked of, whatever the first ones say: enough to tell a constant that means nothing for a value from an object that does not match.</summary>
    private const int CheckedPerType = 64;

    private const int MaxTypes = 50;
    private const int MaxHolders = 50;
    private const int MaxHeldBy = 5;
    private const int CancellationInterval = 1 << 12;

    private readonly DumpSummary _dump;
    private readonly HeapQuery _query;
    private readonly string _identity;
    private readonly ClrHeap _heap;
    private readonly HeapGraph _graph;
    private readonly LiveHeapTotals _heapTotals;
    private readonly CancellationToken _cancellationToken;
    private readonly ValueReader _reader;
    private readonly ValueKeys _keys;
    private readonly ValueReader.CompiledPath[] _where;
    private readonly QueryComparer[] _comparers;
    private readonly ValueReader.CompiledPath[] _groupBy;
    private readonly ValueReader.CompiledPath[] _show;
    private readonly ValueReader.CompiledPath? _sum;
    private readonly ValueReader.CompiledPath? _orderBy;
    private readonly List<ValueReader.CompiledPath> _notFound; // Those no object has had yet: until one has, each is asked, to tell a wrong name from an object that does not match.
    private readonly bool _readsItems;
    private readonly Dictionary<ulong, TypePlan> _types = [];
    private readonly LargeList<Row> _rows = new();
    private readonly GroupTable? _groups;
    private readonly bool _descending;
    private readonly int? _keep;
    private ValueTotal _total;
    private long _examined;
    private long _notRead;
    private long _matched;
    private long _matchedBytes;
    private int _groupsListed;
    private HolderIndex? _holders;
    private HeapQueryHolders? _holderList;
    private ObjectMarks? _parts; // The arrays that collections keep their items in, until the holders are known.
    private string? _notNumber;
    private double _totalMs;

    private HeapQueryRun(DumpSession session, HeapQuery query, HeapGraph graph, LiveHeapTotals heapTotals, int? keep, CancellationToken cancellationToken)
    {
        _dump = session.Summary with { SymbolNotes = session.SymbolNotes };
        _query = query;
        _identity = IdentityOf(query);
        _graph = graph;
        _heapTotals = heapTotals;
        _heap = session.Runtime!.Heap;
        _cancellationToken = cancellationToken;
        _reader = new ValueReader(session, cancellationToken);
        _keys = new ValueKeys(_heap.Runtime.DataTarget.DataReader);
        string? seenAs = query.From?.Type;
        _where = [.. (query.Where ?? []).Select(c => Compile(c.Field))];
        _comparers = [.. (query.Where ?? []).Select(c => new QueryComparer(c, _keys))];
        _groupBy = [.. (query.GroupBy ?? []).Select(Compile)];
        _show = [.. (query.Show ?? []).Select(Compile)];
        _sum = query.Sum is { } sum ? Compile(sum) : null;
        _orderBy = query is { IsGrouped: false, OrderBy: { } orderBy } ? Compile(orderBy) : null;
        _notFound = [.. _where.Concat(_groupBy).Concat(_show).Append(_sum).Append(_orderBy).OfType<ValueReader.CompiledPath>()];
        _readsItems = _where.Concat(_groupBy).Append(_sum).Append(_orderBy).Any(static p => p is { Path: { Fields.Length: 0, Function: { } function } } && CollectionReader.IsOfItems(function));
        _groups = query.IsGrouped ? new GroupTable(totals: _sum is not null) : null;
        _descending = query.Descending ?? true;

        // What holds the objects is worked out from all of them.
        _keep = query.Holders || query.IsGrouped ? null : keep;

        ValueReader.CompiledPath Compile(string path) => new(ValuePath.Parse(path), seenAs);
    }

    /// <summary>What makes two queries the same question, whatever they are called.</summary>
    public static string IdentityOf(HeapQuery query) => (query with { Name = null, Description = null }).ToJson();

    /// <summary>Answers <paramref name="query"/>, which is valid, over a marked heap.</summary>
    /// <param name="session">The open dump; it stays open while the run is used.</param>
    /// <param name="query">The query.</param>
    /// <param name="graph">The marked heap.</param>
    /// <param name="heapTotals">What it holds.</param>
    /// <param name="holders">Makes the search for what holds an object; called only when the query asks.</param>
    /// <param name="keep">How many of the first objects to keep, when no more will be listed; null for all.</param>
    /// <param name="cancellationToken">Cancels the walk.</param>
    /// <exception cref="ArgumentException">No object looked at has a value the query names, or what it is compared with means nothing for it.</exception>
    public static HeapQueryRun Take(DumpSession session, HeapQuery query, HeapGraph graph, LiveHeapTotals heapTotals, Func<HolderIndex> holders, int? keep, CancellationToken cancellationToken)
    {
        long start = Stopwatch.GetTimestamp();
        var run = new HeapQueryRun(session, query, graph, heapTotals, keep, cancellationToken);
        try
        {
            run.Walk();
            run.ThrowIfMisnamed();
            run.Order();
            if (query.Holders)
            {
                run.FindHolders(holders());
            }

            run._totalMs = RetainedAnalysis.Elapsed(start);
            return run;
        }
        catch
        {
            run.Dispose();
            throw;
        }
    }

    /// <summary>Whether this run answers <paramref name="query"/> and kept the page <paramref name="options"/> ask for.</summary>
    public bool Holds(HeapQuery query, HeapQueryOptions options) =>
        IdentityOf(query) == _identity && (_groups is not null || _rows.Count == _matched || (options.Top > 0 && (long)options.Skip + options.Top <= _rows.Count));

    /// <summary>The report of the page <paramref name="options"/> ask for.</summary>
    /// <param name="query">The query, for its name and description.</param>
    /// <param name="options">The page.</param>
    /// <param name="cancellationToken">Cancels reading the values of the page.</param>
    /// <exception cref="WithheldTextException">The query compares text, and <paramref name="options"/> withhold it.</exception>
    public HeapQueryReport Report(HeapQuery query, HeapQueryOptions options, CancellationToken cancellationToken)
    {
        // How many strings contain a guess tells what is in them, whether or not their text is given.
        if (options.WithholdText && Array.Find(_comparers, static c => c.ComparedText) is { Condition: { } condition })
        {
            throw new WithheldTextException($"{condition.Field} is text, and this query compares what is in it, which is withheld here. Compare it with null, with length(), or with another object's by same-as, or group by it.");
        }

        var writer = new ValueWriter(_heap, _reader.Objects, options.MaxTextLength, options.WithholdText);
        return ReportOf(_dump, query, _heapTotals, _totalMs) with
        {
            Status = RetainedAnalysis.StatusOf(_dump, _graph.Shortfall),
            ReasonCode = _graph.Shortfall,
            Result = new HeapQueryResult
            {
                Examined = _examined,
                DerivedNotExamined = _query.From is { Type: { } type, Derived: false } ? DerivedFrom(type) : null,
                SimilarTypes = _examined == 0 && _query.From?.Type is { } missing && SimilarTypes.To(missing, _types.Values.Select(static t => t.Type.DisplayName ?? HeapGraph.UnknownType)) is { Count: > 0 } similar ? similar : null,
                NotRead = _notRead,
                Matched = TotalOf(_matched, _matchedBytes, _total),
                Types = ListTypes(),
                Objects = _groups is null ? ListObjects(writer, options, cancellationToken) : null,
                Groups = _groups is null ? null : ListGroups(writer, options, cancellationToken),
                Holders = _holderList,
            },
        };
    }

    /// <summary>The report of a dump whose heap cannot be measured, <paramref name="reason"/> saying why.</summary>
    public static HeapQueryReport NotMeasured(DumpSummary dump, HeapQuery query, OutcomeReason reason, double totalMs) =>
        ReportOf(dump, query, heap: null, totalMs) with { ReasonCode = reason };

    public void Dispose()
    {
        _rows.Dispose();
        _groups?.Dispose();
        _keys.Dispose();
    }

    private static HeapQueryReport ReportOf(DumpSummary dump, HeapQuery query, LiveHeapTotals? heap, double totalMs) => new()
    {
        SchemaVersion = AnalysisReport.CurrentSchemaVersion,
        Tool = ToolInfo.Current,
        Dump = dump,
        Status = RetainedAnalysis.StatusOf(dump, measured: false),
        ReasonCode = null,
        Query = query,
        Heap = heap,
        Result = null,
        Timing = new HeapQueryTiming(totalMs),
    };

    private void Walk()
    {
        foreach (HeapQueryCondition condition in _query.Where ?? [])
        {
            if (condition.Op == QueryOperator.SameAs)
            {
                SetSameAs(condition);
            }
        }

        if (!_readsItems)
        {
            foreach ((ulong address, TypePlan plan, _) in Objects())
            {
                Examine(address, plan);
            }

            return;
        }

        // An array that a collection keeps its items in is part of the collection. Which arrays are is known once every
        // collection was seen, so arrays wait until then.
        var parts = new ObjectMarks(_heap.Segments.Select(static s => s.ObjectRange), _heap.Runtime.DataTarget.DataReader.PointerSize);
        using var arrays = new LargeList<ulong>();
        foreach ((ulong address, TypePlan plan, bool wanted) in Objects(withCollections: true))
        {
            if (plan.IsCollection)
            {
                _reader.Collections.MarkParts(address, plan.Type, parts);
            }

            if (wanted && plan.Type.IsArray)
            {
                arrays.Add(address);
            }
            else if (wanted)
            {
                Examine(address, plan);
            }
        }

        for (int i = 0; i < arrays.Count; i++)
        {
            if (i % CancellationInterval == 0)
            {
                _cancellationToken.ThrowIfCancellationRequested();
            }

            ulong address = arrays[i];
            if (!parts.IsReached(address))
            {
                Examine(address, PlanOf(address)!);
            }
        }

        // What holds the objects of groups is worked out by walking them again.
        _parts = _query is { Holders: true, IsGrouped: true } ? parts : null;
    }

    // The objects the query looks at: those of its types, liveness and part of the heap. With collections, those too
    // that it does not look at, wherever they are: an array can be in another part of the heap than its collection.
    private IEnumerable<(ulong Address, TypePlan Plan, bool Wanted)> Objects(bool withCollections = false)
    {
        Liveness liveness = _query.From?.Liveness ?? Liveness.Live;
        ObjectGeneration? generation = _query.From?.Generation;
        if (liveness == Liveness.Live && generation is null)
        {
            int seen = 0;
            foreach (ulong address in _graph.Marks.Reached())
            {
                if (++seen % CancellationInterval == 0)
                {
                    _cancellationToken.ThrowIfCancellationRequested();
                }

                if (PlanOf(address) is { } plan && (plan.Wanted || (withCollections && plan.IsCollection)))
                {
                    yield return (address, plan, plan.Wanted);
                }
            }

            yield break;
        }

        foreach (HeapObjectWalk.Item item in HeapObjectWalk.Of(_heap, withCollections ? null : generation, _cancellationToken))
        {
            if (item.Object is not { Type.IsFree: false } obj || PlanOf(obj.Address) is not { } plan)
            {
                continue;
            }

            bool wanted = plan.Wanted && (generation is null || item.Generation == generation) &&
                (liveness == Liveness.All || _graph.IsLive(obj.Address) == (liveness == Liveness.Live));
            if (wanted || (withCollections && plan.IsCollection))
            {
                yield return (obj.Address, plan, wanted);
            }
        }
    }

    private TypePlan? PlanOf(ulong address)
    {
        if (!_heap.Runtime.DataTarget.DataReader.ReadPointer(address, out ulong methodTable))
        {
            return null;
        }

        if (!_types.TryGetValue(methodTable, out TypePlan? plan))
        {
            // A collector that was marking may have set the lowest bit, so the type is asked for by the object.
            if (_heap.GetObjectType(address) is not { IsFree: false } type)
            {
                return null;
            }

            _types.Add(methodTable, plan = new TypePlan(type, Wants(type), _readsItems && _reader.Collections.IsCollection(type)));
        }

        return plan;
    }

    private bool Wants(ClrType type) => _query.From is not { Type: { } name } from
        || (type.DisplayName ?? HeapGraph.UnknownType) == name
        || (from.Derived && IsA(type, name));

    /// <summary>Whether the type is the one named, derives from it or implements it.</summary>
    internal static bool IsA(ClrType type, string name)
    {
        for (ClrType? current = type; current is not null; current = current.BaseType)
        {
            if (current.DisplayName == name || current.EnumerateInterfaces().Any(i => i.Name == name))
            {
                return true;
            }
        }

        return false;
    }

    private void Examine(ulong address, TypePlan plan)
    {
        _examined++;
        bool check = plan.Examined++ < CheckedPerType;
        bool matches = true;
        bool notRead = false;
        for (int i = 0; i < _where.Length && (matches || check); i++)
        {
            bool? match = _comparers[i].Matches(_reader.Read(address, plan.Type, _where[i]));
            notRead |= match is null;
            matches &= match != false;
        }

        if (_notFound.Count > 0)
        {
            foreach (ValueReader.CompiledPath path in _notFound)
            {
                _ = _reader.Read(address, plan.Type, path);
            }

            _notFound.RemoveAll(static p => p.Found);
        }

        if (!matches || notRead)
        {
            _notRead += matches && notRead ? 1 : 0;
            return;
        }

        ValueKey? key = null;
        if (_groups is not null)
        {
            key = KeyOf(address, plan.Type);
            if (key is null)
            {
                return;
            }
        }

        ulong size = _heap.GetObject(address, plan.Type).Size;
        HeapValue? number = _sum is null ? null : NumberOf(address, plan.Type, _sum);
        if (number is { } added)
        {
            _total.Add(added);
        }

        _matched++;
        _matchedBytes += (long)size;
        plan.Matched++;
        plan.MatchedBytes += (long)size;
        if (key is { } group)
        {
            _groups!.Add(group, address, size, number);
            return;
        }

        _rows.Add(new Row(address, _orderBy is null ? size : OrderOf(address, plan.Type, _orderBy)));
        if (_keep is { } keep && _rows.Count >= Math.Max(2L * keep, CancellationInterval))
        {
            SortRows();
            _rows.Truncate(Math.Min(_rows.Count, keep));
        }
    }

    // Null for a value there is nothing to add of.
    private HeapValue? NumberOf(ulong address, ClrType type, ValueReader.CompiledPath path)
    {
        HeapValue value = _reader.Read(address, type, path);
        if (!value.IsNumber && value.Form is not (ValueForm.Absent or ValueForm.Unreadable or ValueForm.Null))
        {
            _notNumber ??= $"{path.Path} is not a number, so it has no sum.";
        }

        return value.IsNumber ? value : null;
    }

    private ulong? OrderOf(ulong address, ClrType type, ValueReader.CompiledPath path)
    {
        HeapValue value = _reader.Read(address, type, path);
        return value.Form is ValueForm.Text or ValueForm.Guid or ValueForm.TypeName or ValueForm.Object or ValueForm.Struct
            ? throw new ArgumentException($"{path.Path} is not a number, a time or a duration, so objects cannot be ordered by it.")
            : value.ToOrder();
    }

    // Null for an object whose type has no value to group by: it is in no group.
    private ValueKey? KeyOf(ulong address, ClrType type)
    {
        Span<ValueKey> keys = stackalloc ValueKey[HeapQuery.MaxGroupBy];
        for (int i = 0; i < _groupBy.Length; i++)
        {
            HeapValue value = _reader.Read(address, type, _groupBy[i]);
            if (value.Form == ValueForm.Absent)
            {
                return null;
            }

            if (value.Form == ValueForm.Struct)
            {
                throw new ArgumentException($"{_groupBy[i].Path} is a struct of type {value.Type?.DisplayName ?? HeapGraph.UnknownType}: group by one of its fields. {ValueReader.FieldsOf(value.Type, _groupBy[i].Path.Fields)}");
            }

            keys[i] = _keys.Of(value) ?? new ValueKey(0, (ulong)ValueForm.Unreadable);
        }

        return _groupBy.Length == 1 ? keys[0] : ValueKeys.Of(keys[.._groupBy.Length]);
    }

    private void SetSameAs(HeapQueryCondition condition)
    {
        _ = ObjectReport.TryParseAddress(condition.Value.Text, out ulong address);
        if (ObjectReader.At(_heap, address) is not var (_, type, _))
        {
            throw new ArgumentException($"{condition.Field} same-as {condition.Value.Text}: no object of the managed heap starts at that address.");
        }

        int index = Array.FindIndex(_comparers, c => ReferenceEquals(c.Condition, condition));
        HeapValue value = _reader.Read(address, type, new ValueReader.CompiledPath(_where[index].Path, _query.From?.Type)); // Not a query's object, so it does not tell that one has the value.
        if (value.Form is ValueForm.Absent or ValueForm.Unreadable or ValueForm.Struct || _keys.Of(value) is null)
        {
            throw new ArgumentException($"{condition.Field} same-as {condition.Value.Text}: the object there, of type {type.DisplayName}, has no {condition.Field} that can be read and compared.");
        }

        _comparers[index].SameAs(value);
    }

    // A name that no object has would otherwise be answered with nothing found.
    private void ThrowIfMisnamed()
    {
        if (_examined == 0)
        {
            return;
        }

        // A value shown says itself that an object has no such field, and what a field declared as an interface holds is up
        // to the program: a query of web requests shows less of them under a server that keeps less.
        if (_notFound.Find(p => p.IsMisnamed && !(p.DependsOnProgram && _show.Contains(p))) is { } misnamed)
        {
            throw new ArgumentException(Misnamed(misnamed));
        }

        foreach (QueryComparer comparer in _comparers)
        {
            if (comparer is { Compared: false, Problem: { } wrong })
            {
                throw new ArgumentException(wrong);
            }
        }

        if (_total.Count == 0 && _notNumber is { } problem)
        {
            throw new ArgumentException(problem);
        }
    }

    private string Misnamed(ValueReader.CompiledPath path)
    {
        ClrType? type = _types.Values.Where(static t => t.Examined > 0).MaxBy(static t => t.Examined)?.Type;
        return path.Why ?? (_query.From?.Type is not { } name ? $"No object has a value {path.Path}."
            : path.Path.Fields.Length == 0 ? $"No object of type {name} has a value {path.Path}."
            : $"No object of type {name} has a field {path.Path.Fields}. {ValueReader.FieldsOf(type, path.Path.Fields)}");
    }

    private void Order()
    {
        if (_groups is null)
        {
            SortRows();
        }
        else
        {
            _groupsListed = _groups.Sort(_query.MinCount ?? 1, _query.OrderBy, _descending);
        }
    }

    private void SortRows()
    {
        bool descending = _descending;
        _rows.Span.Sort((a, b) =>
            a.HasOrder != b.HasOrder ? (a.HasOrder ? -1 : 1)
            : a.Order != b.Order ? (a.Order < b.Order == descending ? 1 : -1)
            : a.Address.CompareTo(b.Address));
    }

    private void FindHolders(HolderIndex holders)
    {
        _holders = holders;
        List<(long Count, long Bytes)> totals = [];
        if (_groups is not null)
        {
            // The table keeps one object of each group, and what holds the others needs them all.
            foreach ((ulong address, TypePlan plan) in MatchesAgain())
            {
                Count(address, plan.Type);
            }
        }
        else
        {
            for (int i = 0; i < _rows.Count; i++)
            {
                Count(_rows[i].Address, null);
            }
        }

        _parts = null;
        HeapQueryHolder[] all = [.. totals.Select((t, i) => new HeapQueryHolder(holders[i].Name, holders[i].Root, t.Count, t.Bytes)).Where(static h => h.Count > 0)
            .OrderByDescending(static h => h.Count).ThenBy(static h => h.Name, StringComparer.Ordinal)];
        _holderList = new HeapQueryHolders(all.Length, 0, all.Length > MaxHolders, [.. all.Take(MaxHolders)]);

        void Count(ulong address, ClrType? type)
        {
            int[] numbers = holders.HoldersOf(address, _cancellationToken);
            if (numbers.Length == 0)
            {
                return;
            }

            long size = (long)(type is null ? _heap.GetObject(address) : _heap.GetObject(address, type)).Size;
            while (totals.Count < holders.Count)
            {
                totals.Add(default);
            }

            foreach (int number in numbers)
            {
                totals[number] = (totals[number].Count + 1, totals[number].Bytes + size);
            }
        }
    }

    private IEnumerable<(ulong Address, TypePlan Plan)> MatchesAgain()
    {
        foreach ((ulong address, TypePlan plan, _) in Objects())
        {
            if (plan.Matched > 0 && _parts?.IsReached(address) != true && KeyOf(address, plan.Type) is not null && _where.Zip(_comparers).All(c => c.Second.Matches(_reader.Read(address, plan.Type, c.First)) == true))
            {
                yield return (address, plan);
            }
        }
    }

    // Live objects of the types that derive from the one asked for, which only the count of the live heap knows of.
    private long DerivedFrom(string name) => (_graph.Census ?? []).Where(t => t.Type.DisplayName != name && IsA(t.Type, name)).Sum(static t => t.Count);

    private HeapQueryTotal TotalOf(long count, long bytes, ValueTotal total) => new(count, bytes, _sum is null ? null : total.ToValue(), _sum is null ? null : total.Count);

    private HeapQueryTypes ListTypes()
    {
        HeapQueryType[] types = [.. _types.Values.Where(static t => t.Matched > 0)
            .GroupBy(static t => t.Type.DisplayName ?? HeapGraph.UnknownType, StringComparer.Ordinal)
            .Select(static g => new HeapQueryType(g.Key, g.Sum(static t => t.Matched), g.Sum(static t => t.MatchedBytes)))
            .OrderByDescending(static t => t.Count).ThenBy(static t => t.Name, StringComparer.Ordinal)];
        return new HeapQueryTypes(types.Length, 0, types.Length > MaxTypes, [.. types.Take(MaxTypes)]);
    }

    private HeapQueryObjects ListObjects(ValueWriter writer, HeapQueryOptions options, CancellationToken cancellationToken)
    {
        int skip = (int)Math.Min(options.Skip, _matched);
        int count = (int)Math.Min(options.Top == 0 ? int.MaxValue : options.Top, _matched - skip);
        var items = new HeapQueryObject[count];
        for (int i = 0; i < count; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            ulong address = _rows[skip + i].Address;
            ClrType type = _heap.GetObjectType(address)!;
            HeapObject described = ObjectReader.Describe(_heap.GetObject(address, type), type, _heap.GetSegmentByAddress(address)!);
            items[i] = new HeapQueryObject
            {
                Address = described.Address,
                Type = described.Type,
                Size = described.Size,
                Generation = described.Generation,
                Live = _graph.IsLive(address),
                Values = [.. _show.Select(path => writer.Write(_reader.Read(address, type, path)))],
                HeldBy = _holders is null ? null : [.. _holders.HoldersOf(address, cancellationToken).Select(n => _holders[n].Name).Order(StringComparer.Ordinal).Take(MaxHeldBy)],
            };
        }

        return new HeapQueryObjects(_matched, skip, skip + count < _matched, items);
    }

    private HeapQueryGroups ListGroups(ValueWriter writer, HeapQueryOptions options, CancellationToken cancellationToken)
    {
        int skip = Math.Min(options.Skip, _groupsListed);
        int count = Math.Min(options.Top == 0 ? int.MaxValue : options.Top, _groupsListed - skip);
        var items = new HeapQueryGroup[count];
        for (int i = 0; i < count; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            (GroupTable.Group group, ValueTotal total) = _groups![skip + i];
            ClrType type = _heap.GetObjectType(group.Example)!;
            items[i] = new HeapQueryGroup(
                [.. _groupBy.Select(path => writer.Write(_reader.Read(group.Example, type, path)))],
                TotalOf(group.Count, group.Bytes, total),
                Hex.Address(group.Example));
        }

        return new HeapQueryGroups(_groups!.Count, _groupsListed, skip, skip + count < _groupsListed, items);
    }

    /// <summary>A type the walk met, and what matched of it.</summary>
    /// <param name="type">The type.</param>
    /// <param name="wanted">Whether the query looks at its objects.</param>
    /// <param name="isCollection">Whether its objects are collections whose arrays are part of them.</param>
    private sealed class TypePlan(ClrType type, bool wanted, bool isCollection)
    {
        public ClrType Type { get; } = type;

        public bool Wanted { get; } = wanted;

        public bool IsCollection { get; } = isCollection;

        public long Examined { get; set; }

        public long Matched { get; set; }

        public long MatchedBytes { get; set; }
    }

    /// <summary>
    /// An object that matches, and what to order it by. Objects are aligned to four bytes at least, so the lowest bit of
    /// the address is free to hold whether there is anything to order by.
    /// </summary>
    private readonly struct Row(ulong address, ulong? order)
    {
        private readonly ulong _addressAndHasOrder = address | (order is null ? 0UL : 1UL);

        public ulong Address => _addressAndHasOrder & ~1UL;

        public bool HasOrder => (_addressAndHasOrder & 1) != 0;

        public ulong Order { get; } = order ?? 0;
    }
}
