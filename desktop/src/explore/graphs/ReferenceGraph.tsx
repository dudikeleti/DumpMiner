import { useEffect, useRef, useState, useSyncExternalStore, type CSSProperties, type RefObject } from 'react';
import { Button, ToggleButton } from 'react-aria-components';
import type { ObjectReport, ReferrerReport, RootPath, RootPathReport } from '../../host/protocol';
import { plural, rootKind, rootName, type Names } from '../../report/format';
import { ClampedMemberName, ClampedTypeName, TypeName, useNames } from '../../report/names';
import { useExpert } from '../../app/expert';
import { gcRootSos, Sos } from '../../report/Evidence';
import { BreakPoint } from '../../report/Breakable';
import { NOT_KNOWN_LIVE } from '../../report/reasons';
import { delegateRole, delegateRoles, holderOf, runtimeLabel, stepGloss } from '../chains';
import { useExplorer, useKept } from '../context';
import { ask, GRAPH_STEP, type Answer, type ExploreSession, type Query } from '../explore-session';
import { ObjectLink, TypeLink } from '../links';
import { hiddenColumns, NODE_HEIGHT, objectKey, referenceGraph, scrollToEnd, type Opened, type RefNode, type Way } from './references';
import './graphs.css';

/** What the user opened the graph to: each object's referrers or references, with how many of them to draw. */
interface Opening {
    readonly address: string;
    readonly way: Way;
    readonly count: number;
}

interface GraphState {
    readonly selected: string;
    readonly opened: readonly Opening[];
}

const queryOf = (opening: Opening): Query => (opening.way === 'referrers' ? ask.referrers(opening.address, opening.count) : ask.object(opening.address));

const nothing = () => () => undefined;

/** The answers to several queries of the dump, asked once each, as they come. */
function useAnswers(session: ExploreSession | null, queries: readonly Query[]): readonly (Answer<unknown> | undefined)[] {
    const cache = useRef<readonly (Answer<unknown> | undefined)[]>([]);
    const snapshot = () => {
        const answers = queries.map((query) => session?.answer(query));
        const same = answers.length === cache.current.length && answers.every((answer, i) => answer === cache.current[i]);
        if (!same) {
            cache.current = answers;
        }

        return cache.current;
    };
    const answers = useSyncExternalStore(session?.subscribe ?? nothing, snapshot, snapshot);
    const ids = JSON.stringify(queries);
    useEffect(() => {
        for (const query of queries) {
            session?.ask(query);
        }
        // The queries are the same as long as their keys are.
        // eslint-disable-next-line react-hooks/exhaustive-deps
    }, [session, ids]);
    return answers;
}

/** The width the page can give a graph, as .graph.bleed does: the width of its column, or of the window less 2rem. */
function useRoom(figure: RefObject<HTMLElement | null>): number | undefined {
    const [room, setRoom] = useState<number>();
    useEffect(() => {
        const column = figure.current?.parentElement;
        if (column === null || column === undefined) {
            return undefined;
        }

        const measure = () => {
            const style = getComputedStyle(column);
            const inside = column.clientWidth - parseFloat(style.paddingLeft) - parseFloat(style.paddingRight);
            const rem = parseFloat(getComputedStyle(document.documentElement).fontSize);
            setRoom(Math.max(inside, window.innerWidth - 2 * rem));
        };
        measure();
        const observer = new ResizeObserver(measure);
        observer.observe(column);
        window.addEventListener('resize', measure);
        return () => {
            observer.disconnect();
            window.removeEventListener('resize', measure);
        };
    }, [figure]);
    return room;
}

/**
 * The objects around one object as a graph: the chains from the roots that keep it alive, once searched, and whatever
 * the user opens, box by box, to what references it or what it references.
 */
export function ReferenceGraph({ target }: { target: ObjectReport & { target: NonNullable<ObjectReport['target']> } }) {
    const session = useExplorer()?.session ?? null;
    const expert = useExpert();
    const names = useNames();
    const address = target.target.address;
    const [state, setState] = useKept<GraphState>(`object.${address}.graph`, {
        selected: objectKey(address),
        opened: [{ address, way: 'references', count: GRAPH_STEP }],
    });
    const [rootsAsked, setRootsAsked] = useKept(`object.${address}.roots`, session?.searchedRoots ?? false);
    const queries = [...state.opened.map(queryOf), ...(rootsAsked ? [ask.roots(address)] : [])];
    const answers = useAnswers(session, queries);
    const roots = rootsAsked ? answers.at(-1) : undefined;
    const opened = state.opened.flatMap((opening, i): Opened[] => {
        const answer = answers[i];
        if (answer?.status !== 'done') {
            return [];
        }

        return opening.way === 'referrers'
            ? [{ address: opening.address, way: 'referrers', report: answer.result as ReferrerReport }]
            : [{ address: opening.address, way: 'references', report: answer.result as ObjectReport, shown: opening.count }];
    });
    const figure = useRef<HTMLElement>(null);
    const room = useRoom(figure);
    const rootPaths = roots?.status === 'done' ? (roots.result as RootPathReport) : null;
    const graph = referenceGraph({ address, type: target.target.type }, rootPaths, opened, room);
    const gcroot = rootsAsked ? gcRootSos(address, rootPaths?.roots?.items.map((path) => path.root) ?? []) : null;
    const roles = delegateRoles(
        graph.nodes,
        graph.edges.map(({ edge }) => edge),
    );
    const selected = graph.nodes.find((node) => node.key === state.selected) ?? graph.nodes.find((node) => node.key === objectKey(address));
    const waiting = state.opened.flatMap((opening, i) => {
        const answer = answers[i];
        return answer === undefined || answer.status === 'done' ? [] : [{ opening, answer }];
    });

    // The box picked, at first the object itself, in the middle of a graph wider than the window; once the chains from
    // the roots are drawn, the chains from their start, as far as the object.
    const scroller = useRef<HTMLDivElement>(null);
    const picked = selected?.key;
    const chains = roots?.status === 'done';
    const [hidden, setHidden] = useState<ReturnType<typeof hiddenColumns>>({ left: 0, right: 0, roots: false, leftNodes: [], rightNodes: [] });
    const measure = () => {
        const view = scroller.current;
        if (view !== null) {
            const now = hiddenColumns(graph, view.scrollLeft, view.clientWidth);
            const same = (a: readonly RefNode[], b: readonly RefNode[]) => a.map((n) => n.key).join() === b.map((n) => n.key).join();
            if (
                now.left !== hidden.left ||
                now.right !== hidden.right ||
                now.roots !== hidden.roots ||
                !same(now.leftNodes, hidden.leftNodes) ||
                !same(now.rightNodes, hidden.rightNodes)
            ) {
                setHidden(now);
            }
        }
    };
    useEffect(() => {
        const view = scroller.current;
        const box = view?.querySelector<HTMLElement>(`[data-key="${CSS.escape(picked ?? '')}"]`);
        if (view !== null && box !== null && box !== undefined) {
            // With the chains drawn, the roots at the left, where the chains start, as far as the object.
            const end = chains && picked === objectKey(address) ? scrollToEnd(graph, picked, view.clientWidth) : null;
            const inset = box.offsetLeft - (graph.nodes.find((node) => node.key === picked)?.x ?? box.offsetLeft);
            view.scrollLeft = end === null ? box.offsetLeft - (view.clientWidth - box.offsetWidth) / 2 : end + inset;
        }

        measure();
        // The view moves only when another box is picked or the graph changes, not when the user scrolls.
        // eslint-disable-next-line react-hooks/exhaustive-deps
    }, [picked, graph.width, chains]);
    useEffect(() => {
        const view = scroller.current;
        if (view === null) {
            return undefined;
        }

        const observer = new ResizeObserver(measure);
        observer.observe(view);
        return () => observer.disconnect();
    });
    const scrollTo = (end: 'left' | 'right') => {
        const view = scroller.current;
        if (view !== null) {
            view.scrollLeft = end === 'left' ? 0 : view.scrollWidth;
        }
    };

    const isOpen = (at: string, way: Way) => state.opened.some((o) => o.address === at && o.way === way);
    const toggle = (at: string, way: Way) =>
        setState({
            ...state,
            opened: isOpen(at, way)
                ? state.opened.filter((o) => !(o.address === at && o.way === way))
                : [...state.opened, { address: at, way, count: GRAPH_STEP }],
        });
    const more = (at: string, way: Way) =>
        setState({ ...state, opened: state.opened.map((o) => (o.address === at && o.way === way ? { ...o, count: o.count + GRAPH_STEP } : o)) });

    return (
        <section aria-labelledby="graph" className="reference-graph">
            <h3 id="graph">References around it</h3>
            <p className="small mute">
                An arrow goes from what holds a reference to the object it references, labelled with the field or element that holds it. Pick a box to open what
                references it or what it references, one step at a time.
            </p>
            {rootsAsked ? (
                <KeptAliveBy answer={roots} />
            ) : (
                <>
                    <p>
                        {/* What the drawing below does not show yet, so that it is not read as the answer to why the object is alive. */}
                        {state.opened.some((o) => o.way === 'referrers')
                            ? 'The graph below goes up one step for each Show what references it, so the chain can go on above its top box. '
                            : 'The graph below shows what this object references, not what keeps it alive. '}
                        To see the whole chain at once, from each root that keeps this object alive (a static field, a local variable of a thread, a GC handle)
                        to the object, press Find what keeps it alive.
                    </p>
                    <p>
                        <Button className="react-aria-Button" onPress={() => setRootsAsked(true)}>
                            Find what keeps it alive
                        </Button>
                    </p>
                </>
            )}
            {selected !== undefined && <Selected node={selected} isOpen={isOpen} onToggle={toggle} onMore={more} />}
            {waiting.map(({ opening, answer }) => (
                <p key={`${opening.way} ${opening.address}`} className="small" role="status">
                    {answer.status === 'failed'
                        ? `${answer.message}${answer.hint === null ? '' : ` ${answer.hint}`}`
                        : answer.status === 'stopped'
                          ? `Stopped reading ${opening.way === 'referrers' ? 'what references' : 'what is referenced by'} ${opening.address}.`
                          : opening.way === 'referrers'
                            ? `Finding what references ${opening.address}. The first search on a dump indexes every reference on the heap, which can take a while.`
                            : `Reading what ${opening.address} references.`}
                </p>
            ))}
            {/* Wider than its column, the graph takes the width of the window (see .graph.bleed), so that a chain of a few objects shows whole. */}
            <figure ref={figure} className="graph bleed" data-graph="references" style={{ '--graph-width': `${String(graph.width)}px` } as CSSProperties}>
                {(hidden.left > 0 || hidden.right > 0) && (
                    <div className="graph-ends">
                        {hidden.left > 0 && (
                            <Button className="react-aria-Button quiet" onPress={() => scrollTo('left')}>
                                ← Show {hidden.leftNodes.length > 0 ? boxesText(hidden.leftNodes, names) : `the ${plural(hidden.left, 'column')}`} to the left
                                {hidden.roots ? ', where the chains start' : ''}
                            </Button>
                        )}
                        {hidden.right > 0 && (
                            <Button className="react-aria-Button quiet end" onPress={() => scrollTo('right')}>
                                Show {hidden.rightNodes.length > 0 ? boxesText(hidden.rightNodes, names) : `the ${plural(hidden.right, 'column')}`} to the right
                                →
                            </Button>
                        )}
                    </div>
                )}
                <div className="graph-scroll" ref={scroller} onScroll={measure}>
                    <div className="graph-canvas" style={{ inlineSize: graph.width, blockSize: graph.height }}>
                        <svg width={graph.width} height={graph.height} aria-hidden="true" focusable="false">
                            {graph.edges.map(({ edge, path, head }) => (
                                <g key={`${edge.from}>${edge.to}`} className="edge" data-from={edge.from} data-to={edge.to} data-label={edge.label ?? ''}>
                                    <path d={path} />
                                    <polygon points={head} />
                                </g>
                            ))}
                        </svg>
                        {graph.edges.map(({ edge, label }) =>
                            label === null ? null : (
                                <span
                                    key={`${edge.from}>${edge.to}`}
                                    className={`ref-label mono ${label.align}`}
                                    style={{ insetInlineStart: label.x, insetBlockStart: label.y, inlineSize: label.width }}
                                >
                                    {edge.label}
                                </span>
                            ),
                        )}
                        {graph.nodes.map((node) => (
                            <ToggleButton
                                key={node.key}
                                className={`node ref-node ${node.kind}${node.key === objectKey(address) ? ' target' : ''}`}
                                data-key={node.key}
                                isSelected={node.key === selected?.key}
                                onChange={() => setState({ ...state, selected: node.key })}
                                style={{ insetInlineStart: node.x, insetBlockStart: node.y, inlineSize: graph.nodeWidth, blockSize: NODE_HEIGHT }}
                            >
                                <NodeText node={node} role={expert ? undefined : roles.get(node.key)} />
                            </ToggleButton>
                        ))}
                    </div>
                </div>
            </figure>
            <LabelsSaid arrows={graph.edges.map(({ edge }) => ({ label: edge.label, to: typeOf(graph.nodes.find((node) => node.key === edge.to)) }))} />
            {expert && (
                <Sos
                    commands={[
                        ...(selected?.kind === 'object' ? [`${selected.type.endsWith(']') ? 'dumparray' : 'dumpobj'} ${selected.address}`] : []),
                        ...(gcroot?.commands ?? []),
                    ]}
                    {...(gcroot?.note === undefined ? {} : { note: gcroot.note })}
                />
            )}
        </section>
    );
}

const typeOf = (node: RefNode | undefined): string | null => (node?.kind === 'object' ? node.type : null);

/** What the arrows labelled with the fields of .NET's own delegates hold, once for each label on the graph. */
function LabelsSaid({ arrows }: { arrows: readonly { label: string | null; to: string | null }[] }) {
    const glosses = new Map<string, string>();
    for (const { label, to } of arrows) {
        const field = label?.replace(/^\[\d+\]/, '') ?? '';
        const gloss = runtimeLabel(field, to);
        if (gloss !== null && !glosses.has(field)) {
            glosses.set(field, gloss);
        }
    }

    const said = [...glosses].map(([label, gloss]) => ({ label, gloss }));
    if (said.length === 0) {
        return null;
    }

    return (
        <p className="small mute">
            On the arrows,{' '}
            {said.map(({ label, gloss }, i) => (
                <span key={label}>
                    {i > 0 && (i === said.length - 1 ? ', and ' : ', ')}
                    <span className="mono">{label}</span> is {gloss}
                </span>
            ))}
            .
        </p>
    );
}

/** What the chains from the roots say in words, above the graph that draws them: each root and the objects on its way. */
function KeptAliveBy({ answer }: { answer: Answer<unknown> | undefined }) {
    if (answer === undefined || answer.status === 'running') {
        return (
            <p className="small" role="status">
                Searching the roots that reach it. The first search on a dump indexes every reference on the heap, which can take a while.
            </p>
        );
    }

    if (answer.status !== 'done') {
        return (
            <p className="small" role="status">
                {answer.status === 'failed'
                    ? `${answer.message}${answer.hint === null ? '' : ` ${answer.hint}`}`
                    : 'Stopped searching the roots that reach it.'}
            </p>
        );
    }

    const report = answer.result as RootPathReport;
    const paths = report.roots?.items ?? [];
    if (report.live === false) {
        return <p>Nothing keeps it alive: no root reaches it, so it is garbage.</p>;
    }

    if (report.live === null && report.roots !== null) {
        return <p>{NOT_KNOWN_LIVE}</p>;
    }

    if (paths.length === 0) {
        return null;
    }

    const shown = paths.slice(0, CHAINS_SAID);
    const rest = (report.roots?.total ?? paths.length) - shown.length;
    return (
        <div className="kept-alive">
            <p>
                {shown.length === 1 && rest === 0
                    ? 'Kept alive by one root:'
                    : `Kept alive by ${plural(shown.length + rest, 'root')}${rest > 0 ? `, the first ${String(shown.length)} of them` : ''}:`}
            </p>
            <ul>
                {shown.map((path, i) => (
                    <li key={`${path.signature}-${String(i)}`}>
                        <ChainWords path={path} />
                    </li>
                ))}
            </ul>
            {rest > 0 && <p className="small mute">The object view's details list every root and its chain.</p>}
        </div>
    );
}

/** How many chains the words above the graph name; the graph draws them all. */
const CHAINS_SAID = 3;

function ChainWords({ path }: { path: RootPath }) {
    const through = path.steps.slice(0, -1);
    const left = path.length - path.steps.length;
    return (
        <>
            the {rootKind(path.root.kind)}
            {rootName(path.root) !== null && (
                <>
                    {' '}
                    <span className="mono">{rootName(path.root)}</span>
                </>
            )}
            {through.length === 0 && left === 0 ? ', directly' : ', through '}
            {through.map((step, i) => {
                const gloss = stepGloss(holderOf(path, i), step) ?? delegateRole(path, i, false);
                return (
                    <span key={`${step.address}-${String(i)}`}>
                        {i > 0 && (i === through.length - 1 && left === 0 ? ' and ' : ', ')}
                        <span className="mono">
                            <TypeName type={step.type} />
                        </span>
                        {gloss !== null && ` (${gloss})`}
                        {path.omittedAfter === i + 1 && left > 0 && `, ${plural(left, 'object')} left out`}
                    </span>
                );
            })}
            {through.length === 0 && left === 0 ? '.' : ', to this object.'}
        </>
    );
}

/** The boxes of one column out of view, named as a button that brings them into view says them: at most two by name. */
function boxesText(nodes: readonly RefNode[], names: Names): string {
    const name = (node: RefNode): string => {
        switch (node.kind) {
            case 'object':
                return names.type(node.type);
            case 'root':
                return [rootKind(node.rootKind), rootName({ kind: node.rootKind, name: node.name })]
                    .filter((part) => part !== null)
                    .map(names.member)
                    .join(' ');
            case 'left-out':
                return plural(node.objects, 'object');
            case 'more':
                return moreText(node).replace(/^M/, 'm');
        }
    };
    return nodes.length <= 2 ? nodes.map(name).join(' and ') : plural(nodes.length, 'box', 'boxes');
}

function moreText(node: Extract<RefNode, { kind: 'more' }>): string {
    const what = node.way === 'referrers' ? 'that reference it' : 'it references';
    return node.total === null ? `More objects ${what}` : `${plural(node.total, 'more object')} ${what}`;
}

/** A box's words. A delegate's role, when the arrows tell it, takes the place of its address outside the expert view. */
function NodeText({ node, role }: { node: RefNode; role?: string | undefined }) {
    switch (node.kind) {
        case 'object':
            return (
                <>
                    <span className="node-title two-lines">
                        <ClampedTypeName type={node.type} />
                    </span>{' '}
                    {role === undefined ? <span className="small mono clip">{node.address}</span> : <span className="small clip role">{role}</span>}
                </>
            );
        case 'root': {
            // A root whose name only says its kind, as the finalization queue's, is titled by its kind.
            const name = rootName({ kind: node.rootKind, name: node.name });
            return (
                <>
                    <span className="small clip">{name === null ? 'root' : rootKind(node.rootKind)}</span>{' '}
                    <span className={name === null ? 'node-title two-lines' : 'node-title mono two-lines'}>
                        {name === null ? <Breakable text={rootKind(node.rootKind)} /> : <ClampedMemberName name={name} />}
                    </span>
                </>
            );
        }
        case 'left-out':
            return <span className="small">{plural(node.objects, 'object')} left out</span>;
        case 'more':
            return <span className="small">{moreText(node)}</span>;
    }
}

/** A .NET name that may wrap after a dot, a plus, an opening bracket or a comma, rather than inside a word. */
function Breakable({ text }: { text: string }) {
    const parts = text.split(/(?<=[.+<,])|(?<=\[)(?!\])/);
    return parts.map((part, i) => (
        <span key={i}>
            {i > 0 && <BreakPoint />}
            {part}
        </span>
    ));
}

/** The box picked: what it is, and what can be opened from it. */
function Selected({
    node,
    isOpen,
    onToggle,
    onMore,
}: {
    node: RefNode;
    isOpen: (address: string, way: Way) => boolean;
    onToggle: (address: string, way: Way) => void;
    onMore: (address: string, way: Way) => void;
}) {
    switch (node.kind) {
        case 'object':
            return (
                <div className="graph-tools" role="group" aria-label="The box picked">
                    <span>
                        <TypeLink type={node.type} /> <ObjectLink address={node.address} />
                    </span>
                    <Button className="react-aria-Button quiet" onPress={() => onToggle(node.address, 'referrers')}>
                        {isOpen(node.address, 'referrers') ? 'Hide what references it' : 'Show what references it'}
                    </Button>
                    <Button className="react-aria-Button quiet" onPress={() => onToggle(node.address, 'references')}>
                        {isOpen(node.address, 'references') ? 'Hide what it references' : 'Show what it references'}
                    </Button>
                </div>
            );
        case 'root':
            return (
                <div className="graph-tools" role="group" aria-label="The box picked">
                    <span>
                        A root, {rootKind(node.rootKind)}
                        {rootName({ kind: node.rootKind, name: node.name }) !== null && (
                            <>
                                {' '}
                                <span className="mono">{node.name}</span>
                            </>
                        )}
                        : it keeps what it references alive.
                    </span>
                </div>
            );
        case 'left-out':
            return (
                <div className="graph-tools" role="group" aria-label="The box picked">
                    <span>{plural(node.objects, 'object')} of the chain from the root are left out; the chain lists those nearest each end.</span>
                </div>
            );
        case 'more':
            return (
                <div className="graph-tools" role="group" aria-label="The box picked">
                    <span>{moreText(node)}.</span>
                    {node.total === null ? (
                        <ObjectLink address={node.of}>Page through its elements</ObjectLink>
                    ) : (
                        <Button className="react-aria-Button quiet" onPress={() => onMore(node.of, node.way)}>
                            Show {Math.min(GRAPH_STEP, node.total)} more
                        </Button>
                    )}
                </div>
            );
    }
}
