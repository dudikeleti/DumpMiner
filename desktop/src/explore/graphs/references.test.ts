import { describe, expect, it } from 'vitest';
import type { ObjectReport, ReferrerReport, RootPathReport } from '../../host/protocol';
import {
    hiddenColumns,
    MIN_NODE_WIDTH,
    moreKey,
    NODE_HEIGHT,
    NODE_WIDTH,
    objectKey,
    referenceGraph,
    referencesOf,
    rootKey,
    scrollToEnd,
    type RefGraph,
} from './references';

const target = { address: '0x100', type: 'Shop.Widget' };

const step = (address: string, type: string, field: string | null) => ({ address, type, field });

function roots(paths: { root: string; steps: ReturnType<typeof step>[]; length?: number; omittedAfter?: number | null }[]): RootPathReport {
    return {
        roots: {
            total: paths.length,
            truncated: false,
            items: paths.map((p) => ({
                root: { kind: 'static-field', name: p.root },
                length: p.length ?? p.steps.length,
                steps: p.steps,
                omittedAfter: p.omittedAfter ?? null,
                signature: 'sig',
            })),
        },
    } as unknown as RootPathReport;
}

const referrers = (
    items: { address: string; type: string; kind: string; field: string | null; index: number | null }[],
    total = items.length,
    rootNames: string[] = [],
) =>
    ({
        roots: rootNames.map((name) => ({ kind: 'static-field', name })),
        referrers: { total, items },
    }) as unknown as ReferrerReport;

const object = (fields: { name: string; address: string | null; objectType: string | null }[], elements: unknown[] | null = null, truncated = false) =>
    ({
        fields: fields.map((f) => ({ ...f, kind: 'reference' })),
        elements: elements === null ? null : { elementType: null, total: elements.length, skip: 0, truncated, items: elements },
    }) as unknown as ObjectReport;

const edges = (graph: RefGraph) => graph.edges.map(({ edge }) => `${edge.from} > ${edge.to}${edge.label === null ? '' : ` ${edge.label}`}`);
const column = (graph: RefGraph, key: string) => graph.nodes.find((n) => n.key === key)?.column;

function overlaps(graph: RefGraph): boolean {
    return graph.nodes.some((a, i) =>
        graph.nodes.some((b, j) => i < j && a.x < b.x + graph.nodeWidth && b.x < a.x + graph.nodeWidth && a.y < b.y + NODE_HEIGHT && b.y < a.y + NODE_HEIGHT),
    );
}

describe('referenceGraph', () => {
    it('draws a chain from a root to the object, the root leftmost and each step one column nearer', () => {
        const graph = referenceGraph(
            target,
            roots([
                {
                    root: 'Shop.Feed.Changed',
                    steps: [step('0x1', 'System.EventHandler', null), step('0x2', 'System.Object[]', '_invocationList'), step('0x100', 'Shop.Widget', '[3]')],
                },
            ]),
            [],
        );
        expect(edges(graph)).toEqual([
            `${rootKey('static-field', 'Shop.Feed.Changed')} > ${objectKey('0x1')}`,
            `${objectKey('0x1')} > ${objectKey('0x2')} ._invocationList`,
            `${objectKey('0x2')} > ${objectKey('0x100')} [3]`,
        ]);
        expect([rootKey('static-field', 'Shop.Feed.Changed'), objectKey('0x1'), objectKey('0x2'), objectKey('0x100')].map((k) => column(graph, k))).toEqual([
            -3, -2, -1, 0,
        ]);
        expect(overlaps(graph)).toBe(false);
    });

    it('stands one box for the steps a chain leaves out', () => {
        const graph = referenceGraph(
            target,
            roots([
                {
                    root: 'Shop.Cache.All',
                    steps: [step('0x1', 'A', null), step('0x2', 'B', 'next'), step('0x100', 'Shop.Widget', 'value')],
                    length: 10,
                    omittedAfter: 1,
                },
            ]),
            [],
        );
        expect(edges(graph)).toContain(`${objectKey('0x1')} > left out 0`);
        expect(edges(graph)).toContain(`left out 0 > ${objectKey('0x2')} .next`);
        expect(graph.nodes.find((n) => n.kind === 'left-out')).toMatchObject({ objects: 7, column: -2 });
        expect(column(graph, objectKey('0x1'))).toBe(-3);
    });

    it('opens an object to what references it: roots, referrers labelled by field or element, and a box for the rest', () => {
        const graph = referenceGraph(target, null, [
            {
                address: '0x100',
                way: 'referrers',
                report: referrers(
                    [
                        { address: '0x5', type: 'Shop.Owner', kind: 'field', field: 'Widget', index: null },
                        { address: '0x6', type: 'Shop.Entry[]', kind: 'element', field: 'value', index: 4 },
                        { address: '0x7', type: 'System.Object[]', kind: 'element', field: null, index: 2 },
                        { address: '0x8', type: 'Shop.Key', kind: 'dependent-handle', field: null, index: null },
                        { address: '0x9', type: 'Continuation_1', kind: 'field', field: null, index: null },
                    ],
                    30,
                    ['Shop.Registry.Last'],
                ),
            },
        ]);
        expect(edges(graph)).toEqual([
            `${rootKey('static-field', 'Shop.Registry.Last')} > ${objectKey('0x100')}`,
            `${objectKey('0x5')} > ${objectKey('0x100')} .Widget`,
            `${objectKey('0x6')} > ${objectKey('0x100')} [4].value`,
            `${objectKey('0x7')} > ${objectKey('0x100')} [2]`,
            `${objectKey('0x8')} > ${objectKey('0x100')} dependent handle`,
            `${objectKey('0x9')} > ${objectKey('0x100')}`,
            `${moreKey('0x100', 'referrers')} > ${objectKey('0x100')}`,
        ]);
        expect(graph.nodes.find((n) => n.kind === 'more')).toMatchObject({ total: 25, column: -1 });
        expect(overlaps(graph)).toBe(false);
    });

    it('opens an object to what it references, each object once, with a box for the rest or for elements not read', () => {
        const report = object(
            [
                { name: '_a', address: '0x11', objectType: 'A' },
                { name: '_none', address: null, objectType: null },
                { name: '_again', address: '0x11', objectType: 'A' },
            ],
            [
                { index: 0, kind: 'reference', address: '0x12', objectType: 'B', fields: null },
                { index: 1, kind: 'struct', address: null, objectType: null, fields: [{ name: 'key', kind: 'reference', address: '0x13', objectType: 'C' }] },
            ],
        );
        expect(referencesOf(report)).toEqual([
            { address: '0x11', type: 'A', label: '._a' },
            { address: '0x12', type: 'B', label: '[0]' },
            { address: '0x13', type: 'C', label: '[1].key' },
        ]);
        const two = referenceGraph(target, null, [{ address: '0x100', way: 'references', report, shown: 2 }]);
        expect(edges(two)).toEqual([
            `${objectKey('0x100')} > ${objectKey('0x11')} ._a`,
            `${objectKey('0x100')} > ${objectKey('0x12')} [0]`,
            `${objectKey('0x100')} > ${moreKey('0x100', 'references')}`,
        ]);
        expect(two.nodes.find((n) => n.kind === 'more')).toMatchObject({ total: 1, column: 1 });
        const unread = referenceGraph(target, null, [{ address: '0x100', way: 'references', report: object([], [], true), shown: 20 }]);
        expect(unread.nodes.find((n) => n.kind === 'more')).toMatchObject({ total: null });
    });

    it('opens objects drawn to what they reference in turn, and forgets what was opened from an object no longer drawn', () => {
        const opened = [
            {
                address: '0x100',
                way: 'referrers' as const,
                report: referrers([{ address: '0x5', type: 'Shop.Owner', kind: 'field', field: 'Widget', index: null }]),
            },
            {
                address: '0x5',
                way: 'referrers' as const,
                report: referrers([{ address: '0x4', type: 'Shop.Root', kind: 'field', field: 'Owner', index: null }]),
            },
        ];
        const graph = referenceGraph(target, null, opened);
        expect(column(graph, objectKey('0x4'))).toBe(-2);
        expect(referenceGraph(target, null, opened.slice(1)).nodes.map((n) => n.key)).toEqual([objectKey('0x100')]);
    });

    it('names a step of a chain by the element a referrer names when the chain does not', () => {
        const graph = referenceGraph(target, roots([{ root: 'Shop.All', steps: [step('0x2', 'Shop.Entry[]', null), step('0x100', 'Shop.Widget', null)] }]), [
            { address: '0x100', way: 'referrers', report: referrers([{ address: '0x2', type: 'Shop.Entry[]', kind: 'element', field: 'value', index: 0 }]) },
        ]);
        expect(edges(graph)).toContain(`${objectKey('0x2')} > ${objectKey('0x100')} [0].value`);
    });
});

describe('hiddenColumns', () => {
    const graph = referenceGraph(
        target,
        roots([
            {
                root: 'Shop.Feed.Changed',
                steps: [step('0x1', 'System.EventHandler', null), step('0x2', 'System.Object[]', '_invocationList'), step('0x100', 'Shop.Widget', '[3]')],
            },
        ]),
        [],
    );
    const xs = [...new Set(graph.nodes.map((n) => n.x))].sort((a, b) => a - b);

    it('counts nothing when the whole graph is in view', () => {
        expect(hiddenColumns(graph, 0, graph.width)).toMatchObject({ left: 0, right: 0, roots: false, leftNodes: [], rightNodes: [] });
    });

    it('counts a column cut by either edge of the view as hidden, says when the roots are out of view, and names the boxes of a lone column', () => {
        const [, second = 0, third = 0] = xs;
        const cut = hiddenColumns(graph, second, third - second + graph.nodeWidth);
        expect(cut).toMatchObject({ left: 1, right: 1, roots: true });
        expect(cut.leftNodes.map((n) => n.key)).toEqual([rootKey('static-field', 'Shop.Feed.Changed')]);
        expect(cut.rightNodes.map((n) => n.kind)).toEqual(['object']);
        const two = hiddenColumns(graph, second + 10, third - second + graph.nodeWidth);
        expect(two).toMatchObject({ left: 2, right: 1, roots: true, leftNodes: [] });
    });
});

describe('scrollToEnd', () => {
    // A root, two objects on the way and the target, which references one object of its own.
    const graph = referenceGraph(
        target,
        roots([
            {
                root: 'Shop.Feed.Changed',
                steps: [step('0x1', 'System.EventHandler', null), step('0x2', 'System.Object[]', '_invocationList'), step('0x100', 'Shop.Widget', '[3]')],
            },
        ]),
        [{ address: '0x100', way: 'references', shown: 10, report: object([{ name: '_buffer', address: '0x200', objectType: 'System.Byte[]' }]) }],
    );
    const at = (key: string) => graph.nodes.find((n) => n.key === key)?.x ?? NaN;

    const [box, end] = [at(objectKey('0x100')), at(objectKey('0x200')) + graph.nodeWidth];

    it('shows the chains from their start, where the root is, whenever the object fits in the view from there', () => {
        expect(box).toBeGreaterThan(0);
        expect(scrollToEnd(graph, objectKey('0x100'), end + 8)).toBe(0);
        expect(scrollToEnd(graph, objectKey('0x100'), box + graph.nodeWidth + 8)).toBe(0);
    });

    it('ends the view at the column of what the object references when the object lies beyond the view from the start', () => {
        const view = end - box + 8;
        expect(view).toBeLessThan(box + graph.nodeWidth + 8);
        expect(scrollToEnd(graph, objectKey('0x100'), view)).toBe(box);
    });

    it('ends the view at the object when the column after it does not fit beside it', () => {
        const view = graph.nodeWidth + 10;
        expect(scrollToEnd(graph, objectKey('0x100'), view)).toBe(box + graph.nodeWidth - view + 8);
    });
});

describe('the width of a graph', () => {
    // A root, a handler, its array of handlers ('._invocationList', a long label) and the target ('[3]', a short one).
    const chain = roots([
        {
            root: 'Shop.Feed.Changed',
            steps: [step('0x1', 'System.EventHandler', null), step('0x2', 'System.Object[]', '_invocationList'), step('0x100', 'Shop.Widget', '[3]')],
        },
    ]);
    const xs = (graph: RefGraph) => [...new Set(graph.nodes.map((n) => n.x))].sort((a, b) => a - b);
    const gaps = (graph: RefGraph) => xs(graph).flatMap((x, i, all) => (i === 0 ? [] : [x - (all[i - 1] ?? 0) - graph.nodeWidth]));

    it('gives each gap between columns the width of the longest label in it, within a narrowest and a widest gap', () => {
        const graph = referenceGraph(target, chain, []);
        expect(graph.nodeWidth).toBe(NODE_WIDTH);
        // The root's arrow has no label; '._invocationList' is longer than the widest gap; '[3]' is shorter than the narrowest.
        expect(gaps(graph)).toEqual([56, 112, 56]);
        expect(graph.width).toBe(4 * NODE_WIDTH + 56 + 112 + 56);
        const labels = graph.edges.flatMap(({ edge, label }) => (label === null ? [] : [[edge.label, label.width]]));
        expect(labels).toEqual([
            ['._invocationList', 104],
            ['[3]', 48],
        ]);
    });

    it('narrows the boxes so that the graph fits its room, down to the narrowest box that holds a type name', () => {
        const wide = referenceGraph(target, chain, []);
        const room = wide.width - 40;
        const fitted = referenceGraph(target, chain, [], room);
        expect(fitted.nodeWidth).toBe(NODE_WIDTH - 10);
        expect(fitted.width).toBeLessThanOrEqual(room);
        expect(gaps(fitted)).toEqual(gaps(wide));
        expect(overlaps(fitted)).toBe(false);
        expect(referenceGraph(target, chain, [], 300).nodeWidth).toBe(MIN_NODE_WIDTH);
        expect(referenceGraph(target, chain, [], wide.width + 500).nodeWidth).toBe(NODE_WIDTH);
    });
});
