import type { ReactNode } from 'react';
import type { AnalysisReport, MemberUsage } from '../host/protocol';
import { useExpert } from '../app/expert';
import { ilLabel } from '../explore/il';
import { PlaceLink } from '../explore/links';
import { codePlace, usagesPlace } from '../explore/places';
import { Breakable } from './Breakable';
import { count, plural, sourceFile } from './format';
import { MemberName, MethodName, TypeName } from './names';

type Evidence = Extract<AnalysisReport['evidence'][string], { kind: 'member-usage' }>;
type MemberSet = NonNullable<MemberUsage['sets']>['items'][number];
type MemberUse = NonNullable<MemberUsage['uses']>['items'][number];
type Location = Pick<MemberSet, 'method' | 'module' | 'metadataToken' | 'ilOffset' | 'source'>;

/** The code that sets and uses the member that an exception was thrown for, and the way to all of it when there is more. */
export function MemberUsageEvidence({ usage }: { usage: Evidence['usage'] }) {
    const more = [usage.sets, usage.creations, usage.uses].some((places) => places?.truncated === true);
    return (
        <>
            <UsagePlaces usage={usage} />
            {more && (
                <p>
                    <PlaceLink to={usagesPlace(`${usage.module}!${usage.metadataToken}`)}>List every place</PlaceLink>
                </p>
            )}
        </>
    );
}

/**
 * The code that sets a member, the code that makes an object and leaves it without a value, and the code that uses it
 * without a check, each place with the way to its C#, then what could not be searched.
 */
export function UsagePlaces({ usage }: { usage: MemberUsage }) {
    const missing = usage.missing === 'zero' ? '0' : 'null';
    const { sets, creations, uses, notFollowed, modulesNotRead } = usage;
    return (
        <>
            {modulesNotRead.length > 0 && (
                <p className="small banner">
                    Neither the dump nor this machine has the code of {modulesNotRead.join(', ')}, so it was not searched, and there can be more places than
                    these.
                </p>
            )}
            {sets !== null && (
                <Places does="sets it" places={sets} what="Stores">
                    {(set) => <Stored set={set} missing={missing} />}
                </Places>
            )}
            {creations !== null && creations.total > 0 && (
                <Places does={`creates an object and leaves it ${missing}`} places={creations} what="Creates">
                    {(creation) => (
                        <>
                            <TypeName type={creation.type} />
                            {creation.sometimes && ', on some ways through the method'}
                        </>
                    )}
                </Places>
            )}
            {uses === null ? (
                <p>
                    A <TypeName type={usage.type} /> is never null, so no code has to check it.
                </p>
            ) : (
                <Places does={`uses it without a check for ${missing} in the same method`} places={uses} what="Uses">
                    {(use) => <Used use={use} />}
                </Places>
            )}
            {notFollowed.length > 0 && (
                <p className="small">
                    Not searched for a use without a check, as {notFollowed.length === 1 ? 'it has' : 'they have'} no code to read or too many ways through it:{' '}
                    {notFollowed.map((method, i) => (
                        <span key={method} className="mono">
                            {i > 0 && ', '}
                            <MethodName name={method} />
                        </span>
                    ))}
                    .
                </p>
            )}
            <p className="small mute">
                This is the code of {usage.countModules === 1 ? 'the module' : `the ${count(usage.countModules)} modules`} that the dump or this machine has.
                Reflection, serializers and native code can set the {usage.kind === 'method' ? 'value' : 'field'} too, and a caller may have checked it.
            </p>
        </>
    );
}

function Places<T extends Location>({
    does,
    places,
    what,
    children,
}: {
    /** What the code does, in words that follow "Code that". */
    does: string;
    places: { readonly total: number; readonly items: readonly T[] };
    /** The heading of what each place stores, creates or uses. */
    what: string;
    children: (place: T) => ReactNode;
}) {
    const { total, items } = places;
    if (total === 0) {
        return <p>No code was found that {does}.</p>;
    }

    const caption = `Code that ${does}: ${items.length === total ? plural(total, 'place') : `${count(items.length)} of ${count(total)} places`}`;
    return items.length === 0 ? (
        <p>{caption}.</p>
    ) : (
        <div className="table-wrap">
            <table className="changes explore-table usage">
                <caption>{caption}</caption>
                <thead>
                    <tr>
                        <th scope="col">Method</th>
                        <th scope="col">{what}</th>
                    </tr>
                </thead>
                <tbody>
                    {items.map((place, i) => (
                        <tr key={`${place.module}!${place.metadataToken}+${String(place.ilOffset)}.${String(i)}`}>
                            <th scope="row">
                                <Where place={place} />
                            </th>
                            <td>{children(place)}</td>
                        </tr>
                    ))}
                </tbody>
            </table>
        </div>
    );
}

/** The method a place is in, which opens its C# with the place marked, and its source line, or its IL offset without one. */
function Where({ place }: { place: Location }) {
    const expert = useExpert();
    const { source } = place;
    return (
        <>
            <PlaceLink to={codePlace(`${place.module}!${place.metadataToken}`, place.ilOffset)} mono>
                <MethodName name={place.method} />
            </PlaceLink>{' '}
            <span className="small mute mono">
                {source !== null && <Breakable text={`${sourceFile(source.file, expert)}:${String(source.line)}`} />}
                {source === null && <Breakable text={place.module} />}
                {expert && ` · ${ilLabel(place.ilOffset)}`}
            </span>
        </>
    );
}

/** An expression of the program's code, much as its source writes it. */
function Code({ text }: { text: string }) {
    return (
        <code>
            <Breakable text={text} />
        </code>
    );
}

function Stored({ set, missing }: { set: MemberSet; missing: string }) {
    if (set.clears) {
        return <strong className="mono">{missing}</strong>;
    }

    switch (set.expression) {
        case null:
            return 'whatever a method stores that it passes the field’s address to';
        case '…':
            return 'a computed value';
        default:
            return (
                <>
                    <Code text={set.expression} />
                    {set.parameter !== null && set.parameter === set.expression && ', its parameter'}
                </>
            );
    }
}

function Used({ use }: { use: MemberUse }) {
    return (
        <>
            <Code text={use.expression} />
            <Need use={use} />
        </>
    );
}

/** What the code needs the value for, in words that follow the expression that holds it. */
function Need({ use }: { use: MemberUse }): ReactNode {
    const target = use.target !== null && (
        <span className="mono">
            <MemberName name={use.target} />
        </span>
    );
    switch (use.kind) {
        case 'dereferenced':
            return target === false ? ', which has to be there' : <>, for {target}</>;
        case 'divided':
            return ', to divide by it';
        case 'unwrapped':
            return ', for its value';
        case 'passed':
            return target === false ? ', which it passes on' : <>, which it passes to {target}</>;
        default:
            return ', in a way this version of DumpMiner does not name';
    }
}
