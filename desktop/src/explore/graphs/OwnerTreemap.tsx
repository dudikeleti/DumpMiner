import { useLayoutEffect, useRef, useState } from 'react';
import type { RetainedReport } from '../../host/protocol';
import { bytes, count, plural, rootKind, rootName, share, type Names } from '../../report/format';
import { TypeName, useNames } from '../../report/names';
import { PlaceLink } from '../links';
import { typePlace } from '../places';
import { FRAME, HEADER, LINE, ownerTiles, treemapHeight, type Tile } from './treemap';
import './graphs.css';

/** Width of a character of a tile's label, a little more than the font's average, so that a label said to fit does. */
const CHAR = 7.6;
const PAD = 6;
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
    const height = treemapHeight(report, width);
    const tiles = ownerTiles(report, width, height);
    return (
        <figure className="graph treemap-figure" data-graph="owners">
            <figcaption className="small">
                Each rectangle is an owner, as large as the bytes it keeps alive, with how many objects of its type it holds; inside it are the owners it keeps
                alive and its own objects. A dashed rectangle is what owners not listed keep alive; those that only several roots together keep have a separate
                one. A name lists the objects of its type.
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

/** A tile's name in its box, as the view writes names: an owner's type, or what the tiles that stand for no single owner hold. */
function boxName(tile: Tile, names: Names): string {
    switch (tile.kind) {
        case 'owner':
            return names.type(tile.owner?.steps.at(-1)?.type ?? '');
        case 'own':
            return tile.owner?.objectCount === 1 ? 'Its own object' : 'Its own objects';
        case 'unlisted':
            return 'Owners not listed';
        case 'shared':
            return 'Owners not listed, several roots';
    }
}

/** The type of the owner a tile stands for or sits in. */
const holderType = (tile: Tile, report: RetainedReport, names: Names): string =>
    names.type((tile.owner ?? report.owners?.items.find((o) => o.signature === tile.parent))?.steps.at(-1)?.type ?? '');

/** What a tile says inside it: its name, when there is room, and its size, when there is room for that too. */
function tileText(tile: Tile, report: RetainedReport, names: Names) {
    const live = report.heap?.liveBytes ?? 0;
    const objects = tile.kind === 'owner' && tile.owner !== null ? ` · ${plural(tile.owner.objectCount, 'object')}` : '';
    const measured = `${bytes(tile.bytes)}, ${share(tile.bytes, live)}`;
    const size = `${measured}${objects}`;
    const title = `${measured} of the live heap${objects}`;
    const last = tile.kind === 'owner' ? tile.owner?.steps.at(-1) : undefined;
    const typeName = boxName(tile, names);
    // An owner at the top names the root that keeps it, such as a static field, or says that several do: with its type
    // when there is room, else the type alone, else the root alone.
    const top = tile.kind === 'owner' && tile.depth === 0 ? tile.owner?.root : undefined;
    const root = top?.kind === 'multiple' ? 'Several roots' : top?.name == null ? null : names.member(top.name);
    const { w, h } = tile.rect;
    const labels = (root === null ? [] : [{ root: `${root}: `, type: true }]).concat([{ root: '', type: true }], root === null ? [] : [{ root, type: false }]);
    const text = (l: { root: string; type: boolean }): string => `${l.root}${l.type ? typeName : ''}`;
    // A strip keeps its size before its longest name: a shorter form of the name with the size, when one fits, as the
    // largest tile, whose full names are long in the expert view, is the one whose size matters most.
    const label = (tile.header ? labels.find((l) => fits(`${text(l)}  ${size}`, w)) : undefined) ?? labels.find((l) => fits(text(l), w)) ?? null;
    const name = label === null ? typeName : `${label.root}${label.type ? typeName : ''}`;
    // A tile with tiles inside it but no strip for its name has nowhere to show it.
    const showName = label !== null && (tile.header || !tile.holds) && h >= (tile.header ? HEADER : LINE + FRAME);
    const showSize = showName && (tile.header ? fits(`${name}  ${size}`, w) : h >= 2 * LINE + FRAME && fits(size, w));
    return { size, title, last, typeName, label, name, showName, showSize };
}

/**
 * The class that colors a tile: an owner by its depth, past the fifth level the last two steps in turn, so that an owner
 * never has the color of the owner it sits in; its own objects in its color; the rest dashed.
 */
function tileClass(tile: Tile): string {
    switch (tile.kind) {
        case 'owner':
            return `depth-${String(tile.depth <= 4 ? tile.depth : 3 + (tile.depth % 2 === 0 ? 1 : 0))}`;
        case 'own':
            return 'tile-own';
        case 'unlisted':
            return tile.parent === null ? 'tile-rest' : 'tile-unlisted';
        case 'shared':
            return 'tile-shared';
    }
}

function TileBox({ tile, report, width }: { tile: Tile; report: RetainedReport; width: number }) {
    const names = useNames();
    const { size, title, last, typeName, label, showName, showSize } = tileText(tile, report, names);
    const { x, y, w, h } = tile.rect;
    return (
        <div
            className={`tile ${tileClass(tile)}${tile.header ? ' has-tiles' : ''}`}
            data-key={tile.key}
            data-parent={tile.parent ?? ''}
            data-bytes={tile.bytes}
            title={`${describe(tile, report, names)}: ${title}`}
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

/** Below this many pixels across or down a tile that stands for no owner shows as no more than its border. */
const VISIBLE = 4;

/**
 * The parts of the drawing too small for their names, largest first, owners each a link to its objects: the drawing
 * shows them as slivers, and a name only in a tooltip is out of reach of a keyboard and of a quick look. A part that
 * stands for no owner is named only when it can be seen. The line names the largest few and counts the rest, but always
 * names the dashed tiles at the top, which nothing else in the drawing explains.
 */
function Unnamed({ tiles, report }: { tiles: readonly Tile[]; report: RetainedReport }) {
    const names = useNames();
    const unnamed = tiles
        .filter((tile) => tile.bytes > 0 && (tile.kind === 'owner' || Math.min(tile.rect.w, tile.rect.h) >= VISIBLE) && !tileText(tile, report, names).showName)
        .sort((a, b) => b.bytes - a.bytes);
    const always = unnamed.filter((tile) => tile.parent === null && tile.kind !== 'owner');
    const largest = unnamed.filter((tile) => !always.includes(tile)).slice(0, Math.max(0, UNNAMED_SHOWN - always.length));
    const shown = unnamed.filter((tile) => always.includes(tile) || largest.includes(tile));
    const hidden = unnamed.filter((tile) => !shown.includes(tile));
    const hiddenOwners = hidden.filter((tile) => tile.kind === 'owner').length;
    return unnamed.length === 0 ? null : (
        <p className="small treemap-unnamed" data-more={hidden.length}>
            Too small to name in the drawing:{' '}
            {shown.map((tile, i) => (
                <span key={tile.key} data-key={tile.key}>
                    {i > 0 && '; '}
                    <LineName tile={tile} report={report} /> <span className="mute">{tileText(tile, report, names).size}</span>
                </span>
            ))}
            {hidden.length > 0 &&
                `; and ${count(hidden.length)} more${hiddenOwners === hidden.length ? ', in the list' : hiddenOwners > 0 ? `, ${count(hiddenOwners)} of them owners in the list` : ''}`}
            .
        </p>
    );
}

/** A tile's name in the line under the drawing, where it stands apart from the owner it sits in. */
function LineName({ tile, report }: { tile: Tile; report: RetainedReport }) {
    const names = useNames();
    switch (tile.kind) {
        case 'owner': {
            const last = tile.owner?.steps.at(-1);
            return last === undefined ? null : (
                <PlaceLink to={typePlace(last.type)}>
                    <TypeName type={last.type} />
                </PlaceLink>
            );
        }
        case 'own':
            return ownObjects(tile, report, names);
        case 'unlisted':
            return tile.parent === null ? 'owners not listed' : `owners not listed under ${holderType(tile, report, names)}`;
        case 'shared':
            return 'owners not listed, kept by several roots together';
    }
}

/** The objects of the owner a tile of its own objects sits in, as the line under the drawing and its tooltip name them. */
const ownObjects = (tile: Tile, report: RetainedReport, names: Names): string =>
    tile.owner?.objectCount === 1
        ? `the ${holderType(tile, report, names)} object itself`
        : `the ${plural(tile.owner?.objectCount ?? 0, `${holderType(tile, report, names)} object`)} themselves`;

/** A tile in words, as its tooltip says it: the chain from the root to the owner, or what the other tiles hold. */
function describe(tile: Tile, report: RetainedReport, names: Names): string {
    const unlisted = `owners that are not listed, as each keeps less than ${bytes(report.thresholds.minBytes)} alive${
        report.owners?.truncated === true ? ` or comes after the first ${count(report.thresholds.top)}` : ''
    }`;
    switch (tile.kind) {
        case 'shared':
            return `Kept alive only by several roots together, in ${unlisted}`;
        case 'unlisted':
            return tile.parent === null ? `Kept alive by ${unlisted}` : `Kept alive through ${holderType(tile, report, names)} by ${unlisted}`;
        case 'own':
            return ownObjects(tile, report, names).replace(/^./, (c) => c.toUpperCase());
        case 'owner': {
            if (tile.owner === null) {
                return '';
            }

            const { root, steps } = tile.owner;
            const name = rootName(root);
            return [`${rootKind(root.kind)}${name === null ? '' : ` ${names.member(name)}`}`, ...steps.map((s) => names.type(s.type))].join(' → ');
        }
    }
}
