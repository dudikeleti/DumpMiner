import { useState, useSyncExternalStore } from 'react';
import { Button, Dialog, Heading, Modal, ModalOverlay } from 'react-aria-components';
import { useExpert } from '../app/expert';
import type { AnalysisReport, Explanation, Statement } from '../host/protocol';
import { evidenceTitle, type OpenEvidence } from '../report/Evidence';
import { count, plural } from '../report/format';
import { useAi, useHighlight } from './context';
import { targetKey, type AiNotes, type Note, type NotesState, type NoteState, type NoteTarget } from './notes';
import { modelChoice, settingsProblem, showAiSettings } from './settings';

type Open = (open: OpenEvidence) => void;

const NO_NOTES: NotesState = { draft: null, notes: new Map() };
const nothing = () => () => undefined;

const useNotes = (notes: AiNotes | undefined): NotesState =>
    useSyncExternalStore(notes?.subscribe ?? nothing, notes?.getSnapshot ?? (() => NO_NOTES), notes?.getSnapshot ?? (() => NO_NOTES));

/** Asks a model about `target`: first the preview of what would be sent. Shown only with AI notes on. */
export function ExplainButton({ target, children }: { target: NoteTarget; children: string }) {
    const ai = useAi();
    if (ai?.settings.on !== true) {
        return null;
    }

    const { notes, settings } = ai;
    return (
        <Button
            className="react-aria-Button quiet ask"
            onPress={() => {
                if (settingsProblem(settings) === null) {
                    notes.ask(target, modelChoice(settings));
                } else {
                    showAiSettings(true);
                }
            }}
        >
            {children}
        </Button>
    );
}

/** The note about `target`, in the margin of what it explains, once one was sent. */
export function NoteSlot({ target, report, onOpen }: { target: NoteTarget; report: AnalysisReport; onOpen: Open }) {
    const ai = useAi();
    const { notes } = useNotes(ai?.notes);
    const note = notes.get(targetKey(target));
    if (ai === null || note === undefined) {
        return null;
    }

    return (
        <MarginNote
            note={note}
            report={report}
            onOpen={onOpen}
            onDismiss={() => {
                ai.notes.dismiss(target);
            }}
        />
    );
}

/** Where the model is, in words: whether what is sent leaves this machine. */
export function destination(model: Explanation['model']): string {
    const host = hostOf(model.endpoint);
    if (model.isLocal) {
        return model.provider === 'ollama' ? 'Ollama on this machine' : `a server on this machine (${host})`;
    }

    return `${host}, a service on the internet`;
}

function hostOf(endpoint: string): string {
    try {
        return new URL(endpoint).host;
    } catch {
        return endpoint;
    }
}

const GROUPS = [
    { kind: 'fact', title: 'What the evidence shows', note: null },
    {
        kind: 'inference',
        title: 'What the model concludes from it',
        note: 'An opinion, not a finding: the check proves where its names come from, not that its reasoning is right.',
    },
    { kind: 'suggestion', title: 'What to check or change next', note: 'Advice to review, not a command to run.' },
] as const;

function MarginNote({ note, report, onOpen, onDismiss }: { note: Note; report: AnalysisReport; onOpen: Open; onDismiss: () => void }) {
    const state = useSyncExternalStore(note.subscribe, note.getSnapshot, note.getSnapshot);
    const expert = useExpert();
    const [showSent, setShowSent] = useState(false);
    const explanation = state.answer ?? state.preview;
    const model = explanation?.model;
    const failed = state.phase === 'failed' ? state.error : state.answer?.status === 'failed' ? state.answer.error : null;
    const accepted = state.answer?.status === 'complete' ? state.answer.statements.filter((s) => s.status === 'accepted') : [];
    const rejected = state.answer?.status === 'complete' ? state.answer.statements.filter((s) => s.status === 'rejected') : [];
    return (
        // A note, not a landmark: it sits inside the part of the report it explains.
        <div className="note" role="note" aria-label={`AI note on ${subject(state, report)}`}>
            <p className="small meta">
                <b>AI note</b> on {subject(state, report)}
                {model !== undefined && (
                    <>
                        {' · '}
                        {model.name}, {destination(model)}
                    </>
                )}
                {expert && state.answer?.usage != null && (
                    <span className="mono">
                        {' · '}
                        {state.answer.usage.inputTokens ?? '?'} tokens in, {state.answer.usage.outputTokens ?? '?'} out
                    </span>
                )}
            </p>
            {state.phase === 'asking' && (
                <div className="note-wait">
                    <p role="status">
                        Asking {model?.name ?? 'the model'}…{model?.isLocal === true && ' A model on this machine can take minutes.'}
                    </p>
                    <Button className="react-aria-Button quiet" onPress={() => note.stop()}>
                        Stop
                    </Button>
                </div>
            )}
            {state.phase === 'stopped' && <p className="small mute">Stopped. The model&apos;s answer, if any, was not kept.</p>}
            {failed != null && (
                <div className="banner error" role="alert">
                    <p>{failed.message}</p>
                    {failed.hint !== null && <p className="small">{failed.hint}</p>}
                </div>
            )}
            {state.answer?.status === 'complete' && (
                <>
                    {GROUPS.map(({ kind, title, note: caveat }) => {
                        const statements = accepted.filter((s) => s.kind === kind);
                        return (
                            statements.length > 0 && (
                                <section key={kind} className="note-group">
                                    <h3>{title}</h3>
                                    {caveat !== null && <p className="small mute">{caveat}</p>}
                                    <ul className="plain">
                                        {statements.map((statement, i) => (
                                            <li key={i}>
                                                {statement.text} <Citations statement={statement} report={report} onOpen={onOpen} />
                                            </li>
                                        ))}
                                    </ul>
                                </section>
                            )
                        );
                    })}
                    {accepted.length === 0 && <p>Every statement the model made failed the evidence check.</p>}
                    {rejected.length > 0 && (
                        <section className="note-group rejected">
                            <h3>Rejected by the evidence check</h3>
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
                        </section>
                    )}
                    <p className="small mute">
                        Each statement above cites the report&apos;s evidence, and DumpMiner checked that the names, threads and addresses in it are in what it
                        cites. The verdict and the findings are the checks&apos; own and do not depend on the model.
                    </p>
                </>
            )}
            <div className="note-actions">
                {state.answer !== null && (
                    <Button className="react-aria-Button link" onPress={() => setShowSent(true)}>
                        What was sent
                    </Button>
                )}
                <Button className="react-aria-Button link" onPress={onDismiss}>
                    Dismiss
                </Button>
            </div>
            {state.answer !== null && <SentDialog explanation={state.answer} isOpen={showSent} onOpenChange={setShowSent} title="What was sent" />}
        </div>
    );
}

/** What the note is about, in words. */
function subject(state: NoteState, report: AnalysisReport): string {
    const question = state.answer?.request.question ?? (state.options.question.trim() === '' ? null : state.options.question.trim());
    if (question !== null) {
        return `“${question}”`;
    }

    if (state.target.kind === 'verdict') {
        return 'the verdict';
    }

    const { findingId } = state.target;
    const finding = report.findings.find((f) => f.id === findingId);
    return report.rules.find((r) => r.ruleId === finding?.ruleId)?.title ?? findingId;
}

function Citations({ statement, report, onOpen }: { statement: Statement; report: AnalysisReport; onOpen: Open }) {
    return (
        <span className="cites">
            {statement.citations.map((id) => (
                <Citation key={id} id={id} report={report} onOpen={onOpen} />
            ))}
        </span>
    );
}

interface Cited {
    readonly label: string;
    readonly evidenceIds: readonly string[];
    readonly open: OpenEvidence | null;
}

/** What a citation names in the report: a piece of evidence, a finding or a rule. */
export function resolveCitation(id: string, report: AnalysisReport): Cited {
    const key = id.trim().toUpperCase();
    const evidence = report.evidence[key];
    if (evidence !== undefined) {
        const finding = report.findings.find((f) => f.evidenceIds.includes(key));
        return { label: evidenceTitle(evidence), evidenceIds: [key], open: { evidenceId: key, findingId: finding?.id ?? null } };
    }

    const finding = report.findings.find((f) => f.id === key);
    if (finding !== undefined) {
        const evidenceIds = [...new Set([...finding.evidenceIds, ...finding.message.arguments.flatMap((a) => (a.evidenceId == null ? [] : [a.evidenceId]))])];
        const first = evidenceIds.find((e) => e in report.evidence);
        return {
            label: report.rules.find((r) => r.ruleId === finding.ruleId)?.title ?? key,
            evidenceIds,
            open: first === undefined ? null : { evidenceId: first, findingId: finding.id },
        };
    }

    const rule = report.rules.find((r) => r.ruleId === key);
    if (rule !== undefined) {
        const findings = report.findings.filter((f) => f.ruleId === key);
        return { label: rule.title, evidenceIds: findings.flatMap((f) => f.evidenceIds), open: null };
    }

    return { label: key, evidenceIds: [], open: null };
}

/** A citation: opens what it cites, and marks the claims that open the same evidence while it has the pointer or focus. */
function Citation({ id, report, onOpen }: { id: string; report: AnalysisReport; onOpen: Open }) {
    const expert = useExpert();
    const { setCited } = useHighlight();
    const cited = resolveCitation(id, report);
    const mark = () => {
        setCited(new Set(cited.evidenceIds));
    };
    const unmark = () => {
        setCited(new Set());
    };
    const label = (
        <>
            {expert && <span className="mono">{id} </span>}
            {cited.label}
        </>
    );
    if (cited.open === null) {
        return (
            <span className="cite" onPointerEnter={mark} onPointerLeave={unmark}>
                {label}
            </span>
        );
    }

    const open = cited.open;
    return (
        <Button
            className="cite"
            aria-label={`Cites ${cited.label}`}
            onPress={() => {
                unmark();
                onOpen(open);
            }}
            onHoverStart={mark}
            onHoverEnd={unmark}
            onFocus={mark}
            onBlur={unmark}
        >
            {label}
        </Button>
    );
}

/** Exactly what was, or would be, sent to the model: the messages, how long they are, and what was left out. */
export function SentText({ explanation }: { explanation: Explanation }) {
    const { sent, request, model } = explanation;
    return (
        <>
            <p className="small">
                {count(sent.characters)} characters in {plural(sent.messages.length, 'message')} to {model.name}, {destination(model)}.
                {!model.isLocal && <b> This text leaves this machine.</b>}
            </p>
            <ul className="small">
                <li>
                    Exception messages:{' '}
                    {request.includeExceptionMessages
                        ? 'sent'
                        : sent.withheldExceptionMessages === 0
                          ? 'none in what is sent'
                          : `${plural(sent.withheldExceptionMessages, 'message')} withheld`}
                    .
                </li>
                <li>File paths: {request.includePaths ? 'sent as they are' : 'each one replaced by <path>'}.</li>
                {sent.omittedFrames > 0 && <li>{plural(sent.omittedFrames, 'stack frame')} left out: only the 12 innermost frames of each stack are sent.</li>}
                <li>Never sent: the dump itself, memory the report does not describe, and the paths of the dump, its modules and the DAC.</li>
            </ul>
            {sent.messages.map((message, i) => (
                <section key={i} aria-label={message.role === 'system' ? 'Instructions to the model' : 'The question and the report summary'}>
                    <h3>{message.role === 'system' ? 'Instructions to the model' : 'The question and the report summary'}</h3>
                    {/* Focusable, so a keyboard can scroll it. */}
                    <pre className="sent" tabIndex={0}>
                        {message.text}
                    </pre>
                </section>
            ))}
        </>
    );
}

function SentDialog({
    explanation,
    isOpen,
    onOpenChange,
    title,
}: {
    explanation: Explanation;
    isOpen: boolean;
    onOpenChange: (isOpen: boolean) => void;
    title: string;
}) {
    return (
        <ModalOverlay className="drawer-overlay" isDismissable isOpen={isOpen} onOpenChange={onOpenChange}>
            <Modal className="drawer">
                <Dialog className="drawer-dialog">
                    <div className="drawer-head">
                        <Heading slot="title">{title}</Heading>
                        <Button slot="close" className="react-aria-Button quiet">
                            Close
                        </Button>
                    </div>
                    <SentText explanation={explanation} />
                </Dialog>
            </Modal>
        </ModalOverlay>
    );
}
