import { Fragment, type ReactNode } from 'react';
import { useExpert } from '../app/expert';
import type { AsyncChain, AsyncReport, QueuedTimer, QueuedWorkItem, ThreadPoolReport, TimerReport } from '../host/protocol';
import { Breakable } from '../report/Breakable';
import { Sos } from '../report/Evidence';
import { count, plural } from '../report/format';
import { TypeName } from '../report/names';
import { Answered, Incomplete } from './Answered';
import {
    alike,
    allBusy,
    asyncSummary,
    awaitShape,
    type AwaitNode,
    callbackWords,
    callTree,
    chainGroups,
    chainWaitWords,
    firesWords,
    frameWords,
    methodWords,
    objectsOf,
    poolSummary,
    TIMER_KIND,
    timersSummary,
    waitCountsWords,
    WORK_ITEM_KIND,
} from './async-words';
import { useAnswer, useExplorer, useKept } from './context';
import { ask } from './explore-session';
import { Segmented } from './graphs/ViewSwitch';
import { Pager } from './HeapParts';
import { MethodTableLink, ObjectLink, PlaceLink, ThreadLink, TypeLink } from './links';
import { codePlace, threadsListPlace, type ThreadsList } from './places';

type Callback = NonNullable<QueuedWorkItem['callback']>;
type ObjectRef = NonNullable<QueuedWorkItem['target']>;
type PoolRole = ThreadPoolReport['threads'][number]['role'];
type QueueKind = QueuedWorkItem['queue'];

const LISTS: readonly { list: ThreadsList | null; name: string }[] = [
    { list: null, name: 'Threads and locks' },
    { list: 'pool', name: 'Thread pool' },
    { list: 'timers', name: 'Timers' },
    { list: 'async', name: 'Async calls' },
];

/** The lists of the threads view, the one shown marked: the threads' stacks, the thread pool, the timers and the async calls. */
export function ThreadsNav({ current }: { current: ThreadsList | null }) {
    return (
        <nav aria-label="Threads, thread pool, timers and async calls" className="heap-nav small">
            <ul className="plain">
                {LISTS.map(({ list, name }) => (
                    <li key={name} aria-current={list === current ? 'page' : undefined}>
                        {list === current ? <b>{name}</b> : <PlaceLink to={threadsListPlace(list)}>{name}</PlaceLink>}
                    </li>
                ))}
            </ul>
        </nav>
    );
}

/** The thread pool, the timers or the chains of async calls, from the item `skip`. */
export function ThreadsLists({ view, skip }: { view: ThreadsList; skip: number }) {
    return (
        <div className="explore threads-lists">
            {view === 'pool' && <ThreadPoolView skip={skip} />}
            {view === 'timers' && <TimersView skip={skip} />}
            {view === 'async' && <AsyncView skip={skip} />}
        </div>
    );
}

/** Turns a page of a list without a step back, as the heap's lists do. */
function useTurn(list: ThreadsList): (skip: number) => void {
    const explorer = useExplorer();
    return (skip) => explorer?.replace(threadsListPlace(list, skip));
}

/** A method that goes to its code when the runtime names its descriptor: in words, or by its full name for an expert. */
function MethodName({ callback, full }: { callback: Callback | null; full: boolean }) {
    if (callback === null) {
        return <span className="mute">{callbackWords(null)}</span>;
    }

    const name = full ? callback.name : methodWords(callback.name);
    return callback.methodDesc === null ? (
        <span className={full ? 'mono' : undefined}>
            <Breakable text={name} />
        </span>
    ) : (
        <PlaceLink to={codePlace(callback.methodDesc)} mono={full}>
            {name}
        </PlaceLink>
    );
}

/** An object by its address and full type, as SOS lists one; nothing when there is none. */
function ObjectCell({ value }: { value: ObjectRef | null }) {
    return value === null ? (
        <span className="mute">none</span>
    ) : (
        <>
            <ObjectLink address={value.address} />{' '}
            <span className="small">
                <TypeLink type={value.type} full />
            </span>
        </>
    );
}

function Notes({ notes }: { notes: readonly string[] }) {
    return notes.map((note) => (
        <p key={note} className="small mute">
            {note}
        </p>
    ));
}

const ROLE: Readonly<Record<PoolRole, [one: string, many: string]>> = {
    worker: ['Worker', 'Workers'],
    'io-completion': ['I/O completion thread', 'I/O completion threads'],
    gate: ['Gate thread, which adds workers when work waits', 'Gate threads'],
    wait: ['Wait thread, which waits for registered handles', 'Wait threads'],
    'io-poller': ['I/O poller', 'I/O pollers'],
};

/** A queue of the pool in words, as SOS names it in Expert: `[Global]`, or a worker's local queue. */
function queueName(kind: QueueKind, index: number | null, owner: { managedThreadId: number } | null, exitedOwner: number | null, expert: boolean): ReactNode {
    if (expert) {
        const name = { 'high-priority': 'High priority', global: 'Global', 'low-priority': 'Low priority', assignable: 'Assignable', local: 'Local' }[kind];
        return `[${name}${index === null ? '' : ` ${String(index)}`}]`;
    }

    if (kind === 'local') {
        return owner === null ? (
            exitedOwner === null ? (
                'a worker’s own queue'
            ) : (
                `the own queue of thread ${String(exitedOwner)}, which has exited`
            )
        ) : (
            <>
                the own queue of thread <ThreadLink id={owner.managedThreadId} />
            </>
        );
    }

    return { 'high-priority': 'the high priority queue', global: 'the global queue', 'low-priority': 'the low priority queue', assignable: 'a shared queue' }[
        kind
    ];
}

/** The thread pool: its counters as SOS prints them, its threads, and the work items that wait in its queues. */
function ThreadPoolView({ skip }: { skip: number }) {
    const session = useExplorer()?.session ?? null;
    const expert = useExpert();
    const query = ask.threadpool(skip);
    const answer = useAnswer(session, query);
    return (
        <section aria-labelledby="pool">
            <h2 id="pool" tabIndex={-1}>
                The thread pool
            </h2>
            <p>
                The thread pool runs short pieces of work on a few shared threads, its workers: Task.Run, the code after an await, timer callbacks and
                ThreadPool.QueueUserWorkItem. Work that waits in its queues runs only when a worker is free, so work that blocks a worker delays everything
                behind it.
            </p>
            <Answered answer={answer} query={query} doing="Reading the thread pool and its queues">
                {(report) => <ThreadPool report={report} />}
            </Answered>
            {expert && <Sos commands={['threadpool -wi']} />}
        </section>
    );
}

function ThreadPool({ report }: { report: ThreadPoolReport }) {
    const expert = useExpert();
    const turn = useTurn('pool');
    const { counters, workItems } = report;
    const summary = poolSummary(report);
    return (
        <>
            <Incomplete status={report.status} reasonCode={report.reasonCode} />
            {summary !== '' && (
                <p className="verdict-line">
                    {summary}{' '}
                    {allBusy(report) && (
                        <span className="cause-text">
                            Every worker is busy while work waits, so that work runs only once a worker is free or the pool adds one.
                        </span>
                    )}
                </p>
            )}
            <Notes notes={report.notes} />
            {expert && counters !== null && <Counters counters={counters} />}
            {report.callbacks.length > 0 && (
                <div className="table-wrap">
                    <table className="changes explore-table pool-callbacks">
                        <caption className="small mute">What the waiting work items run, most first</caption>
                        <thead>
                            <tr>
                                <th scope="col" className="num">
                                    Work items
                                </th>
                                <th scope="col">Runs</th>
                                <th scope="col">How</th>
                                {expert && <th scope="col">Work item type</th>}
                            </tr>
                        </thead>
                        <tbody>
                            {report.callbacks.map((group, i) => (
                                <tr key={`${group.callback?.name ?? ''} ${group.kind} ${String(i)}`}>
                                    <td className="num">{count(group.count)}</td>
                                    <th scope="row">
                                        <MethodName callback={group.callback} full={expert} />
                                    </th>
                                    <td>{WORK_ITEM_KIND[group.kind]}</td>
                                    {expert && (
                                        <td>{group.itemType === null ? <span className="mute">several</span> : <TypeLink type={group.itemType} full />}</td>
                                    )}
                                </tr>
                            ))}
                        </tbody>
                    </table>
                </div>
            )}
            {report.threads.length > 0 && (expert ? <PoolThreadTable threads={report.threads} /> : <PoolThreads threads={report.threads} />)}
            {expert && report.queues !== null && report.queues.length > 0 && (
                <div className="table-wrap">
                    <table className="changes explore-table pool-queues">
                        <caption className="small mute">The queues</caption>
                        <thead>
                            <tr>
                                <th scope="col">Queue</th>
                                <th scope="col">Address</th>
                                <th scope="col">Owner</th>
                                <th scope="col" className="num">
                                    Work items
                                </th>
                            </tr>
                        </thead>
                        <tbody>
                            {report.queues.map((queue) => (
                                <tr key={queue.address}>
                                    <th scope="row" className="mono">
                                        {queueName(queue.kind, queue.index, queue.owner, queue.exitedOwner, true)}
                                    </th>
                                    <td>
                                        <ObjectLink address={queue.address} />
                                    </td>
                                    <td>
                                        {queue.owner !== null ? (
                                            <ThreadLink id={queue.owner.managedThreadId} />
                                        ) : queue.exitedOwner !== null ? (
                                            `${String(queue.exitedOwner)} (exited)`
                                        ) : (
                                            <span className="mute">none</span>
                                        )}
                                    </td>
                                    <td className="num">{count(queue.count)}</td>
                                </tr>
                            ))}
                        </tbody>
                    </table>
                </div>
            )}
            {workItems !== null && workItems.total === 0 && <p>No work item waits in the pool’s queues.</p>}
            {workItems !== null && workItems.items.length > 0 && (
                <div className="table-wrap">
                    <table className="changes explore-table pool-items">
                        <caption className="small mute">The waiting work items, in the order the pool’s queues hold them</caption>
                        <thead>
                            <tr>
                                {expert && <th scope="col">Queue</th>}
                                <th scope="col">Work item</th>
                                <th scope="col">Runs</th>
                                {expert ? (
                                    <>
                                        <th scope="col">Delegate</th>
                                        <th scope="col">Target</th>
                                        <th scope="col">State</th>
                                    </>
                                ) : (
                                    <th scope="col">Waits in</th>
                                )}
                            </tr>
                        </thead>
                        <tbody>
                            {workItems.items.map((item, i) => (
                                <tr key={item.address ?? `item ${String(workItems.skip + i)}`}>
                                    {expert && <td className="mono">{queueName(item.queue, item.queueIndex, item.owner, item.exitedOwner, true)}</td>}
                                    <th scope="row">
                                        {item.address === null ? (
                                            <span className="mute">being queued</span>
                                        ) : expert ? (
                                            <>
                                                <ObjectLink address={item.address} />{' '}
                                                {item.type !== null && (
                                                    <span className="small">
                                                        <TypeLink type={item.type} full />
                                                    </span>
                                                )}
                                            </>
                                        ) : (
                                            <ObjectLink address={item.address}>
                                                <TypeName type={item.type ?? item.address} />
                                            </ObjectLink>
                                        )}
                                    </th>
                                    <td>
                                        <MethodName callback={item.callback} full={expert} />
                                    </td>
                                    {expert ? (
                                        <>
                                            <td>{item.delegate === null ? <span className="mute">none</span> : <ObjectLink address={item.delegate} />}</td>
                                            <td>
                                                <ObjectCell value={item.target} />
                                            </td>
                                            <td>
                                                <ObjectCell value={item.state} />
                                            </td>
                                        </>
                                    ) : (
                                        <td>{queueName(item.queue, item.queueIndex, item.owner, item.exitedOwner, false)}</td>
                                    )}
                                </tr>
                            ))}
                        </tbody>
                    </table>
                </div>
            )}
            {workItems !== null && workItems.total > workItems.items.length && (
                <Pager
                    first={workItems.skip}
                    shown={workItems.items.length}
                    total={workItems.total}
                    noun="work items"
                    hasNext={workItems.truncated}
                    onTurn={turn}
                />
            )}
        </>
    );
}

/** The thread pool's counters under the names SOS gives them. */
function Counters({ counters }: { counters: NonNullable<ThreadPoolReport['counters']> }) {
    const kind = { portable: 'Portable', windows: 'Windows', native: 'native (C++)' }[counters.kind];
    const ports = counters.completionPorts;
    const facts: [string, string][] = [
        ['Thread pool', kind],
        ['CPU utilization', `${String(counters.cpuUtilization)}%`],
        ['Workers Total', count(counters.workersTotal)],
        ['Workers Running', count(counters.workersRunning)],
        ['Workers Idle', count(counters.workersIdle)],
        ...(counters.workersRetired > 0 ? ([['Workers Retired', count(counters.workersRetired)]] as [string, string][]) : []),
        ['Worker Min Limit', count(counters.minThreads)],
        ['Worker Max Limit', count(counters.maxThreads)],
        ...(counters.windowsThreads === null ? [] : ([['Windows thread pool threads', count(counters.windowsThreads)]] as [string, string][])),
        ...(ports === null
            ? []
            : ([
                  [
                      'Completion Port Threads',
                      `Total ${count(ports.total)}, Free ${count(ports.free)}, MaxFree ${count(ports.maxFree)}, CurrentLimit ${count(ports.currentLimit)}, MinLimit ${count(ports.minLimit)}, MaxLimit ${count(ports.maxLimit)}`,
                  ],
              ] as [string, string][])),
    ];
    return (
        <>
            <dl className="facts pool-counters">
                {facts.map(([name, value]) => (
                    <Fragment key={name}>
                        <dt>{name}</dt>
                        <dd>{value}</dd>
                    </Fragment>
                ))}
            </dl>
            {counters.workRequests !== null && counters.workRequests.length > 0 && (
                <div className="table-wrap">
                    <table className="changes explore-table pool-requests">
                        <caption className="small mute">Work requests of the native thread pool</caption>
                        <thead>
                            <tr>
                                <th scope="col">Function</th>
                                <th scope="col">Context</th>
                                <th scope="col">Timer callback</th>
                            </tr>
                        </thead>
                        <tbody>
                            {counters.workRequests.map((request, i) => (
                                <tr key={`${request.function} ${request.context} ${String(i)}`}>
                                    <th scope="row" className="mono">
                                        {request.function}
                                    </th>
                                    <td className="mono">{request.context}</td>
                                    <td>{request.isTimerCallback ? 'yes' : 'no'}</td>
                                </tr>
                            ))}
                        </tbody>
                    </table>
                </div>
            )}
        </>
    );
}

/** The pool's threads by what they do, each going to its stack. */
function PoolThreads({ threads }: { threads: ThreadPoolReport['threads'] }) {
    const roles = new Map<PoolRole, number[]>();
    for (const thread of threads) {
        roles.set(thread.role, [...(roles.get(thread.role) ?? []), thread.thread.managedThreadId]);
    }

    return (
        <ul className="plain pool-threads">
            {[...roles].map(([role, ids]) => (
                <li key={role}>
                    {ROLE[role][ids.length === 1 ? 0 : 1]}:{' '}
                    {ids.map((id, i) => (
                        <span key={id}>
                            {i > 0 && ', '}
                            <ThreadLink id={id} />
                        </span>
                    ))}
                </li>
            ))}
        </ul>
    );
}

function PoolThreadTable({ threads }: { threads: ThreadPoolReport['threads'] }) {
    return (
        <div className="table-wrap">
            <table className="changes explore-table pool-threads">
                <caption className="small mute">The pool’s threads</caption>
                <thead>
                    <tr>
                        <th scope="col">Thread</th>
                        <th scope="col">OS thread</th>
                        <th scope="col">Role</th>
                        <th scope="col">Name</th>
                    </tr>
                </thead>
                <tbody>
                    {threads.map((thread) => (
                        <tr key={thread.thread.managedThreadId}>
                            <th scope="row">
                                <ThreadLink id={thread.thread.managedThreadId} />
                            </th>
                            <td className="mono">0x{thread.thread.osThreadId.toString(16)}</td>
                            <td className="nowrap">{thread.role}</td>
                            <td>{thread.name ?? <span className="mute">none</span>}</td>
                        </tr>
                    ))}
                </tbody>
            </table>
        </div>
    );
}

/** The timers in the runtime's timer queues: what each calls, and when. */
function TimersView({ skip }: { skip: number }) {
    const session = useExplorer()?.session ?? null;
    const expert = useExpert();
    const query = ask.timers(skip);
    const answer = useAnswer(session, query);
    return (
        <section aria-labelledby="timers">
            <h2 id="timers" tabIndex={-1}>
                Timers
            </h2>
            <p>
                Every timer that is set: System.Threading.Timer, System.Timers.Timer, PeriodicTimer, Task.Delay and the timeouts of CancellationTokenSource.
                When a timer fires, the thread pool runs its callback. A timer that is never stopped keeps its callback, and everything that references, alive.
            </p>
            <Answered answer={answer} query={query} doing="Reading the timer queues">
                {(report) => <Timers report={report} />}
            </Answered>
            {expert && <Sos commands={['timerinfo']} />}
        </section>
    );
}

/** What a timer calls: a System.Timers.Timer's Elapsed handlers rather than its own callback. */
const called = (timer: QueuedTimer): Callback | null => timer.elapsedHandlers?.[0] ?? timer.callback;

function Timers({ report }: { report: TimerReport }) {
    const expert = useExpert();
    const turn = useTurn('timers');
    const { timers } = report;
    return (
        <>
            <Incomplete status={report.status} reasonCode={report.reasonCode} />
            {timers !== null && <p className="verdict-line">{timersSummary(report)}</p>}
            <Notes notes={report.notes} />
            {report.callbacks.length > 0 && (
                <div className="table-wrap">
                    <table className="changes explore-table timer-callbacks">
                        <caption className="small mute">What the timers call, most first</caption>
                        <thead>
                            <tr>
                                <th scope="col" className="num">
                                    Timers
                                </th>
                                <th scope="col">Calls</th>
                                <th scope="col">Made by</th>
                                <th scope="col">Fire</th>
                            </tr>
                        </thead>
                        <tbody>
                            {report.callbacks.map((group, i) => (
                                <tr key={`${group.callback?.name ?? ''} ${group.kind} ${String(i)}`}>
                                    <td className="num">{count(group.count)}</td>
                                    <th scope="row">
                                        <MethodName callback={group.callback} full={expert} />
                                    </th>
                                    <td>{TIMER_KIND[group.kind]}</td>
                                    <td>
                                        {group.periodic === 0
                                            ? 'once'
                                            : group.period !== null && group.periodic === group.count
                                              ? firesWords({ dueTime: group.period, period: group.period })
                                              : `${count(group.periodic)} again and again`}
                                    </td>
                                </tr>
                            ))}
                        </tbody>
                    </table>
                </div>
            )}
            {expert && report.queues.length > 0 && (
                <div className="table-wrap">
                    <table className="changes explore-table timer-queues">
                        <caption className="small mute">The timer queues, one for each processor</caption>
                        <thead>
                            <tr>
                                <th scope="col">Queue</th>
                                <th scope="col">Address</th>
                                <th scope="col" className="num">
                                    Short list (S)
                                </th>
                                <th scope="col" className="num">
                                    Long list (L)
                                </th>
                            </tr>
                        </thead>
                        <tbody>
                            {report.queues.map((queue) => (
                                <tr key={queue.address}>
                                    <th scope="row">{queue.index}</th>
                                    <td>
                                        <ObjectLink address={queue.address} />
                                    </td>
                                    <td className="num">{count(queue.shortTimers)}</td>
                                    <td className="num">{count(queue.longTimers)}</td>
                                </tr>
                            ))}
                        </tbody>
                    </table>
                </div>
            )}
            {timers !== null && timers.items.length > 0 && (
                <div className="table-wrap">
                    <table className="changes explore-table timers">
                        <caption className="small mute">{expert ? 'As timerinfo lists them' : 'Each timer'}</caption>
                        <thead>
                            <tr>
                                <th scope="col">Timer</th>
                                {expert && <th scope="col">List</th>}
                                {expert ? (
                                    <>
                                        <th scope="col" className="num">
                                            Due (ms)
                                        </th>
                                        <th scope="col" className="num">
                                            Every (ms)
                                        </th>
                                    </>
                                ) : (
                                    <th scope="col">Fires</th>
                                )}
                                <th scope="col">Calls</th>
                                {expert && (
                                    <>
                                        <th scope="col">State</th>
                                        <th scope="col">Target</th>
                                    </>
                                )}
                            </tr>
                        </thead>
                        <tbody>
                            {timers.items.map((timer) => (
                                <tr key={timer.address}>
                                    <th scope="row">
                                        {expert ? (
                                            <ObjectLink address={timer.address} />
                                        ) : (
                                            <ObjectLink address={timer.address}>{TIMER_KIND[timer.kind]}</ObjectLink>
                                        )}
                                    </th>
                                    {expert && (
                                        <td className="mono">
                                            {timer.list === 'short-timers' ? '(S)' : timer.list === 'long-timers' ? '(L)' : '(all)'} queue {timer.queue}
                                        </td>
                                    )}
                                    {expert ? (
                                        <>
                                            <td className="num">{count(timer.dueTime)}</td>
                                            <td className="num">{timer.period === null ? '------' : count(timer.period)}</td>
                                        </>
                                    ) : (
                                        <td>{firesWords(timer)}</td>
                                    )}
                                    <td>
                                        {expert ? (
                                            <>
                                                <MethodName callback={timer.callback} full />
                                                {timer.elapsedHandlers?.map((handler) => (
                                                    <span key={handler.name} className="small">
                                                        {' '}
                                                        raises Elapsed for <MethodName callback={handler} full />
                                                    </span>
                                                ))}
                                            </>
                                        ) : (
                                            <MethodName callback={called(timer)} full={false} />
                                        )}
                                    </td>
                                    {expert && (
                                        <>
                                            <td>
                                                <ObjectCell value={timer.state} />
                                            </td>
                                            <td>
                                                <ObjectCell value={timer.target} />
                                            </td>
                                        </>
                                    )}
                                </tr>
                            ))}
                        </tbody>
                    </table>
                </div>
            )}
            {timers !== null && timers.total > timers.items.length && (
                <Pager first={timers.skip} shown={timers.items.length} total={timers.total} noun="timers" hasNext={timers.truncated} onTurn={turn} />
            )}
        </>
    );
}

/** How the numbers of the chains listed compare with SOS's, when the list leaves the chains of tasks alone out. */
const TASKS_NOTE =
    'The STACK numbers are those of dumpasync --tasks, which also lists the chains of tasks alone. dumpasync without --tasks leaves them out, so its numbers differ.';

/** How SOS shows a chain through a call that runtime async runs. */
const SPLIT_NOTE =
    'dumpasync ends a chain at a call that .NET runs without a state machine (runtime async), names none of its methods, and starts another STACK at its task, so its numbers differ from those here.';

/** The chains of async calls that have not completed: who awaits what, down to the thread that blocks on one. */
function AsyncView({ skip }: { skip: number }) {
    const session = useExplorer()?.session ?? null;
    const expert = useExpert();
    const [tasks, setTasks] = useKept('async.tasks', false);
    const query = ask.async(skip, tasks);
    const answer = useAnswer(session, query);
    const turn = useTurn('async');
    return (
        <section aria-labelledby="async">
            <h2 id="async" tabIndex={-1}>
                Async calls
            </h2>
            <p>
                An async method that awaits something not yet done is suspended: the heap holds it, and no thread runs it, so no thread’s stack shows it. Each
                chain starts at what is awaited and goes out to the callers that await it in turn, and to any thread that blocks until it completes.
            </p>
            <Segmented
                label="Chains to list"
                value={tasks ? 'all' : 'methods'}
                options={[
                    ['methods', 'Those through an async method'],
                    ['all', 'Also tasks no async method awaits'],
                ]}
                onChange={(chosen) => {
                    setTasks(chosen === 'all');
                    if (skip !== 0) {
                        turn(0);
                    }
                }}
            />
            <Answered answer={answer} query={query} doing="Following the tasks on the heap: this walks the heap">
                {(report) => <Async report={report} onTurn={turn} />}
            </Answered>
            {expert && (
                <Sos
                    commands={['dumpasync --tasks', 'dumpasync --stats']}
                    {...(answer.status === 'done' && (answer.result.counts.runtimeAsyncMethods ?? 0) > 0
                        ? { note: SPLIT_NOTE }
                        : tasks
                          ? {}
                          : { note: TASKS_NOTE })}
                />
            )}
        </section>
    );
}

function Async({ report, onTurn }: { report: AsyncReport; onTurn: (skip: number) => void }) {
    const expert = useExpert();
    const { chains, counts } = report;
    const judged = report.methods.some((m) => m.waits !== null);
    return (
        <>
            <Incomplete status={report.status} reasonCode={report.reasonCode} />
            {chains !== null && <p className="verdict-line">{asyncSummary(report)}</p>}
            <Notes notes={report.notes} />
            {expert && chains !== null && (
                <dl className="facts async-counts">
                    {(
                        [
                            ['Tasks not completed', counts.tasks],
                            ['Still referenced', counts.live],
                            ['Async method calls with a state machine', counts.stateMachines],
                            ['Chains with an async method', counts.chains],
                            ['Chains of tasks alone', counts.taskOnlyChains],
                            ['Runtime-async tasks', counts.runtimeAsyncTasks],
                            ['Runtime-async continuations', counts.runtimeAsyncContinuations],
                            ...(counts.runtimeAsyncMethods === null ? [] : [['Methods suspended in runtime async', counts.runtimeAsyncMethods] as const]),
                        ] as const
                    ).map(([name, value]) => (
                        <Fragment key={name}>
                            <dt>{name}</dt>
                            <dd>{count(value)}</dd>
                        </Fragment>
                    ))}
                </dl>
            )}
            {report.methods.length > 0 && (
                <div className="table-wrap" role="region" aria-labelledby="async-methods" tabIndex={0}>
                    <table className="changes explore-table async-methods">
                        <caption id="async-methods" className="small mute">
                            The async methods with calls in progress, most first
                        </caption>
                        <thead>
                            <tr>
                                <th scope="col" className="num">
                                    Calls
                                </th>
                                <th scope="col">Method</th>
                                <th scope="col" className="num">
                                    Still referenced
                                </th>
                                {expert && <th scope="col">States</th>}
                                {judged && <th scope="col">Can the calls go on</th>}
                            </tr>
                        </thead>
                        <tbody>
                            {report.methods.map((method) => (
                                <tr key={`${method.stateMachineType} ${method.method}`}>
                                    <td className="num">{count(method.count)}</td>
                                    <th scope="row">
                                        {expert && method.stateMachineType !== '' ? (
                                            <TypeLink type={method.stateMachineType} full />
                                        ) : (
                                            <span className="mono" title={expert ? undefined : method.method}>
                                                <Breakable text={expert ? method.method : methodWords(method.method)} />
                                            </span>
                                        )}
                                        {expert && method.stateMachineType === '' && <span className="small mute"> runtime async</span>}
                                    </th>
                                    <td className="num">{count(method.live)}</td>
                                    {expert && <td className="mono">{method.states.map((s) => `${String(s.state)}: ${count(s.count)}`).join(', ')}</td>}
                                    {judged && <td>{method.waits === null ? '' : waitCountsWords(method.waits)}</td>}
                                </tr>
                            ))}
                        </tbody>
                    </table>
                </div>
            )}
            {chains !== null && chains.total === 0 && <p>No chain of awaits is in progress.</p>}
            {chains !== null && chains.items.length > 0 && (expert ? <ExpertChains chains={chains.items} /> : <ChainGroups chains={chains.items} />)}
            {chains !== null && chains.total > chains.items.length && (
                <Pager first={chains.skip} shown={chains.items.length} total={chains.total} noun="chains" hasNext={chains.truncated} onTurn={onTurn} />
            )}
        </>
    );
}

/** What a chain's root is, in words. */
function rootWords(chain: AsyncChain): string {
    if (!chain.rooted) {
        return 'Garbage: nothing references it, so nothing can resume it; the next garbage collection frees it.';
    }

    return chain.root === null ? 'Still referenced.' : `Still referenced, by ${chain.root.name}.`;
}

/** How many levels a tree of awaits has. */
const depth = (nodes: readonly AwaitNode[]): number => (nodes.length === 0 ? 0 : 1 + Math.max(...nodes.map((n) => depth(n.children))));

/** The chains of one page, those that wait the same way together, each as a tree of who awaits what, in words. */
function ChainGroups({ chains }: { chains: readonly AsyncChain[] }) {
    return (
        <ol className="plain async-chains">
            {chainGroups(chains).map(({ signature, chains: same }) => {
                const [first] = same;
                if (first === undefined) {
                    return null;
                }

                const trees = same.map((c) => callTree(c.frames));
                // How deep the chain goes, not how many calls it holds: twenty calls that await one task are two links.
                const links = depth(trees[0] ?? []);
                return (
                    <li key={signature} className="async-chain" data-chains={same.map((c) => c.number).join(' ')}>
                        <p>
                            <b>{same.length === 1 ? 'A chain of awaits' : `${String(same.length)} chains alike`}</b>{' '}
                            <span className="small mute">
                                ({first.frames.length < first.frameCount ? 'at least ' : ''}
                                {plural(links, 'link')}
                                {same.length === 1 ? '' : ' each'})
                            </span>
                        </p>
                        <AwaitList
                            groups={alike(trees.flat())}
                            counted={false}
                            awaits={first.frames.some((f) => f.kind === 'state-machine' || f.kind === 'runtime-async' || f.kind === 'runtime-async-method')}
                        />
                        {first.frames.length < first.frameCount && (
                            <p className="small mute">and {plural(first.frameCount - first.frames.length, 'more entry', 'more entries')} not listed.</p>
                        )}
                        {first.wait !== null && <p>{chainWaitWords(first.wait)}</p>}
                        <p className="small mute">{same.length === 1 ? rootWords(first) : rootedWords(same)}</p>
                    </li>
                );
            })}
        </ol>
    );
}

/** Frames that wait alike, each group once, with the frames that await them under it. */
function AwaitList({ groups, counted, awaits }: { groups: readonly (readonly AwaitNode[])[]; counted: boolean; awaits: boolean }) {
    return (
        <ul className="async-frames">
            {groups.map((nodes) => {
                const [first] = nodes;
                if (first === undefined) {
                    return null;
                }

                const under = alike(nodes.flatMap((n) => n.children));
                return (
                    <li key={awaitShape(first)}>
                        <PlainFrame nodes={nodes} counted={counted} awaits={awaits} />
                        {under.length > 0 && <AwaitList groups={under} counted awaits={awaits} />}
                    </li>
                );
            })}
        </ul>
    );
}

/** Whether chains that wait alike are still referenced, in words. */
function rootedWords(chains: readonly AsyncChain[]): string {
    const garbage = chains.filter((c) => !c.rooted).length;
    return garbage === 0
        ? 'All still referenced.'
        : garbage === chains.length
          ? 'All garbage: nothing references them, so nothing can resume them; the next garbage collection frees them.'
          : `${count(garbage)} of them garbage: nothing references those, so nothing can resume them.`;
}

/**
 * Frames that wait alike in words, going to the object of the first: how many objects they are when `counted`, and every
 * thread that blocks, which is sync over async when the chain `awaits`. Under the first frame, each awaits the frame
 * above it, or blocks on it.
 */
function PlainFrame({ nodes, counted, awaits }: { nodes: readonly AwaitNode[]; counted: boolean; awaits: boolean }) {
    const objects = objectsOf(nodes);
    const [{ frame }] = objects as [AwaitNode];
    const above = counted ? (frame.kind === 'blocking-wait' ? 'waited for by ' : 'awaited by ') : '';
    const threads = [...new Set(objects.map((n) => n.frame.waitingThread?.managedThreadId).filter((id): id is number => id !== undefined))];
    const unnamed = objects.filter((n) => n.frame.waitingThread === null).length;
    if (frame.kind === 'blocking-wait' && threads.length > 0) {
        return (
            <>
                {above}
                {threads.length === 1 ? 'thread ' : 'threads '}
                {threads.map((id, i) => (
                    <span key={id}>
                        {i > 0 && ', '}
                        <ThreadLink id={id} />
                    </span>
                ))}
                , which {threads.length === 1 ? 'blocks' : 'block'} until it completes
                {unnamed > 0 && ` (and ${plural(unnamed, 'thread')} the dump does not name)`}
                {awaits && `: sync over async, which holds ${threads.length === 1 ? 'that thread' : 'those threads'} for as long as the awaits take`}
            </>
        );
    }

    const many =
        counted && objects.length > 1
            ? ` (${frame.kind === 'state-machine' || frame.kind === 'runtime-async-method' ? plural(objects.length, 'call') : `${count(objects.length)} of them`})`
            : '';
    return (
        <>
            {above}
            <ObjectLink address={(frame.kind === 'runtime-async-continuation' ? frame.awaits : null)?.address ?? frame.address}>{frameWords(frame)}</ObjectLink>
            {many}
            {frame.repeated && <span className="small mute"> (listed above)</span>}
        </>
    );
}

/** Each chain as dumpasync lists it: address, method table, state and type of each frame, and what it awaits. */
function ExpertChains({ chains }: { chains: readonly AsyncChain[] }) {
    return chains.map((chain) => (
        <div key={chain.number} className="table-wrap">
            <table className="changes explore-table async-chain-table" data-chain={chain.number}>
                <caption className="small mute">
                    STACK {chain.number} · {plural(chain.frameCount, 'frame')} ·{' '}
                    {chain.rooted ? (chain.root === null ? 'rooted' : `rooted by ${chain.root.name}`) : 'garbage'}
                    {chain.wait !== null &&
                        ` · ${chain.wait.kind} ${chain.wait.verdict}${chain.wait.reachedFrom === null ? '' : ` from ${chain.wait.reachedFrom.name}`}${chain.wait.field === null ? '' : ` (${chain.wait.field})`}`}
                </caption>
                <thead>
                    <tr>
                        <th scope="col" className="num">
                            Depth
                        </th>
                        <th scope="col">Address</th>
                        <th scope="col">MT</th>
                        <th scope="col" className="num">
                            State
                        </th>
                        <th scope="col">Type</th>
                        <th scope="col">Status</th>
                        <th scope="col">Awaiting</th>
                    </tr>
                </thead>
                <tbody>
                    {chain.frames.map((frame, i) => (
                        <tr key={`${String(i)} ${frame.address}`} className={frame.live ? undefined : 'mute'}>
                            <td className="num">{frame.depth}</td>
                            <th scope="row">
                                <ObjectLink address={frame.address} />
                            </th>
                            <td>
                                <MethodTableLink methodTable={frame.methodTable} />
                            </td>
                            <td className="num mono">{frame.state ?? ''}</td>
                            <td>
                                <TypeLink type={frame.stateMachineType ?? frame.type} full />
                                {(frame.kind === 'runtime-async-method' || frame.kind === 'runtime-async') && frame.method !== null && (
                                    <span className="small">
                                        {' '}
                                        of{' '}
                                        <span className="mono">
                                            <Breakable text={frame.method} />
                                        </span>
                                    </span>
                                )}
                                {frame.repeated && <span className="small mute"> (listed above)</span>}
                                {frame.waitingThread !== null && (
                                    <span className="small">
                                        {' '}
                                        thread <ThreadLink id={frame.waitingThread.managedThreadId} /> waits
                                    </span>
                                )}
                                {frame.suspendedMethods !== null && <span className="small"> {plural(frame.suspendedMethods, 'suspended method')}</span>}
                            </td>
                            <td className="mono small">
                                {[
                                    frame.status,
                                    frame.stateFlags === null ? null : `0x${frame.stateFlags.toString(16)}`,
                                    ...frame.flags,
                                    frame.otherFlags,
                                    frame.wait,
                                ]
                                    .filter((word): word is string => word !== null)
                                    .map((word, i) => (
                                        <Fragment key={`${String(i)} ${word}`}>
                                            {i > 0 && ' '}
                                            <span className="nowrap">{word}</span>
                                        </Fragment>
                                    ))}
                            </td>
                            <td>
                                {frame.awaiter !== null && (
                                    <span className="mono small">
                                        {frame.awaiter.field} {frame.awaiter.address} <MethodTableLink methodTable={frame.awaiter.methodTable} />{' '}
                                        <Breakable text={frame.awaiter.type} />
                                    </span>
                                )}
                                {frame.awaits !== null && (
                                    <>
                                        {' '}
                                        <ObjectLink address={frame.awaits.address} />
                                    </>
                                )}
                                {frame.resumes !== null && (
                                    <span className="small">
                                        {' '}
                                        resumes <ObjectLink address={frame.resumes.address} />
                                    </span>
                                )}
                            </td>
                        </tr>
                    ))}
                </tbody>
            </table>
            {chain.frames.length < chain.frameCount && (
                <p className="small mute">
                    and {plural(chain.frameCount - chain.frames.length, 'more frame')}: the command-line tool lists them all with --frames 0.
                </p>
            )}
        </div>
    ));
}
