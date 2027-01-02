import type { AsyncChain, AsyncFrame, AsyncReport, QueuedTimer, ThreadPoolReport, TimerReport } from '../host/protocol';
import { count, csharpMember, csharpName, NBSP, plural } from '../report/format';

type Callback = NonNullable<QueuedTimer['callback']>;
type WorkItemKind = ThreadPoolReport['callbacks'][number]['kind'];
type TimerKind = TimerReport['callbacks'][number]['kind'];
type WaitCounts = NonNullable<AsyncReport['methods'][number]['waits']>;
type ChainWait = NonNullable<AsyncChain['wait']>;

/**
 * A method by the name its source gives it, from the name the compiler gave it: an async method's `MoveNext` is the
 * method, a lambda is named after the method it is in, and a local function after its own name and that method.
 */
export function methodWords(name: string): string {
    const moveNext = /^(.+)\+<([^>]+)>d__\d+\.MoveNext$/.exec(name);
    if (moveNext?.[1] !== undefined && moveNext[2] !== undefined) {
        return csharpMember(`${moveNext[1]}.${moveNext[2]}`);
    }

    // A lambda in a constructor, whose name the runtime cuts after the dot of `<.ctor>`, as SOS prints it too.
    const constructor = /^(.+?)\+<>c(?:__DisplayClass[\d_]+)?\.(?:<\.)?(c?ctor)>b__[\d_]+$/.exec(name);
    if (constructor?.[1] !== undefined) {
        return `a lambda in the ${constructor[2] === 'cctor' ? 'static constructor' : 'constructor'} of ${csharpName(constructor[1])}`;
    }

    const lambda = /^(.+?)\+<>c(?:__DisplayClass[\d_]+)?\.<([^>]+|<Main>\$)>b__[\d_]+$/.exec(name);
    if (lambda?.[1] !== undefined && lambda[2] !== undefined) {
        return `a lambda in ${csharpMember(`${lambda[1]}.${lambda[2]}`)}`;
    }

    const local = /^(.+?)(?:\+<>c__DisplayClass[\d_]+)?\.<([^>]+)>g__([^|]+)\|[\d_]+$/.exec(name);
    if (local?.[1] !== undefined && local[2] !== undefined && local[3] !== undefined) {
        return `${local[3]}, a local function in ${csharpMember(`${local[1]}.${local[2]}`)}`;
    }

    return csharpMember(name);
}

/** A callback in words, or what is known of it when the runtime could not name it. */
export const callbackWords = (callback: Callback | null): string => (callback === null ? 'a method the runtime cannot name' : methodWords(callback.name));

/** How a queued work item runs its method, in words. */
export const WORK_ITEM_KIND: Readonly<Record<WorkItemKind, string>> = {
    callback: 'a callback queued with ThreadPool.QueueUserWorkItem',
    task: 'a task that runs a delegate, from Task.Run, Task.Factory.StartNew or ContinueWith',
    'async-method': 'an async method that resumes after an await',
    continuation: 'the continuation of an await',
    'work-item': 'a work item that runs its own Execute method',
};

/** What makes each kind of timer, in words. */
export const TIMER_KIND: Readonly<Record<TimerKind, string>> = {
    timer: 'System.Threading.Timer',
    'timers-timer': 'System.Timers.Timer',
    'periodic-timer': 'PeriodicTimer',
    'task-delay': 'Task.Delay',
    'cancel-after': 'CancellationTokenSource.CancelAfter',
};

const decimal = new Intl.NumberFormat('en-US', { maximumFractionDigits: 1 });

/**
 * A time in milliseconds, exactly, in the largest unit that needs at most one decimal for it: 2 h, 1.5 min, but 100 s, as
 * HttpClient's timeout is set in code, since 1.7 min would be another time.
 */
export function duration(ms: number): string {
    const units: readonly [number, string][] = [
        [3_600_000, 'h'],
        [60_000, 'min'],
        [1_000, 's'],
    ];
    for (const [size, unit] of units) {
        if (ms >= size && (ms * 10) % size === 0) {
            return `${decimal.format(ms / size)}${NBSP}${unit}`;
        }
    }

    return `${count(ms)}${NBSP}ms`;
}

/** The thread pool in one sentence: how much work waits, how many workers are busy, and how far the pool can grow. */
export function poolSummary(report: ThreadPoolReport): string {
    const parts: string[] = [];
    if (report.queuedWorkItems !== null) {
        parts.push(`${plural(report.queuedWorkItems, 'work item')} ${report.queuedWorkItems === 1 ? 'waits' : 'wait'} in the queues`);
    }

    const counters = report.counters;
    if (counters !== null) {
        parts.push(`${count(counters.workersRunning)} of ${plural(counters.workersTotal, 'worker')} ${counters.workersRunning === 1 ? 'is' : 'are'} busy`);
        parts.push(`the pool can grow to ${plural(counters.maxThreads, 'worker')}`);
    }

    if (parts.length === 0) {
        return '';
    }

    const sentence = parts.join('; ');
    return `${sentence.charAt(0).toUpperCase()}${sentence.slice(1)}.`;
}

/** Whether work waits while every worker is busy, so that it runs only once a worker is free or the pool adds one. */
export const allBusy = (report: ThreadPoolReport): boolean =>
    report.counters !== null &&
    (report.queuedWorkItems ?? 0) > 0 &&
    report.counters.workersTotal > 0 &&
    report.counters.workersRunning >= report.counters.workersTotal;

/** The timers in one sentence. */
export function timersSummary(report: TimerReport): string {
    if (report.count === 0) {
        return 'No timer is set.';
    }

    const once = report.count - report.periodic;
    return `${plural(report.count, 'timer')} ${report.count === 1 ? 'is' : 'are'} set: ${count(report.periodic)} ${report.periodic === 1 ? 'fires' : 'fire'} again and again, ${count(once)} once.`;
}

/** When a timer fires, in words: its period, or the time after it was set when it fires once. */
export const firesWords = (timer: Pick<QueuedTimer, 'dueTime' | 'period'>): string =>
    timer.period === null ? `once, ${duration(timer.dueTime)} after it was set` : `every ${duration(timer.period)}`;

/** The async calls in progress in one sentence, then whether any can never go on. */
export function asyncSummary(report: AsyncReport): string {
    const { counts } = report;
    if (counts.tasks === 0) {
        return 'No async call is in progress: the heap holds no task that has not completed.';
    }

    // Each method that runtime async suspended is a call, as each state machine is.
    const inProgress = counts.stateMachines + (counts.runtimeAsyncMethods ?? 0);
    const calls = `${plural(inProgress, 'async method call')} ${inProgress === 1 ? 'is' : 'are'} in progress`;
    const chains = `in ${plural(counts.chains, 'chain')} of awaits`;
    const garbage = counts.tasks - counts.live;
    const tasks = `${plural(counts.tasks, 'task')} in all ${counts.tasks === 1 ? 'has' : 'have'} not completed${garbage > 0 ? `, ${count(garbage)} of them garbage` : ''}.`;
    return `${calls}, ${chains}. ${tasks}${stuckWords(report.methods)}`;
}

/** Whether calls can still go on, in words for one call and for several, gravest first. */
const VERDICTS: readonly (readonly [keyof WaitCounts, string, string])[] = [
    ['hung', 'waits forever', 'wait forever'],
    ['unheldLock', 'waits for a lock nothing holds', 'wait for a lock nothing holds'],
    ['unreadChannel', 'waits to write to a full channel nothing reads', 'wait to write to a full channel nothing reads'],
    ['onlyStaticFields', 'can end only through a static field', 'can end only through a static field'],
    ['notChecked', 'not checked', 'not checked'],
    ['canEnd', 'can still end', 'can still end'],
];

/** A method's live calls by whether they can still go on, gravest first: "40 wait forever, 2 can still end". */
export function waitCountsWords(waits: WaitCounts): string {
    return VERDICTS.filter(([key]) => waits[key] > 0)
        .map(([key, one, many]) => `${count(waits[key])} ${waits[key] === 1 ? one : many}`)
        .join(', ');
}

/** The calls that may never go on, in one sentence after the summary; none when the waits were not checked. */
function stuckWords(methods: AsyncReport['methods']): string {
    const checked = methods.filter((m) => m.waits !== null);
    if (checked.length === 0) {
        return '';
    }

    const total = (key: keyof WaitCounts): number => checked.reduce((sum, m) => sum + (m.waits?.[key] ?? 0), 0);
    const parts = [
        [total('hung'), 'wait forever: no code can complete what they wait for'],
        [total('unheldLock'), 'wait for a lock that nothing that can still run holds'],
        [total('unreadChannel'), 'wait to write to a full channel that nothing that can still run reads'],
        [total('onlyStaticFields'), 'share a wait that only static fields can end'],
    ] as const;
    const stuck = parts.filter(([n]) => n > 0).map(([n, words]) => `${plural(n, 'call')} ${words}`);
    return stuck.length === 0 ? ' No call that the checks follow waits forever.' : ` ${stuck.join('; ')}.`;
}

/** What the task a chain starts at is, in words. */
const WAIT_KIND: Readonly<Record<ChainWait['kind'], string>> = {
    'completion-source': 'the task of a TaskCompletionSource',
    semaphore: 'a SemaphoreSlim',
    'never-started': 'a task that was never started',
    'value-task-source': 'the source of a ValueTask',
    circle: 'a call that waits for them',
    'application-start': 'the application to have started',
};

/** What the task a chain starts at is, whether code can still complete it, and what reaches it, in words. */
export function chainWaitWords(wait: ChainWait): string {
    const what = WAIT_KIND[wait.kind];
    const from = wait.reachedFrom === null ? null : rootName(wait.reachedFrom);
    const field = wait.field === null ? 'a field' : csharpMember(wait.field);
    switch (wait.verdict) {
        case 'hung':
            if (wait.kind === 'circle') {
                return 'The calls await each other in a circle, so none can complete: they wait forever.';
            }

            if (wait.kind === 'application-start') {
                return 'The calls wait for the application to have started, and its host signals that only once they have returned: it never starts.';
            }

            return `The calls wait for ${what} that nothing but calls that wait references, so no code can complete it: they wait forever.`;
        case 'unheld-lock':
            return `The calls wait for ${what} that ${field} keeps as a lock, and no call or thread that can still run holds it: unless code releases it through that field, they wait forever.`;
        case 'unread-channel':
            return `The calls wait to write to ${wait.field === null ? 'a channel' : `the channel ${csharpMember(wait.field)}`} that is full, and no async call, thread or timer that can still run reads it: they wait forever unless code that did not run yet does.`;
        case 'only-static-fields':
            return `The calls wait for ${what} that only ${from ?? 'static fields of the program'} references besides the calls that wait: they wait forever unless code reads it and completes it.`;
        case 'not-checked':
            return wait.kind === 'value-task-source'
                ? `The calls wait for ${what} that nothing but calls that wait references, and its type does not say whether it completed.`
                : `The calls wait for ${what} that ${field} keeps as a lock; the code that releases it could not be read.`;
        default:
            return `The calls wait for ${what} that ${from ?? 'a weak or dependent handle, or an object that waits for its finalizer,'} references, so code that does not wait can still complete it.`;
    }
}

const rootName = (root: NonNullable<ChainWait['reachedFrom']>): string =>
    root.kind === 'static-field' ? `the static field ${csharpMember(root.name)}` : root.name;

/** The state of an async method's call in words: suspended at an await, or running. */
export function stateWords(state: number | null): string {
    if (state === null) {
        return 'in a state the dump does not say';
    }

    return state >= 0 ? 'suspended at an await' : state === -1 ? 'running, or not yet started' : state === -2 ? 'finished' : `in state ${String(state)}`;
}

/** What a call awaits that is no task: an async iterator, by its method, or an object of a type the program or .NET made for it. */
const sourceWords = (type: string): string => (/>d__\d+$/.test(type) ? `${methodWords(`${type}.MoveNext`)}, an async iterator` : `a ${csharpName(type)}`);

/** What a frame of a chain of awaits is, in words, without its address. */
export function frameWords(frame: AsyncFrame): string {
    switch (frame.kind) {
        case 'state-machine':
            return `${frame.method === null ? csharpName(frame.stateMachineType ?? frame.type) : methodWords(frame.method)}, ${stateWords(frame.state)}`;
        case 'runtime-async-method':
            return `${frame.method === null ? 'an async method whose name the dump does not hold' : methodWords(frame.method)}, ${stateWords(frame.state)}`;
        case 'promise':
            return `a ${csharpName(frame.type)} that its owner completes, such as a TaskCompletionSource`;
        case 'delegate':
            return frame.method === null ? `a ${csharpName(frame.type)} that runs a delegate` : `a task that runs ${methodWords(frame.method)}`;
        case 'when-all':
            return 'Task.WhenAll, which completes when all its tasks have';
        case 'when-any':
            return 'Task.WhenAny, which completes when one of its tasks has';
        case 'delay':
            return 'Task.Delay, which a timer completes';
        case 'semaphore-wait':
            return 'SemaphoreSlim.WaitAsync, which waits for the semaphore';
        case 'runtime-async':
            return frame.method === null
                ? 'a call that .NET runs without a state machine (runtime async), and that was not suspended'
                : `the task of ${methodWords(frame.method)}`;
        case 'blocking-wait':
            return frame.waitingThread === null
                ? 'a thread that blocks until it completes'
                : `thread ${String(frame.waitingThread.managedThreadId)}, which blocks until it completes`;
        case 'runtime-async-continuation':
            return frame.awaits === null ? 'an await of a call that .NET runs without a state machine (runtime async)' : sourceWords(frame.awaits.type);
        case 'other':
            return `a ${csharpName(frame.type)}`;
    }
}

/** A frame of a chain of awaits with the frames that await it, or block on it: one level deeper, right after it. */
export interface AwaitNode {
    readonly frame: AsyncFrame;
    readonly children: AwaitNode[];
}

/**
 * A chain's frames as the tree of who awaits whom. The runtime keeps a call that it runs without a state machine as
 * several objects, of which only the suspended methods say who waits: how the call awaits is left out under what it
 * awaits, and the call's task under its outermost method.
 */
export const callTree = (frames: readonly AsyncFrame[]): AwaitNode[] => awaitTree(frames).map(withCallsOnly);

function withCallsOnly({ frame, children }: AwaitNode): AwaitNode {
    return { frame, children: children.flatMap((child) => (onlyJoins(child, frame) ? withCallsOnly(child).children : [withCallsOnly(child)])) };
}

/** Whether a frame only joins the parts of one call that the runtime runs without a state machine. */
const onlyJoins = ({ frame, children }: AwaitNode, above: AsyncFrame): boolean =>
    !frame.repeated &&
    (frame.kind === 'runtime-async-continuation' ? children.length > 0 : frame.kind === 'runtime-async' && above.kind === 'runtime-async-method');

/** A chain's frames as the tree their depths make: each frame under the nearest frame before it one level up. */
export function awaitTree(frames: readonly AsyncFrame[]): AwaitNode[] {
    const roots: AwaitNode[] = [];
    const path: AwaitNode[] = [];
    for (const frame of frames) {
        path.length = Math.min(path.length, Math.max(frame.depth, 0));
        const node: AwaitNode = { frame, children: [] };
        const parent = path.at(-1);
        if (parent === undefined) {
            roots.push(node);
        } else {
            parent.children.push(node);
        }

        path.push(node);
    }

    return roots;
}

/**
 * What a frame and those under it do, without addresses or threads: frames with the same shape wait the same way. The
 * frames under it count by kind, not by number, so that calls that wait alike read as one.
 */
export function awaitShape(node: AwaitNode): string {
    const { frame } = node;
    const own = `${frame.kind} ${frame.method ?? frame.stateMachineType ?? frame.type} ${frame.kind === 'blocking-wait' ? '' : String(frame.state)}${frame.repeated ? ' again' : ''}${frame.wait === null ? '' : ` ${frame.wait}`}`;
    const under = [...new Set(node.children.map(awaitShape))].sort();
    return under.length === 0 ? own : `${own} (${under.join(', ')})`;
}

/** Frames of the same shape together, in the order of the first of each. */
export function alike(nodes: readonly AwaitNode[]): AwaitNode[][] {
    const groups = new Map<string, AwaitNode[]>();
    for (const node of nodes) {
        const shape = awaitShape(node);
        groups.set(shape, [...(groups.get(shape) ?? []), node]);
    }

    return [...groups.values()];
}

/**
 * The frames, once for each object. Chains that lead to the same call each list it, and so does a chain that reaches it
 * in two ways, so frames that wait alike can be fewer objects.
 */
export const objectsOf = (nodes: readonly AwaitNode[]): AwaitNode[] => [...new Map(nodes.map((n) => [n.frame.address, n])).values()];

/** What a chain's frames do, which tells chains that wait the same way apart from others. */
export const chainSignature = (chain: AsyncChain): string =>
    [`${chain.wait?.verdict ?? ''} ${chain.wait?.reachedFrom?.name ?? ''} ${chain.wait?.field ?? ''}`, ...callTree(chain.frames).map(awaitShape)].join('\n');

/** The chains of one page that wait the same way, together, in the order of their first chain. */
export function chainGroups(chains: readonly AsyncChain[]): { readonly chains: readonly AsyncChain[]; readonly signature: string }[] {
    const groups = new Map<string, AsyncChain[]>();
    for (const chain of chains) {
        const signature = chainSignature(chain);
        groups.set(signature, [...(groups.get(signature) ?? []), chain]);
    }

    return [...groups].map(([signature, same]) => ({ signature, chains: same }));
}
