import { Button } from 'react-aria-components';
import { useExpert } from '../app/expert';
import type { ArrayElement, ObjectField, ObjectReport, RootPath, RootPathReport } from '../host/protocol';
import { Sos } from '../report/Evidence';
import { bytes, count, plural, rootKind, shortName } from '../report/format';
import { Answered, Incomplete } from './Answered';
import { useAnswer, useExplorer, useKept } from './context';
import { ask, TEXT_PREVIEW } from './explore-session';
import { Crumbs, generationText, Pager } from './HeapParts';
import { ObjectLink, PlaceLink, TypeLink } from './links';
import { chainCuts, holderOf, stepGloss } from './chains';
import { ReferenceGraph } from './graphs/ReferenceGraph';
import { ViewSwitch } from './graphs/ViewSwitch';
import { whatIfPlace } from './places';

/** The most characters of a string the view asks for at once. */
const TEXT_LIMIT = 1_048_576;

/** One object: what it is, its fields, elements or text, and what keeps it alive; or the objects around it as a graph. */
export function ObjectView({ address, elementOffset, graph = false }: { address: string; elementOffset: number; graph?: boolean }) {
    const explorer = useExplorer();
    const session = explorer?.session ?? null;
    const expert = useExpert();
    const [textLength, setTextLength] = useKept(`object.${address}.text`, TEXT_PREVIEW);
    const query = ask.object(address, elementOffset, textLength);
    const answer = useAnswer(session, query);
    const type = answer.status === 'done' ? (answer.result.target?.type ?? null) : null;
    return (
        <section aria-labelledby="object">
            <Crumbs place={{ kind: 'object', address, elementOffset }} type={type} />
            <h2 id="object" tabIndex={-1}>
                {type === null ? 'Object' : <span className="mono">{shortName(type)}</span>} at <span className="mono">{address}</span>
            </h2>
            {explorer !== null && (
                <ViewSwitch
                    graph={graph}
                    list="Details"
                    label="Show the object as"
                    onChange={(drawn) =>
                        explorer.replace({
                            tab: 'heap',
                            heap: drawn ? { kind: 'object', address, elementOffset, graph: true } : { kind: 'object', address, elementOffset },
                        })
                    }
                />
            )}
            <Answered answer={answer} query={query} doing={`Reading the object at ${address}`}>
                {(report) => (
                    <>
                        <Incomplete status={report.status} reasonCode={report.reasonCode} />
                        {report.target !== null && graph && <ReferenceGraph target={{ ...report, target: report.target }} />}
                        {report.target !== null && !graph && (
                            <>
                                <dl className="facts">
                                    <dt>Type</dt>
                                    <dd>
                                        <TypeLink type={report.target.type} full />
                                    </dd>
                                    <dt>Size</dt>
                                    <dd>{bytes(report.target.size)}: this object alone, with its header, not what it references</dd>
                                    <dt>Where</dt>
                                    <dd>{generationText(report.target.generation)}</dd>
                                </dl>
                                {report.fields !== null && <Fields fields={report.fields} />}
                                {report.elements !== null && <Elements report={report} elementOffset={elementOffset} />}
                                {report.text !== null && <Text text={report.text} onMore={setTextLength} />}
                                {expert && <Sos commands={[report.elements === null ? `dumpobj ${address}` : `dumparray ${address}`]} />}
                                <Roots address={address} />
                            </>
                        )}
                    </>
                )}
            </Answered>
        </section>
    );
}

/** What a field or an element holds: a link to the object it references, or its value. */
function Value({ item }: { item: ObjectField | ArrayElement }) {
    switch (item.kind) {
        case 'reference':
            return item.address === null ? (
                <span className="mute">null</span>
            ) : (
                <>
                    <ObjectLink address={item.address} />
                    {item.objectType !== null && <span className="small mute mono"> {shortName(item.objectType)}</span>}
                </>
            );
        case 'struct':
            return <span className="mute">a struct, its fields follow</span>;
        case 'value':
            return item.value === null ? (
                <span className="mute">not in the dump</span>
            ) : (
                <>
                    <span className="mono">{item.value}</span>
                    {item.enumMember !== null && <span className="small mute mono"> {item.enumMember}</span>}
                </>
            );
    }
}

function Fields({ fields }: { fields: readonly ObjectField[] }) {
    return (
        <section aria-labelledby="fields">
            <h3 id="fields">Fields</h3>
            {fields.length === 0 ? <p className="mute">It has no fields.</p> : <FieldTable fields={fields} />}
        </section>
    );
}

/** The fields of an object, or of a struct in an array. */
function FieldTable({ fields }: { fields: readonly ObjectField[] }) {
    return (
        <div className="table-wrap">
            <table className="changes explore-table fields">
                <thead>
                    <tr>
                        <th scope="col">Field</th>
                        <th scope="col">Declared type</th>
                        <th scope="col">Value</th>
                    </tr>
                </thead>
                <tbody>
                    {fields.map((field, i) => (
                        <tr key={`${field.declaringType ?? ''}.${field.name}.${String(i)}`}>
                            <th scope="row" className="mono">
                                {field.name}
                                {field.declaringType !== null && <span className="small mute"> of {shortName(field.declaringType)}</span>}
                            </th>
                            <td className="mono small">{field.type === null ? <span className="mute">reference</span> : shortName(field.type)}</td>
                            <td>
                                <Value item={field} />
                            </td>
                        </tr>
                    ))}
                </tbody>
            </table>
        </div>
    );
}

function Elements({ report, elementOffset }: { report: ObjectReport; elementOffset: number }) {
    const explorer = useExplorer();
    const elements = report.elements;
    if (elements === null || report.target === null) {
        return null;
    }

    const address = report.target.address;
    return (
        <section aria-labelledby="elements">
            <h3 id="elements">Elements</h3>
            <p>
                {elements.items.some((item) => item.kind === 'value' && item.value === null) && 'A question mark is a value the dump does not hold. '}
                An array of {plural(elements.length, 'element')}
                {elements.elementType !== null && (
                    <>
                        {' '}
                        of <span className="mono">{shortName(elements.elementType)}</span>
                    </>
                )}
                .
            </p>
            {elements.items.length > 0 && elements.items.every((item) => item.kind === 'value') && <ValueGrid items={elements.items} />}
            {elements.items.length > 0 && !elements.items.every((item) => item.kind === 'value') && (
                <div className="table-wrap">
                    <table className="changes explore-table elements">
                        <thead>
                            <tr>
                                <th scope="col" className="num">
                                    Index
                                </th>
                                <th scope="col">Value</th>
                            </tr>
                        </thead>
                        <tbody>
                            {elements.items.map((item) => (
                                <tr key={item.index}>
                                    <th scope="row" className="num">
                                        {count(item.index)}
                                    </th>
                                    <td>
                                        <Value item={item} />
                                        {item.fields !== null && item.fields.length > 0 && <FieldTable fields={item.fields} />}
                                    </td>
                                </tr>
                            ))}
                        </tbody>
                    </table>
                </div>
            )}
            {elements.length > elements.items.length && (
                <Pager
                    first={elementOffset}
                    shown={elements.items.length}
                    total={elements.length}
                    noun="elements"
                    hasNext={elements.truncated}
                    onTurn={(first) => explorer?.replace({ tab: 'heap', heap: { kind: 'object', address, elementOffset: first } })}
                />
            )}
        </section>
    );
}

/** Elements that hold values, such as the bytes of a byte array: as many to a line as the window fits, each after its index. */
function ValueGrid({ items }: { items: readonly ArrayElement[] }) {
    return (
        <ol className="plain value-grid">
            {items.map((item) => (
                <li key={item.index}>
                    <span className="small mute">{count(item.index)}</span> <span className="mono">{item.value ?? '?'}</span>
                    {item.enumMember !== null && <span className="small mute mono"> {item.enumMember}</span>}
                </li>
            ))}
        </ol>
    );
}

function Text({ text, onMore }: { text: NonNullable<ObjectReport['text']>; onMore: (length: number) => void }) {
    return (
        <section aria-labelledby="text">
            <h3 id="text">Text</h3>
            <p className="small mute">{plural(text.length, 'character')}.</p>
            {text.value === null ? (
                <p className="mute">The dump does not hold this string's characters.</p>
            ) : (
                // A long text scrolls in its box, which the keyboard reaches too.
                <pre className="text" tabIndex={0}>
                    {text.value}
                </pre>
            )}
            {text.truncated && (
                <Button className="react-aria-Button quiet" onPress={() => onMore(text.length > TEXT_LIMIT ? TEXT_LIMIT : 0)}>
                    {text.length > TEXT_LIMIT ? `Show the first ${count(TEXT_LIMIT)} characters` : `Show all ${count(text.length)} characters`}
                </Button>
            )}
        </section>
    );
}

/**
 * What keeps the object alive. The first search on a dump builds an index of the heap's references, which takes a
 * while on a large dump, so it waits to be asked; once the index is built, every object's roots are searched at once.
 */
function Roots({ address }: { address: string }) {
    const session = useExplorer()?.session ?? null;
    const [asked, setAsked] = useKept(`object.${address}.roots`, session?.searchedRoots ?? false);
    const [all, setAll] = useKept(`object.${address}.allRoots`, false);
    return (
        <section aria-labelledby="roots">
            <h3 id="roots">What keeps it alive</h3>
            {asked ? (
                <RootPaths address={address} all={all} onAll={() => setAll(true)} />
            ) : (
                <>
                    <p>
                        DumpMiner finds the roots that reach this object: static fields, local variables of threads, GC handles. The first search on a dump
                        indexes every reference on the heap, which can take a while on a large dump; later searches are quick.
                    </p>
                    <Button className="react-aria-Button" onPress={() => setAsked(true)}>
                        Find what keeps it alive
                    </Button>
                </>
            )}
        </section>
    );
}

function RootPaths({ address, all, onAll }: { address: string; all: boolean; onAll: () => void }) {
    const session = useExplorer()?.session ?? null;
    const expert = useExpert();
    const query = ask.roots(address, all ? 0 : undefined);
    const answer = useAnswer(session, query);
    return (
        <Answered answer={answer} query={query} doing="Searching the roots that reach it">
            {(report) => (
                <>
                    <Incomplete status={report.status} reasonCode={report.reasonCode} />
                    <Liveness report={report} />
                    {report.roots !== null && report.roots.items.length > 0 && (
                        <ol className="plain root-paths">
                            {report.roots.items.map((path, i) => (
                                <RootChain key={`${path.signature}-${String(i)}`} path={path} />
                            ))}
                        </ol>
                    )}
                    {report.roots?.truncated === true && (
                        <Button className="react-aria-Button quiet" onPress={onAll}>
                            Show all {count(report.roots.total)} roots
                        </Button>
                    )}
                    {expert && <Sos commands={[`gcroot ${address}`]} />}
                </>
            )}
        </Answered>
    );
}

function Liveness({ report }: { report: RootPathReport }) {
    if (report.live === null || report.roots === null) {
        return null;
    }

    const unscanned = report.unscannedThreadStacks ?? 0;
    return (
        <>
            {report.live ? (
                <p>
                    {report.roots.total === 1 ? 'One root reaches it' : `${count(report.roots.total)} roots reach it`}. For each, the shortest chain of
                    references from the root to it:
                </p>
            ) : (
                <p>
                    Nothing keeps it alive: no root reaches it, so it is garbage.{' '}
                    {report.target?.generation === 'frozen'
                        ? 'It is in a frozen segment, which the garbage collector never frees.'
                        : 'The next garbage collection of its generation frees it, after running its finalizer if it has one.'}
                </p>
            )}
            {unscanned > 0 && (
                <p className="small banner">
                    The stacks of {plural(unscanned, 'thread')} could not be read: an object that only their local variables hold reads as not alive.
                </p>
            )}
        </>
    );
}

function RootChain({ path }: { path: RootPath }) {
    const expert = useExpert();
    const cuts = chainCuts(path);
    const left = path.length - path.steps.length;
    return (
        <li className="root-path">
            <p>
                <span className="small mute">{rootKind(path.root.kind)}</span> <span className="mono">{path.root.name}</span>
                <span className="small mute"> · {plural(path.length, 'object')} on the chain</span>
            </p>
            <ol className="path-steps">
                {path.steps.map((step, i) => {
                    const gloss = stepGloss(holderOf(path, i), step);
                    return (
                        <li key={`${step.address}-${String(i)}`}>
                            {step.field !== null && <span className="mute mono">.{step.field} → </span>}
                            <ObjectLink address={step.address}>{shortName(step.type)}</ObjectLink>
                            <span className="small mute mono"> {step.address}</span>
                            {gloss !== null && <span className="small mute">: {gloss}</span>}
                            {path.omittedAfter === i + 1 && left > 0 && <p className="small mute">… {plural(left, 'object')} left out …</p>}
                        </li>
                    );
                })}
            </ol>
            {expert && (
                <p className="small mute">
                    Path signature <code>{path.signature}</code>, the same for this path in another dump of the same code.
                </p>
            )}
            {cuts.length > 0 && (
                <details className="what-if" open>
                    <summary>What would a fix free?</summary>
                    <ul className="plain">
                        {cuts.map(({ cut, words }) => (
                            <li key={cut}>
                                <PlaceLink to={whatIfPlace([cut])}>What would be freed if {words}</PlaceLink>
                            </li>
                        ))}
                    </ul>
                </details>
            )}
        </li>
    );
}
