// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text;
using DumpMiner.Code;
using DumpMiner.Dumps;
using DumpMiner.Memory;
using DumpMiner.Rules;
using Microsoft.Diagnostics.Runtime;

namespace DumpMiner.Analysis;

/// <summary>
/// What a rule can read and how it reports: the open runtime, shared indexes such as <see cref="Stacks"/>, and
/// factories for findings and evidence IDs. One context per rule; nothing it records reaches the report unless the
/// rule completes.
/// </summary>
public sealed class RuleContext
{
    /// <summary>How many traces <see cref="AttachTraces"/> adds to a finding at most.</summary>
    internal const int MaxTraces = 16;

    private readonly AnalysisState _state;
    private readonly Dictionary<Evidence, string> _evidenceIds = new(ReferenceEqualityComparer.Instance);
    private readonly List<(string Id, Evidence Evidence)> _added = [];
    private readonly HashSet<string> _addedIds = new(StringComparer.Ordinal);
    private readonly List<Finding> _created = [];

    internal RuleContext(AnalysisState state, RuleDescriptor rule)
    {
        _state = state;
        Rule = rule;
    }

    /// <summary>The rule being evaluated.</summary>
    public RuleDescriptor Rule { get; }

    /// <summary>The dump being analysed.</summary>
    public DumpSummary Dump => _state.Dump;

    /// <summary>The open .NET runtime.</summary>
    public ClrRuntime Runtime => _state.Runtime;

    /// <summary>The open dump, for what a rule reads through it, such as a method's IL; null where a test builds the context from a runtime alone.</summary>
    internal DumpSession? Session => _state.Session;

    /// <summary>Stacks of all live threads, grouped by identical stack; read on first use and shared by all rules.</summary>
    public ThreadStacks Stacks => _state.Stacks;

    /// <summary>How much of the managed heap the dump holds. For a rule that walks the heap, also what a walk finds lost of it.</summary>
    public HeapState HeapState => _state.HeapStateFor(Rule);

    /// <summary>Which lock each blocked thread waits for and who holds it; built on first use and shared by all rules.</summary>
    internal LockTable Locks => _state.Locks;

    /// <summary>Which threads wait for each other, through locks, tasks, reader-writer locks and more; built on first use and shared by all rules.</summary>
    internal ThreadWaits Waits => _state.Waits;

    /// <summary>What the dump file records about the crash it was written for; read on first use.</summary>
    internal CrashRecord Crash => _state.Crash;

    /// <summary>What the dump file records of the process's memory and of each thread, such as its CPU time; null when the file has no index to read. Read on first use.</summary>
    internal DumpMemoryMap? MemoryMap => _state.MemoryMap;

    /// <summary>
    /// The runtime's record of the exception each thread is dispatching, by thread address; null before .NET 11, whose
    /// runtime does not publish it. Read on first use.
    /// </summary>
    internal IReadOnlyDictionary<ulong, DispatchedException>? Dispatched => _state.Dispatched;

    /// <summary>The exception a live thread is throwing; the same instance for every rule, so it has one evidence ID.</summary>
    internal ExceptionEvidence? ExceptionOf(ClrThread thread) => _state.ExceptionOf(thread);

    /// <summary>An exception that no thread is throwing, such as one that a task keeps, as evidence shows it.</summary>
    internal ExceptionDetail Describe(ClrException exception) => _state.Describe(exception, thread: null);

    /// <summary>Where on the heap the null or the zero of an exception came from; null when it is no field of an object and no element, or the dump does not show which.</summary>
    internal MissingPlace? PlaceOf(FaultingValue value) => _state.PlaceOf(value);

    /// <summary>The field that the null or the zero of an exception came from, or the method that returned it; null for any other place.</summary>
    internal MissingOrigin? OriginOf(FaultingValue value) => _state.OriginOf(value);

    /// <summary>The file with the code that would show what was null or zero for an exception, when neither the dump nor this machine has it; null otherwise.</summary>
    internal string? MissingFileOf(ExceptionDetail exception) => _state.MissingFileOf(exception);

    /// <summary>The type of the error in DumpMiner that ended the search for what was null or zero for an exception; null when none did.</summary>
    internal string? SearchErrorOf(ExceptionDetail exception) => _state.SearchErrorOf(exception);

    /// <summary>What the code of the dump does with a member that <see cref="OriginOf"/> gave; null when that cannot be read.</summary>
    /// <param name="member">The member.</param>
    /// <param name="top">The most places listed of each kind.</param>
    /// <param name="except">The code that failed already, whose uses are not told again.</param>
    /// <param name="cancellationToken">Cancels the search.</param>
    internal MemberUsage? UsagesOf(CodeMember member, int top, IReadOnlyList<CodePart> except, CancellationToken cancellationToken) => _state.UsagesOf(member, top, except, cancellationToken);

    /// <summary>
    /// The threads on which the runtime ended the process without an exception that code threw: a stack overflow, a call
    /// to <c>Environment.FailFast</c> or a crash in native code. Found on first use and shared by all rules, so their
    /// evidence has one ID.
    /// </summary>
    internal IReadOnlyList<FatalError> FatalErrors => _state.FatalErrors;

    /// <summary>
    /// Whether a fatal error of the runtime ended the process on <paramref name="thread"/>, so the exception it holds,
    /// if any, is the runtime's own record of the error rather than one that code threw.
    /// </summary>
    internal bool EndedByFatalError(ClrThread thread) => FatalErrors.Any(f => f.Activity?.Thread.Address == thread.Address);

    /// <summary>
    /// The live objects of the managed heap, found on first use by following references from the GC roots, and
    /// shared by all rules. Building it reads the whole live heap, so only rules of cost <see cref="RuleCost.Heap"/>
    /// should use it.
    /// </summary>
    internal HeapGraph Heap => _state.Heap;

    /// <summary>
    /// Whether a rule of a lower cost may still use <see cref="Heap"/>: the analysis runs rules of cost
    /// <see cref="RuleCost.Heap"/>, which build it anyway, and the dump holds the heap's objects.
    /// </summary>
    internal bool MayMarkHeap => _state.MaxCost >= RuleCost.Heap && HeapState.Shortfall(HeapAccess.Objects) is null;

    /// <summary>
    /// The heap's objects of the kinds rules look up by instance, reachable or not, found on first use in one pass over the
    /// heap and shared by all rules. Only rules of cost <see cref="RuleCost.Heap"/> should use it.
    /// </summary>
    internal HeapInstances Instances => _state.Instances;

    /// <summary>Reads the calls that .NET 11's runtime async runs: which methods of each wait, and where.</summary>
    internal RuntimeAsyncCalls RuntimeAsync => _state.RuntimeAsync;

    /// <summary>
    /// The live calls that await a <c>ValueTask</c> that no task stands behind, by its source; found on first use among
    /// <see cref="Instances"/> and shared by all rules.
    /// </summary>
    internal ValueTaskWaits ValueTaskWaits => _state.ValueTaskWaits;

    /// <summary>
    /// The dominator tree of <see cref="Heap"/> and the exact retained size of each live object and root, built on first
    /// use and shared by all rules. Building it reads every live object's references again.
    /// </summary>
    internal HeapDominators Dominators => _state.Dominators;

    /// <summary>The synchronization context of each thread and the work queued to it, read on first use.</summary>
    internal SynchronizationContexts SynchronizationContexts => _state.SynchronizationContexts;

    /// <summary>Where the process's committed memory goes, and the native memory nothing claims.</summary>
    internal (MemoryReport Report, IReadOnlyList<NativeBlock>? Unclaimed) Memory => _state.Memory;

    /// <summary>Findings of the rules that already completed, for causal links.</summary>
    public IReadOnlyList<Finding> PriorFindings => _state.Findings;

    /// <summary>Evidence this rule added, in the order of its IDs.</summary>
    internal IReadOnlyList<(string Id, Evidence Evidence)> AddedEvidence => _added;

    /// <summary>Findings this rule created, in the order of their IDs.</summary>
    internal IReadOnlyList<Finding> CreatedFindings => _created;

    /// <summary>
    /// Registers evidence and returns its ID. Adding the same instance again, from this or an earlier rule,
    /// returns the same ID. IDs continue the report's sequence and become final when the rule completes.
    /// </summary>
    public string AddEvidence(Evidence evidence)
    {
        ArgumentNullException.ThrowIfNull(evidence);
        if (_state.EvidenceIds.TryGetValue(evidence, out string? id) || _evidenceIds.TryGetValue(evidence, out id))
        {
            return id;
        }

        id = string.Create(CultureInfo.InvariantCulture, $"E{_state.Evidence.Count + _added.Count + 1}");
        _evidenceIds.Add(evidence, id);
        _added.Add((id, evidence));
        _addedIds.Add(id);
        return id;
    }

    /// <summary>
    /// Creates a finding of this rule, with its sentence rendered from <see cref="RuleDescriptor.MessageFormat"/> or
    /// another of the rule's <see cref="RuleDescriptor.MessageFormats"/>.
    /// The rule must return every finding it creates, in the order it created them.
    /// </summary>
    /// <param name="role">The part the finding plays in the failure.</param>
    /// <param name="severity">How much harm the problem does.</param>
    /// <param name="confidence">How strongly the evidence supports the finding.</param>
    /// <param name="arguments">Values for the template's placeholders, in order, each with the evidence that shows it.</param>
    /// <param name="subjects">What the finding is about.</param>
    /// <param name="evidenceIds">Evidence returned by <see cref="AddEvidence"/>.</param>
    /// <param name="notChecked">Problems the finding could also be that the rule did not check; none by default.</param>
    /// <param name="messageFormat">One of the rule's <see cref="RuleDescriptor.MessageFormats"/>; the main one by default.</param>
    /// <param name="doubt">What keeps <paramref name="confidence"/> below high; none for a high one.</param>
    public Finding CreateFinding(
        FindingRole role,
        Severity severity,
        Confidence confidence,
        IReadOnlyList<MessageArgument> arguments,
        IReadOnlyList<Subject> subjects,
        IReadOnlyList<string> evidenceIds,
        IReadOnlyList<NotCheckedProblem>? notChecked = null,
        CompositeFormat? messageFormat = null,
        string? doubt = null)
    {
        ThrowIfNullOrHasNull(arguments);
        ThrowIfNullOrHasNull(subjects);
        ThrowIfNullOrHasNull(evidenceIds);
        notChecked ??= [];
        ThrowIfNullOrHasNull(notChecked);
        CompositeFormat format = messageFormat ?? Rule.MessageFormat;
        if (!Rule.MessageFormats.Any(declared => declared.Format == format.Format))
        {
            throw new ArgumentException($"\"{format.Format}\" is not one of the message templates {Rule.Id} declares.", nameof(messageFormat));
        }

        if (confidence == Confidence.High && doubt is not null)
        {
            throw new ArgumentException("A finding of high confidence has no doubt.", nameof(doubt));
        }

        if (arguments.Count != format.MinimumArgumentCount)
        {
            throw new ArgumentException($"The message template \"{format.Format}\" of {Rule.Id} takes {format.MinimumArgumentCount} arguments, not {arguments.Count}.", nameof(arguments));
        }

        if (LostOfFindings() is { } lost)
        {
            confidence = Rule.FindsWhatIsMissing ? Confidence.Low : HeapFindings.GivenStackGaps(confidence, unscannedStacks: 1);
            doubt = $"{(doubt is null ? null : $"{doubt} ")}{lost} What was lost, such as another reference, can change this finding.";
        }
        else if (Rule.FindsWhatIsMissing && HeapState.Damage is not null)
        {
            // Of lost stacks the rule says itself what they leave open.
            confidence = Confidence.Low;
        }

        var finding = new Finding
        {
            Id = string.Create(CultureInfo.InvariantCulture, $"F{_state.Findings.Count + _created.Count + 1}"),
            RuleId = Rule.Id,
            Problem = Rule.Problem,
            Role = role,
            Severity = severity,
            Confidence = confidence,
            Message = new FindingMessage
            {
                Text = string.Format(CultureInfo.InvariantCulture, format, [.. arguments.Select(a => (object?)a.Text)]),
                Template = format.Format,
                Arguments = arguments,
            },
            Subjects = subjects,
            EvidenceIds = evidenceIds,
            NotChecked = notChecked,
            Doubt = doubt,
        };
        _created.Add(finding);
        return finding;
    }

    /// <summary>
    /// Adds to each finding the rule created the traces its threads were working for: for each thread it names, as a
    /// subject or in a thread group it cites, the activity current on the thread, as a <c>trace</c> subject and
    /// <c>activity</c> evidence. At most <see cref="MaxTraces"/> traces per finding, in the order of the threads, each
    /// with the activity of the first of its threads. The activities are read only when a finding names a thread.
    /// </summary>
    internal void AttachTraces()
    {
        List<(int Index, int[] Threads)> named = [];
        for (int i = 0; i < _created.Count; i++)
        {
            if (ThreadsNamedBy(_created[i]).ToArray() is { Length: > 0 } threads)
            {
                named.Add((i, threads));
            }
        }

        if (named.Count == 0)
        {
            return;
        }

        ThreadTraces traces = _state.Traces;
        foreach ((int index, int[] threads) in named)
        {
            Finding finding = _created[index];
            HashSet<string> traceIds = new(finding.Subjects.Where(static s => s.Kind == SubjectKind.Trace).Select(static s => s.Id), StringComparer.Ordinal);
            List<Subject> subjects = [];
            List<string> evidenceIds = [];
            foreach (int thread in threads)
            {
                if (traceIds.Count >= MaxTraces)
                {
                    break;
                }

                if (traces.Of(thread) is { } activity && traceIds.Add(activity.TraceId))
                {
                    subjects.Add(Subject.Trace(activity.TraceId));
                    evidenceIds.Add(AddEvidence(activity));
                }
            }

            if (subjects.Count > 0)
            {
                _created[index] = finding with { Subjects = [.. finding.Subjects, .. subjects], EvidenceIds = [.. finding.EvidenceIds, .. evidenceIds] };
            }
        }
    }

    /// <summary>The managed IDs of the threads a finding names, in order: its thread subjects, then the threads of the thread groups it cites.</summary>
    private IEnumerable<int> ThreadsNamedBy(Finding finding)
    {
        foreach (Subject subject in finding.Subjects)
        {
            if (subject.Kind == SubjectKind.Thread && int.TryParse(subject.Id, NumberStyles.None, CultureInfo.InvariantCulture, out int id))
            {
                yield return id;
            }
        }

        foreach (string evidenceId in finding.EvidenceIds)
        {
            if (EvidenceOf(evidenceId) is ThreadGroupEvidence group)
            {
                foreach (ThreadRef thread in group.Threads)
                {
                    yield return thread.ManagedThreadId;
                }
            }
        }
    }

    /// <summary>Evidence that an earlier rule added, or this one.</summary>
    internal Evidence? EvidenceOf(string id) =>
        _state.Evidence.TryGetValue(id, out Evidence? evidence) ? evidence : _added.FirstOrDefault(a => a.Id == id).Evidence;

    /// <summary>
    /// Returns the result for a rule that cannot decide because the dump lacks what <paramref name="access"/> reads, or
    /// null when the dump holds it. A rule whose findings rest on counts or sizes returns it before it computes them,
    /// because totals over part of the heap would mislead. In a damaged dump the rule goes on: what it finds has less
    /// confidence and says what is lost, and nothing is ruled out.
    /// </summary>
    public Inconclusive? HeapShortfall(HeapAccess access) =>
        (HeapState with { Damage = null }).Shortfall(access) is { } code ? new Inconclusive(code, Sentence(HeapState.Explain(code))) : null;

    /// <summary>
    /// Returns the result for a rule that says how many of all objects are so, which a damaged heap cannot tell, or null when
    /// no object is lost.
    /// </summary>
    internal Inconclusive? LostObjects() => HeapState.Damage is null ? null : Damage();

    // What a damaged dump lost, as a sentence, when a finding of this rule can rest on its absence. What missing stacks leave
    // open a rule says itself, with HeapFindings.DoubtGivenStackGaps.
    private string? LostOfFindings() => HeapState.Damage switch
    {
        { LostBytes: 0, LostRecord: null } => null,
        null when !Rule.FindsWhatIsMissing => null,
        _ => Damage()?.Reason,
    };

    /// <summary>
    /// Returns the result for a rule that could not read what it needs because the dump lost it, or null when nothing shows
    /// that the dump is damaged.
    /// </summary>
    internal Inconclusive? Damage() =>
        _state.Shortfall(Rule) is (OutcomeReason.DumpDamaged, var why) ? new Inconclusive(OutcomeReason.DumpDamaged, Sentence(why)) : null;

    /// <summary>
    /// Returns the result for a rule that cannot decide because the dump does not describe the process's memory, or
    /// null when it does.
    /// </summary>
    internal Inconclusive? MemoryShortfall() =>
        Memory.Report is { ReasonCode: { } code and (OutcomeReason.MemoryMapNotInDump or OutcomeReason.MemoryNotInDump) } report
            ? new Inconclusive(code, report.Note ?? Sentence(HeapState.Explain(code)))
            : null;

    /// <summary>
    /// Returns the result for a rule that does not read what it needs from this runtime, such as .NET Framework's thread
    /// pool, so it did not look for its problem. The problem may still be there, so this is never
    /// <see cref="NotApplicable"/>, which says that it cannot occur.
    /// </summary>
    /// <param name="reason">What the rule does not read, as a sentence.</param>
    internal static Inconclusive RuntimeNotSupported(string reason) => new(OutcomeReason.RuntimeNotSupported, reason);

    /// <summary>Whether the runtime the rules analyse, the first one in the dump that opened, is .NET Framework.</summary>
    internal bool IsNetFramework => Dump.Runtimes.FirstOrDefault(static r => r.Error is null) is { Kind: RuntimeKind.Framework };

    private static string Sentence(string clause) => string.Concat(char.ToUpperInvariant(clause[0]).ToString(), clause.AsSpan(1), ".");

    internal bool Knows(string evidenceId) => _state.Evidence.ContainsKey(evidenceId) || _addedIds.Contains(evidenceId);

    private static void ThrowIfNullOrHasNull<T>(IReadOnlyList<T> items, [CallerArgumentExpression(nameof(items))] string? name = null)
        where T : class
    {
        ArgumentNullException.ThrowIfNull(items, name);
        if (items.Any(static item => item is null))
        {
            throw new ArgumentException("The list contains null.", name);
        }
    }
}
