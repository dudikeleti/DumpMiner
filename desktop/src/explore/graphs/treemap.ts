import type { Owner, RetainedReport } from '../../host/protocol';

export interface Rect {
    readonly x: number;
    readonly y: number;
    readonly w: number;
    readonly h: number;
}

/**
 * What a tile stands for: an owner; the objects of the owner it sits in, themselves; the bytes that owners not listed
 * keep alive, at the top or under the owner it sits in; or those of owners not listed that only several roots together
 * keep alive.
 */
export type TileKind = 'owner' | 'own' | 'unlisted' | 'shared';

/** A rectangle of the treemap. Every byte of a tile with tiles inside it is in one of them, so no room is left unnamed. */
export interface Tile {
    /** The owner's signature; 'shared' or 'rest' at the top; inside an owner, its signature and '/own' or '/unlisted'. */
    readonly key: string;
    readonly kind: TileKind;
    /** The owner, for an owner's tile and for the tile of its own objects. */
    readonly owner: Owner | null;
    /** The tile it sits in; null at the top. */
    readonly parent: string | null;
    readonly bytes: number;
    readonly depth: number;
    readonly rect: Rect;
    /** Whether tiles are drawn inside it. */
    readonly holds: boolean;
    /** Whether its name has a strip of its own above the tiles inside it. */
    readonly header: boolean;
}

interface Entry {
    readonly key: string;
    readonly kind: TileKind;
    readonly owner: Owner | null;
    readonly bytes: number;
}

/** Height of the strip that names a tile with tiles inside it. */
export const HEADER = 26;
/** Space between a tile's edge and the tiles inside it. */
const INSET = 3;
/** A tile narrower or lower than this holds no tiles of its own: they could not be told apart. */
const SMALLEST = 12;

/** Height of a line of a tile's label. */
export const LINE = 24;
/** What the gap between tiles and a tile's border take of its height, so that its label has the rest. */
export const FRAME = 4;
/** The share of its holder's bytes past which an owner is the whole story at its level. */
const DOMINANT = 0.9;

/**
 * The height of the drawing at a width: about half as high as wide, unless one chain of owners holds nearly everything
 * and its last owner holds no owners worth a tile. Such a drawing would be one block inside another down to an empty
 * one, hundreds of pixels that say no more than the chain's names: it gets the height of the chain, a strip for each
 * holder's name above the tile of the last owner, with room for its name and size, and the few bytes the chain leaves
 * show as slivers named under the drawing.
 */
export function treemapHeight(report: RetainedReport, width: number): number {
    const usual = Math.round(Math.min(440, Math.max(260, width * 0.45)));
    const heap = report.heap;
    const owners = report.owners?.items ?? [];
    if (heap === null || heap.liveBytes <= 0) {
        return usual;
    }

    const listed = new Set(owners.map((o) => o.signature));
    const under = (parent: string | null): Owner[] => owners.filter((o) => (o.parent !== null && listed.has(o.parent) ? o.parent : null) === parent);
    let holders = 0;
    let whole = heap.liveBytes;
    let level = under(null);
    for (;;) {
        const largest = level.reduce<Owner | undefined>((best, o) => (best === undefined || o.retainedBytes > best.retainedBytes ? o : best), undefined);
        if (largest === undefined || largest.retainedBytes < DOMINANT * whole) {
            return usual;
        }

        const inside = under(largest.signature);
        if (inside.reduce((sum, o) => sum + o.retainedBytes, 0) < (1 - DOMINANT) * largest.retainedBytes) {
            // The last owner of the chain, whose tile shows its name and size, under a strip for each holder's name.
            return Math.min(usual, 2 * LINE + FRAME + holders * (HEADER + INSET) + LINE);
        }

        holders++;
        whole = largest.retainedBytes;
        level = inside;
    }
}

/**
 * Places areas proportional to the values in the rectangle, as close to squares as the squarified algorithm of Bruls,
 * Huizing and van Wijk gets them: values largest first, laid in rows along the shorter side, a row ended when adding
 * the next value would make its worst aspect ratio worse.
 */
export function squarify(values: readonly number[], rect: Rect): Rect[] {
    const out: Rect[] = values.map(() => ({ x: rect.x, y: rect.y, w: 0, h: 0 }));
    let { x, y, w, h } = rect;
    let remaining = values.reduce((sum, v) => sum + v, 0);
    let i = 0;
    while (i < values.length && remaining > 0 && w > 0 && h > 0) {
        const short = Math.min(w, h);
        const scale = (w * h) / remaining;
        const worst = (sum: number, largest: number, smallest: number): number => {
            const area = sum * scale;
            return Math.max((short * short * largest * scale) / (area * area), (area * area) / (short * short * smallest * scale));
        };
        const first = values[i] ?? 0;
        let sum = first;
        let smallest = first;
        let ratio = worst(sum, first, smallest);
        let j = i + 1;
        for (; j < values.length; j++) {
            const next = values[j] ?? 0;
            const better = worst(sum + next, first, Math.min(smallest, next));
            if (better > ratio) {
                break;
            }

            sum += next;
            smallest = Math.min(smallest, next);
            ratio = better;
        }

        const thickness = (sum * scale) / (w >= h ? h : w);
        let along = 0;
        for (let k = i; k < j; k++) {
            const length = sum > 0 ? ((values[k] ?? 0) / sum) * short : 0;
            out[k] = w >= h ? { x, y: y + along, w: thickness, h: length } : { x: x + along, y, w: length, h: thickness };
            along += length;
        }

        if (w >= h) {
            x += thickness;
            w -= thickness;
        } else {
            y += thickness;
            h -= thickness;
        }

        remaining -= sum;
        i = j;
    }

    return out;
}

/**
 * The tiles of a retained report in a width by height area: at the top the owners a root holds directly (or whose
 * holder was left out of the list), and what owners not listed keep alive, in two tiles: what only several roots
 * together keep alive, and the rest. Together they are the live heap. Inside each owner are the owners it keeps alive,
 * beside its own objects and the bytes that owners not listed keep alive through it. So every tile's area is
 * proportional to its bytes within its parent, and the tiles inside a tile fill it. Parents come before their tiles.
 */
export function ownerTiles(report: RetainedReport, width: number, height: number): Tile[] {
    const heap = report.heap;
    const owners = report.owners?.items ?? [];
    if (heap === null || heap.liveBytes <= 0 || width <= 0 || height <= 0) {
        return [];
    }

    const listed = new Set(owners.map((o) => o.signature));
    const below = new Map<string | null, Owner[]>();
    for (const owner of owners) {
        const parent = owner.parent !== null && listed.has(owner.parent) ? owner.parent : null;
        below.set(parent, [...(below.get(parent) ?? []), owner]);
    }

    const tiles: Tile[] = [];
    const place = (entries: readonly Entry[], rect: Rect, parent: string | null, depth: number): void => {
        const sorted = entries.filter((e) => e.bytes > 0).sort((a, b) => b.bytes - a.bytes);
        squarify(
            sorted.map((e) => e.bytes),
            rect,
        ).forEach((r, i) => {
            const entry = sorted[i];
            if (entry === undefined) {
                return;
            }

            const inside = entry.kind === 'owner' && entry.owner !== null ? (below.get(entry.owner.signature) ?? []) : [];
            const roomy = inside.length > 0 && r.w >= 2 * SMALLEST + 2 * INSET && r.h >= HEADER + SMALLEST + 2 * INSET;
            const header = roomy && r.h >= 2 * HEADER + SMALLEST;
            const { key, kind, owner, bytes } = entry;
            tiles.push({ key, kind, owner, parent, bytes, depth, rect: r, holds: roomy, header });
            if (roomy && owner !== null) {
                const top = header ? HEADER : INSET;
                const children = inside.map((o): Entry => ({ key: o.signature, kind: 'owner', owner: o, bytes: o.retainedBytes }));
                // What the owner keeps alive beyond the owners listed under it: its own objects, and what owners too
                // small to list (or past the end of the list) keep alive through it.
                const beyond = bytes - children.reduce((sum, c) => sum + c.bytes, 0);
                const own = Math.max(0, Math.min(owner.shallowBytes, beyond));
                place(
                    [
                        ...children,
                        { key: `${key}/own`, kind: 'own', owner, bytes: own },
                        { key: `${key}/unlisted`, kind: 'unlisted', owner: null, bytes: beyond - own },
                    ],
                    { x: r.x + INSET, y: r.y + top, w: r.w - 2 * INSET, h: r.h - top - INSET },
                    key,
                    depth + 1,
                );
            }
        });
    };

    const top = below.get(null) ?? [];
    const kept = (all: readonly Owner[]): number => all.reduce((sum, o) => sum + o.retainedBytes, 0);
    // Every byte that several roots share belongs to an owner that has several roots, and those listed have tiles.
    const shared = heap.sharedBytes - kept(top.filter((o) => o.root.kind === 'multiple'));
    place(
        [
            ...top.map((o): Entry => ({ key: o.signature, kind: 'owner', owner: o, bytes: o.retainedBytes })),
            { key: 'shared', kind: 'shared', owner: null, bytes: shared },
            { key: 'rest', kind: 'unlisted', owner: null, bytes: heap.liveBytes - shared - kept(top) },
        ],
        { x: 0, y: 0, w: width, h: height },
        null,
        0,
    );
    return tiles;
}
