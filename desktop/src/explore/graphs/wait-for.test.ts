import { describe, expect, it } from 'vitest';
import type { HeldLock } from '../../host/protocol';
import { LABEL_HEIGHT, LABEL_WIDTH, NODE_HEIGHT, NODE_WIDTH, threadsOf, waitForGraphs, type WaitGraph } from './wait-for';

const thread = (id: number) => ({ managedThreadId: id, osThreadId: 1000 + id });

const lock = (address: string, owner: number | null, waiters: readonly number[]): HeldLock => ({
    lockObject: { address, type: 'Shop.Account' },
    kind: 'threading-lock',
    owner: owner === null ? null : thread(owner),
    waiters: waiters.map(thread),
    state: null,
});

/** Every lock of a dump, as a report lists them when none is left out. */
const whole = (locks: readonly HeldLock[]) => ({ total: locks.length, skip: 0, truncated: false, items: [...locks] });

/** Each arrow as waiting threads, lock and holder, as the page's labels carry them. */
const arrows = (graph: WaitGraph) =>
    graph.edges.map(({ edge }) => [threadsOf(edge.from).join(' '), edge.lock.lockObject.address, threadsOf(edge.to).join(' ')]);

/** Whether two boxes of a graph cover the same space. */
function overlaps(graph: WaitGraph): boolean {
    const boxes = [
        ...graph.nodes.map((n) => ({ x: n.x, y: n.y, w: NODE_WIDTH, h: NODE_HEIGHT })),
        ...graph.edges.map((e) => ({ x: e.label.x - LABEL_WIDTH / 2, y: e.label.y - LABEL_HEIGHT / 2, w: LABEL_WIDTH, h: LABEL_HEIGHT })),
    ];
    return boxes.some((a, i) => boxes.some((b, j) => i < j && a.x < b.x + b.w && b.x < a.x + a.w && a.y < b.y + b.h && b.y < a.y + a.h));
}

/** Whether every box lies inside the graph's size. */
const inside = (graph: WaitGraph) =>
    graph.nodes.every((n) => n.x >= 0 && n.y >= 0 && n.x + NODE_WIDTH <= graph.width && n.y + NODE_HEIGHT <= graph.height) &&
    graph.edges.every(
        (e) =>
            e.label.x - LABEL_WIDTH / 2 >= 0 &&
            e.label.x + LABEL_WIDTH / 2 <= graph.width &&
            e.label.y - LABEL_HEIGHT / 2 >= 0 &&
            e.label.y + LABEL_HEIGHT / 2 <= graph.height,
    );

describe('waitForGraphs', () => {
    it('draws two threads that wait for each other as one loop, from the lowest thread', () => {
        const graphs = waitForGraphs({ locks: whole([lock('0xb', 5, [4]), lock('0xa', 4, [5])]), unknownWaiters: [] });
        expect(graphs).toHaveLength(1);
        const [cycle] = graphs as [WaitGraph];
        expect(cycle.kind).toBe('cycle');
        expect(cycle.threads).toEqual([4, 5]);
        expect(arrows(cycle)).toEqual([
            ['4', '0xb', '5'],
            ['5', '0xa', '4'],
        ]);
        expect(cycle.edges.every((e) => e.edge.inCycle)).toBe(true);
        expect(cycle.nodes.map((n) => n.item.kind === 'thread' && n.item.note)).toEqual(['in-cycle', 'in-cycle']);
        expect(overlaps(cycle)).toBe(false);
        expect(inside(cycle)).toBe(true);
        // Narrow enough for a window 400 pixels wide.
        expect(cycle.width).toBeLessThan(360);
    });

    it('follows a cycle of three in the order the threads wait', () => {
        const [cycle] = waitForGraphs({ locks: whole([lock('0x1', 5, [4]), lock('0x2', 6, [5]), lock('0x3', 4, [6])]), unknownWaiters: [] }) as [WaitGraph];
        expect(cycle.threads).toEqual([4, 5, 6]);
        expect(arrows(cycle)).toEqual([
            ['4', '0x1', '5'],
            ['5', '0x2', '6'],
            ['6', '0x3', '4'],
        ]);
        expect(overlaps(cycle)).toBe(false);
    });

    it('draws the threads that wait for a lock and hold none in one box, over the thread that holds it', () => {
        const graphs = waitForGraphs({ locks: whole([lock('0xw', 4, [5, 6, 7, 8, 9, 10])]), unknownWaiters: [] });
        expect(graphs).toHaveLength(1);
        const [waits] = graphs as [WaitGraph];
        expect(waits.kind).toBe('waits');
        expect(waits.threads).toEqual([4]);
        expect(arrows(waits)).toEqual([['5 6 7 8 9 10', '0xw', '4']]);
        expect(waits.nodes.map((n) => n.item.kind)).toEqual(['waiters', 'thread']);
        expect(waits.nodes.find((n) => n.item.kind === 'thread')?.item).toMatchObject({ note: 'holds' });
        expect(waits.edges[0]?.edge.inCycle).toBe(false);
    });

    it('draws a chain of waits as a tree toward the thread it ends at, with a thread that holds a lock in its own box', () => {
        // 7 and 8 wait for 6, which waits for 5 together with 9; 5 waits for nothing.
        const graphs = waitForGraphs({ locks: whole([lock('0x5', 5, [6, 9]), lock('0x6', 6, [7, 8])]), unknownWaiters: [] });
        expect(graphs).toHaveLength(1);
        const [tree] = graphs as [WaitGraph];
        expect(tree.threads).toEqual([5]);
        expect(arrows(tree).sort()).toEqual(
            [
                ['6', '0x5', '5'],
                ['9', '0x5', '5'],
                ['7 8', '0x6', '6'],
            ].sort(),
        );
        const y = (threads: string) => tree.nodes.find((n) => threadsOf(n.item).join(' ') === threads)?.y ?? -1;
        expect(y('7 8')).toBeLessThan(y('6'));
        expect(y('6')).toBeLessThan(y('5'));
        expect(y('9')).toBe(y('6'));
        expect(overlaps(tree)).toBe(false);
        expect(inside(tree)).toBe(true);
    });

    it('draws the other waiters of a lock in a cycle as their own graph, ending at the thread in the cycle', () => {
        const graphs = waitForGraphs({ locks: whole([lock('0xb', 5, [4, 11, 12]), lock('0xa', 4, [5])]), unknownWaiters: [] });
        expect(graphs.map((g) => g.kind)).toEqual(['cycle', 'waits']);
        const [cycle, waits] = graphs as [WaitGraph, WaitGraph];
        expect(arrows(cycle)).toEqual([
            ['4', '0xb', '5'],
            ['5', '0xa', '4'],
        ]);
        expect(arrows(waits)).toEqual([['11 12', '0xb', '5']]);
        expect(waits.nodes.find((n) => n.item.kind === 'thread')?.item).toMatchObject({ thread: 5, note: 'in-other-cycle' });
    });

    it('ends waits at a box for a lock without a known holder, and says when the holder waits for a lock not found', () => {
        const graphs = waitForGraphs({ locks: whole([lock('0xn', null, [3]), lock('0xu', 7, [8])]), unknownWaiters: [thread(7)] });
        expect(graphs.map((g) => arrows(g))).toEqual([[['3', '0xn', '']], [['8', '0xu', '7']]]);
        expect(graphs[0]?.nodes.map((n) => n.item.kind)).toEqual(['waiters', 'no-holder']);
        expect(graphs[0]?.threads).toEqual([]);
        expect(graphs[1]?.nodes.find((n) => n.item.kind === 'thread')?.item).toMatchObject({ note: 'waits-unknown' });
    });

    it('draws every lock and every waiting thread exactly once, outside the head of a graph', () => {
        const locks = [lock('0xb', 5, [4, 11]), lock('0xa', 4, [5]), lock('0xc', 11, [20, 21]), lock('0xd', 30, [31]), lock('0xe', null, [40, 41])];
        const graphs = waitForGraphs({ locks: whole(locks), unknownWaiters: [] });
        const drawn = graphs.flatMap((g) => g.edges.flatMap(({ edge }) => threadsOf(edge.from).map((t) => `${String(t)} ${edge.lock.lockObject.address}`)));
        const expected = locks.flatMap((l) => l.waiters.map((w) => `${String(w.managedThreadId)} ${l.lockObject.address}`));
        expect(drawn.sort()).toEqual(expected.sort());
        for (const graph of graphs) {
            expect(overlaps(graph)).toBe(false);
        }
    });
});
