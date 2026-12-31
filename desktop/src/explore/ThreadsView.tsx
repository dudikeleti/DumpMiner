import { useEffect, useRef, useState } from 'react';
import { Button, Input, Label, SearchField } from 'react-aria-components';
import { useExpert } from '../app/expert';
import type { HeldLock, LockReport, ThreadDetails, ThreadGroup, ThreadReport } from '../host/protocol';
import { Words } from '../report/Breakable';
import { Frames, lockSos, Sos, StackSignature } from '../report/Evidence';
import { count, plural } from '../report/format';
import { useNames } from '../report/names';
import { Answered, Incomplete } from './Answered';
import { useAnswer, useCurrentPlace, useExplorer, useKept } from './context';
import { ask } from './explore-session';
import { ViewSwitch } from './graphs/ViewSwitch';
import { LockNameSaid, WaitForGraphs } from './graphs/WaitForGraph';
import { ObjectLink, ThreadLink, TypeLink } from './links';
import { ThreadStack } from './StackView';
import { groupHeadline, groupMatches, groupRoles, isUnstarted, lockCycles, roleWords, runningThreads } from './threads';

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
    for (const lock of report?.locks.items ?? []) {
        for (const waiter of lock.waiters) {
            waitsFor.set(waiter.managedThreadId, lock);
        }

        if (lock.owner !== null) {
            holds.set(lock.owner.managedThreadId, [...(holds.get(lock.owner.managedThreadId) ?? []), lock]);
        }
    }

    return { waitsFor, holds, cycle: lockCycles(report?.locks.items ?? []).threads };
}

function Locks({ report, table }: { report: LockReport; table: boolean }) {
    const expert = useExpert();
    const explorer = useExplorer();
    const place = useCurrentPlace();
    const cycle = lockCycles(report.locks.items);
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
                        ? report.status === 'complete'
                            ? 'No thread waits for a lock that records who holds it.'
                            : 'No thread was found that waits for a lock.'
                        : `${plural(report.waiting, 'thread')} ${report.waiting === 1 ? 'waits' : 'wait'} for a lock.`}{' '}
                    {cycle.threads.size > 0 && (
                        <span className="cause-text">
                            Threads {[...cycle.threads].sort((a, b) => a - b).join(', ')} wait for each other in a cycle: a deadlock, so none of them can go on.
                        </span>
                    )}
                    {report.locks.items.length > 0 &&
                        ' Press a lock’s address to open its object, compare it with another, or see what keeps it alive, and a thread’s ID for its own stack.'}
                </p>
            )}
            {report.locks.items.length > 0 && explorer !== null && <ViewSwitch graph={!table} onChange={show} label="Show the locks as" />}
            {report.locks.items.length > 0 && !table && <WaitForGraphs report={report} />}
            {report.locks.items.length > 0 && table && (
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
                            {report.locks.items.map((lock) => (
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
            {expert && report.locks.items.length > 0 && <Sos commands={lockCommands(report.locks.items)} />}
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

/**
 * The SOS commands that show the locks: syncblk with the index of each lock that has a sync block, or all of them, and
 * dumpobj for a System.Threading.Lock, which keeps its state in its own fields.
 */
export function lockCommands(locks: readonly HeldLock[]): string[] {
    const indexes = locks
        .map((lock) => (lock.lockObject.type === 'System.Threading.Lock' ? null : (lock.state?.syncBlockIndex ?? null)))
        .filter((index) => index !== null);
    const direct = lockSos(locks).filter((command) => command !== 'syncblk');
    return indexes.length === 0 ? lockSos(locks) : [...[...new Set(indexes)].sort((a, b) => a - b).map((index) => `syncblk ${String(index)}`), ...direct];
}

function Threads({ report, focus, locks }: { report: ThreadReport; focus: number | null; locks: LockReport | null }) {
    const expert = useExpert();
    const state = lockState(locks);
    const details = runningThreads(report);
    const [filter, setFilter] = useKept('threads.filter', '');
    const focusGroup = focus === null ? -1 : report.groups.findIndex((g) => g.threads.some((t) => t.managedThreadId === focus));
    const shown = report.groups
        .map((group, index) => ({ group, index }))
        .filter(({ group, index }) => index === focusGroup || groupMatches(group, filter, details));
    const unknown = report.threadList.filter((t) => t.managedThreadId === null).length;
    return (
        <>
            <Incomplete status={report.status} reasonCode={report.reasonCode} />
            {report.status !== 'failed' && (
                <p>
                    {plural(report.threads, 'live .NET thread')}
                    {report.groups.length < report.threads && `, in ${plural(report.groups.length, 'group')}: the threads of a group have the same stack`}. Each
                    stack starts with the method the thread is in; the program's own code is marked. Press a method to read its code, at the point the thread is
                    at.
                    {unknown > 0 &&
                        ` The process had ${plural(unknown, 'other thread')} as well, which never ran .NET code: the runtime has no record of ${unknown === 1 ? 'it' : 'them'}, so ${unknown === 1 ? 'it has' : 'they have'} no .NET stack.`}
                </p>
            )}
            {expert && report.threadList.length > 0 && <ThreadTable threads={report.threadList} />}
            {focus !== null && focusGroup < 0 && report.status !== 'failed' && (
                <p className="banner">Thread {focus} is not among the live .NET threads of this dump.</p>
            )}
            {report.groups.length > 1 && (
                <SearchField className="filter" value={filter} onChange={setFilter}>
                    <Label>Find threads by ID, name, role, method or module</Label>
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
                        details={details}
                    />
                ))}
            </ul>
            {expert && <Sos commands={['clrstack -all']} />}
        </>
    );
}

function Group({
    group,
    focus,
    startOpen,
    locks,
    details,
}: {
    group: ThreadGroup;
    focus: number | null;
    startOpen: boolean;
    locks: LockState;
    details: ReadonlyMap<number, ThreadDetails>;
}) {
    const expert = useExpert();
    const roles = groupRoles(group.threads, details);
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

    const names = useNames();
    const ids = allIds ? group.threads : group.threads.slice(0, IDS_SHOWN);
    const { headline, top } = groupHeadline(group, names);
    return (
        <li className={focus === null ? 'thread-group' : 'thread-group focused'} data-signature={group.stackSignature}>
            <details open={open} onToggle={(event) => setOpen(event.currentTarget.open)}>
                <summary>
                    <span className="group-title">{headline}</span>{' '}
                    {roles.shared.map((role) => (
                        <span key={role} className="tag role">
                            {role}
                        </span>
                    ))}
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
                            {group.threads.length === 1 ? 'Thread' : 'Threads'}
                            {roles.name !== null && <> named “{roles.name}”:</>}{' '}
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
                                    {roles.own.has(t.managedThreadId) && <> · {roles.own.get(t.managedThreadId)?.join(', ')}</>}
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

/** A column of the thread table: its header, and how its rows sort when the user sorts by it. */
interface ThreadColumn {
    readonly label: string;
    readonly compare?: (a: ThreadDetails, b: ThreadDetails) => number;
}

/** Orders by a number, rows without one last. */
const byNumber =
    (value: (t: ThreadDetails) => number | null) =>
    (a: ThreadDetails, b: ThreadDetails): number =>
        (value(a) ?? Number.MAX_SAFE_INTEGER) - (value(b) ?? Number.MAX_SAFE_INTEGER);

/** Orders by text, rows without any last. */
const byText =
    (value: (t: ThreadDetails) => string | null) =>
    (a: ThreadDetails, b: ThreadDetails): number => {
        const [x, y] = [value(a), value(b)];
        return x === y ? 0 : x === null ? 1 : y === null ? -1 : x.localeCompare(y);
    };

const rolesSaid = (thread: ThreadDetails): string => thread.roles.flatMap((r) => roleWords(r) ?? []).join(', ');

/** The columns of SOS's clrthreads, then the thread's name and roles, and the exception clrthreads ends with. */
const THREAD_COLUMNS: readonly ThreadColumn[] = [
    { label: 'DBG', compare: byNumber((t) => t.debuggerIndex) },
    { label: 'ID', compare: byNumber((t) => t.managedThreadId) },
    { label: 'OS ID', compare: byNumber((t) => (t.osThreadId === 0 ? null : t.osThreadId)) },
    { label: 'ThreadOBJ' },
    { label: 'State', compare: byNumber((t) => (t.state === null ? null : Number.parseInt(t.state, 16))) },
    { label: 'GC mode', compare: byText((t) => t.gcMode) },
    { label: 'GC alloc context' },
    { label: 'Domain' },
    { label: 'Lock count', compare: byNumber((t) => t.lockCount) },
    { label: 'Apt', compare: byText((t) => t.apartment) },
    { label: 'Name', compare: byText((t) => t.name) },
    { label: 'Roles', compare: byText((t) => (t.roles.length === 0 ? null : rolesSaid(t))) },
    { label: 'Exception', compare: byText((t) => t.currentException?.type ?? null) },
];

const APARTMENT: Record<NonNullable<ThreadDetails['apartment']>, string> = { none: 'none', sta: 'STA', mta: 'MTA', neutral: 'NTA' };

/**
 * Every thread of the dump in a row, as SOS's clrthreads lists them: the threads the runtime knows, running, ended or
 * not started yet, then the operating system threads it has no record of. A column's header sorts by it; pressed again, the other way.
 */
function ThreadTable({ threads }: { threads: readonly ThreadDetails[] }) {
    const [sort, setSort] = useState<{ column: number; descending: boolean } | null>(null);
    const column = sort === null ? undefined : THREAD_COLUMNS[sort.column];
    const rows =
        sort === null || column?.compare === undefined ? threads : [...threads].sort((a, b) => (sort.descending ? -1 : 1) * (column.compare?.(a, b) ?? 0));
    const press = (index: number) => setSort(sort?.column === index ? { column: index, descending: !sort.descending } : { column: index, descending: false });
    const unstarted = threads.filter(isUnstarted).length;
    const ended = threads.filter((t) => t.managedThreadId !== null && !t.isAlive).length - unstarted;
    const unknown = threads.filter((t) => t.managedThreadId === null).length;
    return (
        <section aria-labelledby="thread-table" className="thread-table">
            <h3 id="thread-table">Every thread</h3>
            <p className="small">
                {plural(threads.length - unknown, 'thread')} the runtime knows
                {ended > 0 && `, ${count(ended)} of them ended and waiting for their Thread object to be collected`}
                {unstarted > 0 && `, ${count(unstarted)} not started yet`}
                {unknown > 0 && `, and ${plural(unknown, 'operating system thread')} it has no record of`}. DBG is the thread’s number in the dump, as
                dotnet-dump’s threads and setthread number them.
                {threads.some((t) => t.lockCount === -1) &&
                    ' A lock count of −1 means this runtime does not count the monitors a thread holds; the locks above say who holds what.'}
            </p>
            <div className="table-wrap" role="region" aria-label="Every thread, as clrthreads lists them" tabIndex={0}>
                <table className="changes explore-table thread-rows">
                    <thead>
                        <tr>
                            {THREAD_COLUMNS.map((c, i) => (
                                <th
                                    key={c.label}
                                    scope="col"
                                    aria-sort={c.compare === undefined ? undefined : sort?.column !== i ? 'none' : sort.descending ? 'descending' : 'ascending'}
                                >
                                    {c.compare === undefined ? (
                                        c.label
                                    ) : (
                                        <Button className="react-aria-Button link sort" onPress={() => press(i)}>
                                            {c.label}
                                            <span aria-hidden="true">{sort?.column !== i ? '' : sort.descending ? ' ▼' : ' ▲'}</span>
                                        </Button>
                                    )}
                                </th>
                            ))}
                        </tr>
                    </thead>
                    <tbody>
                        {rows.map((t) => (
                            <ThreadRow key={`${String(t.managedThreadId)}-${String(t.osThreadId)}-${t.address ?? ''}`} thread={t} />
                        ))}
                    </tbody>
                </table>
            </div>
            <Sos commands={['clrthreads', 'threads']} />
        </section>
    );
}

function ThreadRow({ thread: t }: { thread: ThreadDetails }) {
    const none = <span className="mute">none</span>;
    const known = t.managedThreadId !== null;
    const roles = [
        ...(known ? (t.isAlive ? [] : [isUnstarted(t) ? 'not started' : 'ended']) : ['no .NET thread']),
        ...t.roles.flatMap((r) => roleWords(r) ?? []),
    ];
    return (
        <tr className={t.isAlive ? undefined : 'mute'}>
            <td className="num">{t.debuggerIndex ?? none}</td>
            <th scope="row" className="num">
                {t.managedThreadId === null ? none : t.isAlive ? <ThreadLink id={t.managedThreadId} /> : t.managedThreadId}
            </th>
            <td className="mono">{t.osThreadId === 0 ? none : `0x${t.osThreadId.toString(16)}`}</td>
            <td className="mono">{t.address}</td>
            <td>
                {t.state !== null && <span className="mono">{t.state}</span>}
                {t.stateFlags !== null && t.stateFlags.length > 0 && (
                    <span className="small mute state-flags">
                        <Words text={t.stateFlags.join(', ')} />
                    </span>
                )}
            </td>
            <td>{t.gcMode}</td>
            <td className="mono small">{t.allocationContext === null ? known && none : `${t.allocationContext.start}:${t.allocationContext.end}`}</td>
            <td className="mono">{t.domain}</td>
            <td className="num">{t.lockCount === null ? null : t.lockCount < 0 ? `−${String(-t.lockCount)}` : t.lockCount}</td>
            <td>{t.apartment === null ? null : APARTMENT[t.apartment]}</td>
            <td>{t.name !== null && <Words text={t.name} />}</td>
            <td>
                <Words text={roles.join(', ')} />
            </td>
            <td>
                {t.currentException !== null && (
                    <>
                        <TypeLink type={t.currentException.type} /> <ObjectLink address={t.currentException.address} />
                    </>
                )}
            </td>
        </tr>
    );
}
