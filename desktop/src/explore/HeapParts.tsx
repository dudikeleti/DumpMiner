import { Button } from 'react-aria-components';
import { Breakable } from '../report/Breakable';
import { count, shortName } from '../report/format';
import { PAGE } from './explore-session';
import { PlaceLink } from './links';
import { objectPlace, tabStart, typePlace, type HeapPlace } from './places';

// Parts that the views of the heap share.

/** Where in the heap the view is, from the list of types down; `type` is the type of the object shown, once known. */
export function Crumbs({ place, type }: { place: HeapPlace; type: string | null }) {
    return (
        <nav aria-label="Where you are in the heap" className="crumbs small">
            <ol className="plain">
                <li>
                    <PlaceLink to={tabStart('heap')}>All types</PlaceLink>
                </li>
                {type !== null && (
                    <li aria-current={place.kind === 'objects' ? 'page' : undefined}>
                        {place.kind === 'objects' ? (
                            <span className="mono">
                                <Breakable text={shortName(type)} />
                            </span>
                        ) : (
                            <PlaceLink to={typePlace(type)}>{shortName(type)}</PlaceLink>
                        )}
                    </li>
                )}
                {place.kind === 'object' && (
                    <li aria-current="page">
                        <span className="mono">{place.address}</span>
                    </li>
                )}
                {place.kind === 'whatif' && <li aria-current="page">What a fix would free</li>}
                {place.kind === 'memory' && (
                    <li aria-current="page">
                        Memory at <span className="mono">{place.address}</span>
                    </li>
                )}
                {place.kind === 'compare' && (
                    <>
                        <li>
                            <PlaceLink to={objectPlace(place.left)}>
                                <span className="mono">{place.left}</span>
                            </PlaceLink>
                        </li>
                        <li aria-current="page">
                            compared with <span className="mono">{place.right}</span>
                        </li>
                    </>
                )}
            </ol>
        </nav>
    );
}

const GENERATION: Readonly<Record<string, string>> = {
    gen0: 'generation 0',
    gen1: 'generation 1',
    gen2: 'generation 2',
    large: 'large object heap',
    pinned: 'pinned object heap',
    frozen: 'frozen, never collected',
};

/** The part of the heap an object is in, in words. */
export const generationText = (generation: string | null): string => (generation === null ? 'not recorded' : (GENERATION[generation] ?? generation));

/** Pages through a long list, a page at a time, saying which part of it is shown. */
export function Pager({
    first,
    shown,
    total,
    noun,
    hasNext,
    onTurn,
}: {
    first: number;
    shown: number;
    total: number;
    noun: string;
    hasNext: boolean;
    onTurn: (first: number) => void;
}) {
    return (
        <div className="pager">
            <p className="small" role="status">
                {noun.charAt(0).toUpperCase() + noun.slice(1)} {count(first + 1)} to {count(first + shown)} of {count(total)}.
            </p>
            <Button className="react-aria-Button quiet" isDisabled={first === 0} onPress={() => onTurn(Math.max(0, first - PAGE))}>
                Previous {count(PAGE)}
            </Button>
            <Button className="react-aria-Button quiet" isDisabled={!hasNext} onPress={() => onTurn(first + PAGE)}>
                Next {count(Math.min(PAGE, total - first - shown))}
            </Button>
        </div>
    );
}
