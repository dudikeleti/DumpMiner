import { useState } from 'react';
import { Button, FieldError, Form, Input, Label, Text, TextField } from 'react-aria-components';
import { useExpert } from '../app/expert';
import type { WhatIfReport } from '../host/protocol';
import { bytes, count, plural, rootKind, rootName, type Names } from '../report/format';
import { useNames } from '../report/names';
import { Answered, Incomplete } from './Answered';
import { useAnswer, useExplorer } from './context';
import { ask } from './explore-session';
import { Crumbs, useSize } from './HeapParts';
import { PlaceLink, TypeLink } from './links';
import { whatIfPlace } from './places';

type WhatIfOwner = NonNullable<WhatIfReport['owners']>['items'][number];

/** How many of the owners left the view lists before the user asks for the rest. */
const OWNERS_SHOWN = 10;

/** Where the page offers cuts, for a cut that matched nothing: the engine's hint names the command line and MCP. */
export const CUT_HINT =
    'Take a cut from an object: under “What would a fix free?”, each chain that keeps it alive offers the cuts that match it. A field cut names a field that holds a reference.';

/** Checks a cut the user typed; null when it is one the engine takes. */
export function cutProblem(cut: string, cuts: readonly string[]): string | null {
    const text = cut.trim();
    if (!/^(root|field|owner):\S/.test(text)) {
        return 'Start with root:, field: or owner:, then the name, as in root:Shop.Cache.Entries.';
    }

    if (text.startsWith('owner:') && !/^owner:[0-9a-f]{16}$/i.test(text)) {
        return 'An owner is named by its signature of 16 hexadecimal digits, as in owner:9a705cb02b2248a7.';
    }

    return cuts.includes(text) ? 'This cut is already in the list.' : null;
}

/** What the garbage collector would free if some references were gone, and what would still keep the rest alive. */
export function WhatIfView({ cuts }: { cuts: readonly string[] }) {
    const explorer = useExplorer();
    const session = explorer?.session ?? null;
    const query = ask.whatif(cuts);
    const answer = useAnswer(cuts.length === 0 ? null : session, query);
    const matched = answer.status === 'done' ? answer.result.cuts : [];
    return (
        <section aria-labelledby="whatif">
            <Crumbs place={{ kind: 'whatif', cuts }} type={null} />
            <h2 id="whatif" tabIndex={-1}>
                What a fix would free
            </h2>
            <p>
                DumpMiner removes these references from the heap as the dump has it, then measures it again: what only they kept alive would be freed. A cut
                names references without addresses, so it applies to another dump of the same program too.
            </p>
            {cuts.length === 0 ? (
                <p className="mute">No cut yet. Open an object, find what keeps it alive, and pick what a fix would free; or add a cut below.</p>
            ) : (
                <ul className="plain cuts">
                    {cuts.map((cut) => {
                        const references = matched.find((m) => m.cut === cut)?.matchedReferences ?? null;
                        return (
                            <li key={cut}>
                                <code>{cut}</code>
                                {references !== null && <span className="small mute"> · {plural(references, 'reference')}</span>}{' '}
                                <Button
                                    className="react-aria-Button link"
                                    aria-label={`Remove ${cut}`}
                                    onPress={() => explorer?.go(whatIfPlace(cuts.filter((c) => c !== cut)))}
                                >
                                    Remove
                                </Button>
                            </li>
                        );
                    })}
                </ul>
            )}
            <AddCut cuts={cuts} />
            {cuts.length > 0 && (
                <Answered
                    answer={answer}
                    query={query}
                    doing="Measuring the heap without these references: this walks the heap twice"
                    hints={{ 'invalid-arguments': CUT_HINT }}
                >
                    {(report) => <Freed report={report} cuts={cuts} />}
                </Answered>
            )}
        </section>
    );
}

function AddCut({ cuts }: { cuts: readonly string[] }) {
    const explorer = useExplorer();
    const expert = useExpert();
    const [cut, setCut] = useState('');
    return (
        <Form
            className="add-cut"
            onSubmit={(event) => {
                event.preventDefault();
                if (cutProblem(cut, cuts) === null) {
                    explorer?.go(whatIfPlace([...cuts, cut.trim()]));
                    setCut('');
                }
            }}
        >
            <TextField className="field" value={cut} onChange={setCut} validate={(value) => (value === '' ? null : cutProblem(value, cuts))}>
                <Label>Add a cut</Label>
                <Text slot="description" className="small mute">
                    root: and a static field, thread-static field or GC handle, as Shop.Cache.Entries; field: and a type's field, as Shop.Tile._image, for that
                    field of every object of the type
                    {/* Only Expert view shows an owner's signature, under what would still keep the most alive once a cut is measured. */}
                    {expert ? "; owner: and an owner's signature, as what would still keep the most alive shows it after a measure." : '.'}
                </Text>
                <div className="row">
                    <Input />
                    <Button type="submit" className="react-aria-Button quiet">
                        Add
                    </Button>
                </div>
                <FieldError />
            </TextField>
        </Form>
    );
}

const ownerWords = (owner: WhatIfOwner, names: Names): string => {
    const last = owner.steps.at(-1);
    const name = rootName(owner.root);
    const root = name === null ? rootKind(owner.root.kind) : `${rootKind(owner.root.kind)} ${names.member(name)}`;
    return last === undefined ? root : `${root} → ${names.type(last.type)}`;
};

function Freed({ report, cuts }: { report: WhatIfReport; cuts: readonly string[] }) {
    const expert = useExpert();
    const names = useNames();
    const size = useSize();
    const [allOwners, setAllOwners] = useState(false);
    const { before, after, freed, owners } = report;
    const top = (owners?.items ?? []).filter((owner) => owner.parent === null);
    return (
        <>
            <Incomplete status={report.status} reasonCode={report.reasonCode} />
            {freed !== null && before !== null && after !== null && (
                <p className="figure-text">
                    {freed.bytes === 0 ? (
                        <>Nothing would be freed: everything these references reach is also kept alive another way.</>
                    ) : (
                        <>
                            <b>{bytes(freed.bytes)}</b> in {plural(freed.objects, 'object')} would be freed: the live heap would go from{' '}
                            {bytes(before.liveBytes)} to {bytes(after.liveBytes)}.
                        </>
                    )}
                </p>
            )}
            {freed !== null && freed.types.items.length > 0 && (
                <>
                    <h3>What would be freed</h3>
                    <div className="table-wrap">
                        <table className="changes explore-table freed">
                            <thead>
                                <tr>
                                    <th scope="col">Type</th>
                                    <th scope="col" className="num">
                                        Objects
                                    </th>
                                    <th scope="col" className="num">
                                        Size
                                    </th>
                                </tr>
                            </thead>
                            <tbody>
                                {freed.types.items.map((item) => (
                                    <tr key={item.type}>
                                        <th scope="row">
                                            <TypeLink type={item.type} />
                                        </th>
                                        <td className="num">{count(item.objects)}</td>
                                        <td className="num">{size(item.bytes)}</td>
                                    </tr>
                                ))}
                            </tbody>
                        </table>
                    </div>
                    {freed.types.truncated && (
                        <p className="small mute">
                            The {count(freed.types.items.length)} types with the most bytes freed, of {count(freed.types.total)}.
                        </p>
                    )}
                </>
            )}
            {top.length > 0 && (
                <>
                    <h3>What would still keep the most alive</h3>
                    <ul className="plain owners-after">
                        {(allOwners ? top : top.slice(0, OWNERS_SHOWN)).map((owner) => (
                            <li key={owner.signature}>
                                <span className="mono">{ownerWords(owner, names)}</span> keeps <b>{bytes(owner.retainedBytes)}</b> alive.{' '}
                                {expert && <span className="small mute mono">{owner.signature} </span>}
                                <PlaceLink to={whatIfPlace([...cuts, `owner:${owner.signature}`])}>Cut it too</PlaceLink>
                            </li>
                        ))}
                    </ul>
                    {!allOwners && top.length > OWNERS_SHOWN && (
                        <Button className="react-aria-Button quiet" onPress={() => setAllOwners(true)}>
                            Show all {count(top.length)}
                        </Button>
                    )}
                </>
            )}
            {expert && <p className="small mute">SOS has no command that measures a heap without some of its references.</p>}
        </>
    );
}
