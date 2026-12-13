import { describe, expect, it } from 'vitest';
import type { MemoryReport, Owner, RetainedReport } from '../../host/protocol';
import goldenMemory from '../../../../tests/golden/0.2/memory-report.json';
import goldenRetained from '../../../../tests/golden/0.2/retained-report.json';
import { compositionBlocks } from './composition';
import { HEADER, ownerTiles, squarify, type Rect } from './treemap';

const memory = () => structuredClone(goldenMemory) as unknown as MemoryReport;
const retained = () => structuredClone(goldenRetained) as unknown as RetainedReport;

const area = (r: Rect): number => r.w * r.h;
const inside = (r: Rect, outer: Rect): boolean =>
    r.x >= outer.x - 1e-6 && r.y >= outer.y - 1e-6 && r.x + r.w <= outer.x + outer.w + 1e-6 && r.y + r.h <= outer.y + outer.h + 1e-6;
const overlap = (a: Rect, b: Rect): boolean =>
    Math.min(a.x + a.w, b.x + b.w) - Math.max(a.x, b.x) > 1e-6 && Math.min(a.y + a.h, b.y + b.h) - Math.max(a.y, b.y) > 1e-6;

describe('compositionBlocks', () => {
    it('draws the measured parts in a fixed order, each with its color and share of what the process committed', () => {
        const { blocks, whole } = compositionBlocks(memory());
        expect(whole).toBe(389849088);
        expect(blocks.map((b) => [b.key, b.slot])).toEqual([
            ['managed-heap', 1],
            ['runtime', 2],
            ['stacks', 3],
            ['images', 4],
            ['native-unclaimed', 5],
            ['mapped-files', 6],
        ]);
        expect(blocks.find((b) => b.key === 'native-unclaimed')?.share).toBeCloseTo(273027072 / 389849088);
        expect(blocks.reduce((sum, b) => sum + b.share, 0)).toBeCloseTo(1);
    });

    it('keeps a part its color when another part is missing', () => {
        const report = memory();
        report.categories = report.categories.filter((c) => c.category !== 'runtime');
        Object.assign(report.totals, { committedBytes: null });
        expect(compositionBlocks(report).blocks.map((b) => [b.key, b.slot])).toEqual([
            ['managed-heap', 1],
            ['stacks', 3],
            ['images', 4],
            ['native-unclaimed', 5],
            ['mapped-files', 6],
        ]);
    });

    it('draws what no measured part covers in gray, after the parts, and a part of a later schema with the others it does not know', () => {
        const report = memory();
        const stacks = report.categories.find((c) => c.category === 'stacks');
        Object.assign(stacks ?? {}, { bytes: null });
        report.categories.push({ ...report.categories[0], category: 'gpu-memory', bytes: 1000, children: [] } as unknown as MemoryReport['categories'][number]);
        const { blocks, whole } = compositionBlocks(report);
        expect(whole).toBe(389849088);
        expect(blocks.slice(-2).map((b) => [b.key, b.bytes, b.slot])).toEqual([
            ['other', 1000, null],
            ['unmeasured', 50479104 - 1000, null],
        ]);
    });

    it('draws nothing when nothing was measured', () => {
        const report = memory();
        for (const category of report.categories) {
            Object.assign(category, { bytes: null });
        }

        Object.assign(report.totals, { committedBytes: null });
        expect(compositionBlocks(report)).toEqual({ blocks: [], whole: 0 });
    });
});

describe('squarify', () => {
    it('fills the rectangle with areas proportional to the values, none overlapping, close to squares', () => {
        const values = [500, 433, 78, 25, 25, 7];
        const rect = { x: 10, y: 20, w: 600, h: 400 };
        const rects = squarify(values, rect);
        const total = values.reduce((sum, v) => sum + v, 0);
        rects.forEach((r, i) => {
            expect(area(r)).toBeCloseTo(((values[i] ?? 0) / total) * area(rect), 3);
            expect(inside(r, rect)).toBe(true);
            expect(Math.max(r.w / r.h, r.h / r.w)).toBeLessThan(5);
        });
        rects.forEach((a, i) => {
            rects.slice(i + 1).forEach((b) => expect(overlap(a, b)).toBe(false));
        });
    });
});

describe('ownerTiles', () => {
    const owner = (signature: string, parent: string | null, retainedBytes: number): Owner =>
        ({
            signature,
            parent,
            root: { kind: 'static-field', name: 'Shop.Cache.Items' },
            steps: [{ type: `Shop.${signature}`, field: null }],
            retainedBytes,
            shallowBytes: 0,
            objectCount: 1,
        }) as unknown as Owner;
    const report = (items: Owner[], liveBytes: number, sharedBytes: number): RetainedReport => {
        const r = retained();
        Object.assign(r, { heap: { ...r.heap, liveBytes, sharedBytes }, owners: { ...r.owners, total: items.length, truncated: false, items } });
        return r;
    };

    it('puts the owners a root holds, what several roots keep together and the rest of the heap at the top, by their bytes', () => {
        const tiles = ownerTiles(report([owner('a', null, 600), owner('b', null, 300), owner('c', 'a', 400)], 1000, 40), 500, 300);
        const top = tiles.filter((t) => t.parent === null);
        expect(top.map((t) => [t.key, t.bytes])).toEqual([
            ['a', 600],
            ['b', 300],
            ['rest', 60],
            ['shared', 40],
        ]);
        for (const tile of top) {
            expect(area(tile.rect)).toBeCloseTo((tile.bytes / 1000) * 500 * 300, 3);
        }
    });

    it('draws an owner inside the owner that keeps it alive, beside the room of the holder’s own objects', () => {
        const tiles = ownerTiles(report([owner('a', null, 600), owner('c', 'a', 400), owner('d', 'c', 100)], 600, 0), 600, 400);
        expect(tiles.map((t) => t.key)).toEqual(['a', 'c', 'd']);
        const [a, c, d] = tiles;
        if (a === undefined || c === undefined || d === undefined) {
            return;
        }

        expect(a.holds && a.header).toBe(true);
        expect(inside(c.rect, a.rect)).toBe(true);
        expect(inside(d.rect, c.rect)).toBe(true);
        expect([c.depth, d.depth]).toEqual([1, 2]);
        // Inside its holder an owner takes its share of the room left under the holder's name.
        expect(area(c.rect) / (a.rect.w - 6) / (a.rect.h - HEADER - 3)).toBeCloseTo(400 / 600, 3);
    });

    it('starts an owner whose holder was left out of the list at the top, and draws nothing inside a tile too small to tell tiles apart', () => {
        const tiles = ownerTiles(report([owner('a', 'gone', 990), owner('b', 'a', 500), owner('s', null, 10), owner('t', 's', 5)], 1000, 0), 400, 300);
        expect(tiles.find((t) => t.key === 'a')?.parent).toBeNull();
        expect(tiles.find((t) => t.key === 's')?.holds).toBe(false);
        expect(tiles.some((t) => t.key === 't')).toBe(false);
    });

    it('draws nothing for a heap that was not measured', () => {
        const r = retained();
        Object.assign(r, { heap: null });
        expect(ownerTiles(r, 400, 300)).toEqual([]);
    });

    it('never lets two tiles of one holder overlap, at any width', () => {
        for (const width of [1440, 720, 400]) {
            const tiles = ownerTiles(retained(), width, 300);
            for (const a of tiles) {
                for (const b of tiles) {
                    if (a !== b && a.parent === b.parent) {
                        expect(overlap(a.rect, b.rect)).toBe(false);
                    }
                }
            }
        }
    });
});
