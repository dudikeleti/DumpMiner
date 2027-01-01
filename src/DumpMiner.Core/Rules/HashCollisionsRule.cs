// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Globalization;
using System.Reflection;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using System.Text;
using DumpMiner.Analysis;
using DumpMiner.Dumps;
using Microsoft.Diagnostics.Runtime;
using static DumpMiner.Rules.HeapFindings;

namespace DumpMiner.Rules;

/// <summary>DM0109: a dictionary or a set whose keys share a few hash codes, so that each look-up compares many keys.</summary>
internal sealed class HashCollisionsRule : IRule
{
    /// <summary>A smaller table is quick to search whatever its keys do.</summary>
    internal const int MinKeys = 1_000;

    /// <summary>How many keys must share a hash code on average. Hash codes that spread well are shared by one or two.</summary>
    internal const int MinSharing = 100;

    private const string HashMethod = nameof(GetHashCode);
    private const string InheritedByStructs = $"System.ValueType.{HashMethod}";

    private static readonly CompositeFormat WhileUsed =
        CompositeFormat.Parse("The {0} keys of type {1} in {2} have only {3}, so a look-up may compare a key with about {4} others, and thread {5} is in the middle of one in {6}.");

    public RuleDescriptor Descriptor { get; } = new()
    {
        Id = "DM0109",
        Title = "Keys that share hash codes",
        Problem = "hash-collisions",
        Cost = RuleCost.Heap,
        HeapAccess = HeapAccess.Objects,
        Description =
            $"Reports a live Dictionary, HashSet or ConcurrentDictionary of {Count(MinKeys)} or more keys in which a key shares its "
            + $"hash code with {MinSharing} or more others on average, as the hash codes that the table keeps show. A look-up "
            + "compares the key with one after the other, so the time to fill the table grows with the square of its size. The "
            + "usual source is a struct without a GetHashCode of its own that holds a reference: the one it inherits uses only "
            + "the first field that is not null. The finding names the type or the comparer that makes the hash codes, the field that holds the "
            + "table, and a thread that works with it. Severity is high when a thread does. One finding per type of key, at "
            + $"most {MaxFindings} findings: first those that a thread works with, then by the comparisons it takes to fill the table.",
        MessageFormat = CompositeFormat.Parse("The {0} keys of type {1} in {2} have only {3}, so a look-up may compare a key with about {4} others."),
        OtherMessageFormats = [WhileUsed],
    };

    public RuleResult Evaluate(RuleContext context, CancellationToken cancellationToken)
    {
        if (context.HeapShortfall(HeapAccess.Objects) is { } shortfall)
        {
            return shortfall;
        }

        HeapGraph heap = context.Heap;
        var collections = new CollectionReader(context.Runtime.Heap);
        List<Table> colliding = [];
        int large = 0;
        bool lacksKeys = false;
        foreach (Table table in Tables(context, heap, collections))
        {
            cancellationToken.ThrowIfCancellationRequested();
            large++;
            HashSpread? read = HashSpread.Read(table.Object, cancellationToken);
            lacksKeys |= read is { LacksKeys: true };
            if (read is { Sharing: > MinSharing } spread)
            {
                colliding.Add(table with { Spread = spread });
            }
        }

        if (colliding.Count == 0)
        {
            string none = large == 0
                ? $"No live dictionary or set has {Count(MinKeys)} or more keys."
                : $"In none of the {Count(large)} live {(large == 1 ? "dictionary or set" : "dictionaries and sets")} with {Count(MinKeys)} or more keys does a key share its hash code with {MinSharing} others.";
            return lacksKeys
                ? new Inconclusive(OutcomeReason.DumpDamaged, $"{none} This does not rule the problem out, because the dump is damaged: some of the keys read as zeros.")
                : new RuledOut(none);
        }

        // A table that a thread works with tells more than a larger one at rest.
        Dictionary<ulong, LookUp> calls = CallsByObject(context, cancellationToken);
        List<Finding> findings = [];
        List<CausalLink> links = [];
        foreach (IGrouping<string, Table> group in colliding
            .Select(t => t with { LookUp = LookUpIn(t.Object, calls) })
            .OrderByDescending(static t => t.LookUp is not null)
            .ThenByDescending(static t => t.Keys * t.Spread.Sharing)
            .GroupBy(static t => KeyType(t.Object), StringComparer.Ordinal)
            .Take(MaxFindings))
        {
            Finding finding = Report(context, heap, group.Key, [.. group], cancellationToken);
            findings.Add(finding);

            // The look-ups are what the processor does, and what a writer of a concurrent dictionary does while it holds a lock.
            links.AddRange(context.PriorFindings
                .Where(f => f.Problem is "high-cpu" or "lock-contention" && f.Subjects.Any(s => s.Kind is SubjectKind.Method or SubjectKind.Thread && finding.Subjects.Contains(s)))
                .Select(f => new CausalLink { From = finding.Id, To = f.Id, Relation = CausalRelation.Causes }));
        }

        return new Detected(findings) { Links = links };
    }

    /// <summary>The live tables with enough keys.</summary>
    private static IEnumerable<Table> Tables(RuleContext context, HeapGraph heap, CollectionReader collections)
    {
        foreach (HeapCollection collection in heap.Collections)
        {
            if (collection is { Layout.Kind: CollectionKind.Dictionary or CollectionKind.HashSet, History.Count: >= MinKeys })
            {
                yield return new Table(context.Runtime.Heap.GetObject(collection.Address), collection.History.Count, collection.Root, collection.Referrer);
            }
        }

        foreach (ClrObject table in context.Instances.Of(InstanceKind.ConcurrentDictionary))
        {
            if (heap.IsLive(table.Address) && collections.Read(table.Address, table.Type!, ComputedValue.Count) is { Form: ValueForm.Integer } count && (long)count.Bits >= MinKeys)
            {
                yield return new Table(table, (long)count.Bits, Root: null, Referrer: 0);
            }
        }
    }

    private static Finding Report(RuleContext context, HeapGraph heap, string keyType, IReadOnlyList<Table> tables, CancellationToken cancellationToken)
    {
        Table table = tables[0];
        LookUp? lookUp = table.LookUp;
        (string? field, ObjectPathEvidence? path) = Holder(context, heap, table, cancellationToken);
        string kind = Kind(table.Object);
        string where = field ?? $"a {kind}";
        string? hashedBy = HashedBy(context.Session, table.Object);
        string tablesId = context.AddEvidence(new CounterEvidence
        {
            Title = $"Live tables whose keys of type {keyType} share hash codes",
            Name = "tables-with-colliding-keys",
            Value = tables.Count,
            Unit = CounterUnit.Count,
            Objects = FirstObjects(context.Runtime.Heap, tables.Select(static t => t.Object.Address)),
        });
        string keysId = context.AddEvidence(new CounterEvidence
        {
            Title = $"Keys of type {keyType} in the {kind}",
            Name = "table-keys",
            Value = table.Keys,
            Unit = CounterUnit.Count,
        });
        string codesId = context.AddEvidence(new CounterEvidence
        {
            Title = $"Different hash codes that the {kind} keeps for {(table.Spread.Keys < table.Keys ? $"the first {Count(table.Spread.Keys)} of " : "")}its keys{MadeBy(hashedBy, keyType)}",
            Name = "distinct-hash-codes",
            Value = table.Spread.HashCodes,
            Unit = CounterUnit.Count,
        });
        long others = (long)table.Spread.Sharing - 1;
        string sharingId = context.AddEvidence(new CounterEvidence
        {
            Title = "Other keys with the same hash code, on average over the keys",
            Name = "keys-with-the-same-hash-code",
            Value = others,
            Unit = CounterUnit.Count,
        });
        string? pathId = path is null ? null : context.AddEvidence(path);
        string? stackId = lookUp is null ? null : context.AddStackOf(lookUp.Thread);

        List<MessageArgument> arguments =
        [
            new() { Text = Count(table.Keys), EvidenceId = keysId },
            new() { Text = keyType, EvidenceId = keysId },
            new() { Text = where, EvidenceId = pathId ?? keysId },
            new() { Text = table.Spread.HashCodes == 1 ? "1 hash code" : $"{Count(table.Spread.HashCodes)} different hash codes", EvidenceId = codesId },
            new() { Text = Count(others), EvidenceId = sharingId },
        ];
        if (lookUp is not null)
        {
            arguments.Add(new() { Text = RuleSupport.Id(lookUp.Thread), EvidenceId = stackId! });
            arguments.Add(new() { Text = lookUp.Method, EvidenceId = stackId! });
        }

        List<Subject> subjects = [Subject.Type(keyType)];
        if (hashedBy is not null && ClrTasks.IsProgramMethod(hashedBy))
        {
            subjects.Add(Subject.Method(hashedBy));
        }

        if (field is not null)
        {
            subjects.Add(Subject.Field(field));
        }

        if (lookUp is not null)
        {
            subjects.Add(Subject.Method(lookUp.Method));
            subjects.Add(Subject.Thread(lookUp.Thread.ManagedThreadId));
        }

        return context.CreateFinding(
            FindingRole.Cause,
            lookUp is null ? Severity.Medium : Severity.High,
            Confidence.High,
            arguments,
            subjects,
            evidenceIds: [.. new[] { tablesId, keysId, codesId, sharingId, pathId, stackId }.OfType<string>()],
            messageFormat: lookUp is null ? null : WhileUsed);
    }

    private static string MadeBy(string? method, string keyType) => method switch
    {
        null => "",
        InheritedByStructs => $". {ShortName(keyType)} has no {HashMethod} of its own: the one that it inherits uses only its first field that is not null",
        _ => $", which {method} makes",
    };

    private static string Kind(ClrObject table) => table.Type!.DisplayName!.StartsWith(HashSpread.ConcurrentDictionary, StringComparison.Ordinal) ? "ConcurrentDictionary"
        : ClrCollections.Layout(table.Type!)?.Kind == CollectionKind.HashSet ? "HashSet"
        : "Dictionary";

    // The field that holds the table, and the way to it from a root, when one leads there: a table that only a thread's
    // stack holds has neither.
    private static (string? Field, ObjectPathEvidence? Path) Holder(RuleContext context, HeapGraph heap, Table table, CancellationToken cancellationToken)
    {
        const string title = "What holds the table";
        if (table.Root is { } root)
        {
            return root.Kind == RootKind.Stack && table.Referrer == 0
                ? (null, null)
                : (HolderField(heap, root, table.Object.Address, table.Referrer), PathFromRoot(heap, root, table.Object.Address, title));
        }

        using var holders = new HeapHolders(heap, context.Dominators, cancellationToken);
        HeapHolder? holder = holders.Of(table.Object.Address) is [var first, ..] ? first : null;
        return (holder?.Field, holders.PathTo(table.Object.Address, holder?.Referrer ?? 0, title));
    }

    /// <summary>
    /// The calls of the program that threads are in the middle of, by each object on the stack that such a call, or what it
    /// called outside the program, holds.
    /// </summary>
    private static Dictionary<ulong, LookUp> CallsByObject(RuleContext context, CancellationToken cancellationToken)
    {
        Dictionary<ulong, LookUp> calls = [];
        foreach (ThreadActivity activity in context.Stacks.Activities.Where(static a => !a.IsWaiting))
        {
            cancellationToken.ThrowIfCancellationRequested();
            ClrStackFrame[] program = [.. activity.Frames.Where(static f => f.Method is { } method && RuleSupport.IsProgramFrame(ClrMapping.MethodName(method), ClrMapping.FileName(method.Type.Module.Name)))];
            int comparison = Array.FindLastIndex(program, IsComparison);
            foreach ((ulong address, ulong stackPointer, bool reported) in program.Length == 0 ? [] : FrameReferences.Of(activity.Thread, context.Session))
            {
                // A table calls no method of the program but those that compare and hash its keys. When another runs, its
                // caller only holds the table. Where the runtime does not report what such a method holds, or what it called,
                // the table can be left there by its own code, which used the same registers and the same part of the stack.
                if (Array.FindIndex(program, f => f.StackPointer >= stackPointer) is >= 0 and var at && (at == 0 || IsComparison(program[at - 1]))
                    && (reported || at > comparison)
                    && (!calls.TryGetValue(address, out LookUp? known) || (known.InComparison && at > comparison))
                    && ObjectReader.At(context.Runtime.Heap, address) is var (_, type, _))
                {
                    calls[address] = new LookUp(activity.Thread, ClrMapping.MethodName(program[at].Method!), type.DisplayName, InComparison: at <= comparison);
                }
            }
        }

        return calls;
    }

    private static bool IsComparison(ClrStackFrame frame) => frame.Method?.Name is nameof(Equals) or HashMethod;

    // A look-up may no longer need the table itself, only the array or the node that it is at. A method that compares its keys
    // can hold the table too, and is the one that looks up only when no other is.
    private static LookUp? LookUpIn(ClrObject table, Dictionary<ulong, LookUp> calls)
    {
        string node = $"{table.Type!.DisplayName}+Node";
        return PartsOf(table).Select(part => calls.GetValueOrDefault(part.Address)).OfType<LookUp>()
            .Concat(calls.Values.Where(c => c.Type == node))
            .OrderBy(static c => c.InComparison)
            .FirstOrDefault();
    }

    private static IEnumerable<ClrObject> PartsOf(ClrObject table)
    {
        yield return table;
        if (table.TryReadObjectField("_tables", out ClrObject tables) && tables.IsValid)
        {
            yield return tables;
        }

        if ((tables.IsValid ? tables : table).TryReadObjectField(tables.IsValid ? "_buckets" : "_entries", out ClrObject array) && array.IsValid)
        {
            yield return array;
        }
    }

    /// <summary>
    /// The method that makes the hash codes, as a method subject names it: that of the table's comparer when it is the program's, or
    /// the one that the type of the keys has or inherits; null when the dump does not tell.
    /// </summary>
    private static string? HashedBy(DumpSession? session, ClrObject table)
    {
        ClrObject owner = table.TryReadObjectField("_tables", out ClrObject tables) && tables.IsValid ? tables : table;
        if (owner.TryReadObjectField("_comparer", out ClrObject comparer) && comparer is { IsValid: true, Type.DisplayName: { } name } && ClrTasks.IsProgramMethod(name))
        {
            return $"{name}.{HashMethod}";
        }

        ClrType? key = table.Type!.Heap.Runtime.EnumerateModules().Select(m => m.GetTypeByName(KeyType(table))).FirstOrDefault(static t => t is not null);
        return key is null ? null : ListedHashMethod(key) ?? (session is null ? null : DeclaredHashMethod(session, key));
    }

    /// <summary>
    /// The method that makes a type's hash codes, as the runtime's list of the type's methods has it; null when the list lacks
    /// it. The runtime finds each method there by its code, which not every dump can name: a heap dump that .NET 10 writes on
    /// Windows lacks the names of methods that ran often.
    /// </summary>
    internal static string? ListedHashMethod(ClrType type)
    {
        // The signature names the type that declares the method. A comparer has another method of this name, which takes the
        // object to hash.
        const string call = $".{HashMethod}()";
        string? signature = type.Methods.Where(static m => m.Name == HashMethod).Select(static m => m.Signature).FirstOrDefault(static s => s?.EndsWith(call, StringComparison.Ordinal) == true);
        return signature is null || signature.Contains('[', StringComparison.Ordinal) ? null : signature[..^2];
    }

    /// <summary>The same method, as the metadata of the type and of those it derives from declares it.</summary>
    internal static string? DeclaredHashMethod(DumpSession session, ClrType type)
    {
        for (ClrType? current = type; current is { IsArray: false, DisplayName: { } name, Module.IsDynamic: false }; current = current.BaseType)
        {
            if (new ModuleSources(session, current.Module).Metadata() is not var (provider, _))
            {
                return null;
            }

            try
            {
                using (provider)
                {
                    MetadataReader metadata = provider.GetMetadataReader();
                    TypeDefinition definition = metadata.GetTypeDefinition(MetadataTokens.TypeDefinitionHandle(current.MetadataToken & 0xFFFFFF));
                    if (definition.GetMethods().Select(metadata.GetMethodDefinition).Any(m => IsHashMethod(metadata, m)))
                    {
                        return name.Contains('<', StringComparison.Ordinal) ? null : $"{name}.{HashMethod}";
                    }
                }
            }
            catch (BadImageFormatException)
            {
                // The dump has damaged the metadata.
                return null;
            }
        }

        return null;
    }

    private static bool IsHashMethod(MetadataReader metadata, MethodDefinition method)
    {
        if (!method.Attributes.HasFlag(MethodAttributes.Virtual) || !metadata.StringComparer.Equals(method.Name, HashMethod))
        {
            return false;
        }

        BlobReader signature = metadata.GetBlobReader(method.Signature);
        return !signature.ReadSignatureHeader().IsGeneric && signature.ReadCompressedInteger() == 0;
    }

    /// <summary>The first type argument of the table's type.</summary>
    private static string KeyType(ClrObject table)
    {
        string name = table.Type!.DisplayName!;
        int start = name.IndexOf('<', StringComparison.Ordinal) + 1;
        int depth = 0;
        int end = start;
        for (; end < name.Length && (depth > 0 || name[end] is not (',' or '>')); end++)
        {
            depth += name[end] switch
            {
                '<' or '[' => 1,
                '>' or ']' => -1,
                _ => 0,
            };
        }

        return name[start..end];
    }

    /// <summary>A call that a thread is in the middle of, and that is a look-up when it holds a table or a part of one.</summary>
    /// <param name="Thread">The thread.</param>
    /// <param name="Method">The method of the program that makes the call.</param>
    /// <param name="Type">The type of the object that the call holds.</param>
    /// <param name="InComparison">Whether the method compares or hashes keys, or runs for one that does.</param>
    private sealed record LookUp(ClrThread Thread, string Method, string? Type, bool InComparison);

    private sealed record Table(ClrObject Object, long Keys, HeapRoot? Root, ulong Referrer)
    {
        public HashSpread Spread { get; init; }

        public LookUp? LookUp { get; init; }
    }
}
