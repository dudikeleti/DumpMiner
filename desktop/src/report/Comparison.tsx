import type { ReactNode } from 'react';
import type { AnalysisReport } from '../host/protocol';
import { HeldValue } from '../explore/HeldValue';
import { ObjectLink, PlaceLink } from '../explore/links';
import { queryPlace, type Place } from '../explore/places';
import { Breakable } from './Breakable';
import { count, plural } from './format';
import { TypeName } from './names';

type Compared = Extract<AnalysisReport['evidence'][string], { kind: 'value-comparison' }>;
type Trait = Compared['traits'][number];

/** Why nothing that the objects share was looked for, where the numbers do not say it. */
const WITHOUT: Readonly<Record<string, string>> = {
    'too-few-objects': 'There are too few objects to tell what sets these apart from chance.',
    'set-since': 'The one that the code used has a value in the dump, so the program set one after the exception was thrown.',
};

/**
 * How the object whose field was null or zero compares with the others of its type: what those without the value share and
 * the others do not, in numbers, and a way to all of them. For an element, only its array or list is there to open.
 */
export function Comparison({ evidence }: { evidence: Compared }) {
    const { traits, used, countMissing, countNotRead } = evidence;
    const missing = evidence.missing === 'zero' ? '0' : 'null';
    const others = evidence.count - countMissing - countNotRead;
    const elements = evidence.compared === 'elements';
    const reason = evidence.noTraits === null ? 'Nothing in their other fields sets them apart from the others.' : WITHOUT[evidence.noTraits];
    const ofUsed = traits.some((trait) => trait.used !== null);
    const list = listOf(evidence);
    return (
        <>
            {used.length > 0 && (
                <p>
                    {elements ? 'The elements are those of ' : 'The code used '}
                    {used.map((object, i) => (
                        <span key={object.address}>
                            {i > 0 && ', '}
                            <ObjectLink address={object.address}>
                                <TypeName type={object.type} />
                            </ObjectLink>{' '}
                            <span className="small mute mono">{object.address}</span>
                        </span>
                    ))}
                    .
                </p>
            )}
            {evidence.compared === 'derived-types' && (
                <p>
                    The dump does not show which object the code used, so these are all the live objects that have the field, those of the types that derive
                    from <TypeName type={evidence.type} /> too.
                </p>
            )}
            {countNotRead > 0 && <p className="small banner">The dump lacks the field of {plural(countNotRead, 'object')}.</p>}
            {traits.length > 0 ? (
                <>
                    <div className="table-wrap">
                        <table className="changes explore-table">
                            <thead>
                                <tr>
                                    <th scope="col">What they share</th>
                                    <th scope="col" className="num">
                                        Of the {count(countMissing)} with {missing}
                                    </th>
                                    <th scope="col" className="num">
                                        Of the {count(others)} others
                                    </th>
                                    {ofUsed && <th scope="col">{used.length > 1 ? 'All that the code used' : 'The one that the code used'}</th>}
                                </tr>
                            </thead>
                            <tbody>
                                {traits.map((trait) => (
                                    <tr key={trait.field}>
                                        <th scope="row">
                                            <span className="mono">
                                                <Breakable text={trait.field} />
                                            </span>{' '}
                                            is <Shared trait={trait} />
                                        </th>
                                        <td className="num">{count(trait.count)}</td>
                                        <td className="num">{count(trait.countOfOthers)}</td>
                                        {ofUsed && <td>{trait.used === true ? 'yes' : 'no'}</td>}
                                    </tr>
                                ))}
                            </tbody>
                        </table>
                    </div>
                    <p className="small mute">Chance alone rarely gives this, but it does not say that one caused the other.</p>
                </>
            ) : (
                reason !== undefined && <p>{reason}</p>
            )}
            {list !== null && (
                <p>
                    <PlaceLink to={list}>{countMissing === 1 ? 'Open the list of the one without it' : `List the ${count(countMissing)} without it`}</PlaceLink>
                </p>
            )}
        </>
    );
}

function Shared({ trait }: { trait: Trait }): ReactNode {
    switch (trait.kind) {
        case 'null':
        case 'empty':
        case 'negative':
            return trait.kind;
        case 'type':
            return trait.value === null ? (
                'of one type'
            ) : (
                <>
                    an object of <HeldValue value={trait.value} />
                </>
            );
        case 'value':
            return trait.value === null ? 'the same' : <HeldValue value={trait.value} />;
        default:
            return 'alike, in a way this version of DumpMiner does not name';
    }
}

/** The heap query that lists the live objects without the value, as the page's own query by a field's value asks it. */
function listOf({ query, countMissing }: Compared): Place | null {
    const condition = query?.where?.[0];
    const type = query?.from?.type;
    if (condition === undefined || type === undefined || type === null || countMissing === 0) {
        return null;
    }

    const set = [`type=${type}`, `field=${condition.field}`, `value=${String(condition.value)}`];
    return queryPlace('objects-by-field', query?.from?.derived === true ? set : [...set, 'derived=false'], true);
}
