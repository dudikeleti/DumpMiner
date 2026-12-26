import type { ReactNode } from 'react';
import { renderToStaticMarkup } from 'react-dom/server';
import { afterEach, describe, expect, it, vi } from 'vitest';
import goldenAsync from '../../../tests/golden/1.3/async-report.json';
import goldenThreadPool from '../../../tests/golden/1.3/threadpool-report.json';
import goldenTimers from '../../../tests/golden/1.3/timer-report.json';
import { setExpert } from '../app/expert';
import type { HostClient } from '../host/client';
import type { AsyncChain, AsyncReport, ThreadPoolReport } from '../host/protocol';
import { ThreadsLists, ThreadsNav } from './AsyncViews';
import {
    allBusy,
    asyncSummary,
    awaitTree,
    callTree,
    chainGroups,
    chainWaitWords,
    duration,
    firesWords,
    methodWords,
    poolSummary,
    stateWords,
    waitCountsWords,
    type AwaitNode,
} from './async-words';
import { ExploreContext, type Explorer } from './context';
import { ask, ExploreSession, PAGE, type Query } from './explore-session';
import { describePlace, Navigation, tabStart, threadsListPlace } from './places';
import { textOf } from '../testing/text';

const tick = () => new Promise((resolve) => setTimeout(resolve, 0));

/** The host's answers, by its client's method names, as the golden documents have them. */
const GOLDEN: Record<string, unknown> = { threadPool: goldenThreadPool, timers: goldenTimers, asyncCalls: goldenAsync };

/** An explorer whose session already holds the answers to the queries given, as a view finds them after its first render. */
async function explorer(queries: readonly Query[], answers: Record<string, unknown> = GOLDEN) {
    const client = Object.fromEntries(Object.entries(answers).map(([method, result]) => [method, vi.fn(() => Promise.resolve(structuredClone(result)))]));
    const session = new ExploreSession(client as unknown as HostClient, 'h-1');
    for (const query of queries) {
        session.ask(query);
    }

    await tick();
    const value: Explorer = { go: vi.fn(), replace: vi.fn(), session, dumpPath: '/dumps/shop.dmp' };
    const render = (node: ReactNode) => renderToStaticMarkup(<ExploreContext value={value}>{node}</ExploreContext>);
    return { client, session, render, text: (node: ReactNode) => textOf(render(node)) };
}

afterEach(() => setExpert(false));

const chain = (number: number, frames: Partial<AsyncChain['frames'][number]>[], rooted = true): AsyncChain => {
    const [template] = (goldenAsync as unknown as AsyncReport).chains?.items[0]?.frames ?? [];
    if (template === undefined) {
        throw new Error('The golden async report has no frame.');
    }

    return { number, frameCount: frames.length, frames: frames.map((f) => ({ ...template, ...f })), rooted, root: null, wait: null };
};

describe('the threads view lists', () => {
    it('lead from the threads to the thread pool, the timers and the async calls, the one shown marked', async () => {
        const { render } = await explorer([]);
        const markup = render(<ThreadsNav current="timers" />);
        expect(textOf(markup)).toBe('Threads and locksThread poolTimersAsync calls');
        expect(markup).toContain('<li aria-current="page"><b>Timers</b></li>');
        expect(markup.match(/role="link"/g)).toHaveLength(3);
    });

    it('are places of the threads tab that back and forward name, each starting at its first page', () => {
        expect(threadsListPlace(null)).toEqual(tabStart('threads'));
        expect(threadsListPlace('pool')).toEqual({ tab: 'threads', thread: null, view: 'pool' });
        expect(threadsListPlace('async', 100)).toEqual({ tab: 'threads', thread: null, view: 'async', skip: 100 });
        expect(['pool', 'timers', 'async'].map((list) => describePlace(threadsListPlace(list as 'pool')))).toEqual([
            'the thread pool',
            'the timers',
            'the async calls',
        ]);
        const navigation = new Navigation();
        navigation.go(threadsListPlace('pool'));
        expect(navigation.placeInTab('threads')).toEqual(threadsListPlace('pool'));
    });

    it('ask the host for one page, and for the chains of tasks alone only when asked', async () => {
        const { client } = await explorer([ask.threadpool(), ask.timers(100), ask.async(), ask.async(0, true)]);
        expect(client.threadPool).toHaveBeenCalledWith({ handle: 'h-1', skip: 0, top: PAGE }, expect.any(AbortSignal));
        expect(client.timers).toHaveBeenCalledWith({ handle: 'h-1', skip: 100, top: PAGE }, expect.any(AbortSignal));
        expect(client.asyncCalls).toHaveBeenNthCalledWith(1, { handle: 'h-1', skip: 0, top: PAGE }, expect.any(AbortSignal));
        expect(client.asyncCalls).toHaveBeenNthCalledWith(2, { handle: 'h-1', skip: 0, top: PAGE, includeTaskOnlyChains: true }, expect.any(AbortSignal));
    });
});

describe('the thread pool', () => {
    it('says in one sentence how much work waits, how many workers are busy and how far the pool can grow', async () => {
        const { text } = await explorer([ask.threadpool()]);
        const shown = text(<ThreadsLists view="pool" skip={0} />);
        expect(shown).toContain('3 work items wait in the queues; 2 of 3 workers are busy; the pool can grow to 32,767 workers.');
        expect(shown).not.toContain('Every worker is busy');
        expect(shown).not.toContain('threadpool -wi');
    });

    it('groups the waiting work items by what they run, in words, and the threads by what they do', async () => {
        const { render } = await explorer([ask.threadpool()]);
        const markup = render(<ThreadsLists view="pool" skip={0} />);
        const shown = textOf(markup);
        expect(shown).toContain('2a lambda in QuoteClient.Prefetcha callback queued with ThreadPool.QueueUserWorkItem');
        expect(shown).toContain('1QuoteClient.GetQuoteAsyncan async method that resumes after an await');
        expect(shown).toContain('Workers: 4, 6, 7');
        expect(shown).toContain('Gate thread, which adds workers when work waits: 5');
        expect(shown).toContain('the own queue of thread 4');
        expect(markup).toContain('<table class="changes explore-table pool-items">');
    });

    it('shows an expert the counters under the names SOS gives them, every item with its address, and the SOS command', async () => {
        setExpert(true);
        const { render } = await explorer([ask.threadpool()]);
        const markup = render(<ThreadsLists view="pool" skip={0} />);
        const shown = textOf(markup);
        for (const fact of ['CPU utilization3%', 'Workers Total3', 'Workers Running2', 'Workers Idle1', 'Worker Min Limit4', 'Worker Max Limit32,767']) {
            expect(shown).toContain(fact);
        }

        expect(shown).toContain('[Global]0x7f16a9c11ec0 System.Threading.QueueUserWorkItemCallbackDefaultContext');
        expect(shown).toContain('Shop.Quotes.QuoteClient+<>c__DisplayClass4_0.<Prefetch>b__0');
        expect(shown).toContain('[Local 0]0x7f16a9c13120');
        expect(shown).toContain('threadpool -wi');
    });

    it('names the worker that made a local queue after it exited, as the runtime keeps the queue listed until it finalizes the worker’s state', async () => {
        const golden = goldenThreadPool as unknown as ThreadPoolReport;
        const exited: ThreadPoolReport = {
            ...golden,
            queues: golden.queues?.map((q) => (q.kind === 'local' ? { ...q, owner: null, exitedOwner: 9 } : q)) ?? null,
            workItems:
                golden.workItems === null
                    ? null
                    : { ...golden.workItems, items: golden.workItems.items.map((i) => (i.queue === 'local' ? { ...i, owner: null, exitedOwner: 9 } : i)) },
        };
        const { render } = await explorer([ask.threadpool()], { ...GOLDEN, threadPool: exited });
        expect(textOf(render(<ThreadsLists view="pool" skip={0} />))).toContain('the own queue of thread 9, which has exited');
        setExpert(true);
        expect(textOf(render(<ThreadsLists view="pool" skip={0} />))).toContain('[Local 0]0x7f16a9c131209 (exited)');
    });

    it('says when every worker is busy while work waits', () => {
        const report = goldenThreadPool as unknown as ThreadPoolReport;
        const busy = { ...report, counters: report.counters === null ? null : { ...report.counters, workersRunning: 3, workersIdle: 0 } };
        expect(allBusy(report)).toBe(false);
        expect(allBusy(busy)).toBe(true);
        expect(allBusy({ ...busy, queuedWorkItems: 0 })).toBe(false);
        expect(poolSummary({ ...report, counters: null, queuedWorkItems: null })).toBe('');
        expect(poolSummary({ ...report, counters: null, queuedWorkItems: 1 })).toBe('1 work item waits in the queues.');
    });
});

describe('the timers', () => {
    it('say what each timer calls and how often, a System.Timers.Timer by its Elapsed handler', async () => {
        const { text } = await explorer([ask.timers()]);
        const shown = text(<ThreadsLists view="timers" skip={0} />);
        expect(shown).toContain('2 timers are set: 2 fire again and again, 0 once.');
        expect(shown).toContain('1PriceWatcher.RefreshSystem.Threading.Timerevery 1\u00a0min');
        expect(shown).toContain('System.Timers.Timerevery 10\u00a0sAuditFlusher.OnFlush');
        expect(shown).not.toContain('timerinfo');
    });

    it('show an expert each timer as timerinfo lists it', async () => {
        setExpert(true);
        const { text } = await explorer([ask.timers()]);
        const shown = text(<ThreadsLists view="timers" skip={0} />);
        expect(shown).toContain('0x7fe131c49040(L) queue 110,00010,000System.Timers.Timer.MyTimerCallback raises Elapsed for Shop.Audit.AuditFlusher.OnFlush');
        expect(shown).toContain('0x7fe131c48ff8 System.Object');
        expect(shown).toContain('10x7fe131c0b6a802');
        expect(shown).toContain('timerinfo');
    });

    it('put a time in the largest unit that keeps it short', () => {
        expect([5, 1_000, 1_500, 60_000, 90_000, 3_600_000, 5_400_000].map(duration)).toEqual([
            '5\u00a0ms',
            '1\u00a0s',
            '1.5\u00a0s',
            '1\u00a0min',
            '1.5\u00a0min',
            '1\u00a0h',
            '1.5\u00a0h',
        ]);
        // To the exact time, not to a rounded one: HttpClient gives a request 100 seconds, which no 1.7 min is.
        expect([1_234, 100_000, 135_000, 400_000, 5_000_000].map(duration)).toEqual([
            '1,234\u00a0ms',
            '100\u00a0s',
            '135\u00a0s',
            '400\u00a0s',
            '5,000\u00a0s',
        ]);
        expect(firesWords({ dueTime: 3_600_000, period: null })).toBe('once, 1\u00a0h after it was set');
    });
});

describe('the async calls', () => {
    it('follow each chain from what is awaited out to the thread that blocks on it, in words', async () => {
        const { render } = await explorer([ask.async()]);
        const markup = render(<ThreadsLists view="async" skip={0} />);
        const shown = textOf(markup);
        expect(shown).toContain(
            '3 async method calls are in progress, in 2 chains of awaits. 3 tasks in all have not completed. 2 calls wait forever: no code can complete what they wait for.',
        );
        expect(shown).toContain('1QuoteClient.GetQuoteAsync11 can still end');
        expect(shown).toContain(
            'sync over async, which holds that thread for as long as the awaits takeThe calls wait for the task of a TaskCompletionSource that the static field QuoteClient.Pending references, so code that does not wait can still complete it.Still referenced',
        );
        expect(shown).toContain(
            'A chain of awaits (3 links)a Task<decimal> that its owner completes, such as a TaskCompletionSourceawaited by QuoteClient.GetQuoteAsync, suspended at an awaitwaited for by thread 4, which blocks until it completes: sync over async',
        );
        expect(shown).toContain('Still referenced, by Shop.Quotes.QuoteClient.Pending.');
        expect(markup).toMatch(/role="radiogroup"[^>]*><span class="view-switch-label" id="[^"]+">Chains to list<\/span>/);
        expect(shown).not.toContain('dumpasync');
    });

    it('show an expert each chain as dumpasync lists it, with the SOS command for the chains listed', async () => {
        setExpert(true);
        const { session, text } = await explorer([ask.async(), ask.async(0, true)]);
        const shown = text(<ThreadsLists view="async" skip={0} />);
        expect(shown).toContain(
            'STACK 1 · 3 frames · rooted by Shop.Quotes.QuoteClient.Pending · completion-source can-end from Shop.Quotes.QuoteClient.Pending',
        );
        expect(shown).toContain('promise-task waiting-for-activation can-end');
        expect(shown).toContain('10x7f16a9c2b4280x7f23437ab1000Shop.Quotes.QuoteClient+<GetQuoteAsync>d__6');
        expect(shown).toContain('<>u__1 0x7f16a9c2b460 0x7f23437ab9c8 System.Runtime.CompilerServices.TaskAwaiter<System.Decimal> 0x7f16a9c108b0');
        expect(shown).toContain('thread 4 waits');
        session.kept.set('async.tasks', true);
        expect(text(<ThreadsLists view="async" skip={0} />)).toContain('dumpasync --tasksdumpasync --stats');
    });

    it('number the chains as dumpasync --tasks lists them, whether or not the list shows the chains of tasks alone', async () => {
        setExpert(true);
        const report = goldenAsync as unknown as AsyncReport;
        const asyncCalls = { ...report, counts: { ...report.counts, runtimeAsyncMethods: 0 } };
        const { session, text } = await explorer([ask.async(), ask.async(0, true)], { ...GOLDEN, asyncCalls });
        expect(text(<ThreadsLists view="async" skip={0} />)).toContain('dumpasync --tasksdumpasync --statsThe STACK numbers are those of dumpasync --tasks');
        session.kept.set('async.tasks', true);
        expect(text(<ThreadsLists view="async" skip={0} />)).not.toContain('The STACK numbers');
    });

    it('list the methods of a call that runs without a state machine as calls that await each other, from the source they wait for', async () => {
        const { render } = await explorer([ask.async()]);
        const shown = textOf(render(<ThreadsLists view="async" skip={0} />));
        expect(shown).toContain('1StockFeed.ReadUpdateAsync11 waits forever');
        expect(shown).toContain(
            'A chain of awaits (3 links)a BlockedReadAsyncOperation<int>awaited by StockFeed.ReadUpdateAsync, suspended at an awaitawaited by StockFeed.FollowAsync, suspended at an awaitThe calls wait for the source of a ValueTask that nothing but calls that wait references, so no code can complete it: they wait forever.',
        );
        setExpert(true);
        const expert = textOf(render(<ThreadsLists view="async" skip={0} />));
        expect(expert).toContain('Methods suspended in runtime async2');
        expect(expert).toContain('1Shop.Stock.StockFeed.FollowAsync runtime async1');
        expect(expert).toContain('Continuation_24_0_2 of Shop.Stock.StockFeed.ReadUpdateAsync');
        expect(expert).toContain('starts another STACK at its task, so its numbers differ from those here.');
    });

    it('leave out what only joins the parts of a call that runs without a state machine, and nothing else', () => {
        const [root] = callTree(
            chain(1, [
                { depth: 0, kind: 'promise' },
                { depth: 1, kind: 'runtime-async-continuation' },
                { depth: 2, kind: 'runtime-async-method', method: 'Shop.Stock.StockFeed.ReadUpdateAsync' },
                { depth: 3, kind: 'runtime-async', method: 'Shop.Stock.StockFeed.ReadUpdateAsync' },
                { depth: 4, kind: 'state-machine' },
                { depth: 4, kind: 'runtime-async-continuation' },
                { depth: 1, kind: 'runtime-async', method: null, repeated: true },
            ]).frames,
        );
        const kinds = (nodes: readonly AwaitNode[]): unknown[] => nodes.map((n) => [n.frame.kind, ...kinds(n.children)]);
        expect(kinds(root === undefined ? [] : [root])).toEqual([
            ['promise', ['runtime-async-method', ['state-machine'], ['runtime-async-continuation']], ['runtime-async']],
        ]);
    });

    it('put the calls that await the same task alike together, under it, with every thread that blocks on one', async () => {
        const report = goldenAsync as unknown as AsyncReport;
        const [task, call, wait] = report.chains?.items.find((c) => c.number === 1)?.frames ?? [];
        if (task === undefined || call === undefined || wait === undefined) {
            throw new Error('The golden async report has no chain of three frames.');
        }

        const frames = [
            task,
            call,
            wait,
            { ...call, address: '0x7f16a9c2b600' },
            { ...wait, address: '0x7f16a9c2b700', waitingThread: { managedThreadId: 9, osThreadId: 6500 } },
        ];
        const tree = awaitTree(frames);
        expect(tree.map((n) => n.children.map((c) => c.children.length))).toEqual([[1, 1]]);
        const chains = { total: 1, skip: 0, truncated: false, items: [{ ...chain(1, []), frames, frameCount: 5, rooted: true }] };
        const { text } = await explorer([ask.async()], { asyncCalls: { ...report, chains } });
        expect(text(<ThreadsLists view="async" skip={0} />)).toContain(
            'A chain of awaits (3 links)a Task<decimal> that its owner completes, such as a TaskCompletionSourceawaited by QuoteClient.GetQuoteAsync, suspended at an await (2 calls)waited for by threads 4, 9, which block until it completes: sync over async, which holds those threads for as long as the awaits take',
        );
    });

    it('count a call that many chains lead to once, and name the thread that blocks on it once', async () => {
        const report = goldenAsync as unknown as AsyncReport;
        const [task, call, wait] = report.chains?.items.find((c) => c.number === 1)?.frames ?? [];
        if (task === undefined || call === undefined || wait === undefined) {
            throw new Error('The golden async report has no chain of three frames.');
        }

        const at = (group: number, i: number) => `0x7f16a9${String(group)}${String(i).padStart(5, '0')}`;
        // Six orders in two batches of three. One call awaits each batch, and a thread blocks on each of those calls.
        const orders = (threads: readonly (number | null)[]) =>
            [0, 1, 2, 3, 4, 5].map((i) => {
                const batch = Math.floor(i / 3) % threads.length;
                const thread = threads[batch] ?? null;
                const frames = [
                    { ...task, address: at(1, i) },
                    { ...call, address: at(2, i) },
                    { ...task, address: at(3, batch), kind: 'when-all' as const, depth: 2 },
                    { ...call, address: at(4, batch), depth: 3, method: 'Shop.Orders.Checkout.PlaceAllAsync' },
                    {
                        ...wait,
                        address: at(5, batch),
                        depth: 4,
                        waitingThread: thread === null ? null : { managedThreadId: thread, osThreadId: 6400 + thread },
                    },
                ];
                return { ...chain(i + 1, []), frames, frameCount: frames.length };
            });
        const shown = async (items: AsyncChain[]) => {
            const { text } = await explorer([ask.async()], { asyncCalls: { ...report, chains: { total: items.length, skip: 0, truncated: false, items } } });
            return text(<ThreadsLists view="async" skip={0} />);
        };
        const each =
            '6 chains alike (5 links each)a Task<decimal> that its owner completes, such as a TaskCompletionSourceawaited by QuoteClient.GetQuoteAsync, suspended at an await (6 calls)awaited by Task.WhenAll, which completes when all its tasks have';

        expect(await shown(orders([4]))).toContain(
            `${each}awaited by Checkout.PlaceAllAsync, suspended at an awaitwaited for by thread 4, which blocks until it completes: sync over async, which holds that thread for as long as the awaits take`,
        );
        const two = `${each} (2 of them)awaited by Checkout.PlaceAllAsync, suspended at an await (2 calls)waited for by`;
        expect(await shown(orders([4, 9]))).toContain(`${two} threads 4, 9, which block until it completes: sync over async`);
        expect(await shown(orders([4, null]))).toContain(
            `${two} thread 4, which blocks until it completes (and 1 thread the dump does not name): sync over async`,
        );
        // One thread that blocks on both, as its stack holds two waits.
        expect(await shown(orders([4, 4]))).toContain(`${two} thread 4, which blocks until it completes: sync over async`);
    });

    it('say which calls can never go on, and keep chains whose waits differ apart', () => {
        const report = goldenAsync as unknown as AsyncReport;
        const hung = { kind: 'completion-source', verdict: 'hung', reachedFrom: null, field: null } as const;
        const a = {
            ...chain(1, [
                { depth: 0, kind: 'promise' },
                { depth: 1, wait: 'hung' },
            ]),
            wait: hung,
        };
        const b = {
            ...chain(2, [
                { depth: 0, kind: 'promise' },
                { depth: 1, wait: 'can-end' },
            ]),
            wait: { ...hung, verdict: 'can-end' as const },
        };
        expect(chainGroups([a, b]).map((g) => g.chains.map((x) => x.number))).toEqual([[1], [2]]);
        expect(chainWaitWords(hung)).toBe(
            'The calls wait for the task of a TaskCompletionSource that nothing but calls that wait references, so no code can complete it: they wait forever.',
        );
        expect(chainWaitWords({ ...hung, kind: 'circle' })).toBe('The calls await each other in a circle, so none can complete: they wait forever.');
        expect(chainWaitWords({ ...hung, kind: 'application-start' })).toBe(
            'The calls wait for the application to have started, and its host signals that only once they have returned: it never starts.',
        );
        expect(chainWaitWords({ kind: 'semaphore', verdict: 'unheld-lock', reachedFrom: null, field: 'Shop.Prices.PriceBook._gate' })).toBe(
            'The calls wait for a SemaphoreSlim that PriceBook._gate keeps as a lock, and no call or thread that can still run holds it: unless code releases it through that field, they wait forever.',
        );
        const unread = { kind: 'value-task-source', verdict: 'unread-channel', reachedFrom: null, field: 'Shop.Mail.LetterQueue._letters' } as const;
        expect(chainWaitWords(unread)).toBe(
            'The calls wait to write to the channel LetterQueue._letters that is full, and no async call, thread or timer that can still run reads it: they wait forever unless code that did not run yet does.',
        );
        expect(chainWaitWords({ ...unread, field: null })).toContain('wait to write to a channel that is full');
        expect(chainWaitWords({ kind: 'value-task-source', verdict: 'not-checked', reachedFrom: null, field: null })).toBe(
            'The calls wait for the source of a ValueTask that nothing but calls that wait references, and its type does not say whether it completed.',
        );
        expect(waitCountsWords({ hung: 40, unheldLock: 0, onlyStaticFields: 0, notChecked: 2, canEnd: 1, unreadChannel: 0 })).toBe(
            '40 wait forever, 2 not checked, 1 can still end',
        );
        const [method] = report.methods;
        if (method === undefined) {
            throw new Error('The golden async report has no method.');
        }

        const stuck = {
            ...report,
            methods: [{ ...method, waits: { hung: 40, unheldLock: 3, onlyStaticFields: 0, notChecked: 0, canEnd: 0, unreadChannel: 16 } }],
        };
        expect(asyncSummary(stuck)).toContain(
            'have not completed. 40 calls wait forever: no code can complete what they wait for; 3 calls wait for a lock that nothing that can still run holds; 16 calls wait to write to a full channel that nothing that can still run reads.',
        );
        expect(asyncSummary({ ...report, methods: [{ ...method, waits: null }] })).toMatch(/have not completed\.$/);
    });

    it('put the chains of a page that wait the same way together, and name each frame', () => {
        const a = chain(1, [{ depth: 0, kind: 'promise' }, { depth: 1 }]);
        const b = chain(2, [{ depth: 0, kind: 'promise' }, { depth: 1 }], false);
        const c = chain(3, [{ depth: 0, kind: 'delay', type: 'System.Threading.Tasks.Task+DelayPromise' }]);
        expect(chainGroups([a, c, b]).map((g) => g.chains.map((x) => x.number))).toEqual([[1, 2], [3]]);
        expect([-2, -1, 0, 3, -3, null].map(stateWords)).toEqual([
            'finished',
            'running, or not yet started',
            'suspended at an await',
            'suspended at an await',
            'in state -3',
            'in a state the dump does not say',
        ]);
    });

    it('name a method as its source does, from the name the compiler gave it', () => {
        expect(methodWords('Shop.Quotes.QuoteClient+<GetQuoteAsync>d__6.MoveNext')).toBe('QuoteClient.GetQuoteAsync');
        expect(methodWords('Shop.Quotes.QuoteClient+<>c__DisplayClass4_0.<Prefetch>b__0')).toBe('a lambda in QuoteClient.Prefetch');
        expect(methodWords('Shop.Quotes.QuoteClient+<>c.<Prefetch>b__4_0')).toBe('a lambda in QuoteClient.Prefetch');
        expect(methodWords('Shop.Quotes.QuoteClient.<Prefetch>g__Load|4_0')).toBe('Load, a local function in QuoteClient.Prefetch');
        expect(methodWords('Program+<>c.<<Main>$>b__0_0')).toBe('a lambda in Program.<Main>$');
        expect(methodWords('Shop.Pricing.PriceWatcher.Refresh')).toBe('PriceWatcher.Refresh');
        expect(methodWords('System.Threading.Tasks.Task+CancellationPromise<System.Decimal>+<>c.ctor>b__3_1')).toBe(
            'a lambda in the constructor of Task.CancellationPromise<decimal>',
        );
        expect(methodWords('Shop.Cache+<>c.<.cctor>b__9_0')).toBe('a lambda in the static constructor of Cache');
    });
});
