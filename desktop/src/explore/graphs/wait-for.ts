import type { HeldLock, LockReport } from '../../host/protocol';
import { lockCycles } from '../threads';

/** What a thread's box says under its ID. */
export type ThreadNote =
    /** The thread is in a cycle of this graph. */
    | 'in-cycle'
    /** The thread is in a cycle drawn in another graph, which threads of this one wait for. */
    | 'in-other-cycle'
    /** The waits end at the thread: it holds a lock and waits for none that records its holder. */
    | 'holds'
    /** The waits end at the thread, which waits for a lock DumpMiner could not find from its stack. */
    | 'waits-unknown'
    /** A thread on the way: what it waits for and holds is on its arrows. */
    | null;

/**
 * A box of a wait-for graph: one thread; the threads that wait for the same lock and hold none that others wait for,
 * drawn once with their IDs; or the unknown holder of a lock.
 */
export type WaitNode =
    | { readonly kind: 'thread'; readonly key: string; readonly thread: number; readonly note: ThreadNote }
    | { readonly kind: 'waiters'; readonly key: string; readonly threads: readonly number[] }
    | { readonly kind: 'no-holder'; readonly key: string };

/** An arrow from the threads that wait for a lock to its holder, labelled with the lock. */
export interface WaitEdge {
    readonly from: WaitNode;
    readonly to: WaitNode;
    readonly lock: HeldLock;
    readonly inCycle: boolean;
}

export interface Placed<T> {
    readonly item: T;
    /** Top left corner. */
    readonly x: number;
    readonly y: number;
}

export interface PlacedEdge {
    readonly edge: WaitEdge;
    /** SVG path data of the arrow's line. */
    readonly path: string;
    /** SVG points of the arrow's head. */
    readonly head: string;
    /** Center of the lock's label. */
    readonly label: { readonly x: number; readonly y: number };
}

/**
 * One drawing of threads that wait for each other: a cycle, or the waits that end at one thread or at a lock without a
 * known holder. Every arrow points from waiting threads to the holder of the lock they wait for.
 */
export interface WaitGraph {
    readonly kind: 'cycle' | 'waits';
    /** The cycle's threads in the order they wait for each other, or the thread the waits end at; empty for a lock without a known holder. */
    readonly threads: readonly number[];
    readonly nodes: readonly Placed<WaitNode>[];
    readonly edges: readonly PlacedEdge[];
    readonly width: number;
    readonly height: number;
}

export const NODE_WIDTH = 168;
export const NODE_HEIGHT = 84;
export const LABEL_WIDTH = 168;
export const LABEL_HEIGHT = 94;
const COLUMN = 200;
const GAP = 18;
const ROW = NODE_HEIGHT + 2 * GAP + LABEL_HEIGHT;
/** How far right of the boxes the line back to the first thread of a cycle runs. */
const RETURN = 100;

const threadKey = (thread: number) => `thread ${String(thread)}`;
const waitersKey = (lock: HeldLock) => `waiters ${lock.lockObject.address}`;
const noHolderKey = (lock: HeldLock) => `no holder ${lock.lockObject.address}`;

/** Where a box's column is centered. */
const center = (column: number) => COLUMN / 2 + column * COLUMN;

/**
 * The wait-for graphs of a lock report: first each cycle, then the waits that end at a thread of a cycle, at a thread
 * that waits for no lock, or at a lock without a known holder, in the order of the report's locks.
 */
export function waitForGraphs(report: Pick<LockReport, 'locks' | 'unknownWaiters'>): WaitGraph[] {
    const waitsFor = new Map<number, HeldLock>();
    const holds = new Map<number, HeldLock[]>();
    for (const lock of report.locks.items) {
        for (const waiter of lock.waiters) {
            waitsFor.set(waiter.managedThreadId, lock);
        }

        if (lock.owner !== null) {
            holds.set(lock.owner.managedThreadId, [...(holds.get(lock.owner.managedThreadId) ?? []), lock]);
        }
    }

    const cycle = lockCycles(report.locks.items).threads;
    const unknown = new Set(report.unknownWaiters.map((t) => t.managedThreadId));
    const cycles: WaitGraph[] = [];
    const placed = new Set<number>();
    for (const start of [...cycle].sort((a, b) => a - b)) {
        if (placed.has(start)) {
            continue;
        }

        const order: number[] = [];
        for (let thread: number | undefined = start; thread !== undefined && !placed.has(thread); thread = waitsFor.get(thread)?.owner?.managedThreadId) {
            placed.add(thread);
            order.push(thread);
        }

        cycles.push(cycleGraph(order, waitsFor));
    }

    // The waits that end at a thread or at a lock: each lock's waiters outside a cycle, as trees toward their ends.
    const heads: { key: string; node: WaitNode; locks: HeldLock[] }[] = [];
    const headOf = new Map<string, (typeof heads)[number]>();
    const addHead = (node: WaitNode, lock: HeldLock) => {
        const head = headOf.get(node.key) ?? { key: node.key, node, locks: [] };
        if (!headOf.has(node.key)) {
            headOf.set(node.key, head);
            heads.push(head);
        }

        head.locks.push(lock);
    };

    for (const lock of report.locks.items) {
        if (!lock.waiters.some((w) => !cycle.has(w.managedThreadId))) {
            continue;
        }

        const owner = lock.owner?.managedThreadId;
        if (owner === undefined) {
            addHead({ kind: 'no-holder', key: noHolderKey(lock) }, lock);
        } else if (cycle.has(owner)) {
            addHead({ kind: 'thread', key: threadKey(owner), thread: owner, note: 'in-other-cycle' }, lock);
        } else if (!waitsFor.has(owner)) {
            addHead({ kind: 'thread', key: threadKey(owner), thread: owner, note: unknown.has(owner) ? 'waits-unknown' : 'holds' }, lock);
        }
    }

    return [...cycles, ...heads.map((head) => treeGraph(head.node, head.locks, holds, cycle))];
}

function cycleGraph(order: readonly number[], waitsFor: ReadonlyMap<number, HeldLock>): WaitGraph {
    const nodes = order.map((thread): WaitNode => ({ kind: 'thread', key: threadKey(thread), thread, note: 'in-cycle' }));
    // One column of boxes from the left edge, with the arrow back on their right: narrow enough for a small window.
    const x = 0;
    const middle = NODE_WIDTH / 2;
    const right = x + NODE_WIDTH;
    const last = nodes.length - 1;
    const edges = nodes.flatMap((from, i): PlacedEdge[] => {
        const to = nodes[i === last ? 0 : i + 1];
        const lock = waitsFor.get(order[i] ?? -1);
        if (to === undefined || lock === undefined) {
            return [];
        }

        const edge: WaitEdge = { from, to, lock, inCycle: true };
        if (i < last) {
            return [down(edge, middle, i * ROW + NODE_HEIGHT, middle, (i + 1) * ROW)];
        }

        // Back from the last thread to the first, on the right of the boxes, labelled next to the thread that waits, as
        // the arrows down are.
        const turn = right + RETURN;
        const fromY = i * ROW + NODE_HEIGHT / 2;
        const toY = NODE_HEIGHT / 2;
        return [
            {
                edge,
                path: `M${String(right)} ${String(fromY)}H${String(turn)}V${String(toY)}H${String(right)}`,
                head: arrowLeft(right, toY),
                label: { x: turn, y: fromY },
            },
        ];
    });
    return {
        kind: 'cycle',
        threads: order,
        nodes: nodes.map((node, row) => ({ item: node, x, y: row * ROW })),
        edges,
        width: right + RETURN + LABEL_WIDTH / 2 + 4,
        // The label of the arrow back sits at the middle of the last box, and is taller than half of it.
        height: last * ROW + Math.max(NODE_HEIGHT, NODE_HEIGHT / 2 + LABEL_HEIGHT / 2 + 2),
    };
}

interface TreeNode {
    readonly node: WaitNode;
    /** The boxes of the threads that wait for a lock this box's thread holds, each with that lock. */
    readonly waiters: readonly { readonly tree: TreeNode; readonly lock: HeldLock }[];
}

function treeGraph(headNode: WaitNode, headLocks: readonly HeldLock[], holds: ReadonlyMap<number, readonly HeldLock[]>, cycle: ReadonlySet<number>): WaitGraph {
    const waitersOf = (locks: readonly HeldLock[]): TreeNode['waiters'] =>
        locks.flatMap((lock) => {
            const outside = lock.waiters.map((w) => w.managedThreadId).filter((id) => !cycle.has(id));
            const plain = outside.filter((id) => !holds.has(id));
            return [
                ...outside
                    .filter((id) => holds.has(id))
                    .map((thread) => ({
                        tree: { node: { kind: 'thread', key: threadKey(thread), thread, note: null } as const, waiters: waitersOf(holds.get(thread) ?? []) },
                        lock,
                    })),
                ...(plain.length === 0 ? [] : [{ tree: { node: { kind: 'waiters', key: waitersKey(lock), threads: plain } as const, waiters: [] }, lock }]),
            ];
        });
    const root: TreeNode = { node: headNode, waiters: waitersOf(headLocks) };

    const depth = (tree: TreeNode): number => 1 + Math.max(0, ...tree.waiters.map((w) => depth(w.tree)));
    const rows = depth(root);
    const nodes: Placed<WaitNode>[] = [];
    const edges: PlacedEdge[] = [];
    let leaves = 0;
    // Each box over the middle of the boxes that wait for it; the head at the bottom.
    const place = (tree: TreeNode, level: number): number => {
        const columns = tree.waiters.map((w) => place(w.tree, level + 1));
        const column = columns.length === 0 ? leaves++ : ((columns[0] ?? 0) + (columns.at(-1) ?? 0)) / 2;
        nodes.push({ item: tree.node, x: center(column) - NODE_WIDTH / 2, y: (rows - 1 - level) * ROW });
        const top = (rows - 2 - level) * ROW;
        tree.waiters.forEach(({ tree: waiter, lock }, i) => {
            const edge: WaitEdge = { from: waiter.node, to: tree.node, lock, inCycle: false };
            edges.push(down(edge, center(columns[i] ?? column), top + NODE_HEIGHT, center(column), top + ROW));
        });
        return column;
    };
    place(root, 0);
    return {
        kind: 'waits',
        threads: headNode.kind === 'thread' ? [headNode.thread] : [],
        // Waiting threads first, as the arrows read.
        nodes: nodes.sort((a, b) => a.y - b.y || a.x - b.x),
        edges: edges.sort((a, b) => a.label.y - b.label.y || a.label.x - b.label.x),
        width: Math.max(1, leaves) * COLUMN,
        height: (rows - 1) * ROW + NODE_HEIGHT,
    };
}

/** An arrow down from under one box to the top of another, with its label under the first box. */
function down(edge: WaitEdge, fromX: number, fromY: number, toX: number, toY: number): PlacedEdge {
    const turn = toY - GAP / 2;
    const path =
        fromX === toX
            ? `M${String(fromX)} ${String(fromY)}V${String(toY)}`
            : `M${String(fromX)} ${String(fromY)}V${String(turn)}H${String(toX)}V${String(toY)}`;
    return { edge, path, head: arrowDown(toX, toY), label: { x: fromX, y: fromY + GAP + LABEL_HEIGHT / 2 } };
}

const arrowDown = (x: number, y: number) => `${String(x - 5)},${String(y - 8)} ${String(x + 5)},${String(y - 8)} ${String(x)},${String(y)}`;

const arrowLeft = (x: number, y: number) => `${String(x + 8)},${String(y - 5)} ${String(x + 8)},${String(y + 5)} ${String(x)},${String(y)}`;

/** The threads a box stands for. */
export const threadsOf = (node: WaitNode): readonly number[] => (node.kind === 'thread' ? [node.thread] : node.kind === 'waiters' ? node.threads : []);
