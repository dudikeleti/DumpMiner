import { useEffect, useRef, useState, useSyncExternalStore, type RefObject } from 'react';
import {
    Button,
    CheckboxButton,
    CheckboxField,
    Dialog,
    Disclosure,
    DisclosurePanel,
    Heading,
    Label,
    Link,
    Modal,
    ModalOverlay,
    RadioButton,
    RadioField,
    RadioGroup,
    Text,
    TextArea,
    TextField,
} from 'react-aria-components';
import { Experimental } from '../ai/measured';
import { checkModelsAgain, useAiState, type AiState } from '../ai/model-check';
import { DEFAULT_OLLAMA_MODEL, modelChoice, settingsProblem, showAiSettings, useAiSettings, type AiSettings } from '../ai/settings';
import { useExpert } from '../app/expert';
import { useNames } from '../report/names';
import { useCurrentPlace, useExplorer } from '../explore/context';
import type { AnalysisReport, Investigation, InvestigationPlace } from '../host/protocol';
import { count, plural } from '../report/format';
import {
    askPlace,
    destination,
    mentionPlace,
    namedPlaces,
    placeWords,
    samePlace,
    splitMentions,
    stepWords,
    suggestions,
    whyQuestion,
    type Mention,
    type Statement,
} from './ask-places';
import {
    EVERYTHING,
    MAX_QUESTION,
    MAX_TOOL_CALLS,
    NOTHING_MORE,
    type AskSession,
    type AskState,
    type Draft,
    type Exchange,
    type LiveStep,
    type Privacy,
} from './ask-session';
import './ask.css';

const NO_STATE: AskState = { exchanges: [], follows: false, draft: null };
const nothing = () => () => undefined;

/**
 * Ask AI: questions about the dump, or about what the views show, which a model answers by reading the dump with
 * DumpMiner's own tools. Each statement of an answer cites the results it rests on and is checked against them; the
 * names it mentions open in the views.
 */
export function AskPanel({
    session,
    report,
    heading,
    onClose,
    onEvidence,
}: {
    /** The report on screen, which names the findings a question can be about. */
    report: AnalysisReport | null;
    /** Null when the dump cannot be asked about, as when the host stopped. */
    session: AskSession | null;
    heading: RefObject<HTMLHeadingElement | null>;
    onClose: () => void;
    onEvidence: (evidenceId: string) => void;
}) {
    const state = useSyncExternalStore(session?.subscribe ?? nothing, session?.getSnapshot ?? (() => NO_STATE), session?.getSnapshot ?? (() => NO_STATE));
    const settings = useAiSettings();
    const problem = settings.on ? settingsProblem(settings) : OFF;
    const reach = useAiState(settings);
    // A model that did not answer may have been started since: the panel asks again when it opens.
    useEffect(() => {
        if (UNANSWERED.includes(reach.label)) {
            checkModelsAgain();
        }
        // Once, when the panel opens.
        // eslint-disable-next-line react-hooks/exhaustive-deps
    }, []);
    const names = useNames();
    const words = (place: InvestigationPlace | null) => placeWords(place, names, (id) => findingTitle(report, id));
    // What the next question is about: the place on screen, a place an answer named, or the whole dump.
    const [about, setAbout] = useState<About>({ choice: 'here', named: null });
    const input = useRef<HTMLTextAreaElement>(null);
    const busy = state.exchanges.at(-1)?.phase === 'asking';
    // Going on from an answer only follows its conversation: a new one would not hide the names that its later results
    // showed, and the answer's words can hold them. While a follow-up is answered, its choices stay, disabled.
    const follows = busy || (session?.follows(modelChoice(settings)) ?? false);
    const last = state.exchanges.findLast((e) => e.phase === 'done' && e.investigation?.answer != null);
    const askAbout = (place: InvestigationPlace) => {
        setAbout({ choice: 'named', named: place });
        input.current?.focus();
    };
    const askWhy = (text: string) => {
        session?.followUp(whyQuestion(text), null);
    };
    const askNext = (question: string, place: InvestigationPlace | null) => {
        session?.followUp(question, place);
    };
    return (
        <aside className="ask" aria-labelledby="ask-title">
            <div className="ask-head">
                <h2 id="ask-title" ref={heading} tabIndex={-1}>
                    Ask AI
                </h2>
                <Button className="react-aria-Button quiet" onPress={onClose}>
                    Close
                </Button>
            </div>
            <Experimental />
            {session === null ? (
                <p className="mute">The host stopped, so the dump cannot be asked about. Open the dump again.</p>
            ) : (
                <>
                    {state.exchanges.map((exchange) => (
                        <ExchangeView
                            key={exchange.id}
                            exchange={exchange}
                            session={session}
                            read={state.exchanges.flatMap((e) => e.steps)}
                            words={words}
                            onEvidence={onEvidence}
                            follow={problem === null && follows && exchange === last ? { busy, onAbout: askAbout, onWhy: askWhy, onAsk: askNext } : null}
                        />
                    ))}
                    {/* A question that just failed says what is wrong with its own actions; the model's state would say it again. */}
                    {problem === null && state.exchanges.at(-1)?.error == null && <Reach state={reach} />}
                    {problem === null ? (
                        <Composer session={session} state={state} settings={settings} about={about} onAbout={setAbout} input={input} words={words} />
                    ) : (
                        <div className="box">
                            {/* Ask AI needs AI help: with it off, that comes first. */}
                            <p>
                                {problem === OFF ? <strong>{OFF} </strong> : null}A language model answers questions about this dump by reading it with
                                DumpMiner&apos;s own tools, as you would. {problem === OFF ? 'Turn it on and choose a model first.' : problem}
                            </p>
                            <Button onPress={() => showAiSettings(true)}>Set up AI help</Button>
                        </div>
                    )}
                    <PreviewDialog session={session} draft={state.draft} words={words} />
                </>
            )}
        </aside>
    );
}

/**
 * Asks a question with the AI settings: as a follow-up when the conversation has their model, else as a new
 * conversation, first shown before it goes to a service on the internet.
 */
export function askWith(session: AskSession, settings: AiSettings, question: string, place: InvestigationPlace | null): void {
    const model = modelChoice(settings);
    if (session.follows(model)) {
        session.followUp(question, place);
    } else if (settings.place === 'openai') {
        session.prepare(question, place, model, NOTHING_MORE);
    } else {
        session.ask(question, place, model, EVERYTHING);
    }
}

/** The title of the check that found a finding of the report. */
function findingTitle(report: AnalysisReport | null, findingId: string): string | undefined {
    const finding = report?.findings.find((f) => f.id === findingId);
    return finding === undefined ? undefined : (report?.rules.find((r) => r.ruleId === finding.ruleId)?.title ?? undefined);
}

/** What the Ask AI panel says first while AI help is off. */
const OFF = 'AI help is off.';

/** What the check found when the place did not answer or lacked what it needs, which may have changed since. */
const UNANSWERED: readonly string[] = ['not answering', 'no key', 'no model'];

/** Says, before a question is asked, when the model cannot answer it: what is wrong and how to fix it. */
function Reach({ state }: { state: AiState }) {
    if (state.ready || state.problem === null) {
        return state.label === 'checking…' ? (
            <p className="small mute" role="status">
                Checking that the model answers…
            </p>
        ) : null;
    }

    return (
        <div className="banner error" role="status">
            <p>{state.problem} Until then, questions fail.</p>
            <div className="setup-actions">
                <Button className="react-aria-Button quiet" onPress={checkModelsAgain}>
                    Check again
                </Button>
                <Button className="react-aria-Button quiet" onPress={() => showAiSettings(true)}>
                    AI help settings
                </Button>
            </div>
        </div>
    );
}

/** Where the question goes, in words, before it is asked. */
function goesTo(settings: AiSettings): string {
    const name = settings.model.trim() === '' ? DEFAULT_OLLAMA_MODEL : settings.model.trim();
    switch (settings.place) {
        case 'ollama':
            return `${name}, in Ollama on this machine. Nothing leaves this machine.`;
        case 'local':
            return `${name}, on the server at ${settings.endpoint.trim()}. Nothing leaves this machine.`;
        case 'openai':
            return `${name}, at api.openai.com, a service on the internet.`;
    }
}

/** What the next question is about: the place on screen, a place an answer named, or the whole dump. */
interface About {
    readonly choice: 'here' | 'named' | 'whole';
    /** The place an answer named that the user chose to ask about next; null before they chose one. */
    readonly named: InvestigationPlace | null;
}

function Composer({
    session,
    state,
    settings,
    about,
    onAbout,
    input,
    words,
}: {
    session: AskSession;
    state: AskState;
    settings: AiSettings;
    about: About;
    onAbout: (about: About) => void;
    input: RefObject<HTMLTextAreaElement | null>;
    words: (place: InvestigationPlace | null) => string;
}) {
    const current = askPlace(useCurrentPlace() ?? { tab: 'report' });
    const [question, setQuestion] = useState('');
    // A named place that is the one on screen is offered once, as the place on screen.
    const named = samePlace(about.named, current) ? null : about.named;
    const choice: About['choice'] =
        about.choice === 'named' ? (named === null ? 'here' : 'named') : about.choice === 'here' && current === null ? 'whole' : about.choice;
    const place = choice === 'whole' ? null : choice === 'named' ? named : current;
    const model = modelChoice(settings);
    const follows = session.follows(model);
    const internet = settings.place === 'openai';
    const busy = state.exchanges.at(-1)?.phase === 'asking';
    const ask = (text: string) => {
        askWith(session, settings, text, place);
        setQuestion('');
    };
    const last = state.exchanges.at(-1);
    return (
        <section className="ask-compose" aria-label="Ask a question">
            {current === null && named === null ? (
                <p className="small">
                    Your next question is about <b>the whole dump</b>. To ask about an object, a type&apos;s objects, a thread or a module, open it in a view,
                    or choose one an answer names.
                </p>
            ) : (
                <RadioGroup className="about" value={choice} onChange={(value) => onAbout({ choice: value as About['choice'], named: about.named })}>
                    <Label>Your next question is about</Label>
                    {current !== null && (
                        <RadioField value="here" className="place">
                            <RadioButton>
                                <span className="mark" aria-hidden="true" />
                                {words(current)}
                            </RadioButton>
                        </RadioField>
                    )}
                    {named !== null && (
                        <RadioField value="named" className="place">
                            <RadioButton>
                                <span className="mark" aria-hidden="true" />
                                {words(named)}, from the answer
                            </RadioButton>
                        </RadioField>
                    )}
                    <RadioField value="whole" className="place">
                        <RadioButton>
                            <span className="mark" aria-hidden="true" />
                            the whole dump
                        </RadioButton>
                    </RadioField>
                </RadioGroup>
            )}
            <ul className="plain suggestions" aria-label="Suggested questions">
                {suggestions(place).map((text) => (
                    <li key={text}>
                        <Button className="react-aria-Button suggestion" isDisabled={busy} onPress={() => ask(text)}>
                            {text}
                        </Button>
                    </li>
                ))}
            </ul>
            <TextField className="field" value={question} onChange={setQuestion} maxLength={MAX_QUESTION}>
                <Label>Or your own question</Label>
                <TextArea
                    ref={input}
                    rows={2}
                    onKeyDown={(event) => {
                        if (event.key === 'Enter' && !event.shiftKey && !busy && question.trim() !== '') {
                            event.preventDefault();
                            ask(question);
                        }
                    }}
                />
                <Text slot="description" className="small mute">
                    Enter asks; Shift+Enter starts a new line.
                </Text>
            </TextField>
            <div className="ask-actions">
                <Button isDisabled={busy || question.trim() === ''} onPress={() => ask(question)}>
                    Ask
                </Button>
                {state.exchanges.length > 0 && (
                    <Button className="react-aria-Button quiet" isDisabled={busy} onPress={() => session.restart()}>
                        New conversation
                    </Button>
                )}
            </div>
            <p className="small mute">
                Asks {goesTo(settings)}{' '}
                {follows
                    ? internet
                        ? 'Follows the conversation above, with what you chose to send for its first question, without another preview.'
                        : 'Follows the conversation above: the model remembers it.'
                    : last === undefined || last.phase === 'asking'
                      ? internet
                          ? 'You see exactly what is sent before anything is.'
                          : ''
                      : last.phase === 'done'
                        ? 'Starts a new conversation, because the AI settings changed.'
                        : 'Starts a new conversation, because the last question was not answered.'}
            </p>
        </section>
    );
}

const GROUPS = [
    { kind: 'fact', title: 'What the results show', note: null },
    {
        kind: 'inference',
        title: 'What the model concludes from them',
        note: 'An opinion: the check proves where its names come from, not that its reasoning is right.',
    },
    { kind: 'suggestion', title: 'What to check or change next', note: 'Advice to review, not a command to run.' },
] as const;

/** How the latest answer leads on: a question about a place it names, or why it says what it says. */
interface Follow {
    /** Whether a question is being answered, so that no other can be asked. */
    readonly busy: boolean;
    readonly onAbout: (place: InvestigationPlace) => void;
    readonly onWhy: (statementText: string) => void;
    readonly onAsk: (question: string, place: InvestigationPlace | null) => void;
}

function ExchangeView({
    exchange,
    session,
    read,
    words,
    onEvidence,
    follow,
}: {
    exchange: Exchange;
    session: AskSession;
    /** Every result of the conversation, which a statement can cite. */
    read: readonly LiveStep[];
    words: (place: InvestigationPlace | null) => string;
    onEvidence: (evidenceId: string) => void;
    /** Null for an answer the conversation has moved on from. */
    follow: Follow | null;
}) {
    const expert = useExpert();
    const [showSent, setShowSent] = useState(false);
    const investigation = exchange.investigation;
    const answer = exchange.phase === 'done' ? investigation?.answer : null;
    return (
        <article className="exchange" aria-label={`“${exchange.question}”`}>
            <p className="asked">
                <span className="small mute">About {words(exchange.place)}</span>
                <br />
                <b>{exchange.question}</b>
            </p>
            {exchange.phase === 'asking' ? (
                <>
                    <Steps steps={exchange.steps} />
                    <div className="note-wait">
                        <p role="status">
                            {exchange.asking === null
                                ? 'Reading the dump…'
                                : `Waiting for ${investigation?.model.name ?? 'the model'}${exchange.asking > 1 ? ` (request ${String(exchange.asking)})` : ''}…`}
                        </p>
                        <Button className="react-aria-Button quiet" onPress={() => session.stop()}>
                            Stop
                        </Button>
                    </div>
                </>
            ) : (
                exchange.steps.length > 0 && (
                    <Disclosure className="read">
                        <Button slot="trigger" className="react-aria-Button link">
                            {readWords(exchange)}
                        </Button>
                        <DisclosurePanel>
                            <Steps steps={exchange.steps} label={exchange.reached === exchange.steps.length ? 'What the model read' : 'What DumpMiner read'} />
                        </DisclosurePanel>
                    </Disclosure>
                )
            )}
            {exchange.phase === 'stopped' && <p className="small mute">Stopped. The answer, if any, was not kept.</p>}
            {investigation?.sent.carried != null && <p className="small mute carried">{carriedWords(investigation.sent.carried)}</p>}
            {exchange.error !== null && (
                <div className="banner error" role="alert">
                    <p>{exchange.error.message}</p>
                    {exchange.error.hint !== null && <p className="small">{exchange.error.hint}</p>}
                    <div className="setup-actions">
                        <Button className="react-aria-Button quiet" onPress={checkModelsAgain}>
                            Check again
                        </Button>
                        <Button className="react-aria-Button quiet" onPress={() => showAiSettings(true)}>
                            AI help settings
                        </Button>
                    </div>
                </div>
            )}
            {answer != null && investigation !== null && (
                <Answer investigation={investigation} answer={answer} steps={read} onEvidence={onEvidence} follow={follow} />
            )}
            {answer != null && investigation !== null && follow !== null && (
                <KeepInvestigating questions={answer.nextQuestions ?? []} places={namedPlaces(investigation, exchange.place)} words={words} follow={follow} />
            )}
            {investigation !== null && (
                <div className="note-actions">
                    <Button className="react-aria-Button link" onPress={() => setShowSent(true)}>
                        What was sent
                    </Button>
                    {(expert || !investigation.model.isLocal) && investigation.usage !== null && (
                        <span className="small mute">
                            <span className="mono">
                                {investigation.usage.inputTokens ?? '?'} tokens in, {investigation.usage.outputTokens ?? '?'} out
                            </span>
                            {!investigation.model.isLocal && ', which the service charges for'}
                        </span>
                    )}
                </div>
            )}
            {investigation !== null && <SentDialog investigation={investigation} isOpen={showSent} onOpenChange={setShowSent} />}
        </article>
    );
}

/**
 * What was read for a question. DumpMiner runs the calls; only the results of a request the model answered are known to
 * have reached it, so a failed or stopped question says how many did.
 */
function readWords(exchange: Exchange): string {
    const all = exchange.steps.length;
    if (exchange.reached === all) {
        return `What the model read: ${plural(all, 'result')}`;
    }

    return exchange.reached === 0
        ? `What DumpMiner read: ${plural(all, 'result')}, none of which reached the model`
        : `What DumpMiner read: ${plural(all, 'result')}, ${count(exchange.reached)} of which reached the model`;
}

function Steps({ steps, label = 'What the model read' }: { steps: readonly LiveStep[]; label?: string }) {
    const names = useNames();
    return (
        <ol className="plain steps" aria-label={label}>
            {steps.map((step) => (
                <li key={step.observationId} className={step.result === null ? 'running' : step.result.error === null ? 'read' : 'failed'}>
                    <span className="step-mark" aria-hidden="true">
                        {step.result === null ? '…' : step.result.error === null ? '✓' : '✗'}
                    </span>{' '}
                    {stepWords(step.tool, step.arguments, names)}
                    {step.result === null && <span className="visually-hidden"> (reading)</span>}
                    {step.result?.error != null && <span className="small"> (failed: {step.result.error})</span>}
                    {step.result?.truncated === true && <span className="small mute"> (cut to fit)</span>}
                    {step.reason !== null && <span className="small mute reason">{step.reason}</span>}
                </li>
            ))}
        </ol>
    );
}

type Answered = NonNullable<Investigation['answer']>;

function Answer({
    investigation,
    answer,
    steps,
    onEvidence,
    follow,
}: {
    investigation: Investigation;
    answer: Answered;
    steps: readonly LiveStep[];
    onEvidence: (evidenceId: string) => void;
    follow: Follow | null;
}) {
    const expert = useExpert();
    const summary = answer.summary;
    const accepted = investigation.statements.filter((s) => s.status === 'accepted');
    const rejected = investigation.statements.filter((s) => s.status === 'rejected');
    return (
        <section className="answer" aria-label="Answer">
            {summary.status === 'accepted' ? (
                <p className="answer-text">
                    <Mentioned statement={summary} onEvidence={onEvidence} /> <Rests statement={summary} steps={steps} />{' '}
                    <Why statement={summary} follow={follow} />
                </p>
            ) : (
                <div className="banner">
                    <p className="struck">{summary.text}</p>
                    <p className="small">
                        Rejected by the evidence check: {summary.rejection?.message ?? 'the check failed'}
                        {expert && summary.rejection !== null && <span className="mono"> ({summary.rejection.code})</span>} Do not rely on this answer.
                    </p>
                </div>
            )}
            {summary.status === 'accepted' && summary.kind !== 'fact' && (
                <p className="small mute">{summary.kind === 'inference' ? GROUPS[1].note : GROUPS[2].note}</p>
            )}
            {answer.cannotTell && (
                <p>
                    <b>This dump cannot tell.</b>
                    {investigation.nextCapture.length > 0 && ' What to capture next time:'}
                </p>
            )}
            {investigation.nextCapture.length > 0 && (
                <ul className="plain capture">
                    {investigation.nextCapture.map((recipe) => (
                        <li key={recipe.id}>
                            <b>{recipe.title}</b>: {recipe.reason}
                            {recipe.commands.map((c, i) => (
                                <code key={i} className="command">
                                    {c.platform === 'any' ? '' : `${c.platform}: `}
                                    {c.command}
                                </code>
                            ))}
                        </li>
                    ))}
                </ul>
            )}
            {GROUPS.map(({ kind, title, note }) => {
                const statements = accepted.filter((s) => s.kind === kind);
                return (
                    statements.length > 0 && (
                        <section key={kind} className="note-group">
                            <h3>{title}</h3>
                            {note !== null && <p className="small mute">{note}</p>}
                            <ul className="plain">
                                {statements.map((statement, i) => (
                                    <li key={i}>
                                        <Mentioned statement={statement} onEvidence={onEvidence} /> <Rests statement={statement} steps={steps} />{' '}
                                        <Why statement={statement} follow={follow} />
                                    </li>
                                ))}
                            </ul>
                        </section>
                    )
                );
            })}
            {rejected.length > 0 && (
                <Disclosure className="rejected">
                    <Button slot="trigger" className="react-aria-Button link">
                        {plural(rejected.length, 'statement')} rejected by the evidence check
                    </Button>
                    <DisclosurePanel>
                        <p className="small mute">Shown so you can see what the model got wrong. Do not rely on them.</p>
                        <ul className="plain">
                            {rejected.map((statement, i) => (
                                <li key={i}>
                                    <span className="struck">{statement.text}</span>{' '}
                                    <span className="small">
                                        Rejected: {statement.rejection?.message ?? 'the check failed'}
                                        {expert && statement.rejection !== null && <span className="mono"> ({statement.rejection.code})</span>}
                                    </span>
                                </li>
                            ))}
                        </ul>
                    </DisclosurePanel>
                </Disclosure>
            )}
            <p className="small mute">
                DumpMiner checked that the addresses, threads and names in each statement are in the results it cites. The verdict and the findings are the
                checks&apos; own and do not depend on the model.
            </p>
        </section>
    );
}

/**
 * A statement, with each name it mentions linked to its place in the views and marked as what the AI cited: the evidence
 * check found each in the results the statement rests on, which follow it.
 */
function Mentioned({ statement, onEvidence }: { statement: Statement | Answered['summary']; onEvidence: (evidenceId: string) => void }) {
    return (
        <>
            {splitMentions(statement.text, statement.status === 'accepted' ? statement.mentions : null).map((part, i) =>
                typeof part === 'string' ? (
                    part
                ) : (
                    <mark key={i} className="ai-mark">
                        <MentionLink mention={part} onEvidence={onEvidence} />
                    </mark>
                ),
            )}
        </>
    );
}

function MentionLink({ mention, onEvidence }: { mention: Mention; onEvidence: (evidenceId: string) => void }) {
    const explorer = useExplorer();
    const to = mentionPlace(mention);
    const mono = mention.kind === 'object' || mention.kind === 'lock' || mention.kind === 'type' || mention.kind === 'method' || mention.kind === 'module';
    if (mention.kind === 'evidence') {
        return (
            <Link className="go" onPress={() => onEvidence(mention.value)}>
                {mention.text}
            </Link>
        );
    }

    if (to === null || explorer === null) {
        return <span className={mono ? 'mono' : undefined}>{mention.text}</span>;
    }

    return (
        <Link className={mono ? 'go mono' : 'go'} onPress={() => explorer.go(to)}>
            {mention.text}
        </Link>
    );
}

/** Asks the model why it said what an accepted statement of the latest answer says. */
function Why({ statement, follow }: { statement: Statement | Answered['summary']; follow: Follow | null }) {
    if (follow === null) {
        return null;
    }

    return (
        <Button
            className="react-aria-Button link why"
            isDisabled={follow.busy}
            aria-label={`Why? ${statement.text}`}
            onPress={() => follow.onWhy(statement.text)}
        >
            Why?
        </Button>
    );
}

type NextQuestion = NonNullable<Answered['nextQuestions']>[number];

/** What the latest answer leads on to: the questions the model suggests asking next, and the places it names, each a choice of what the next question is about. */
function KeepInvestigating({
    questions,
    places,
    words,
    follow,
}: {
    questions: readonly NextQuestion[];
    places: readonly InvestigationPlace[];
    words: (place: InvestigationPlace | null) => string;
    follow: Follow;
}) {
    if (questions.length === 0 && places.length === 0) {
        return null;
    }

    return (
        <section className="keep" aria-label="Keep investigating">
            {questions.length > 0 && (
                <>
                    <p className="small mute">Questions the model suggests asking next, each asked at once:</p>
                    <ul className="plain next-questions">
                        {questions.map((next) => (
                            <li key={next.question}>
                                <Button
                                    className="react-aria-Button suggestion"
                                    isDisabled={follow.busy}
                                    onPress={() => follow.onAsk(next.question, next.about)}
                                >
                                    {next.question}
                                </Button>
                                <span className="small mute"> About {words(next.about)}.</span>
                            </li>
                        ))}
                    </ul>
                </>
            )}
            {places.length > 0 && (
                <>
                    <p className="small mute">Ask next about a place this answer names:</p>
                    <ul className="plain places">
                        {places.map((place) => (
                            <li key={`${place.kind} ${place.value}`}>
                                <Button className="react-aria-Button suggestion" isDisabled={follow.busy} onPress={() => follow.onAbout(place)}>
                                    {words(place)}
                                </Button>
                            </li>
                        ))}
                    </ul>
                </>
            )}
        </section>
    );
}

/** What a statement rests on: the results it cites, in words. */
function Rests({ statement, steps }: { statement: Statement | Answered['summary']; steps: readonly LiveStep[] }) {
    const names = useNames();
    if (statement.citations.length === 0) {
        return null;
    }

    const words = statement.citations.map((id) => {
        const step = steps.find((s) => s.observationId === id);
        return step === undefined ? id : `${id}, ${stepWords(step.tool, step.arguments, names).toLowerCase()}`;
    });
    return <span className="small mute rests">(rests on {words.join('; ')})</span>;
}

type Carried = NonNullable<Investigation['sent']['carried']>;

/** What went on with a question when its conversation had run out of room. */
export function carriedWords(carried: Carried): string {
    const answers =
        carried.questions === 0
            ? 'none of the earlier answers, since none had a statement the evidence check accepted'
            : `what the evidence check accepted of ${plural(carried.questions, 'earlier answer')}`;
    const older = carried.questionsLeftOut === 0 ? '' : ` (${plural(carried.questionsLeftOut, 'older question')} left out)`;
    const shown = carried.results.length === 0 ? '' : `, and ${carried.results.join(', ')} shown again`;
    const dropped = carried.dropped.length === 0 ? '' : ` The model can no longer cite ${carried.dropped.join(', ')}.`;
    return `The conversation had run out of room, so this question went on in a new one with ${answers}${older}${shown}.${dropped}`;
}

/** Exactly what went to the model in the conversation so far: every message, and where it went. */
function SentText({ investigation }: { investigation: Investigation }) {
    const { sent, model, request } = investigation;
    return (
        <>
            {investigation.status === 'not-sent' ? (
                <p className="small">
                    {count(sent.characters)} characters in the first request to {model.name}, {destination(model)}.
                    {!model.isLocal && <b> This text leaves this machine.</b>}
                </p>
            ) : (
                <p className="small">
                    {count(sent.characters)} characters in {plural(sent.requests, 'request')} to {model.name}, {destination(model)}.
                    {!model.isLocal && <b> This text left this machine.</b>}
                </p>
            )}
            {sent.carried !== null && <p className="small">{carriedWords(sent.carried)} The messages below are those of the new window.</p>}
            <ul className="small">
                <li>Exception messages: {request.includeExceptionMessages ? 'sent' : 'withheld'}.</li>
                <li>File paths: {request.includePaths ? 'sent as they are' : 'each one replaced by <path>'}.</li>
                <li>Text of strings and contents of arrays: {request.includeObjectContents ? 'sent' : 'withheld'}.</li>
                <li>Never sent: the dump itself, and the paths of the dump and the DAC.</li>
            </ul>
            {sent.messages.map((message, i) => (
                <section key={i} aria-label={`Message ${String(i + 1)}`}>
                    <h3>{message.role === 'system' ? 'Instructions to the model' : message.role === 'assistant' ? "The model's reply" : 'From DumpMiner'}</h3>
                    {/* Focusable, so a keyboard can scroll it. */}
                    <pre className="sent" tabIndex={0}>
                        {message.text}
                    </pre>
                </section>
            ))}
        </>
    );
}

function SentDialog({ investigation, isOpen, onOpenChange }: { investigation: Investigation; isOpen: boolean; onOpenChange: (isOpen: boolean) => void }) {
    return (
        <ModalOverlay className="drawer-overlay" isDismissable isOpen={isOpen} onOpenChange={onOpenChange}>
            <Modal className="drawer">
                <Dialog className="drawer-dialog">
                    <div className="drawer-head">
                        <Heading slot="title">What was sent</Heading>
                        <Button slot="close" className="react-aria-Button quiet">
                            Close
                        </Button>
                    </div>
                    <SentText investigation={investigation} />
                </Dialog>
            </Modal>
        </ModalOverlay>
    );
}

const CHOICES: readonly { key: keyof Privacy; label: string; description: string }[] = [
    {
        key: 'includeExceptionMessages',
        label: 'Also send exception messages',
        description: 'Text from the process’s memory: it can hold personal data or secrets.',
    },
    {
        key: 'includeObjectContents',
        label: 'Also send the text of strings and the contents of arrays',
        description: 'What the objects the model reads hold: it can hold passwords, keys and personal data.',
    },
    {
        key: 'includePaths',
        label: 'Also send file paths',
        description: 'They can hold user and machine names. Send them when a path is the point, such as a file that was not found.',
    },
];

/** Before the first question of a conversation goes to a service on the internet: where, exactly what, and what else may go. */
function PreviewDialog({ session, draft, words }: { session: AskSession; draft: Draft | null; words: (place: InvestigationPlace | null) => string }) {
    const preview = draft?.preview ?? null;
    const ready = draft?.phase === 'preview' && preview !== null;
    return (
        <ModalOverlay
            className="drawer-overlay"
            isDismissable
            isOpen={draft !== null}
            onOpenChange={(isOpen) => {
                if (!isOpen) {
                    session.discardDraft();
                }
            }}
        >
            <Modal className="drawer">
                <Dialog className="drawer-dialog preview">
                    {draft !== null && (
                        <>
                            <div className="drawer-head">
                                <Heading slot="title">Before anything is sent</Heading>
                                <Button slot="close" className="react-aria-Button quiet">
                                    Cancel
                                </Button>
                            </div>
                            <p>
                                “{draft.question}” about {words(draft.place)}.
                            </p>
                            {preview !== null && (
                                <div className={preview.model.isLocal ? 'box' : 'banner'} role="note">
                                    <p>
                                        To <b>{preview.model.name}</b>, {destination(preview.model)}.
                                    </p>
                                    <p className="small">
                                        {preview.model.isLocal
                                            ? 'Nothing leaves this machine.'
                                            : `The text below leaves this machine. Then the model asks for up to ${String(MAX_TOOL_CALLS)} more results of DumpMiner's tools, and each goes too, with the same choices below; so do the follow-up questions of this conversation, without another preview. What was sent lists everything afterwards.`}
                                    </p>
                                </div>
                            )}
                            {draft.phase === 'failed' && draft.error !== null && (
                                <div className="banner error" role="alert">
                                    <p>{draft.error.message}</p>
                                    {draft.error.hint !== null && <p className="small">{draft.error.hint}</p>}
                                    <Button className="react-aria-Button link" onPress={() => showAiSettings(true)}>
                                        Change the AI settings
                                    </Button>
                                </div>
                            )}
                            <div className="choices">
                                {CHOICES.map(({ key, label, description }) => (
                                    <CheckboxField
                                        key={key}
                                        className="check"
                                        isSelected={draft.privacy[key]}
                                        onChange={(on) => {
                                            session.setDraftPrivacy({ [key]: on });
                                        }}
                                    >
                                        <CheckboxButton>
                                            <span className="mark" aria-hidden="true" />
                                            {label}
                                        </CheckboxButton>
                                        <Text slot="description" className="small mute">
                                            {description}
                                        </Text>
                                    </CheckboxField>
                                ))}
                            </div>
                            <div className="preview-actions">
                                <Button isDisabled={!ready} onPress={() => session.send()}>
                                    Send
                                </Button>
                                <span className="small mute" role="status">
                                    {draft.phase === 'preparing' ? 'Preparing what would be sent…' : ''}
                                </span>
                            </div>
                            {preview !== null && (
                                <section aria-labelledby="what-is-sent" className={ready ? undefined : 'stale'}>
                                    <h3 id="what-is-sent">Exactly what will be sent first</h3>
                                    <SentText investigation={preview} />
                                </section>
                            )}
                        </>
                    )}
                </Dialog>
            </Modal>
        </ModalOverlay>
    );
}

export type { InvestigationPlace };
