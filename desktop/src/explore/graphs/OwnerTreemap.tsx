import { useLayoutEffect, useRef, useState } from 'react';
import type { RetainedReport } from '../../host/protocol';
import { bytes, rootKind, share, shortName } from '../../report/format';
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
                Each rectangle is an owner, as large as the bytes it keeps alive, and holds the owners it keeps alive. A name lists the objects of its type.
            </figcaption>
            <div ref={box} className="treemap" style={{ blockSize: `${String(height)}px` }}>
                {tiles.map((tile) => (
                    <TileBox key={tile.key} tile={tile} report={report} width={width} />
                ))}
            </div>
        </figure>
    );
}

function TileBox({ tile, report, width }: { tile: Tile; report: RetainedReport; width: number }) {
    const live = report.heap?.liveBytes ?? 0;
    const size = `${bytes(tile.bytes)}, ${share(tile.bytes, live)}`;
    const last = tile.owner?.steps.at(-1);
    const typeName = last === undefined ? (tile.key === 'shared' ? 'Several roots together' : 'Smaller owners') : shortName(last.type);
    // An owner at the top names the root that keeps it, such as a static field: with its type when there is room, else
    // the type alone, else the root alone.
    const root = tile.depth === 0 && tile.owner?.root.name != null ? shortName(tile.owner.root.name) : null;
    const { x, y, w, h } = tile.rect;
    const label =
        (root === null ? [] : [{ root: `${root}: `, type: true }])
            .concat([{ root: '', type: true }], root === null ? [] : [{ root, type: false }])
            .find((l) => fits(`${l.root}${l.type ? typeName : ''}`, w)) ?? null;
    const name = label === null ? typeName : `${label.root}${label.type ? typeName : ''}`;
    // A tile with tiles inside it but no strip for its name has nowhere to show it.
    const showName = label !== null && (tile.header || !tile.holds) && h >= (tile.header ? HEADER : LINE + 2);
    const showSize = showName && (tile.header ? fits(`${name}  ${size}`, w) : h >= 2 * LINE + 2 && fits(size, w));
    return (
        <div
            className={`tile ${tile.owner === null ? `tile-${tile.key}` : `depth-${String(Math.min(tile.depth, 4))}`}${tile.header ? ' has-tiles' : ''}`}
            data-key={tile.key}
            data-parent={tile.parent ?? ''}
            data-bytes={tile.bytes}
            title={`${describe(tile, report)}: ${size} of the live heap`}
            // Across in shares of the width, so that the tiles shrink with the window before they are laid out again.
            style={{
                left: `calc(${percent(x, width)} + 1px)`,
                top: y + 1,
                width: `max(0px, calc(${percent(w, width)} - 2px))`,
                height: Math.max(0, h - 2),
            }}
        >
            {showName && (
                <div className={tile.header ? 'tile-label one-line' : 'tile-label'}>
                    {label.root !== '' && <span>{label.root}</span>}
                    {label.type && (last === undefined ? <span>{typeName}</span> : <PlaceLink to={typePlace(last.type)}>{typeName}</PlaceLink>)}
                    {showSize && (tile.header ? <span className="mute"> {size}</span> : <span className="tile-size mute">{size}</span>)}
                </div>
            )}
        </div>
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
