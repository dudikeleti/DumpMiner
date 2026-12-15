import { useState } from 'react';
import { Button } from 'react-aria-components';
import { useExpert } from '../app/expert';
import type { LockReport, StackFrame, StackReport, StackRoot, ThreadDetails } from '../host/protocol';
import { isUserFrame, plural, shortName } from '../report/format';
import { Answered, Incomplete } from './Answered';
import { ilLabel } from './il';
import { useAnswer, useExplorer } from './context';
import { ask, STACK_PREVIEW } from './explore-session';
import { ObjectLink, PlaceLink, ThreadLink, TypeLink } from './links';
import { Sos } from '../report/Evidence';
import { Quoted } from './ObjectView';
import { FrameVariables } from './FrameVariables';
import { codePlace, memoryPlace } from './places';
import { RunAgain } from './ReproduceView';
import { methodTitle, roleWords, rootsNoteWords } from './threads';

type HeldLock = LockReport['locks'][number];

/** The locks a thread holds and the one it waits for, named where its frames keep their objects alive. */
export interface ThreadLocks {
    readonly holds: readonly HeldLock[];
    readonly waits: HeldLock | undefined;
}

const NO_LOCKS: ThreadLocks = { holds: [], waits: undefined };

/** One thread's own stack: where each frame is in its method's IL and source, and the objects each frame keeps alive. */
export function ThreadStack({ thread, locks = NO_LOCKS }: { thread: number; locks?: ThreadLocks }) {
    const session = useExplorer()?.session ?? null;
    const [all, setAll] = useState(false);
    const query = ask.stack(thread, all ? 0 : STACK_PREVIEW);
    const answer = useAnswer(session, query);
    return (
        <section className="thread-stack" aria-labelledby={`stack-${String(thread)}`}>
            <h3 id={`stack-${String(thread)}`}>Thread {thread}’s own stack</h3>
            <Answered answer={answer} query={query} doing={`Reading thread ${String(thread)}’s stack, its source lines and the objects it keeps alive`}>
                {(report) => <Stack report={report} locks={locks} onAll={() => setAll(true)} />}
            </Answered>
        </section>
    );
}

export function Stack({ report, locks = NO_LOCKS, onAll }: { report: StackReport; locks?: ThreadLocks; onAll: () => void }) {
    const expert = useExpert();
    const [expanded, setExpanded] = useState(expert);
    const { thread, frames } = report;
    if (report.threadNote !== null && report.threadDetails !== null) {
        return (
            <>
                <p className="small">
                    OS thread 0x{report.threadDetails.osThreadId.toString(16)}. The runtime has no record of this thread, so it never ran .NET code and has no
                    .NET stack: it is a thread of native code, such as one the runtime or a native library started.
                </p>
                {expert && <ThreadFacts details={report.threadDetails} />}
            </>
        );
    }

    if (thread === null || frames === null) {
        return <Incomplete status={report.status} reasonCode={report.reasonCode} />;
    }

    const runs: { user: boolean; frames: StackFrame[] }[] = [];
    for (const frame of frames.items) {
        const user = isUserFrame(frame);
        const last = runs.at(-1);
        if (last?.user === user) {
            last.frames.push(frame);
        } else {
            runs.push({ user, frames: [frame] });
        }
    }

    return (
        <>
            <Incomplete status={report.status} reasonCode={report.reasonCode} />
            <p className="small">
                {threadWords(thread, report.threadDetails, expert)}
                {thread.currentException !== null && (
                    <>
                        {' '}
                        It is throwing or handling <TypeLink type={thread.currentException.type} /> <ObjectLink address={thread.currentException.address} />.
                    </>
                )}
                {frames.total > 0 && (
                    <>
                        {' '}
                        Each frame says where it is in its method’s IL and, when the module’s PDB is found, in the source. Under a frame are{' '}
                        {report.variablesNote === null && 'its arguments and locals, with their values where it stands, and '}the objects it keeps alive: the
                        references in its stack slots and registers, which the garbage collector counts as roots.
                    </>
                )}
            </p>
            {expert && report.threadDetails !== null && <ThreadFacts details={report.threadDetails} />}
            {thread.currentException !== null && <RunAgain thread={thread.managedThreadId} />}
            {report.rootsNote !== null && <p className="banner">{rootsNoteWords(report.rootsNote)}</p>}
            {report.variablesNote !== null && frames.total > 0 && <p className="small">{report.variablesNote}</p>}
            {[...mapNotes(frames.items), ...sourceNotes(frames.items)].map((note) => (
                <p key={note} className="small">
                    {note}
                </p>
            ))}
            {frames.total > 0 && (
                <>
                    <p className="small mute">
                        {plural(frames.total, 'frame')}
                        {runs.some((run) => run.user) ? '; your code is marked.' : '; none is your code.'}{' '}
                        {runs.some((run) => !run.user) && (
                            <Button className="react-aria-Button link" onPress={() => setExpanded((e) => !e)}>
                                {expanded ? 'Fold the frames outside your code' : 'Show every frame'}
                            </Button>
                        )}
                    </p>
                    <ol className="frames stack-frames">
                        {runs.map((run, i) =>
                            run.user || expanded ? (
                                run.frames.map((frame) => (
                                    <Frame key={frame.index} frame={frame} callee={calleeOf(frames.items, frame)} user={run.user} locks={locks} />
                                ))
                            ) : (
                                <li key={`fold-${String(i)}`} className="fold small mute">
                                    {foldWords(run.frames)}
                                </li>
                            ),
                        )}
                    </ol>
                </>
            )}
            {frames.truncated && (
                <p className="small">
                    The first {plural(frames.items.length, 'frame')} of {frames.total}.{' '}
                    <Button className="react-aria-Button link" onPress={onAll}>
                        Show all {frames.total} frames
                    </Button>
                </p>
            )}
        </>
    );
}

/** The thread, its name and roles, and in the expert view the OS thread a debugger names it by; a thread with no OS thread says so in both. */
function threadWords(thread: NonNullable<StackReport['thread']>, details: ThreadDetails | null, expert: boolean): string {
    const os = thread.osThreadId === 0 ? 'no OS thread' : expert ? `OS thread 0x${thread.osThreadId.toString(16)}` : null;
    const named = details?.name ?? null;
    const facts = [os, named === null ? null : `named “${named}”`].filter((f) => f !== null);
    const roles = details === null ? [] : details.roles.flatMap((r) => roleWords(r) ?? []);
    const role =
        details !== null
            ? roles.length === 0
                ? ''
                : ` · ${roles.join(', ')}`
            : thread.isFinalizer
              ? ', the thread that runs finalizers'
              : thread.isGc
                ? ', a thread of the garbage collector'
                : '';
    const ended = thread.isAlive ? '' : ' It had ended when the dump was written; its ID was not yet reused.';
    return `Thread ${String(thread.managedThreadId)}${facts.length === 0 ? '' : ` (${facts.join(', ')})`}${role}.${ended}`;
}

const GC_MODE: Record<NonNullable<ThreadDetails['gcMode']>, string> = {
    cooperative: 'cooperative: it runs .NET code, which a garbage collection waits for',
    preemptive: 'preemptive: it runs native code or waits, beside which a garbage collection can run',
};

/** What the runtime records of a thread, as SOS's clrthreads lists it, for the expert view. */
function ThreadFacts({ details: t }: { details: ThreadDetails }) {
    return (
        <>
            <dl className="facts small thread-facts">
                {t.debuggerIndex !== null && (
                    <>
                        <dt>DBG</dt>
                        <dd className="mono">{t.debuggerIndex}</dd>
                    </>
                )}
                {t.address !== null && (
                    <>
                        <dt>ThreadOBJ</dt>
                        <dd className="mono">{t.address}</dd>
                    </>
                )}
                {t.state !== null && (
                    <>
                        <dt>State</dt>
                        <dd>
                            <span className="mono">{t.state}</span>
                            {t.stateFlags !== null && t.stateFlags.length > 0 && <span className="mute"> {t.stateFlags.join(', ')}</span>}
                        </dd>
                    </>
                )}
                {t.gcMode !== null && (
                    <>
                        <dt>GC mode</dt>
                        <dd>{GC_MODE[t.gcMode]}</dd>
                    </>
                )}
                {t.lockCount !== null && (
                    <>
                        <dt>Lock count</dt>
                        <dd>{t.lockCount < 0 ? `−${String(-t.lockCount)}, not counted by the runtime` : t.lockCount}</dd>
                    </>
                )}
                {t.allocationContext !== null && (
                    <>
                        <dt>GC alloc context</dt>
                        <dd className="mono">
                            {t.allocationContext.start}:{t.allocationContext.end}
                        </dd>
                    </>
                )}
                {(t.stackBase !== null || t.stackLimit !== null) && (
                    <>
                        <dt>Stack</dt>
                        <dd className="mono">
                            base {t.stackBase ?? 'not recorded'}, limit {t.stackLimit ?? 'not recorded'}
                        </dd>
                    </>
                )}
            </dl>
            <Sos commands={['clrthreads', ...(t.state === null ? [] : [`threadstate ${t.state}`])]} />
        </>
    );
}

/** A run of frames outside the user's code, folded: how many, and how many objects they keep alive. */
export function foldWords(frames: readonly StackFrame[]): string {
    const objects = new Set(frames.flatMap((f) => (f.roots ?? []).flatMap((r) => (r.target === null ? [] : [r.target.address])))).size;
    return `${plural(frames.length, 'frame')} outside your code, folded${objects > 0 ? `; they keep ${plural(objects, 'object')} alive` : ''}`;
}

/** The frame a frame called, when it is the managed frame right above it; a runtime frame between them hides what the call was. */
export const calleeOf = (frames: readonly StackFrame[], frame: StackFrame): StackFrame | null => {
    const above = frames[frames.indexOf(frame) - 1];
    return above?.kind === 'managed' ? above : null;
};

function Frame({ frame, callee, user, locks }: { frame: StackFrame; callee: StackFrame | null; user: boolean; locks: ThreadLocks }) {
    const expert = useExpert();
    const where = whereWords(frame, callee);
    const methodDesc = frame.method?.methodDesc ?? null;
    return (
        <li className={user ? 'user' : undefined}>
            {frame.kind === 'managed' ? (
                <PlaceLink to={codePlace(frame.instructionPointer)} mono>
                    {frameTitle(frame, expert)}
                </PlaceLink>
            ) : (
                <span className="mono">{frame.name}</span>
            )}
            {frame.module !== null && <span className="small mute"> {frame.module}</span>}
            {frame.kind === 'runtime' && <span className="small mute">, a frame of the runtime{frame.method !== null && <> for {frame.method.name}</>}</span>}
            {expert && (
                <span className="small mute mono">
                    {' '}
                    ip {frame.instructionPointer} sp <PlaceLink to={memoryPlace(frame.stackPointer, 'pointers')}>{frame.stackPointer}</PlaceLink>
                    {methodDesc !== null && (
                        <>
                            {' '}
                            MethodDesc <PlaceLink to={codePlace(methodDesc)}>{methodDesc}</PlaceLink>
                        </>
                    )}
                </span>
            )}
            {where !== '' && <div className="small">{where}</div>}
            <FrameVariables frame={frame} open={user} />
            {frame.roots !== null && frame.roots.length > 0 && <Roots roots={frame.roots} locks={locks} />}
        </li>
    );
}

/**
 * A managed frame's method: in the expert view its whole signature, otherwise its name with the types of its parameters
 * without their namespaces, enough to tell overloads apart: `Shop.Ledger.Transfer(Account, Account)`.
 */
export const frameTitle = (frame: StackFrame, expert: boolean): string => methodTitle(frame.name, frame.method?.signature ?? null, expert);

/** Where a frame is in its method's IL and source, and the call it is in, in words; empty for a runtime frame, which runs no IL. */
export function whereWords(frame: StackFrame, callee: StackFrame | null = null): string {
    if (frame.kind !== 'managed') {
        return '';
    }

    const il =
        frame.ilOffset !== null
            ? `At ${ilLabel(frame.ilOffset)}`
            : frame.ilOffsetNote === 'prolog'
              ? 'In the prolog, before the method’s first IL instruction'
              : frame.ilOffsetNote === 'epilog'
                ? 'In the epilog, after the method’s last IL instruction'
                : frame.ilOffsetNote === 'no-map'
                  ? 'At code the runtime maps to no IL, such as a stub'
                  : 'At an IL offset that is not known';
    const call = callee === null ? '' : `, in its call to ${shortName(callee.name)}`;
    if (frame.source !== null) {
        return `${il}, line ${String(frame.source.line)} of ${frame.source.file}${call}.`;
    }

    // Why a module has no PDB is said once for the stack, under sourceNotes.
    return frame.sourceNote === 'no-sequence-point'
        ? `${il}${call}; no source line for this instruction, as for code the compiler generated.`
        : `${il}${call}.`;
}

export { rootsNoteWords } from './threads';

/** Why frames have no IL offset when no map of their native code to IL could be used, once for the stack, not on every frame. */
export function mapNotes(frames: readonly StackFrame[]): string[] {
    const count = (note: StackFrame['ilOffsetNote']): number => frames.filter((f) => f.kind === 'managed' && f.ilOffsetNote === note).length;
    const notKnown = (n: number): string =>
        `so where ${n === 1 ? 'it is in its' : 'they are in their'} method’s IL, and ${n === 1 ? 'its' : 'their'} source line, ${n === 1 ? 'is' : 'are'} not known.`;
    const notes: string[] = [];
    const unread = count('map-not-read');
    if (unread > 0) {
        notes.push(`For ${plural(unread, 'frame')}, the runtime’s map from native code to IL could not be read from the dump, ${notKnown(unread)}`);
    }

    const other = count('other-code');
    if (other > 0) {
        notes.push(
            `${plural(other, 'frame')} ${other === 1 ? 'runs' : 'run'} another version of ${other === 1 ? 'its' : 'their'} method’s native code than the one the runtime maps to IL, such as the first, quickly compiled version or code that replaced a long-running loop, ${notKnown(other)}`,
        );
    }

    return notes;
}

/** Why frames have no source line, once for each module whose PDB is missing, not on every frame of it. */
export function sourceNotes(frames: readonly StackFrame[]): string[] {
    const modules = (note: StackFrame['sourceNote']): string[] => [
        ...new Set(frames.flatMap((f) => (f.kind === 'managed' && f.sourceNote === note && f.module !== null ? [f.module] : []))),
    ];
    // The PDB also names a frame's locals: without it they go by their IL slots.
    const unnamed = (names: readonly string[]): string =>
        frames.some((f) => f.module !== null && names.includes(f.module) && (f.locals ?? []).some((v) => v.name === null))
            ? ' and their locals no name but their slot in the IL, V_0 on'
            : '';
    const notes: string[] = [];
    const none = modules('no-pdb');
    if (none.length > 0) {
        notes.push(
            `${listed(none)} ${none.length === 1 ? 'has' : 'have'} no PDB, the symbol file that maps code to source lines, so ${none.length === 1 ? 'its' : 'their'} frames have no source line${unnamed(none)}.`,
        );
    }

    const missing = modules('pdb-not-found');
    if (missing.length > 0) {
        notes.push(
            `The ${missing.length === 1 ? 'PDB' : 'PDBs'} of ${listed(missing)}, the symbol ${missing.length === 1 ? 'file' : 'files'} that ${missing.length === 1 ? 'maps' : 'map'} code to source lines, ${missing.length === 1 ? 'was' : 'were'} not found where ${missing.length === 1 ? 'it was' : 'they were'} built, next to the module or in the symbol cache, so ${missing.length === 1 ? 'its' : 'their'} frames have no source line${unnamed(missing)}.`,
        );
    }

    const windows = modules('windows-pdb');
    if (windows.length > 0) {
        notes.push(
            `The ${windows.length === 1 ? 'PDB' : 'PDBs'} of ${listed(windows)} ${windows.length === 1 ? 'is a Windows PDB' : 'are Windows PDBs'}, which DumpMiner does not read, so ${windows.length === 1 ? 'its' : 'their'} frames have no source line${unnamed(windows)}; portable PDBs are read.`,
        );
    }

    // A missing source line reads as a damaged dump to someone who has not met PDBs.
    return notes.length === 0 ? notes : [...notes, 'Nothing is wrong with the dump: each frame still names its method and where it is in its IL.'];
}

const listed = (names: readonly string[]): string => (names.length === 1 ? names.join('') : `${names.slice(0, -1).join(', ')} and ${names.at(-1) ?? ''}`);

/** The objects a frame keeps alive, each once, with the lock it is to the thread and, in the expert view, the slots and registers that hold it. */
function Roots({ roots, locks }: { roots: readonly StackRoot[]; locks: ThreadLocks }) {
    const expert = useExpert();
    const byTarget = new Map<string, StackRoot[]>();
    const invalid: StackRoot[] = [];
    for (const root of roots) {
        if (root.target === null) {
            invalid.push(root);
        } else {
            byTarget.set(root.target.address, [...(byTarget.get(root.target.address) ?? []), root]);
        }
    }

    return (
        <ul className="plain small frame-roots" aria-label="Objects the frame keeps alive">
            {[...byTarget].map(([address, held]) => {
                const type = held[0]?.target?.type ?? '';
                const words = heldWords(held, expert);
                return (
                    <li key={address}>
                        Keeps alive <TypeLink type={type} /> <ObjectLink address={address} />
                        {type === 'System.String' && <Quoted address={address} />}
                        <LockRole address={address} locks={locks} />
                        {words !== '' && <span className="mute">, {words}</span>}
                    </li>
                );
            })}
            {invalid.length > 0 && <li className="mute">Holds {plural(invalid.length, 'reference')} to no valid object.</li>}
        </ul>
    );
}

/** Which lock of the thread's an object a frame keeps alive is: the one it holds, or the one it waits for. */
function LockRole({ address, locks }: { address: string; locks: ThreadLocks }) {
    const held = locks.holds.find((l) => l.lockObject.address === address);
    if (held !== undefined) {
        return (
            <>
                : the lock this thread holds
                {held.waiters.length > 0 && (
                    <>
                        , which {held.waiters.length === 1 ? 'thread' : 'threads'} <Threads threads={held.waiters} />{' '}
                        {held.waiters.length === 1 ? 'waits' : 'wait'} for
                    </>
                )}
            </>
        );
    }

    const waits = locks.waits;
    if (waits?.lockObject.address !== address) {
        return null;
    }

    return (
        <>
            : the lock this thread waits for
            {waits.owner !== null && (
                <>
                    , held by thread <ThreadLink id={waits.owner.managedThreadId} />
                </>
            )}
        </>
    );
}

function Threads({ threads }: { threads: readonly { managedThreadId: number }[] }) {
    return threads.map((t, i) => (
        <span key={t.managedThreadId}>
            {i > 0 && (i === threads.length - 1 ? ' and ' : ', ')}
            <ThreadLink id={t.managedThreadId} />
        </span>
    ));
}

/**
 * How a frame holds an object: whether a reference points inside it or pins it and, in the expert view, the slots and
 * registers that hold it. Empty when there is nothing to say.
 */
export function heldWords(held: readonly StackRoot[], expert: boolean): string {
    // A slot is named by the register and offset it is addressed from, with its address: rbp-0x30 (0x7f55e13fec60).
    const places = held.map((r) =>
        r.slot === null ? `register ${r.register ?? 'not named'}` : r.register === null ? `slot ${r.slot}` : `${r.register} (${r.slot})`,
    );
    return [
        ...(expert ? [`in ${[...new Set(places)].join(' and ')}`] : []),
        ...(held.some((r) => r.interior) ? ['pointing inside it, as a ref or a span does'] : []),
        ...(held.some((r) => r.pinned) ? ['pinned, as fixed does'] : []),
    ].join(', ');
}
