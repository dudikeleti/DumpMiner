import type { AsyncChain, AsyncFrame, AsyncReport, QueuedTimer, ThreadPoolReport, TimerReport } from '../host/protocol';
import { count, plural, shortName } from '../report/format';

type Callback = NonNullable<QueuedTimer['callback']>;
type WorkItemKind = ThreadPoolReport['callbacks'][number]['kind'];
type TimerKind = TimerReport['callbacks'][number]['kind'];

/**
 * A method by the name its source gives it, from the name the compiler gave it: an async method's `MoveNext` is the
 * method, a lambda is named after the method it is in, and a local function after its own name and that method.
 */
export function methodWords(name: string): string {
    const moveNext = /^(.+)\+<([^>]+)>d__\d+\.MoveNext$/.exec(name);
    if (moveNext?.[1] !== undefined && moveNext[2] !== undefined) {
        return shortName(`${moveNext[1]}.${moveNext[2]}`);
    }

    // A lambda in a constructor, whose name the runtime cuts after the dot of `<.ctor>`, as SOS prints it too.
    const constructor = /^(.+?)\+<>c(?:__DisplayClass[\d_]+)?\.(?:<\.)?(c?ctor)>b__[\d_]+$/.exec(name);
    if (constructor?.[1] !== undefined) {
        return `a lambda in the ${constructor[2] === 'cctor' ? 'static constructor' : 'constructor'} of ${typeWords(constructor[1])}`;
    }

    const lambda = /^(.+?)\+<>c(?:__DisplayClass[\d_]+)?\.<([^>]+)>b__[\d_]+$/.exec(name);
    if (lambda?.[1] !== undefined && lambda[2] !== undefined) {
        return `a lambda in ${shortName(`${lambda[1]}.${lambda[2]}`)}`;
    }

    const local = /^(.+?)(?:\+<>c__DisplayClass[\d_]+)?\.<([^>]+)>g__([^|]+)\|[\d_]+$/.exec(name);
    if (local?.[1] !== undefined && local[2] !== undefined && local[3] !== undefined) {
        return `${local[3]}, a local function in ${shortName(`${local[1]}.${local[2]}`)}`;
    }

    return shortName(name);
}

/** A type without the namespaces of its name and of its type arguments: `Task<Decimal>`. */
export const typeWords = (type: string): string => type.replace(/(?:[A-Za-z_]\w*\.)+(?=[A-Za-z_])/g, '');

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

/** A time in milliseconds, in the largest unit that keeps it a whole number or one decimal: 1.5 min, 2 h. */
export function duration(ms: number): string {
    const units: readonly [number, string][] = [
        [3_600_000, 'h'],
        [60_000, 'min'],
        [1_000, 's'],
    ];
    for (const [size, unit] of units) {
        if (ms >= size) {
            return `${decimal.format(ms / size)} ${unit}`;
        }
    }

    return `${count(ms)} ms`;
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

/** The async calls in progress in one sentence. */
export function asyncSummary(report: AsyncReport): string {
    const { counts } = report;
    if (counts.tasks === 0) {
        return 'No async call is in progress: the heap holds no task that has not completed.';
    }

    const calls = `${plural(counts.stateMachines, 'async method call')} ${counts.stateMachines === 1 ? 'is' : 'are'} in progress`;
    const chains = `in ${plural(counts.chains, 'chain')} of awaits`;
    const garbage = counts.tasks - counts.live;
    return `${calls}, ${chains}. ${plural(counts.tasks, 'task')} in all ${counts.tasks === 1 ? 'has' : 'have'} not completed${garbage > 0 ? `, ${count(garbage)} of them garbage` : ''}.`;
}

/** A state machine's state in words: the await it is suspended at, or that it runs. */
export function stateWords(state: number | null): string {
    if (state === null) {
        return 'in a state the dump does not say';
    }

    return state >= 0 ? 'suspended at an await' : state === -1 ? 'running, or not yet started' : state === -2 ? 'finished' : `in state ${String(state)}`;
}

/** What a frame of a chain of awaits is, in words, without its address. */
export function frameWords(frame: AsyncFrame): string {
    switch (frame.kind) {
        case 'state-machine':
            return `${frame.method === null ? shortName(frame.stateMachineType ?? frame.type) : shortName(frame.method)}, ${stateWords(frame.state)}`;
        case 'promise':
            return `a ${typeWords(frame.type)} that its owner completes, such as a TaskCompletionSource`;
        case 'delegate':
            return frame.method === null ? `a ${typeWords(frame.type)} that runs a delegate` : `a task that runs ${methodWords(frame.method)}`;
        case 'when-all':
            return 'Task.WhenAll, which completes when all its tasks have';
        case 'when-any':
            return 'Task.WhenAny, which completes when one of its tasks has';
        case 'delay':
            return 'Task.Delay, which a timer completes';
        case 'semaphore-wait':
            return 'SemaphoreSlim.WaitAsync, which waits for the semaphore';
        case 'runtime-async':
            return 'a call that the runtime runs as async (runtime async)';
        case 'blocking-wait':
            return frame.waitingThread === null
                ? 'a thread that blocks until it completes'
                : `thread ${String(frame.waitingThread.managedThreadId)}, which blocks until it completes`;
        case 'runtime-async-continuation':
            return frame.suspendedMethods === null ? 'a runtime-async call' : `a runtime-async call with ${plural(frame.suspendedMethods, 'suspended method')}`;
        case 'other':
            return `a ${typeWords(frame.type)}`;
    }
}

/** A frame of a chain of awaits with the frames that await it, or block on it: one level deeper, right after it. */
export interface AwaitNode {
    readonly frame: AsyncFrame;
    readonly children: AwaitNode[];
}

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
    const own = `${frame.kind} ${frame.method ?? frame.stateMachineType ?? frame.type} ${frame.kind === 'blocking-wait' ? '' : String(frame.state)}${frame.repeated ? ' again' : ''}`;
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

/** What a chain's frames do, which tells chains that wait the same way apart from others. */
export const chainSignature = (chain: AsyncChain): string => awaitTree(chain.frames).map(awaitShape).join('\n');

/** The chains of one page that wait the same way, together, in the order of their first chain. */
export function chainGroups(chains: readonly AsyncChain[]): { readonly chains: readonly AsyncChain[]; readonly signature: string }[] {
    const groups = new Map<string, AsyncChain[]>();
    for (const chain of chains) {
        const signature = chainSignature(chain);
        groups.set(signature, [...(groups.get(signature) ?? []), chain]);
    }

    return [...groups].map(([signature, same]) => ({ signature, chains: same }));
}
