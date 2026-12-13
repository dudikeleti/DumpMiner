import { useLayoutEffect, useRef, useState } from 'react';
import type { RetainedReport } from '../../host/protocol';
import { bytes, count, plural, rootKind, share, shortName } from '../../report/format';
import { PlaceLink } from '../links';
import { typePlace } from '../places';
import { HEADER, ownerTiles, type Tile } from './treemap';
import './graphs.css';

/** Width of a character of a tile's label, a little more than the font's average, so that a label said to fit does. */
const CHAR = 7.6;
const PAD = 6;
const LINE = 24;
const fits = (text: string, width: number): boolean => text.length * CHAR + 2 * PAD <= width;
const percent = (part: number, whole: number): string => `${String((part / whole) * 100)}%`;
/** How many owners too small for their names the line under the drawing names; the list view has them all. */
const UNNAMED_SHOWN = 6;

/** What keeps the heap's objects alive as a treemap: each owner a rectangle as large as the bytes it keeps alive. */
export function OwnerTreemap({ report }: { report: RetainedReport }) {
    const box = useRef<HTMLDivElement>(null);
    const [width, setWidth] = useState(960);
    useLayoutEffect(() => {
        const element = box.current;
        if (element === null) {
            return;
        }

        const observer = new ResizeObserver(() => setWidth(element.clientWidth));
        observer.observe(element);
        setWidth(element.clientWidth);
        return () => observer.disconnect();
    }, []);
    const height = Math.round(Math.min(440, Math.max(260, width * 0.45)));
    const tiles = ownerTiles(report, width, height);
    return (
        <figure className="graph treemap-figure" data-graph="owners">
            <figcaption className="small">
                Each rectangle is an owner, as large as the bytes it keeps alive, with how many objects of its type it holds, and holds the owners it keeps
                alive. A name lists the objects of its type.
            </figcaption>
            <div ref={box} className="treemap" style={{ blockSize: `${String(height)}px` }}>
                {tiles.map((tile) => (
                    <TileBox key={tile.key} tile={tile} report={report} width={width} />
                ))}
            </div>
            <Unnamed tiles={tiles} report={report} />
        </figure>
    );
}

/** What a tile says inside it: its name, when there is room, and its size, when there is room for that too. */
function tileText(tile: Tile, report: RetainedReport) {
    const live = report.heap?.liveBytes ?? 0;
    const objects = tile.owner === null ? '' : ` · ${plural(tile.owner.objectCount, 'object')}`;
    const measured = `${bytes(tile.bytes)}, ${share(tile.bytes, live)}`;
    const size = `${measured}${objects}`;
    const title = `${measured} of the live heap${objects}`;
    const last = tile.owner?.steps.at(-1);
    const typeName = last === undefined ? (tile.key === 'shared' ? 'Several roots together' : 'Smaller owners') : shortName(last.type);
    // An owner at the top names the root that keeps it, such as a static field: with its type when there is room, else
    // the type alone, else the root alone.
    const root = tile.depth === 0 && tile.owner?.root.name != null ? shortName(tile.owner.root.name) : null;
    const { w, h } = tile.rect;
    const label =
        (root === null ? [] : [{ root: `${root}: `, type: true }])
            .concat([{ root: '', type: true }], root === null ? [] : [{ root, type: false }])
            .find((l) => fits(`${l.root}${l.type ? typeName : ''}`, w)) ?? null;
    const name = label === null ? typeName : `${label.root}${label.type ? typeName : ''}`;
    // A tile with tiles inside it but no strip for its name has nowhere to show it.
    const showName = label !== null && (tile.header || !tile.holds) && h >= (tile.header ? HEADER : LINE + 2);
    const showSize = showName && (tile.header ? fits(`${name}  ${size}`, w) : h >= 2 * LINE + 2 && fits(size, w));
    return { size, title, last, typeName, label, name, showName, showSize };
}

function TileBox({ tile, report, width }: { tile: Tile; report: RetainedReport; width: number }) {
    const { size, title, last, typeName, label, showName, showSize } = tileText(tile, report);
    const { x, y, w, h } = tile.rect;
    return (
        <div
            className={`tile ${tile.owner === null ? `tile-${tile.key}` : `depth-${String(Math.min(tile.depth, 4))}`}${tile.header ? ' has-tiles' : ''}`}
            data-key={tile.key}
            data-parent={tile.parent ?? ''}
            data-bytes={tile.bytes}
            title={`${describe(tile, report)}: ${title}`}
            // Across in shares of the width, so that the tiles shrink with the window before they are laid out again.
            style={{
                left: `calc(${percent(x, width)} + 1px)`,
                top: y + 1,
                width: `max(0px, calc(${percent(w, width)} - 2px))`,
                height: Math.max(0, h - 2),
            }}
        >
            {showName && label !== null && (
                <div className={tile.header ? 'tile-label one-line' : 'tile-label'}>
                    {label.root !== '' && <span>{label.root}</span>}
                    {label.type && (last === undefined ? <span>{typeName}</span> : <PlaceLink to={typePlace(last.type)}>{typeName}</PlaceLink>)}
                    {showSize && (tile.header ? <span className="mute"> {size}</span> : <span className="tile-size mute">{size}</span>)}
                </div>
            )}
        </div>
    );
}

/**
 * The owners too small in the drawing for their names, largest first, each a link to its objects: the drawing shows
 * them as slivers, and a name only in a tooltip is out of reach of a keyboard and of a quick look.
 */
function Unnamed({ tiles, report }: { tiles: readonly Tile[]; report: RetainedReport }) {
    const unnamed = tiles.filter((tile) => tile.owner !== null && tile.bytes > 0 && !tileText(tile, report).showName).sort((a, b) => b.bytes - a.bytes);
    const shown = unnamed.slice(0, UNNAMED_SHOWN);
    return unnamed.length === 0 ? null : (
        <p className="small treemap-unnamed">
            Too small to name in the drawing:{' '}
            {shown.map((tile, i) => {
                const last = tile.owner?.steps.at(-1);
                return (
                    <span key={tile.key} data-key={tile.key}>
                        {i > 0 && '; '}
                        {last === undefined ? null : <PlaceLink to={typePlace(last.type)}>{shortName(last.type)}</PlaceLink>}{' '}
                        <span className="mute">{tileText(tile, report).size}</span>
                    </span>
                );
            })}
            {unnamed.length > shown.length && `; and ${count(unnamed.length - shown.length)} more, in the list`}.
        </p>
    );
}

/** A tile in words, as its tooltip says it: the chain from the root to the owner, or what the gray tiles hold. */
function describe(tile: Tile, report: RetainedReport): string {
    if (tile.owner === null) {
        return tile.key === 'shared'
            ? 'Kept alive only by several roots together'
            : `Kept alive by owners that keep less than ${bytes(report.thresholds.minBytes)} alive each, which are not listed`;
    }

    const { root, steps } = tile.owner;
    return [`${rootKind(root.kind)}${root.name === null ? '' : ` ${shortName(root.name)}`}`, ...steps.map((s) => shortName(s.type))].join(' → ');
}
