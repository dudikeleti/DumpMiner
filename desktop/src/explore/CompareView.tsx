import { useState } from 'react';
import { Button, FieldError, Form, Input, Label, SearchField, TextField } from 'react-aria-components';
import { useExpert } from '../app/expert';
import type { ObjectComparison } from '../host/protocol';
import { count, plural } from '../report/format';
import { TypeName } from '../report/names';
import { Answered, Incomplete } from './Answered';
import { useAnswer, useExplorer, useKept } from './context';
import { ask } from './explore-session';
import { Crumbs, generationText, useObjectSize } from './HeapParts';
import { ObjectLink, PlaceLink, TypeLink } from './links';
import { Value } from './ObjectView';
import { comparePlace, isAddress } from './places';

type Compared = NonNullable<ObjectComparison['compared']>;
type Side = NonNullable<ObjectComparison['left']>;
type FieldPair = NonNullable<ObjectComparison['fields']>[number];
type ElementPair = NonNullable<ObjectComparison['elements']>['items'][number];

/** How many objects of each list the picker offers before it asks the user to find one by its address. */
const OFFERED = 20;

/**
 * Asks for a second object to compare one with, from lists rather than typed: the objects the user opened, the other
 * objects of its type, largest first, and for a locked object the other locked objects of its type, once the Threads
 * view has read the locks. An address from elsewhere can still be pasted.
 */
export function CompareWith({ address, type }: { address: string; type: string | null }) {
    const explorer = useExplorer();
    const [other, setOther] = useState('');
    const [listed, setListed] = useState(false);
    if (explorer === null) {
        return null;
    }

    const session = explorer.session;
    const locks = session?.answer(ask.locks());
    const locked = locks?.status === 'done' ? locks.result.locks.items : [];
    const others = locked.some((l) => l.lockObject.address === address)
        ? locked.filter((l) => l.lockObject.address !== address && l.lockObject.type === type)
        : [];
    const opened = (session?.openedObjects() ?? []).filter((o) => o.address !== address);
    const sameType = opened.filter((o) => o.type === type);
    const otherTypes = opened.filter((o) => o.type !== type);
    const typeListed = type !== null && (listed || session?.answer(ask.objects(type, 0))?.status === 'done');

    return (
        <section aria-labelledby="compare-with">
            <h3 id="compare-with">Compare it with another object</h3>
            <p>Pick the other object, such as another of its type, to see which fields, elements or characters set them apart.</p>
            {others.length > 0 && (
                <ul className="plain">
                    {others.map((lock) => (
                        <li key={lock.lockObject.address}>
                            <PlaceLink to={comparePlace(address, lock.lockObject.address)}>Compare it with {lock.lockObject.address}</PlaceLink>, the other
                            locked <TypeName type={lock.lockObject.type} />
                            {lock.owner !== null && <>, whose lock thread {lock.owner.managedThreadId} holds</>}
                        </li>
                    ))}
                </ul>
            )}
            {sameType.length + otherTypes.length > 0 && (
                <>
                    <h4>Objects you opened</h4>
                    <ul className="plain">
                        {[...sameType, ...otherTypes].slice(0, OFFERED).map((o) => (
                            <li key={o.address}>
                                <PlaceLink to={comparePlace(address, o.address)} mono>
                                    {o.address}
                                </PlaceLink>{' '}
                                <span className="small mute mono">
                                    <TypeName type={o.type} />
                                </span>
                            </li>
                        ))}
                    </ul>
                </>
            )}
            {type !== null &&
                (typeListed ? (
                    <SameType address={address} type={type} />
                ) : (
                    <p>
                        <Button className="react-aria-Button quiet" onPress={() => setListed(true)}>
                            List the other objects of its type
                        </Button>{' '}
                        <span className="small mute">This walks the heap once, which takes a while on a large dump.</span>
                    </p>
                ))}
            <Form
                className="path"
                onSubmit={(event) => {
                    event.preventDefault();
                    explorer.go(comparePlace(address, other.trim()));
                }}
            >
                <TextField
                    name="other"
                    value={other}
                    onChange={setOther}
                    isRequired
                    validate={(value) =>
                        value.trim() === '' || isAddress(value.trim()) ? null : 'Paste an address: 0x and hexadecimal digits, such as 0x7f3a2c01d2e8.'
                    }
                >
                    <Label>Or paste the address of an object from elsewhere</Label>
                    <div className="row">
                        <Input spellCheck={false} autoComplete="off" />
                        <Button className="react-aria-Button quiet" type="submit">
                            Compare
                        </Button>
                    </div>
                    <FieldError />
                </TextField>
            </Form>
        </section>
    );
}

/** The other objects of a type, largest first, to compare one with: those whose address has the text typed. */
function SameType({ address, type }: { address: string; type: string }) {
    const session = useExplorer()?.session ?? null;
    const query = ask.objects(type, 0);
    const answer = useAnswer(session, query);
    const [filter, setFilter] = useKept(`compare.${type}.filter`, '');
    const size = useObjectSize();
    return (
        <>
            <h4>
                Other objects of type{' '}
                <span className="mono">
                    <TypeName type={type} />
                </span>
            </h4>
            <Answered answer={answer} query={query} doing="Listing the objects of its type">
                {(report) => {
                    const all = (report.objects?.items ?? []).filter((o) => o.address !== address);
                    const wanted = filter.trim().toLowerCase();
                    const matching = wanted === '' ? all : all.filter((o) => o.address.includes(wanted));
                    const total = report.objects?.total ?? 0;
                    return all.length === 0 ? (
                        <p className="small mute">It is the only live object of its type.</p>
                    ) : (
                        <>
                            <SearchField className="filter" value={filter} onChange={setFilter}>
                                <Label>Find one by its address</Label>
                                <Input spellCheck={false} />
                            </SearchField>
                            <ul className="plain">
                                {matching.slice(0, OFFERED).map((o) => (
                                    <li key={o.address}>
                                        <PlaceLink to={comparePlace(address, o.address)} mono>
                                            {o.address}
                                        </PlaceLink>{' '}
                                        <span className="small mute">
                                            {size(o.size)}, {generationText(o.generation)}
                                        </span>
                                    </li>
                                ))}
                            </ul>
                            <p className="small mute">
                                {matching.length === 0
                                    ? 'None of the listed objects has that address.'
                                    : `${plural(Math.min(matching.length, OFFERED), 'object')} shown of the ${plural(total - 1, 'other live object')} of its type, largest first.`}
                                {total > all.length + 1 && ' The list holds the largest ones; paste the address of another below.'}
                            </p>
                        </>
                    );
                }}
            </Answered>
        </>
    );
}

/** What a difference counts, by what was compared. */
const UNIT: Readonly<Record<Compared, string>> = { fields: 'field', elements: 'element', text: 'character', none: 'part' };

/** Two objects side by side: their types and sizes, whether they are equal, and the fields, elements or text that differ. */
export function CompareView({ left, right, elementOffset }: { left: string; right: string; elementOffset: number }) {
    const session = useExplorer()?.session ?? null;
    const query = ask.compare(left, right, elementOffset);
    const answer = useAnswer(session, query);
    return (
        <section aria-labelledby="compare">
            <Crumbs place={{ kind: 'compare', left, right, elementOffset }} type={null} />
            <h2 id="compare" tabIndex={-1}>
                Two objects compared
            </h2>
            <Answered answer={answer} query={query} doing="Comparing the two objects">
                {(report) => <Comparison report={report} elementOffset={elementOffset} />}
            </Answered>
        </section>
    );
}

function Comparison({ report, elementOffset }: { report: ObjectComparison; elementOffset: number }) {
    const { left, right } = report;
    return (
        <>
            <Incomplete status={report.status} reasonCode={report.reasonCode} />
            {left !== null && right !== null && (
                <>
                    <Sides left={left} right={right} />
                    <Verdict report={report} left={left} right={right} />
                    {report.fields !== null && <Fields fields={report.fields} />}
                    {report.elements !== null && (
                        <Elements elements={report.elements} left={left.address} right={right.address} elementOffset={elementOffset} />
                    )}
                    {report.text !== null && <Text text={report.text} />}
                </>
            )}
        </>
    );
}

function Sides({ left, right }: { left: Side; right: Side }) {
    const size = useObjectSize();
    return (
        <div className="table-wrap">
            <table className="changes explore-table sides">
                <thead>
                    <tr>
                        <td />
                        <th scope="col">First</th>
                        <th scope="col">Second</th>
                    </tr>
                </thead>
                <tbody>
                    <tr>
                        <th scope="row">Object</th>
                        <td>
                            <ObjectLink address={left.address} />
                        </td>
                        <td>
                            <ObjectLink address={right.address} />
                        </td>
                    </tr>
                    <tr>
                        <th scope="row">Type</th>
                        <td>
                            <TypeLink type={left.type} />
                        </td>
                        <td>
                            <TypeLink type={right.type} />
                        </td>
                    </tr>
                    <tr>
                        <th scope="row">Own size</th>
                        <td>{size(left.size)}</td>
                        <td>{size(right.size)}</td>
                    </tr>
                    <tr>
                        <th scope="row">Where</th>
                        <td>{generationText(left.generation)}</td>
                        <td>{generationText(right.generation)}</td>
                    </tr>
                </tbody>
            </table>
        </div>
    );
}

function Verdict({ report, left, right }: { report: ObjectComparison; left: Side; right: Side }) {
    const compared = report.compared ?? 'none';
    const unit = UNIT[compared];
    const differences = report.differences ?? 0;
    const notCompared = report.notCompared ?? 0;
    if (compared === 'none') {
        return (
            <p>
                These objects do not compare: a{' '}
                <span className="mono">
                    <TypeName type={left.type} />
                </span>{' '}
                and a{' '}
                <span className="mono">
                    <TypeName type={right.type} />
                </span>{' '}
                hold different kinds of things.
            </p>
        );
    }

    const what = compared === 'fields' ? 'every field' : compared === 'elements' ? 'every element' : 'every character';
    return (
        <>
            {report.sameType === false && <p>They are of different types, so their fields are matched by name.</p>}
            <p className="verdict-line">
                {left.address === right.address
                    ? 'It is the same object.'
                    : report.equal === true
                      ? `They are equal: ${what} holds the same bytes.`
                      : differences === 0
                        ? `No ${unit} differs among those compared.`
                        : `${plural(differences, unit)} ${differences === 1 ? 'differs' : 'differ'}.`}
            </p>
            {notCompared > 0 && (
                <p className="small banner">
                    {plural(notCompared, unit)} could not be compared: the dump lacks their memory, or a field is a struct whose fields are not listed.
                </p>
            )}
        </>
    );
}

/** Whether two fields or elements hold the same bytes, in words, since the row's color alone does not say it. */
/** Whether a pair is the same, in words; two references that differ point at two objects, whose contents may still match. */
const sameness = ({ equal, left, right }: FieldPair | ElementPair): string =>
    equal === null ? 'not compared' : equal ? 'same' : refersToTwo({ left, right }) ? 'no: two objects' : 'differs';

/** Whether both sides of a pair refer to an object, so that a difference means two objects, not their contents. */
const refersToTwo = ({ left, right }: Pick<FieldPair | ElementPair, 'left' | 'right'>): boolean =>
    left?.kind === 'reference' && right?.kind === 'reference' && left.address !== null && right.address !== null;

/** In Expert, a field's name as metadata stores it, as dumpobj prints it, such as <Name>k__BackingField; null when it is the name shown. */
function storedName({ left, right }: FieldPair): string | null {
    const stored = (left ?? right)?.storedName;
    return typeof stored === 'string' ? stored : null;
}

function Fields({ fields }: { fields: readonly FieldPair[] }) {
    const expert = useExpert();
    const stored = (pair: FieldPair) => (expert ? storedName(pair) : null);
    const differing = fields.filter((f) => f.equal !== true);
    const [all, setAll] = useKept('compare.allFields', false);
    const shown = all || differing.length === 0 ? fields : differing;
    return (
        <section aria-labelledby="compare-fields">
            <h3 id="compare-fields">Fields</h3>
            {differing.length > 0 && differing.length < fields.length && (
                <p className="small mute">
                    {all ? `Every field, ${count(fields.length)} in all.` : `The ${plural(differing.length, 'field')} that differ, of ${count(fields.length)}.`}{' '}
                    <Button className="react-aria-Button link" onPress={() => setAll(!all)}>
                        {all ? 'Show only those that differ' : 'Show every field'}
                    </Button>
                </p>
            )}
            <div className="table-wrap">
                <table className="changes explore-table compare-fields">
                    <thead>
                        <tr>
                            <th scope="col">Field</th>
                            <th scope="col">First</th>
                            <th scope="col">Second</th>
                            <th scope="col">Same?</th>
                        </tr>
                    </thead>
                    <tbody>
                        {shown.map((pair, i) => (
                            <tr key={`${pair.declaringType ?? ''}.${pair.name}.${String(i)}`} className={pair.equal === false ? 'differs' : undefined}>
                                <th scope="row" className="mono">
                                    {stored(pair) ?? pair.name}
                                    {stored(pair) !== null && <span className="small mute"> (shown as {pair.name})</span>}
                                    {pair.declaringType !== null && (
                                        <span className="small mute">
                                            {' '}
                                            of <TypeName type={pair.declaringType} />
                                        </span>
                                    )}
                                </th>
                                <td>{pair.left === null ? <span className="mute">no such field</span> : <Value item={pair.left} quote />}</td>
                                <td>{pair.right === null ? <span className="mute">no such field</span> : <Value item={pair.right} quote />}</td>
                                <td>{sameness(pair)}</td>
                            </tr>
                        ))}
                    </tbody>
                </table>
            </div>
            {!all && differing.length > 0 && differing.length < fields.length && (
                <p className="small">
                    Same in both:{' '}
                    {fields
                        .filter((f) => f.equal === true)
                        .map((f) => stored(f) ?? f.name)
                        .join(', ')}
                    .
                </p>
            )}
            {shown.some((f) => f.equal === false && refersToTwo(f)) && (
                <p className="small mute">
                    A reference field differs when the two refer to two objects, even if those objects hold the same; press each to open it, or compare them.
                </p>
            )}
        </section>
    );
}

function Elements({
    elements,
    left,
    right,
    elementOffset,
}: {
    elements: NonNullable<ObjectComparison['elements']>;
    left: string;
    right: string;
    elementOffset: number;
}) {
    const explorer = useExplorer();
    const turn = (offset: number) => explorer?.replace({ tab: 'heap', heap: { kind: 'compare', left, right, elementOffset: offset } });
    return (
        <section aria-labelledby="compare-elements">
            <h3 id="compare-elements">Elements</h3>
            <p>
                The first array has {plural(elements.leftLength, 'element')}, the second {plural(elements.rightLength, 'element')}.
                {elementOffset > 0 && ` The elements that differ from index ${count(elementOffset)} on:`}
            </p>
            {elements.items.length > 0 && (
                <div className="table-wrap">
                    <table className="changes explore-table compare-elements">
                        <thead>
                            <tr>
                                <th scope="col" className="num">
                                    Index
                                </th>
                                <th scope="col">First</th>
                                <th scope="col">Second</th>
                                <th scope="col">Same?</th>
                            </tr>
                        </thead>
                        <tbody>
                            {elements.items.map((pair: ElementPair) => (
                                <tr key={pair.index} className={pair.equal === false ? 'differs' : undefined}>
                                    <th scope="row" className="num">
                                        {count(pair.index)}
                                    </th>
                                    <td>{pair.left === null ? <span className="mute">no such element</span> : <Value item={pair.left} />}</td>
                                    <td>{pair.right === null ? <span className="mute">no such element</span> : <Value item={pair.right} />}</td>
                                    <td>{sameness(pair)}</td>
                                </tr>
                            ))}
                        </tbody>
                    </table>
                </div>
            )}
            <div className="pager">
                {elements.items.length > 0 && (elements.skip > 0 || elements.truncated) && (
                    <p className="small" role="status">
                        Elements that differ {count(elements.skip + 1)} to {count(elements.skip + elements.items.length)} of {count(elements.total)}.
                    </p>
                )}
                {elementOffset > 0 && (
                    <Button className="react-aria-Button quiet" onPress={() => turn(0)}>
                        From the first element
                    </Button>
                )}
                {elements.nextElement !== null && (
                    <Button className="react-aria-Button quiet" onPress={() => turn(elements.nextElement ?? 0)}>
                        Next elements that differ
                    </Button>
                )}
            </div>
        </section>
    );
}

function Text({ text }: { text: NonNullable<ObjectComparison['text']> }) {
    return (
        <section aria-labelledby="compare-text">
            <h3 id="compare-text">Text</h3>
            <p>
                The first string has {plural(text.leftLength, 'character')}, the second {plural(text.rightLength, 'character')}.{' '}
                {text.firstDifference === null ? 'No character differs.' : `They first differ at character ${count(text.firstDifference)}, counted from 0.`}
            </p>
        </section>
    );
}
