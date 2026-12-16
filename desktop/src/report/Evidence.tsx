import { useState } from 'react';
import { Breakable } from './Breakable';
import { Button, Dialog, Heading, Modal, ModalOverlay } from 'react-aria-components';
import type { AnalysisReport, Finding, StackFrame } from '../host/protocol';
import { useExpert } from '../app/expert';
import { bytes, count, duration, hresult, isUserFrame, plural, rootKind, rootName, shortName } from './format';
import { stepGloss } from '../explore/chains';
import { MethodLink, ObjectLink, PlaceLink, ThreadLink } from '../explore/links';
import { codePlace, threadsListPlace } from '../explore/places';
import { useAnswer, useExplorer } from '../explore/context';
import { ask } from '../explore/explore-session';
import { CountedObjects, counterSos, leadOf } from './counted';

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

/**
 * Where a group of threads stopped, in the user's terms: their innermost method of the program and the .NET method it
 * called, such as "Thread.Sleep" or "Monitor.Enter". The runtime methods above that, such as a wait inside the runtime,
 * are how every blocking call ends and say nothing about which one it was.
 */
export function whereItStopped(frames: readonly Frame[], title: string): string {
    const user = frames.findIndex(isUserFrame);
    if (user < 0) {
        return `The top of the stack: ${title.replace(/^(\d+ threads?|Thread \d+) in /, '')}.`;
    }

    const called = frames.slice(0, user).findLast((frame) => frame.kind === 'managed');
    const method = shortName(frames[user]?.name ?? '');
    return called === undefined ? `Your code at the top of the stack: ${method}.` : `Your code: ${method}, in a call to ${shortName(called.name)}.`;
}

/**
 * The program's own frame a group of threads is in, with its source line as the first thread's stack reads it from the
 * module's PDB; undefined while the stack is read, outside a dump's explorer, and where the PDB gives no line.
 */
export function useYourLine(evidence: Of<'thread-group'> | undefined): { frame: Frame; source: NonNullable<StackFrame['source']> } | undefined {
    const user = evidence?.frames.find(isUserFrame);
    const thread = evidence?.threads[0]?.managedThreadId;
    const explorer = useExplorer();
    // The same query as the thread's own stack, so that opening the thread asks the engine nothing more.
    const answer = useAnswer(user === undefined || thread === undefined ? null : (explorer?.session ?? null), ask.stack(thread ?? 0));
    if (user === undefined || answer.status !== 'done') {
        return undefined;
    }

    const source = answer.result.frames?.items.find((f) => f.instructionPointer === user.instructionPointer && f.name === user.name)?.source;
    return source == null ? undefined : { frame: user, source };
}

/** A source file by its name, or in the expert view by the path the PDB records. */
export function sourceFile(file: string, expert: boolean): string {
    return expert ? file : (file.split(/[\\/]/).at(-1) ?? file);
}

/** Where a group of threads is in the program's source, with the way to its C#, which marks the line; nothing when not known. */
export function YourLine({ evidence, lead = false }: { evidence: Of<'thread-group'>; lead?: boolean }) {
    const expert = useExpert();
    const line = useYourLine(evidence);
    if (line === undefined) {
        return null;
    }

    const where = (
        <>
            line {String(line.source.line)} of{' '}
            <span className="mono">
                <Breakable text={sourceFile(line.source.file, expert)} />
            </span>
        </>
    );
    return (
        <p className="small your-line">
            {lead ? (
                <>
                    Where in your code: {shortName(line.frame.name)}, {where}.
                </>
            ) : (
                <>At {where}.</>
            )}{' '}
            <PlaceLink to={codePlace(line.frame.instructionPointer)}>Read its C#</PlaceLink>
        </p>
    );
}

/** The evidence drawer: a dialog over the report that keeps the claim it came from in place for when it closes. */
export function EvidenceDrawer({ report, open, onClose }: { report: AnalysisReport; open: OpenEvidence | null; onClose: () => void }) {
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
                            {finding !== undefined && <RestOfFinding report={report} finding={finding} current={open.evidenceId} />}
                        </>
                    )}
                </Dialog>
            </Modal>
        </ModalOverlay>
    );
}

const ruleTitle = (report: AnalysisReport, finding: Finding): string => report.rules.find((r) => r.ruleId === finding.ruleId)?.title ?? finding.ruleId;

/**
 * The finding's other evidence, below the one opened, so that nothing sends the reader from one drawer to the next: what
 * the rule counted as one line each, and every other piece folded under its title, to open in place.
 */
export function RestOfFinding({ report, finding, current }: { report: AnalysisReport; finding: Finding; current: string }) {
    const others = finding.evidenceIds.flatMap((id) => {
        const evidence = id === current ? undefined : report.evidence[id];
        return evidence === undefined ? [] : [{ id, evidence }];
    });
    if (others.length === 0) {
        return null;
    }

    return (
        <section aria-labelledby="rest-of-finding" className="rest-of-finding">
            <h3 id="rest-of-finding">The rest of this finding's evidence</h3>
            {others.some(({ evidence }) => isLine(evidence)) && (
                <ul>{others.map(({ id, evidence }) => evidence.kind === 'counter' && isLine(evidence) && <li key={id}>{counterFact(evidence)}</li>)}</ul>
            )}
            {others.map(
                ({ id, evidence }) =>
                    !isLine(evidence) && (
                        <details key={id} className="more-evidence">
                            <summary>{evidenceTitle(evidence)}</summary>
                            <EvidenceBody evidence={evidence} />
                        </details>
                    ),
            )}
        </section>
    );
}

/** A counter that is only its value, which the rest of a finding gives as one line. */
const isLine = (evidence: Evidence): boolean => evidence.kind === 'counter' && (evidence.objects?.length ?? 0) === 0 && leadOf(evidence) === undefined;

/**
 * Whether a piece of evidence has more to show than its title: a counter whose title states its value has not, unless it
 * lists the objects it counts or the explorer lists them.
 */
export const hasBody = (evidence: Evidence): boolean =>
    evidence.kind !== 'counter' || !statesValue(evidence) || (evidence.objects?.length ?? 0) > 0 || leadOf(evidence) !== undefined;

/**
 * Whether a counter's title states its value: the value as a whole, not as part of another number, so that "the last
 * 200 changes" does not state a value of 2.
 */
export function statesValue(evidence: Of<'counter'>): boolean {
    const value = counterValue(evidence);
    const { title } = evidence;
    // A digit, or a separator between digits, joins the text next to the value into a longer number.
    const digit = (at: number) => /\d/u.test(title[at] ?? '');
    const joins = (at: number, step: number) => digit(at) || (/[.,]/u.test(title[at] ?? '') && digit(at + step)) || title[at] === '%';
    for (let at = title.indexOf(value); at !== -1; at = title.indexOf(value, at + 1)) {
        if (!joins(at - 1, -1) && !joins(at + value.length, 1)) {
            return true;
        }
    }

    return false;
}

/** A counter as one line: its title, which states the value, or else the title and the value. */
function counterFact(evidence: Of<'counter'>): string {
    return statesValue(evidence) ? `${evidence.title}.` : `${evidence.title}: ${counterValue(evidence)}.`;
}

// The OS thread ID is what a debugger names a thread by; the managed ID is what the program's logs do.
const thread = (t: ThreadRef, expert: boolean): string =>
    expert ? `${String(t.managedThreadId)} (OS 0x${t.osThreadId.toString(16)})` : String(t.managedThreadId);

/** A thread, which goes to its stack among the dump's threads. */
const ThreadName = ({ of, expert }: { of: ThreadRef; expert: boolean }) => <ThreadLink id={of.managedThreadId}>{thread(of, expert)}</ThreadLink>;

/** Threads by ID, each of which goes to its stack, separated by commas. */
function ThreadList({ threads, expert }: { threads: readonly ThreadRef[]; expert: boolean }) {
    return threads.map((t, i) => (
        <span key={t.managedThreadId}>
            {i > 0 && ', '}
            <ThreadName of={t} expert={expert} />
        </span>
    ));
}

/** A stack's signature, and what it is for: the CLI's and MCP's `stackSignature`. */
export function StackSignature({ signature }: { signature: string }) {
    return (
        <p className="small mute">
            Stack signature <code>{signature}</code>: an ID made from the names of this stack's methods, not from addresses. Another dump of the same program
            gives the same stack the same ID, so you can look for this stack in that dump's report.
        </p>
    );
}

/** A path's signature, and what it is for: comparing two dumps matches paths by it. */
export function PathSignature({ signature }: { signature: string }) {
    return (
        <p className="small mute">
            Path signature <code>{signature}</code>: an ID made from the path's root and the types on it, not from addresses. Another dump of the same program
            gives the same path the same ID, which is how comparing two dumps matches what keeps objects alive.
        </p>
    );
}

/**
 * The SOS commands that show the same, for those who know dotnet-dump or WinDbg; `where` says where to run them, such as
 * "on each dump" when the view puts several dumps side by side, and `note` how their numbers can differ from the view's.
 */
export function Sos({ commands, where, note }: { commands: readonly string[]; where?: string; note?: string }) {
    return (
        <div className="sos small">
            <p className="mute">The same in SOS (dotnet-dump analyze, or WinDbg with !){where === undefined ? '' : `, ${where}`}:</p>
            {commands.map((command) => (
                <code key={command}>{command}</code>
            ))}
            {note !== undefined && <p className="mute">{note}</p>}
        </div>
    );
}

/**
 * The SOS commands that say who holds each lock. A lock statement's object keeps its owner in its sync block, which
 * syncblk lists with the owner's OS thread, also on .NET 11, where a System.Threading.Lock is behind it; dumpobj shows no
 * owner there. A System.Threading.Lock used directly has no sync block: its own fields hold the owner.
 */
export function lockSos(locks: readonly { readonly lockObject: { readonly address: string; readonly type: string } }[]): string[] {
    const direct = locks.filter((lock) => lock.lockObject.type === 'System.Threading.Lock').map((lock) => `dumpobj ${lock.lockObject.address}`);
    return locks.length > direct.length ? ['syncblk', ...direct] : direct;
}

export function EvidenceBody({ evidence }: { evidence: Evidence }) {
    const expert = useExpert();
    switch (evidence.kind) {
        case 'thread-group':
            return (
                <>
                    <p>
                        {evidence.threads.length > 1 ? 'Threads with this exact stack' : 'The thread'}:{' '}
                        <ThreadList threads={evidence.threads.slice(0, 40)} expert={false} />
                        {evidence.threads.length > 40 && `, and ${count(evidence.threads.length - 40)} more`}.
                    </p>
                    <p className="small mute">{whereItStopped(evidence.frames, evidence.title)}</p>
                    <YourLine evidence={evidence} />
                    {expert && (
                        <p className="small mute">
                            OS thread IDs:{' '}
                            {evidence.threads
                                .slice(0, 40)
                                .map((t) => `0x${t.osThreadId.toString(16)}`)
                                .join(', ')}
                            {evidence.threads.length > 40 && ', …'}.
                        </p>
                    )}
                    {expert && <StackSignature signature={evidence.stackSignature} />}
                    <Frames frames={evidence.frames} total={evidence.frameCount} lowerBound={evidence.frameCountIsLowerBound} />
                    {expert && <Sos commands={['clrstack -all']} />}
                </>
            );
        case 'exception':
            return (
                <>
                    {evidence.thread !== null && (
                        <p>
                            Thrown on thread <ThreadName of={evidence.thread} expert={expert} />.
                        </p>
                    )}
                    <ExceptionChain exception={evidence.exception} />
                    {expert && <Sos commands={[`pe ${evidence.exception.address}`]} />}
                </>
            );
        case 'lock-table':
            return (
                <>
                    <Locks evidence={evidence} />
                    {expert && <Sos commands={lockSos(evidence.locks)} />}
                </>
            );
        case 'object-path':
            return (
                <>
                    <p>
                        What keeps it alive, from the root down. The root is a {rootKind(evidence.root.kind)}
                        {rootName(evidence.root) !== null && (
                            <>
                                : <span className="mono">{rootName(evidence.root)}</span>
                            </>
                        )}
                    </p>
                    <ol className="path-steps">
                        {evidence.steps.map((step, i) => {
                            const gloss = i === 0 ? null : stepGloss(evidence.steps[i - 1]?.type ?? null, step);
                            return (
                                <li key={`${step.address}-${String(i)}`}>
                                    {step.field !== null && <span className="mute">.{step.field} → </span>}
                                    <span title={step.type}>
                                        <ObjectLink address={step.address}>{shortName(step.type)}</ObjectLink>
                                    </span>
                                    {expert && <span className="small mute mono"> {step.address}</span>}
                                    {gloss !== null && <span className="small mute">: {gloss}</span>}
                                </li>
                            );
                        })}
                    </ol>
                    {expert && (
                        <>
                            <PathSignature signature={evidence.signature} />
                            {evidence.steps.at(-1) !== undefined && <Sos commands={[`gcroot ${evidence.steps.at(-1)?.address ?? ''}`]} />}
                        </>
                    )}
                </>
            );
        case 'counter': {
            const lead = leadOf(evidence);
            const sos = counterSos(evidence);
            return (
                <>
                    {!statesValue(evidence) && <p className="figure">{counterValue(evidence)}</p>}
                    <CountedObjects counter={evidence} />
                    {lead !== undefined && (
                        <p>
                            <PlaceLink to={lead.to}>{lead.label}</PlaceLink>
                        </p>
                    )}
                    {expert && sos.length > 0 && <Sos commands={sos} />}
                    {expert && lead?.note !== undefined && <p className="small mute">{lead.note}</p>}
                </>
            );
        }
        case 'async-calls':
            return (
                <>
                    <AsyncCalls evidence={evidence} />
                    <p>
                        <PlaceLink to={threadsListPlace('async')}>Every chain of async calls, with the state of each call and task</PlaceLink>
                    </p>
                    {expert && (
                        <Sos
                            commands={[
                                'dumpasync',
                                ...(evidence.calls[0] === undefined ? [] : [`dumpasync --address ${evidence.calls[0].call.address} --fields`]),
                            ]}
                        />
                    )}
                </>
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
                    {expert && <Sos commands={['eeheap -gc']} />}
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
                    {expert && (
                        <>
                            {/* dotnet-dump's setthread takes the OS thread ID in decimal only. */}
                            <Sos commands={[`setthread -t ${String(evidence.osThreadId)}`, 'clrstack -f', 'pe -nested']} />
                            <p className="small mute">In WinDbg, select the thread with ~~[0x{evidence.osThreadId.toString(16)}]s.</p>
                        </>
                    )}
                </>
            );
        case 'fatal-error':
            return (
                <dl className="facts">
                    <dt>What ended the process</dt>
                    <dd>{fatalError(evidence.error)}</dd>
                    <dt>Thread</dt>
                    <dd>
                        {evidence.thread !== null ? (
                            <ThreadName of={evidence.thread} expert={expert} />
                        ) : (
                            `OS thread 0x${evidence.osThreadId.toString(16)}, which runs no managed code`
                        )}
                    </dd>
                    {evidence.recursion.length > 0 && (
                        <>
                            <dt>{evidence.recursion.length === 1 ? 'Method that called itself' : 'Methods that called each other, in order'}</dt>
                            <dd>
                                <ol className="path-steps">
                                    {evidence.recursion.map((method) => (
                                        <li key={method} className="mono" title={method}>
                                            <Breakable text={shortName(method)} />
                                        </li>
                                    ))}
                                </ol>
                            </dd>
                            {evidence.recursionSource === 'return-addresses' && evidence.returnAddresses !== null && (
                                <>
                                    <dt>Read from</dt>
                                    <dd>
                                        {evidence.returnAddresses.toLocaleString('en-US')} return addresses on the stack: the stack walk stopped before the
                                        recursion
                                    </dd>
                                </>
                            )}
                        </>
                    )}
                    {evidence.caller !== null && (
                        <>
                            <dt>{evidence.error === 'fail-fast' ? 'Called Environment.FailFast' : 'Called native code'}</dt>
                            <dd>
                                <MethodLink method={evidence.caller} />
                            </dd>
                        </>
                    )}
                    {evidence.nativeMethod !== null && (
                        <>
                            <dt>Through</dt>
                            <dd>
                                <MethodLink method={evidence.nativeMethod} />
                            </dd>
                        </>
                    )}
                    {evidence.message !== null && (
                        <>
                            <dt>Message</dt>
                            <dd>
                                <Breakable text={evidence.message} />
                            </dd>
                        </>
                    )}
                </dl>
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
                    <dd>
                        <ThreadName of={evidence.thread} expert />
                    </dd>
                </dl>
            );
        default:
            return <p className="mute">This version of DumpMiner has no view for this kind of evidence; its title is above.</p>;
    }
}

type Awaited = Of<'async-calls'>['calls'][number]['awaits'];

const FATAL_ERROR: Record<string, string> = {
    'stack-overflow': 'A stack overflow',
    'fail-fast': 'A call to Environment.FailFast',
    'native-crash': 'A crash in native code',
};

/** What ended the process, in words; an error a later version names is said to be unknown here. */
const fatalError = (error: string): string => FATAL_ERROR[error] ?? 'A fatal error this version of DumpMiner does not name';

/**
 * The calls of an async method that wait, each of which opens the object that holds it: its state machine, with the
 * locals it keeps and where it awaits. Calls that all await one task say so once.
 */
function AsyncCalls({ evidence }: { evidence: Of<'async-calls'> }) {
    const tasks = new Map<string, { task: Awaited; calls: string[] }>();
    for (const { call, awaits } of evidence.calls) {
        const group = tasks.get(awaits.address) ?? { task: awaits, calls: [] };
        group.calls.push(call.address);
        tasks.set(awaits.address, group);
    }

    const listed = evidence.calls.length;
    const only = tasks.size === 1 ? [...tasks.values()][0] : undefined;
    const which =
        listed === evidence.count
            ? listed === 1
                ? 'The call'
                : `All ${count(listed)} calls`
            : `The first ${count(listed)} of the ${count(evidence.count)} calls, by address,`;
    return (
        <>
            <p>
                {which} of{' '}
                <span className="mono">
                    <Breakable text={shortName(evidence.method)} />
                </span>
                {only === undefined ? (
                    ', each with the task it awaits.'
                ) : (
                    <>
                        {listed === 1 ? ', which awaits ' : ', which all await '}
                        <AwaitedTask task={only.task} />.
                    </>
                )}{' '}
                Each call opens its state machine: the locals it keeps and where it awaits.
            </p>
            {only === undefined ? (
                <div className="table-wrap">
                    <table className="explore-table">
                        <thead>
                            <tr>
                                <th scope="col">Call</th>
                                <th scope="col">Awaits</th>
                            </tr>
                        </thead>
                        <tbody>
                            {evidence.calls.map(({ call, awaits }) => (
                                <tr key={call.address}>
                                    <th scope="row">
                                        <ObjectLink address={call.address} />
                                    </th>
                                    <td>
                                        <AwaitedTask task={awaits} />
                                    </td>
                                </tr>
                            ))}
                        </tbody>
                    </table>
                </div>
            ) : (
                <ul className="plain value-grid">
                    {only.calls.map((address) => (
                        <li key={address}>
                            <ObjectLink address={address} />
                        </li>
                    ))}
                </ul>
            )}
        </>
    );
}

/** A task that calls await: its type, which opens it, and its address. */
function AwaitedTask({ task }: { task: Awaited }) {
    return (
        <>
            <span title={task.type}>
                <ObjectLink address={task.address}>{shortName(task.type)}</ObjectLink>
            </span>{' '}
            <span className="small mute mono">{task.address}</span>
        </>
    );
}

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
    const expert = useExpert();
    const owners = new Set(evidence.locks.map((lock) => lock.owner?.managedThreadId));
    const cycle = evidence.locks.length > 1 && evidence.locks.every((lock) => lock.waiters.some((w) => owners.has(w.managedThreadId)));
    return (
        <>
            {cycle && <p className="cause-text">Each thread holds a lock that another one waits for: a cycle, so none of them can continue.</p>}
            <ul className="plain locks">
                {evidence.locks.map((lock) => (
                    <li key={lock.lockObject.address}>
                        {/* Named with its address and owner, so that the locks of a cycle, often of one type, read apart. */}
                        <p>
                            Lock on{' '}
                            <span title={lock.lockObject.type}>
                                <ObjectLink address={lock.lockObject.address}>{shortName(lock.lockObject.type)}</ObjectLink>
                            </span>
                            <span className="small mute mono"> {lock.lockObject.address}</span>
                            {lock.owner === null ? (
                                ', held by no live thread'
                            ) : (
                                <>
                                    , held by thread <ThreadName of={lock.owner} expert={expert} />
                                </>
                            )}
                        </p>
                        <p className="small">
                            {lock.waiters.length === 0 ? (
                                'No thread waits for it.'
                            ) : (
                                <>
                                    {lock.waiters.length === 1 ? 'Thread' : 'Threads'} <ThreadList threads={lock.waiters} expert={expert} />{' '}
                                    {lock.waiters.length === 1 ? 'waits' : 'wait'} for it.
                                </>
                            )}
                        </p>
                    </li>
                ))}
            </ul>
        </>
    );
}

type ExceptionInfo = Of<'exception'>['exception'];

function ExceptionChain({ exception }: { exception: ExceptionInfo }) {
    const expert = useExpert();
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
                <span title={ex.type}>
                    <ObjectLink address={ex.address}>{shortName(ex.type)}</ObjectLink>
                </span>
            </h3>
            <p>{ex.message === null ? <span className="mute">No message.</span> : `“${ex.message}”`}</p>
            <p className="small mute">
                HRESULT {hresult(ex.hResult)}
                {expert && (
                    <>
                        , object <span className="mono">{ex.address}</span>
                    </>
                )}
            </p>
            <Frames frames={ex.frames} total={ex.frameCount} lowerBound={ex.frameCountIsLowerBound} />
        </div>
    ));
}

/** A stack, top first, with the program's own frames marked and the runs of other frames, .NET's or native, folded. */
export function Frames({ frames, total, lowerBound }: { frames: readonly Frame[]; total: number; lowerBound: boolean }) {
    const expert = useExpert();
    const [expanded, setExpanded] = useState(expert);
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
                                {frame.kind === 'managed' ? (
                                    <PlaceLink to={codePlace(frame.instructionPointer)} mono>
                                        {frame.name}
                                    </PlaceLink>
                                ) : (
                                    <span className="mono">{frame.name}</span>
                                )}
                                {frame.module !== null && <span className="small mute"> {frame.module}</span>}
                                {expert && <span className="small mute mono"> {frame.instructionPointer}</span>}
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
