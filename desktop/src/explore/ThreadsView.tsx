import { useEffect, useRef, useState } from 'react';
import { Button, Input, Label, SearchField } from 'react-aria-components';
import { useExpert } from '../app/expert';
import type { HeldLock, LockReport, ThreadGroup, ThreadReport } from '../host/protocol';
import { Frames, Sos, StackSignature } from '../report/Evidence';
import { count, plural } from '../report/format';
import { Answered, Incomplete } from './Answered';
import { useAnswer, useCurrentPlace, useExplorer, useKept } from './context';
import { ask } from './explore-session';
import { ViewSwitch } from './graphs/ViewSwitch';
import { LockNameSaid, WaitForGraphs } from './graphs/WaitForGraph';
import { ObjectLink, ThreadLink, TypeLink } from './links';
import { ThreadStack } from './StackView';
import { groupHeadline, groupMatches, lockCycles } from './threads';

/** How many thread IDs a group lists before the user asks for the rest. */
const IDS_SHOWN = 100;

/** A dump with this many groups of threads or fewer shows every stack at once. */
const OPEN_GROUPS = 4;

/**
 * Every live managed thread's stack, grouped by identical stack, and the locks threads wait for: drawn as graphs of who
 * waits for whom, or listed in a table.
 */
export function ThreadsView({ thread, locksTable = false }: { thread: number | null; locksTable?: boolean }) {
    const session = useExplorer()?.session ?? null;
    const threads = useAnswer(session, ask.threads());
    const locks = useAnswer(session, ask.locks());
    return (
        <div className="explore threads-view">
            <section aria-labelledby="locks">
                <h2 id="locks" tabIndex={-1}>
                    Locks that threads wait for
                </h2>
                <Answered answer={locks} query={ask.locks()} doing="Reading which threads wait for which locks">
                    {(report) => <Locks report={report} table={locksTable} />}
                </Answered>
            </section>
            <section aria-labelledby="threads">
                <h2 id="threads">Threads and their stacks</h2>
                <Answered answer={threads} query={ask.threads()} doing="Reading every thread's stack">
                    {(report) => <Threads report={report} focus={thread} locks={locks.status === 'done' ? locks.result : null} />}
                </Answered>
            </section>
        </div>
    );
}

/**
 * How a lock is taken. From .NET 11 the lock statement is a System.Threading.Lock behind Monitor, so the engine reports
 * that kind for both; the object locked tells them apart.
 */
const lockKind = (lock: HeldLock): string =>
    lock.kind === 'threading-lock' && lock.lockObject.type === 'System.Threading.Lock' ? 'System.Threading.Lock' : 'lock statement (Monitor)';

/** What each thread does with the locks: the lock it waits for, with its holder, and the locks it holds. */
interface LockState {
    readonly waitsFor: ReadonlyMap<number, HeldLock>;
    readonly holds: ReadonlyMap<number, readonly HeldLock[]>;
    readonly cycle: ReadonlySet<number>;
}

function lockState(report: LockReport | null): LockState {
    const waitsFor = new Map<number, HeldLock>();
    const holds = new Map<number, HeldLock[]>();
    for (const lock of report?.locks ?? []) {
        for (const waiter of lock.waiters) {
            waitsFor.set(waiter.managedThreadId, lock);
        }

        if (lock.owner !== null) {
            holds.set(lock.owner.managedThreadId, [...(holds.get(lock.owner.managedThreadId) ?? []), lock]);
        }
    }

    return { waitsFor, holds, cycle: lockCycles(report?.locks ?? []).threads };
}

function Locks({ report, table }: { report: LockReport; table: boolean }) {
    const expert = useExpert();
    const explorer = useExplorer();
    const place = useCurrentPlace();
    const cycle = lockCycles(report.locks);
    const ids = (threads: readonly { managedThreadId: number }[]) =>
        threads.map((t, i) => (
            <span key={t.managedThreadId}>
                {i > 0 && ', '}
                <ThreadLink id={t.managedThreadId} />
            </span>
        ));
    const show = (graph: boolean) => {
        if (explorer !== null && place?.tab === 'threads') {
            explorer.replace(graph ? { tab: 'threads', thread: place.thread } : { tab: 'threads', thread: place.thread, locks: 'table' });
        }
    };
    return (
        <>
            <Incomplete status={report.status} reasonCode={report.reasonCode} />
            {report.status !== 'failed' && (
                <p>
                    {report.waiting === 0
                        ? 'No thread waits for a lock that records who holds it.'
                        : `${plural(report.waiting, 'thread')} ${report.waiting === 1 ? 'waits' : 'wait'} for a lock.`}{' '}
                    {cycle.threads.size > 0 && (
                        <span className="cause-text">
                            Threads {[...cycle.threads].sort((a, b) => a - b).join(', ')} wait for each other in a cycle: a deadlock, so none of them can go on.
                        </span>
                    )}
                    {report.locks.length > 0 &&
                        ' Press a lock’s address to open its object, compare it with another, or see what keeps it alive, and a thread’s ID for its own stack.'}
                </p>
            )}
            {report.locks.length > 0 && explorer !== null && <ViewSwitch graph={!table} onChange={show} label="Show the locks as" />}
            {report.locks.length > 0 && !table && <WaitForGraphs report={report} />}
            {report.locks.length > 0 && table && (
                <div className="table-wrap" role="region" aria-label="The locks that threads wait for" tabIndex={0}>
                    <table className="changes explore-table locks">
                        <thead>
                            <tr>
                                <th scope="col">Lock</th>
                                <th scope="col">Held by thread</th>
                                <th scope="col">Waiting threads</th>
                                {expert && <th scope="col">Kept in</th>}
                                {expert && <th scope="col">SyncBlock</th>}
                                {expert && (
                                    <th scope="col" className="num">
                                        MonitorHeld
                                    </th>
                                )}
                                {expert && (
                                    <th scope="col" className="num">
                                        Recursion
                                    </th>
                                )}
                                {expert && (
                                    <th scope="col" className="num">
                                        Waiting, as the runtime counts
                                    </th>
                                )}
                                {expert && <th scope="col">Owner Thread object</th>}
                                {expert && <th scope="col">Owner OS thread ID</th>}
                                {expert && <th scope="col">System.Threading.Lock</th>}
                            </tr>
                        </thead>
                        <tbody>
                            {report.locks.map((lock) => (
                                <tr key={lock.lockObject.address} className={cycle.locks.has(lock.lockObject.address) ? 'growing' : undefined}>
                                    <th scope="row">
                                        <ObjectLink address={lock.lockObject.address}>{lock.lockObject.address}</ObjectLink>
                                        <LockNameSaid address={lock.lockObject.address} />{' '}
                                        <span className="small">
                                            <TypeLink type={lock.lockObject.type} />
                                        </span>
                                        <span className="small mute"> · {lockKind(lock)}</span>
                                    </th>
                                    <td>
                                        {lock.owner === null ? (
                                            <span className="mute">none, or not known</span>
                                        ) : (
                                            <ThreadLink id={lock.owner.managedThreadId} />
                                        )}
                                    </td>
                                    <td>{ids(lock.waiters)}</td>
                                    {expert && <LockStateCells lock={lock} />}
                                </tr>
                            ))}
                        </tbody>
                    </table>
                </div>
            )}
            {report.unknownWaiters.length > 0 && (
                <p>
                    {report.unknownWaiters.length === 1 ? 'Thread' : 'Threads'} {ids(report.unknownWaiters)}{' '}
                    {report.unknownWaiters.length === 1 ? 'waits' : 'wait'} for a lock that DumpMiner could not find from the stack.
                </p>
            )}
            <p className="small mute">
                Only a C# lock statement (Monitor) and System.Threading.Lock record who holds them. A thread waits for one when it is blocked taking it, and
                which lock is read from the thread's stack. Events, semaphores, tasks and reader-writer locks record no holder, so a thread that waits for one
                is not listed here: its stack below shows what it waits in.
            </p>
            {expert && <Sos commands={lockCommands(report.locks)} />}
        </>
    );
}

/** Where the runtime keeps a lock's state, in words. */
const STORAGE: Readonly<Record<NonNullable<HeldLock['state']>['storage'], string>> = {
    'thin-lock': 'the object’s header (thin lock)',
    'sync-block': 'a sync block',
    'lock-object': 'the System.Threading.Lock itself',
};

/** The runtime's state of a lock, as SOS's syncblk shows it: one cell for each column of the table's Expert view. */
function LockStateCells({ lock }: { lock: HeldLock }) {
    const state = lock.state;
    if (state === null) {
        return (
            <td colSpan={8} className="mute">
                not read: the dump does not say
            </td>
        );
    }

    return (
        <>
            <td>
                {STORAGE[state.storage]}
                {state.syncBlockIndex !== null && <span className="small mute"> {`index ${String(state.syncBlockIndex)}`}</span>}
            </td>
            <td className="mono">{state.syncBlock ?? 'none'}</td>
            <td className="num">{state.monitorHeld === null ? 'not read' : count(state.monitorHeld)}</td>
            <td className="num">{count(state.recursion)}</td>
            <td className="num">{state.waiting === null ? 'not known' : count(state.waiting)}</td>
            <td className="mono">{state.ownerThreadObject ?? 'none'}</td>
            <td className="mono">{lock.owner === null ? 'none' : `0x${lock.owner.osThreadId.toString(16)}`}</td>
            <td>{state.lock === null ? <span className="mute">none</span> : <ObjectLink address={state.lock} />}</td>
        </>
    );
}

/** The SOS commands that show the locks: syncblk with the index of each lock that has a sync block, or all of them. */
export function lockCommands(locks: readonly HeldLock[]): string[] {
    const indexes = locks.map((lock) => lock.state?.syncBlockIndex ?? null).filter((index) => index !== null);
    return indexes.length === 0 ? ['syncblk'] : [...new Set(indexes)].sort((a, b) => a - b).map((index) => `syncblk ${String(index)}`);
}

function Threads({ report, focus, locks }: { report: ThreadReport; focus: number | null; locks: LockReport | null }) {
    const expert = useExpert();
    const state = lockState(locks);
    const [filter, setFilter] = useKept('threads.filter', '');
    const focusGroup = focus === null ? -1 : report.groups.findIndex((g) => g.threads.some((t) => t.managedThreadId === focus));
    const shown = report.groups.map((group, index) => ({ group, index })).filter(({ group, index }) => index === focusGroup || groupMatches(group, filter));
    return (
        <>
            <Incomplete status={report.status} reasonCode={report.reasonCode} />
            {report.status !== 'failed' && (
                <p>
                    {plural(report.threads, 'live .NET thread')}
                    {report.groups.length < report.threads && `, in ${plural(report.groups.length, 'group')}: the threads of a group have the same stack`}. Each
                    stack starts with the method the thread is in; the program's own code is marked. Press a method to read its code, at the point the thread is
                    at.
                </p>
            )}
            {focus !== null && focusGroup < 0 && report.status !== 'failed' && (
                <p className="banner">Thread {focus} is not among the live .NET threads of this dump.</p>
            )}
            {report.groups.length > 1 && (
                <SearchField className="filter" value={filter} onChange={setFilter}>
                    <Label>Find threads by ID, method or module</Label>
                    <Input />
                </SearchField>
            )}
            {filter.trim() !== '' && (
                <p className="small mute" role="status">
                    {shown.length === 0 ? 'No thread matches.' : `${plural(shown.length, 'group')} of ${count(report.groups.length)}.`}
                </p>
            )}
            <ul className="plain thread-groups">
                {shown.map(({ group, index }) => (
                    <Group
                        key={group.stackSignature + String(index)}
                        group={group}
                        focus={index === focusGroup ? focus : null}
                        startOpen={report.groups.length <= OPEN_GROUPS}
                        locks={state}
                    />
                ))}
            </ul>
            {expert && <Sos commands={['clrstack -all']} />}
        </>
    );
}

function Group({ group, focus, startOpen, locks }: { group: ThreadGroup; focus: number | null; startOpen: boolean; locks: LockState }) {
    const expert = useExpert();
    const [open, setOpen] = useState(startOpen || focus !== null);
    const [allIds, setAllIds] = useState(false);
    // A thread gone to opens its group, also when the group was shown before.
    const [shownFocus, setShownFocus] = useState(focus);
    if (focus !== shownFocus) {
        setShownFocus(focus);
        if (focus !== null) {
            setOpen(true);
        }
    }

    const marked = useRef<HTMLSpanElement>(null);
    useEffect(() => {
        // The thread's ID is where the user came to.
        marked.current?.scrollIntoView({ block: 'center' });
        marked.current?.focus();
    }, [focus]);

    const ids = allIds ? group.threads : group.threads.slice(0, IDS_SHOWN);
    const { headline, top } = groupHeadline(group);
    return (
        <li className={focus === null ? 'thread-group' : 'thread-group focused'} data-signature={group.stackSignature}>
            <details open={open} onToggle={(event) => setOpen(event.currentTarget.open)}>
                <summary>
                    <span className="group-title">{headline}</span>{' '}
                    {group.threads.some((t) => locks.cycle.has(t.managedThreadId)) ? (
                        <span className="tag">In the deadlock</span>
                    ) : (
                        group.threads.some((t) => locks.waitsFor.has(t.managedThreadId)) && <span className="tag">Waits for a lock</span>
                    )}
                    {top !== null && <span className="group-where small">The innermost frame is in .NET’s own code: {top}.</span>}
                </summary>
                {open && (
                    <div className="group-body">
                        <p className="small">
                            {group.threads.length === 1 ? 'Thread' : 'Threads'}{' '}
                            {ids.map((t, i) => (
                                <span key={t.managedThreadId}>
                                    {i > 0 && ', '}
                                    {t.managedThreadId === focus ? (
                                        <span ref={marked} tabIndex={-1} className="here">
                                            {t.managedThreadId}
                                        </span>
                                    ) : (
                                        <ThreadLink id={t.managedThreadId} />
                                    )}
                                    {expert && <span className="mute mono"> (OS 0x{t.osThreadId.toString(16)})</span>}
                                </span>
                            ))}
                            {group.threads.length > ids.length && (
                                <>
                                    , and {count(group.threads.length - ids.length)} more.{' '}
                                    <Button className="react-aria-Button link" onPress={() => setAllIds(true)}>
                                        Show every thread ID
                                    </Button>
                                </>
                            )}
                            {ids.some((t) => t.managedThreadId !== focus) && (
                                <span className="mute">
                                    {' '}
                                    · press {ids.length === 1 ? 'the' : 'an'} ID for {ids.length === 1 ? 'the' : 'that'} thread’s own stack
                                </span>
                            )}
                        </p>
                        <ThreadLocks threads={group.threads} locks={locks} />
                        {expert && <StackSignature signature={group.stackSignature} />}
                        {focus === null ? (
                            <Frames frames={group.frames} total={group.frameCount} lowerBound={group.frameCountIsLowerBound} />
                        ) : (
                            <ThreadStack key={focus} thread={focus} locks={{ holds: locks.holds.get(focus) ?? [], waits: locks.waitsFor.get(focus) }} />
                        )}
                    </div>
                )}
            </details>
        </li>
    );
}

/** For each thread of a group that waits for or holds a lock: which, and who holds it. */
function ThreadLocks({ threads, locks }: { threads: ThreadGroup['threads']; locks: LockState }) {
    const lines = threads.flatMap((t) => {
        const id = t.managedThreadId;
        const waits = locks.waitsFor.get(id);
        const holds = locks.holds.get(id) ?? [];
        if (waits === undefined && holds.length === 0) {
            return [];
        }

        return [
            <li key={id}>
                Thread {id}
                {waits !== undefined && (
                    <>
                        {' '}
                        waits for the lock on <LockObject lock={waits} />
                        {waits.owner === null ? (
                            ', whose holder is not known'
                        ) : (
                            <>
                                , held by thread <ThreadLink id={waits.owner.managedThreadId} />
                            </>
                        )}
                    </>
                )}
                {waits !== undefined && holds.length > 0 && ', and'}
                {holds.length > 0 && (
                    <>
                        {' '}
                        holds the lock on{' '}
                        {holds.map((lock, i) => (
                            <span key={lock.lockObject.address}>
                                {i > 0 && ', '}
                                <LockObject lock={lock} />
                            </span>
                        ))}
                    </>
                )}
                .
            </li>,
        ];
    });
    return lines.length === 0 ? null : <ul className="plain small thread-locks">{lines}</ul>;
}

function LockObject({ lock }: { lock: HeldLock }) {
    return (
        <>
            <TypeLink type={lock.lockObject.type} /> <ObjectLink address={lock.lockObject.address} />
            <LockNameSaid address={lock.lockObject.address} />
        </>
    );
}
