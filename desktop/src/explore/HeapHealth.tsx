import { CheckboxButton, CheckboxField } from 'react-aria-components';
import { useExpert } from '../app/expert';
import type {
    DuplicateString,
    HeapCorruption,
    HeapVerificationReport,
    Liveness,
    OutOfMemoryRecord,
    OutOfMemoryReport,
    StringReport,
    SyncBlockEntry,
    SyncBlockReport,
} from '../host/protocol';
import { Breakable } from '../report/Breakable';
import { Sos } from '../report/Evidence';
import { count, exactBytes, plural } from '../report/format';
import { Answered, Incomplete } from './Answered';
import { useAnswer, useExplorer } from './context';
import { ask } from './explore-session';
import { Segmented } from './graphs/ViewSwitch';
import { generationText, LIVENESS, LIVENESS_WORDS, Pager, SosHeap, sosFilter, useBytes, useSize } from './HeapParts';
import { HeapNav, useTurn } from './HeapLists';
import { ObjectLink, PlaceLink, ThreadLink, TypeLink } from './links';
import { interopWords, PulsedWords } from './SyncBlockView';
import { objectPlace } from './places';
import './header-word.css';

// The heap's health: duplicate strings, the sync block table, corruption, and allocations that failed for lack of memory.

/** The strings of the heap by value, those whose copies beyond the first take the most bytes first. */
export function StringsList({ skip, liveness }: { skip: number; liveness: Liveness }) {
    const explorer = useExplorer();
    const query = ask.strings(liveness, skip);
    const answer = useAnswer(explorer?.session ?? null, query);
    const choose = (chosen: Liveness) =>
        explorer?.replace({ tab: 'heap', heap: { kind: 'strings', skip: 0, ...(chosen === 'live' ? {} : { liveness: chosen }) } });
    return (
        <section aria-labelledby="strings">
            <HeapNav current="strings" />
            <h2 id="strings" tabIndex={-1}>
                Duplicate strings
            </h2>
            <p>
                Text the heap holds more than once, the values whose extra copies take the most memory first. Each copy beyond the first is memory that one
                shared string would save: keep one copy, as a cache or string.Intern does, rather than making the same text again.
            </p>
            <Segmented label="Which strings to count" value={liveness} options={LIVENESS} onChange={choose} />
            <p className="small mute">{LIVENESS_WORDS[liveness]}</p>
            <Answered answer={answer} query={query} doing="Counting the strings by value: this walks the heap">
                {(report) => <StringTable report={report} />}
            </Answered>
            <SosHeap
                commands={[`dumpheap -strings${sosFilter({ liveness, generation: null })}`]}
                liveness={liveness}
                report={answer.status === 'done' ? answer.result : null}
            />
        </section>
    );
}

/** A value as the list shows it: quoted, with how much of it was read. */
function StringText({ value }: { value: DuplicateString }) {
    if (value.value === null) {
        return <span className="mute">not read</span>;
    }

    return (
        <>
            <span className="mono string-value">
                “<Breakable text={value.value} />”
            </span>
            {value.value.length < value.length && (
                <span className="small mute">
                    {' '}
                    (the first {count(value.value.length)} of {plural(value.length, 'character')})
                </span>
            )}
        </>
    );
}

function StringTable({ report }: { report: StringReport }) {
    const expert = useExpert();
    const size = useSize();
    const said = useBytes();
    const turn = useTurn((skip) => ({ kind: 'strings', skip, ...(report.thresholds.liveness === 'live' ? {} : { liveness: report.thresholds.liveness }) }));
    const { strings, values } = report;
    return (
        <>
            <Incomplete status={report.status} reasonCode={report.reasonCode} />
            {strings !== null && (
                <p className="verdict-line">
                    {plural(strings.objects, 'string')}, {said(strings.bytes)}, hold {plural(strings.values, 'distinct value')}. Copies beyond the first of each
                    value take <b>{said(strings.wastedBytes)}</b>.
                </p>
            )}
            {values !== null && values.total === 0 && <p>No text is kept more than once.</p>}
            {values !== null && values.items.length > 0 && (
                <div className="table-wrap" role="region" aria-label="The strings kept more than once" tabIndex={0}>
                    <table className="changes explore-table strings">
                        <caption className="small mute">Values kept more than once, the most bytes in extra copies first</caption>
                        <thead>
                            <tr>
                                <th scope="col">Text</th>
                                <th scope="col" className="num">
                                    Copies
                                </th>
                                <th scope="col" className="num">
                                    Bytes
                                </th>
                                <th scope="col" className="num">
                                    In extra copies
                                </th>
                                {expert && <th scope="col">SHA-256, first 16 bytes</th>}
                                <th scope="col">A copy</th>
                            </tr>
                        </thead>
                        <tbody>
                            {values.items.map((item) => (
                                <tr key={item.hash}>
                                    <th scope="row">
                                        <StringText value={item} />
                                    </th>
                                    <td className="num">{count(item.count)}</td>
                                    <td className="num">{size(item.bytes)}</td>
                                    <td className="num">{size(item.wastedBytes)}</td>
                                    {expert && <td className="mono">{item.hash}</td>}
                                    <td>
                                        <ObjectLink address={item.example} />
                                    </td>
                                </tr>
                            ))}
                        </tbody>
                    </table>
                </div>
            )}
            {values !== null && values.total > values.items.length && (
                <Pager first={values.skip} shown={values.items.length} total={values.total} noun="values" hasNext={values.truncated} onTurn={turn} />
            )}
        </>
    );
}

/** The runtime's sync block table: each entry's object, the thread that holds its monitor, its waiters and interop data. */
export function SyncBlocksList({ skip, heldOnly }: { skip: number; heldOnly: boolean }) {
    const explorer = useExplorer();
    const query = ask.syncBlocks(heldOnly, skip);
    const answer = useAnswer(explorer?.session ?? null, query);
    const choose = (held: boolean) => explorer?.replace({ tab: 'heap', heap: { kind: 'sync-blocks', skip: 0, ...(held ? { heldOnly: true } : {}) } });
    return (
        <section aria-labelledby="sync-blocks">
            <HeapNav current="sync-blocks" />
            <h2 id="sync-blocks" tabIndex={-1}>
                The sync block table
            </h2>
            <p>
                The runtime gives an object a sync block when its header cannot hold what it needs: a thread had to wait for the object&apos;s lock or called
                Monitor.Wait on it, the object was locked while it had a hash code (or hashed while locked), the lock&apos;s owner had a managed thread ID too
                high for the header or entered the lock more than 64 times, or native code needs data about the object (a COM wrapper, a delegate passed to
                native code). The object keeps its sync block until it is collected, so an entry can show nothing held. A lock taken without contention, on an
                object with no hash code, stays in the object&apos;s header, a thin lock, and has no entry here.
            </p>
            <CheckboxField className="check" isSelected={heldOnly} onChange={choose}>
                <CheckboxButton>
                    <span className="mark" aria-hidden="true" />
                    Only the monitors that a thread holds
                </CheckboxButton>
            </CheckboxField>
            <Answered answer={answer} query={query} doing="Reading the sync block table">
                {(report) => <SyncBlockTable report={report} />}
            </Answered>
            <SosHeap commands={[heldOnly ? 'syncblk' : 'syncblk -all']} />
        </section>
    );
}

const SOURCE: Readonly<Record<NonNullable<SyncBlockReport['source']>, string>> = {
    'data-access-library': "the runtime's data access library, as SOS reads it",
    'data-descriptor': "the runtime's data descriptor",
    'clr-md': 'ClrMD, which does not count the threads waiting for a lock',
};

/** Who holds an entry's monitor, in words. */
function Holder({ entry }: { entry: SyncBlockEntry }) {
    if (entry.owner === null) {
        return <span className="mute">{entry.held ? 'not known' : 'none'}</span>;
    }

    return entry.owner.thread === null ? <span className="mute">a thread that has ended</span> : <ThreadLink id={entry.owner.thread.managedThreadId} />;
}

function SyncBlockTable({ report }: { report: SyncBlockReport }) {
    const expert = useExpert();
    const turn = useTurn((skip) => ({ kind: 'sync-blocks', skip, ...(report.heldOnly ? { heldOnly: true } : {}) }));
    const { entries } = report;
    return (
        <>
            <Incomplete status={report.status} reasonCode={report.reasonCode} />
            {entries !== null && (
                <p className="verdict-line">
                    {plural(report.total, 'entry', 'entries')}, {count(report.free)} of them free and {count(report.held)} held by a thread.
                    {expert && report.source !== null && ` Read through ${SOURCE[report.source]}.`}
                </p>
            )}
            {entries !== null && entries.items.length > 0 && (
                <div className="table-wrap" role="region" aria-label="The entries of the sync block table" tabIndex={0}>
                    <table className="changes explore-table sync-blocks">
                        <caption className="small mute">By index</caption>
                        <thead>
                            <tr>
                                <th scope="col" className="num">
                                    Index
                                </th>
                                <th scope="col">Object</th>
                                <th scope="col">{expert ? 'Held by thread (managed ID), its Thread object and OS thread ID' : 'Held by thread'}</th>
                                <th scope="col" className="num">
                                    Waiting
                                </th>
                                <th scope="col" className="num">
                                    {expert ? 'Times entered (SOS Recursion)' : 'Times entered'}
                                </th>
                                <th scope="col">In Monitor.Wait</th>
                                {expert && <th scope="col">Hash code</th>}
                                {expert && <th scope="col">SyncBlock</th>}
                                {expert && (
                                    <th scope="col" className="num">
                                        MonitorHeld
                                    </th>
                                )}
                                {expert && <th scope="col">System.Threading.Lock</th>}
                                {expert && <th scope="col">COM flags</th>}
                            </tr>
                        </thead>
                        <tbody>
                            {entries.items.map((entry) => (
                                <tr key={entry.index}>
                                    <th scope="row" className="num">
                                        {entry.index}
                                    </th>
                                    <td>
                                        {entry.free ? (
                                            <span className="mute">free: no object uses it</span>
                                        ) : entry.target === null ? (
                                            <span className="mute">not known</span>
                                        ) : (
                                            <>
                                                <ObjectLink address={entry.target.address} /> <TypeLink type={entry.target.type} />
                                            </>
                                        )}
                                    </td>
                                    <td>
                                        <Holder entry={entry} />
                                        {expert && entry.owner !== null && (
                                            <span className="owner-ids mono small">
                                                <span>{entry.owner.threadObject}</span>
                                                {entry.owner.thread !== null && <span>OS 0x{entry.owner.thread.osThreadId.toString(16)}</span>}
                                            </span>
                                        )}
                                    </td>
                                    <td className="num">{entry.waiting === null ? 'not known' : count(entry.waiting)}</td>
                                    <td className="num">{count(entry.recursion)}</td>
                                    <td>{entry.free ? <span className="mute">none</span> : <PulsedWords entry={entry} />}</td>
                                    {expert && (
                                        <td className="num">
                                            {entry.hashCode !== null ? (
                                                String(entry.hashCode)
                                            ) : (
                                                <span className="mute">{entry.hashCodeKnown ? 'none' : 'not known'}</span>
                                            )}
                                        </td>
                                    )}
                                    {expert && <td className="mono">{entry.syncBlock ?? 'not read'}</td>}
                                    {expert && <td className="num">{entry.monitorHeld === null ? 'not read' : count(entry.monitorHeld)}</td>}
                                    {expert && <td>{entry.lock === null ? <span className="mute">none</span> : <ObjectLink address={entry.lock} />}</td>}
                                    {expert && <td>{interopWords(entry.interop)}</td>}
                                </tr>
                            ))}
                        </tbody>
                    </table>
                </div>
            )}
            {expert && entries !== null && entries.items.length > 0 && (
                <p className="small mute">
                    MonitorHeld as SOS prints it: 1 while a thread holds the lock, plus 2 for each thread waiting to take it. Times entered counts each entry of
                    the holder, 1 for once; a thin lock’s recursion level counts only the entries beyond the first.
                </p>
            )}
            {entries !== null && entries.total > entries.items.length && (
                <Pager first={entries.skip} shown={entries.items.length} total={entries.total} noun="entries" hasNext={entries.truncated} onTurn={turn} />
            )}
        </>
    );
}

/** The heap checked for corruption, as SOS's verifyheap checks it. */
export function HeapCheckList({ skip }: { skip: number }) {
    const explorer = useExplorer();
    const query = ask.verifyHeap(skip);
    const answer = useAnswer(explorer?.session ?? null, query);
    return (
        <section aria-labelledby="heap-check">
            <HeapNav current="heap-check" />
            <h2 id="heap-check" tabIndex={-1}>
                Heap check
            </h2>
            <p>
                Checks every object on the heap: that its type can be read, that it fits where it is, that its header is valid and that every reference it holds
                points to an object; and that the sync block table and the objects&apos; headers agree. Corruption means something overwrote the heap&apos;s
                memory: native code, unsafe code, a wrong interop declaration, or a bug in the runtime.
            </p>
            <Answered answer={answer} query={query} doing="Checking every object on the heap: this walks the heap">
                {(report) => <CorruptionTable report={report} />}
            </Answered>
            <SosHeap commands={['verifyheap']} />
        </section>
    );
}

type CorruptionKind = HeapCorruption['kind'];

/** What is wrong, in words, and as SOS's verifyheap names the kind. */
const CORRUPTION: Readonly<Record<CorruptionKind, { words: string; sos: string }>> = {
    'object-not-on-the-heap': { words: 'it is on no segment of the heap', sos: 'ObjectNotOnTheHeap' },
    'object-not-pointer-aligned': { words: 'its address is not pointer aligned', sos: 'ObjectNotPointerAligned' },
    'object-too-large': { words: 'its size runs past the end of its segment', sos: 'ObjectTooLarge' },
    'invalid-method-table': { words: 'its method table is no type’s', sos: 'InvalidMethodTable' },
    'invalid-thin-lock': { words: 'its header holds a lock whose owner is no thread', sos: 'InvalidThinlock' },
    'sync-block-mismatch': { words: 'its header and the sync block table disagree', sos: 'SyncBlockMismatch' },
    'sync-block-zero': { words: 'its header marks a sync block, with index 0', sos: 'SyncBlockZero' },
    'object-reference-not-pointer-aligned': { words: 'a reference it holds is not pointer aligned', sos: 'ObjectReferenceNotPointerAligned' },
    'invalid-object-reference': { words: 'a reference it holds points to no object', sos: 'InvalidObjectReference' },
    'free-object-reference': { words: 'a reference it holds points to free space', sos: 'FreeObjectReference' },
    'could-not-read-method-table': { words: 'the dump lacks its method table', sos: 'CouldNotReadMethodTable' },
    'could-not-read-card-table': { words: 'the dump lacks the card table that covers it', sos: 'CouldNotReadCardTable' },
    'could-not-read-object': { words: 'the dump lacks its memory', sos: 'CouldNotReadObject' },
    'could-not-read-gc-desc': { words: 'the dump lacks the description of its references', sos: 'CouldNotReadGCDesc' },
};

/** Where in the object the corruption is, in words. */
const offsetWords = (offset: number): string => (offset === -4 ? 'its header' : offset === 0 ? 'the object' : `offset 0x${offset.toString(16)}`);

function CorruptionTable({ report }: { report: HeapVerificationReport }) {
    const expert = useExpert();
    const turn = useTurn((skip) => ({ kind: 'heap-check', skip }));
    const { corruptions } = report;
    const checked = `${plural(report.objects, 'object')}, free space included, in ${plural(report.segments, 'segment or region', 'segments or regions')}, and ${plural(report.syncBlocks, 'sync block entry', 'sync block entries')}`;
    return (
        <>
            <Incomplete status={report.status} reasonCode={report.reasonCode} />
            {corruptions !== null && (
                <p className={corruptions.total === 0 ? 'verdict-line' : 'verdict-line cause-text'}>
                    {corruptions.total === 0 ? `No corruption found in ${checked}.` : `${plural(corruptions.total, 'corruption')} found in ${checked}.`}
                </p>
            )}
            {corruptions !== null && corruptions.items.length > 0 && (
                <div className="table-wrap" role="region" aria-label="The corruptions found" tabIndex={0}>
                    <table className="changes explore-table corruptions">
                        <caption className="small mute">In the order of the heap, then by sync block index</caption>
                        <thead>
                            <tr>
                                <th scope="col">Object</th>
                                <th scope="col">What is wrong</th>
                                <th scope="col">Where</th>
                                <th scope="col">Value read</th>
                                {expert && <th scope="col">SOS kind</th>}
                                {expert && <th scope="col">Part of the heap</th>}
                                {expert && <th scope="col">Segment</th>}
                                {expert && <th scope="col">Sync block index: header, table</th>}
                            </tr>
                        </thead>
                        <tbody>
                            {corruptions.items.map((item) => (
                                <tr key={`${item.address} ${item.kind} ${String(item.offset)}`}>
                                    <th scope="row">
                                        <PlaceLink to={objectPlace(item.address)} mono>
                                            {item.address}
                                        </PlaceLink>{' '}
                                        {item.type === null ? <span className="small mute">type not read</span> : <TypeLink type={item.type} />}
                                    </th>
                                    <td>{CORRUPTION[item.kind].words}</td>
                                    <td>{offsetWords(item.offset)}</td>
                                    <td className="mono">{item.value ?? 'not read'}</td>
                                    {expert && <td className="mono">{CORRUPTION[item.kind].sos}</td>}
                                    {expert && <td>{generationText(item.generation)}</td>}
                                    {expert && <td className="mono">{item.segment ?? 'none'}</td>}
                                    {expert && (
                                        <td>
                                            {item.headerIndex === null && item.tableIndex === null
                                                ? 'not about sync blocks'
                                                : `${item.headerIndex === null ? 'none' : String(item.headerIndex)}, ${item.tableIndex === null ? 'none' : String(item.tableIndex)}`}
                                        </td>
                                    )}
                                </tr>
                            ))}
                        </tbody>
                    </table>
                </div>
            )}
            {corruptions !== null && corruptions.total > corruptions.items.length && (
                <Pager
                    first={corruptions.skip}
                    shown={corruptions.items.length}
                    total={corruptions.total}
                    noun="corruptions"
                    hasNext={corruptions.truncated}
                    onTurn={turn}
                />
            )}
        </>
    );
}

/** The allocations each GC heap could not satisfy for lack of memory, as SOS's analyzeoom reads them. */
export function OutOfMemoryList() {
    const expert = useExpert();
    const explorer = useExplorer();
    const query = ask.outOfMemory();
    const answer = useAnswer(explorer?.session ?? null, query);
    return (
        <section aria-labelledby="out-of-memory">
            <HeapNav current="out-of-memory" />
            <h2 id="out-of-memory" tabIndex={-1}>
                Out of memory
            </h2>
            <p>
                Each GC heap records the last allocation it could not make room for, and why. An OutOfMemoryException thrown by the garbage collector leaves
                such a record; one thrown by code itself does not.
            </p>
            <Answered answer={answer} query={query} doing="Reading the records of the GC heaps">
                {(report) => <OutOfMemoryRecords report={report} />}
            </Answered>
            {expert && (
                <Sos
                    commands={['analyzeoom']}
                    note="analyzeoom prints the reason, and the details when the garbage collector failed to get memory, but not the bytes asked for or the collection's number: those come from the same record of the runtime (each GC heap's oom_info), which it reads without printing them."
                />
            )}
        </section>
    );
}

type OomReason = OutOfMemoryRecord['reason'];
type OomFailure = OutOfMemoryRecord['failure'];

/** Why the allocation failed, in words, and as SOS's analyzeoom prints it. */
const REASON: Readonly<Record<OomReason, { words: string; sos: string }>> = {
    none: { words: 'none recorded', sos: 'none recorded' },
    budget: { words: 'an internal error of the garbage collector, likely a bug in it', sos: 'OOM was due to an internal .Net error, likely a bug in the GC' },
    'cant-commit': { words: 'the garbage collector could not commit more memory', sos: "Didn't have enough memory to commit" },
    'cant-reserve': {
        words: 'an internal error of the garbage collector, likely a bug in it',
        sos: 'OOM was due to an internal .Net error, likely a bug in the GC',
    },
    'large-object-segment': {
        words: 'the garbage collector could not get a new segment for the large object heap',
        sos: "Didn't have enough memory to allocate an LOH segment",
    },
    'low-memory': { words: 'memory ran low during a collection', sos: 'Low on memory during GC' },
    'unproductive-full-gc': { words: 'a full collection could not be done', sos: 'Could not do a full GC' },
};

/** What the garbage collector failed to get, as SOS's analyzeoom details it. */
const FAILURE: Readonly<Record<OomFailure, string>> = {
    none: 'none',
    'reserve-segment': 'Failed to reserve memory',
    'commit-segment-begin': "Didn't have enough memory to commit beginning of the segment",
    'commit-ephemeral-segment': "Didn't have enough memory to commit the new ephemeral segment",
    'grow-table': "Didn't have enough memory to grow the internal GC data structures",
    'commit-table': "Didn't have enough memory to commit the internal GC data structures",
};

/** Size in bytes from which an allocation is for the large object heap unless the process changed it. */
const LARGE_OBJECT_HEAP_BYTES = 85_000;

/** The heap the allocation was for, as the runtime recorded it, or as its size tells when it did not. */
function heapOf(record: OutOfMemoryRecord): string {
    if (record.largeObjectHeap != null) return record.largeObjectHeap ? 'large object heap' : 'small object heap';
    return record.reason !== 'budget' && record.allocationBytes >= LARGE_OBJECT_HEAP_BYTES ? 'large object heap, by its size' : 'not recorded';
}

function OutOfMemoryRecords({ report }: { report: OutOfMemoryReport }) {
    const expert = useExpert();
    const unrecorded = report.records.some((record) => record.largeObjectHeap == null);
    return (
        <>
            <Incomplete status={report.status} reasonCode={report.reasonCode} />
            {report.status !== 'failed' && report.records.length === 0 && (
                <p className="verdict-line">
                    No allocation failed for lack of memory:{' '}
                    {report.heaps === 1 ? 'the GC heap recorded none' : `none of the ${count(report.heaps)} GC heaps recorded one`}.
                </p>
            )}
            {report.records.length > 0 && (
                <p className="verdict-line cause-text">
                    {report.records.length === 1 ? 'An allocation' : `${count(report.records.length)} allocations`} failed for lack of memory,{' '}
                    {report.heaps === 1
                        ? 'on the only GC heap'
                        : `on ${count(new Set(report.records.map((r) => r.heap)).size)} of the ${count(report.heaps)} GC heaps`}
                    .
                </p>
            )}
            {report.records.length > 0 && (
                <div className="table-wrap" role="region" aria-label="The allocations that failed" tabIndex={0}>
                    <table className="changes explore-table out-of-memory">
                        <thead>
                            <tr>
                                <th scope="col" className="num">
                                    GC heap
                                </th>
                                <th scope="col" className="num">
                                    Bytes asked for
                                </th>
                                <th scope="col">On the</th>
                                <th scope="col">Why</th>
                                {/* The number of the garbage collection, as SOS's analyzeoom prints it: a debugger's measure. */}
                                {expert && (
                                    <th scope="col" className="num">
                                        During collection
                                    </th>
                                )}
                                {expert && <th scope="col">As SOS prints it</th>}
                                {expert && <th scope="col">Details</th>}
                                {expert && (
                                    <th scope="col" className="num">
                                        Commit space at the collection
                                    </th>
                                )}
                            </tr>
                        </thead>
                        <tbody>
                            {report.records.map((record) => (
                                <tr key={record.heap}>
                                    <th scope="row" className="num">
                                        {record.heap}
                                    </th>
                                    <td className="num">{record.reason === 'budget' ? 'not recorded' : count(record.allocationBytes)}</td>
                                    <td>{heapOf(record)}</td>
                                    <td>{REASON[record.reason].words}</td>
                                    {expert && <td className="num">{count(record.gcIndex)}</td>}
                                    {expert && <td>{REASON[record.reason].sos}</td>}
                                    {expert && (
                                        <td>
                                            {record.failure === 'none'
                                                ? 'none'
                                                : `${record.largeObjectHeap === true ? 'LOH' : 'SOH'} ${FAILURE[record.failure]} ${exactBytes(record.failureBytes)}`}
                                        </td>
                                    )}
                                    {expert && (
                                        <td className="num">
                                            {record.availableCommitMegabytes === 0 ? 'not recorded' : `${count(record.availableCommitMegabytes)} MB`}
                                        </td>
                                    )}
                                </tr>
                            ))}
                        </tbody>
                    </table>
                </div>
            )}
            {unrecorded && (
                <p className="small mute">
                    The runtime records which heap an allocation was for only when it failed to get memory from the operating system. By its size, an allocation
                    of {count(LARGE_OBJECT_HEAP_BYTES)} bytes or more is for the large object heap, unless it is a pinned array (the pinned object heap) or the
                    GCLOHThreshold setting raised that size.
                </p>
            )}
        </>
    );
}
