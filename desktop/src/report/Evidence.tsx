import { useState } from 'react';
import { Button, Dialog, Heading, Modal, ModalOverlay } from 'react-aria-components';
import type { AnalysisReport, Finding } from '../host/protocol';
import { bytes, count, duration, isUserFrame, plural, shortName } from './format';

export type Evidence = AnalysisReport['evidence'][string];
type Of<K extends Evidence['kind']> = Extract<Evidence, { kind: K }>;
type Frame = Of<'thread-group'>['frames'][number];
interface ThreadRef {
    managedThreadId: number;
    osThreadId: number;
}

/** What the drawer shows: one piece of evidence, opened from a finding or from a claim in its sentence. */
export interface OpenEvidence {
    readonly evidenceId: string;
    readonly findingId: string | null;
}

/**
 * The title of a piece of evidence in the user's terms. A group of threads is named by the program's own method that
 * the threads are in, rather than by the runtime method at the top of their stack.
 */
export function evidenceTitle(evidence: Evidence): string {
    if (evidence.kind === 'thread-group') {
        const user = evidence.frames.find(isUserFrame);
        if (user !== undefined) {
            return `${plural(evidence.threads.length, 'thread')} stopped in ${shortName(user.name)}`;
        }
    }

    return evidence.title;
}

/** The evidence drawer: a dialog over the report that keeps the claim it came from in place for when it closes. */
export function EvidenceDrawer({
    report,
    open,
    onOpen,
    onClose,
}: {
    report: AnalysisReport;
    open: OpenEvidence | null;
    onOpen: (open: OpenEvidence) => void;
    onClose: () => void;
}) {
    const evidence = open === null ? undefined : report.evidence[open.evidenceId];
    const finding = open?.findingId == null ? undefined : report.findings.find((f) => f.id === open.findingId);
    return (
        <ModalOverlay
            className="drawer-overlay"
            isDismissable
            isOpen={evidence !== undefined}
            onOpenChange={(isOpen) => {
                if (!isOpen) {
                    onClose();
                }
            }}
        >
            <Modal className="drawer">
                <Dialog className="drawer-dialog">
                    {evidence !== undefined && open !== null && (
                        <>
                            <div className="drawer-head">
                                <div>
                                    {finding !== undefined && <p className="small mute">{ruleTitle(report, finding)}</p>}
                                    <Heading slot="title">{evidenceTitle(evidence)}</Heading>
                                </div>
                                <Button slot="close" className="react-aria-Button quiet">
                                    Close
                                </Button>
                            </div>
                            <EvidenceBody evidence={evidence} />
                            {finding !== undefined && <MoreEvidence report={report} finding={finding} current={open.evidenceId} onOpen={onOpen} />}
                        </>
                    )}
                </Dialog>
            </Modal>
        </ModalOverlay>
    );
}

const ruleTitle = (report: AnalysisReport, finding: Finding): string => report.rules.find((r) => r.ruleId === finding.ruleId)?.title ?? finding.ruleId;

function MoreEvidence({
    report,
    finding,
    current,
    onOpen,
}: {
    report: AnalysisReport;
    finding: Finding;
    current: string;
    onOpen: (open: OpenEvidence) => void;
}) {
    const others = finding.evidenceIds.filter((id) => id !== current && id in report.evidence);
    if (others.length === 0) {
        return null;
    }

    return (
        <section aria-labelledby="more-evidence">
            <h3 id="more-evidence">More evidence for this finding</h3>
            <ul className="plain chips">
                {others.map((id) => {
                    const evidence = report.evidence[id];
                    return (
                        <li key={id}>
                            <Button className="react-aria-Button quiet" onPress={() => onOpen({ evidenceId: id, findingId: finding.id })}>
                                {evidence === undefined ? id : evidenceTitle(evidence)}
                            </Button>
                        </li>
                    );
                })}
            </ul>
        </section>
    );
}

const thread = (t: ThreadRef): string => `${String(t.managedThreadId)} (OS 0x${t.osThreadId.toString(16)})`;

export function EvidenceBody({ evidence }: { evidence: Evidence }) {
    switch (evidence.kind) {
        case 'thread-group':
            return (
                <>
                    <p>
                        {evidence.threads.length > 1 ? 'Threads with this exact stack' : 'The thread'}:{' '}
                        {evidence.threads
                            .slice(0, 40)
                            .map((t) => t.managedThreadId)
                            .join(', ')}
                        {evidence.threads.length > 40 && `, and ${count(evidence.threads.length - 40)} more`}.
                    </p>
                    <p className="small mute">The top of the stack: {evidence.title.replace(/^\d+ threads? in /, '')}.</p>
                    <Frames frames={evidence.frames} total={evidence.frameCount} lowerBound={evidence.frameCountIsLowerBound} />
                </>
            );
        case 'exception':
            return (
                <>
                    {evidence.thread !== null && <p>Thrown on thread {thread(evidence.thread)}.</p>}
                    <ExceptionChain exception={evidence.exception} />
                </>
            );
        case 'lock-table':
            return <Locks evidence={evidence} />;
        case 'object-path':
            return (
                <>
                    <p>
                        What keeps it alive, from the root down. The root is a {rootKind(evidence.root.kind)}:{' '}
                        <span className="mono">{evidence.root.name}</span>
                    </p>
                    <ol className="path-steps">
                        {evidence.steps.map((step, i) => (
                            <li key={`${step.address}-${String(i)}`}>
                                {step.field !== null && <span className="mute">.{step.field} → </span>}
                                <span className="mono" title={step.type}>
                                    {shortName(step.type)}
                                </span>{' '}
                                <span className="small mute mono">{step.address}</span>
                            </li>
                        ))}
                    </ol>
                </>
            );
        case 'counter':
            return (
                <p className="figure">
                    {counterValue(evidence)} <span className="small mute">{evidence.name}</span>
                </p>
            );
        case 'gc-state':
            return (
                <>
                    <p>
                        {evidence.isServerGC ? 'Server GC' : 'Workstation GC'}, {plural(evidence.heapCount, 'heap')}.
                    </p>
                    <table className="sizes">
                        <tbody>
                            {evidence.generations.map((g) => (
                                <tr key={g.generation}>
                                    <th scope="row">{g.generation}</th>
                                    <td>{bytes(g.sizeBytes)}</td>
                                </tr>
                            ))}
                        </tbody>
                    </table>
                </>
            );
        case 'crash':
            return (
                <>
                    <p>
                        {evidence.signal !== null ? `Signal ${String(evidence.signal)}` : `Exception code ${evidence.exceptionCode ?? 'not recorded'}`} on OS
                        thread 0x
                        {evidence.osThreadId.toString(16)}.
                    </p>
                    <p>
                        {evidence.unhandled === true
                            ? 'The runtime marked the exception unhandled: it ended the process.'
                            : evidence.unhandled === false
                              ? 'The runtime did not mark it unhandled.'
                              : 'This runtime does not record whether it was unhandled.'}
                    </p>
                </>
            );
        case 'activity':
            return (
                <dl className="facts">
                    <dt>Operation</dt>
                    <dd>{evidence.operationName ?? 'not recorded'}</dd>
                    <dt>Trace</dt>
                    <dd className="mono">{evidence.traceId}</dd>
                    <dt>Span</dt>
                    <dd className="mono">
                        {evidence.spanId}
                        {evidence.parentSpanId !== null && <span className="small mute"> (parent {evidence.parentSpanId})</span>}
                    </dd>
                    {evidence.startTime !== null && (
                        <>
                            <dt>Started</dt>
                            <dd>{evidence.startTime}</dd>
                        </>
                    )}
                    <dt>Thread</dt>
                    <dd>{thread(evidence.thread)}</dd>
                </dl>
            );
        default:
            return <p className="mute">This version of DumpMiner has no view for this kind of evidence; its title is above.</p>;
    }
}

const ROOT_KIND: Record<string, string> = {
    stack: 'local variable on a thread',
    'static-field': 'static field',
    'thread-static': 'thread-static field',
    handle: 'GC handle',
    'finalizer-queue': 'object waiting for its finalizer',
    multiple: 'several roots',
    other: 'root of another kind',
};
const rootKind = (kind: string): string => ROOT_KIND[kind] ?? kind;

function counterValue(evidence: Of<'counter'>): string {
    switch (evidence.unit) {
        case 'bytes':
            return bytes(evidence.value);
        case 'percent':
            return `${String(evidence.value)}%`;
        case 'milliseconds':
            return duration(evidence.value);
        default:
            return count(evidence.value);
    }
}

function Locks({ evidence }: { evidence: Of<'lock-table'> }) {
    const owners = new Set(evidence.locks.map((lock) => lock.owner?.managedThreadId));
    const cycle = evidence.locks.length > 1 && evidence.locks.every((lock) => lock.waiters.some((w) => owners.has(w.managedThreadId)));
    return (
        <>
            {cycle && <p className="cause-text">Each thread holds a lock that another one waits for: a cycle, so none of them can continue.</p>}
            <ul className="plain locks">
                {evidence.locks.map((lock) => (
                    <li key={lock.lockObject.address}>
                        <p>
                            Lock on{' '}
                            <span className="mono" title={lock.lockObject.type}>
                                {shortName(lock.lockObject.type)}
                            </span>{' '}
                            <span className="small mute mono">{lock.lockObject.address}</span>
                        </p>
                        <p className="small">
                            Held by {lock.owner === null ? 'no live thread' : `thread ${thread(lock.owner)}`}; wanted by{' '}
                            {lock.waiters.length === 0 ? 'no thread' : lock.waiters.map((w) => `thread ${thread(w)}`).join(', ')}.
                        </p>
                    </li>
                ))}
            </ul>
        </>
    );
}

type ExceptionInfo = Of<'exception'>['exception'];

function ExceptionChain({ exception }: { exception: ExceptionInfo }) {
    const chain: Omit<ExceptionInfo, 'innerException'>[] = [];
    let current: ExceptionInfo['innerException'] | ExceptionInfo = exception;
    while (current !== null && chain.length < 8) {
        chain.push(current);
        current = current.innerException;
    }

    return chain.map((ex, i) => (
        <div key={`${ex.address}-${String(i)}`} className="box">
            <h3>
                {i > 0 && 'Inner exception: '}
                <span className="mono" title={ex.type}>
                    {shortName(ex.type)}
                </span>
            </h3>
            <p>{ex.message === null ? <span className="mute">No message.</span> : `“${ex.message}”`}</p>
            <p className="small mute">
                HRESULT 0x{(ex.hResult >>> 0).toString(16)}, object <span className="mono">{ex.address}</span>
            </p>
            <Frames frames={ex.frames} total={ex.frameCount} lowerBound={ex.frameCountIsLowerBound} />
        </div>
    ));
}

/** A stack, top first, with the program's own frames marked and the runs of other frames, .NET's or native, folded. */
function Frames({ frames, total, lowerBound }: { frames: readonly Frame[]; total: number; lowerBound: boolean }) {
    const [expanded, setExpanded] = useState(false);
    if (frames.length === 0) {
        return <p className="small mute">The stack has no frames.</p>;
    }

    const runs: { user: boolean; frames: Frame[] }[] = [];
    for (const frame of frames) {
        const user = isUserFrame(frame);
        const last = runs.at(-1);
        if (last?.user === user) {
            last.frames.push(frame);
        } else {
            runs.push({ user, frames: [frame] });
        }
    }

    const hasUser = runs.some((run) => run.user);
    return (
        <>
            <p className="small mute">
                {plural(total, 'frame')}
                {lowerBound && ' or more'}
                {hasUser ? '; your code is marked.' : '; none is your code.'}{' '}
                {runs.some((run) => !run.user) && (
                    <Button className="react-aria-Button link" onPress={() => setExpanded((e) => !e)}>
                        {expanded ? 'Fold the frames outside your code' : 'Show every frame'}
                    </Button>
                )}
            </p>
            <ol className="frames">
                {runs.map((run, i) =>
                    run.user || expanded ? (
                        run.frames.map((frame, j) => (
                            <li key={`${String(i)}-${String(j)}`} className={run.user ? 'user' : undefined}>
                                <span className="mono">{frame.name}</span>
                                {frame.module !== null && <span className="small mute"> {frame.module}</span>}
                            </li>
                        ))
                    ) : (
                        <li key={String(i)} className="fold small mute">
                            {plural(run.frames.length, 'frame', 'frames')} outside your code
                        </li>
                    ),
                )}
            </ol>
        </>
    );
}
