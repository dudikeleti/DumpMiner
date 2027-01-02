// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Collections.Frozen;
using System.Globalization;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using DumpMiner.Analysis;
using DumpMiner.Dumps;
using DumpMiner.Privacy;

namespace DumpMiner.AI;

/// <summary>
/// The part of a report that is sent to a model, and what each citable item in it contains, so the model's
/// statements can be checked against exactly what it saw.
/// </summary>
/// <remarks>
/// The dump summary, the rules and exceptions are built field by field; findings, links, the verdict and the other
/// evidence kinds are serialized minus named fields. A test lists every property that is sent, so a new field in the
/// report is not sent without a deliberate change. Paths in the dump summary are always left out. Unless the user asks
/// for them, anything that looks like an absolute path in other text becomes <c>&lt;path&gt;</c>, and exception
/// messages, including those of failed rules, are withheld. An evidence kind without a projection is sent as its title.
/// A name written as a sentence is shown as a placeholder (<see cref="HiddenNames"/>).
/// </remarks>
internal sealed class GroundingContext : IGrounding
{
    /// <summary>Innermost frames sent per stack; enough to show where a thread is and what called it.</summary>
    internal const int FramesPerStack = 12;

    /// <summary>The most places of code of each kind sent: those that set a field, leave it without a value or use it.</summary>
    internal const int PlacesPerKind = 8;

    /// <summary>The most hung calls of one method sent.</summary>
    internal const int CallsPerEvidence = 5;

    /// <summary>
    /// The most hung calls sent in all: with more methods than this allows <see cref="CallsPerEvidence"/> of, each shows
    /// fewer, but at least one, because the calls of one method look alike and a small model reads each at a cost.
    /// </summary>
    internal const int CallsInAll = 25;

    /// <summary>
    /// The most characters of a report sent: more than most dumps give, 10,000 to 30,000, and what a model that runs on a
    /// computer without a large GPU still reads. Of a report that is longer, the most important findings are sent.
    /// </summary>
    internal const int MaxCharacters = 36_000;

    // The content goes to a model, not into HTML, so "<", ">" and "+" in type names stay readable and cheap.
    private static readonly JsonSerializerOptions Compact = new(AnalysisJsonContext.Default.Options)
    {
        WriteIndented = false,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    private static readonly FrozenDictionary<Type, Func<Evidence, Projection, JsonObject>> EvidenceProjections =
        new Dictionary<Type, Func<Evidence, Projection, JsonObject>>
        {
            [typeof(ThreadGroupEvidence)] = static (e, p) => p.ThreadGroup((ThreadGroupEvidence)e),
            [typeof(ExceptionEvidence)] = static (e, p) => p.Exception((ExceptionEvidence)e),
            [typeof(LockTableEvidence)] = static (e, _) => WithoutLockState(Node(e)),
            [typeof(ObjectPathEvidence)] = static (e, _) => Without(Node(e), "signature"),
            // The objects and allocations a counter lists are addresses to open, which tell a model nothing the count does not.
            [typeof(CounterEvidence)] = static (e, _) => Without(Without(Without(Node(e), "objects"), "allocations"), "exactTitle"),
            [typeof(GcStateEvidence)] = static (e, _) => Node(e),
            [typeof(CrashEvidence)] = static (e, _) => Node(e),
            [typeof(ActivityEvidence)] = static (e, _) => Node(e),
            [typeof(AsyncCallsEvidence)] = static (e, p) => FirstCalls((AsyncCallsEvidence)e, p.CallsPerEvidence),
            [typeof(FatalErrorEvidence)] = static (e, p) => p.FatalError((FatalErrorEvidence)e),
            [typeof(ILCheckEvidence)] = static (e, _) => ILCheck((ILCheckEvidence)e),
            // The query lists the objects that the numbers count, for a reader who can run it.
            [typeof(ValueComparisonEvidence)] = static (e, _) => Without(Node<Evidence>(Redaction.WithoutTexts((ValueComparisonEvidence)e, out int _)), "query"),
            [typeof(MemberUsageEvidence)] = static (e, _) => Usage((MemberUsageEvidence)e),
        }.ToFrozenDictionary();

    private readonly FrozenDictionary<string, Item> _items;

    private GroundingContext(JsonObject root, FrozenDictionary<string, Item> items, Projection projection, HiddenNames hidden)
    {
        Json = root.ToJsonString(Compact);
        Given.Collect(root);
        _items = items;
        WithheldExceptionMessages = projection.WithheldMessages;
        OmittedFrames = projection.OmittedFrames;
        Hidden = hidden;
    }

    /// <summary>The evidence kinds with an explicit projection; any other kind is sent as its title only.</summary>
    internal static IEnumerable<Type> ProjectedEvidenceTypes => EvidenceProjections.Keys;

    /// <summary>The report content sent to the model, as compact JSON.</summary>
    public string Json { get; }

    /// <summary>Exception messages that were in the report but not sent.</summary>
    public int WithheldExceptionMessages { get; private set; }

    /// <summary>Stack frames left out by <see cref="FramesPerStack"/>.</summary>
    public int OmittedFrames { get; }

    /// <summary>Findings left out of a report that is longer than <see cref="MaxCharacters"/>.</summary>
    public int OmittedFindings { get; private set; }

    /// <summary>Pieces of evidence left out of a report that is longer than <see cref="MaxCharacters"/>.</summary>
    public int OmittedEvidence { get; private set; }

    /// <summary>The names written as sentences that the content shows as placeholders.</summary>
    public HiddenNames Hidden { get; }

    /// <inheritdoc/>
    public GroundingFacts Given { get; } = new();

    /// <summary>Whether <paramref name="id"/> is a finding, evidence or rule ID that was sent.</summary>
    public bool Contains(string id) => _items.ContainsKey(id);

    /// <inheritdoc/>
    public IEnumerable<string> IdsIn(string text) => Mentions.Ids(text);

    /// <summary>
    /// What the items with <paramref name="ids"/> contain, including the evidence that a cited finding or rule
    /// refers to. IDs that were not sent add nothing.
    /// </summary>
    public GroundingFacts FactsOf(IEnumerable<string> ids)
    {
        var facts = new GroundingFacts();
        var visited = new HashSet<string>(StringComparer.Ordinal);
        var pending = new Stack<string>(ids);
        while (pending.TryPop(out string? id))
        {
            if (!visited.Add(id) || !_items.TryGetValue(id, out Item? item))
            {
                continue;
            }

            facts.Collect(item.Node);
            foreach (string reference in item.References)
            {
                pending.Push(reference);
            }
        }

        return facts;
    }

    /// <summary>Builds the content to send for <paramref name="request"/>.</summary>
    /// <exception cref="ArgumentException">The request names a finding that is not in the report.</exception>
    public static GroundingContext Build(AnalysisReport report, ExplanationRequest request)
    {
        if (request.FindingIds.FirstOrDefault(id => !report.Findings.Any(f => f.Id == id)) is { } unknown)
        {
            throw new ArgumentException($"The report has no finding {unknown}.", nameof(request));
        }

        Finding[] asked = [.. report.Findings.Where(f => request.FindingIds.Count == 0 || request.FindingIds.Contains(f.Id))];
        GroundingContext whole = Build(report, request, asked, asked.Length, int.MaxValue);
        if (whole.Json.Length <= MaxCharacters)
        {
            return whole;
        }

        asked = [.. ReportExcerpt.MostImportantFirst(asked)];
        GroundingContext sent = ReportExcerpt.Longest(asked.Length, most => Build(report, request, asked, most, ReportExcerpt.Alike), static c => c.Json.Length <= MaxCharacters);
        sent.OmittedFindings = asked.Count(f => !sent.Contains(f.Id));
        sent.OmittedEvidence = whole._items.Keys.Except(sent._items.Keys).Count(report.Evidence.ContainsKey);

        // The messages of what was left out were not sent either.
        sent.WithheldExceptionMessages = whole.WithheldExceptionMessages;
        return sent;
    }

    // The first of the findings asked for, each with the first few of its subjects and its evidence that are alike.
    private static GroundingContext Build(AnalysisReport report, ExplanationRequest request, Finding[] asked, int most, int alike)
    {
        var projection = new Projection(request.IncludeExceptionMessages);
        Finding[] findings = [.. asked.Take(most).Select(f => projection.Finding(f, report))];
        HashSet<string> askedFindings = [.. asked.Select(static f => f.Id)];
        HashSet<string> sentFindings = [.. findings.Select(static f => f.Id)];
        var items = new Dictionary<string, Item>(StringComparer.Ordinal);

        var findingNodes = new JsonArray();
        foreach (Finding finding in findings)
        {
            string[] evidence = ReportExcerpt.FirstEvidence(report, finding.EvidenceIds, alike);
            Subject[] subjects = ReportExcerpt.FirstOfEachKind(finding.Subjects, static s => s.Kind, alike);
            JsonObject node = Node(finding with { EvidenceIds = evidence, Subjects = subjects });
            node["message"] = finding.Message.Text;
            SayLeftOut(node, "evidenceLeftOut", finding.EvidenceIds.Count - evidence.Length);
            SayLeftOut(node, "subjectsLeftOut", finding.Subjects.Count - subjects.Length);
            findingNodes.Add(node);
            items[finding.Id] = new Item(node, [.. evidence, .. finding.Message.Arguments.Select(a => a.EvidenceId).OfType<string>()]);
        }

        var ruleNodes = new JsonArray();
        foreach (RuleRun run in report.Rules)
        {
            int found = run.FindingIds.Count(askedFindings.Contains);
            if (request.FindingIds.Count > 0 && found == 0 && run.FindingIds.Count > 0)
            {
                continue;
            }

            string[] findingIds = [.. run.FindingIds.Where(sentFindings.Contains)];
            string[] evidence = ReportExcerpt.FirstEvidence(report, run.EvidenceIds, alike);

            var node = new JsonObject
            {
                ["ruleId"] = run.RuleId,
                ["title"] = run.Title,
                ["problem"] = run.Problem,
                ["outcome"] = Value(run.Outcome),
                ["message"] = projection.RuleMessage(run),
                ["findingIds"] = new JsonArray([.. findingIds.Select(id => JsonValue.Create(id))]),
                ["evidenceIds"] = new JsonArray([.. evidence.Select(id => JsonValue.Create(id))]),
                ["subjects"] = Value(run.Subjects),
            };
            if (run.ReasonCode is { } reason)
            {
                node["reasonCode"] = Value(reason);
            }

            SayLeftOut(node, "findingsLeftOut", found - findingIds.Length);
            SayLeftOut(node, "evidenceLeftOut", run.EvidenceIds.Count - evidence.Length);
            ruleNodes.Add(node);
            items[run.RuleId] = new Item(node, [.. findingIds, .. evidence]);
        }

        var evidenceNodes = new JsonObject();
        string[] evidenceIds = [.. items.Values.SelectMany(i => i.References).Where(report.Evidence.ContainsKey).Distinct().Order(StringComparer.Ordinal)];
        int hungMethods = evidenceIds.Count(id => report.Evidence[id] is AsyncCallsEvidence);
        projection.CallsPerEvidence = Math.Clamp(CallsInAll / Math.Max(hungMethods, 1), 1, CallsPerEvidence);
        foreach (string id in evidenceIds)
        {
            Evidence evidence = report.Evidence[id];
            JsonObject node = EvidenceProjections.TryGetValue(evidence.GetType(), out var project)
                ? project(evidence, projection)
                : new JsonObject { ["kind"] = Node(evidence)["kind"]?.DeepClone(), ["title"] = evidence.Title };
            evidenceNodes[id] = node;
            items[id] = new Item(node, []);
        }

        var root = new JsonObject
        {
            ["dump"] = Dump(report.Dump),
            ["status"] = Value(report.Status),
            ["verdict"] = Node(projection.Verdict(report)),
            ["findings"] = findingNodes,
            ["links"] = new JsonArray([.. report.Links.Where(l => sentFindings.Contains(l.From) && sentFindings.Contains(l.To)).Select(l => (JsonNode)Node(l))]),
            ["evidence"] = evidenceNodes,
            ["rules"] = ruleNodes,
        };
        if (!request.IncludePaths)
        {
            Redaction.RemovePaths(root);
        }

        // In place, so that the items a statement cites hold what the model was shown.
        var hidden = new HiddenNames();
        hidden.HideIn(root);
        return new GroundingContext(root, items.ToFrozenDictionary(StringComparer.Ordinal), projection, hidden);
    }

    private static void SayLeftOut(JsonObject node, string property, int count)
    {
        if (count > 0)
        {
            node[property] = count;
        }
    }

    /// <summary>
    /// Hung calls with only their first few listed: the count says how many there are, and each call looks alike. Where
    /// a call waits is sent as its source file's name and line only: the PDB records the path of the machine that built
    /// the program, and the await's state and IL offset tell a model nothing the line does not.
    /// </summary>
    private static JsonObject FirstCalls(AsyncCallsEvidence calls, int most)
    {
        JsonObject node = Node<Evidence>(calls with { Calls = [.. calls.Calls.Take(most)] });
        JsonArray sent = node["calls"]!.AsArray();
        for (int i = 0; i < sent.Count; i++)
        {
            JsonObject call = sent[i]!.AsObject();
            call.Remove("waitsAt");
            if (calls.Calls[i].WaitsAt?.Source is { } source)
            {
                call["waitsAt"] = new JsonObject { ["file"] = Redaction.FileNameOf(source.File), ["line"] = source.Line };
            }
        }

        return node;
    }

    // The first places of each kind, by the method and the line of the source: where in the module they are tells a model nothing.
    private static JsonObject Usage(MemberUsageEvidence evidence)
    {
        JsonObject node = Node<Evidence>(evidence with { Usage = Redaction.WithoutFolders(Redaction.WithoutStringLiterals(evidence.Usage, out int _)) });
        JsonObject usage = node["usage"]!.AsObject();
        usage.Remove("metadataToken");
        foreach (string kind in (ReadOnlySpan<string>)["sets", "creations", "uses"])
        {
            if (usage[kind] is not JsonObject list)
            {
                continue;
            }

            list.Remove("skip");
            JsonArray places = list["items"]!.AsArray();
            list["truncated"] = list["truncated"]!.GetValue<bool>() || places.Count > PlacesPerKind;
            while (places.Count > PlacesPerKind)
            {
                places.RemoveAt(places.Count - 1);
            }

            foreach (JsonNode? place in places)
            {
                foreach (string property in (ReadOnlySpan<string>)["module", "metadataToken", "ilOffset"])
                {
                    place!.AsObject().Remove(property);
                }

                if (place!["source"] is JsonObject source)
                {
                    source.Remove("column");
                }
            }
        }

        return node;
    }

    /// <summary>A lock's state belongs to the lock report; an analysis report's lock table holds none, so it is not sent.</summary>
    // A check of a method's IL: the method by name, whose IL it is, and each problem by where it is, what the runtime does
    // with it and what it is. A problem's message already names the types and the token it is about, and the number of
    // a ReJIT version tells a model nothing.
    private static JsonObject ILCheck(ILCheckEvidence check)
    {
        JsonObject node = Without(Node<Evidence>(check), "rejitId");
        node["method"] = check.Method.Name;
        foreach (JsonNode? problem in node["problems"]!.AsArray())
        {
            foreach (string property in (ReadOnlySpan<string>)["found", "expected", "token"])
            {
                problem!.AsObject().Remove(property);
            }
        }

        return node;
    }

    private static JsonObject WithoutLockState(JsonObject node)
    {
        foreach (JsonNode? entry in node["locks"]!.AsArray())
        {
            entry!.AsObject().Remove("state");
        }

        return node;
    }

    private static JsonObject Without(JsonObject node, string property)
    {
        node.Remove(property);
        return node;
    }

    /// <summary>
    /// What the registers show of a native fault, as the sentences say it and the facts they rest on: the instruction,
    /// the address and what the memory there allows, the managed variable that holds the pointer, and the call that went
    /// to a bad address. The raw operands, the saved context's address and what each register points to are left out.
    /// </summary>
    private static JsonObject Fault(NativeFault fault) => new()
    {
        ["explanation"] = new JsonArray([.. fault.Explanation.Select(s => (JsonNode)JsonValue.Create(s))]),
        ["limits"] = new JsonArray([.. fault.Limits.Select(s => (JsonNode)JsonValue.Create(s))]),
        ["instruction"] = fault.Instruction?.Text,
        ["address"] = fault.Address is { } address
            ? new JsonObject { ["address"] = address.Address, ["kind"] = Value(address.Kind), ["protection"] = address.Protection }
            : null,
        ["registers"] = new JsonArray([.. fault.Registers.Select(r => (JsonNode)new JsonObject { ["name"] = r.Name, ["value"] = r.Value })]),
        ["pointerOrigin"] = fault.PointerOrigin is { } origin
            ? new JsonObject { ["register"] = origin.Register, ["method"] = origin.Method.Name, ["name"] = origin.Name, ["isArgument"] = origin.IsArgument }
            : null,
        ["call"] = fault.Call is { } call ? new JsonObject { ["location"] = call.Location, ["function"] = call.Function, ["text"] = call.Text } : null,
        ["guardCheckedTarget"] = fault.GuardCheckedTarget,

        // The message is added by the projection, which withholds it unless exception messages are included.
        ["cxxException"] = fault.CxxException is { } thrown
            ? new JsonObject
            {
                ["types"] = new JsonArray([.. thrown.Types.Select(t => (JsonNode)JsonValue.Create(t))]),
                ["module"] = thrown.Module,
                ["thrownAt"] = thrown.ThrownAt?.ToString(),
            }
            : null,
        ["failFast"] = fault.FailFast is { } reason ? new JsonObject { ["code"] = reason.Code, ["name"] = reason.Name } : null,
        ["heapFailure"] = fault.HeapFailure is { } failure ? new JsonObject { ["type"] = failure.Type, ["block"] = failure.Block } : null,
    };

    private static JsonObject Node<T>(T value) => JsonSerializer.SerializeToNode(value, Compact.GetTypeInfo<T>())!.AsObject();

    private static JsonNode? Value<T>(T value) => JsonSerializer.SerializeToNode(value, Compact.GetTypeInfo<T>());

    private static JsonObject Dump(DumpSummary dump) => new()
    {
        ["os"] = Value(dump.OS),
        ["architecture"] = dump.Architecture,
        ["runtimes"] = new JsonArray([.. dump.Runtimes.Select(r => (JsonNode)new JsonObject
        {
            ["kind"] = Value(r.Kind),
            ["version"] = r.Version,
            ["fileVersion"] = r.FileVersion,
            ["threads"] = r.Threads,
            ["managedHeapBytes"] = r.ManagedHeapBytes,
            ["isServerGC"] = r.IsServerGC,
            ["error"] = r.Error,
        })]),
    };

    private sealed record Item(JsonObject Node, IReadOnlyList<string> References);

    /// <summary>Projects the parts that need a decision per value, and counts what it leaves out.</summary>
    private sealed class Projection(bool includeExceptionMessages)
    {
        public int WithheldMessages { get; private set; }

        public int OmittedFrames { get; private set; }

        /// <summary>How many hung calls of each method to send.</summary>
        public int CallsPerEvidence { get; set; }

        // A failed rule's message is "<exception type>: <exception message>", and the message can quote the dump.
        public string? RuleMessage(RuleRun run)
        {
            // The message of a rule that failed because the engine crashed or ran out of memory is DumpMiner's own text.
            if (run.Outcome != RuleOutcome.Failed || run.ReasonCode is OutcomeReason.EngineCrashed or OutcomeReason.ResourceLimit || includeExceptionMessages || run.Message is not { } message)
            {
                return run.Message;
            }

            WithheldMessages++;
            return Redaction.WithoutExceptionMessage(message);
        }

        // A finding of a fatal error, and the verdict, can quote the message given to Environment.FailFast. One of an
        // exception can quote an expression, whose string literals are the program's own strings and are never sent.
        public Finding Finding(Finding finding, AnalysisReport report)
        {
            finding = Redaction.WithoutStringLiterals(finding, report.Evidence, out _);
            if (includeExceptionMessages)
            {
                return finding;
            }

            Finding kept = Redaction.WithoutProgramText(finding, report.Evidence, out int withheld);
            WithheldMessages += withheld;
            return kept;
        }

        public Verdict Verdict(AnalysisReport report)
        {
            Verdict verdict = Redaction.WithoutStringLiterals(report.Verdict, report.Findings, report.Evidence, out _);
            if (includeExceptionMessages)
            {
                return verdict;
            }

            Verdict kept = Redaction.WithoutProgramText(verdict, report.Findings, report.Evidence, out bool withheld);
            WithheldMessages += withheld ? 1 : 0;
            return kept;
        }

        // Methods are sent by name, as frames are.
        public JsonObject FatalError(FatalErrorEvidence evidence)
        {
            JsonObject node = Node<Evidence>(evidence);
            node["nativeMethod"] = evidence.NativeMethod?.Name;
            node["caller"] = evidence.Caller?.Name;
            if (evidence.Message is not null && !includeExceptionMessages)
            {
                WithheldMessages++;
                node.Remove("message");
                node["messageWithheld"] = true;
            }

            if (evidence.AbortMessage is not null && !includeExceptionMessages)
            {
                WithheldMessages++;
                node.Remove("abortMessage");
                node["abortMessageWithheld"] = true;
            }

            node["fault"] = evidence.Fault is { } fault ? Fault(fault) : null;
            if (evidence.Fault?.CxxException is { Message: { } cxxMessage } && node["fault"]?["cxxException"] is JsonObject thrown)
            {
                if (includeExceptionMessages)
                {
                    thrown["message"] = cxxMessage;
                }
                else
                {
                    WithheldMessages++;
                    thrown["messageWithheld"] = true;
                }
            }

            return node;
        }

        public JsonObject ThreadGroup(ThreadGroupEvidence evidence)
        {
            JsonObject node = Node<Evidence>(evidence);
            node.Remove("stackSignature");
            node["frames"] = Frames(evidence.Frames);
            return node;
        }

        public JsonObject Exception(ExceptionEvidence evidence)
        {
            JsonObject node = Node<Evidence>(evidence);
            node["exception"] = Exception(evidence.Exception);
            // Where the exception was caught, or cleaned up after, by name and line: the try and handler offsets tell a model nothing more.
            node.Remove("caughtBy");
            if (evidence.CaughtBy is { } caught)
            {
                node["caughtBy"] = new JsonObject
                {
                    ["method"] = caught.Method,
                    ["catchType"] = caught.CatchType,
                    ["file"] = caught.Source is { } source ? Redaction.FileNameOf(source.File) : null,
                    ["line"] = caught.Source?.Line,
                };
            }

            node.Remove("runsFinally");
            if (evidence.RunsFinally is { } run)
            {
                node["runsFinally"] = new JsonObject
                {
                    ["method"] = run.Method,
                    ["catchMethod"] = run.CatchMethod,
                    ["file"] = run.Source is { } source ? Redaction.FileNameOf(source.File) : null,
                    ["line"] = run.Source?.Line,
                };
            }

            return node;
        }

        private JsonObject Exception(ExceptionDetail exception)
        {
            var node = new JsonObject
            {
                ["address"] = exception.Address,
                ["type"] = exception.Type,
            };
            if (exception.Message is not null && !includeExceptionMessages)
            {
                WithheldMessages++;
                node["messageWithheld"] = true;
            }
            else
            {
                node["message"] = exception.Message;
            }

            node["hResult"] = string.Create(CultureInfo.InvariantCulture, $"0x{exception.HResult:x8}");
            node["frames"] = Frames(exception.Frames);
            node["frameCount"] = exception.FrameCount;
            node["frameCountIsLowerBound"] = exception.FrameCountIsLowerBound;
            if (exception.KeptStack is { } stack)
            {
                KeptStackText kept = includeExceptionMessages ? stack : Redaction.FramesOnly(stack);
                WithheldMessages += ReferenceEquals(kept, stack) ? 0 : 1;
                OmittedFrames += Math.Max(0, kept.Lines.Count - FramesPerStack);
                node["keptStack"] = new JsonObject
                {
                    ["lines"] = new JsonArray([.. Redaction.WithFileNames(kept).Lines.Take(FramesPerStack).Select(static line => JsonValue.Create(line))]),
                    ["lineCount"] = kept.LineCount,
                    ["lineCountIsLowerBound"] = kept.LineCountIsLowerBound,
                };
            }

            if (exception.FaultingValue is { } value)
            {
                JsonObject missing = Node(Redaction.WithoutStringLiterals(value));
                if (value.Source is { } source)
                {
                    missing["source"] = new JsonObject { ["file"] = Redaction.FileNameOf(source.File), ["line"] = source.Line };
                }

                node["faultingValue"] = missing;
            }

            if (exception.InnerException is { } inner)
            {
                node["innerExceptionCount"] = exception.InnerExceptionCount;
                node["innerException"] = Exception(inner);
            }

            return node;
        }

        private JsonArray Frames(IReadOnlyList<Frame> frames)
        {
            OmittedFrames += Math.Max(0, frames.Count - FramesPerStack);
            return new JsonArray([.. frames.Take(FramesPerStack).Select(f => JsonValue.Create(f switch
            {
                { Kind: FrameKind.Runtime } => $"[runtime] {f.Name}",
                { Module: { } module } => $"{f.Name} ({module})",
                _ => f.Name,
            }))]);
        }
    }
}
