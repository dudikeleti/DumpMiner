import { useExpert } from '../../app/expert';
import type { LockReport } from '../../host/protocol';
import { useAnswer, useExplorer } from '../context';
import { ask } from '../explore-session';
import { ObjectLink, ThreadLink, TypeLink } from '../links';
import { LABEL_HEIGHT, LABEL_WIDTH, NODE_HEIGHT, NODE_WIDTH, threadsOf, waitForGraphs, type WaitGraph, type WaitNode } from './wait-for';
import './graphs.css';

/** How many thread IDs a box of waiting threads names; the table names them all. */
const IDS_SHOWN = 5;

/** How many characters of a lock's name a thread's box quotes; the arrow's label has room for more. */
const NAME_SHOWN = 20;

/**
 * The first field of a locked object that references a string, with the string: locks on objects of one type, such as
 * one per account, tell apart by it where their addresses differ only in a few digits. Null when it has none, or until
 * the dump is read.
 */
function useLockName(address: string): { readonly field: string; readonly text: string } | null {
    const session = useExplorer()?.session ?? null;
    const locked = useAnswer(session, ask.object(address));
    const field =
        locked.status === 'done'
            ? locked.result.fields?.find((f) => f.kind === 'reference' && f.objectType === 'System.String' && f.address !== null)
            : undefined;
    // Without such a field, the same query again, which the session answers once.
    const string = useAnswer(session, ask.object(field?.address ?? address));
    const text = field === undefined || string.status !== 'done' ? null : (string.result.text?.value ?? null);
    return field === undefined || text === null ? null : { field: propertyName(field.name), text };
}

/** A field by the name the code gives it: the compiler names the field behind an auto-property `<Name>k__BackingField`. */
const propertyName = (field: string): string => /^<(.+)>k__BackingField$/.exec(field)?.[1] ?? field;

const quote = (text: string, max: number): string => `“${text.length > max ? `${text.slice(0, max)}…` : text}”`;

/** The locks of a lock report as graphs: who waits for whom, through which lock, with each cycle drawn as a loop. */
export function WaitForGraphs({ report }: { report: Pick<LockReport, 'locks' | 'unknownWaiters'> }) {
    const graphs = waitForGraphs(report);
    // The OS thread of each .NET thread, which the expert view gives as SOS's syncblk does.
    const os = new Map(
        [...report.locks.items.flatMap((lock) => [...(lock.owner === null ? [] : [lock.owner]), ...lock.waiters]), ...report.unknownWaiters].map((t) => [
            t.managedThreadId,
            t.osThreadId,
        ]),
    );
    return (
        <div className="graphs wait-for">
            <p className="small mute legend">
                An arrow goes from threads to the thread that holds the lock they wait for; its label is the object locked, with the text of its first text
                field, such as a Name, and each box says which lock its thread holds.
                {graphs.some((g) => g.kind === 'cycle') && <span className="cause-text"> A red loop is a deadlock.</span>}
            </p>
            {graphs.map((graph) => (
                <Graph key={graph.nodes[0]?.item.key} graph={graph} named={graphs.length > 1} os={os} />
            ))}
        </div>
    );
}

function caption(graph: WaitGraph): string {
    const [head] = graph.threads;
    if (graph.kind === 'cycle') {
        return `Deadlock of threads ${graph.threads.join(', ')}`;
    }

    if (head === undefined) {
        return 'Waiting for a lock no known thread holds';
    }

    const node = graph.nodes.find((n) => n.item.kind === 'thread' && n.item.thread === head)?.item;
    return node?.kind === 'thread' && node.note === 'in-other-cycle'
        ? `Waiting for thread ${String(head)}, in a deadlock`
        : `Waiting for thread ${String(head)}`;
}

/** One graph; named when there are several, as the sentence above the graphs names a single one. */
function Graph({ graph, named, os }: { graph: WaitGraph; named: boolean; os: ReadonlyMap<number, number> }) {
    return (
        <figure className="graph" data-graph={graph.kind} data-threads={graph.threads.join(' ')}>
            {named && <figcaption>{caption(graph)}</figcaption>}
            {/* A graph wider than the window scrolls on its own; its links are what keyboard users move through. */}
            <div className="graph-scroll">
                <div className="graph-canvas" style={{ inlineSize: graph.width, blockSize: graph.height }}>
                    <svg width={graph.width} height={graph.height} aria-hidden="true" focusable="false">
                        {graph.edges.map(({ edge, path, head }) => (
                            <g key={`${edge.from.key}>${edge.to.key}`} className={edge.inCycle ? 'edge cycle' : 'edge'}>
                                <path d={path} />
                                <polygon points={head} />
                            </g>
                        ))}
                    </svg>
                    {graph.nodes.map(({ item, x, y }) => (
                        <div
                            key={item.key}
                            className={item.kind === 'thread' && (item.note === 'in-cycle' || item.note === 'in-other-cycle') ? 'node wait cycle' : 'node wait'}
                            data-threads={threadsOf(item).join(' ')}
                            style={{ insetInlineStart: x, insetBlockStart: y, inlineSize: NODE_WIDTH, blockSize: NODE_HEIGHT }}
                        >
                            <Node node={item} holds={held(graph, item)} os={item.kind === 'thread' ? os.get(item.thread) : undefined} />
                        </div>
                    ))}
                    {graph.edges.map(({ edge, label }) => (
                        <div
                            key={`${edge.from.key}>${edge.to.key}`}
                            className={edge.inCycle ? 'edge-label cycle' : 'edge-label'}
                            data-lock={edge.lock.lockObject.address}
                            data-waiters={threadsOf(edge.from).join(' ')}
                            data-holder={threadsOf(edge.to).join(' ')}
                            style={{
                                insetInlineStart: label.x - LABEL_WIDTH / 2,
                                insetBlockStart: label.y - LABEL_HEIGHT / 2,
                                inlineSize: LABEL_WIDTH,
                                blockSize: LABEL_HEIGHT,
                            }}
                        >
                            <span className="waits small">waits for</span>
                            <span className="clamp">
                                <TypeLink type={edge.lock.lockObject.type} clamped />
                            </span>
                            <ObjectLink address={edge.lock.lockObject.address} />
                            <LockName address={edge.lock.lockObject.address} />
                        </div>
                    ))}
                </div>
            </div>
        </figure>
    );
}

const NOTES = {
    'in-cycle': 'in the deadlock',
    'in-other-cycle': 'in a deadlock',
    holds: null,
    'waits-unknown': 'waits for a lock not found',
} as const;

/** The objects of the locks a box's thread holds that threads of its graph wait for: those of the arrows into it. */
function held(graph: WaitGraph, node: WaitNode): readonly string[] {
    return [...new Set(graph.edges.filter(({ edge }) => edge.to.key === node.key).map(({ edge }) => edge.lock.lockObject.address))];
}

/** The field that names a locked object, and its text, under the arrow's label. */
function LockName({ address }: { address: string }) {
    const name = useLockName(address);
    return name === null ? null : (
        <span className="clamp lock-name" title={`${name.field}: ${name.text}`}>
            <span className="mono">{name.field}</span> <span className="mono">{quote(name.text, 40)}</span>
        </span>
    );
}

/** The lock a thread holds, a link to the locked object: by the text that names it when it has one, else by its address. */
/** After a locked object's address, the text that tells it apart, as ` (Name “savings”)`; nothing when it has none. */
export function LockNameSaid({ address }: { address: string }) {
    const name = useLockName(address);
    return name === null ? null : (
        <span className="mute">
            {' '}
            ({name.field} {quote(name.text, NAME_SHOWN)})
        </span>
    );
}

function HeldLock({ address }: { address: string }) {
    const name = useLockName(address);
    return <ObjectLink address={address}>{name === null ? address : quote(name.text, NAME_SHOWN)}</ObjectLink>;
}

function Node({ node, holds, os }: { node: WaitNode; holds: readonly string[]; os: number | undefined }) {
    const expert = useExpert();
    switch (node.kind) {
        case 'thread': {
            const note = node.note === null ? null : NOTES[node.note];
            return (
                <>
                    <span
                        className="node-title thread-title"
                        title={expert && os !== undefined && os !== 0 ? `Thread ${String(node.thread)}, OS thread 0x${os.toString(16)}` : undefined}
                    >
                        <ThreadLink id={node.thread}>Thread {node.thread}</ThreadLink>
                        {expert && os !== undefined && os !== 0 && <span className="os mute mono"> · OS 0x{os.toString(16)}</span>}
                    </span>
                    {holds[0] !== undefined && (
                        <span className="node-sub small clamp">
                            holds <HeldLock address={holds[0]} />
                            {holds.length > 1 && ` and ${String(holds.length - 1)} more`}
                        </span>
                    )}
                    {note !== null && <span className="node-sub small">{note}</span>}
                </>
            );
        }
        case 'waiters': {
            const shown = node.threads.length > IDS_SHOWN + 1 ? node.threads.slice(0, IDS_SHOWN) : node.threads;
            return (
                <span className="node-title node-ids">
                    {node.threads.length === 1 ? 'Thread ' : 'Threads '}
                    {shown.map((id, i) => (
                        <span key={id}>
                            {i > 0 && ', '}
                            <ThreadLink id={id} />
                        </span>
                    ))}
                    {shown.length < node.threads.length && <> and {node.threads.length - shown.length} more</>}
                </span>
            );
        }
        case 'no-holder':
            return (
                <>
                    <span className="node-title">No known holder</span>
                    <span className="node-sub small">free, or not recorded</span>
                </>
            );
    }
}
