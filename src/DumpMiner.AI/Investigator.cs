// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Collections.Frozen;
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using DumpMiner.Analysis;
using Microsoft.Extensions.AI;

namespace DumpMiner.AI;

/// <summary>
/// Lets a model investigate a dump with DumpMiner's tools, then checks every statement of its conclusion against the
/// results it was shown. The rules' verdict stands: the model's conclusion is a second opinion, which the check can
/// lower but never raise.
/// </summary>
/// <remarks>
/// Every investigation opens with the same calls, so that a model of any size starts from the same picture: the
/// analysis, where the memory goes, what the threads do, what holds the heap, and which types fill it. Then the model
/// asks for one call at a time, within a budget, and keeps up to five hypotheses; a call it already made is not made
/// again. The conversation only grows, so that a local model reuses what it read before instead of reading it again.
/// </remarks>
public sealed class Investigator
{
    /// <summary>Default of <see cref="InvestigationRequest.MaxToolCalls"/>.</summary>
    public const int DefaultMaxToolCalls = 8;

    /// <summary>Most tool calls a model may be allowed.</summary>
    public const int MostToolCalls = 24;

    // Tokens planned for each call the model may ask for: its answer and a result of middling size. A larger result is
    // cut to the room left, and when no room is left the model is asked to conclude.
    private const int StepTokens = 2500;

    // Tokens kept free for the last instruction and the conclusion.
    private const int ConclusionTokens = 1024 + ModelConnection.AnswerTokens;

    private const int MostContextTokens = 131_072;

    // The context window a conversation starts with, at least: it never grows for a later question, because Ollama loads
    // the model again for a larger one.
    private const int ConversationTokens = 32_768;

    // A result shorter than this tells a model little, so the investigation concludes instead.
    private const int SmallestResult = 1500;

    private readonly ModelConnection _connection;
    private readonly IReadOnlyList<RuleDescriptor> _catalog;
    private readonly TimeProvider _time;

    /// <summary>Creates an investigator.</summary>
    /// <param name="connection">The model to ask.</param>
    /// <param name="catalog">
    /// The rules whose problems the model may name: the whole catalog, whichever rules the analysis runs, because the
    /// vocabulary names the problems a process can have, not what the analysis looked for.
    /// </param>
    /// <param name="time">The clock for <see cref="InvestigationTiming"/>; defaults to the system clock.</param>
    public Investigator(ModelConnection connection, IEnumerable<RuleDescriptor> catalog, TimeProvider? time = null)
    {
        ArgumentNullException.ThrowIfNull(connection);
        ArgumentNullException.ThrowIfNull(catalog);
        _connection = connection;
        _catalog = [.. catalog];
        _time = time ?? TimeProvider.System;
        Timeout = connection.AnswerTimeout;
    }

    /// <summary>How long to wait for each of the model's answers.</summary>
    internal TimeSpan Timeout { get; init; }

    /// <summary>Makes the opening calls and prepares the first request, without sending it.</summary>
    /// <exception cref="ArgumentOutOfRangeException"><see cref="InvestigationRequest.MaxToolCalls"/> is below 0 or above <see cref="MostToolCalls"/>.</exception>
    /// <exception cref="ArgumentException"><see cref="InvestigationRequest.Place"/> is not what its kind names (<see cref="PlaceProblem"/>).</exception>
    /// <exception cref="OperationCanceledException"><paramref name="cancellationToken"/> was cancelled.</exception>
    public Task<Investigation> PrepareAsync(IInvestigationTools tools, InvestigationRequest request, CancellationToken cancellationToken = default) =>
        RunAsync(tools, request, send: false, cancellationToken);

    /// <summary>
    /// Investigates, or answers <see cref="InvestigationRequest.Question"/> when it is set. Failures of the model, its
    /// endpoint or the analysis are reported in the investigation, with status <see cref="InvestigationStatus.Failed"/>
    /// and the steps taken so far, rather than thrown.
    /// </summary>
    /// <exception cref="ArgumentOutOfRangeException"><see cref="InvestigationRequest.MaxToolCalls"/> is below 0 or above <see cref="MostToolCalls"/>.</exception>
    /// <exception cref="ArgumentException"><see cref="InvestigationRequest.Place"/> is not what its kind names (<see cref="PlaceProblem"/>).</exception>
    /// <exception cref="OperationCanceledException"><paramref name="cancellationToken"/> was cancelled.</exception>
    public Task<Investigation> InvestigateAsync(IInvestigationTools tools, InvestigationRequest request, CancellationToken cancellationToken = default) =>
        RunAsync(tools, request, send: true, cancellationToken);

    /// <summary>
    /// Starts a conversation about the dump of <paramref name="tools"/>: questions, each answered with the results of the
    /// questions before it, which the model can cite.
    /// </summary>
    public Conversation Converse(IInvestigationTools tools)
    {
        ArgumentNullException.ThrowIfNull(tools);
        return new Conversation(new Session(this, tools));
    }

    private Task<Investigation> RunAsync(IInvestigationTools tools, InvestigationRequest request, bool send, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(tools);
        Validate(request);
        return new Session(this, tools).RunAsync(request, send, null, cancellationToken);
    }

    private static void Validate(InvestigationRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentOutOfRangeException.ThrowIfNegative(request.MaxToolCalls);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(request.MaxToolCalls, MostToolCalls);
        if (request.Place is { } place && PlaceProblem(place) is { } problem)
        {
            throw new ArgumentException(problem, nameof(request));
        }
    }

    /// <summary>
    /// What is wrong with <paramref name="place"/>, written for the person who gave it; null when it can be asked about.
    /// An object, a lock or a method is an address as reports write it, a thread a managed thread ID, a finding or
    /// evidence item its ID, and a type or a module its name.
    /// </summary>
    public static string? PlaceProblem(InvestigationPlace place)
    {
        ArgumentNullException.ThrowIfNull(place);
        string value = place.Value;
        return place.Kind switch
        {
            PlaceKind.HeapObject when !ObjectReport.TryParseAddress(value, out _) => $"An object is named by its address: {ObjectReport.AddressFormat}.",
            PlaceKind.Lock when !ObjectReport.TryParseAddress(value, out _) => $"A lock is named by the address of the object locked: {ObjectReport.AddressFormat}.",
            PlaceKind.Method when !ObjectReport.TryParseAddress(value, out _) => $"A method is named by an address of its code: {ObjectReport.AddressFormat}.",
            PlaceKind.Thread when !int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out int id) || id <= 0 =>
                "A thread is named by its managed thread ID, a number such as 4.",
            PlaceKind.Finding when !IsItemId(value, 'F') => "A finding is named by its ID, such as F1.",
            PlaceKind.Evidence when !IsItemId(value, 'E') => "An evidence item is named by its ID, such as E2.",
            PlaceKind.Type or PlaceKind.Module when string.IsNullOrWhiteSpace(value) || value.Length > MostNameLength || value.Any(char.IsControl) =>
                string.Create(CultureInfo.InvariantCulture, $"A {AnalysisJsonContext.Wire(place.Kind)} is named by one line of at most {MostNameLength} characters."),
            PlaceKind.Unknown => "The kind of place is not one this version knows.",
            _ => null,
        };

        static bool IsItemId(string value, char prefix) =>
            value.Length is > 1 and <= 10 && char.ToUpperInvariant(value[0]) == prefix && value.AsSpan(1).IndexOfAnyExceptInRange('0', '9') < 0;
    }

    // Longer than any type name .NET writes, generic arguments included, in the corpus and the runtime's own assemblies.
    private const int MostNameLength = 4096;

    // A question to ask next is short; a longer one is a statement in disguise.
    private const int MostNextQuestionLength = 300;

    /// <summary>
    /// The context window for a conversation that opens with <paramref name="openingCharacters"/> characters and may
    /// make <paramref name="toolCalls"/> calls. It stays the same for the whole conversation, so it is planned up front.
    /// </summary>
    internal static int ContextTokens(int openingCharacters, int toolCalls)
    {
        int tokens = (openingCharacters / 2) + (toolCalls * StepTokens) + ConclusionTokens;
        return Math.Clamp((tokens + 4095) / 4096 * 4096, 8192, MostContextTokens);
    }

    private static readonly FrozenSet<string> Placeholders = FrozenSet.Create(StringComparer.OrdinalIgnoreCase, "unknown", "none", "n/a", "null", "?", "-");

    /// <summary>
    /// Questions about one dump, asked one at a time, each answered with what the questions before it showed. A question
    /// that fails or is stopped leaves its results to the next one. Not for use by several threads at once.
    /// </summary>
    public sealed class Conversation
    {
        private readonly Session _session;
        private int _asking;

        internal Conversation(Session session) => _session = session;

        /// <summary>Questions asked so far, answered or not.</summary>
        public int Questions => _session.Turns;

        /// <summary>
        /// Answers <see cref="InvestigationRequest.Question"/>, which must be set. Failures are reported in the
        /// investigation, as by <see cref="InvestigateAsync"/>.
        /// </summary>
        /// <param name="request">The question, what it is about, and the limits of this question.</param>
        /// <param name="observer">Told of each tool call and each request to the model as it starts; null for none.</param>
        /// <param name="cancellationToken">Stops the question.</param>
        /// <exception cref="ArgumentException"><see cref="InvestigationRequest.Question"/> is null or empty, or <see cref="InvestigationRequest.Place"/> is not what its kind names.</exception>
        /// <exception cref="ArgumentOutOfRangeException"><see cref="InvestigationRequest.MaxToolCalls"/> is below 0 or above <see cref="MostToolCalls"/>.</exception>
        /// <exception cref="InvalidOperationException">Another question of this conversation is still being answered.</exception>
        /// <exception cref="OperationCanceledException"><paramref name="cancellationToken"/> was cancelled.</exception>
        public async Task<Investigation> AskAsync(InvestigationRequest request, IInvestigationObserver? observer = null, CancellationToken cancellationToken = default)
        {
            Validate(request);
            if (string.IsNullOrWhiteSpace(request.Question))
            {
                throw new ArgumentException("A conversation answers questions: the request has none.", nameof(request));
            }

            if (Interlocked.Exchange(ref _asking, 1) == 1)
            {
                throw new InvalidOperationException("Another question of this conversation is still being answered.");
            }

            try
            {
                return await _session.RunAsync(request, send: true, observer, cancellationToken).ConfigureAwait(false);
            }
            finally
            {
                Volatile.Write(ref _asking, 0);
            }
        }
    }

    internal sealed class Session(Investigator owner, IInvestigationTools tools)
    {
        private const string Exhausted = "You have used all your tool calls.";

        // Kept for the whole conversation: what the model was shown, by the same IDs and placeholders, so that a question
        // can cite the results of the questions before it. A new window keeps the placeholders and shows again only the
        // results that answers cite, so the grounding and the calls are of the window.
        private InvestigationPrompt _prompt = null!;
        private ObservationGrounding _grounding = new();
        private readonly HiddenNames _hidden = new();
        private readonly List<ChatMessage> _messages = [];
        private readonly Dictionary<string, string> _calls = new(StringComparer.Ordinal);

        // Every result of the conversation, and every question answered, as the model was shown them, for a new window.
        private readonly OrderedDictionary<string, ShownResult> _results = new(StringComparer.Ordinal);
        private readonly ObservationGrounding _everything = new();
        private readonly List<AnsweredQuestion> _answered = [];
        private CarriedConversation? _carried;

        // Messages of the window before the question being answered.
        private int _asked;
        private Verdict? _rulesVerdict;
        private string? _rulesProblem;
        private int _contextTokens;
        private int _observations;
        private bool _answering;

        // The results of a question that got no answer, which the next question shows first; null when there are none.
        private string? _unanswered;

        // The results in the last user message, without the instruction that ends it.
        private string _lastResults = "";

        // Characters per token, from the first answer that reports its tokens; two until then, which no prompt of ours
        // goes below, so an estimate errs toward less room.
        private double _charactersPerToken = 2;
        private bool _calibrated;

        // Of the question being answered.
        private InvestigationRequest _request = null!;
        private IInvestigationObserver? _observer;
        private long _start;
        private List<InvestigationStep> _steps = [];
        private IReadOnlyList<Hypothesis> _hypotheses = [];
        private double _toolsMs;
        private double _modelMs;
        private long? _inputTokens;
        private long? _outputTokens;
        private int _requests;

        public int Turns { get; private set; }

        // What the model wrote and called is shown with the words of the names it was not shown.
        public async Task<Investigation> RunAsync(InvestigationRequest request, bool send, IInvestigationObserver? observer, CancellationToken cancellationToken)
        {
            Begin(request, observer);
            _asked = _messages.Count;
            Investigation investigation;
            try
            {
                investigation = await AnswerAsync(send, cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                Unanswered();
                throw;
            }

            if (investigation.Status == InvestigationStatus.Failed)
            {
                Unanswered();
            }

            Remember(investigation);
            investigation = _hidden.Show(investigation);
            return investigation.Answer is { } answer ? WithMentions(investigation, answer) : investigation;
        }

        // A question whose answer has accepted statements, in the model's words, with the results they cite.
        private void Remember(Investigation investigation)
        {
            if (investigation.Answer is not { } answer || _request.Question is not { } question)
            {
                return;
            }

            Statement? summary = answer.Summary.Status == StatementStatus.Accepted ? answer.Summary : null;
            Statement[] statements = [.. investigation.Statements.Where(s => s.Status == StatementStatus.Accepted)];
            if (summary is not null || statements.Length > 0)
            {
                IReadOnlyList<string> cited = _everything.ResultsOf(statements.Prepend(summary).OfType<Statement>().SelectMany(s => s.Citations.Concat(_grounding.IdsIn(s.Text))));
                _answered.Add(new AnsweredQuestion(_hidden.HideText(question), HiddenPlace(), summary, statements, cited));
            }
        }

        private void Begin(InvestigationRequest request, IInvestigationObserver? observer)
        {
            Turns++;
            _request = request;
            _observer = observer;
            _start = owner._time.GetTimestamp();
            _steps = [];
            _hypotheses = [];
            _toolsMs = _modelMs = 0;
            _inputTokens = _outputTokens = null;
            _requests = 0;
            _carried = null;
        }

        // A question that got no answer leaves the conversation at its last user message: the results in it, without
        // the instruction that ended it, are shown first with the next question, so the model reads each result once.
        private void Unanswered()
        {
            if (_messages.Count > _asked && _messages[^1].Role == ChatRole.User)
            {
                _messages.RemoveAt(_messages.Count - 1);
                _unanswered = _lastResults.Length == 0 ? null : _lastResults;
            }
        }

        private Task<Investigation> AnswerAsync(bool send, CancellationToken cancellationToken) =>
            _request.Question is null ? InvestigateAsync(send, cancellationToken)
            : _messages.Count == 0 ? FirstQuestionAsync(send, cancellationToken)
            : NextQuestionAsync(send, cancellationToken);

        private async Task<Investigation> InvestigateAsync(bool send, CancellationToken cancellationToken)
        {
            List<string> opening = [];
            foreach (string tool in IInvestigationTools.OpeningCalls)
            {
                (string text, ErrorDetail? error) = await ObserveAsync(tool, [], StepOrigin.Opening, null, Observations.MaxCharacters, cancellationToken).ConfigureAwait(false);
                if (tool == "analyze_dump" && error is not null)
                {
                    return Result(InvestigationStatus.Failed) with { Error = error };
                }

                opening.Add(text);
            }

            _prompt = InvestigationPrompt.Create(tools.Tools, owner._catalog);
            bool concluding = _request.MaxToolCalls == 0;
            string pending = InvestigationPrompt.Opening(
                _request.Question,
                tools.DumpName,
                opening,
                concluding ? InvestigationPrompt.FinalInstruction(null) : InvestigationPrompt.StepInstruction(_request.MaxToolCalls));
            _messages.Add(new ChatMessage(ChatRole.System, _prompt.Instructions));
            _contextTokens = ContextTokens(_prompt.Instructions.Length + pending.Length, _request.MaxToolCalls);
            return await ConverseAsync(pending, string.Join("\n\n", opening), send, cancellationToken).ConfigureAwait(false);
        }

        // The first question opens with the analysis and what the question is about, or with an investigation's opening
        // when it is about the whole dump.
        private async Task<Investigation> FirstQuestionAsync(bool send, CancellationToken cancellationToken)
        {
            PlannedCall[] calls = _request.Place is { } place
                ? [new PlannedCall("analyze_dump", []), .. tools.PlaceCalls(place)]
                : [.. IInvestigationTools.OpeningCalls.Select(tool => new PlannedCall(tool, []))];
            List<string> opening = [];
            foreach (PlannedCall call in calls)
            {
                (string text, ErrorDetail? error) = await ObserveAsync(call.Tool, call.Arguments, StepOrigin.Opening, null, Observations.MaxCharacters, cancellationToken).ConfigureAwait(false);
                if (call.Tool == "analyze_dump" && error is not null)
                {
                    return Result(InvestigationStatus.Failed) with { Error = error };
                }

                opening.Add(text);
            }

            _prompt = InvestigationPrompt.CreateForQuestions(tools.QuestionTools, owner._catalog);
            _answering = true;
            string pending = InvestigationPrompt.Question(_hidden.HideText(_request.Question!), HiddenPlace(), tools.DumpName, opening, FirstInstruction());
            _messages.Add(new ChatMessage(ChatRole.System, _prompt.Instructions));
            _contextTokens = Math.Max(ConversationTokens, ContextTokens(_prompt.Instructions.Length + pending.Length, _request.MaxToolCalls));
            return await ConverseAsync(pending, string.Join("\n\n", opening), send, cancellationToken).ConfigureAwait(false);
        }

        // A later question shows what it is about unless an earlier result already did.
        private async Task<Investigation> NextQuestionAsync(bool send, CancellationToken cancellationToken)
        {
            // The window keeps its size, so a model never drops the oldest messages, which hold the results that
            // answers cite. When less than a quarter of it is left, the conversation goes on in a new window with what
            // its answers rest on; a question that does not fit even then is refused.
            string question = _hidden.HideText(_request.Question!);
            string? earlier = _unanswered;
            int room = RoomCharacters(Characters()) - question.Length - (earlier?.Length ?? 0);
            if (room < WindowCharacters() / 4)
            {
                Window window = NewWindow();
                int roomThen = RoomCharacters(window.Messages.Sum(m => m.Text.Length)) - question.Length - window.Lead.Length;
                if (roomThen > room && roomThen >= SmallestResult)
                {
                    Move(window);
                    earlier = window.Lead;
                    room = roomThen;
                }
            }

            if (room < SmallestResult)
            {
                return Result(InvestigationStatus.Failed) with
                {
                    Error = new ErrorDetail
                    {
                        Code = ErrorCode.ResourceLimit,
                        Message = string.Create(CultureInfo.InvariantCulture, $"The conversation has no room for this question, even with only what its answers rest on: the {_contextTokens} tokens the model reads cannot hold it."),
                        Hint = "Start a new conversation, or ask a shorter question. A question about one object, thread or type opens with less than a question about the whole dump.",
                    },
                };
            }

            List<string> results = [];
            List<string> shownIn = [];
            foreach (PlannedCall call in _request.Place is { } place ? tools.PlaceCalls(place) : [])
            {
                if (_calls.TryGetValue(Key(call.Tool, (JsonObject)_hidden.Hide(WithoutNulls(call.Arguments))), out string? shownBefore))
                {
                    shownIn.Add(shownBefore);
                    continue;
                }

                (string text, _) = await ObserveAsync(call.Tool, call.Arguments, StepOrigin.Opening, null, Math.Min(Observations.MaxCharacters, room), cancellationToken).ConfigureAwait(false);
                room -= text.Length;
                results.Add(text);
            }

            string pending = InvestigationPrompt.FollowUp(earlier, question, HiddenPlace(), results, shownIn, FirstInstruction());
            string carried = string.Join("\n\n", earlier is null ? results : [earlier, .. results]);
            _unanswered = null;
            return await ConverseAsync(pending, carried, send, cancellationToken).ConfigureAwait(false);
        }

        // The new window: the instructions, the earlier questions with what of their answers stood, and, each as the
        // call that made it, the analysis and the results the answers cite, newest question first, within half the
        // window. The last result, or the earlier questions when no result fits, leads the next question's message.
        private Window NewWindow()
        {
            int budget = WindowCharacters() / 2;
            List<AnsweredQuestion> questions = [];
            int used = 0;
            for (int i = _answered.Count - 1; i >= 0; i--)
            {
                int length = _answered[i].Text(_ => true).Length;
                if (used + length > budget / 4)
                {
                    break;
                }

                questions.Insert(0, _answered[i]);
                used += length;
            }

            List<ShownResult> kept = [];
            void Keep(string id)
            {
                if (_results.TryGetValue(id, out ShownResult? result) && !kept.Contains(result) && used + result.Text.Length <= budget)
                {
                    kept.Add(result);
                    used += result.Text.Length;
                }
            }

            if (_results.Values.FirstOrDefault(r => r.Tool == "analyze_dump") is { } analysis)
            {
                Keep(analysis.Id);
            }

            for (int i = questions.Count - 1; i >= 0; i--)
            {
                foreach (string id in questions[i].Cited)
                {
                    Keep(id);
                }
            }

            kept.Sort((a, b) => _results.IndexOf(a.Id).CompareTo(_results.IndexOf(b.Id)));
            HashSet<string> shown = [.. kept.Select(r => r.Id)];
            string opening = InvestigationPrompt.NewWindow(
                tools.DumpName,
                [.. questions.Select(q => q.Text(id => _everything.ResultsOf([id]).Any(shown.Contains)))],
                _answered.Count - questions.Count,
                kept.Count > 0);
            List<ChatMessage> messages = [new ChatMessage(ChatRole.System, _prompt.Instructions)];
            string lead = opening;
            foreach (ShownResult result in kept)
            {
                messages.Add(new ChatMessage(ChatRole.User, lead));
                messages.Add(new ChatMessage(ChatRole.Assistant, InvestigationPrompt.Replayed(result.Tool, result.Arguments, result.Reason)));
                lead = result.Text;
            }

            return new Window(messages, lead, kept, new CarriedConversation
            {
                Questions = questions.Count,
                QuestionsLeftOut = _answered.Count - questions.Count,
                Results = [.. kept.Select(r => r.Id)],
                Dropped = [.. _results.Keys.Where(id => !shown.Contains(id))],
            });
        }

        private void Move(Window window)
        {
            _messages.Clear();
            _messages.AddRange(window.Messages);
            _grounding = new ObservationGrounding();
            _calls.Clear();
            foreach (ShownResult result in window.Results)
            {
                _grounding.Add(result.Id, result.Node);
                _calls[Key(result.Tool, result.Arguments)] = result.Id;
            }

            _unanswered = null;
            _carried = window.Carried;
            _asked = _messages.Count;
        }

        private int WindowCharacters() => (int)(_contextTokens * _charactersPerToken);

        // A type or a module is a name from the dump, which the model sees as the results show it.
        private InvestigationPlace? HiddenPlace() => _request.Place is { Kind: PlaceKind.Type or PlaceKind.Module } place
            ? place with { Value = _hidden.HideName(place.Value) }
            : _request.Place;

        private string FirstInstruction() => _request.MaxToolCalls == 0 ? Concluding(null) : InvestigationPrompt.StepInstruction(_request.MaxToolCalls);

        private string Concluding(string? reason) => _answering ? InvestigationPrompt.AnswerInstruction(reason) : InvestigationPrompt.FinalInstruction(reason);

        private void Say(string text, string results)
        {
            _messages.Add(new ChatMessage(ChatRole.User, text));
            _lastResults = results;
        }

        // The model's turns: a call at a time within the budget, then the conclusion or the answer.
        private async Task<Investigation> ConverseAsync(string pending, string results, bool send, CancellationToken cancellationToken)
        {
            if (!send)
            {
                Say(pending, results);
                return Result(InvestigationStatus.NotSent);
            }

            int callsLeft = _request.MaxToolCalls;
            bool concluding = callsLeft == 0;
            int unusable = 0;
            while (!concluding)
            {
                Say(pending, results);
                results = "";
                Answer answer = await AskAsync(_prompt.StepSchema, "dumpminer_investigation_step", "The hypotheses and the next tool call of a dump investigation.", cancellationToken).ConfigureAwait(false);
                if (answer.Failure is { } failure)
                {
                    return Result(InvestigationStatus.Failed) with { Error = failure };
                }

                if (ParseStep(answer) is not { } step)
                {
                    // One more chance; after two unusable answers in a row, the model concludes from what it has.
                    concluding = ++unusable == 2;
                    pending = concluding ? Concluding("Your last answers could not be used, so no more calls are made.") : InvestigationPrompt.Unusable(answer.Problem!);
                    continue;
                }

                unusable = 0;
                _hypotheses = step.Hypotheses;
                if (step.Next is not { } next)
                {
                    pending = Concluding(null);
                    concluding = true;
                    continue;
                }

                // A repeated call costs a call, so a model that keeps asking for the same result still comes to an end.
                if (_calls.TryGetValue(Key(next.Tool, next.Arguments), out string? earlier))
                {
                    callsLeft--;
                    concluding = callsLeft == 0;
                    pending = concluding
                        ? $"That call was already made: its result is {earlier}. {Concluding(Exhausted)}"
                        : InvestigationPrompt.Repeated(earlier, callsLeft);
                    continue;
                }

                int room = RoomCharacters();
                if (room < SmallestResult)
                {
                    pending = Concluding("There is no room left for more results.");
                    concluding = true;
                    continue;
                }

                callsLeft--;
                concluding = callsLeft == 0;
                (string result, _) = await ObserveAsync(next.Tool, next.Arguments, StepOrigin.Model, next.Reason, Math.Min(Observations.MaxCharacters, room), cancellationToken).ConfigureAwait(false);
                pending = $"{result}\n\n{(concluding ? Concluding(Exhausted) : InvestigationPrompt.StepInstruction(callsLeft))}";
                results = result;
            }

            Say(pending, results);
            for (int attempt = 1; ; attempt++)
            {
                Answer answer = _answering
                    ? await AskAsync(_prompt.FinalSchema, "dumpminer_investigation_answer", "The answer to a question about a dump.", cancellationToken).ConfigureAwait(false)
                    : await AskAsync(_prompt.FinalSchema, "dumpminer_investigation_conclusion", "The conclusion of a dump investigation.", cancellationToken).ConfigureAwait(false);
                if (answer.Failure is { } failure)
                {
                    return Result(InvestigationStatus.Failed) with { Error = failure };
                }

                Investigation? done = _answering
                    ? ParseAnswer(answer) is { } given ? Answered(given) : null
                    : ParseFinal(answer) is { } final ? Conclude(final) : null;
                if (done is not null)
                {
                    return done;
                }

                if (attempt == 2)
                {
                    return Result(InvestigationStatus.Failed) with
                    {
                        Error = new ErrorDetail { Code = ErrorCode.AIAnswerUnusable, Message = $"The model's {(_answering ? "answer" : "conclusion")} could not be used: {answer.Problem}.", Hint = "Try a larger model." },
                    };
                }

                Say(InvestigationPrompt.Unusable(answer.Problem!), "");
            }
        }

        private async Task<(string Text, ErrorDetail? Error)> ObserveAsync(string tool, JsonObject arguments, StepOrigin origin, string? reason, int maxCharacters, CancellationToken cancellationToken)
        {
            string id = string.Create(CultureInfo.InvariantCulture, $"O{++_observations}");
            JsonObject given = WithoutNulls(arguments);
            _observer?.Calling(new InvestigationCall(id, origin, tool, JsonElement.Parse(_hidden.Show((JsonObject)given.DeepClone()).ToJsonString()), reason is null ? null : _hidden.ShowText(reason)));
            long started = owner._time.GetTimestamp();
            ToolObservation observation = await tools.CallAsync(tool, _hidden.Show((JsonObject)given.DeepClone()), cancellationToken).ConfigureAwait(false);
            double durationMs = owner._time.GetElapsedTime(started).TotalMilliseconds;
            _toolsMs += durationMs;

            ErrorDetail? error = observation.Document is null
                ? observation.Error ?? new ErrorDetail { Code = ErrorCode.InternalError, Message = $"{tool} returned nothing." }
                : null;
            (JsonNode shown, bool truncated) = observation.Document is { } document
                ? Observations.Shown(_hidden.Hide(document), maxCharacters)
                : (_hidden.Hide(Observations.Shown(error!)), false);
            string json = Observations.Json(shown);
            if (json.Length > maxCharacters)
            {
                // Nothing left to shorten: a result without long lists, such as one huge name.
                shown = new JsonObject { ["omitted"] = "The result is too long to show. Ask for fewer items or frames." };
                json = Observations.Json(shown);
                truncated = true;
            }

            _grounding.Add(id, shown);
            _everything.Add(id, shown);
            // DumpMiner's own calls for a place carry its name as the person gave it; the model sees it, and asks for it, as
            // the results show it.
            var shownArguments = (JsonObject)_hidden.Hide(given);
            _calls[Key(tool, shownArguments)] = id;
            string text = InvestigationPrompt.Observation(id, tool, shownArguments, json);
            _results[id] = new ShownResult(id, tool, shownArguments, reason, text, shown);
            if (tool == "analyze_dump" && observation.Document is { } analysis)
            {
                ReadVerdict(analysis);
            }

            var step = new InvestigationStep
            {
                ObservationId = id,
                Origin = origin,
                Tool = tool,
                Arguments = JsonElement.Parse(given.ToJsonString()),
                Reason = reason,
                Error = error?.Code,
                Characters = json.Length,
                Truncated = truncated,
                DurationMs = durationMs,
            };
            _steps.Add(step);
            _observer?.Called(step with
            {
                Arguments = JsonElement.Parse(_hidden.Show((JsonObject)given.DeepClone()).ToJsonString()),
                Reason = reason is null ? null : _hidden.ShowText(reason),
            });
            return (text, error);
        }

        // The analysis's verdict, and the problem it diagnosed, if any: the conclusion says when it names another.
        private void ReadVerdict(JsonNode analysis)
        {
            try
            {
                _rulesVerdict = analysis["verdict"] is JsonObject verdict ? verdict.Deserialize(AnalysisJsonContext.Default.Verdict) : null;
            }
            catch (JsonException)
            {
                _rulesVerdict = null;
            }

            if (_rulesVerdict is { Kind: VerdictKind.Diagnosed, FindingIds: [var cause, ..] } && analysis["findings"] is JsonArray findings)
            {
                _rulesProblem = findings.OfType<JsonObject>().FirstOrDefault(f => Text(f["id"]) == cause) is { } finding ? Text(finding["problem"]) : null;
            }
        }

        private async Task<Answer> AskAsync(JsonElement schema, string schemaName, string schemaDescription, CancellationToken cancellationToken)
        {
            ChatOptions options = owner._connection.CreateOptions(schema, schemaName, schemaDescription, _contextTokens);
            int characters = Characters();
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(owner.Timeout);
            long asked = owner._time.GetTimestamp();
            _requests++;
            _observer?.Asking(_requests);
            ChatResponse response;
            try
            {
                response = await owner._connection.Client.GetResponseAsync([.. _messages], options, timeout.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                return Answer.Failed(ErrorCode.AIUnavailable, $"The model did not answer within {owner.Timeout.TotalMinutes:0.#} minutes.", Explainer.TimeoutHint);
            }
            catch (Exception ex) when (Explainer.Classify(ex) is var (code, hint))
            {
                return Answer.Failed(code, $"The request to {owner._connection.Model.Endpoint} failed: {owner._connection.Redact(ex.Message)}", hint);
            }
            finally
            {
                _modelMs += owner._time.GetElapsedTime(asked).TotalMilliseconds;
            }

            if (response.Usage is { } usage)
            {
                _inputTokens = Add(_inputTokens, usage.InputTokenCount);
                _outputTokens = Add(_outputTokens, usage.OutputTokenCount);
                if (!_calibrated && usage.InputTokenCount is > 0 and var tokens)
                {
                    _charactersPerToken = Math.Clamp(characters / (double)tokens, 1.5, 6);
                    _calibrated = true;
                }
            }

            string text = response.Text;
            _messages.Add(new ChatMessage(ChatRole.Assistant, text));
            return response.FinishReason == ChatFinishReason.Length
                ? new Answer(text, "it was cut off before it ended; answer shorter", null)
                : new Answer(text, null, null);
        }

        // Characters a result may take: what the context has left after the conversation so far and the conclusion.
        private int RoomCharacters() => RoomCharacters(Characters());

        private int RoomCharacters(int characters)
        {
            double used = characters / _charactersPerToken;
            return (int)Math.Max(0, (_contextTokens - ConclusionTokens - used) * _charactersPerToken);
        }

        private int Characters() => _messages.Sum(m => m.Text.Length);

        private Step? ParseStep(Answer answer)
        {
            if (answer.Problem is not null)
            {
                return null;
            }

            if (ParseObject(answer.Text) is not { } root)
            {
                answer.Problem = "it is not a JSON object";
                return null;
            }

            if (!root.TryGetPropertyValue("next", out JsonNode? next))
            {
                answer.Problem = "it has no \"next\"";
                return null;
            }

            IReadOnlyList<Hypothesis> hypotheses = Hypotheses(root["hypotheses"]);
            if (next is null)
            {
                return new Step(hypotheses, null);
            }

            if (next is not JsonObject call || Text(call["tool"]) is not { } tool)
            {
                answer.Problem = "\"next\" is neither null nor a tool call";
                return null;
            }

            if (!(_answering ? tools.QuestionTools : tools.Tools).Any(t => t.Name == tool))
            {
                answer.Problem = $"{tool} is not one of the tools you can call";
                return null;
            }

            if (call["arguments"] is not (null or JsonObject))
            {
                answer.Problem = "\"arguments\" is not an object";
                return null;
            }

            var arguments = (JsonObject?)call["arguments"]?.DeepClone() ?? [];
            return new Step(hypotheses, new Call(tool, arguments, Text(call["reason"])));
        }

        private List<Hypothesis> Hypotheses(JsonNode? node)
        {
            List<Hypothesis> hypotheses = [];
            foreach (JsonObject item in (node as JsonArray ?? []).OfType<JsonObject>())
            {
                if (hypotheses.Count == InvestigationPrompt.MaxHypotheses)
                {
                    break;
                }

                if (Text(item["claim"]) is not { Length: > 0 } claim)
                {
                    continue;
                }

                hypotheses.Add(new Hypothesis
                {
                    Id = Text(item["id"]) is { Length: > 0 } id ? id : string.Create(CultureInfo.InvariantCulture, $"H{hypotheses.Count + 1}"),
                    Problem = Text(item["problem"]) is { } problem && _prompt.Problems.Contains(problem) ? problem : InvestigationPrompt.OtherProblem,
                    Claim = claim,
                    Status = Text(item["status"]) switch
                    {
                        "supported" => HypothesisStatus.Supported,
                        "refuted" => HypothesisStatus.Refuted,
                        _ => HypothesisStatus.Open,
                    },
                    Citations = [.. Citations(item["citations"]).Select(StatementCheck.Citation).Where(c => c.Length > 0).Distinct()],
                });
            }

            return hypotheses;
        }

        private Final? ParseFinal(Answer answer)
        {
            if (answer.Problem is not null)
            {
                return null;
            }

            if (ParseObject(answer.Text) is not { } root || root["conclusion"] is not JsonObject conclusion)
            {
                answer.Problem = "it is not a JSON object with a conclusion";
                return null;
            }

            ConclusionKind? kind = Text(conclusion["kind"]) switch
            {
                "diagnosed" => ConclusionKind.Diagnosed,
                "inconclusive" => ConclusionKind.Inconclusive,
                "no-problem-found" => ConclusionKind.NoProblemFound,
                _ => null,
            };
            if (kind is null)
            {
                answer.Problem = "conclusion.kind is not diagnosed, inconclusive or no-problem-found";
                return null;
            }

            string? problem = Text(conclusion["problem"]);
            if (problem is not null && !_prompt.Problems.Contains(problem))
            {
                answer.Problem = $"{problem} is not one of the problems you can name";
                return null;
            }

            if (Text(conclusion["text"]) is not { Length: > 0 } text)
            {
                answer.Problem = "conclusion.text is empty";
                return null;
            }

            List<Subject> subjects = [];
            foreach ((string list, string subjectKind) in InvestigationPrompt.SubjectLists)
            {
                foreach (JsonNode? item in (conclusion["subjects"] as JsonObject)?[list] as JsonArray ?? [])
                {
                    if (SubjectId(item) is { } id && SubjectOf(subjectKind, id) is { } subject && !subjects.Contains(subject))
                    {
                        subjects.Add(subject);
                    }
                }
            }

            return new Final(kind.Value, problem, subjects, text, Citations(conclusion["citations"]), root);
        }

        private Investigation Conclude(Final final)
        {
            Statement summary = StatementCheck.Check(StatementKind.Inference, final.Text, final.Citations, _grounding);
            ConclusionKind kind = final.Kind;
            string? problem = kind == ConclusionKind.NoProblemFound ? null : final.Problem;
            // A diagnosis keeps the subjects its summary's citations show; the others are named apart, not claimed.
            List<Subject> uncited = kind == ConclusionKind.Diagnosed && summary.Rejection is null ? Uncited(final.Subjects, summary) : [];
            List<Subject> subjects = [.. final.Subjects.Except(uncited)];
            ConclusionDowngrade? downgrade = kind == ConclusionKind.Diagnosed ? Downgrade(problem, final.Subjects, subjects, summary) : null;
            var conclusion = new Conclusion
            {
                Kind = downgrade is null ? kind : ConclusionKind.Inconclusive,
                Problem = problem,
                Subjects = downgrade is null ? subjects : final.Subjects,
                UncitedSubjects = downgrade is null && uncited.Count > 0 ? uncited : null,
                Summary = summary,
                Downgrade = downgrade,
                DisagreesWithRules = _rulesProblem is not null && problem != _rulesProblem,
            };

            List<Alternative> alternatives = [];
            foreach (JsonObject item in (final.Root["alternatives"] as JsonArray ?? []).OfType<JsonObject>().Take(InvestigationPrompt.MaxStatements))
            {
                if (Text(item["problem"]) is { } alternative && _prompt.Problems.Contains(alternative) && Text(item["text"]) is { Length: > 0 } text)
                {
                    alternatives.Add(new Alternative
                    {
                        Problem = alternative,
                        Status = Text(item["status"]) == "ruled-out" ? AlternativeStatus.RuledOut : AlternativeStatus.Possible,
                        Reason = StatementCheck.Check(StatementKind.Inference, text, Citations(item["citations"]), _grounding),
                    });
                }
            }

            return Result(InvestigationStatus.Complete) with
            {
                Conclusion = conclusion,
                Alternatives = alternatives,
                Statements = Statements(final.Root),
                NextCapture = Recipes(final.Root),
            };
        }

        private List<Statement> Statements(JsonObject root)
        {
            List<Statement> statements = [];
            foreach (JsonObject item in (root["statements"] as JsonArray ?? []).OfType<JsonObject>().Take(InvestigationPrompt.MaxStatements))
            {
                if (Text(item["text"]) is { Length: > 0 } text)
                {
                    StatementKind statementKind = Text(item["kind"]) switch
                    {
                        "inference" => StatementKind.Inference,
                        "suggestion" => StatementKind.Suggestion,
                        _ => StatementKind.Fact,
                    };
                    statements.Add(StatementCheck.Check(statementKind, text, Citations(item["citations"]), _grounding));
                }
            }

            return statements;
        }

        private static List<CaptureRecipe> Recipes(JsonObject root)
        {
            List<CaptureRecipe> recipes = [];
            foreach (JsonObject item in (root["nextCapture"] as JsonArray ?? []).OfType<JsonObject>())
            {
                if (Text(item["id"]) is { } id && recipes.TrueForAll(r => r.Id != id) && CaptureCatalog.Create(id, Text(item["reason"]) ?? "") is { } recipe)
                {
                    recipes.Add(recipe);
                }
            }

            return recipes;
        }

        private static JsonObject? ParseAnswer(Answer answer)
        {
            if (answer.Problem is not null)
            {
                return null;
            }

            if (ParseObject(answer.Text) is not { } root || root["answer"] is not JsonObject given)
            {
                answer.Problem = "it is not a JSON object with an answer";
                return null;
            }

            if (Text(given["text"]) is not { Length: > 0 })
            {
                answer.Problem = "answer.text is empty";
                return null;
            }

            return root;
        }

        // The answer's summary is checked like any statement, as an inference, and kept when the check rejects it, so the
        // reader sees what the model said and why it does not stand.
        private Investigation Answered(JsonObject root)
        {
            var given = (JsonObject)root["answer"]!;
            return Result(InvestigationStatus.Complete) with
            {
                Answer = new InvestigationAnswer
                {
                    Summary = StatementCheck.Check(StatementKind.Inference, Text(given["text"])!, Citations(given["citations"]), _grounding),
                    CannotTell = given["cannotTell"] is JsonValue cannotTell && cannotTell.TryGetValue(out bool value) && value,
                    NextQuestions = NextQuestions(root),
                },
                Statements = Statements(root),
                NextCapture = Recipes(root),
            };
        }

        // The questions to ask next that name only what the results showed, each about a place they showed; null for none.
        // Unlike a statement they cite nothing, so they are checked against everything the model was given.
        private List<NextQuestion>? NextQuestions(JsonObject root)
        {
            List<NextQuestion> questions = [];
            foreach (JsonObject item in (root["nextQuestions"] as JsonArray ?? []).OfType<JsonObject>())
            {
                if (questions.Count == InvestigationPrompt.MaxNextQuestions)
                {
                    break;
                }

                if (Text(item["question"])?.Trim() is not { Length: > 0 and <= MostNextQuestionLength } question
                    || StatementCheck.QuestionProblem(question, _grounding) is not null
                    || questions.Exists(q => q.Question == question))
                {
                    continue;
                }

                InvestigationPlace? about = item["about"] is JsonObject place ? Shown(place) : null;
                if (item["about"] is JsonObject && about is null)
                {
                    continue;
                }

                questions.Add(new NextQuestion { Question = question, About = about });
            }

            return questions.Count == 0 ? null : questions;
        }

        // A place a result showed, in the model's words: an object, lock or method at an address, a thread, a name or an ID.
        private InvestigationPlace? Shown(JsonObject place)
        {
            PlaceKind? kind = Text(place["kind"]) switch
            {
                "object" => PlaceKind.HeapObject,
                "thread" => PlaceKind.Thread,
                "type" => PlaceKind.Type,
                "lock" => PlaceKind.Lock,
                "method" => PlaceKind.Method,
                "module" => PlaceKind.Module,
                "finding" => PlaceKind.Finding,
                "evidence" => PlaceKind.Evidence,
                _ => null,
            };
            if (kind is not { } known || Text(place["value"])?.Trim() is not { Length: > 0 } value)
            {
                return null;
            }

            GroundingFacts given = _grounding.Given;
            bool shown = known switch
            {
                PlaceKind.HeapObject or PlaceKind.Lock or PlaceKind.Method => Mentions.Addresses(value).FirstOrDefault() is { } address && given.HasAddress(address),
                PlaceKind.Thread => long.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out long id) && given.HasThread(id),
                PlaceKind.Type or PlaceKind.Module => given.HasName(value),
                _ => _grounding.Contains(value),
            };
            var about = new InvestigationPlace { Kind = known, Value = value };
            return shown && PlaceProblem(about) is null && PlaceProblem(about with { Value = _hidden.ShowText(value) }) is null ? about : null;
        }

        // The places each accepted statement of an answer names, found in what it cites with the names put back, so that
        // a link never leads to what the check did not see.
        private Investigation WithMentions(Investigation investigation, InvestigationAnswer answer)
        {
            Statement Linked(Statement statement)
            {
                if (statement.Status != StatementStatus.Accepted)
                {
                    return statement;
                }

                string[] cited = [.. statement.Citations, .. _grounding.IdsIn(statement.Text)];
                IReadOnlyList<Mention> mentions = PlaceIndex.Of(_grounding.NodesOf(cited), _hidden.ShowText).Find(statement.Text);
                return mentions.Count == 0 ? statement : statement with { Mentions = mentions };
            }

            return investigation with
            {
                Answer = answer with { Summary = Linked(answer.Summary) },
                Statements = [.. investigation.Statements.Select(Linked)],
            };
        }

        // A diagnosis stands only when it names a problem and what it is about, and the evidence it cites holds both.
        private static ConclusionDowngrade? Downgrade(string? problem, IReadOnlyList<Subject> subjects, List<Subject> cited, Statement summary)
        {
            if (problem is null)
            {
                return new ConclusionDowngrade { Code = DowngradeCode.NoProblem, Message = "The diagnosis names no problem." };
            }

            if (subjects.Count == 0)
            {
                return new ConclusionDowngrade { Code = DowngradeCode.NoSubject, Message = "The diagnosis names no thread, type, method, field, module or object." };
            }

            if (summary.Rejection is { } rejection)
            {
                return new ConclusionDowngrade { Code = DowngradeCode.SummaryRejected, Message = $"The evidence check rejected the summary: {rejection.Message}" };
            }

            return cited.Count == 0
                ? new ConclusionDowngrade
                {
                    Code = DowngradeCode.UngroundedSubject,
                    Message = $"No subject is in what the summary cites: {string.Join(", ", subjects.Select(s => $"{AnalysisJsonContext.Wire(s.Kind)} {s.Id}"))}.",
                }
                : null;
        }

        private List<Subject> Uncited(IReadOnlyList<Subject> subjects, Statement summary)
        {
            GroundingFacts facts = _grounding.FactsOf([.. summary.Citations, .. _grounding.IdsIn(summary.Text)]);
            return [.. subjects.Where(s => !Grounded(s, facts))];
        }

        private static bool Grounded(Subject subject, GroundingFacts facts) => subject.Kind switch
        {
            SubjectKind.Thread => long.TryParse(subject.Id, NumberStyles.None, CultureInfo.InvariantCulture, out long id) && facts.HasThread(id),
            SubjectKind.HeapObject => Mentions.Addresses(subject.Id).FirstOrDefault() is { } address && facts.HasAddress(address),
            _ => facts.HasName(subject.Id),
        };

        // A thread is a number; a name or an address is text. A placeholder such as "unknown" names nothing.
        private static string? SubjectId(JsonNode? item) => item switch
        {
            JsonValue value when value.TryGetValue(out long number) => number.ToString(CultureInfo.InvariantCulture),
            JsonValue value when value.TryGetValue(out string? text) && text.Trim() is { Length: > 0 } id && !Placeholders.Contains(id) => id,
            _ => null,
        };

        private static Subject? SubjectOf(string? kind, string id) => kind switch
        {
            "thread" => new Subject { Kind = SubjectKind.Thread, Id = id },
            "type" => Subject.Type(id),
            "method" => Subject.Method(id),
            "field" => Subject.Field(id),
            "module" => Subject.Module(id),
            "object" => new Subject { Kind = SubjectKind.HeapObject, Id = id },
            _ => null,
        };

        private Investigation Result(InvestigationStatus status) => new()
        {
            SchemaVersion = AnalysisReport.CurrentSchemaVersion,
            Tool = ToolInfo.Current,
            Status = status,
            Model = owner._connection.Model,
            Request = _request,
            Dump = tools.DumpName,
            RulesVerdict = _rulesVerdict,
            Steps = [.. _steps],
            Hypotheses = _hypotheses,
            Alternatives = [],
            Statements = [],
            NextCapture = [],
            Sent = new InvestigationTranscript
            {
                Messages = [.. _messages.Select(m => new TranscriptMessage { Role = RoleOf(m.Role), Text = m.Text })],
                Characters = Characters(),
                Requests = _requests,
                Carried = _carried,
            },
            Usage = _inputTokens is null && _outputTokens is null ? null : new TokenUsage { InputTokens = _inputTokens, OutputTokens = _outputTokens },
            Timing = new InvestigationTiming { ToolsMs = _toolsMs, ModelMs = _modelMs, TotalMs = owner._time.GetElapsedTime(_start).TotalMilliseconds },
        };

        private static TranscriptRole RoleOf(ChatRole role) =>
            role == ChatRole.System ? TranscriptRole.System : role == ChatRole.Assistant ? TranscriptRole.Assistant : TranscriptRole.User;

        private static long? Add(long? total, long? value) => value is null ? total : (total ?? 0) + value;
    }

    // A call is the same call when the tool and every argument given are the same, in any order.
    private static string Key(string tool, JsonObject arguments)
    {
        var sorted = new JsonObject();
        foreach (var (name, value) in arguments.Where(a => a.Value is not null).OrderBy(a => a.Key, StringComparer.Ordinal))
        {
            sorted[name] = value!.DeepClone();
        }

        return $"{tool} {sorted.ToJsonString()}";
    }

    private static JsonObject WithoutNulls(JsonObject arguments)
    {
        var given = new JsonObject();
        foreach (var (name, value) in arguments)
        {
            if (value is not null)
            {
                given[name] = value.DeepClone();
            }
        }

        return given;
    }

    // Structured output is a request, not a guarantee: some servers ignore it, so every answer is validated here.
    private static JsonObject? ParseObject(string text)
    {
        ReadOnlySpan<char> json = text.AsSpan().Trim();
        if (json.StartsWith("```", StringComparison.Ordinal))
        {
            json = json[(json.IndexOf('\n') + 1)..].TrimEnd().TrimEnd('`');
        }

        try
        {
            return JsonNode.Parse(json.ToString()) as JsonObject;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static string? Text(JsonNode? node) => node is JsonValue value && value.TryGetValue(out string? text) ? text : null;

    private static string[] Citations(JsonNode? node) => [.. (node as JsonArray ?? []).Select(Text).OfType<string>()];

    private sealed class Answer(string text, string? problem, ErrorDetail? failure)
    {
        public string Text { get; } = text;

        /// <summary>Why the answer cannot be used, as a clause for the model; null while it can.</summary>
        public string? Problem { get; set; } = problem;

        public ErrorDetail? Failure { get; } = failure;

        public static Answer Failed(ErrorCode code, string message, string? hint) => new("", null, new ErrorDetail { Code = code, Message = message, Hint = hint });
    }

    private sealed record Step(IReadOnlyList<Hypothesis> Hypotheses, Call? Next);

    private sealed record Call(string Tool, JsonObject Arguments, string? Reason);

    private sealed record Final(ConclusionKind Kind, string? Problem, IReadOnlyList<Subject> Subjects, string Text, string[] Citations, JsonObject Root);

    // A result as the model was shown it: the call, in the arguments and placeholders the model saw, and the message.
    private sealed record ShownResult(string Id, string Tool, JsonObject Arguments, string? Reason, string Text, JsonNode Node);

    // A question in the model's words, with its accepted statements and the results that hold what they cite.
    private sealed record AnsweredQuestion(string Question, InvestigationPlace? Place, Statement? Summary, IReadOnlyList<Statement> Statements, IReadOnlyList<string> Cited)
    {
        public string Text(Func<string, bool> shown) => InvestigationPrompt.Earlier(Question, Place, Summary, Statements, shown);
    }

    private sealed record Window(List<ChatMessage> Messages, string Lead, List<ShownResult> Results, CarriedConversation Carried);
}
