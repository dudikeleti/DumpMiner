import { renderToStaticMarkup } from 'react-dom/server';
import { describe, expect, it } from 'vitest';
import { setExpert } from '../../app/expert';
import type { MemoryReport, Owner, RetainedReport } from '../../host/protocol';
import goldenMemory from '../../../../tests/golden/1.3/memory-report.json';
import goldenRetained from '../../../../tests/golden/1.3/retained-report.json';
import { compositionBlocks } from './composition';
import { OwnerTreemap } from './OwnerTreemap';
import { FRAME, HEADER, LINE, ownerTiles, squarify, treemapHeight, type Rect } from './treemap';
import { textOf } from '../../testing/text';

const memory = () => structuredClone(goldenMemory) as unknown as MemoryReport;
const retained = () => structuredClone(goldenRetained) as unknown as RetainedReport;

const area = (r: Rect): number => r.w * r.h;
const inside = (r: Rect, outer: Rect): boolean =>
    r.x >= outer.x - 1e-6 && r.y >= outer.y - 1e-6 && r.x + r.w <= outer.x + outer.w + 1e-6 && r.y + r.h <= outer.y + outer.h + 1e-6;
const overlap = (a: Rect, b: Rect): boolean =>
    Math.min(a.x + a.w, b.x + b.w) - Math.max(a.x, b.x) > 1e-6 && Math.min(a.y + a.h, b.y + b.h) - Math.max(a.y, b.y) > 1e-6;

describe('compositionBlocks', () => {
    it('draws the measured parts largest first, each with its own color and share of what the process committed', () => {
        const { blocks, whole } = compositionBlocks(memory());
        expect(whole).toBe(389849088);
        expect(blocks.map((b) => [b.key, b.slot])).toEqual([
            ['native-unclaimed', 5],
            ['images', 4],
            ['stacks', 3],
            ['runtime', 2],
            ['managed-heap', 1],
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
            ['native-unclaimed', 5],
            ['images', 4],
            ['stacks', 3],
            ['managed-heap', 1],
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

    it('draws a chain of owners that holds nearly everything as high as the chain, with room for every name', () => {
        // The golden report: 99% of the heap in one owner, 99% of it in the next, 96% of that in the last, which holds no owner.
        const chain = retained();
        const height = treemapHeight(chain, 960);
        expect(height).toBe(2 * LINE + FRAME + 2 * (HEADER + 3) + LINE);
        const tiles = ownerTiles(chain, 960, height);
        const [first, second, last] = ['092af16a80b750c4', '48b922710edcdf2c', 'a347159348721205'].map((key) => tiles.find((t) => t.key === key));
        expect([first?.header, second?.header]).toEqual([true, true]);
        expect(last?.rect.h).toBeGreaterThanOrEqual(2 * LINE + FRAME);
        expect(renderToStaticMarkup(<OwnerTreemap report={chain} />)).toContain('<span class="tile-size mute">9.3\u00a0MiB, 94% · 9,000 objects</span>');

        // An owner that holds owners worth a tile, or a top that no owner dominates, keeps the drawing's usual height.
        expect(treemapHeight(report([owner('a', null, 900), owner('b', 'a', 450), owner('c', 'a', 400)], 1000, 0), 960)).toBe(432);
        expect(treemapHeight(report([owner('a', null, 600), owner('b', null, 300)], 1000, 0), 960)).toBe(432);
        expect(treemapHeight(report([owner('a', null, 950), owner('b', 'a', 20)], 1000, 0), 960)).toBe(2 * LINE + FRAME + LINE);
    });

    it('puts the owners a root holds and the two parts of what owners not listed keep alive at the top, by their bytes', () => {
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

    // A cache that a static field and a running thread both hold, two arrays of the thread's, and small things that both hold.
    const heldByTwo = (): RetainedReport => {
        const several = { kind: 'multiple', name: null } as const;
        return report(
            [
                { ...owner('cache', null, 5_000_000), root: several, shallowBytes: 1_000_000 },
                { ...owner('entries', 'cache', 4_000_000), root: several, shallowBytes: 4_000_000 },
                { ...owner('arrays', null, 2_500_000), root: { kind: 'stack', name: null } },
                { ...owner('index', null, 1_200_000), root: several },
            ],
            10_000_000,
            6_500_000,
        );
    };

    it('draws every live byte once: what several roots keep together is in the owners listed for it, and only the rest of it has a tile of its own', () => {
        const top = ownerTiles(heldByTwo(), 960, 432).filter((t) => t.parent === null);
        expect(top.map((t) => [t.key, t.kind, t.bytes])).toEqual([
            ['cache', 'owner', 5_000_000],
            ['arrays', 'owner', 2_500_000],
            ['index', 'owner', 1_200_000],
            ['rest', 'unlisted', 1_000_000],
            ['shared', 'shared', 300_000],
        ]);
        expect(top.reduce((sum, t) => sum + t.bytes, 0)).toBe(10_000_000);
        for (const tile of top) {
            expect(area(tile.rect)).toBeCloseTo((tile.bytes / 10_000_000) * 960 * 432, 3);
        }

        // With every shared byte in a listed owner, nothing is left for a tile of its own.
        const all = heldByTwo();
        Object.assign(all, { heap: { ...all.heap, sharedBytes: 6_200_000 } });
        expect(ownerTiles(all, 960, 432).some((t) => t.key === 'shared')).toBe(false);
    });

    it('draws an owner inside the owner that keeps it alive, beside the holder’s own objects and what owners not listed keep alive through it', () => {
        const tiles = ownerTiles(
            report([{ ...owner('a', null, 600), shallowBytes: 150 }, { ...owner('c', 'a', 400), shallowBytes: 300 }, owner('d', 'c', 100)], 600, 0),
            600,
            400,
        );
        expect(tiles.map((t) => [t.key, t.kind, t.parent, t.bytes])).toEqual([
            ['a', 'owner', null, 600],
            ['c', 'owner', 'a', 400],
            ['c/own', 'own', 'c', 300],
            ['d', 'owner', 'c', 100],
            ['a/own', 'own', 'a', 150],
            ['a/unlisted', 'unlisted', 'a', 50],
        ]);
        const [a, c, , d] = tiles;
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

    // A heap one owner keeps nearly all of, as a program whose finalizers never run leaves it: the finalization queue
    // holds 10,000 objects of 32 bytes, each holding an array of 128. Drawn with the room of the owner's own objects
    // left empty, the drawing read as boxes with nothing in them.
    const finalizable = (): RetainedReport =>
        report(
            [
                {
                    ...owner('pending', null, 1_600_000),
                    root: { kind: 'finalizer-queue', name: 'finalization queue' },
                    steps: [{ type: 'DumpLab.PendingFinalizable', field: null }],
                    shallowBytes: 320_000,
                    objectCount: 10_000,
                },
                {
                    ...owner('buffers', 'pending', 1_280_000),
                    root: { kind: 'finalizer-queue', name: 'finalization queue' },
                    steps: [
                        { type: 'DumpLab.PendingFinalizable', field: null },
                        { type: 'System.Byte[]', field: '_buffer' },
                    ],
                    shallowBytes: 1_280_000,
                    objectCount: 10_000,
                },
            ],
            1_684_000,
            2_000,
        );

    it('fills every tile that holds tiles: no room of the drawing is left that no tile stands for', () => {
        for (const [r, width] of [
            [finalizable(), 960],
            [finalizable(), 400],
            [retained(), 1440],
            [retained(), 720],
        ] as const) {
            const tiles = ownerTiles(r, width, 300);
            const top = tiles.filter((t) => t.parent === null);
            expect(top.reduce((sum, t) => sum + t.bytes, 0)).toBe(r.heap?.liveBytes);
            for (const holder of tiles.filter((t) => t.holds)) {
                const parts = tiles.filter((t) => t.parent === holder.key);
                expect(
                    parts.reduce((sum, t) => sum + t.bytes, 0),
                    holder.key,
                ).toBe(holder.bytes);
            }
        }

        const tiles = ownerTiles(finalizable(), 960, 432);
        expect(tiles.map((t) => [t.key, t.kind, t.parent, t.bytes])).toEqual([
            ['pending', 'owner', null, 1_600_000],
            ['buffers', 'owner', 'pending', 1_280_000],
            ['pending/own', 'own', 'pending', 320_000],
            ['rest', 'unlisted', null, 82_000],
            ['shared', 'shared', null, 2_000],
        ]);
    });

    /**
     * The tiles a drawing shows, each with whether its box names it; the tiles the line under the drawing names, and how
     * many more it counts.
     */
    const drawing = (r: RetainedReport) => {
        const markup = renderToStaticMarkup(<OwnerTreemap report={r} />);
        const [drawn = '', under = ''] = markup.split('<p class="small treemap-unnamed"');
        const boxes = drawn
            .split('<div class="tile ')
            .slice(1)
            .map((box) => ({ key: /data-key="([^"]+)"/.exec(box)?.[1] ?? '', named: box.includes('class="tile-label') }));
        return {
            boxes,
            under: [...under.matchAll(/<span data-key="([^"]+)">/g)].map((m) => m[1]),
            more: Number(/^ data-more="(\d+)"/.exec(under)?.[1] ?? 0),
            line: textOf(under.slice(under.indexOf('>') + 1)),
            titles: [...drawn.matchAll(/title="([^"]+)"/g)].map((m) => textOf(m[1] ?? '')),
        };
    };

    it('names every part of the drawing, in its box or in the line under it', () => {
        const { boxes, under, line } = drawing(finalizable());
        expect(boxes.filter((b) => !b.named && !under.includes(b.key))).toEqual([]);
        expect(boxes.map((b) => b.key)).toEqual(['pending', 'buffers', 'pending/own', 'rest', 'shared']);
        expect(boxes.filter((b) => b.named).map((b) => b.key)).toEqual(['pending', 'buffers', 'pending/own']);
        expect(line).toBe(
            'Too small to name in the drawing: owners not listed 80.1\u00a0KiB, 4%; owners not listed, kept by several roots together 2.0\u00a0KiB, <1%.',
        );
    });

    it('never colors an owner as the owner it sits in, however deep the chain', () => {
        const chain = ['a', 'b', 'c', 'd', 'e', 'f', 'g'].map((key, i, keys) => owner(key, keys[i - 1] ?? null, 1000 - i * 50));
        const markup = renderToStaticMarkup(<OwnerTreemap report={report(chain, 1000, 0)} />);
        const fills = new Map(
            [...markup.matchAll(/class="tile depth-(\d)[^"]*" data-key="([^"]+)" data-parent="([^"]*)"/g)].map((m) => [m[2], { depth: m[1], parent: m[3] }]),
        );
        expect([...fills.keys()]).toEqual(['a', 'b', 'c', 'd', 'e', 'f', 'g']);
        for (const [key, { depth, parent }] of fills) {
            expect(depth, key).not.toBe(fills.get(parent ?? '')?.depth);
        }
    });

    it('names the largest parts too small for their names and counts the others, but always names the dashed tiles at the top', () => {
        const slivers = Array.from({ length: 9 }, (_, i) => owner(`sliver-number-${String(i)}`, null, 60 - i));
        const { boxes, under, more, line } = drawing(report([owner('big', null, 9_000), ...slivers], 10_000, 30));
        const counted = boxes.filter((b) => !b.named && !under.includes(b.key)).map((b) => b.key);
        // Several roots together keep less than any owner listed here, yet the line names them.
        expect(under).toContain('shared');
        expect(under).toHaveLength(6);
        expect(more).toBeGreaterThan(0);
        expect(counted).toHaveLength(more);
        expect(counted.every((key) => key.startsWith('sliver-number-'))).toBe(true);
        expect(line).toMatch(new RegExp(`; and ${String(more)} more, in the list\\.$`));
    });

    it('says in the tooltip of each tile that stands for no owner what it holds', () => {
        const { titles } = drawing(finalizable());
        expect(titles.slice(2)).toEqual([
            'The 10,000 PendingFinalizable objects themselves: 312.5\u00a0KiB, 19% of the live heap',
            'Kept alive by owners that are not listed, as each keeps less than 1.0\u00a0MiB alive: 80.1\u00a0KiB, 4% of the live heap',
            'Kept alive only by several roots together, in owners that are not listed, as each keeps less than 1.0\u00a0MiB alive: 2.0\u00a0KiB, <1% of the live heap',
        ]);
    });

    it('starts an owner whose holder was left out of the list at the top, and draws nothing inside a tile too small to tell tiles apart', () => {
        const tiles = ownerTiles(report([owner('a', 'gone', 990), owner('b', 'a', 500), owner('s', null, 10), owner('t', 's', 5)], 1000, 0), 400, 300);
        expect(tiles.find((t) => t.key === 'a')?.parent).toBeNull();
        expect(tiles.find((t) => t.key === 's')?.holds).toBe(false);
        expect(tiles.some((t) => t.key === 't')).toBe(false);
    });

    it('names the boxes as the view writes names: as C# writes them, or in full in the expert view', () => {
        const label = (): string =>
            textOf(
                /<div class="tile-label[^"]*">(.*?)<\/div>/.exec(
                    renderToStaticMarkup(<OwnerTreemap report={report([owner('a', null, 900)], 1000, 0)} />),
                )?.[1] ?? '',
            );
        expect(label()).toMatch(/^Cache\.Items: a/);
        setExpert(true);
        try {
            expect(label()).toMatch(/^Shop\.Cache\.Items: Shop\.a/);
        } finally {
            setExpert(false);
        }
    });

    it('says of an owner at the top that several roots keep it, where another owner names its root', () => {
        const markup = renderToStaticMarkup(<OwnerTreemap report={heldByTwo()} />);
        const labels = [...markup.matchAll(/data-key="([^"]+)"[^>]*><div class="tile-label[^"]*">(.*?)<\/div>/g)].map((m) => [m[1], textOf(m[2] ?? '')]);
        expect(labels.find(([key]) => key === 'cache')?.[1]).toMatch(/^Several roots: cache 4\.8/);
        // Only the owner at the top names the root, as those inside it have the same one.
        expect(labels.find(([key]) => key === 'entries')?.[1]).toMatch(/^entries/);
    });

    it('writes in a tile only the lines that fit between its borders, whatever its height', () => {
        // The lines of the lower of two tiles in one column, by its height as it grows a quarter of a pixel at a time.
        const lines: { height: number; count: number }[] = [];
        for (let small = 20; small <= 60; small += 0.25) {
            const markup = renderToStaticMarkup(
                <OwnerTreemap report={report([owner('a', null, 1000), owner('b', null, 400 - small), owner('c', null, small)], 1400, 0)} />,
            );
            const [, height = '', label = ''] = /data-key="c"[^>]*;height:([\d.]+)px"[^>]*>(?:<div class="tile-label">(.*?)<\/div>)?<\/div>/.exec(markup) ?? [];
            lines.push({ height: Number(height), count: label === '' ? 0 : label.includes('tile-size') ? 2 : 1 });
        }

        // The border is a pixel at the top and one at the bottom.
        expect(lines.map((l) => l.count)).toEqual(lines.map((l) => Math.min(2, Math.floor((l.height - 2) / LINE))));
        expect(new Set(lines.map((l) => l.count))).toEqual(new Set([0, 1, 2]));
    });

    it('keeps the size on the strip of a tile with tiles inside, naming it shorter when its full name and size do not fit', () => {
        const long = `Shop.${'X'.repeat(85)}`;
        const holder = { ...owner('a', null, 900), steps: [{ type: long, field: null }] } as unknown as Owner;
        setExpert(true);
        try {
            const markup = renderToStaticMarkup(<OwnerTreemap report={report([holder, owner('b', 'a', 800)], 1000, 0)} />);
            const strip = textOf(/<div class="tile-label one-line">(.*?)<\/div>/.exec(markup)?.[1] ?? '');
            // The root and the type, or the type alone, leave no room for the size, so the strip names the root alone, with its size.
            expect(strip).toBe('Shop.Cache.Items 900\u00a0bytes, 90% · 1 object');
        } finally {
            setExpert(false);
        }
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
