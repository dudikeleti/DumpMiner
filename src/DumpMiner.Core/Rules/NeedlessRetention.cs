// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Text;
using DumpMiner.Analysis;
using Microsoft.Diagnostics.Runtime;
using static DumpMiner.Rules.HeapFindings;

namespace DumpMiner.Rules;

/// <summary>
/// Memory whose holder shows that the program does not use it: the empty room of a collection, a value of an AsyncLocal
/// that work started long ago still carries, what a kept exception leads to, and the document around one part of it.
/// </summary>
internal static class NeedlessRetention
{
    public static readonly CompositeFormat Room = CompositeFormat.Parse(
        "{0} has room for {1} items and holds {2}: the arrays that it keeps for them take {3}.");

    public static readonly CompositeFormat Context = CompositeFormat.Parse(
        "{0} still carries the execution context of the code that started it, in which {1}, a value of an AsyncLocal, keeps {2} alive.");

    public static readonly CompositeFormat Error = CompositeFormat.Parse(
        "{0} keeps an exception, {1}, which alone keeps {2} alive; the type with the most bytes is {3}.");

    public static readonly CompositeFormat Part = CompositeFormat.Parse(
        "{0} keeps one {1}, and through its parent the whole document around it: {2}.");

    public static readonly IReadOnlyList<CompositeFormat> Formats = [Room, Context, Error, Part];

    // A collection grows to twice what it holds, and is sometimes filled again: one that uses less of its room than one
    // part in so many was once far larger.
    private const int MaxUse = 8;

    // Of what a part of a document keeps alive, at least this share in percent lies around it, not in it.
    private const int AroundPercent = 90;

    private const int CancellationInterval = 1 << 16;

    private enum Kind
    {
        Unknown,
        Other,
        Collection,
        Values,
        Exception,
        Part,
    }

    /// <summary>The findings on them, each with the graph node that keeps the memory; the one that keeps the most first.</summary>
    /// <param name="context">The dump.</param>
    /// <param name="threshold">The fewest bytes that one holder keeps alive.</param>
    /// <param name="reported">The fields and types that an earlier finding on what grows or leaks names.</param>
    /// <param name="cancellationToken">Cancels the search.</param>
    public static List<(int Node, Finding Finding)> Find(RuleContext context, long threshold, IReadOnlySet<string> reported, CancellationToken cancellationToken)
    {
        HeapDominators dominators = context.Dominators;
        ReferenceGraph graph = dominators.Graph;
        var kinds = new Kind[graph.Types.Count];
        List<(int Node, Kind Kind, long Bytes)> large = [];
        for (int number = 0; number < dominators.Index.KeptCount; number++)
        {
            if (number % CancellationInterval == 0)
            {
                cancellationToken.ThrowIfCancellationRequested();
            }

            int node = dominators.Index.KeptNode(number);
            if (graph.IsObject(node) && graph.TypeNumber(node) is >= 0 and var type && dominators.Retained(node) is var bytes && bytes >= threshold)
            {
                // The parts after another part of the same document, each of which leads to the next, say nothing new.
                if (KindOf(type) is not Kind.Other and var kind && (kind != Kind.Part || dominators.Index.Dominator(node) is var above && (graph.TypeNumber(above) is not (>= 0 and var holder) || KindOf(holder) != Kind.Part)))
                {
                    large.Add((node, kind, bytes));
                }
            }
        }

        // An object with one referrer that leads only to such objects is in no index: its bytes are counted on the way. A
        // collection's arrays tell without that whether it is large.
        for (int node = graph.FirstObject; node < graph.NodeCount; node++)
        {
            if (node % CancellationInterval == 0)
            {
                cancellationToken.ThrowIfCancellationRequested();
            }

            if (graph.TypeNumber(node) is >= 0 and var type && KindOf(type) is (Kind.Collection or Kind.Exception) and var kind && dominators.Index.IsDeadEnd(node) &&
                (kind == Kind.Exception || HasLargeArray(node)) && dominators.Retained(node) is var bytes && bytes >= threshold)
            {
                large.Add((node, kind, bytes));
            }
        }

        // A dictionary has two arrays, and the smaller one can be what is missing to the threshold.
        bool HasLargeArray(int collection)
        {
            foreach (int part in graph.Graph.Successors(collection))
            {
                if (graph.Size(part) >= threshold / 2)
                {
                    return true;
                }
            }

            return false;
        }

        Kind KindOf(int type) => kinds[type] = kinds[type] == Kind.Unknown ? KindOfType(graph.Types[type]) : kinds[type];

        if (large.Count == 0)
        {
            return [];
        }

        using var search = new Search(context, threshold, reported, cancellationToken);
        return search.Report(large.OrderByDescending(static l => l.Bytes));
    }

    private static Kind KindOfType(ClrType type) =>
        type.IsArray || type.DisplayName is not { } name ? Kind.Other
        : UnusedRoom.IsKnown(name) ? Kind.Collection
        : name.StartsWith("System.Threading.AsyncLocalValueMap+", StringComparison.Ordinal) ? Kind.Values
        : type.IsException ? Kind.Exception
        : ParentOf(type) is not null ? Kind.Part
        : Kind.Other;

    // The field of a part of a document that leads to the part around it: the parent of an XElement, an XmlNode, a
    // JsonNode or a syntax node. Null when the type has none, and for a type of the program, which means to keep it.
    // The name is compared first: for the type of a generic field ClrMD searches all types of the program by name, which
    // took minutes in a large web application.
    private static ClrInstanceField? ParentOf(ClrType type) =>
        ClrTasks.IsProgramMethod($"{type.DisplayName}.") ? null
        : type.Fields.FirstOrDefault(static f => f is { IsObjectReference: true, Name: { } name } && HeapGraph.FieldName(name).Contains("parent", StringComparison.OrdinalIgnoreCase) &&
            f is { Type: { } declared, ContainingType.DisplayName: { } owner } && ClrMapping.IsOrDerivesFrom(declared, owner));

    private sealed class Search(RuleContext context, long threshold, IReadOnlySet<string> reported, CancellationToken cancellationToken) : IDisposable
    {
        private const string ContextType = "System.Threading.ExecutionContext";

        private readonly HeapGraph _heap = context.Heap;
        private readonly HeapDominators _dominators = context.Dominators;
        private readonly ReferenceGraph _graph = context.Dominators.Graph;
        private readonly HashSet<string> _named = new(StringComparer.Ordinal);
        private HeapHolders? _holders;

        private HeapHolders Holders => _holders ??= new HeapHolders(_heap, _dominators, cancellationToken);

        public List<(int Node, Finding Finding)> Report(IEnumerable<(int Node, Kind Kind, long Bytes)> large)
        {
            List<(int Node, Finding Finding)> findings = [];
            foreach ((int node, Kind kind, long bytes) in large)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (findings.Count == MaxFindings)
                {
                    break;
                }

                ClrObject holder = _heap.GetObject(_graph.Address(node));
                Finding? finding = kind switch
                {
                    Kind.Collection => OfRoom(holder),
                    Kind.Values => OfContext(node, holder),
                    Kind.Exception => OfError(node, holder, bytes),
                    _ => OfPart(node, holder, bytes),
                };
                if (finding is not null)
                {
                    findings.Add((node, finding));
                }
            }

            return findings;
        }

        public void Dispose() => _holders?.Dispose();

        private Finding? OfRoom(ClrObject collection)
        {
            if (UnusedRoom.Of(collection) is not { } room || room.Items * MaxUse > room.Capacity || room.Bytes < threshold || Holders.KeptPlace(collection.Address) is not var (chain, place))
            {
                return null;
            }

            string typeName = collection.Type!.DisplayName!;
            string name = ProgramPlace.NameOf(typeName, place, chain.Root);
            string pathId = PathTo(chain, $"the {ShortName(typeName)}");
            string roomId = context.AddEvidence(new CounterEvidence { Title = $"Items that the arrays of {name} have room for", Name = "collection-capacity", Value = room.Capacity, Unit = CounterUnit.Count });
            string itemsId = context.AddEvidence(new CounterEvidence { Title = $"Items in {name}", Name = "collection-items", Value = room.Items, Unit = CounterUnit.Count });
            string bytesId = context.AddEvidence(new CounterEvidence
            {
                Title = $"{Bytes(room.Bytes)} in the arrays that {name} keeps for its items",
                ExactTitle = $"{ExactBytes(room.Bytes)} in the arrays that {name} keeps for its items",
                Name = "array-bytes",
                Value = room.Bytes,
                Unit = CounterUnit.Bytes,
            });
            return Create(
                room.Bytes,
                Room,
                [
                    new MessageArgument { Text = name, EvidenceId = pathId },
                    new MessageArgument { Text = Count(room.Capacity), EvidenceId = roomId },
                    new MessageArgument { Text = Count(room.Items), EvidenceId = itemsId },
                    new MessageArgument { Text = Bytes(room.Bytes), ExactText = ExactBytes(room.Bytes), EvidenceId = bytesId },
                ],
                [.. place is null ? FieldSubjects(null, chain.Root) : [place.Subject], .. ProgramPlace.TypeIn(typeName, place)],
                [pathId, roomId, itemsId, bytesId],
                "One dump cannot show whether the program fills it again soon, which then saves it from growing step by step.");
        }

        private Finding? OfContext(int node, ClrObject values)
        {
            // What runs now has its context on its thread, and carries the value because it still works with it.
            if (Largest(node) is not { } value || Holders.ChainTo(values.Address) is not { } chain || chain.Path is not [.., var carrier, var between, _] ||
                _heap.GetObject(between).Type?.DisplayName != ContextType || _heap.GetObject(carrier) is not { Type.DisplayName: { } carrierType and not "System.Threading.Thread" } || chain.Root.Kind == RootKind.Stack)
            {
                return null;
            }

            string? method = ClrTasks.AsyncMethod(carrierType) ?? (ClrTasks.IsRuntimeAsyncContinuation(_heap.GetObject(carrier).Type!) ? context.RuntimeAsync.Method(_heap.GetObject(carrier)).Name : null);
            string name = method ?? carrierType;
            string valueType = _graph.Type(value.Node)!.DisplayName!;
            if (reported.Contains(valueType))
            {
                return null;
            }

            ProgramPlace? place = ProgramPlace.On(_heap, chain) is { } on && on.Subject.Id != name && IsNew(on.Subject) ? on : null;
            string pathId = PathTo(chain, "the values of the execution context");
            string bytesId = context.AddEvidence(RetainedBytes(value.Bytes, $"the {ShortName(valueType)}"));
            return Create(
                value.Bytes,
                Context,
                [
                    new MessageArgument { Text = name, EvidenceId = pathId },
                    new MessageArgument { Text = valueType, EvidenceId = bytesId },
                    new MessageArgument { Text = Bytes(value.Bytes), ExactText = ExactBytes(value.Bytes), EvidenceId = bytesId },
                ],
                [
                    method is null ? Subject.Type(carrierType) : Subject.Method(method),
                    Subject.Type(valueType),
                    .. place is null ? [] : new[] { place.Subject },
                ],
                [pathId, bytesId],
                "One dump cannot show whether the work still belongs to the operation that started it.");
        }

        private Finding? OfError(int node, ClrObject error, long bytes)
        {
            if (Holders.KeptPlace(error.Address) is not (var chain, { Subject.Kind: SubjectKind.Field } place) || !IsNew(place.Subject))
            {
                return null;
            }

            string typeName = error.Type!.DisplayName!;
            string? dominant = LargeRetentionRule.DominantType(_dominators, [node])?.DisplayName;
            string pathId = PathTo(chain, "the exception");
            string bytesId = context.AddEvidence(RetainedBytes(bytes, "the exception", exact: true));
            return Create(
                bytes,
                Error,
                [
                    new MessageArgument { Text = place.Name, EvidenceId = pathId },
                    new MessageArgument { Text = typeName, EvidenceId = pathId },
                    new MessageArgument { Text = Bytes(bytes), ExactText = ExactBytes(bytes), EvidenceId = bytesId },
                    new MessageArgument { Text = dominant ?? HeapGraph.UnknownType, EvidenceId = bytesId },
                ],
                [place.Subject, .. new[] { typeName, dominant }.OfType<string>().Distinct().Select(Subject.Type)],
                [pathId, bytesId],
                "The program may show more of the exception than its text.");
        }

        private Finding? OfPart(int node, ClrObject part, long bytes)
        {
            if (reported.Contains(part.Type!.DisplayName!) || Around(node, part) * 100 < bytes * AroundPercent || !IsInParent(part) || Holders.KeptPlace(part.Address) is not (var chain, { } place) ||
                IsInDocument(chain) || !IsNew(place.Subject))
            {
                return null;
            }

            string typeName = part.Type!.DisplayName!;
            string pathId = PathTo(chain, $"the {ShortName(typeName)}");
            string bytesId = context.AddEvidence(RetainedBytes(bytes, $"the {ShortName(typeName)} and the parts around it", exact: true));
            return Create(
                bytes,
                Part,
                [
                    new MessageArgument { Text = place.Name, EvidenceId = pathId },
                    new MessageArgument { Text = typeName, EvidenceId = pathId },
                    new MessageArgument { Text = Bytes(bytes), ExactText = ExactBytes(bytes), EvidenceId = bytesId },
                ],
                [place.Subject, Subject.Type(typeName)],
                [pathId, bytesId],
                "One dump cannot show whether the program goes on to the rest of the document from there.");
        }

        // A document leads back to its parts. An object made for each step, such as a scope, only knows the one before it.
        private bool IsInParent(ClrObject part) =>
            ParentOf(part.Type!)!.ReadObject(part.Address, interior: false) is { IsValid: true } parent && _heap.FindPath(parent.Address, part.Address) is not null;

        // The place holds another part, which leads to this one: what holds this one as well, such as a slot of a stack that
        // its method is done with, is what makes the parts after it look like its own.
        private bool IsInDocument(RootChain chain) =>
            chain.Path.SkipLast(1).Select(a => _heap.GetObject(a).Type).OfType<ClrType>().DistinctBy(static t => t.MethodTable).Any(static t => KindOfType(t) == Kind.Part);

        // The bytes of the parts that only this one keeps alive and that are not in it: its parent, the parts next to it.
        private long Around(int node, ClrObject part) =>
            _dominators.Index.DominatedSuccessors(node)
                .Where(n => _graph.Type(n) is { } type && ParentOf(type) is { } parent && parent.ReadObject(_graph.Address(n), interior: false).Address != part.Address)
                .Sum(_dominators.Retained);

        // A field that an earlier finding names, or one of these, is not named again.
        private bool IsNew(Subject place) => !reported.Contains(place.Id) && _named.Add(place.Id);

        private (int Node, long Bytes)? Largest(int node)
        {
            (int Node, long Bytes)? largest = null;
            foreach (int child in _dominators.Index.DominatedSuccessors(node))
            {
                if (_dominators.Retained(child) is var bytes && bytes >= threshold && bytes > (largest?.Bytes ?? 0) && _graph.Type(child)?.DisplayName is not null)
                {
                    largest = (child, bytes);
                }
            }

            return largest;
        }

        private string PathTo(RootChain chain, string what) => context.AddEvidence(_heap.DescribePath(chain.Root, chain.Path, $"How {chain.Root.Name} reaches {what}"));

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
