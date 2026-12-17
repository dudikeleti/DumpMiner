import { Button, Label, ListBox, ListBoxItem, Popover, Select, SelectValue } from 'react-aria-components';
import { useExpert } from '../app/expert';
import type { Generation, HeapTally, Liveness } from '../host/protocol';
import { Sos, THREAD_STATIC_LIVE } from '../report/Evidence';
import { bytes, count, hex } from '../report/format';
import { TypeName } from '../report/names';
import { PAGE, type HeapFilter } from './explore-session';
import { Segmented } from './graphs/ViewSwitch';
import { PlaceLink } from './links';
import { objectPlace, PART_WORDS, tabStart, typePlace, type HeapPlace } from './places';

// Parts that the views of the heap share.

/**
 * Where in the heap the view is, from the list of types down; `type` is the type of the object shown, once known. A
 * view whose heading names it, such as the memory at an address, adds no crumb that would say it again.
 */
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
                                <TypeName type={type} />
                            </span>
                        ) : (
                            <PlaceLink to={typePlace(type)}>
                                <TypeName type={type} />
                            </PlaceLink>
                        )}
                    </li>
                )}
                {place.kind === 'object' && (
                    <li aria-current="page">
                        <span className="mono">{place.address}</span>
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

/** The choices of which objects a list counts, as the joined buttons name them. */
export const LIVENESS: readonly (readonly [Liveness, string])[] = [
    ['live', 'Live'],
    ['dead', 'Dead'],
    ['all', 'All'],
];

/** What each choice of liveness counts, in words. */
export const LIVENESS_WORDS: Readonly<Record<Liveness, string>> = {
    live: 'Live objects: a static or thread-static field, a GC handle, a thread’s stack or the finalization queue keeps each one alive.',
    dead: 'Dead objects: nothing keeps them alive any more, and the next collection of their generation frees them.',
    all: 'Every object on the heap, live and dead.',
};

const WHOLE = 'whole';

const PARTS: readonly (readonly [Generation | typeof WHOLE, string])[] = [
    [WHOLE, 'The whole heap'],
    ['gen0', 'Generation 0'],
    ['gen1', 'Generation 1'],
    ['gen2', 'Generation 2'],
    ['large', 'Large object heap'],
    ['pinned', 'Pinned object heap'],
    ['frozen', 'Frozen object heap'],
];

/** Which objects a list of the heap counts: the live ones, the dead ones or all, of the whole heap or one part of it. */
export function HeapFilterFields({ filter, onChange, noun }: { filter: HeapFilter; onChange: (filter: HeapFilter) => void; noun: string }) {
    return (
        <div className="heap-filter">
            <Segmented label={`Which ${noun} to count`} value={filter.liveness} options={LIVENESS} onChange={(liveness) => onChange({ ...filter, liveness })} />
            <Select
                className="field part-select"
                value={filter.generation ?? WHOLE}
                onChange={(key) => onChange({ ...filter, generation: key === WHOLE || key === null ? null : (key as Generation) })}
            >
                <Label>Part of the heap</Label>
                <Button className="react-aria-Button select-button">
                    <SelectValue />
                    <span aria-hidden="true">▾</span>
                </Button>
                <Popover className="select-popover">
                    <ListBox>
                        {PARTS.map(([key, text]) => (
                            <ListBoxItem key={key} id={key} className="react-aria-ListBoxItem model-item part-item">
                                {text}
                            </ListBoxItem>
                        ))}
                    </ListBox>
                </Popover>
            </Select>
        </div>
    );
}

/** SOS's names of the parts of the heap, as dumpheap -gen and dumpgen take them. */
const SOS_PART: Readonly<Record<Generation, string>> = { gen0: 'gen0', gen1: 'gen1', gen2: 'gen2', large: 'loh', pinned: 'poh', frozen: 'foh' };

const SOS_LIVENESS: Readonly<Record<Liveness, string>> = { live: ' -live', dead: ' -dead', all: '' };

/** The options of SOS's dumpheap that count the objects a filter counts. */
export const sosFilter = ({ liveness, generation }: HeapFilter): string =>
    `${SOS_LIVENESS[liveness]}${generation === null ? '' : ` -gen ${SOS_PART[generation]}`}`;

/** The SOS commands that count by method table the objects a filter counts. */
export const sosStatistics = (filter: HeapFilter): string[] => [
    `dumpheap -stat${sosFilter(filter)}`,
    ...(filter.liveness === 'all' && filter.generation !== null ? [`dumpgen ${SOS_PART[filter.generation]}`] : []),
];

/**
 * In Expert view, the SOS commands that list what a heap list shows, and for a list of live or dead objects why SOS can
 * count them differently. Nothing when the list's `report` was not read because the dump does not hold the heap, as a
 * minidump does not: dumpheap prints nothing there.
 */
export function SosHeap({
    commands,
    liveness = 'all',
    report = null,
}: {
    commands: readonly string[];
    liveness?: Liveness;
    report?: { readonly status: string; readonly reasonCode: string | null } | null;
}) {
    const expert = useExpert();
    if (!expert || (report?.status === 'failed' && report.reasonCode === 'heap-not-in-dump')) {
        return null;
    }

    return (
        <>
            <Sos commands={commands} />
            {liveness !== 'all' && <p className="small mute">{THREAD_STATIC_LIVE} Live and dead together are the same.</p>}
        </>
    );
}

/** Bytes as the views of the heap show them: rounded, or exact as SOS prints them in Expert view. */
export function useSize(): (value: number) => string {
    const expert = useExpert();
    return expert ? count : bytes;
}

/** Bytes in a sentence: rounded, or in Expert view exact with their unit, 9,368,570 bytes, as SOS's numbers can be checked against. */
export function useBytes(): (value: number) => string {
    const expert = useExpert();
    return expert ? (value) => `${count(value)} bytes` : bytes;
}

/** An object's size in words: rounded, or in Expert view exact with its hex, as dumpobj prints it: 262,168 bytes (0x40018). */
export function useObjectSize(): (value: number) => string {
    const expert = useExpert();
    return expert ? (value) => `${count(value)} bytes (${hex(value)})` : bytes;
}

/** The objects of the heap, or of one part of it, live and dead, and the free space between them, as SOS's statistics total them. */
export function HeapTallyTable({ tally, generation }: { tally: HeapTally; generation: Generation | null }) {
    const size = useSize();
    const rows: readonly (readonly [string, number, number])[] = [
        ['Live objects', tally.live.count, tally.live.bytes],
        ['Dead objects, not yet freed', tally.dead.count, tally.dead.bytes],
        ['Free space between objects', tally.free.count, tally.free.bytes],
    ];
    return (
        <div className="table-wrap">
            <table className="changes explore-table heap-tally">
                <caption className="small mute">
                    {generation === null ? 'The whole heap' : `In ${PART_WORDS[generation]}`}, as a walk of its {count(tally.segments)}{' '}
                    {tally.segments === 1 ? 'segment or region' : 'segments or regions'} finds it
                </caption>
                <thead>
                    <tr>
                        <th scope="col">What</th>
                        <th scope="col" className="num">
                            Objects
                        </th>
                        <th scope="col" className="num">
                            Bytes
                        </th>
                    </tr>
                </thead>
                <tbody>
                    {rows.map(([what, objects, total]) => (
                        <tr key={what}>
                            <th scope="row">{what}</th>
                            <td className="num">{count(objects)}</td>
                            <td className="num">{size(total)}</td>
                        </tr>
                    ))}
                    <tr>
                        <th scope="row">In all</th>
                        <td className="num">{count(tally.live.count + tally.dead.count + tally.free.count)}</td>
                        <td className="num">{size(tally.live.bytes + tally.dead.bytes + tally.free.bytes)}</td>
                    </tr>
                </tbody>
            </table>
        </div>
    );
}
