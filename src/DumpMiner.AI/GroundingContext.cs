// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Collections.Frozen;
using System.Globalization;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using DumpMiner.Analysis;
using DumpMiner.Dumps;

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
/// </remarks>
internal sealed partial class GroundingContext
{
    /// <summary>Innermost frames sent per stack; enough to show where a thread is and what called it.</summary>
    internal const int FramesPerStack = 12;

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
            [typeof(LockTableEvidence)] = static (e, _) => Node(e),
            [typeof(ObjectPathEvidence)] = static (e, _) => Without(Node(e), "signature"),
            [typeof(CounterEvidence)] = static (e, _) => Node(e),
            [typeof(GcStateEvidence)] = static (e, _) => Node(e),
            [typeof(CrashEvidence)] = static (e, _) => Node(e),
        }.ToFrozenDictionary();

    private readonly FrozenDictionary<string, Item> _items;

    private GroundingContext(string json, FrozenDictionary<string, Item> items, int withheldExceptionMessages, int omittedFrames)
    {
        Json = json;
        _items = items;
        WithheldExceptionMessages = withheldExceptionMessages;
        OmittedFrames = omittedFrames;
    }

    /// <summary>The evidence kinds with an explicit projection; any other kind is sent as its title only.</summary>
    internal static IEnumerable<Type> ProjectedEvidenceTypes => EvidenceProjections.Keys;

    /// <summary>The report content sent to the model, as compact JSON.</summary>
    public string Json { get; }

    /// <summary>Exception messages that were in the report but not sent.</summary>
    public int WithheldExceptionMessages { get; }

    /// <summary>Stack frames left out by <see cref="FramesPerStack"/>.</summary>
    public int OmittedFrames { get; }

    /// <summary>Whether <paramref name="id"/> is a finding, evidence or rule ID that was sent.</summary>
    public bool Contains(string id) => _items.ContainsKey(id);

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

        var projection = new Projection(request.IncludeExceptionMessages);
        HashSet<string> focus = [.. request.FindingIds];
        Finding[] findings = focus.Count == 0 ? [.. report.Findings] : [.. report.Findings.Where(f => focus.Contains(f.Id))];
        HashSet<string> sentFindings = [.. findings.Select(f => f.Id)];
        var items = new Dictionary<string, Item>(StringComparer.Ordinal);

        var findingNodes = new JsonArray();
        foreach (Finding finding in findings)
        {
            JsonObject node = Node(finding);
            node["message"] = finding.Message.Text;
            findingNodes.Add(node);
            items[finding.Id] = new Item(node, [.. finding.EvidenceIds, .. finding.Message.Arguments.Select(a => a.EvidenceId).OfType<string>()]);
        }

        var ruleNodes = new JsonArray();
        foreach (RuleRun run in report.Rules)
        {
            string[] findingIds = [.. run.FindingIds.Where(sentFindings.Contains)];
            if (focus.Count > 0 && findingIds.Length == 0 && run.FindingIds.Count > 0)
            {
                continue;
            }

            var node = new JsonObject
            {
                ["ruleId"] = run.RuleId,
                ["title"] = run.Title,
                ["problem"] = run.Problem,
                ["outcome"] = Value(run.Outcome),
                ["message"] = projection.RuleMessage(run),
                ["findingIds"] = new JsonArray([.. findingIds.Select(id => JsonValue.Create(id))]),
                ["evidenceIds"] = new JsonArray([.. run.EvidenceIds.Select(id => JsonValue.Create(id))]),
                ["subjects"] = Value(run.Subjects),
            };
            if (run.ReasonCode is { } reason)
            {
                node["reasonCode"] = Value(reason);
            }

            ruleNodes.Add(node);
            items[run.RuleId] = new Item(node, [.. findingIds, .. run.EvidenceIds]);
        }

        var evidenceNodes = new JsonObject();
        foreach (string id in items.Values.SelectMany(i => i.References).Where(report.Evidence.ContainsKey).Distinct().Order(StringComparer.Ordinal))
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
            ["verdict"] = Node(report.Verdict),
            ["findings"] = findingNodes,
            ["links"] = new JsonArray([.. report.Links.Where(l => sentFindings.Contains(l.From) && sentFindings.Contains(l.To)).Select(l => (JsonNode)Node(l))]),
            ["evidence"] = evidenceNodes,
            ["rules"] = ruleNodes,
        };
        if (!request.IncludePaths)
        {
            ScrubPaths(root);
        }

        return new GroundingContext(root.ToJsonString(Compact), items.ToFrozenDictionary(StringComparer.Ordinal), projection.WithheldMessages, projection.OmittedFrames);
    }

    private static JsonObject Without(JsonObject node, string property)
    {
        node.Remove(property);
        return node;
    }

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

    private static void ScrubPaths(JsonNode? node)
    {
        switch (node)
        {
            case JsonObject obj:
                foreach (string key in obj.Select(p => p.Key).ToList())
                {
                    if (obj[key] is JsonValue value && value.TryGetValue(out string? text))
                    {
                        obj[key] = WithoutPaths(text);
                    }
                    else
                    {
                        ScrubPaths(obj[key]);
                    }
                }

                break;
            case JsonArray array:
                for (int i = 0; i < array.Count; i++)
                {
                    if (array[i] is JsonValue value && value.TryGetValue(out string? text))
                    {
                        array[i] = WithoutPaths(text);
                    }
                    else
                    {
                        ScrubPaths(array[i]);
                    }
                }

                break;
        }
    }

    /// <summary>Replaces absolute paths, which can hold user and machine names, with a placeholder.</summary>
    internal static string WithoutPaths(string text)
    {
        string scrubbed = AbsolutePath().Replace(text, "<path>");
        return Home is { } home ? scrubbed.Replace(home, "<path>", StringComparison.OrdinalIgnoreCase) : scrubbed;
    }

    // Whatever the patterns miss, the user's home directory is never sent.
    private static readonly string? Home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile).TrimEnd('/', '\\') is { Length: > 3 } home ? home : null;

    // A Windows path (drive or UNC) runs to the next character that a path cannot hold, spaces included, so a user
    // name with a space is never cut in half. A Unix path needs two segments ("/home/x"), so "and/or" and URLs stay
    // as they are, and it goes on past a space when the next word continues it ("/home/Jane Doe/x").
    [GeneratedRegex(@"(?:(?<![A-Za-z])[A-Za-z]:[\\/]|\\\\|(?<![\w:/])//(?=[^\s/]+/))[^:*?""<>|\r\n]*|\bfile:/+[^\s""'<>|]*|(?<![\w.~/\\])(?:~[\w.-]*)?/(?:[^\s/""'<>|]+/)+[^\s""'<>|]*(?: +[^\s/""'<>|]+/[^\s""'<>|]*)*")]
    private static partial Regex AbsolutePath();

    private sealed record Item(JsonObject Node, IReadOnlyList<string> References);

    /// <summary>Projects the parts that need a decision per value, and counts what it leaves out.</summary>
    private sealed class Projection(bool includeExceptionMessages)
    {
        public int WithheldMessages { get; private set; }

        public int OmittedFrames { get; private set; }

        // A failed rule's message is "<exception type>: <exception message>", and the message can quote the dump.
        public string? RuleMessage(RuleRun run)
        {
            if (run.Outcome != RuleOutcome.Failed || includeExceptionMessages || run.Message is not { } message)
            {
                return run.Message;
            }

            WithheldMessages++;
            int end = message.IndexOf(": ", StringComparison.Ordinal);
            return end < 0 ? "(message withheld)" : $"{message[..end]}: (message withheld)";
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
            if (exception.InnerException is { } inner)
            {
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
