import { Button } from 'react-aria-components';
import { useExpert } from '../app/expert';
import type { ExceptionListReport, FinalizerQueueReport, HandleReport, SegmentReport } from '../host/protocol';
import { Sos } from '../report/Evidence';
import { bytes, count, plural, shortName } from '../report/format';
import { Answered, Incomplete } from './Answered';
import { useAnswer, useExplorer, useKept } from './context';
import { ask } from './explore-session';
import { generationText, Pager } from './HeapParts';
import { ObjectLink, PlaceLink, ThreadLink, TypeLink } from './links';
import { codePlace, heapListPlace, type HeapList, type HeapPlace } from './places';

const LISTS: readonly { list: HeapList; name: string }[] = [
    { list: 'types', name: 'Objects by type' },
    { list: 'exceptions', name: 'Exceptions' },
    { list: 'finalizer', name: 'Finalizer queue' },
    { list: 'handles', name: 'GC handles' },
    { list: 'segments', name: 'Segments' },
];

/** The heap's lists, the one shown marked: each is a way into the heap's objects. */
export function HeapNav({ current }: { current: HeapList }) {
    return (
        <nav aria-label="The heap's lists" className="heap-nav small">
            <ul className="plain">
                {LISTS.map(({ list, name }) => (
                    <li key={list} aria-current={list === current ? 'page' : undefined}>
                        {list === current ? <b>{name}</b> : <PlaceLink to={heapListPlace(list)}>{name}</PlaceLink>}
                    </li>
                ))}
            </ul>
        </nav>
    );
}

/** Turns a page of a list without a step back, as the objects of a type do. */
function useTurn(place: (skip: number) => HeapPlace): (skip: number) => void {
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

function ExceptionTable({ report }: { report: ExceptionListReport }) {
    const turn = useTurn((skip) => ({ kind: 'exceptions', skip }));
    const { exceptions } = report;
    return (
        <>
            <Incomplete status={report.status} reasonCode={report.reasonCode} />
            {exceptions !== null && exceptions.total === 0 && <p>The heap holds no exception object.</p>}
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
                                    Live
                                </th>
                            </tr>
                        </thead>
                        <tbody>
                            {report.types.map((item) => (
                                <tr key={item.type}>
                                    <th scope="row">
                                        <TypeLink type={item.type} full />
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
                                        <ObjectLink address={item.address}>{shortName(item.type)}</ObjectLink>
                                        <span className="small mute mono"> {item.address}</span>
                                    </th>
                                    <td>{item.message ?? <span className="mute">none</span>}</td>
                                    <td>
                                        {item.throwSite === null ? (
                                            <span className="mute">
                                                {item.frameCount === 0 && MADE_AT_START.has(item.type)
                                                    ? 'never thrown: the runtime makes one at start, to have it ready'
                                                    : 'never thrown, or its stack is not in the dump'}
                                            </span>
                                        ) : item.throwSite.kind === 'managed' ? (
                                            <PlaceLink to={codePlace(item.throwSite.instructionPointer)} mono>
                                                {shortName(item.throwSite.name)}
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
                                        ) : item.live ? (
                                            'live'
                                        ) : (
                                            'garbage'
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
                Objects whose finalizers are still to run. Ready ones are garbage that the garbage collector queued for the finalizer thread: they stay in
                memory, with everything they reference, until their finalizers run. Registered ones have a finalizer and are in use, or are garbage that no
                collection has found yet.
            </p>
            <Answered answer={answer} query={query} doing="Reading the finalizer queue">
                {(report) => <FinalizerTable report={report} />}
            </Answered>
            {expert && <Sos commands={['finalizequeue']} />}
        </section>
    );
}

function FinalizerTable({ report }: { report: FinalizerQueueReport }) {
    const turn = useTurn((skip) => ({ kind: 'finalizer', skip }));
    const { objects } = report;
    return (
        <>
            <Incomplete status={report.status} reasonCode={report.reasonCode} />
            {objects !== null && (
                <p>
                    {plural(report.ready, 'object')} ready for the finalizer thread, {count(report.registered)} registered.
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
                                        <TypeLink type={item.type} full />
                                    </th>
                                    <td className="num">{count(item.ready)}</td>
                                    <td className="num">{count(item.registered)}</td>
                                    <td className="num">{bytes(item.bytes)}</td>
                                </tr>
                            ))}
                        </tbody>
                    </table>
                </div>
            )}
            {objects !== null && objects.items.length > 0 && (
                <div className="table-wrap">
                    <table className="changes explore-table finalizer-objects">
                        <caption className="small mute">Ready ones first, in the order the finalizer thread takes them</caption>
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
                                        <ObjectLink address={item.address}>{shortName(item.type)}</ObjectLink>
                                        <span className="small mute mono"> {item.address}</span>
                                    </th>
                                    <td className="num">{bytes(item.size)}</td>
                                    <td>{generationText(item.generation)}</td>
                                    <td>{item.ready ? 'ready' : 'registered'}</td>
                                </tr>
                            ))}
                        </tbody>
                    </table>
                </div>
            )}
            {objects !== null && objects.total > objects.items.length && (
                <Pager first={objects.skip} shown={objects.items.length} total={objects.total} noun="objects" hasNext={objects.truncated} onTurn={turn} />
            )}
        </>
    );
}

type HandleKind = HandleReport['kinds'][number]['kind'];

const HANDLE_KIND: Readonly<Record<HandleKind, { name: string; does: string }>> = {
    strong: { name: 'strong', does: 'keeps its object alive' },
    pinned: { name: 'pinned', does: 'keeps its object alive and stops the garbage collector from moving it' },
    'async-pinned': { name: 'async pinned', does: 'a pinned handle the runtime keeps for an I/O operation until it completes' },
    'weak-short': { name: 'weak', does: 'lets its object go, before its finalizer runs' },
    'weak-long': { name: 'weak, tracking resurrection', does: 'lets its object go, and follows it through its finalizer' },
    dependent: { name: 'dependent', does: 'keeps a second object alive while its object lives, as a ConditionalWeakTable does' },
    'ref-counted': { name: 'reference-counted', does: 'strong while its count is above 0, for COM interop' },
    'sized-ref': { name: 'sized', does: 'a strong handle that also measures what it keeps alive (.NET Framework)' },
    'weak-win-rt': { name: 'weak Windows Runtime', does: 'a weak handle to a Windows Runtime object' },
};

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
    const turn = useTurn((skip) => ({ kind: 'handles', skip }));
    const { handles } = report;
    return (
        <>
            <Incomplete status={report.status} reasonCode={report.reasonCode} />
            {report.kinds.length > 0 && (
                <div className="table-wrap">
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
                                    <th scope="row">{HANDLE_KIND[item.kind].name}</th>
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
                                <th scope="col">Object</th>
                            </tr>
                        </thead>
                        <tbody>
                            {handles.items.map((item) => (
                                <tr key={item.address}>
                                    <th scope="row" className="mono">
                                        {item.address}
                                    </th>
                                    <td>
                                        {HANDLE_KIND[item.kind].name}
                                        {item.referenceCount !== null && <span className="small mute">, count {count(item.referenceCount)}</span>}
                                    </td>
                                    <td>
                                        {item.target === null ? (
                                            <span className="mute">none: its object was collected</span>
                                        ) : (
                                            <ObjectLink address={item.target.address}>{shortName(item.target.type)}</ObjectLink>
                                        )}
                                        {item.dependent !== null && (
                                            <span className="small">
                                                {' '}
                                                keeps <ObjectLink address={item.dependent.address}>{shortName(item.dependent.type)}</ObjectLink> alive while it
                                                lives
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

type SegmentKind = SegmentReport['segments'][number]['kind'];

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
    const [all, setAll] = useKept('segments.all', false);
    const shown = all ? report.segments : report.segments.slice(0, SEGMENTS_SHOWN);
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
                <div className="table-wrap">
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
                                    <td className="num">{bytes(item.allocatedBytes)}</td>
                                    <td className="num">{bytes(item.committedBytes)}</td>
                                    <td className="num">{bytes(item.reservedBytes)}</td>
                                </tr>
                            ))}
                        </tbody>
                    </table>
                </div>
            )}
            {report.segments.length > 0 && (
                <details className="segment-list">
                    <summary>Every {report.regions === true ? 'region' : 'segment'}</summary>
                    <div className="table-wrap">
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
                                    {expert && <th scope="col">Described at</th>}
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
                                        <td className="num">{bytes(segment.allocatedBytes)}</td>
                                        <td className="num">{bytes(segment.committedBytes)}</td>
                                        <td className="num">{bytes(segment.reservedBytes)}</td>
                                        {expert && <td className="mono small">{segment.address}</td>}
                                    </tr>
                                ))}
                            </tbody>
                        </table>
                    </div>
                    {shown.length < report.segments.length && (
                        <Button className="react-aria-Button quiet" onPress={() => setAll(true)}>
                            Show all {count(report.segments.length)}
                        </Button>
                    )}
                </details>
            )}
        </>
    );
}
