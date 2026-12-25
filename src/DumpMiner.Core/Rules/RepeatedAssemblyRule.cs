// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Diagnostics;
using System.Globalization;
using System.Text;
using DumpMiner.Analysis;
using DumpMiner.Code;
using Microsoft.Diagnostics.Runtime;
using static DumpMiner.Rules.HeapFindings;

namespace DumpMiner.Rules;

/// <summary>DM0201: the process loaded or generated the same assembly many times, and uses few of the copies.</summary>
internal sealed class RepeatedAssemblyRule : IRule
{
    // An app has a serializer or a plugin per type or customer, each of which something uses. A hundred that nothing uses
    // come from a call that loads another one each time.
    internal const int MinUnused = 100;

    // This many copies, or this many bytes of them, are a problem whatever else the process holds: a generated serializer
    // takes about 80 KiB outside the managed heap.
    internal const int ManyUnused = 1_000;
    internal const long LargeImages = 128L << 20;

    private const int MaxFindings = 5;

    private const int MaxNamed = 5;

    private const string GeneratedSerializers = "Microsoft.Xml.Serialization.GeneratedAssembly.";
    private const string GeneratedWriter = GeneratedSerializers + "XmlSerializationWriter";

    private const string Never = "but the runtime never unloads them.";
    private const string Held = "but something still holds what they were loaded in, so the runtime does not unload them.";
    private const string AnotherOne = " The code in {3} loads another one each time.";

    private static readonly CompositeFormat Copies = CompositeFormat.Parse($"{{0}} loaded assemblies define the same types, such as {{1}}, and nothing uses {{2}} of them, {Never}");
    private static readonly CompositeFormat CopiesByCall = CompositeFormat.Parse(Copies.Format + AnotherOne);
    private static readonly CompositeFormat HeldCopies = CompositeFormat.Parse($"{{0}} loaded assemblies define the same types, such as {{1}}, and nothing uses {{2}} of them, {Held}");
    private static readonly CompositeFormat HeldCopiesByCall = CompositeFormat.Parse(HeldCopies.Format + AnotherOne);
    private static readonly CompositeFormat Namesakes = CompositeFormat.Parse($"{{0}} loaded assemblies have the same name, {{1}}, and the same size, and nothing uses {{2}} of them, {Never}");
    private static readonly CompositeFormat NamesakesByCall = CompositeFormat.Parse(Namesakes.Format + AnotherOne);
    private static readonly CompositeFormat HeldNamesakes = CompositeFormat.Parse($"{{0}} loaded assemblies have the same name, {{1}}, and the same size, and nothing uses {{2}} of them, {Held}");
    private static readonly CompositeFormat HeldNamesakesByCall = CompositeFormat.Parse(HeldNamesakes.Format + AnotherOne);
    private static readonly CompositeFormat Serializers = CompositeFormat.Parse($"XmlSerializer generated {{0}} assemblies for the type {{1}}, and nothing uses {{2}} of them, {Never}");
    private static readonly CompositeFormat SerializersByCall = CompositeFormat.Parse(Serializers.Format + " A call of {3} in {4} generates another one each time.");

    public RuleDescriptor Descriptor { get; } = new()
    {
        Id = "DM0201",
        Title = "Same assembly loaded again and again",
        Problem = "repeated-assembly",
        Cost = RuleCost.Heap,
        HeapAccess = HeapAccess.Objects,
        Description =
            "Reports an assembly that the process loaded or generated at least 100 times and no longer uses: no live object "
            + "has a type of the copy, no live delegate calls a method of it, and no thread runs one. Copies come from the "
            + "same file, or, when they were loaded from bytes or generated, define types with the same names, or have the same "
            + "name and size where the dump lacks what names their types. The runtime unloads an assembly only with a collectible AssemblyLoadContext that nothing holds any more, so every other "
            + "copy keeps its memory, most of it outside the managed heap, until the process ends. The usual sources are an "
            + "XmlSerializer made with a constructor that takes more than a type and a namespace, Assembly.Load of bytes, "
            + "and an AssemblyLoadContext per call. The finding names the methods of the program that make such a call. "
            + "Severity is high from 1,000 unused copies or 128 MiB of their images.",
        MessageFormat = Copies,
        OtherMessageFormats = [CopiesByCall, HeldCopies, HeldCopiesByCall, Namesakes, NamesakesByCall, HeldNamesakes, HeldNamesakesByCall, Serializers, SerializersByCall],
    };

    public RuleResult Evaluate(RuleContext context, CancellationToken cancellationToken)
    {
        if (context.HeapShortfall(HeapAccess.Objects) is { } shortfall)
        {
            return shortfall;
        }

        if (context.Session is not { } session)
        {
            throw new UnreachableException("A dump with a heap to read has a session.");
        }

        ClrRuntime runtime = context.Runtime;
        List<AssemblyCopies> repeated = AssemblyCopies.Find(session, runtime, MinUnused, cancellationToken);
        if (repeated.Count == 0)
        {
            return new RuledOut($"The process did not load or generate any assembly {Count(MinUnused)} times.");
        }

        HeapGraph heap = context.Heap;
        HashSet<ulong> used = AssemblyCopies.InUse(repeated, runtime, session.Dac, heap, cancellationToken);
        List<Unused> unused = [];
        foreach (AssemblyCopies copies in repeated)
        {
            cancellationToken.ThrowIfCancellationRequested();
            List<ClrModule> forever = [];
            List<ClrModule> held = [];
            foreach (ClrModule module in copies.Modules.Where(m => !used.Contains(m.Address)))
            {
                (bool kept, bool collectible) = AssemblyCopies.Kept(module, runtime, heap);
                if (kept)
                {
                    (collectible ? held : forever).Add(module);
                }
            }

            if (forever.Count + held.Count >= MinUnused)
            {
                unused.Add(new Unused(copies, held.Count > forever.Count ? [.. held, .. forever] : [.. forever, .. held], IsHeld: held.Count > forever.Count));
            }
        }

        if (unused.Count == 0)
        {
            AssemblyCopies most = repeated[0];
            return new RuledOut(
                $"The process has {Count(most.Modules.Count)} assemblies that {(most.Types.Count > 0 ? $"define the same types, such as {FirstType(most)}" : $"have the same name, {most.Name}, and the same size")}, but of no assembly are "
                + $"there {Count(MinUnused)} copies that nothing uses and that the next garbage collections cannot unload.");
        }

        var code = new CodeReader(session, runtime);
        List<Finding> findings = [];
        List<CausalLink> links = [];
        foreach (Unused each in unused.OrderByDescending(static u => u.Modules.Count).Take(MaxFindings))
        {
            Finding finding = Report(context, code, each, cancellationToken);
            findings.Add(finding);

            // The runtime keeps the metadata of a generated assembly in native memory.
            if (each.Copies.Modules[0].IsDynamic)
            {
                links.AddRange(context.PriorFindings
                    .Where(static f => f.Problem == "native-memory")
                    .Select(f => new CausalLink { From = finding.Id, To = f.Id, Relation = CausalRelation.ContributesTo }));
            }
        }

        return new Detected(findings) { Links = links };
    }

    private static Finding Report(RuleContext context, CodeReader code, Unused unused, CancellationToken cancellationToken)
    {
        AssemblyCopies copies = unused.Copies;
        bool generated = copies.Modules[0].IsDynamic;
        string? writer = copies.Types.FirstOrDefault(static t => t.StartsWith(GeneratedWriter, StringComparison.Ordinal));
        string? serialized = writer is null ? null : TypeNamed(context.Runtime, code, writer[GeneratedWriter.Length..]);
        string origin = copies.Path is not null ? $"loaded from one file, {ClrMapping.FileName(copies.Path)}"
            : generated ? "that code generated"
            : copies.Builds == 1 ? "loaded from the bytes of one build" : "loaded from bytes";
        bool typed = copies.Types.Count > 0;
        string alike = typed
            ? $"which define the same {(copies.Types.Count == 1 ? "type" : $"{Count(copies.Types.Count)} types")}: {string.Join(", ", copies.Types.Where(IsNamedInSource).Take(MaxNamed))}{(copies.Types.Count > MaxNamed ? ", ..." : "")}"
            : $"which have the same name, {copies.Name}, and the same size; the dump lacks what names their types, and a full dump has it";
        string countId = context.AddEvidence(new CounterEvidence
        {
            Title = $"The process has {Count(copies.Modules.Count)} assemblies {origin}, {alike}",
            Name = "assembly-copies",
            Value = copies.Modules.Count,
            Unit = CounterUnit.Count,
        });
        string unusedId = context.AddEvidence(new CounterEvidence
        {
            Title = $"No live object has a type of {Count(unused.Modules.Count)} of them, no live delegate calls a method of theirs, and no thread runs one",
            Name = "unused-assembly-copies",
            Value = unused.Modules.Count,
            Unit = CounterUnit.Count,
        });
        List<string> evidenceIds = [countId, unusedId];

        // The images of files are mapped, and the copies can share them.
        long images = generated || copies.Path is not null ? 0 : unused.Modules.Sum(static m => (long)m.Size);
        if (images > 0)
        {
            evidenceIds.Add(context.AddEvidence(new CounterEvidence
            {
                Title = $"The images of those {Count(unused.Modules.Count)} take {Bytes(images)}",
                ExactTitle = $"The images of those {Count(unused.Modules.Count)} take {ExactBytes(images)}",
                Name = "unused-assembly-bytes",
                Value = images,
                Unit = CounterUnit.Bytes,
            }));
        }

        List<Subject> holders = [];
        if (unused.IsHeld)
        {
            using var held = new HeapHolders(context.Heap, context.Dominators, cancellationToken);
            if (held.PathTo(AssemblyCopies.LoaderAllocatorOf(unused.Modules[0], context.Runtime), through: 0, "What keeps the runtime from unloading one of them") is { } path)
            {
                evidenceIds.Add(context.AddEvidence(path));
                holders.AddRange(path.Root.Kind is RootKind.StaticField or RootKind.ThreadStatic ? [Subject.Field(path.Root.Name)] : []);
            }
        }

        List<AssemblyLoadCall> calls = AssemblyLoadCall.Find(
            code,
            context.Runtime,
            writer is not null ? AssemblyLoadKind.Serializer : copies.Path is not null ? AssemblyLoadKind.Context : generated ? AssemblyLoadKind.Builder : AssemblyLoadKind.Bytes,
            serialized,
            cancellationToken);
        string what = serialized ?? (typed ? FirstType(copies) : copies.Name);

        // What uses a generated serializer has an object of its types, and one build loaded again and again is one assembly
        // whatever uses it. Of others, code can use a copy through reflection alone, which leaves nothing on the heap.
        bool certain = writer is not null || copies.Builds == 1;
        List<MessageArgument> arguments =
        [
            new MessageArgument { Text = Count(copies.Modules.Count), EvidenceId = countId },
            new MessageArgument { Text = what, EvidenceId = countId },
            new MessageArgument { Text = unused.Modules.Count == copies.Modules.Count ? "any" : Count(unused.Modules.Count), EvidenceId = unusedId },
        ];
        if (calls.Count > 0)
        {
            AssemblyLoadCall first = calls[0];
            string[] named = [.. calls.Take(MaxNamed).Select(static c => $"{c.Method} ({c.Module}) calls {c.Call}")];
            string callsId = context.AddEvidence(new CounterEvidence
            {
                Title = $"Code that {(writer is null ? "loads" : "generates")} such an assembly at each call: {string.Join("; ", named)}{(calls.Count > MaxNamed ? $"; and {Count(calls.Count - MaxNamed)} more" : "")}",
                Name = "assembly-load-calls",
                Value = calls.Count,
                Unit = CounterUnit.Count,
            });
            evidenceIds.Add(callsId);
            if (serialized is not null)
            {
                arguments.Add(new MessageArgument { Text = first.Call, EvidenceId = callsId });
            }

            arguments.Add(new MessageArgument { Text = calls.Count == 1 ? first.Method : RuleSupport.Count(calls.Count, "method", "methods"), EvidenceId = callsId });
        }

        return context.CreateFinding(
            FindingRole.Cause,
            unused.Modules.Count >= ManyUnused || images >= LargeImages ? Severity.High : Severity.Medium,
            certain ? Confidence.High : Confidence.Medium,
            arguments: arguments,
            subjects: [.. calls.Take(MaxNamed).Select(static c => Subject.Method(c.Method)).Distinct(), .. holders, typed ? Subject.Type(what) : Subject.Module(what)],
            evidenceIds: evidenceIds,
            messageFormat: (serialized is not null, unused.IsHeld, calls.Count > 0) switch
            {
                (true, _, true) => SerializersByCall,
                (true, _, false) => Serializers,
                (_, true, true) => typed ? HeldCopiesByCall : HeldNamesakesByCall,
                (_, true, false) => typed ? HeldCopies : HeldNamesakes,
                (_, _, true) => typed ? CopiesByCall : NamesakesByCall,
                _ => typed ? Copies : Namesakes,
            },
            doubt: certain ? null : "A program that loaded them once, as it started, and calls their static methods only through reflection would look the same.");
    }

    // What names the copies in a sentence: the first type that has a name in the source.
    private static string FirstType(AssemblyCopies copies) => copies.Types.FirstOrDefault(IsNamedInSource) ?? (copies.Types is [var first, ..] ? first : HeapGraph.UnknownType);

    private static bool IsNamedInSource(string type) =>
        !type.Contains('<', StringComparison.Ordinal) && !type.StartsWith("System.", StringComparison.Ordinal) && !type.StartsWith("Microsoft.CodeAnalysis.", StringComparison.Ordinal);

    // The type of the program that a generated serializer is for: the serializer has only its simple name.
    private static string? TypeNamed(ClrRuntime runtime, CodeReader code, string simpleName)
    {
        string? found = null;
        foreach (ClrModule module in runtime.EnumerateModules().Where(static m => !m.IsDynamic && MemberScan.IsProgram(m)).DistinctBy(static m => m.Address))
        {
            if (code.Reader(module) is not { } reader)
            {
                continue;
            }

            foreach (var handle in reader.TypeDefinitions)
            {
                if (reader.StringComparer.Equals(reader.GetTypeDefinition(handle).Name, simpleName) && CodeTarget.FullName(reader, handle) is var name && name != found)
                {
                    if (found is not null)
                    {
                        return null;
                    }

                    found = name;
                }
            }
        }

        return found;
    }

    /// <summary>The copies of an assembly that nothing uses and the runtime keeps.</summary>
    private sealed record Unused(AssemblyCopies Copies, IReadOnlyList<ClrModule> Modules, bool IsHeld);
}
