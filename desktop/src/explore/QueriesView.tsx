import { useState } from 'react';
import { Button } from 'react-aria-components';
import { useExpert } from '../app/expert';
import type { HeapQuery, HeapQueryGroup, HeapQueryReport, HeapQueryResult, HeapQueryValue, QueryCatalog, ReadyQuery } from '../host/protocol';
import { Breakable } from '../report/Breakable';
import { copyText } from '../report/clipboard';
import { count, plural, rootKind } from '../report/format';
import { MemberName, TypeName } from '../report/names';
import { Answered, Incomplete } from './Answered';
import { useAnswer, useExplorer } from './context';
import { ask } from './explore-session';
import { useLastDone } from './HeapView';
import { HeapNav, useTurn } from './HeapLists';
import { Pager, useBytes, useSize } from './HeapParts';
import { ObjectLink, PlaceLink, TypeLink } from './links';
import { queryPlace, type Place, type QueryPlace } from './places';
import { QueryForm } from './QueryForm';
import {
    askedFor,
    askedPlace,
    canList,
    changed,
    derivedOf,
    fieldWords,
    groupFields,
    needsNothing,
    queryCommand,
    setOf,
    settingsOf,
    subjectOf,
    valueWords,
} from './query-settings';
import './queries.css';

const inHeap = (heap: QueryPlace): Place => ({ tab: 'heap', heap });

/** The heap queries that come with DumpMiner, each a way to ask it. */
export function QueriesList() {
    const session = useExplorer()?.session ?? null;
    const query = ask.queries();
    const answer = useAnswer(session, query);
    return (
        <section aria-labelledby="queries">
            <HeapNav current="queries" />
            <h2 id="queries" tabIndex={-1}>
                Queries
            </h2>
            <p>
                A query finds the objects that match what you ask, or counts them by a value they hold. It answers and judges nothing: what it lists is not a
                problem by itself, and every number in it can be changed.
            </p>
            <Answered answer={answer} query={query} doing="Listing the queries">
                {(catalog) => (
                    <dl className="queries">
                        {catalog.queries.map((ready) => (
                            <div key={ready.query.name}>
                                <dt>
                                    <PlaceLink to={queryPlace(ready.query.name ?? '', [], needsNothing(ready))}>{ready.title}</PlaceLink>
                                </dt>
                                <dd>{ready.description}</dd>
                            </div>
                        ))}
                    </dl>
                )}
            </Answered>
        </section>
    );
}

/** One of the queries: what it asks to fill in, and its answer. */
export function QueryView({ place }: { place: QueryPlace }) {
    const session = useExplorer()?.session ?? null;
    const query = ask.queries();
    const answer = useAnswer(session, query);
    return (
        <section aria-labelledby="query">
            <HeapNav current="queries" inside />
            <Answered answer={answer} query={query} doing="Listing the queries">
                {(catalog) => {
                    const ready = catalog.queries.find((known) => known.query.name === place.ready);
                    return ready === undefined ? (
                        <h2 id="query" tabIndex={-1}>
                            There is no query {place.ready}
                        </h2>
                    ) : place.group === undefined ? (
                        <Asked place={place} ready={ready} catalog={catalog} />
                    ) : (
                        <Group place={place} group={place.group} ready={ready} catalog={catalog} />
                    );
                }}
            </Answered>
        </section>
    );
}

function Asked({ place, ready, catalog }: { place: QueryPlace; ready: ReadyQuery; catalog: QueryCatalog }) {
    const explorer = useExplorer();
    const { asked } = place;
    const isOld = asked !== undefined && JSON.stringify(asked) !== JSON.stringify(place.set);
    return (
        <>
            <h2 id="query" tabIndex={-1}>
                {ready.title}
            </h2>
            <p>{ready.description}</p>
            {/* A query with nothing to change is asked once, and its answer is all there is to it. */}
            {(asked === undefined || askedFor(ready).length > 0) && (
                <QueryForm
                    query={ready}
                    catalog={catalog}
                    settings={settingsOf(place.set)}
                    onChange={(settings) => explorer?.replace(inHeap({ ...place, set: setOf(ready, settings) }))}
                    // The first answer comes under the form it was asked in; another one is a step that Back returns from.
                    onAsk={() => (asked === undefined ? explorer?.replace(inHeap(askedPlace(place))) : explorer?.go(inHeap(askedPlace(place)), false))}
                />
            )}
            {isOld && (
                <p className="small banner" role="status">
                    The answer below is to what was asked before the change. Run the query to ask what the form says now.
                </p>
            )}
            {asked !== undefined && <QueryAnswer key={JSON.stringify(asked)} place={place} asked={asked} ready={ready} catalog={catalog} />}
        </>
    );
}

/** What the objects of a group have in common, in words. */
const groupWords = (group: HeapQueryGroup, fields: readonly string[], ready: ReadyQuery): string =>
    group.keys.map((key, i) => `${fieldWords(ready, fields[i] ?? 'value')} is ${valueWords(key)}`).join(' and ');

/** The objects of one group of an answer, which its values name. */
function Group({ place, group, ready, catalog }: { place: QueryPlace; group: HeapQueryGroup; ready: ReadyQuery; catalog: QueryCatalog }) {
    const { ready: name, set, asked = set } = place;
    const settings = settingsOf(asked);
    const typeName = subjectOf(ready, settings)?.type;
    const fields = groupFields(ready, settings);
    return (
        <>
            <nav aria-label="The query of this group" className="crumbs small">
                <ol className="plain">
                    <li>
                        <PlaceLink to={inHeap({ kind: 'query', ready: name, set, asked, skip: 0 })}>{ready.title}</PlaceLink>
                    </li>
                    <li aria-current="page">one group of it</li>
                </ol>
            </nav>
            <h2 id="query" tabIndex={-1}>
                {typeName === undefined ? 'Objects' : <TypeName type={typeName} />} {typeName === undefined ? 'whose' : 'objects whose'}{' '}
                {groupWords(group, fields, ready)}
            </h2>
            <QueryAnswer key={group.example} place={place} asked={asked} ready={ready} catalog={catalog} />
        </>
    );
}

// While another page of the same answer is read, the one before stays; its key keeps it from standing in for another question's.
function QueryAnswer({ place, asked, ready, catalog }: { place: QueryPlace; asked: readonly string[]; ready: ReadyQuery; catalog: QueryCatalog }) {
    const explorer = useExplorer();
    const query = ask.readyQuery(place.ready, asked, place.skip, place.group ?? null);
    const answer = useLastDone(useAnswer(explorer?.session ?? null, query));
    return (
        <Answered answer={answer} query={query} doing="Looking through the objects: this walks the heap">
            {(report) => (
                <>
                    <Incomplete status={report.status} reasonCode={report.reasonCode} />
                    {report.result !== null && (
                        <Result place={place} asked={asked} ready={ready} catalog={catalog} query={report.query} result={report.result} />
                    )}
                    {place.group === undefined && <Command report={report} place={place} asked={asked} />}
                </>
            )}
        </Answered>
    );
}

interface Answer {
    place: QueryPlace;
    asked: readonly string[];
    ready: ReadyQuery;
    catalog: QueryCatalog;
    query: HeapQuery;
    result: HeapQueryResult;
}

/** What the query found: how many objects, then their groups, or what holds them and the objects themselves. */
function Result({ place, asked, ready, catalog, query, result }: Answer) {
    const { matched, types } = result;
    const derived = derivedOf(ready);
    const type = query.from?.type ?? null;
    return (
        <>
            <p className="verdict-line" role="status">
                <Lead query={query} result={result} />
            </p>
            {result.examined === 0 && result.similarTypes !== null && (
                <p>
                    {result.similarTypes.length === 1 ? 'A type with a similar name: ' : 'Types with similar names: '}
                    {result.similarTypes.map((similar, i) => (
                        <span key={similar}>
                            {i > 0 && ', '}
                            <TypeLink type={similar} />
                        </span>
                    ))}
                    .
                </p>
            )}
            {result.derivedNotExamined !== null && result.derivedNotExamined > 0 && type !== null && (
                <p className="small banner">
                    {plural(result.derivedNotExamined, 'live object')} of types that derive from <TypeName type={type} />{' '}
                    {result.derivedNotExamined === 1 ? 'was' : 'were'} not looked at.{' '}
                    {derived !== undefined && (
                        <PlaceLink to={queryPlace(place.ready, setOf(ready, changed(settingsOf(asked), { [derived.name]: null })), true)}>
                            Look at them too
                        </PlaceLink>
                    )}
                </p>
            )}
            {result.notRead > 0 && (
                <p className="small banner">{plural(result.notRead, 'more object')} may match: the dump lacks the memory of a value the query compares.</p>
            )}
            {matched.count > 0 && (
                <>
                    {result.groups !== null && <Groups place={place} asked={asked} ready={ready} catalog={catalog} query={query} groups={result.groups} />}
                    {/* Where each holds one object, the rows of the objects say it all. */}
                    {result.holders !== null && countsSeveral(result.holders.items) && <Holders holders={result.holders} />}
                    {result.objects !== null && result.objects.items.length > 0 && (
                        <Objects place={place} ready={ready} catalog={catalog} query={query} objects={result.objects} severalTypes={types.total > 1} />
                    )}
                    {types.total > 1 && countsSeveral(types.items) && <Types types={types} />}
                </>
            )}
        </>
    );
}

/** Whether a count of the objects by what holds them, or by type, sums up any. */
const countsSeveral = (items: readonly { readonly count: number }[]): boolean => items.some((item) => item.count > 1);

/** The answer in a sentence: how many of the objects looked at match, and their size. */
function Lead({ query, result }: { query: HeapQuery; result: HeapQueryResult }) {
    const size = useBytes();
    const { examined, matched } = result;
    const type = query.from?.type ?? null;
    if (examined === 0 && type !== null) {
        return (
            <>
                There are no live objects of <TypeName type={type} />.
            </>
        );
    }

    if (matched.count === 0) {
        return <>None of the {plural(examined, 'object')} looked at matches.</>;
    }

    const bytes = `${size(matched.bytes)} by ${matched.count === 1 ? 'itself' : 'themselves'}.`;
    return (query.where ?? []).length === 0 ? (
        <>
            <b>{plural(matched.count, 'object')}</b>, {bytes}
        </>
    ) : (
        <>
            <b>{count(matched.count)}</b> of the {plural(examined, 'object')} looked at {matched.count === 1 ? 'matches' : 'match'}, {bytes}
        </>
    );
}

/** What heads the column of a value: a field by its name or its title, a computed value in words, or in the expert view as queries write it. */
function ValueName({ name, ready, catalog }: { name: string; ready: ReadyQuery; catalog: QueryCatalog }) {
    const expert = useExpert();
    const computed = catalog.computedValues.find((value) => value.name === name);
    const title = computed?.title ?? ready.fieldTitles.find((known) => known.field === name)?.title;
    return title !== undefined && !expert ? (
        <span title={computed?.description ?? name}>{title}</span>
    ) : (
        <span className="mono" title={computed?.description}>
            <Breakable text={name} />
        </span>
    );
}

const BYTES: ReadonlySet<string> = new Set(['size()', 'unusedBytes()']);

/** Whether a value is counted from the object, as its items, and so reads best as a number in a column of numbers. */
const isCounted = (name: string, catalog: QueryCatalog): boolean =>
    catalog.computedValues.some((value) => value.name === name && (value.kind === 'integer' || value.kind === 'number'));

/** A value as the dump holds it: a text in quotes, an enum's by its name with its number, an object as a way to it. */
function Value({ value, name, catalog }: { value: HeapQueryValue; name: string; catalog: QueryCatalog }) {
    const size = useSize();
    const box =
        value.type === null ? null : (
            <span className="small mute">
                {' '}
                <TypeName type={value.type} />
            </span>
        );
    switch (value.kind) {
        case 'null':
        case 'absent':
        case 'unreadable':
            return <span className="mute">{valueWords(value)}</span>;
        case 'text':
            return (
                <>
                    <span className="mono string-value">
                        “<Breakable text={value.text ?? ''} />”
                    </span>
                    {value.length !== null && (
                        <span className="small mute">
                            {' '}
                            (the first {count(value.text?.length ?? 0)} of {plural(value.length, 'character')})
                        </span>
                    )}
                    {box}
                </>
            );
        case 'object':
            return (
                <>
                    <ObjectLink address={value.text ?? ''} />
                    {box}
                </>
            );
        case 'struct':
            return value.type === null ? <span className="mute">a struct</span> : <TypeName type={value.type} />;
        case 'type':
            return <TypeLink type={value.text ?? ''} />;
        default:
            if (value.text !== null && isCounted(name, catalog)) {
                return BYTES.has(name) ? size(Number(value.text)) : count(Number(value.text));
            }

            return (
                <>
                    {value.member === null ? (
                        value.text
                    ) : (
                        <>
                            {value.member} <span className="small mute">({value.text})</span>
                        </>
                    )}
                    {box}
                </>
            );
    }
}

function Groups({
    place,
    asked,
    ready,
    catalog,
    query,
    groups,
}: Pick<Answer, 'place' | 'asked' | 'ready' | 'catalog' | 'query'> & { groups: NonNullable<HeapQueryResult['groups']> }) {
    const turn = useTurn((skip) => ({ ...place, skip }));
    const size = useSize();
    const fields = query.groupBy ?? [];
    const least = query.minCount ?? 1;
    const values =
        fields.length === 1 ? plural(groups.distinct, 'different value') : plural(groups.distinct, 'different combination', 'different combinations of values');
    return (
        <>
            <p>
                They have {values}
                {least > 1 && `; ${count(groups.total)} of them ${groups.total === 1 ? 'has' : 'have'} at least ${plural(least, 'object')}`}.
            </p>
            {groups.items.length > 0 && (
                <div className="table-wrap">
                    <table className="changes explore-table query-groups">
                        <thead>
                            <tr>
                                {fields.map((field) => (
                                    <th key={field} scope="col">
                                        <ValueName name={field} ready={ready} catalog={catalog} />
                                    </th>
                                ))}
                                <th scope="col" className="num">
                                    Objects
                                </th>
                                <th scope="col" className="num">
                                    Own size
                                </th>
                                <th scope="col">Which</th>
                            </tr>
                        </thead>
                        <tbody>
                            {groups.items.map((group) => (
                                <tr key={group.example}>
                                    {group.keys.map((key, i) => {
                                        const name = fields[i] ?? '';
                                        const value = <Value value={key} name={name} catalog={catalog} />;
                                        return i === 0 ? (
                                            <th key={name} scope="row">
                                                {value}
                                            </th>
                                        ) : (
                                            <td key={name}>{value}</td>
                                        );
                                    })}
                                    <td className="num">{count(group.objects.count)}</td>
                                    <td className="num">{size(group.objects.bytes)}</td>
                                    <td>
                                        {group.objects.count === 1 || !canList(group) ? (
                                            <>
                                                {group.objects.count > 1 && 'One of them: '}
                                                <ObjectLink address={group.example} />
                                            </>
                                        ) : (
                                            <PlaceLink
                                                to={inHeap({ kind: 'query', ready: place.ready, set: asked, asked, group, skip: 0 })}
                                                label={`List them: the objects whose ${groupWords(group, fields, ready)}`}
                                            >
                                                List them
                                            </PlaceLink>
                                        )}
                                    </td>
                                </tr>
                            ))}
                        </tbody>
                    </table>
                </div>
            )}
            {groups.total > groups.items.length && (
                <Pager first={groups.skip} shown={groups.items.length} total={groups.total} noun="values" onTurn={turn} hasNext={groups.truncated} />
            )}
        </>
    );
}

/** How many of the fields and roots that hold the objects are listed before the user asks for the others. */
const LISTED_HOLDERS = 10;

function Holders({ holders }: { holders: NonNullable<HeapQueryResult['holders']> }) {
    const size = useSize();
    const [all, setAll] = useState(false);
    const listed = all ? holders.items : holders.items.slice(0, LISTED_HOLDERS);
    return (
        <>
            <h3>What holds them</h3>
            <p className="small mute">
                The fields and roots that reference them, directly or through collections, arrays and delegates. An object that two fields hold counts for both.
            </p>
            <div className="table-wrap">
                <table className="changes explore-table query-holders">
                    <thead>
                        <tr>
                            <th scope="col">Held by</th>
                            <th scope="col" className="num">
                                Objects
                            </th>
                            <th scope="col" className="num">
                                Own size
                            </th>
                        </tr>
                    </thead>
                    <tbody>
                        {listed.map((holder) => (
                            <tr key={`${holder.root ?? ''} ${holder.name}`}>
                                <th scope="row">
                                    <span className="mono">
                                        <MemberName name={holder.name} />
                                    </span>
                                    {holder.root !== null && holder.name.toLowerCase() !== rootKind(holder.root).toLowerCase() && (
                                        <span className="small mute"> {rootKind(holder.root)}</span>
                                    )}
                                </th>
                                <td className="num">{count(holder.count)}</td>
                                <td className="num">{size(holder.bytes)}</td>
                            </tr>
                        ))}
                    </tbody>
                </table>
            </div>
            {listed.length < holders.items.length && (
                <Button className="react-aria-Button quiet" onPress={() => setAll(true)}>
                    Show {count(holders.items.length - listed.length)} more
                </Button>
            )}
            {listed.length === holders.items.length && holders.truncated && (
                <p className="small mute">{count(holders.total - listed.length)} more fields and roots, which hold fewer, are not listed.</p>
            )}
        </>
    );
}

function Objects({
    place,
    ready,
    catalog,
    query,
    objects,
    severalTypes,
}: Pick<Answer, 'place' | 'ready' | 'catalog' | 'query'> & { objects: NonNullable<HeapQueryResult['objects']>; severalTypes: boolean }) {
    const turn = useTurn((skip) => ({ ...place, skip }));
    const size = useSize();
    const show = query.show ?? [];
    return (
        <>
            {query.holders && objects.items.length > 1 && <h3>The objects</h3>}
            <div className="table-wrap">
                <table className="changes explore-table query-objects">
                    <thead>
                        <tr>
                            <th scope="col">Address</th>
                            {show.map((name) => (
                                <th key={name} scope="col" className={isCounted(name, catalog) ? 'num' : undefined}>
                                    <ValueName name={name} ready={ready} catalog={catalog} />
                                </th>
                            ))}
                            <th scope="col" className="num">
                                Own size
                            </th>
                            {severalTypes && <th scope="col">Type</th>}
                            {query.holders && <th scope="col">Held by</th>}
                        </tr>
                    </thead>
                    <tbody>
                        {objects.items.map((item) => (
                            <tr key={item.address}>
                                <th scope="row">
                                    <ObjectLink address={item.address} />
                                </th>
                                {item.values.map((value, i) => {
                                    const name = show[i] ?? '';
                                    return (
                                        <td key={name} className={isCounted(name, catalog) ? 'num' : undefined}>
                                            <Value value={value} name={name} catalog={catalog} />
                                        </td>
                                    );
                                })}
                                <td className="num">{size(item.size)}</td>
                                {severalTypes && (
                                    <td>
                                        <TypeLink type={item.type} />
                                    </td>
                                )}
                                {query.holders && (
                                    <td className="mono">
                                        {(item.heldBy ?? []).map((name) => (
                                            <div key={name}>
                                                <MemberName name={name} />
                                            </div>
                                        ))}
                                    </td>
                                )}
                            </tr>
                        ))}
                    </tbody>
                </table>
            </div>
            {objects.total > objects.items.length && (
                <Pager first={objects.skip} shown={objects.items.length} total={objects.total} noun="objects" onTurn={turn} hasNext={objects.truncated} />
            )}
        </>
    );
}

function Types({ types }: { types: HeapQueryResult['types'] }) {
    const size = useSize();
    return (
        <>
            <h3>Their types</h3>
            <div className="table-wrap">
                <table className="changes explore-table query-types">
                    <thead>
                        <tr>
                            <th scope="col">Type</th>
                            <th scope="col" className="num">
                                Objects that match
                            </th>
                            <th scope="col" className="num">
                                Own size
                            </th>
                        </tr>
                    </thead>
                    <tbody>
                        {types.items.map((type) => (
                            <tr key={type.name}>
                                <th scope="row" className="mono">
                                    <TypeName type={type.name} />
                                </th>
                                <td className="num">{count(type.count)}</td>
                                <td className="num">{size(type.bytes)}</td>
                            </tr>
                        ))}
                    </tbody>
                </table>
            </div>
            {types.truncated && <p className="small mute">{count(types.total - types.items.length)} more types are not listed.</p>}
        </>
    );
}

/** In Expert view, the command that asks the same, for a script or a colleague. */
function Command({ report, place, asked }: { report: HeapQueryReport; place: QueryPlace; asked: readonly string[] }) {
    const expert = useExpert();
    const [copied, setCopied] = useState<string | null>(null);
    const command = queryCommand(report.dump.path, place.ready, asked);
    if (!expert || command === null) {
        return null;
    }

    return (
        <div className="small">
            <p className="mute">The same from the command line, which also writes it as JSON with --json:</p>
            <code className="command">
                <Breakable text={command} />
            </code>{' '}
            <Button
                className="react-aria-Button quiet"
                onPress={() => {
                    void copyText(command).then((done) => setCopied(done ? 'Copied the command.' : 'Could not copy it: select it and copy it by hand.'));
                }}
            >
                Copy the command
            </Button>
            <span className="mute" role="status">
                {copied}
            </span>
        </div>
    );
}
