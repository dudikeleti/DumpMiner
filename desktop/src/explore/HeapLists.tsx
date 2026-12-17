import { Button } from 'react-aria-components';
import { useExpert } from '../app/expert';
import type { ExceptionListReport, FinalizerQueueReport, HandleReport, SegmentReport } from '../host/protocol';
import { Sos } from '../report/Evidence';
import { count, csharpNames, plural, type Names } from '../report/format';
import { MemberName, TypeName, useNames } from '../report/names';
import { Answered, Incomplete } from './Answered';
import { useAnswer, useExplorer, useKept } from './context';
import { ask } from './explore-session';
import { generationText, Pager, useSize } from './HeapParts';
import { ObjectLink, PlaceLink, ThreadLink, TypeLink } from './links';
import { codePlace, heapListPlace, type HeapList, type HeapPlace } from './places';

/** The heap's lists; `expert` ones, of the runtime's own structures, only in Expert view. */
const LISTS: readonly { list: HeapList; name: string; expert?: true }[] = [
    { list: 'types', name: 'Objects by type' },
    { list: 'exceptions', name: 'Exceptions' },
    { list: 'finalizer', name: 'Finalizer queue' },
    { list: 'handles', name: 'GC handles' },
    { list: 'segments', name: 'Segments' },
    { list: 'strings', name: 'Duplicate strings' },
    { list: 'sync-blocks', name: 'Sync blocks', expert: true },
    { list: 'heap-check', name: 'Heap check' },
    { list: 'out-of-memory', name: 'Out of memory' },
];

/** The heap's lists, the one shown marked: each is a way into the heap's objects. */
export function HeapNav({ current }: { current: HeapList }) {
    const expert = useExpert();
    return (
        <nav aria-label="The heap's lists" className="heap-nav small">
            <ul className="plain">
                {LISTS.filter((item) => expert || item.expert !== true || item.list === current).map(({ list, name }) => (
                    <li key={list} aria-current={list === current ? 'page' : undefined}>
                        {list === current ? <b>{name}</b> : <PlaceLink to={heapListPlace(list)}>{name}</PlaceLink>}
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

/** An exception the runtime made at start and never threw: one of its preallocated ones, with no stack. */
const madeAtStart = (item: ListedException): boolean => item.throwSite === null && item.frameCount === 0 && MADE_AT_START.has(item.type);

/** What the listed exceptions add up to: which are being thrown, which were thrown before, which never were. */
export function exceptionsSummary(items: readonly ListedException[], all: boolean, names: Names = csharpNames): string {
    const throwing = items.filter((i) => i.thread !== null);
    const before = items.filter((i) => i.thread === null && i.throwSite !== null);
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
                                        {item.throwSite === null ? (
                                            <span className="mute">
                                                {madeAtStart(item)
                                                    ? 'never thrown: no stack trace recorded; the runtime makes one at start, to have it ready'
                                                    : 'never thrown, or its stack is not in the dump'}
                                            </span>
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

function FinalizerTable({ report }: { report: FinalizerQueueReport }) {
    const expert = useExpert();
    const turn = useTurn((skip) => ({ kind: 'finalizer', skip }));
    const size = useSize();
    const { objects } = report;
    // The page asks for every object, ready ones first; on one page of several, "the last ready one" must say which.
    const lastReady = objects !== null && objects.total > objects.items.length ? `, object ${count(report.ready)} of this list,` : '';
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
                                    <td>{item.ready ? 'ready' : 'registered'}</td>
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
                        ? 'The finalizer thread takes the last ready one first, those with a critical finalizer (CriticalFinalizerObject) after all others.'
                        : `The finalizer thread works backwards from the last ready one${lastReady} and leaves objects with a critical finalizer, such as SafeHandles, for last.`}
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

function HandleTable({ report }: { report: HandleReport }) {
    const expert = useExpert();
    const turn = useTurn((skip) => ({ kind: 'handles', skip }));
    const { handles } = report;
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
                                <tr key={item.address}>
                                    <th scope="row" className="mono">
                                        {item.address}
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
