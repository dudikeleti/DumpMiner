import { useEffect, useState } from 'react';
import { Breakable } from '../report/Breakable';
import { Button, Input, Label, SearchField } from 'react-aria-components';
import { useExpert } from '../app/expert';
import type { ObjectListReport, TypeReport } from '../host/protocol';
import { Sos } from '../report/Evidence';
import { bytes, count, plural, shortName } from '../report/format';
import { Answered, Incomplete } from './Answered';
import { useAnswer, useExplorer, useKept } from './context';
import { ask, type Answer } from './explore-session';
import { CompareView } from './CompareView';
import { Crumbs, generationText, Pager } from './HeapParts';
import { ExceptionsList, FinalizerList, HandlesList, HeapNav, SegmentsList } from './HeapLists';
import { ObjectLink, PlaceLink, TypeLink } from './links';
import { MemoryView } from './MemoryView';
import { ObjectView } from './ObjectView';
import { typeCodePlace, type HeapPlace } from './places';
import { WhatIfView } from './WhatIfView';

/**
 * The heap: its objects by type, a type's objects, one object and what keeps it alive, what a fix would free, the
 * runtime's lists of exceptions, objects to finalize, GC handles and segments, and the raw memory at an address.
 */
export function HeapView({ place }: { place: HeapPlace }) {
    return (
        <div className="explore heap-view">
            {place.kind === 'types' && <Types />}
            {place.kind === 'objects' && <Objects type={place.type} skip={place.skip} />}
            {place.kind === 'object' && <ObjectView address={place.address} elementOffset={place.elementOffset} graph={place.graph === true} />}
            {place.kind === 'whatif' && <WhatIfView cuts={place.cuts} />}
            {place.kind === 'compare' && <CompareView left={place.left} right={place.right} elementOffset={place.elementOffset} />}
            {place.kind === 'exceptions' && <ExceptionsList skip={place.skip} />}
            {place.kind === 'finalizer' && <FinalizerList skip={place.skip} />}
            {place.kind === 'handles' && <HandlesList skip={place.skip} />}
            {place.kind === 'segments' && <SegmentsList />}
            {place.kind === 'memory' && <MemoryView address={place.address} unit={place.unit} />}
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
    const nameContains = useSettled(filter, 300);
    const query = ask.types(top, nameContains);
    const current = useAnswer(session, query);
    const answer = useLastDone(current);
    return (
        <section aria-labelledby="types">
            <HeapNav current="types" />
            <h2 id="types" tabIndex={-1}>
                Objects on the heap, by type
            </h2>
            <p>
                Pick a type to list its objects. Each object counts its own size only, so the type with the most bytes is not always the cause: its objects may
                be the buffers of smaller objects that something keeps alive. To see what keeps an object alive, open it and press Find what keeps it alive.
            </p>
            <SearchField className="filter" value={filter} onChange={setFilter}>
                <Label>Find types by name</Label>
                <Input />
            </SearchField>
            <Answered answer={answer} query={query} doing="Counting the live objects by type: this walks the heap">
                {(report) => <TypeTable report={report} busy={current.status === 'running'} onMore={setTop} />}
            </Answered>
            {expert && (
                <Sos
                    commands={['dumpheap -stat -live']}
                    note="SOS’s -live does not follow thread-static fields, and DumpMiner does: objects that only a thread-static field keeps alive are counted here and not there, so SOS can show fewer live objects. Without -live it also counts dead objects and free space."
                />
            )}
        </section>
    );
}

function TypeTable({ report, busy, onMore }: { report: TypeReport; busy: boolean; onMore: (top: number) => void }) {
    const { heap, types, thresholds } = report;
    const next = TYPE_STEPS.find((step) => step === 0 || step > thresholds.top);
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
            {types !== null && (
                <>
                    <p className="small mute" role="status">
                        {thresholds.nameContains !== null && `${plural(types.total, 'type')} with “${thresholds.nameContains}” in the name. `}
                        {types.truncated ? `The ${count(types.items.length)} with the most bytes, of ${count(types.total)}.` : 'Most bytes first.'}
                    </p>
                    {types.items.length > 0 && (
                        <div className="table-wrap">
                            <table className="changes explore-table types">
                                <thead>
                                    <tr>
                                        <th scope="col">Type</th>
                                        <th scope="col" className="num">
                                            Objects
                                        </th>
                                        <th scope="col" className="num">
                                            Own size
                                        </th>
                                    </tr>
                                </thead>
                                <tbody>
                                    {types.items.map((item) => (
                                        <tr key={item.type}>
                                            <th scope="row">
                                                <TypeLink type={item.type} full />
                                            </th>
                                            <td className="num">{count(item.count)}</td>
                                            <td className="num">{bytes(item.bytes)}</td>
                                        </tr>
                                    ))}
                                </tbody>
                            </table>
                        </div>
                    )}
                    {types.truncated && next !== undefined && (
                        <Button className="react-aria-Button quiet" onPress={() => onMore(next)}>
                            {next === 0 || next >= types.total ? `Show all ${count(types.total)} types` : `Show ${count(next)} types`}
                        </Button>
                    )}
                </>
            )}
        </div>
    );
}

function Objects({ type, skip }: { type: string; skip: number }) {
    const session = useExplorer()?.session ?? null;
    const expert = useExpert();
    const query = ask.objects(type, skip);
    const answer = useLastDone(useAnswer(session, query));
    return (
        <section aria-labelledby="objects">
            <Crumbs place={{ kind: 'objects', type, skip }} type={type} />
            <h2 id="objects" tabIndex={-1}>
                <span className="mono">
                    <Breakable text={shortName(type)} />
                </span>{' '}
                objects
            </h2>
            <TypeFacts type={type} />
            <Answered answer={answer} query={query} doing={`Finding the ${shortName(type)} objects: this walks the heap`}>
                {(report) => (
                    <>
                        <ObjectTable type={type} report={report} />
                        {/* By method table: -type matches part of a name, and a generic name's spaces split it into several arguments. */}
                        {expert && report.objects !== null && report.objects.methodTables.length > 0 && (
                            <Sos commands={report.objects.methodTables.map((mt) => `dumpheap -mt ${mt} -live`)} />
                        )}
                    </>
                )}
            </Answered>
        </section>
    );
}

/** A type's full name, when it is longer than the short one, and the way to its C#. */
function TypeFacts({ type }: { type: string }) {
    const code = typeCodePlace(type);
    return (
        <p className="small">
            {shortName(type) !== type && <span className="mute mono">{type} </span>}
            {code !== null && <PlaceLink to={code}>Read its C#</PlaceLink>}
        </p>
    );
}

function ObjectTable({ type, report }: { type: string; report: ObjectListReport }) {
    const explorer = useExplorer();
    const { objects } = report;
    const turn = (skip: number) => explorer?.replace({ tab: 'heap', heap: { kind: 'objects', type, skip } });
    return (
        <>
            <Incomplete status={report.status} reasonCode={report.reasonCode} />
            {objects !== null && (
                <>
                    <p>
                        {objects.total === 0
                            ? 'No live object of this type is on the heap.'
                            : `${plural(objects.total, 'live object')}, ${bytes(objects.bytes)} in all, each counted by its own size. Pick one to see its fields and what keeps it alive.`}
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
                                                        <Breakable text={shortName(item.type)} />
                                                    </span>
                                                )}
                                            </th>
                                            <td className="num">{bytes(item.size)}</td>
                                            <td>{generationText(item.generation)}</td>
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
