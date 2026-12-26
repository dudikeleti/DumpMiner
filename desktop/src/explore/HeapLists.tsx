import { useState } from 'react';
import { Button } from 'react-aria-components';
import { useExpert } from '../app/expert';
import type { ExceptionListReport, FinalizerQueueReport, HandleReport, SegmentReport } from '../host/protocol';
import { Sos } from '../report/Evidence';
import { count, csharpNames, ordinal, plural, type Names } from '../report/format';
import { MemberName, TypeName, useNames } from '../report/names';
import { Answered, Incomplete } from './Answered';
import { useAnswer, useExplorer, useKept } from './context';
import { ask } from './explore-session';
import { generationText, Pager, useSize } from './HeapParts';
import { ObjectLink, PlaceLink, ThreadLink, TypeLink } from './links';
import { codePlace, heapListPlace, memoryPlace, type HeapList, type HeapPlace } from './places';

/** The heap's lists; `expert` ones, of the runtime's own structures, only in Expert view. */
const LISTS: readonly { list: HeapList; name: string; expert?: true }[] = [
    { list: 'types', name: 'Objects by type' },
    { list: 'queries', name: 'Queries' },
    { list: 'exceptions', name: 'Exceptions' },
    { list: 'finalizer', name: 'Finalizer queue' },
    { list: 'handles', name: 'GC handles' },
    { list: 'segments', name: 'Segments' },
    { list: 'strings', name: 'Duplicate strings' },
    { list: 'sync-blocks', name: 'Sync blocks', expert: true },
    { list: 'heap-check', name: 'Heap check' },
    { list: 'out-of-memory', name: 'Out of memory' },
];

/** The heap's lists, the one shown marked, or the one the page is `inside`, which the link leads back to: each is a way into the heap's objects. */
export function HeapNav({ current, inside = false }: { current: HeapList; inside?: boolean }) {
    const expert = useExpert();
    return (
        <nav aria-label="The heap's lists" className="heap-nav small">
            <ul className="plain">
                {LISTS.filter((item) => expert || item.expert !== true || item.list === current).map(({ list, name }) => (
                    <li key={list} aria-current={list !== current ? undefined : inside ? 'true' : 'page'}>
                        {list === current && !inside ? <b>{name}</b> : <PlaceLink to={heapListPlace(list)}>{name}</PlaceLink>}
                    </li>
                ))}
            </ul>
        </nav>
    );
}

/** Turns a page of a list without a step back, as the objects of a type do. */
export function useTurn(place: (skip: number) => HeapPlace): (skip: number) => void {
    const explorer = useExplorer();
    return (skip) => explorer?.replace({ tab: 'heap', heap: place(skip) });
}

/**
 * Exceptions the runtime makes when it starts, to have them ready when it has no memory or stack left to make one:
 * an object of these types that was never thrown is most likely one of those.
 */
const MADE_AT_START = new Set(['System.OutOfMemoryException', 'System.StackOverflowException', 'System.ExecutionEngineException']);

/** The exception objects on the heap, live or garbage, with where each was thrown. */
export function ExceptionsList({ skip }: { skip: number }) {
    const session = useExplorer()?.session ?? null;
    const query = ask.exceptions(skip);
    const answer = useAnswer(session, query);
    return (
        <section aria-labelledby="exceptions">
            <HeapNav current="exceptions" />
            <h2 id="exceptions" tabIndex={-1}>
                Exceptions on the heap
            </h2>
            <p>
                Every exception object on the heap, live or garbage. An exception that was thrown, caught and dropped stays on the heap until a collection of
                its generation frees it, so the garbage ones tell what went wrong shortly before the dump.
            </p>
            <Answered answer={answer} query={query} doing="Finding the exceptions: this walks the heap">
                {(report) => <ExceptionTable report={report} />}
            </Answered>
        </section>
    );
}

type ListedException = NonNullable<ExceptionListReport['exceptions']>['items'][number];

/** Whether the dump says where an exception was thrown: in its recorded frames, or in the text of an earlier throw. */
const wasThrown = (item: ListedException): boolean => item.throwSite !== null || item.keptThrowSite != null;

/** An exception the runtime made at start and never threw: one of its preallocated ones, with no stack. */
const madeAtStart = (item: ListedException): boolean => item.thread === null && !wasThrown(item) && item.frameCount === 0 && MADE_AT_START.has(item.type);

/** What the listed exceptions add up to: which are being thrown, which were thrown before, which never were. */
export function exceptionsSummary(items: readonly ListedException[], all: boolean, names: Names = csharpNames): string {
    const throwing = items.filter((i) => i.thread !== null);
    const before = items.filter((i) => i.thread === null && wasThrown(i));
    const atStart = items.filter(madeAtStart);
    const unknown = items.length - throwing.length - before.length - atStart.length;
    const is = (n: number, one: string, many: string) => `${count(n)} ${n === 1 ? one : many}`;
    const threads = [...new Set(throwing.map((i) => i.thread?.managedThreadId))].join(', ');
    return [
        all ? '' : `Of the first ${count(items.length)}: `,
        throwing.length > 0 &&
            `${is(throwing.length, 'is', 'are')} being thrown${throwing.length <= 3 ? ` (${throwing.map((i) => names.type(i.type)).join(', ')})` : ''}, by ${threads.includes(',') ? 'threads' : 'thread'} ${threads}. `,
        before.length > 0 && `${is(before.length, 'was', 'were')} thrown before the dump: ${count(before.filter((i) => i.live).length)} still referenced. `,
        atStart.length > 0 &&
            `${is(atStart.length, 'was', 'were')} never thrown: the runtime makes ${atStart.length === 1 ? 'it' : 'them'} at start, to have ${atStart.length === 1 ? 'it' : 'them'} ready. `,
        unknown > 0 && `${is(unknown, 'has', 'have')} no stack in the dump: never thrown, or the dump does not say where. `,
    ]
        .filter((part) => part !== false && part !== '')
        .join('')
        .trim();
}

function ExceptionTable({ report }: { report: ExceptionListReport }) {
    const turn = useTurn((skip) => ({ kind: 'exceptions', skip }));
    const names = useNames();
    const { exceptions } = report;
    return (
        <>
            <Incomplete status={report.status} reasonCode={report.reasonCode} />
            {exceptions !== null && exceptions.total === 0 && <p>The heap holds no exception object.</p>}
            {exceptions !== null && exceptions.items.length > 0 && (
                <p className="verdict-line">
                    {exceptionsSummary(exceptions.items, exceptions.skip === 0 && exceptions.items.length === exceptions.total, names)}
                </p>
            )}
            {report.types.length > 0 && (
                <div className="table-wrap">
                    <table className="changes explore-table exception-types">
                        <caption className="small mute">By type, most first</caption>
                        <thead>
                            <tr>
                                <th scope="col">Type</th>
                                <th scope="col" className="num">
                                    Exceptions
                                </th>
                                <th scope="col" className="num">
                                    Still referenced
                                </th>
                            </tr>
                        </thead>
                        <tbody>
                            {report.types.map((item) => (
                                <tr key={item.type}>
                                    <th scope="row">
                                        <TypeLink type={item.type} />
                                    </th>
                                    <td className="num">{count(item.count)}</td>
                                    <td className="num">{count(item.live)}</td>
                                </tr>
                            ))}
                        </tbody>
                    </table>
                </div>
            )}
            {exceptions !== null && exceptions.items.length > 0 && (
                <div className="table-wrap">
                    <table className="changes explore-table exceptions">
                        <caption className="small mute">The ones threads are throwing first, then live ones, then garbage</caption>
                        <thead>
                            <tr>
                                <th scope="col">Exception</th>
                                <th scope="col">Message</th>
                                <th scope="col">Thrown in</th>
                                <th scope="col">State</th>
                            </tr>
                        </thead>
                        <tbody>
                            {exceptions.items.map((item) => (
                                <tr key={item.address}>
                                    <th scope="row">
                                        <ObjectLink address={item.address}>
                                            <TypeName type={item.type} />
                                        </ObjectLink>
                                        <span className="small mute mono"> {item.address}</span>
                                    </th>
                                    <td>{item.message ?? <span className="mute">none</span>}</td>
                                    <td>
                                        {item.keptThrowSite != null && (
                                            <>
                                                <span className="mono">
                                                    <MemberName name={item.keptThrowSite} />
                                                </span>
                                                {item.throwSite !== null && <span className="mute">, then again in </span>}
                                            </>
                                        )}
                                        {item.throwSite === null ? (
                                            item.keptThrowSite == null && (
                                                <span className="mute">
                                                    {madeAtStart(item)
                                                        ? 'never thrown: no stack trace recorded; the runtime makes one at start, to have it ready'
                                                        : 'never thrown, or its stack is not in the dump'}
                                                </span>
                                            )
                                        ) : item.throwSite.kind === 'managed' ? (
                                            <PlaceLink to={codePlace(item.throwSite.instructionPointer)} mono>
                                                <MemberName name={item.throwSite.name} />
                                            </PlaceLink>
                                        ) : (
                                            <span className="mono">{item.throwSite.name}</span>
                                        )}
                                    </td>
                                    <td>
                                        {item.thread !== null ? (
                                            <>
                                                Thread <ThreadLink id={item.thread.managedThreadId} /> is throwing it
                                            </>
                                        ) : madeAtStart(item) ? (
                                            'kept by the runtime'
                                        ) : item.live ? (
                                            'still referenced'
                                        ) : (
                                            'garbage, not yet freed'
                                        )}
                                    </td>
                                </tr>
                            ))}
                        </tbody>
                    </table>
                </div>
            )}
            {exceptions !== null && exceptions.total > exceptions.items.length && (
                <Pager
                    first={exceptions.skip}
                    shown={exceptions.items.length}
                    total={exceptions.total}
                    noun="exceptions"
                    hasNext={exceptions.truncated}
                    onTurn={turn}
                />
            )}
        </>
    );
}

/** The objects whose finalizers are still to run, those queued for the finalizer thread first. */
export function FinalizerList({ skip }: { skip: number }) {
    const session = useExplorer()?.session ?? null;
    const expert = useExpert();
    const query = ask.finalizer(skip);
    const answer = useAnswer(session, query);
    return (
        <section aria-labelledby="finalizer">
            <HeapNav current="finalizer" />
            <h2 id="finalizer" tabIndex={-1}>
                The finalizer queue
            </h2>
            <p>
                A finalizer is cleanup code, such as a ~Type() method or a SafeHandle&apos;s release, that .NET runs on one thread, the finalizer thread, before
                it frees the object. An object with one is registered when it is made. Once the garbage collector finds it is garbage, it is ready: it stays in
                memory, with everything it references, until the finalizer thread runs its finalizer.
            </p>
            <p>
                A ready object is f-reachable: nothing of the program references it any more, only the queue&apos;s slot, which the garbage collector counts as
                a root. A collection after its finalizer has run frees it, unless the finalizer stored a reference to it somewhere, which brings it back to
                life.
            </p>
            <Answered answer={answer} query={query} doing="Reading the finalizer queue">
                {(report) => <FinalizerTable report={report} />}
            </Answered>
            {expert && <Sos commands={['finalizequeue']} />}
        </section>
    );
}

/** Whether objects wait for the finalizer thread, and what the registered ones are not. */
export const finalizerVerdict = (ready: number, registered: number): string =>
    ready === 0
        ? `Nothing waits for the finalizer thread: no object is ready. ${plural(registered, 'object')} ${registered === 1 ? 'is' : 'are'} registered, which is normal, not a backlog.`
        : `${plural(ready, 'object')} ${ready === 1 ? 'waits' : 'wait'} for the finalizer thread, with everything ${ready === 1 ? 'it references' : 'they reference'}; ${count(registered)} more ${registered === 1 ? 'is' : 'are'} registered.`;

type QueuedObject = NonNullable<FinalizerQueueReport['objects']>['items'][number];
type QueueLayout = NonNullable<FinalizerQueueReport['queues']>[number];
type QueuePart = QueueLayout['parts'][number]['part'];

/** What an object in the queue waits for, and what will happen to it. */
export function queuedState(item: Pick<QueuedObject, 'ready' | 'part' | 'finalizerSuppressed'>, expert: boolean): string {
    if (item.ready) {
        const critical = item.part === 'ready-critical' ? ', critical finalizer' : '';
        return item.finalizerSuppressed
            ? `ready${critical}; finalizer suppressed after it was queued, so the finalizer thread will skip it`
            : `ready${critical}`;
    }

    const part = expert && item.part !== null ? `, in the ${PART_WORDS[item.part].toLowerCase()} part` : '';
    return item.finalizerSuppressed ? `registered${part}; finalizer suppressed, so it will be freed without running it` : `registered${part}`;
}

/** A ready object's place in the order the finalizer thread takes ready objects in, and whether it then skips it. */
function takenText(item: Pick<QueuedObject, 'order' | 'finalizerSuppressed'>): string {
    if (item.order === null) {
        return '';
    }

    return item.finalizerSuppressed ? `${ordinal(item.order)}, skipped` : ordinal(item.order);
}

/** Each part of a finalization queue, as the diagram names it. */
const PART_WORDS: Readonly<Record<QueuePart, string>> = {
    'large-object-heap': 'Large object heap',
    generation2: 'Generation 2',
    generation1: 'Generation 1',
    generation0: 'Generation 0',
    'ready-critical': 'Ready, critical',
    ready: 'Ready',
};

/**
 * A heap's finalization queue as it lies in memory: one array of slots, a part for each generation's registered objects,
 * then the ready ones, those with a critical finalizer first. A collection moves a slot from part to part; the finalizer
 * thread takes from the end.
 */
function QueueParts({ queue, heaps }: { queue: QueueLayout; heaps: number }) {
    const expert = useExpert();
    const registered = queue.parts.filter((p) => !p.part.startsWith('ready'));
    const ready = queue.parts.filter((p) => p.part.startsWith('ready'));
    return (
        <figure className="queue-parts" aria-labelledby={`queue-${String(queue.heap)}`}>
            <figcaption id={`queue-${String(queue.heap)}`}>
                {heaps > 1 ? `Heap ${String(queue.heap)}’s queue` : 'The queue'}, as it lies in memory: one array of slots, each holding an object’s address, in
                parts. A collection that finds a registered object garbage moves its slot into a ready part; the finalizer thread takes ready slots from the
                end.
            </figcaption>
            <ol className="queue-strip">
                {[...registered, ...ready].map((part) => (
                    <li key={part.part} className={`queue-part ${part.part.startsWith('ready') ? 'ready' : 'registered'}${part.count === 0 ? ' empty' : ''}`}>
                        <span className="queue-part-name">{PART_WORDS[part.part]}</span>
                        <span className="queue-part-count">{plural(part.count, 'object')}</span>
                        {expert && (
                            <span className="queue-part-range mono small">{part.count === 0 ? `at ${part.start}` : `[${part.start}, ${part.end})`}</span>
                        )}
                    </li>
                ))}
            </ol>
            {expert && (
                <p className="small mute">
                    On .NET 5 and later, the lines generation 0, 1 and 2 of SOS finalizequeue show the generation 1, generation 2 and large object heap parts
                    and leave out the generation 0 part: it reads the queue as it was before the pinned object heap added a part. Its Ready for finalization
                    line is right.
                </p>
            )}
        </figure>
    );
}

function FinalizerTable({ report }: { report: FinalizerQueueReport }) {
    const expert = useExpert();
    const turn = useTurn((skip) => ({ kind: 'finalizer', skip }));
    const size = useSize();
    const { objects } = report;
    // The page asks for every object, ready ones first; on one page of several, "the last ready one" must say which.
    const lastReady = objects !== null && objects.total > objects.items.length ? `, object ${count(report.ready)} of this list,` : '';
    const skips = objects?.items.some((item) => item.ready && item.finalizerSuppressed) === true;
    return (
        <>
            <Incomplete status={report.status} reasonCode={report.reasonCode} />
            {objects !== null && (
                <p className="verdict-line">
                    {finalizerVerdict(report.ready, report.registered)}
                    {report.finalizerThread !== null && (
                        <>
                            {' '}
                            Finalizers run on thread <ThreadLink id={report.finalizerThread.managedThreadId} />.
                        </>
                    )}
                </p>
            )}
            {report.types.length > 0 && (
                <div className="table-wrap">
                    <table className="changes explore-table finalizer-types">
                        <caption className="small mute">By type, most objects first</caption>
                        <thead>
                            <tr>
                                <th scope="col">Type</th>
                                <th scope="col" className="num">
                                    Ready
                                </th>
                                <th scope="col" className="num">
                                    Registered
                                </th>
                                <th scope="col" className="num">
                                    Own size
                                </th>
                            </tr>
                        </thead>
                        <tbody>
                            {report.types.map((item) => (
                                <tr key={item.type}>
                                    <th scope="row">
                                        <TypeLink type={item.type} />
                                    </th>
                                    <td className="num">{count(item.ready)}</td>
                                    <td className="num">{count(item.registered)}</td>
                                    <td className="num">{size(item.bytes)}</td>
                                </tr>
                            ))}
                        </tbody>
                    </table>
                </div>
            )}
            {(report.queues ?? []).map((queue, _, queues) => (
                <QueueParts key={queue.heap} queue={queue} heaps={queues.length} />
            ))}
            {objects !== null && objects.items.length > 0 && (
                <div className="table-wrap">
                    <table className="changes explore-table finalizer-objects">
                        <caption className="small mute">
                            {report.ready === 0
                                ? 'Every object registered for finalization'
                                : expert
                                  ? 'Ready ones first, as the queue stores them and finalizequeue lists them'
                                  : 'Ready ones first, in the order the runtime stores them'}
                        </caption>
                        <thead>
                            <tr>
                                <th scope="col">Object</th>
                                <th scope="col" className="num">
                                    Own size
                                </th>
                                <th scope="col">Where on the heap</th>
                                <th scope="col">State</th>
                                {report.ready > 0 && (
                                    <th scope="col" className="num">
                                        Taken
                                    </th>
                                )}
                                {expert && <th scope="col">Slot</th>}
                            </tr>
                        </thead>
                        <tbody>
                            {objects.items.map((item) => (
                                <tr key={item.address}>
                                    <th scope="row">
                                        <ObjectLink address={item.address}>
                                            <TypeName type={item.type} />
                                        </ObjectLink>
                                        <span className="small mute mono"> {item.address}</span>
                                    </th>
                                    <td className="num">{size(item.size)}</td>
                                    <td>{generationText(item.generation)}</td>
                                    <td>{queuedState(item, expert)}</td>
                                    {report.ready > 0 && <td className="num">{takenText(item)}</td>}
                                    {expert && (
                                        <td className="mono small">
                                            {item.slot !== null && (
                                                <PlaceLink to={memoryPlace(item.slot, 'pointers')} mono>
                                                    {item.slot}
                                                </PlaceLink>
                                            )}
                                            {(report.queues?.length ?? 0) > 1 && <span className="mute">, heap {String(item.heap)}</span>}
                                        </td>
                                    )}
                                </tr>
                            ))}
                        </tbody>
                    </table>
                </div>
            )}
            {/* The order the finalizer thread takes them in goes below the table, at the page's width, and not in the table's name. */}
            {objects !== null && objects.items.length > 0 && report.ready > 0 && (
                <p className="small mute">
                    {expert
                        ? 'The finalizer thread takes the last ready one first, those with a critical finalizer (CriticalFinalizerObject) after all others: Taken is the place each has in that order (CFinalize::GetNextFinalizableObject).'
                        : `The finalizer thread works backwards from the last ready one${lastReady} and leaves objects with a critical finalizer, such as SafeHandles, for last: Taken is the place each has in that order.`}{' '}
                    {skips &&
                        (expert
                            ? 'One whose header has BIT_SBLK_FINALIZER_RUN set, by GC.SuppressFinalize, is taken, the bit cleared, and skipped. '
                            : 'One whose finalizer was suppressed is taken and skipped, not run. ')}
                    {expert
                        ? 'The order holds while the queue stays as dumped: registering an object for finalization, as every allocation of one with a finalizer and GC.ReRegisterForFinalize do, moves the first entry of each ready part to its end, where the thread takes it next (CFinalize::RegisterForFinalization); a collection that finds more of them garbage moves those in at the start of the ready part.'
                        : 'The order holds only while the queue stays as it is: each new object with a finalizer, made by any thread, moves the first ready object to the end, so the thread takes it next; and a collection that finds more such garbage moves it in at the start, which shifts the others.'}
                </p>
            )}
            {objects !== null && objects.total > objects.items.length && (
                <Pager first={objects.skip} shown={objects.items.length} total={objects.total} noun="objects" hasNext={objects.truncated} onTurn={turn} />
            )}
        </>
    );
}

type HandleKind = HandleReport['kinds'][number]['kind'];

/** Each kind of handle: its name in words, SOS gchandles' name for it, and what it does. */
const HANDLE_KIND: Readonly<Record<HandleKind, { name: string; sos: string; does: string }>> = {
    strong: { name: 'strong', sos: 'Strong', does: 'keeps its object alive' },
    pinned: { name: 'pinned', sos: 'Pinned', does: 'keeps its object alive and stops the garbage collector from moving it' },
    'async-pinned': { name: 'async pinned', sos: 'AsyncPinned', does: 'a pinned handle the runtime keeps for an I/O operation until it completes' },
    'weak-short': { name: 'weak', sos: 'WeakShort', does: 'lets its object go, before its finalizer runs' },
    'weak-long': { name: 'weak, tracking resurrection', sos: 'WeakLong', does: 'lets its object go, and follows it through its finalizer' },
    dependent: { name: 'dependent', sos: 'Dependent', does: 'keeps a second object alive while its object lives, as a ConditionalWeakTable does' },
    'ref-counted': { name: 'reference-counted', sos: 'RefCounted', does: 'strong while its count is above 0, for COM interop' },
    'sized-ref': { name: 'sized', sos: 'SizedRef', does: 'a strong handle that also measures what it keeps alive (.NET Framework)' },
    'weak-win-rt': { name: 'weak Windows Runtime', sos: 'WeakWinRT', does: 'a weak handle to a Windows Runtime object' },
    'weak-interior-pointer': {
        name: 'weak interior pointer',
        sos: 'Weak Interior Pointer',
        does: 'lets its object go, and updates the pointer its data slot names when the object moves, as for a collectible type’s statics',
    },
    'cross-reference': { name: 'cross-reference', sos: 'CrossReference', does: 'tracks an object a Java object references, for Java interop on Android' },
};

/** A kind of handle in words, with SOS's name for it in the expert view. */
function KindName({ kind, expert }: { kind: HandleKind; expert: boolean }) {
    return (
        <>
            {HANDLE_KIND[kind].name}
            {expert && <span className="small mute mono"> {HANDLE_KIND[kind].sos}</span>}
        </>
    );
}

/** The runtime's GC handles: what each refers to, and what it does to it. */
export function HandlesList({ skip }: { skip: number }) {
    const session = useExplorer()?.session ?? null;
    const expert = useExpert();
    const query = ask.handles(skip);
    const answer = useAnswer(session, query);
    return (
        <section aria-labelledby="handles">
            <HeapNav current="handles" />
            <h2 id="handles" tabIndex={-1}>
                GC handles
            </h2>
            <p>
                The references the runtime keeps to heap objects outside any object: strong handles keep statics and other objects alive, pinned ones also stop
                buffers from moving, and weak ones let their objects go.
            </p>
            <Answered answer={answer} query={query} doing="Reading the GC handles">
                {(report) => <HandleTable report={report} />}
            </Answered>
            {expert && <Sos commands={['gchandles']} />}
        </section>
    );
}

type ListedHandle = NonNullable<HandleReport['handles']>['items'][number];
type HandleSlot = NonNullable<ListedHandle['slot']>;
type HandleSegment = NonNullable<HandleReport['segments']>[number];

/** A segment of the handle table: 64 KB, a 4 KB header, then the slots. */
const SEGMENT_SIZE = 0x10000;
const SEGMENT_HEADER = 0x1000;
const HANDLES_PER_BLOCK = 64;

/** What the header of a segment calls each type of block (HNDTYPE_ in gcinterface.h): a letter for the strip, words, the runtime's name. */
const BLOCK_TYPES: Readonly<Record<number, { letter: string; words: string; runtime: string }>> = {
    0: { letter: 'W', words: 'weak', runtime: 'HNDTYPE_WEAK_SHORT' },
    1: { letter: 'L', words: 'weak, tracking resurrection', runtime: 'HNDTYPE_WEAK_LONG' },
    2: { letter: 'S', words: 'strong', runtime: 'HNDTYPE_STRONG' },
    3: { letter: 'P', words: 'pinned', runtime: 'HNDTYPE_PINNED' },
    4: { letter: 'V', words: 'variable', runtime: 'HNDTYPE_VARIABLE' },
    5: { letter: 'C', words: 'reference-counted', runtime: 'HNDTYPE_REFCOUNTED' },
    6: { letter: 'D', words: 'dependent', runtime: 'HNDTYPE_DEPENDENT' },
    7: { letter: 'A', words: 'async pinned', runtime: 'HNDTYPE_ASYNCPINNED' },
    8: { letter: 'Z', words: 'sized', runtime: 'HNDTYPE_SIZEDREF' },
    9: { letter: 'N', words: 'weak native COM or WinRT', runtime: 'HNDTYPE_WEAK_NATIVE_COM' },
    10: { letter: 'I', words: 'weak interior pointer', runtime: 'HNDTYPE_WEAK_INTERIOR_POINTER' },
};

/** A block no handle uses yet (TYPE_INVALID in handletablepriv.h). */
const UNUSED_BLOCK = 255;

/** What a block of a segment is: a type of handle, a data block for another block's handles, or unused. */
function blockKind(segment: HandleSegment, block: number): { letter: string; words: string; runtime: string } {
    const type = segment.blockTypes[block] ?? UNUSED_BLOCK;
    if (type === UNUSED_BLOCK) {
        return { letter: '·', words: 'unused', runtime: 'TYPE_INVALID' };
    }

    if (segment.dataBlocks.includes(block)) {
        return { letter: 'd', words: 'data of another block', runtime: 'HNDTYPE_INTERNAL_DATABLOCK' };
    }

    return BLOCK_TYPES[type] ?? { letter: '?', words: `type ${String(type)}`, runtime: '' };
}

/** An address plus an offset, as 0x and hexadecimal digits. */
const plus = (address: string, offset: number): string => `0x${(BigInt(address) + BigInt(offset)).toString(16)}`;

/**
 * Where a handle lies in the runtime's handle table: a slot, a pointer's size, in a 64 KB segment whose 4 KB header keeps
 * a byte for each block of 64 slots saying which type of handle the block holds (handletablepriv.h). The address a
 * GCHandle holds is the slot's address; the slot holds the object's address.
 */
function HandleSlotView({ handle, slot, segment }: { handle: ListedHandle; slot: HandleSlot; segment: HandleSegment | null }) {
    const expert = useExpert();
    const pointer = segment === null ? 8 : (SEGMENT_SIZE - SEGMENT_HEADER) / (segment.blockTypes.length * HANDLES_PER_BLOCK);
    const slots = (SEGMENT_SIZE - SEGMENT_HEADER) / pointer;
    const offset = Number(BigInt(handle.address) - BigInt(slot.segment));
    const kind = BLOCK_TYPES[slot.blockType];
    const empty = BigInt(slot.value) === 0n;
    return (
        <section className="handle-slot" aria-labelledby="handle-slot">
            <h3 id="handle-slot">
                Handle <span className="mono">{handle.address}</span> in the handle table
            </h3>
            <p>
                A GC handle is one slot, {plural(pointer, 'byte')}, in the runtime’s handle table: the address a <span className="mono">GCHandle</span> holds is
                the slot’s address, and the slot holds the address of the object. The garbage collector reads every slot as it marks, and writes the new address
                into the slot when it moves the object, so the handle stays where it is.
                {handle.kind === 'pinned' && (
                    <>
                        {' '}
                        <span className="mono">GCHandle.ToIntPtr</span> of a pinned handle gives this address + 1: .NET sets its lowest bit to note that the
                        handle is pinned.
                    </>
                )}
            </p>
            <dl className="facts">
                <dt>Segment</dt>
                <dd>
                    <span className="mono">{slot.segment}</span>, 64 KB: a 4 KB header, then {count(slots)} slots in{' '}
                    {plural(slots / HANDLES_PER_BLOCK, 'block')} of {HANDLES_PER_BLOCK}
                </dd>
                <dt>Slot</dt>
                <dd>
                    number {count(slot.index)} of the segment, in block {count(slot.block)}
                    {expert && (
                        <span className="small mute">
                            {' '}
                            ({offsetText(offset)} − 0x1000) / {pointer} = {count(slot.index)}; {count(slot.index)} / {HANDLES_PER_BLOCK} = {count(slot.block)}
                        </span>
                    )}
                </dd>
                <dt>The slot holds</dt>
                <dd>
                    {expert ? (
                        <PlaceLink to={memoryPlace(handle.address, 'pointers')} mono>
                            {slot.value}
                        </PlaceLink>
                    ) : (
                        <span className="mono">{slot.value}</span>
                    )}
                    {empty ? (
                        <>: no object. The garbage collector wrote 0 when it collected the object; the handle stays until the program frees it.</>
                    ) : (
                        handle.target !== null && (
                            <>
                                , the address of{' '}
                                <ObjectLink address={handle.target.address}>
                                    <TypeName type={handle.target.type} />
                                </ObjectLink>
                            </>
                        )
                    )}
                </dd>
                <dt>Its block holds</dt>
                <dd>
                    {kind === undefined ? `handles of type ${String(slot.blockType)}` : `${kind.words} handles`}: the header keeps one byte for each block, its
                    type, and every slot of a block is of that type
                    {expert && (
                        <span className="small mute">
                            {' '}
                            (byte {String(slot.blockType)}
                            {kind !== undefined && (
                                <>
                                    , <span className="mono">{kind.runtime}</span>
                                </>
                            )}
                            , at{' '}
                            <PlaceLink to={memoryPlace(slot.blockTypeAddress, 'bytes')} mono>
                                {slot.blockTypeAddress}
                            </PlaceLink>
                            )
                        </span>
                    )}
                </dd>
                {slot.dataBlock !== null && slot.dataSlot !== null && (
                    <>
                        <dt>Its data</dt>
                        <dd>
                            block {count(slot.dataBlock)}, slot{' '}
                            {expert ? (
                                <PlaceLink to={memoryPlace(slot.dataSlot, 'pointers')} mono>
                                    {slot.dataSlot}
                                </PlaceLink>
                            ) : (
                                <span className="mono">{slot.dataSlot}</span>
                            )}
                            : the handles of a block that keep data of their own keep it in a block the header names, each at its own number there
                            {handle.kind === 'dependent' && handle.dependent !== null && (
                                <>
                                    : it holds the second object,{' '}
                                    <ObjectLink address={handle.dependent.address}>
                                        <TypeName type={handle.dependent.type} />
                                    </ObjectLink>
                                    , which the handle keeps alive while its first one lives
                                </>
                            )}
                            .
                        </dd>
                    </>
                )}
            </dl>
            {segment !== null && <SegmentBlocks segment={segment} slot={slot} />}
        </section>
    );
}

/** An offset in a segment, as 0x and hexadecimal digits. */
const offsetText = (offset: number): string => `0x${offset.toString(16)}`;

/** The blocks of a segment as its header types them, a letter each, the chosen handle's block outlined. */
function SegmentBlocks({ segment, slot }: { segment: HandleSegment; slot: HandleSlot }) {
    const expert = useExpert();
    const kinds = segment.blockTypes.map((_, block) => blockKind(segment, block));
    const first = new Map<string, number>();
    kinds.forEach((kind, block) => {
        if (!first.has(kind.letter)) {
            first.set(kind.letter, block);
        }
    });
    // In the expert view each block shows its byte as the header stores it, in hexadecimal.
    const mark = (block: number): string =>
        expert ? (segment.blockTypes[block] ?? UNUSED_BLOCK).toString(16).padStart(2, '0') : (kinds[block]?.letter ?? '?');
    const tally = [...first.keys()]
        .map((letter) => `${plural(kinds.filter((k) => k.letter === letter).length, 'block')} ${kinds[first.get(letter) ?? 0]?.words ?? ''}`)
        .join(', ');
    return (
        <figure className="handle-blocks">
            <figcaption>
                The segment’s {count(kinds.length)} blocks, as its header types them: {tally}. The handle’s block, {count(slot.block)}, is outlined.
                {expert && (
                    <>
                        {' '}
                        The type bytes start at <span className="mono">{plus(slot.blockTypeAddress, -slot.block)}</span>, after the header’s arrays of
                        generations, allocations and free masks (handletablepriv.h).
                    </>
                )}
            </figcaption>
            <div className="handle-block-grid" aria-hidden="true">
                {kinds.map((kind, block) => (
                    <span
                        key={block}
                        className={`handle-block${block === slot.block ? ' chosen' : ''}${kind.letter === '·' ? ' unused' : ''}`}
                        title={`Block ${String(block)}: ${kind.words}`}
                    >
                        {mark(block)}
                    </span>
                ))}
            </div>
            <ul className="handle-block-legend plain small">
                {[...first.entries()].map(([letter, block]) => (
                    <li key={letter}>
                        <span className={`handle-block${letter === '·' ? ' unused' : ''}`} aria-hidden="true">
                            {mark(block)}
                        </span>{' '}
                        {kinds[block]?.words}
                        {expert && kinds[block]?.runtime !== '' && <span className="mute mono"> {kinds[block]?.runtime}</span>}
                    </li>
                ))}
            </ul>
        </figure>
    );
}

function HandleTable({ report }: { report: HandleReport }) {
    const expert = useExpert();
    const turn = useTurn((skip) => ({ kind: 'handles', skip }));
    const { handles } = report;
    // The handle whose slot the table below shows: the first one read from the table's memory until another is chosen.
    const [chosen, setChosen] = useState<string | null>(null);
    const placed = handles?.items.filter((h) => h.slot !== null) ?? [];
    const shown = placed.find((h) => h.address === chosen) ?? placed[0] ?? null;
    return (
        <>
            <Incomplete status={report.status} reasonCode={report.reasonCode} />
            {report.kinds.length > 0 && (
                <div className="table-wrap" role="region" aria-label="The GC handles by kind" tabIndex={0}>
                    <table className="changes explore-table handle-kinds">
                        <caption className="small mute">By kind, most first</caption>
                        <thead>
                            <tr>
                                <th scope="col">Kind</th>
                                <th scope="col" className="num">
                                    Handles
                                </th>
                                <th scope="col">What it does</th>
                            </tr>
                        </thead>
                        <tbody>
                            {report.kinds.map((item) => (
                                <tr key={item.kind}>
                                    <th scope="row">
                                        <KindName kind={item.kind} expert={expert} />
                                    </th>
                                    <td className="num">{count(item.count)}</td>
                                    <td>{HANDLE_KIND[item.kind].does}</td>
                                </tr>
                            ))}
                        </tbody>
                    </table>
                </div>
            )}
            {handles !== null && handles.items.length > 0 && (
                <div className="table-wrap">
                    <table className="changes explore-table handles">
                        <caption className="small mute">In the runtime&apos;s order</caption>
                        <thead>
                            <tr>
                                <th scope="col">Handle</th>
                                <th scope="col">Kind</th>
                                {expert && <th scope="col">Object address</th>}
                                {expert && (
                                    <th scope="col" className="num">
                                        Size
                                    </th>
                                )}
                                <th scope="col">{expert ? 'Type' : 'Object'}</th>
                            </tr>
                        </thead>
                        <tbody>
                            {handles.items.map((item) => (
                                <tr key={item.address} className={item === shown ? 'chosen' : undefined}>
                                    <th scope="row" className="mono">
                                        {item.slot === null ? (
                                            item.address
                                        ) : (
                                            <Button
                                                className="react-aria-Button link mono"
                                                aria-pressed={item === shown}
                                                aria-label={`${item.address}: show where it lies in the handle table`}
                                                onPress={() => setChosen(item.address)}
                                            >
                                                {item.address}
                                            </Button>
                                        )}
                                    </th>
                                    <td>
                                        <KindName kind={item.kind} expert={expert} />
                                        {item.referenceCount !== null && <span className="small mute">, count {count(item.referenceCount)}</span>}
                                    </td>
                                    {expert && <td className="mono small">{item.target?.address ?? <span className="mute">0x0</span>}</td>}
                                    {expert && <td className="num">{item.targetSize == null ? '' : count(item.targetSize)}</td>}
                                    <td>
                                        {item.target === null ? (
                                            <span className="mute">none: its object was collected</span>
                                        ) : (
                                            <ObjectLink address={item.target.address}>
                                                <TypeName type={item.target.type} />
                                            </ObjectLink>
                                        )}
                                        {item.dependent !== null && (
                                            <span className="small">
                                                {' '}
                                                keeps{' '}
                                                <ObjectLink address={item.dependent.address}>
                                                    <TypeName type={item.dependent.type} />
                                                </ObjectLink>{' '}
                                                alive while it lives
                                            </span>
                                        )}
                                    </td>
                                </tr>
                            ))}
                        </tbody>
                    </table>
                </div>
            )}
            {handles !== null && handles.total > handles.items.length && (
                <Pager first={handles.skip} shown={handles.items.length} total={handles.total} noun="handles" hasNext={handles.truncated} onTurn={turn} />
            )}
            {shown?.slot != null && (
                <HandleSlotView handle={shown} slot={shown.slot} segment={report.segments?.find((s) => s.address === shown.slot?.segment) ?? null} />
            )}
        </>
    );
}

type SegmentKind = SegmentReport['segments']['items'][number]['kind'];

const SEGMENT_KIND: Readonly<Record<SegmentKind, string>> = {
    gen0: 'generation 0',
    gen1: 'generation 1',
    gen2: 'generation 2',
    ephemeral: 'generations 0 and 1',
    large: 'large object heap',
    pinned: 'pinned object heap',
    frozen: 'frozen, never collected',
};

/** The most segments listed before the user asks for all of them. */
const SEGMENTS_SHOWN = 100;

/** The memory the garbage collector manages: its segments or regions, by kind, and how much each holds. */
export function SegmentsList() {
    const session = useExplorer()?.session ?? null;
    const expert = useExpert();
    const query = ask.segments();
    const answer = useAnswer(session, query);
    return (
        <section aria-labelledby="segments">
            <HeapNav current="segments" />
            <h2 id="segments" tabIndex={-1}>
                The heap&apos;s segments
            </h2>
            <p>
                The memory the garbage collector manages. Allocated is where objects are, with the free space between them; committed is memory the process
                uses; reserved is address space set aside, the committed part included.
            </p>
            <Answered answer={answer} query={query} doing="Reading the heap's segments">
                {(report) => <SegmentTables report={report} />}
            </Answered>
            {expert && <Sos commands={['eeheap -gc']} />}
        </section>
    );
}

function SegmentTables({ report }: { report: SegmentReport }) {
    const expert = useExpert();
    const size = useSize();
    const [all, setAll] = useKept('segments.all', false);
    const shown = all ? report.segments.items : report.segments.items.slice(0, SEGMENTS_SHOWN);
    return (
        <>
            <Incomplete status={report.status} reasonCode={report.reasonCode} />
            {report.server !== null && (
                <p>
                    The {report.server ? 'server' : 'workstation'} garbage collector, with {plural(report.heaps, 'heap')}
                    {report.regions === true && ', made of regions: small blocks that move between generations'}
                    {report.regions === false && ', made of segments'}.
                </p>
            )}
            {report.kinds.length > 0 && (
                <div className="table-wrap" role="region" aria-label={`The ${report.regions === true ? 'regions' : 'segments'} by kind`} tabIndex={0}>
                    <table className="changes explore-table segment-kinds">
                        <caption className="small mute">By kind</caption>
                        <thead>
                            <tr>
                                <th scope="col">Kind</th>
                                <th scope="col" className="num">
                                    {report.regions === true ? 'Regions' : 'Segments'}
                                </th>
                                <th scope="col" className="num">
                                    Allocated
                                </th>
                                <th scope="col" className="num">
                                    Committed
                                </th>
                                <th scope="col" className="num">
                                    Reserved
                                </th>
                            </tr>
                        </thead>
                        <tbody>
                            {report.kinds.map((item) => (
                                <tr key={item.kind}>
                                    <th scope="row">{SEGMENT_KIND[item.kind]}</th>
                                    <td className="num">{count(item.count)}</td>
                                    <td className="num">{size(item.allocatedBytes)}</td>
                                    <td className="num">{size(item.committedBytes)}</td>
                                    <td className="num">{size(item.reservedBytes)}</td>
                                </tr>
                            ))}
                        </tbody>
                    </table>
                </div>
            )}
            {report.segments.items.length > 0 && (
                <details className="segment-list">
                    <summary>Every {report.regions === true ? 'region' : 'segment'}</summary>
                    <div className="table-wrap" role="region" aria-label={`Every ${report.regions === true ? 'region' : 'segment'}`} tabIndex={0}>
                        <table className="changes explore-table segments">
                            <thead>
                                <tr>
                                    <th scope="col">Start</th>
                                    <th scope="col" className="num">
                                        Heap
                                    </th>
                                    <th scope="col">Kind</th>
                                    <th scope="col" className="num">
                                        Allocated
                                    </th>
                                    <th scope="col" className="num">
                                        Committed
                                    </th>
                                    <th scope="col" className="num">
                                        Reserved
                                    </th>
                                    {expert && (
                                        <>
                                            <th scope="col">Allocated to</th>
                                            <th scope="col">Committed to</th>
                                            <th scope="col">Reserved to</th>
                                            <th scope="col">Described at</th>
                                        </>
                                    )}
                                </tr>
                            </thead>
                            <tbody>
                                {shown.map((segment) => (
                                    <tr key={segment.address}>
                                        <th scope="row" className="mono">
                                            {segment.start}
                                        </th>
                                        <td className="num">{String(segment.heap)}</td>
                                        <td>{SEGMENT_KIND[segment.kind]}</td>
                                        <td className="num">{size(segment.allocatedBytes)}</td>
                                        <td className="num">{size(segment.committedBytes)}</td>
                                        <td className="num">{size(segment.reservedBytes)}</td>
                                        {expert && (
                                            <>
                                                <td className="mono small">{segment.allocated}</td>
                                                <td className="mono small">{segment.committed}</td>
                                                <td className="mono small">{segment.reserved}</td>
                                                <td className="mono small">{segment.address}</td>
                                            </>
                                        )}
                                    </tr>
                                ))}
                            </tbody>
                        </table>
                    </div>
                    {shown.length < report.segments.items.length && (
                        <Button className="react-aria-Button quiet" onPress={() => setAll(true)}>
                            Show all {count(report.segments.items.length)}
                        </Button>
                    )}
                </details>
            )}
        </>
    );
}
