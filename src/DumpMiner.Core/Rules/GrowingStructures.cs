// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using DumpMiner.Analysis;
using Microsoft.Diagnostics.Runtime;
using static DumpMiner.Rules.HeapFindings;

namespace DumpMiner.Rules;

/// <summary>
/// What grows without being a collection that counts its changes: objects that each reference the one before them, a text
/// that is only appended to, and a table of calls whose answers nobody waits for any more.
/// </summary>
internal static class GrowingStructures
{
    public static readonly CompositeFormat Chain = CompositeFormat.Parse(
        "{0} {1} objects form one chain, in which each references the next through {2}, and keep at least {3} alive: the newest one keeps all the others.");

    public static readonly CompositeFormat Chains = CompositeFormat.Parse(
        "{0} {1} objects form {2} chains, in which each references the next through {3}, and keep at least {4} alive: the newest one of each keeps all the others.");

    public static readonly CompositeFormat Text = CompositeFormat.Parse(
        "The text in {0} was only ever appended to: it is {1} characters long and keeps at least {2} alive.");

    public static readonly CompositeFormat Unanswered = CompositeFormat.Parse(
        "{0} of the {1} entries of {2} wait for an answer that nothing waits for any more: each holds a TaskCompletionSource that nobody completed and whose task nothing awaits.");

    // Structures that a program goes through link by link, such as the entries of one bucket, are far shorter.
    private const int MinChain = 10_000;

    // The newest objects of a chain can be shared with something else, such as the operation that runs now.
    private const int MaxFromHead = 64;

    // The types of one chain that a finding names.
    private const int MaxTypes = 3;

    // Many objects with some text each, such as the calls that run now, tell of many objects, not of a text that grows.
    private const long MinTextBytes = 8L << 20;

    private const int MinUnanswered = 1_000;

    private const int CancellationInterval = 1 << 16;

    /// <summary>The findings on them, the ones that keep the most memory alive first.</summary>
    /// <param name="context">The dump.</param>
    /// <param name="threshold">The fewest bytes that a chain or a text keeps alive.</param>
    /// <param name="named">The tables that a finding names already. Those of the findings returned are added.</param>
    /// <param name="cancellationToken">Cancels the search.</param>
    public static List<Finding> Find(RuleContext context, long threshold, HashSet<ulong> named, CancellationToken cancellationToken)
    {
        ReferenceGraph graph = context.Dominators.Graph;
        var objects = new OfType[graph.Types.Count];
        for (int node = graph.FirstObject; node < graph.NodeCount; node++)
        {
            if (node % CancellationInterval == 0)
            {
                cancellationToken.ThrowIfCancellationRequested();
            }

            if (graph.TypeNumber(node) is >= 0 and var type)
            {
                objects[type] = new OfType(objects[type].Count + 1, objects[type].Count == 0 ? node : objects[type].First, node);
            }
        }

        using var search = new Search(context, objects, threshold, cancellationToken);
        return [.. search.LongChains(), .. search.Texts(), .. search.UnansweredCalls(named)];
    }

    /// <summary>The live objects of a type: how many, and the graph nodes of the first and the last by address.</summary>
    private readonly record struct OfType(int Count, int First, int Last);

    private sealed class Search(RuleContext context, OfType[] objects, long threshold, CancellationToken cancellationToken) : IDisposable
    {
        private readonly HeapGraph _heap = context.Heap;
        private readonly HeapDominators _dominators = context.Dominators;
        private readonly ReferenceGraph _graph = context.Dominators.Graph;
        private HeapHolders? _holders;

        private HeapHolders Holders => _holders ??= new HeapHolders(_heap, _dominators, cancellationToken);

        public IEnumerable<Finding> LongChains()
        {
            // The types whose objects reference one object of their own kind and no more: with a second such field, as the
            // nodes of a list that is also cut at its other end have, the chain does not have to grow.
            var links = Enumerable.Range(0, objects.Length)
                .Where(type => objects[type].Count > 0)
                .Select(type => (Type: type, Link: LinkOf(_graph.Types[type], objects[type])))
                .Where(static t => t.Link is not null)
                .GroupBy(static t => (Owner: t.Link!.ContainingType.MethodTable, t.Link.Offset), static t => (t.Type, Link: t.Link!))
                .Where(g => g.Sum(t => (long)objects[t.Type].Count) >= MinChain)
                .ToArray();
            foreach (var link in links)
            {
                Dictionary<int, ClrInstanceField> fieldOf = link.ToDictionary(static t => t.Type, static t => t.Link);
                (int Head, int Length)[] chains = [.. Longest(fieldOf)];
                if (chains.Length > 0 && chains.Sum(c => Retained(c.Head, fieldOf)) is var bytes && bytes >= threshold && Holders.KeptPlace(_graph.Address(chains[0].Head)) is var (kept, place))
                {
                    yield return ReportChains(fieldOf[_graph.TypeNumber(chains[0].Head)], [.. link.OrderByDescending(t => objects[t.Type].Count).Select(t => _graph.Types[t.Type].DisplayName!)], chains, bytes, kept, place);
                }
            }
        }

        public IEnumerable<Finding> Texts()
        {
            const string BuilderType = "System.Text.StringBuilder";
            int type = Enumerable.Range(0, objects.Length).FirstOrDefault(t => objects[t].Count > 0 && _graph.Types[t].DisplayName == BuilderType, -1);
            if (type < 0)
            {
                return [];
            }

            // A long text is a chain of parts, the last of which stands for all.
            HashSet<int> parts = [];
            List<int> all = [];
            foreach (int node in OfTypes([type]))
            {
                all.Add(node);
                if (_heap.GetObject(_graph.Address(node)).TryReadObjectField("m_ChunkPrevious", out ClrObject previous) && _graph.NodeOf(previous.Address) is >= 0 and var before)
                {
                    parts.Add(before);
                }
            }

            (int Node, long Bytes)[] texts = [.. all.Where(n => !parts.Contains(n)).Select(n => (Node: n, Bytes: _dominators.Retained(n))).Where(static t => t.Bytes >= MinTextBytes)];
            if (texts.Sum(static t => t.Bytes) < threshold)
            {
                return [];
            }

            // Several objects of one class can each have such a text. One in a variable is being put together.
            return texts.OrderByDescending(static t => t.Bytes).Take(MaxFromHead)
                .Where(t => IsNeverCut(t.Node))
                .Select(t => (t.Node, t.Bytes, Kept: Holders.KeptPlace(_graph.Address(t.Node))))
                .Where(static t => t.Kept is { Place.Subject.Kind: SubjectKind.Field })
                .Select(static t => (t.Node, t.Bytes, t.Kept!.Value.Chain, t.Kept.Value.Place))
                .GroupBy(static t => t.Place!.Subject.Id, StringComparer.Ordinal)
                .Select(static g => (Texts: g.ToArray(), Bytes: g.Sum(static t => t.Bytes)))
                .Where(g => g.Bytes >= threshold)
                .OrderByDescending(static g => g.Bytes)
                .Select(g => ReportText(g.Texts[0].Place!, [.. g.Texts.Select(static t => t.Node)], g.Bytes, g.Texts[0].Chain));
        }

        public IEnumerable<Finding> UnansweredCalls(HashSet<ulong> named)
        {
            int[] sources = [.. Enumerable.Range(0, objects.Length).Where(t => objects[t].Count > 0 && _graph.Types[t].DisplayName?.StartsWith("System.Threading.Tasks.TaskCompletionSource", StringComparison.Ordinal) == true)];
            if (sources.Sum(t => (long)objects[t].Count) < MinUnanswered)
            {
                yield break;
            }

            List<(string, ulong)> waiting = [.. OfTypes(sources).Where(IsUnanswered).Select(n => ("", _graph.Address(n)))];
            if (waiting.Count < MinUnanswered)
            {
                yield break;
            }

            var collections = new CollectionReader(context.Runtime.Heap);
            foreach (var kept in LostClients.InTables(context, waiting, cancellationToken).GroupBy(static t => t.Table.Address).OrderByDescending(static g => g.Count()))
            {
                ClrObject table = kept.First().Table;
                int entries = kept.Count();
                if (entries >= MinUnanswered && kept.DistinctBy(static t => t.Entry).Count() * 2 > entries &&
                    collections.Read(table.Address, table.Type!, ComputedValue.Count) is { Form: ValueForm.Integer, Bits: var count } && entries * 2L >= (long)count &&
                    Holders.KeptPlace(table.Address) is var (chain, _) && named.Add(table.Address))
                {
                    yield return ReportUnanswered(table, (long)count, [.. kept.Select(static t => t.Handler.Stage)], chain);
                }
            }
        }

        public void Dispose() => _holders?.Dispose();

        private IEnumerable<int> OfTypes(IEnumerable<int> types)
        {
            HashSet<int> wanted = [.. types];
            for (int node = _graph.FirstObject; node < _graph.NodeCount; node++)
            {
                if (node % CancellationInterval == 0)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                }

                if (wanted.Contains(_graph.TypeNumber(node)))
                {
                    yield return node;
                }
            }
        }

        // The one field in which the objects of a type reference another of their kind; null when they have none or
        // several, and for a type of .NET itself, whose collections are counted elsewhere. The first and the last object
        // tell it: the declared type of a field is not known when the program's files are missing.
        private ClrInstanceField? LinkOf(ClrType type, OfType objects)
        {
            if (type.IsArray || type.IsString || type.DisplayName is not { } name || name.StartsWith("System.", StringComparison.Ordinal))
            {
                return null;
            }

            ClrInstanceField? link = null;
            foreach (ClrInstanceField field in type.Fields.Where(static f => f.IsObjectReference))
            {
                if (Leads(field, objects.First) || Leads(field, objects.Last))
                {
                    if (link is not null)
                    {
                        return null;
                    }

                    link = field;
                }
            }

            return link;

            bool Leads(ClrInstanceField field, int node) =>
                field.ReadObject(_graph.Address(node), interior: false) is { IsValid: true, Type: { } other } && Family(other) == Family(type);
        }

        // The base class just under those of .NET, which the types of one family share.
        private static ulong Family(ClrType type)
        {
            ClrType family = type;
            while (family.BaseType is { DisplayName: { } above } up && !above.StartsWith("System.", StringComparison.Ordinal))
            {
                family = up;
            }

            return family.MethodTable;
        }

        // The objects at the start of the long chains, which nothing in a chain references, and how many each chain has;
        // the longest first.
        private IEnumerable<(int Head, int Length)> Longest(Dictionary<int, ClrInstanceField> fieldOf)
        {
            Dictionary<int, int> next = [];
            HashSet<int> followed = [];
            foreach (int node in OfTypes(fieldOf.Keys))
            {
                int after = _graph.NodeOf(fieldOf[_graph.TypeNumber(node)].ReadObject(_graph.Address(node), interior: false).Address);

                // Many that lead to one are a tree, as the parts of a document lead to their parents.
                next.Add(node, after >= 0 && followed.Add(after) ? after : -1);
            }

            List<(int Head, int Length)> chains = [];
            foreach (int head in next.Keys.Where(n => !followed.Contains(n)))
            {
                int length = 0;
                for (int node = head; next.TryGetValue(node, out int after); node = after)
                {
                    length++;
                }

                if (length >= MinChain)
                {
                    chains.Add((head, length));
                }
            }

            return chains.OrderByDescending(static c => c.Length);
        }

        private long Retained(int head, Dictionary<int, ClrInstanceField> fieldOf)
        {
            long most = 0;
            int node = head;
            for (int i = 0; i < MaxFromHead && node >= 0 && fieldOf.TryGetValue(_graph.TypeNumber(node), out ClrInstanceField? link) && most < threshold; i++)
            {
                most = Math.Max(most, _dominators.Retained(node));
                node = _graph.NodeOf(link.ReadObject(_graph.Address(node), interior: false).Address);
            }

            return most;
        }

        // Text that is appended fills each part before the next one starts, and what is removed or inserted leaves room.
        private bool IsNeverCut(int builder)
        {
            ClrObject part = _heap.GetObject(_graph.Address(builder));
            while (part.TryReadObjectField("m_ChunkPrevious", out ClrObject previous) && previous.IsValid)
            {
                if (!previous.TryReadField("m_ChunkLength", out int length) || !previous.TryReadObjectField("m_ChunkChars", out ClrObject chars) || !chars.IsValid || chars.AsArray().Length != length)
                {
                    return false;
                }

                part = previous;
            }

            return true;
        }

        private long LengthOf(int builder)
        {
            ClrObject last = _heap.GetObject(_graph.Address(builder));
            return last.TryReadField("m_ChunkLength", out int length) && last.TryReadField("m_ChunkOffset", out int before) ? (long)before + length : 0;
        }

        // Nobody completed the source, and nothing but the source references its task, which nothing awaits. A task that
        // something waited for until it gave up has an empty list there.
        private bool IsUnanswered(int source) =>
            _heap.GetObject(_graph.Address(source)).TryReadObjectField("_task", out ClrObject task) && task.IsValid &&
            ClrTasks.State(task) is { } state && (state & ClrTasks.Completed) == 0 &&
            _heap.HasSingleReferrer(task.Address) &&
            task.TryReadObjectField("m_continuationObject", out ClrObject continuation) &&
            (continuation.IsNull || (continuation.TryReadField("_size", out int size) && (size == 0 || (continuation.TryReadObjectField("_items", out ClrObject items) && items.IsValid && !items.EnumerateReferences(carefully: true).Any()))));

        private Finding ReportChains(ClrInstanceField link, string[] types, (int Head, int Length)[] chains, long bytes, RootChain chain, ProgramPlace? place)
        {
            string typeName = types is [var only] ? only : link.ContainingType.DisplayName!;
            string field = $"{link.ContainingType.DisplayName}.{HeapGraph.FieldName(link)}";
            long length = chains.Sum(static c => (long)c.Length);
            string pathId = context.AddEvidence(_heap.DescribePath(chain.Root, chain.Path, $"How {chain.Root.Name} reaches the first object of the {(chains.Length == 1 ? "" : "longest ")}chain"));
            string countId = context.AddEvidence(new CounterEvidence
            {
                Title = $"{Count(length)} objects follow one another through {field}{(chains.Length == 1 ? "" : $", {Count(chains[0].Length)} of them in the longest of {Count(chains.Length)} chains")}",
                Name = "objects-in-chains",
                Value = length,
                Unit = CounterUnit.Count,
            });
            string bytesId = context.AddEvidence(RetainedBytes(bytes, chains.Length == 1 ? "the chain" : "the chains"));
            return Create(
                bytes,
                chains.Length == 1 ? Chain : Chains,
                [
                    new MessageArgument { Text = Count(length), EvidenceId = countId },
                    new MessageArgument { Text = typeName, EvidenceId = countId },
                    .. chains.Length == 1 ? [] : new[] { new MessageArgument { Text = Count(chains.Length), EvidenceId = countId } },
                    new MessageArgument { Text = field, EvidenceId = countId },
                    new MessageArgument { Text = Bytes(bytes), ExactText = ExactBytes(bytes), EvidenceId = bytesId },
                ],
                [.. types.Prepend(typeName).Distinct().Take(MaxTypes).Select(Subject.Type), Subject.Field(field), .. place is null || place.Subject.Id == field ? [] : new[] { place.Subject }],
                [countId, pathId, bytesId],
                "One dump cannot show whether something cuts the chain in the end, or how fast it grows.");
        }

        private Finding ReportText(ProgramPlace place, int[] builders, long bytes, RootChain chain)
        {
            long length = builders.Sum(LengthOf);
            string pathId = context.AddEvidence(_heap.DescribePath(chain.Root, chain.Path, $"How {chain.Root.Name} reaches the longest StringBuilder"));
            string countId = context.AddEvidence(new CounterEvidence
            {
                Title = string.Create(CultureInfo.InvariantCulture, $"Characters in {(builders.Length == 1 ? "the StringBuilder" : $"the {Count(builders.Length)} StringBuilder objects")} of {place.Name}, all of whose parts but the last are full, as only appending leaves them"),
                Name = "characters",
                Value = length,
                Unit = CounterUnit.Count,
            });
            string bytesId = context.AddEvidence(RetainedBytes(bytes, place.Name));
            return Create(
                bytes,
                Text,
                [
                    new MessageArgument { Text = place.Name, EvidenceId = pathId },
                    new MessageArgument { Text = Count(length), EvidenceId = countId },
                    new MessageArgument { Text = Bytes(bytes), ExactText = ExactBytes(bytes), EvidenceId = bytesId },
                ],
                [place.Subject, Subject.Type("System.Text.StringBuilder")],
                [pathId, countId, bytesId],
                "One dump cannot show whether the text is complete soon, or how fast it grows.");
        }

        private Finding ReportUnanswered(ClrObject table, long count, ulong[] sources, RootChain chain)
        {
            ProgramPlace? place = ProgramPlace.On(_heap, chain);
            string typeName = table.Type!.DisplayName!;
            string name = ProgramPlace.NameOf(typeName, place, chain.Root);
            long bytes = _dominators.Retained(_graph.NodeOf(table.Address));
            string pathId = context.AddEvidence(_heap.DescribePath(chain.Root, chain.Path, $"How {chain.Root.Name} reaches the {ShortName(typeName)}"));
            string unansweredId = context.AddEvidence(new CounterEvidence
            {
                Title = $"Entries of {name} with a TaskCompletionSource that nobody completed and whose task nothing awaits",
                Name = "entries-nobody-waits-for",
                Value = sources.Length,
                Unit = CounterUnit.Count,
                Objects = FirstObjects(context.Runtime.Heap, sources),
            });
            string countId = context.AddEvidence(new CounterEvidence { Title = $"Entries of {name}", Name = "collection-items", Value = count, Unit = CounterUnit.Count });
            string bytesId = context.AddEvidence(RetainedBytes(bytes, name));
            return Create(
                bytes,
                Unanswered,
                [
                    new MessageArgument { Text = Count(sources.Length), EvidenceId = unansweredId },
                    new MessageArgument { Text = Count(count), EvidenceId = countId },
                    new MessageArgument { Text = name, EvidenceId = pathId },
                ],
                [.. place is null ? [] : new[] { place.Subject }, .. ProgramPlace.TypeIn(typeName, place), Subject.Type(_heap.GetObject(sources[0]).Type!.DisplayName!)],
                [unansweredId, countId, pathId, bytesId],
                "The caller may still ask for the answer later.");
        }

        private Finding Create(long bytes, CompositeFormat format, IReadOnlyList<MessageArgument> arguments, IReadOnlyList<Subject> subjects, string[] evidenceIds, string doubt) =>
            context.CreateFinding(
                FindingRole.Cause,
                SeverityOf(bytes, _heap.LiveBytes),
                GivenStackGaps(Confidence.Medium, _heap.UnscannedStacks),
                arguments: arguments,
                subjects: subjects,
                evidenceIds: [.. evidenceIds, .. StackGapEvidence(context, _heap)],
                messageFormat: format,
                doubt: DoubtGivenStackGaps(doubt, _heap.UnscannedStacks));
    }
}
