import type { ObjectReport, ReferrerReport, RootPathReport } from '../../host/protocol';

/** A box of a reference graph. */
export type RefNode =
    | { readonly kind: 'object'; readonly key: string; readonly address: string; readonly type: string }
    | { readonly kind: 'root'; readonly key: string; readonly rootKind: string; readonly name: string }
    /** Objects of a chain from a root that the chain leaves out. */
    | { readonly kind: 'left-out'; readonly key: string; readonly objects: number }
    /** The referrers, or the references, of an object that are not drawn yet; total null when not known. */
    | { readonly kind: 'more'; readonly key: string; readonly of: string; readonly way: Way; readonly total: number | null };

/** Which way from an object a graph was opened: to the objects and roots that reference it, or to the objects it references. */
export type Way = 'referrers' | 'references';

/** A reference: the object or root that holds it, the object held, and where the holder holds it. */
export interface RefEdge {
    readonly from: string;
    readonly to: string;
    /** `.field`, `[index]`, `[index].field` or `dependent handle`; null when a root or a left-out chain holds it. */
    readonly label: string | null;
}

/** What a graph has been opened to so far, with the answer for each. */
export type Opened =
    | { readonly address: string; readonly way: 'referrers'; readonly report: ReferrerReport }
    | { readonly address: string; readonly way: 'references'; readonly report: ObjectReport; readonly shown: number };

export interface RefGraph {
    readonly nodes: readonly (RefNode & { readonly x: number; readonly y: number; readonly column: number })[];
    readonly edges: readonly PlacedRef[];
    readonly width: number;
    readonly height: number;
    /** The width of every box: NODE_WIDTH, or less, down to MIN_NODE_WIDTH, when that makes the graph fit its room. */
    readonly nodeWidth: number;
}

export interface PlacedRef {
    readonly edge: RefEdge;
    readonly path: string;
    readonly head: string;
    /** Where the label sits: its box's left, top and width, and which end of the line it is next to. */
    readonly label: { readonly x: number; readonly y: number; readonly width: number; readonly align: 'start' | 'end' } | null;
}

export const NODE_WIDTH = 184;
/** The narrowest box that still holds a type name such as System.EventHandler<System.Decimal> in two lines. */
export const MIN_NODE_WIDTH = 160;
export const NODE_HEIGHT = 64;
/** The widest gap between two columns, and the narrowest, for arrows that carry no label. */
const GAP = 112;
const MIN_GAP = 56;
/** The width of a character of a label (0.75rem of IBM Plex Mono, at the page's 15px rem), and the room around a label. */
const LABEL_CHAR = 6.75;
const LABEL_ROOM = 16;
const ROW = NODE_HEIGHT + 18;
const LABEL_HEIGHT = 18;
/** Room above the boxes for the arc of a reference back to a box. */
const TOP = 20;

/**
 * How many columns of a graph wider than its view lie, wholly or partly, outside it on each side, whether a root is
 * among those on the left, and what the boxes of a side hold when they all lie in one column.
 */
export function hiddenColumns(
    graph: Pick<RefGraph, 'nodes' | 'nodeWidth'>,
    scrollLeft: number,
    viewWidth: number,
): { readonly left: number; readonly right: number; readonly roots: boolean; readonly leftNodes: readonly RefNode[]; readonly rightNodes: readonly RefNode[] } {
    const columns = [...new Set(graph.nodes.map((node) => node.x))];
    const leftOf = (x: number) => x < scrollLeft - 1;
    const rightOf = (x: number) => x + graph.nodeWidth > scrollLeft + viewWidth + 1;
    const left = columns.filter(leftOf);
    const right = columns.filter(rightOf);
    return {
        left: left.length,
        right: right.length,
        roots: graph.nodes.some((node) => node.kind === 'root' && leftOf(node.x)),
        leftNodes: left.length === 1 ? graph.nodes.filter((node) => leftOf(node.x)) : [],
        rightNodes: right.length === 1 ? graph.nodes.filter((node) => rightOf(node.x)) : [],
    };
}

/**
 * Where to scroll a graph wider than its view so that the chains that lead to a box show from their start, where the
 * roots are, as far as the box. Only when the box lies beyond the view from the start does the view end at the box, with
 * the column after it, the objects it references, when there is room for both.
 */
export function scrollToEnd(graph: Pick<RefGraph, 'nodes' | 'nodeWidth'>, key: string, viewWidth: number): number | null {
    const box = graph.nodes.find((node) => node.key === key);
    if (box === undefined) {
        return null;
    }

    const right = box.x + graph.nodeWidth;
    const next = Math.min(...graph.nodes.filter((node) => node.x > box.x).map((node) => node.x));
    const after = next + graph.nodeWidth;
    const end = right + 8 > viewWidth && Number.isFinite(next) && after - box.x + 8 <= viewWidth ? after : right;
    return Math.max(0, end - viewWidth + 8);
}

export const objectKey = (address: string) => `object ${address}`;
export const rootKey = (kind: string, name: string) => `root ${kind} ${name}`;
export const moreKey = (address: string, way: Way) => `more ${way} ${address}`;

/** How a referrer holds the object, as an edge's label says it. */
function referrerLabel(item: NonNullable<ReferrerReport['referrers']>['items'][number]): string | null {
    if (item.kind === 'dependent-handle') {
        return 'dependent handle';
    }

    const index = item.index === null ? '' : `[${String(item.index)}]`;
    return item.field === null ? (index === '' ? null : index) : `${index}.${item.field}`;
}

/** The references an object report lists, each with where the object holds it; the same object once, by its first. */
export function referencesOf(report: ObjectReport): { address: string; type: string; label: string }[] {
    const found: { address: string; type: string; label: string }[] = [];
    const seen = new Set<string>();
    const add = (address: string | null, type: string | null, label: string) => {
        if (address !== null && !seen.has(address)) {
            seen.add(address);
            found.push({ address, type: type ?? 'unknown type', label });
        }
    };
    for (const field of report.fields ?? []) {
        if (field.kind === 'reference') {
            add(field.address, field.objectType, `.${field.name}`);
        }
    }

    for (const element of report.elements?.items ?? []) {
        const index = `[${String(element.index)}]`;
        if (element.kind === 'reference') {
            add(element.address, element.objectType, index);
        }

        for (const field of element.fields ?? []) {
            if (field.kind === 'reference') {
                add(field.address, field.objectType, `${index}.${field.name}`);
            }
        }
    }

    return found;
}

/**
 * The graph around an object: the chains from the roots that reach it, when searched, and each object opened to its
 * referrers or references, in the order opened. Columns are steps of reference: what references the object is to its
 * left, what it references to its right; a box is drawn once, in the column it was first reached in.
 */
/**
 * The boxes and arrows of a graph. Each gap between two columns is as wide as the longest label it holds; when the
 * graph is still wider than `room`, the width the page can give it, its boxes narrow so that it fits.
 */
export function referenceGraph(
    target: { address: string; type: string },
    roots: RootPathReport | null,
    opened: readonly Opened[],
    room = Number.POSITIVE_INFINITY,
): RefGraph {
    const columns = new Map<string, number>();
    const nodes = new Map<string, RefNode>();
    const edges: RefEdge[] = [];
    const add = (node: RefNode, column: number) => {
        if (!nodes.has(node.key)) {
            nodes.set(node.key, node);
            columns.set(node.key, column);
        }
    };
    const link = (from: string, to: string, label: string | null) => {
        const known = edges.findIndex((e) => e.from === from && e.to === to);
        if (known < 0 && from !== to) {
            edges.push({ from, to, label });
        } else if (known >= 0 && edges[known]?.label === null && label !== null) {
            // A chain from a root names no array element; the referrers of the object do.
            edges[known] = { from, to, label };
        }
    };

    add({ kind: 'object', key: objectKey(target.address), address: target.address, type: target.type }, 0);
    (roots?.roots?.items ?? []).forEach((path, p) => {
        const steps = path.steps;
        const cut = path.omittedAfter !== null && path.length > steps.length ? path.omittedAfter : null;
        // Steps after the left-out ones are nearer the object; the left-out ones take one column between.
        const column = (i: number) => -(steps.length - 1 - i) - (cut !== null && i < cut ? 1 : 0);
        steps.forEach((step, i) => add({ kind: 'object', key: objectKey(step.address), address: step.address, type: step.type }, column(i)));
        const root = rootKey(path.root.kind, path.root.name);
        add({ kind: 'root', key: root, rootKind: path.root.kind, name: path.root.name }, column(0) - 1);
        const first = steps[0];
        if (first !== undefined) {
            link(root, objectKey(first.address), null);
        }

        for (let i = 1; i < steps.length; i++) {
            const [holder, held] = [steps[i - 1], steps[i]];
            if (holder === undefined || held === undefined) {
                continue;
            }

            const label = held.field === null ? null : held.field.startsWith('[') ? held.field : `.${held.field}`;
            if (i === cut) {
                const leftOut = `left out ${String(p)}`;
                add({ kind: 'left-out', key: leftOut, objects: path.length - steps.length }, column(i) - 1);
                link(objectKey(holder.address), leftOut, null);
                link(leftOut, objectKey(held.address), label);
            } else {
                link(objectKey(holder.address), objectKey(held.address), label);
            }
        }
    });

    for (const open of opened) {
        const at = objectKey(open.address);
        const column = columns.get(at);
        if (column === undefined) {
            continue;
        }

        if (open.way === 'referrers') {
            for (const root of open.report.roots ?? []) {
                const key = rootKey(root.kind, root.name);
                add({ kind: 'root', key, rootKind: root.kind, name: root.name }, column - 1);
                link(key, at, null);
            }

            const list = open.report.referrers;
            for (const item of list?.items ?? []) {
                add({ kind: 'object', key: objectKey(item.address), address: item.address, type: item.type }, column - 1);
                link(objectKey(item.address), at, referrerLabel(item));
            }

            if (list !== null && list.items.length < list.total) {
                add(
                    { kind: 'more', key: moreKey(open.address, 'referrers'), of: open.address, way: 'referrers', total: list.total - list.items.length },
                    column - 1,
                );
                link(moreKey(open.address, 'referrers'), at, null);
            }
        } else {
            const all = referencesOf(open.report);
            for (const reference of all.slice(0, open.shown)) {
                add({ kind: 'object', key: objectKey(reference.address), address: reference.address, type: reference.type }, column + 1);
                link(at, objectKey(reference.address), reference.label);
            }

            const truncated = open.report.elements?.truncated === true;
            if (all.length > open.shown || truncated) {
                add(
                    {
                        kind: 'more',
                        key: moreKey(open.address, 'references'),
                        of: open.address,
                        way: 'references',
                        total: truncated ? null : all.length - open.shown,
                    },
                    column + 1,
                );
                link(at, moreKey(open.address, 'references'), null);
            }
        }
    }

    return layout(nodes, columns, edges, room);
}

/** The column whose gap to the next column holds an arrow's label, or null when the arrow has none. */
function labelGap(edge: RefEdge, from: number, to: number): number | null {
    if (edge.label === null || to <= from) {
        return null;
    }

    // The label sits by the box away from the object, where the fan of a box's referrers or references spreads.
    return to <= 0 ? from : to - 1;
}

function layout(nodes: ReadonlyMap<string, RefNode>, columns: ReadonlyMap<string, number>, edges: readonly RefEdge[], room: number): RefGraph {
    const byColumn = new Map<number, string[]>();
    for (const [key, column] of columns) {
        byColumn.set(column, [...(byColumn.get(column) ?? []), key]);
    }

    const all = [...byColumn.keys()];
    const first = Math.min(...all);
    const last = Math.max(...all);
    // Outward from the object, each box in a column at the mean height of the boxes it links to nearer the object.
    const order = new Map<string, number>();
    for (const key of byColumn.get(0) ?? []) {
        order.set(key, order.size);
    }

    const sortColumn = (column: number, toward: number) => {
        const keys = byColumn.get(column) ?? [];
        const rank = (key: string) => {
            const near = edges
                .filter((e) => (e.from === key && columns.get(e.to) === toward) || (e.to === key && columns.get(e.from) === toward))
                .map((e) => order.get(e.from === key ? e.to : e.from) ?? 0);
            return near.length === 0 ? Number.MAX_SAFE_INTEGER : near.reduce((a, b) => a + b, 0) / near.length;
        };
        const ranks = new Map(keys.map((key) => [key, rank(key)]));
        const sorted = keys.map((key, i) => ({ key, i })).sort((a, b) => (ranks.get(a.key) ?? 0) - (ranks.get(b.key) ?? 0) || a.i - b.i);
        sorted.forEach(({ key }, i) => order.set(key, i));
        byColumn.set(
            column,
            sorted.map((s) => s.key),
        );
    };
    for (let column = -1; column >= first; column--) {
        sortColumn(column, column + 1);
    }

    for (let column = 1; column <= last; column++) {
        sortColumn(column, column - 1);
    }

    const gaps = new Map<number, number>();
    for (let column = first; column < last; column++) {
        gaps.set(column, MIN_GAP);
    }

    for (const edge of edges) {
        const at = labelGap(edge, columns.get(edge.from) ?? 0, columns.get(edge.to) ?? 0);
        if (at !== null && edge.label !== null) {
            const wide = Math.min(GAP, Math.ceil(edge.label.length * LABEL_CHAR) + LABEL_ROOM);
            gaps.set(at, Math.max(gaps.get(at) ?? MIN_GAP, wide));
        }
    }

    const between = [...gaps.values()].reduce((a, b) => a + b, 0);
    const count = last - first + 1;
    const nodeWidth = Math.max(MIN_NODE_WIDTH, Math.min(NODE_WIDTH, Math.floor((room - between) / count)));
    const xs = new Map<number, number>([[first, 0]]);
    for (let column = first + 1; column <= last; column++) {
        xs.set(column, (xs.get(column - 1) ?? 0) + nodeWidth + (gaps.get(column - 1) ?? MIN_GAP));
    }

    const tallest = Math.max(...[...byColumn.values()].map((keys) => keys.length));
    const position = new Map<string, { x: number; y: number; column: number }>();
    for (const [column, keys] of byColumn) {
        const top = TOP + ((tallest - keys.length) * ROW) / 2;
        keys.forEach((key, i) => position.set(key, { x: xs.get(column) ?? 0, y: top + i * ROW, column }));
    }

    const placed: PlacedRef[] = edges.flatMap((edge) => {
        const from = position.get(edge.from);
        const to = position.get(edge.to);
        if (from === undefined || to === undefined) {
            return [];
        }

        const at = labelGap(edge, from.column, to.column);
        return [route(edge, from, to, nodeWidth, at === null ? MIN_GAP : (gaps.get(at) ?? MIN_GAP))];
    });
    return {
        nodes: [...byColumn.entries()]
            .sort(([a], [b]) => a - b)
            .flatMap(([, keys]) =>
                keys.flatMap((key) => {
                    const node = nodes.get(key);
                    const at = position.get(key);
                    return node === undefined || at === undefined ? [] : [{ ...node, ...at }];
                }),
            ),
        edges: placed,
        width: (xs.get(last) ?? 0) + nodeWidth,
        height: TOP + tallest * ROW - (ROW - NODE_HEIGHT),
        nodeWidth,
    };
}

function route(
    edge: RefEdge,
    from: { x: number; y: number; column: number },
    to: { x: number; y: number; column: number },
    width: number,
    gap: number,
): PlacedRef {
    if (to.column > from.column) {
        const [x1, y1] = [from.x + width, from.y + NODE_HEIGHT / 2];
        const [x2, y2] = [to.x, to.y + NODE_HEIGHT / 2];
        const bend = (x2 - x1) / 2;
        const left = to.column <= 0;
        return {
            edge,
            path: `M${n(x1)} ${n(y1)}C${n(x1 + bend)} ${n(y1)} ${n(x2 - bend)} ${n(y2)} ${n(x2)} ${n(y2)}`,
            head: `${n(x2 - 8)},${n(y2 - 5)} ${n(x2 - 8)},${n(y2 + 5)} ${n(x2)},${n(y2)}`,
            label:
                edge.label === null
                    ? null
                    : left
                      ? { x: x1 + 4, y: y1 - LABEL_HEIGHT - 2, width: gap - 8, align: 'start' }
                      : { x: x2 - gap + 4, y: y2 - LABEL_HEIGHT - 2, width: gap - 8, align: 'end' },
        };
    }

    // A reference back to a box in the same column or nearer the roots: an arc over the boxes.
    const [x1, y1] = [from.x + width / 2, from.y];
    const [x2, y2] = [to.x + width / 2, to.y];
    const top = Math.min(y1, y2) - TOP;
    return {
        edge,
        path: `M${n(x1)} ${n(y1)}C${n(x1)} ${n(top)} ${n(x2)} ${n(top)} ${n(x2)} ${n(y2)}`,
        head: `${n(x2 - 5)},${n(y2 - 8)} ${n(x2 + 5)},${n(y2 - 8)} ${n(x2)},${n(y2)}`,
        label: null,
    };
}

const n = (value: number) => String(Math.round(value * 10) / 10);
