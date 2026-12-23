import { useEffect, useState } from 'react';
import { Button, CheckboxButton, CheckboxField, Input, Label, SearchField, Text } from 'react-aria-components';
import { useExpert } from '../app/expert';
import type { Liveness, ObjectListReport, TypeReport } from '../host/protocol';
import { bytes, count, plural } from '../report/format';
import { TypeName, useNames } from '../report/names';
import { Answered, Incomplete } from './Answered';
import { useAnswer, useExplorer, useKept } from './context';
import { ask, LIVE, type Answer, type HeapFilter } from './explore-session';
import { CompareView } from './CompareView';
import { Crumbs, generationText, HeapFilterFields, HeapTallyTable, LIVENESS_WORDS, Pager, SosHeap, sosFilter, sosStatistics, useSize } from './HeapParts';
import { HeapCheckList, OutOfMemoryList, StringsList, SyncBlocksList } from './HeapHealth';
import { ExceptionsList, FinalizerList, HandlesList, HeapNav, SegmentsList } from './HeapLists';
import { MethodTableLink, ObjectLink, PlaceLink } from './links';
import { MemoryView } from './MemoryView';
import { ObjectView } from './ObjectView';
import { QueriesList, QueryView } from './QueriesView';
import { filterOf, objectsPlace, PART_WORDS, queryPlace, typeCodePlace, type HeapPlace } from './places';
import { typeOf } from './query-settings';
import { WhatIfView } from './WhatIfView';

/**
 * The heap: its objects by type, a type's objects, one object and what keeps it alive, what a fix would free, the
 * runtime's lists of exceptions, objects to finalize, GC handles and segments, the heap's health: duplicate strings,
 * the sync block table, corruption and allocations that failed for lack of memory, the queries over its objects, and the
 * raw memory at an address.
 */
export function HeapView({ place }: { place: HeapPlace }) {
    return (
        <div className="explore heap-view">
            {place.kind === 'types' && <Types />}
            {place.kind === 'objects' && <Objects place={place} />}
            {place.kind === 'object' && (
                <ObjectView
                    address={place.address}
                    elementOffset={place.elementOffset}
                    graph={place.graph === true}
                    layout={place.layout === true}
                    at={place.at}
                />
            )}
            {place.kind === 'whatif' && <WhatIfView cuts={place.cuts} />}
            {place.kind === 'compare' && <CompareView left={place.left} right={place.right} elementOffset={place.elementOffset} />}
            {place.kind === 'exceptions' && <ExceptionsList skip={place.skip} />}
            {place.kind === 'finalizer' && <FinalizerList skip={place.skip} />}
            {place.kind === 'handles' && <HandlesList skip={place.skip} />}
            {place.kind === 'segments' && <SegmentsList />}
            {place.kind === 'strings' && <StringsList skip={place.skip} liveness={place.liveness ?? 'live'} />}
            {place.kind === 'sync-blocks' && <SyncBlocksList skip={place.skip} heldOnly={place.heldOnly === true} />}
            {place.kind === 'heap-check' && <HeapCheckList skip={place.skip} />}
            {place.kind === 'out-of-memory' && <OutOfMemoryList />}
            {place.kind === 'queries' && <QueriesList />}
            {place.kind === 'query' && <QueryView place={place} />}
            {place.kind === 'memory' && <MemoryView address={place.address} unit={place.unit} mark={place.mark} />}
        </div>
    );
}

/** Keeps a value until it has not changed for a while, as a filter's text while the user types. */
export function useSettled<T>(value: T, ms: number): T {
    const [settled, setSettled] = useState(value);
    useEffect(() => {
        const timer = setTimeout(() => setSettled(value), ms);
        return () => clearTimeout(timer);
    }, [value, ms]);
    return settled;
}

/** The answer, or while a new one runs, the last one done, so that a list does not blank out while the user types. */
export function useLastDone<T>(answer: Answer<T>): Answer<T> {
    const [last, setLast] = useState<Answer<T> | null>(null);
    if (answer.status === 'done' && answer !== last) {
        setLast(answer);
    }

    return answer.status === 'running' && last !== null ? last : answer;
}

const TYPE_STEPS = [100, 1000, 0];

function Types() {
    const session = useExplorer()?.session ?? null;
    const expert = useExpert();
    const [filter, setFilter] = useKept('types.filter', '');
    const [top, setTop] = useKept('types.top', TYPE_STEPS[0] ?? 100);
    const [counted, setCounted] = useKept<HeapFilter>('types.counted', LIVE);
    const [split, setSplit] = useKept('types.byMethodTable', false);
    const byMethodTable = expert && split;
    const nameContains = useSettled(filter, 300);
    const query = ask.types(top, nameContains, counted, byMethodTable);
    const current = useAnswer(session, query);
    const answer = useLastDone(current);
    // A dump without the managed heap, as a minidump, has no list to count or find types in, so it offers no choices for one.
    const unread = answer.status === 'done' && answer.result.status === 'failed' && answer.result.reasonCode === 'heap-not-in-dump';
    return (
        <section aria-labelledby="types">
            <HeapNav current="types" />
            <h2 id="types" tabIndex={-1}>
                Objects on the heap, by type
            </h2>
            {!unread && (
                <>
                    <p>
                        Pick a type to list its objects. Each object counts its own size only, so the type with the most bytes is not always the cause: its
                        objects may be the buffers of smaller objects that something keeps alive. To see what keeps an object alive, open it and press Find what
                        keeps it alive.
                    </p>
                    <HeapFilterFields filter={counted} onChange={setCounted} noun="objects" />
                    <p className="small mute">{LIVENESS_WORDS[counted.liveness]}</p>
                    <SearchField className="filter" value={filter} onChange={setFilter}>
                        <Label>Find types by name</Label>
                        <Input />
                    </SearchField>
                </>
            )}
            {expert && !unread && (
                <CheckboxField className="check" isSelected={split} onChange={setSplit}>
                    <CheckboxButton>
                        <span className="mark" aria-hidden="true" />
                        One row per method table, with its module
                    </CheckboxButton>
                    <Text slot="description" className="small mute">
                        As SOS lists them: a type loaded twice, as by two load contexts, has two method tables.
                    </Text>
                </CheckboxField>
            )}
            <Answered
                answer={answer}
                query={query}
                doing={`Counting the ${counted.liveness === 'all' ? '' : `${counted.liveness} `}objects by type: this walks the heap`}
            >
                {(report) => <TypeTable report={report} busy={current.status === 'running'} onMore={setTop} />}
            </Answered>
            <SosHeap commands={sosStatistics(counted)} liveness={counted.liveness} report={answer.status === 'done' ? answer.result : null} />
        </section>
    );
}

function TypeTable({ report, busy, onMore }: { report: TypeReport; busy: boolean; onMore: (top: number) => void }) {
    const size = useSize();
    const { heap, types, thresholds } = report;
    const filter: HeapFilter = { liveness: thresholds.liveness, generation: thresholds.generation };
    const byMethodTable = thresholds.byMethodTable;
    const split = thresholds.liveness === 'all';
    const next = TYPE_STEPS.find((step) => step === 0 || step > thresholds.top);
    const noun = byMethodTable ? 'method table' : 'type';
    return (
        <div aria-busy={busy}>
            <Incomplete status={report.status} reasonCode={report.reasonCode} />
            {heap !== null && (
                <p>
                    The heap holds <b>{bytes(heap.liveBytes)}</b> in {plural(heap.liveObjects, 'live object')} of {plural(heap.typeCount, 'type')}: the objects
                    the program can still reach, without dead ones and free space.
                </p>
            )}
            {heap !== null && heap.unscannedThreadStacks > 0 && (
                <p className="small banner">
                    The stacks of {plural(heap.unscannedThreadStacks, 'thread')} are not in the dump: objects that only they referenced are not counted.
                </p>
            )}
            {report.allObjects !== null && <HeapTallyTable tally={report.allObjects} generation={thresholds.generation} />}
            {types !== null && (
                <>
                    <p className="small mute" role="status">
                        {thresholds.nameContains !== null && `${plural(types.total, noun)} with “${thresholds.nameContains}” in the name. `}
                        {types.truncated ? `The ${count(types.items.length)} with the most bytes, of ${count(types.total)}.` : 'Most bytes first.'}
                    </p>
                    {types.items.length === 0 && <p>{thresholds.nameContains === null ? `No object is counted.` : `No ${noun} matches.`}</p>}
                    {types.items.length > 0 && (
                        <div className="table-wrap" role="region" aria-label={`The objects by ${noun}`} tabIndex={0}>
                            <table className="changes explore-table types">
                                <thead>
                                    {/* The numbers first, as SOS lists them: a long name in a narrow window then hides none of them. */}
                                    <tr>
                                        <th scope="col" className="num">
                                            Objects
                                        </th>
                                        <th scope="col" className="num">
                                            Own size
                                        </th>
                                        {split && (
                                            <th scope="col" className="num">
                                                Live
                                            </th>
                                        )}
                                        {split && (
                                            <th scope="col" className="num">
                                                Dead
                                            </th>
                                        )}
                                        <th scope="col">Type</th>
                                        {byMethodTable && <th scope="col">Method table</th>}
                                        {byMethodTable && <th scope="col">Module</th>}
                                    </tr>
                                </thead>
                                <tbody>
                                    {types.items.map((item) => (
                                        <tr key={item.methodTable ?? item.type}>
                                            <td className="num">{count(item.count)}</td>
                                            <td className="num">{size(item.bytes)}</td>
                                            {split && <td className="num">{count(item.live?.count ?? 0)}</td>}
                                            {split && <td className="num">{count(item.dead?.count ?? 0)}</td>}
                                            <th scope="row">
                                                <PlaceLink to={objectsPlace(item.type, filter, item.methodTable ?? null)} mono>
                                                    {item.type}
                                                </PlaceLink>
                                            </th>
                                            {byMethodTable && (
                                                <td className="mono method-table">
                                                    {item.methodTable === null ? 'not read' : <MethodTableLink methodTable={item.methodTable} />}
                                                </td>
                                            )}
                                            {byMethodTable && <td className="mono">{item.module ?? 'not known'}</td>}
                                        </tr>
                                    ))}
                                </tbody>
                            </table>
                        </div>
                    )}
                    {types.truncated && next !== undefined && (
                        <Button className="react-aria-Button quiet" onPress={() => onMore(next)}>
                            {next === 0 || next >= types.total ? `Show all ${plural(types.total, noun)}` : `Show ${plural(next, noun)}`}
                        </Button>
                    )}
                </>
            )}
        </div>
    );
}

function Objects({ place }: { place: Extract<HeapPlace, { kind: 'objects' }> }) {
    const session = useExplorer()?.session ?? null;
    const explorer = useExplorer();
    const { type, skip } = place;
    const methodTable = place.methodTable ?? null;
    const names = useNames();
    const filter = filterOf(place);
    const query = ask.objects(type, skip, filter, methodTable);
    const answer = useLastDone(useAnswer(session, query));
    const choose = (chosen: HeapFilter) => {
        const next = objectsPlace(type, chosen, methodTable);
        explorer?.replace(next);
    };
    return (
        <section aria-labelledby="objects">
            <Crumbs place={place} type={type} />
            <h2 id="objects" tabIndex={-1}>
                <span className="mono">
                    <TypeName type={type} />
                </span>{' '}
                objects
            </h2>
            <TypeFacts type={type} />
            <TypeQueries type={type} />
            {methodTable !== null && (
                <p className="small">
                    Of method table <span className="mono">{methodTable}</span> only: the type&apos;s objects of other load contexts are not listed.
                </p>
            )}
            <HeapFilterFields filter={filter} onChange={choose} noun="objects" />
            <Answered answer={answer} query={query} doing={`Finding the ${names.type(type)} objects: this walks the heap`}>
                {(report) => (
                    <>
                        <ObjectTable place={place} report={report} />
                        <SosHeap commands={objectCommands(type, methodTable, report, filter)} liveness={filter.liveness} report={report} />
                    </>
                )}
            </Answered>
        </section>
    );
}

/**
 * The SOS commands that list a type's objects, by method table: -type matches part of a name, and a generic name's spaces
 * split it into several arguments.
 */
function objectCommands(type: string, methodTable: string | null, report: ObjectListReport, filter: HeapFilter): string[] {
    const tables = methodTable === null ? (report.objects?.methodTables ?? []) : [methodTable];
    return tables.length > 0 ? tables.map((mt) => `dumpheap -mt ${mt}${sosFilter(filter)}`) : [`dumpheap -type ${type}${sosFilter(filter)}`];
}

/** A type's full name, when the view writes it shorter, and the way to its C#. */
function TypeFacts({ type }: { type: string }) {
    const names = useNames();
    const code = typeCodePlace(type);
    return (
        <p className="small">
            {names.type(type) !== type && <span className="mute mono">{type} </span>}
            {code !== null && <PlaceLink to={code}>Read its C#</PlaceLink>}
        </p>
    );
}

/** The queries that ask about the objects of a type, with this one filled in. */
function TypeQueries({ type }: { type: string }) {
    const answer = useAnswer(useExplorer()?.session ?? null, ask.queries());
    const queries = answer.status === 'done' ? answer.result.queries : [];
    const about = queries.flatMap((ready) => {
        const parameter = typeOf(ready);
        return parameter === undefined ? [] : [{ name: ready.query.name ?? '', title: ready.title, set: [`${parameter.name}=${type}`] }];
    });
    return (
        about.length > 0 && (
            <nav aria-label="Queries about these objects" className="heap-nav small">
                <p>Ask about the live ones:</p>
                <ul className="plain">
                    {about.map(({ name, title, set }) => (
                        <li key={name}>
                            <PlaceLink to={queryPlace(name, set)}>{title}</PlaceLink>
                        </li>
                    ))}
                </ul>
            </nav>
        )
    );
}

/** What a list of objects holds, in words: "live objects", "dead objects" or "objects, live and dead". */
const objectsWords = (n: number, liveness: Liveness): string =>
    liveness === 'all' ? `${plural(n, 'object')}, live and dead` : plural(n, `${liveness} object`);

function ObjectTable({ place, report }: { place: Extract<HeapPlace, { kind: 'objects' }>; report: ObjectListReport }) {
    const explorer = useExplorer();
    const size = useSize();
    const { objects } = report;
    const { type } = place;
    const turn = (skip: number) => explorer?.replace({ tab: 'heap', heap: { ...place, skip } });
    const split = report.liveness === 'all';
    const where = report.generation === null ? 'on the heap' : `in ${PART_WORDS[report.generation]}`;
    return (
        <>
            <Incomplete status={report.status} reasonCode={report.reasonCode} />
            {objects !== null && (
                <>
                    <p>
                        {objects.total === 0
                            ? `No ${report.liveness === 'all' ? '' : `${report.liveness} `}object of this type is ${where}.`
                            : `${objectsWords(objects.total, report.liveness)}, ${bytes(objects.bytes)} in all, each counted by its own size. Pick one to see its fields and what keeps it alive.`}
                    </p>
                    {objects.items.length > 0 && (
                        <div className="table-wrap">
                            <table className="changes explore-table objects">
                                <thead>
                                    <tr>
                                        <th scope="col">Address</th>
                                        <th scope="col" className="num">
                                            Own size
                                        </th>
                                        <th scope="col">Where on the heap</th>
                                        {split && <th scope="col">Live</th>}
                                    </tr>
                                </thead>
                                <tbody>
                                    {objects.items.map((item) => (
                                        <tr key={item.address}>
                                            <th scope="row">
                                                <ObjectLink address={item.address} />
                                                {item.type !== type && (
                                                    <span className="small mute mono">
                                                        {' '}
                                                        <TypeName type={item.type} />
                                                    </span>
                                                )}
                                            </th>
                                            <td className="num">{size(item.size)}</td>
                                            <td>{generationText(item.generation)}</td>
                                            {split && <td>{item.live === true ? 'live' : item.live === false ? 'dead' : 'not known'}</td>}
                                        </tr>
                                    ))}
                                </tbody>
                            </table>
                        </div>
                    )}
                    {objects.total > objects.items.length && (
                        <Pager
                            first={objects.skip}
                            shown={objects.items.length}
                            total={objects.total}
                            noun="objects"
                            onTurn={turn}
                            hasNext={objects.truncated}
                        />
                    )}
                </>
            )}
        </>
    );
}
