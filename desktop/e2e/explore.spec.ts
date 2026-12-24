import { expect, type Locator, type Page } from '@playwright/test';
import { mkdtemp, readdir, readFile, realpath, rm } from 'node:fs/promises';
import { tmpdir } from 'node:os';
import { dirname, join } from 'node:path';
import catalog from '../../tests/golden/1.3/query-catalog.json' with { type: 'json' };
import { bytes, count, csharpMember, csharpName, ordinal, plural } from '../src/report/format';
import {
    answered,
    expectExplorer,
    lockArrow,
    waitArrows,
    expectGraphTextFits,
    type CliLocks,
    type CliObject,
    type CliObjects,
    type CliRoots,
    type CliTypes,
    exploreWithCli,
    expectModules,
    expectThreads,
} from './explorer';
import { frameWords } from '../src/explore/async-words';
import { sandboxWords, verdictWords } from '../src/explore/reproduce-words';
import { methodTitle } from '../src/explore/threads';
import type {
    AnalysisReport,
    AsyncReport,
    FinalizerQueueReport,
    HeapQueryReport,
    HeapQueryResult,
    HeapQueryValue,
    MemberUsage,
    MemberUsageReport,
    ModuleReport,
    ObjectListReport,
    ObjectReport,
    ReproduceReport,
    SyncBlockReport,
} from '../src/host/protocol';
import {
    analyze,
    choose,
    cliJson,
    corpus,
    corpusDump,
    expectAccessible,
    expectHost,
    expectKeyboardReachesEverything,
    expectReadsWell,
    runCommand,
    test,
} from './support';

interface CliReferenceField {
    name: string;
    kind: string;
    address: string | null;
}

interface CliReferences {
    fields: CliReferenceField[] | null;
    elements: { truncated: boolean; items: { index: number; kind: string; address: string | null; fields: CliReferenceField[] | null }[] } | null;
}

interface CliReferrer {
    address: string;
    kind: string;
    field: string | null;
    index: number | null;
}

interface CliReferrers {
    roots: { kind: string; name: string }[] | null;
    referrers: { total: number; items: CliReferrer[] } | null;
}

interface CliChains {
    roots: { items: { root: { kind: string; name: string }; length: number; omittedAfter: number | null; steps: { address: string }[] }[] } | null;
}

interface CliAnalysis {
    findings: { ruleId: string; subjects: { kind: string; id: string }[] }[];
}

/**
 * Checks a state in the themes that the system's light or dark does not choose, then follows the system again. Each is
 * chosen as another window of the app chooses it, through storage, so that the dump stays open.
 */
async function expectReadsWellInChosenThemes(page: Page, state: string): Promise<void> {
    const choose = (theme: string | null) =>
        page.evaluate((chosen) => {
            if (chosen === null) {
                localStorage.removeItem('dumpminer.theme');
            } else {
                localStorage.setItem('dumpminer.theme', chosen);
            }

            dispatchEvent(new StorageEvent('storage', { key: 'dumpminer.theme' }));
        }, theme);
    for (const theme of ['darkroom', 'petrol']) {
        await choose(theme);
        await expect(page.locator('html')).toHaveAttribute('data-theme', theme);
        await expectReadsWell(page, `${state}, ${theme}`, ['dark']);
    }

    await choose(null);
    await expect(page.locator('html')).toHaveAttribute('data-theme', 'graphite');
}

/** What the command-line tool answers to a ready-made query, by a page as long as the page's own. */
async function cliQuery(dump: string, ready: string, ...set: string[]): Promise<HeapQueryResult> {
    const { result } = await cliJson<HeapQueryReport>('query', dump, '--ready', ready, '--top', '100', ...set.flatMap((value) => ['--set', value]));
    if (result === null) {
        throw new Error(`The command-line tool did not answer ${ready}.`);
    }

    return result;
}

/** Checks the sentence that sums up a query's answer. */
async function expectQueryAnswer(heap: Locator, { examined, matched }: HeapQueryResult): Promise<void> {
    await expect(heap.locator('p.verdict-line')).toHaveText(
        `${count(matched.count)} of the ${plural(examined, 'object')} looked at match, ${bytes(matched.bytes)} by themselves.`,
        { timeout: 60_000 },
    );
}

// The host names folders by their full path, which on Windows spells out the short 8.3 names the runner's temp path uses.
const tempFolder = async (): Promise<string> => realpath(await mkdtemp(join(tmpdir(), 'dumpminer-e2e-')));

interface CliMethod {
    status: string;
    method: { name: string; signature: string; methodDesc: string | null } | null;
    il: {
        instructions: { offset: number }[];
        exceptionClauses: { kind: string; tryOffset: number; tryLength: number; handlerOffset: number; handlerLength: number; filterOffset: number | null }[];
        locals: unknown[];
        localSignature: string | null;
    } | null;
    disassembly: { instructions: { target: { method: { name: string; signature: string } | null } | null }[] } | null;
    ilToNative: { kind: string }[];
    code: { kind: string; start: string }[];
    codeHeader: { gcInfo: string } | null;
    codeVersions: { holdsAddress: boolean }[] | null;
    nativeExceptionClauses: unknown[] | null;
}

interface CliDecompile {
    status: string;
    code: string | null;
    links: { start: number; length: number; kind: string; target: string }[];
    readOnThisMachine: { name: string }[];
}

interface CliMetadata {
    status: string;
    types: { total: number; items: { name: string }[] } | null;
    type: {
        name: string;
        declaration: string;
        members: {
            fields: unknown[];
            methods: { name: string; declaration: string; methodDesc: string | null; compiled: boolean | null }[];
            properties: unknown[];
        };
    } | null;
}

interface CliThreadFrames {
    groups: { frames: { name: string; instructionPointer: string }[] }[];
}

interface CliVariable {
    index: number;
    name: string | null;
    kind: 'reference' | 'value' | 'struct';
    available: boolean;
    value: string | null;
    address: string | null;
}

interface CliStack {
    frames: {
        items: {
            name: string;
            kind: string;
            method: { signature: string | null } | null;
            ilOffset: number | null;
            source: { line: number } | null;
            roots: { target: { address: string } | null }[] | null;
            arguments: CliVariable[] | null;
            locals: CliVariable[] | null;
        }[];
    };
}

interface CliThreadTable {
    threadList: {
        managedThreadId: number | null;
        osThreadId: number;
        address: string | null;
        isAlive: boolean;
        name: string | null;
        roles: string[];
        stackBase: string | null;
        stackLimit: string | null;
    }[];
}

interface CliStackRoots {
    roots: { items: { stackSlots: { frameIndex: number }[] | null }[] } | null;
}

interface CliDelegate {
    delegate: { invocations: { items: { method: { name: string } | null; target: { address: string } | null }[] } } | null;
}

interface CliObjectDepth {
    header: { monitor: { owner: { managedThreadId: number } | null } | null } | null;
    retained: { live: boolean; bytes: number; objects: number } | null;
    saved: { path: string; bytes: number } | null;
}

interface CliRuntime {
    domains: { kind: string; id: number | null; name: string | null; modules: number; heaps: { size: number; inDumpBytes: number }[] }[] | null;
    type: {
        name: string;
        methodTable: string;
        baseSize: number;
        slots: { method: string | null }[];
        struct: { size: number | null; parts: { offset: number; size: number; kind: string; field: string | null }[] } | null;
    } | null;
}

interface CliMemory {
    address: string;
    length: number;
    unitSize: number;
    heldBytes: number;
    meanings: { description: string }[];
    rows: { address: string; values: (string | null)[]; text: string | null }[];
    symbols: { value: string; label: string }[] | null;
    saved: { path: string; bytes: number } | null;
}

interface CliComparison {
    compared: string | null;
    differences: number | null;
    fields: { equal: boolean | null }[] | null;
}

interface CliThreadPool {
    counters: { workersTotal: number; workersRunning: number; maxThreads: number } | null;
    queuedWorkItems: number | null;
    callbacks: unknown[];
    workItems: { total: number; items: { address: string | null }[] } | null;
}

interface CliTimers {
    count: number;
    callbacks: unknown[];
    timers: { total: number; items: { address: string }[] } | null;
}

interface CliExceptions {
    types: unknown[];
    exceptions: { total: number } | null;
}

interface CliFinalizer {
    ready: number;
    registered: number;
    types: unknown[];
    objects: { total: number } | null;
}

interface CliHandles {
    kinds: unknown[];
    handles: { total: number } | null;
}

interface CliSegments {
    kinds: unknown[];
    segments: { items: unknown[] };
}

interface CliTally {
    count: number;
    bytes: number;
}

interface CliCensus {
    types: { items: { type: string; methodTable: string | null; live: CliTally | null; dead: CliTally | null }[] } | null;
    allObjects: { live: CliTally; dead: CliTally; free: CliTally; segments: number } | null;
}

interface CliStrings {
    strings: { objects: number; values: number; wastedBytes: number } | null;
    values: { total: number; items: { example: string }[] } | null;
}

interface CliSyncBlocks {
    total: number;
    free: number;
    held: number;
    entries: { items: { index: number; held: boolean; monitorHeld: number | null }[] } | null;
}

interface CliHeapCheck {
    objects: number;
    segments: number;
    syncBlocks: number;
    corruptions: { total: number } | null;
}

interface CliLockStates {
    locks: {
        items: {
            lockObject: { address: string };
            state: { syncBlockIndex: number | null; monitorHeld: number | null; ownerThreadObject: string | null } | null;
        }[];
    };
}

interface CliOutOfMemory {
    heaps: number;
    records: { heap: number; allocationBytes: number; largeObjectHeap: boolean | null; gcIndex: number }[];
}

/** How many items of a list the page shows on its first page. */
const firstPage = (total: number): number => Math.min(total, 100);

/**
 * The page's words count each call, each Task.WhenAll and every other object that awaits once, however many of the
 * chains they group lead to it, and name each thread that blocks once: as the command-line tool lists the objects of
 * the same chains.
 */
async function expectAwaitsCountedOnce(panel: Locator, report: AsyncReport): Promise<void> {
    const groups = await panel.locator('.async-chain').evaluateAll((items) =>
        items.map((item) => ({
            numbers: (item.getAttribute('data-chains') ?? '').split(' ').map(Number),
            lines: [...item.querySelectorAll('.async-frames li')].map((line) =>
                [...line.childNodes]
                    .filter((n) => n.nodeName !== 'UL')
                    .map((n) => n.textContent)
                    .join(''),
            ),
        })),
    );
    for (const { numbers, lines } of groups) {
        // How a call that runs without a state machine awaits is an object of its own, which the words leave out.
        const frames = (report.chains?.items ?? [])
            .filter((c) => numbers.includes(c.number))
            .flatMap((c) => c.frames)
            .filter((f) => f.kind !== 'runtime-async-continuation');
        const shown = new Map<string, number>();
        for (const line of lines) {
            const [, words, many = '1'] = /^awaited by (.+?)(?: \(([\d,]+) (?:calls|of them)\))?$/.exec(line) ?? [];
            if (words !== undefined && !words.endsWith(' (listed above)')) {
                shown.set(words, (shown.get(words) ?? 0) + Number(many.replaceAll(',', '')));
            }
        }

        const where = `chains ${numbers.join(', ')}`;
        for (const [words, many] of shown) {
            const objects = new Set(frames.filter((f) => f.depth > 0 && frameWords(f) === words).map((f) => f.address));
            expect(many, `awaited by ${words}, in ${where}`).toBe(objects.size);
        }

        const threads = new Set(frames.flatMap((f) => f.waitingThread?.managedThreadId ?? []));
        const named = lines.flatMap((l) => /^waited for by threads? ([\d, ]+), which/.exec(l)?.[1]?.split(', ').map(Number) ?? []);
        expect(
            named.sort((a, b) => a - b),
            `the threads that block in ${where}`,
        ).toEqual([...threads].sort((a, b) => a - b));
    }
}

interface CliWhatIf {
    status: string;
    freed: { bytes: number; objects: number; types: { items: { type: string }[] } } | null;
}

const backKey = process.platform === 'darwin' ? 'Meta+BracketLeft' : 'Alt+ArrowLeft';
const forwardKey = process.platform === 'darwin' ? 'Meta+BracketRight' : 'Alt+ArrowRight';

/** The ID of the selected tab, as the page names its views. */
const selectedTab = (page: Page) => page.getByRole('tab', { selected: true });

// Before each test, not once per file: a beforeAll hook would keep the file's tests in one shard when CI splits them.
test.beforeEach(expectHost);

test.describe('the explorer', () => {
    test.skip(!corpus, 'Set DUMPMINER_CORPUS to a generated corpus to run these tests.');

    test('timer-leak.net11.0: a count of objects lists the first of them as the command-line tool does, opens each one, and leads to the timers and timerinfo', async ({
        page,
    }) => {
        const dump = corpusDump('timer-leak.net11.0');
        const [report] = await Promise.all([cliJson<AnalysisReport>('analyze', dump), analyze(page, dump)]);
        const counters = Object.values(report.evidence).flatMap((e) => (e.kind === 'counter' && e.name === 'objects-kept-alive-by-timers' ? [e] : []));
        expect(counters.length).toBeGreaterThan(0);
        const drawer = page.getByRole('dialog');
        for (const counter of counters) {
            const objects = counter.objects ?? [];
            expect(objects).toHaveLength(Math.min(20, counter.value));
            // The finding's claim of the count opens it.
            await page.getByRole('button', { name: count(counter.value), exact: true }).click();
            await expect(drawer.getByRole('heading', { level: 2 })).toHaveText(counter.title);
            await expect(drawer.locator('ul.value-grid').first().getByRole('link')).toHaveText(objects.map((o) => o.address));
            await expect(drawer.getByRole('link', { name: 'The timers: what each one calls, when it is due and how often' })).toBeVisible();
            await expectAccessible(page);
            await page.keyboard.press('Escape');
            await expect(drawer).toBeHidden();
        }

        // The expert view gives the SOS command that lists the timers and the one that opens the first object.
        const [counter] = counters;
        const first = counter?.objects?.[0];
        await page.getByRole('button', { name: 'Expert view' }).click();
        await page.getByRole('button', { name: `Show the evidence: ${counter?.title ?? ''}` }).click();
        await expect(drawer.locator(':scope > .sos code')).toHaveText(['timerinfo', `dumpobj ${first?.address ?? ''}`]);

        // An object opens in the explorer.
        await drawer.getByRole('link', { name: first?.address ?? '' }).click();
        await expect(drawer).toBeHidden();
        await expect(selectedTab(page)).toHaveText('Heap');
        await expect(page.getByRole('tabpanel', { name: 'Heap' })).toContainText(first?.address ?? '');

        // And the timers list from the report's evidence.
        await page.getByRole('button', { name: '← Back' }).click();
        await page.getByRole('button', { name: `Show the evidence: ${counter?.title ?? ''}` }).click();
        await drawer.getByRole('link', { name: 'The timers: what each one calls, when it is due and how often' }).click();
        await expect(selectedTab(page)).toHaveText('Threads');
        await expect(page.getByRole('tabpanel', { name: 'Threads' }).getByRole('heading', { level: 2 }).first()).toContainText('Timers');
    });

    test("deadlock.net11.0: the evidence leads to the threads and the lock's object, and back and forward return", async ({ page }) => {
        const dump = corpusDump('deadlock.net11.0');
        const [cli, locks] = await Promise.all([exploreWithCli(dump), cliJson<CliLocks>('locks', dump), analyze(page, dump)]);

        // A thread named in the evidence shows its stack among the others, marked.
        await page
            .getByRole('button', { name: /^Show the evidence/ })
            .first()
            .click();
        const drawer = page.getByRole('dialog');
        const owner = drawer.getByRole('link', { name: /^\d+$/ }).first();
        const thread = (await owner.textContent()) ?? '';
        await owner.click();
        await expect(drawer).toBeHidden();
        await expect(selectedTab(page)).toHaveText('Threads');
        await expect(page.locator('.thread-group.focused .here')).toBeFocused();
        await expect(page.locator('.thread-group.focused .here')).toHaveText(thread);
        await expectThreads(page, cli);
        await expect(page.getByRole('tabpanel', { name: 'Threads' })).toContainText('wait for each other in a cycle: a deadlock');
        await expectAccessible(page);
        await expectKeyboardReachesEverything(page);

        await page.keyboard.press(backKey);
        await expect(selectedTab(page)).toHaveText('Report');
        await page.keyboard.press(forwardKey);
        await expect(selectedTab(page)).toHaveText('Threads');

        // The object a lock is taken on, its fields, and what keeps it alive.
        const lock = locks.locks.items[0]?.lockObject.address ?? '';
        const [object, roots] = await Promise.all([cliJson<CliObject>('object', dump, lock), cliJson<CliRoots>('roots', dump, lock)]);
        await page.locator('section[aria-labelledby="locks"]').getByRole('link', { name: lock, exact: true }).click();
        const heap = page.getByRole('tabpanel', { name: 'Heap' });
        await expect(heap.getByRole('heading', { level: 2 })).toBeFocused();
        await answered(page, 'Heap', 'object');
        await expect(heap.locator('dl.facts dd').first().getByRole('link').first()).toHaveText(object.target?.type ?? '');
        await heap.getByRole('button', { name: 'Find what keeps it alive' }).click();
        await answered(page, 'Heap', 'object');
        await expect(heap.locator('li.root-path')).toHaveCount(roots.roots?.items.length ?? 0);
        await expectAccessible(page);

        await page.keyboard.press(backKey);
        await expect(selectedTab(page)).toHaveText('Threads');
    });

    test("deadlock.net11.0: a frame of a stack opens its method's C#, IL and native code, as the command-line tool reads them", async ({ page }) => {
        const dump = corpusDump('deadlock.net11.0');
        const [threads] = await Promise.all([cliJson<CliThreadFrames>('threads', dump), analyze(page, dump)]);
        const name = 'DumpMiner.Corpus.Scenarios.Banking.Ledger.Transfer';
        const ip = threads.groups.flatMap((g) => g.frames).find((f) => f.name === name)?.instructionPointer ?? '';
        const [method, csharp] = await Promise.all([cliJson<CliMethod>('method', dump, ip), cliJson<CliDecompile>('decompile', dump, ip)]);

        await page.getByRole('tab', { name: 'Threads' }).click();
        await answered(page, 'Threads', 'threads');
        await page.getByRole('tabpanel', { name: 'Threads' }).getByRole('link', { name, exact: true }).first().click();
        await expect(selectedTab(page)).toHaveText('Code');
        const panel = await answered(page, 'Code', 'code');
        await expect(panel.getByRole('heading', { level: 2 })).toBeFocused();
        await expect(panel.getByRole('heading', { level: 3 })).toHaveText(method.method?.signature ?? '');
        // Where the frame is, in words: the call it waits in; its IL offset and native addresses are for the expert view.
        const facts = panel.locator('dl.facts').first();
        await expect(facts.locator('dt', { hasText: 'The frame' }).locator('+ dd')).toHaveText('in the call to Monitor.Enter.');
        await expect(facts).not.toContainText(/IL_[0-9a-f]{4}|0x[0-9a-f]{6,}/);
        await page.getByRole('button', { name: 'Expert view' }).click();
        await expect(facts.locator('dt', { hasText: 'The frame' }).locator('+ dd')).toContainText(
            /^in the call to System\.Threading\.Monitor\.Enter at IL_[0-9a-f]{4} in the IL, at 0x[0-9a-f]+ in the native code/,
        );
        await expect(facts.locator('dt', { hasText: 'Native code' }).locator('+ dd')).toContainText(
            `at ${method.code.find((c) => c.kind === 'hot')?.start ?? ''}`,
        );
        await page.getByRole('button', { name: 'Expert view' }).click();

        // The C# comes first; without it, the IL, and the C# tab says why the decompiler could not make it.
        await answered(page, 'Code', 'code');
        await expect(panel.getByRole('tab', { name: csharp.code === null ? 'IL' : 'C#' })).toHaveAttribute('aria-selected', 'true');
        await panel.getByRole('tab', { name: 'C#' }).click();
        await answered(page, 'Code', 'code');
        if (csharp.code === null) {
            await expect(panel.locator('.banner')).toContainText('No C# on this machine.');
        } else {
            await expect(panel.locator('pre.code')).toHaveText(csharp.code);
            await expect(panel.locator('pre.code .code-def')).toHaveText(['Transfer']);
            // The frame's line in the C#: the lock statement whose lock the thread waits for, marked as the IL marks it.
            const csharpLine = panel.locator('pre.code mark.code-here');
            await expect(csharpLine).toHaveText(/^\s*lock \(to\)\s*$/);
            await expect(panel.getByText('The marked line makes the call the frame waits in.')).toBeVisible();
            // The listing scrolls to the marked line by itself, inside its own box.
            const [line, listing] = await csharpLine.evaluate((mark) => {
                const box = (element: Element) => {
                    const { top, bottom } = element.getBoundingClientRect();
                    return { top, bottom };
                };
                return [box(mark), box(mark.closest('pre') ?? mark)];
            });
            expect(line.top).toBeGreaterThanOrEqual(listing.top);
            expect(line.bottom).toBeLessThanOrEqual(listing.bottom);
            // The assemblies read on this machine, open, so that their table's columns are checked at every width and theme.
            if (csharp.readOnThisMachine.length > 0) {
                await panel.locator('details.read-here > summary').click();
                await expect(panel.locator('table.read-here tbody tr')).toHaveCount(csharp.readOnThisMachine.length);
            }
        }
        await expectReadsWell(page, 'the C# of a method');
        await expectReadsWellInChosenThemes(page, 'the C# of a method');

        if (csharp.code !== null) {
            // The names in the C# open their own code: the names the command-line tool gives, and a type opens its C#.
            const named = panel.locator('pre.code').getByRole('link');
            await expect(named).toHaveText(csharp.links.map((link) => csharp.code?.slice(link.start, link.start + link.length) ?? ''));
            await named
                .filter({ hasText: /^Account$/ })
                .first()
                .click();
            await answered(page, 'Code', 'code');
            await expect(panel.getByRole('heading', { level: 3 })).toHaveText('DumpMiner.Corpus.Scenarios.Banking.Account');
            await expect(panel.locator('pre.code')).toContainText('class Account');
            await page.keyboard.press(backKey);
            await expect(panel.getByRole('heading', { level: 3 })).toHaveText(method.method?.signature ?? '');
        }

        await panel.getByRole('tab', { name: 'IL' }).click();
        const ilClauses = method.il?.exceptionClauses ?? [];
        await expect(panel.locator('table.il tbody tr[data-offset]')).toHaveCount(method.il?.instructions.length ?? 0);
        await expect(panel.locator('ol.clauses > li')).toHaveCount(ilClauses.length);
        await expect(panel.locator('ul.locals > li')).toHaveCount(method.il?.locals.length ?? 0);
        // Each protected block, filter and handler opens and closes in the listing; a try two clauses share, once.
        const blocks = new Set(
            ilClauses.flatMap((c) => [
                `try ${c.tryOffset}+${c.tryLength}`,
                `handler ${c.handlerOffset}`,
                ...(c.filterOffset === null ? [] : [`filter ${c.filterOffset}`]),
            ]),
        );
        await expect(panel.locator('table.il tr.il-block')).toHaveCount(blocks.size * 2);
        // A clause's range marks its blocks in the listing and brings them into view.
        const first = ilClauses[0];
        if (first !== undefined) {
            const inFirst = (method.il?.instructions ?? []).filter(
                ({ offset }) =>
                    (offset >= first.tryOffset && offset < first.tryOffset + first.tryLength) ||
                    (offset >= first.handlerOffset && offset < first.handlerOffset + first.handlerLength) ||
                    (first.filterOffset !== null && offset >= first.filterOffset && offset < first.handlerOffset),
            );
            await panel.locator('ol.clauses > li').first().getByRole('button').last().click();
            await expect(panel.locator('ol.clauses > li.marked')).toHaveCount(1);
            await expect(panel.locator('table.il tr.marked[data-offset]')).toHaveCount(inFirst.length);
            await expect(panel.locator(`table.il tr[data-offset="${String(first.handlerOffset)}"]`)).toBeInViewport();
        }
        // The frame's line: the cause's wash, and a mark in the gutter in the cause's color.
        const frameLine = panel.locator('table.il tr.here > th');
        await expect(frameLine).toHaveCount(1);
        const [mark, cause] = await frameLine.evaluate((th) => [
            getComputedStyle(th).borderInlineStartColor,
            getComputedStyle(th.querySelector('.tag') ?? th).color,
        ]);
        expect(mark).toBe(cause);
        await expectReadsWell(page, 'the IL of a method');
        await expectReadsWellInChosenThemes(page, 'the IL of a method');

        // The expert view adds the method body and its clauses as stored, and each token, which says what it names.
        const expertView = page.getByRole('button', { name: 'Expert view' });
        await expertView.click();
        await expect(panel.getByRole('heading', { name: 'Method body header' })).toBeVisible();
        await expect(panel.locator('table.stored-clauses tbody tr')).toHaveCount(ilClauses.length);
        await expect(panel.locator('table.il thead th')).toHaveText(['Offset', 'Bytes', 'Instruction', 'Token']);
        await expectReadsWell(page, 'the IL of a method in the expert view', ['light']);
        const signature = method.il?.localSignature ?? null;
        if (signature !== null) {
            await panel.locator('dl.body-header').getByRole('link', { name: signature }).click();
            const modules = await answered(page, 'Modules', 'token');
            await expect(modules.getByRole('heading', { level: 3 })).toHaveText('A standalone signature');
            await expect(modules.locator('.locals-signature li')).toHaveCount(method.il?.locals.length ?? 0);
            await expect(modules).toContainText('The signature as the metadata stores it:');
            await expectReadsWell(page, 'a metadata token', ['light']);
            await page.keyboard.press(backKey);
            await expect(panel.getByRole('heading', { level: 3 })).toHaveText(method.method?.signature ?? '');
        }
        await expertView.click();

        await panel.getByRole('tab', { name: 'Native code' }).click();
        const native = panel.locator('table.native tbody tr:not(.part)');
        await expect(native).toHaveCount(method.disassembly?.instructions.length ?? 0);
        await expect(panel.locator('table.native tr.here')).toHaveCount(ip === '' ? 0 : 1);
        await expectReadsWell(page, 'the native code of a method');

        // A call opens the method it reaches.
        const called = method.disassembly?.instructions.find((i) => i.target?.method != null)?.target?.method;
        if (called != null) {
            await panel.locator('table.native').getByRole('link').first().click();
            await answered(page, 'Code', 'code');
            await expect(panel.getByRole('heading', { level: 3 })).toHaveText(called.signature);
            await page.keyboard.press(backKey);
            await expect(panel.getByRole('heading', { level: 3 })).toHaveText(method.method?.signature ?? '');
        }

        // The runtime's records: each version of the code, and the handlers as compiled, the frame in both locks' protected code.
        await panel.getByRole('tab', { name: 'JIT' }).click();
        const clauses = method.nativeExceptionClauses ?? [];
        await expect(panel.locator('table.versions tbody tr')).toHaveCount(method.codeVersions?.length ?? 0);
        await expect(panel.locator('table.versions tbody tr.here')).toHaveCount(method.codeVersions?.filter((v) => v.holdsAddress).length ?? 0);
        await expect(panel.locator('table.parts tbody tr')).toHaveCount(method.ilToNative.filter((m) => m.kind === 'prolog' || m.kind === 'epilog').length);
        await expect(panel.locator('ol.clauses > li')).toHaveCount(clauses.length);
        await expect(panel.locator('ol.clauses').getByText('The frame is in its protected code')).toHaveCount(clauses.length === 0 ? 0 : 2);
        if (method.codeHeader !== null) {
            // Where the GC information is matters to someone reading gcinfo: only the expert view says it.
            await expect(panel).not.toContainText('The GC information');
            await expertView.click();
            await expect(panel).toContainText(`The GC information is at ${method.codeHeader.gcInfo}`);
            await expertView.click();
        }
        await expectReadsWell(page, 'the JIT records of a method');
        // A handler as compiled leads to the IL clause it was compiled from, marked.
        const compiledFrom = panel.locator('ol.clauses > li').getByRole('button');
        if ((await compiledFrom.count()) > 0) {
            await compiledFrom.first().click();
            await expect(panel.getByRole('tab', { name: 'IL' })).toHaveAttribute('aria-selected', 'true');
            await expect(panel.locator('ol.clauses > li.marked')).toHaveCount(1);
        }

        await page.keyboard.press(backKey);
        await expect(selectedTab(page)).toHaveText('Threads');
    });

    test("deadlock.net11.0: a module's types and a type's members show what the command-line tool reads, and a compiled method opens its code", async ({
        page,
    }) => {
        const dump = corpusDump('deadlock.net11.0');
        const app = 'DumpMiner.Corpus.dll';
        const ledger = 'DumpMiner.Corpus.Scenarios.Banking.Ledger';
        const [module, type] = await Promise.all([
            cliJson<CliMetadata>('metadata', dump, app, '--top', '100'),
            cliJson<CliMetadata>('metadata', dump, `${app}!${ledger}`),
            analyze(page, dump),
        ]);

        await page.getByRole('tab', { name: 'Modules' }).click();
        const panel = await answered(page, 'Modules', 'modules');
        await panel.getByLabel('Find modules by name or path').fill(app);
        await panel
            .getByRole('row', { name: new RegExp(`^${app.replace(/\./g, '\\.')}`) })
            .getByRole('link', { name: 'Its types' })
            .click();
        await answered(page, 'Modules', 'metadata');
        await expect(panel.getByRole('heading', { level: 2 })).toBeFocused();
        await expect(panel.getByRole('status').filter({ hasText: 'in metadata order' })).toContainText(plural(module.types?.total ?? 0, 'type'));
        await expect(panel.locator('table.metadata-types tbody tr th a, table.metadata-types tbody tr th [role="link"]')).toHaveText(
            module.types?.items.map((t) => t.name) ?? [],
        );
        await expectReadsWell(page, "a module's types");

        await panel.getByLabel('Find types by name').fill('Banking.Ledger');
        await panel.getByRole('link', { name: ledger, exact: true }).click();
        await answered(page, 'Modules', 'metadata');
        await expect(panel.getByRole('heading', { level: 2 })).toHaveText(ledger);
        await expect(panel.locator('pre.declaration')).toHaveText(type.type?.declaration ?? '');
        await expect(panel.locator('section[aria-labelledby="metadata-methods"] ul.members > li')).toHaveCount(type.type?.members.methods.length ?? 0);
        await expect(panel.locator('section[aria-labelledby="metadata-fields"] ul.members > li')).toHaveCount(type.type?.members.fields.length ?? 0);
        await expectReadsWell(page, "a type's members");

        // A compiled method opens its IL and native code in the code view.
        const transfer = type.type?.members.methods.find((m) => m.name === 'Transfer');
        expect(transfer?.compiled).toBe(true);
        await panel.getByRole('link', { name: transfer?.declaration ?? '', exact: true }).click();
        await expect(selectedTab(page)).toHaveText('Code');
        const code = await answered(page, 'Code', 'code');
        await expect(code.getByRole('heading', { level: 3 })).toContainText('Ledger.Transfer(');

        await page.keyboard.press(backKey);
        await expect(selectedTab(page)).toHaveText('Modules');
        await expect(panel.getByRole('heading', { level: 2 })).toHaveText(ledger);
    });

    test("deadlock.net11.0: a lock's object names the thread that holds it, measures what it keeps alive and saves to a file, as the command-line tool does", async ({
        page,
    }) => {
        const dump = corpusDump('deadlock.net11.0');
        const folder = await tempFolder();
        try {
            const locks = await cliJson<CliLocks>('locks', dump);
            const lock = locks.locks.items[0]?.lockObject.address ?? '';
            const [cli] = await Promise.all([
                cliJson<CliObjectDepth>('object', dump, lock, '--retained', '--save', join(folder, 'cli.bin')),
                analyze(page, dump),
            ]);

            await page.keyboard.press('Control+k');
            await page.getByRole('searchbox', { name: 'Go to a view, evidence, a thread, a type or an address' }).fill(lock);
            await page.getByRole('menuitem', { name: `Open the object at ${lock}` }).click();
            const heap = await answered(page, 'Heap', 'object');
            const owner = cli.header?.monitor?.owner?.managedThreadId;
            expect(owner).toBeDefined();
            await expect(heap.locator('section[aria-labelledby="header"]')).toContainText(`Thread ${String(owner)} holds its lock`);

            await heap.getByRole('button', { name: 'Measure what it keeps alive' }).click();
            await answered(page, 'Heap', 'object');
            const retained = cli.retained;
            expect(retained?.live).toBe(true);
            await expect(heap.locator('section[aria-labelledby="retained"]')).toContainText(
                `would free ${bytes(retained?.bytes ?? 0)} in ${plural(retained?.objects ?? 0, 'object')}`,
            );

            await heap.getByLabel('Full path of a folder on this machine').fill(folder);
            await heap.getByRole('button', { name: 'Save it', exact: true }).click();
            const saved = heap.locator('section[aria-labelledby="save"] [role="status"]');
            await expect(saved).toContainText(`Wrote ${bytes(cli.saved?.bytes ?? 0)}, its memory as the heap stores it, to `);
            const path = (await saved.locator('.mono').textContent()) ?? '';
            expect(path.startsWith(folder)).toBe(true);
            expect(Buffer.compare(await readFile(path), await readFile(cli.saved?.path ?? ''))).toBe(0);
            await expectReadsWell(page, "a lock's object, measured and saved");
        } finally {
            await rm(folder, { recursive: true, force: true });
        }
    });

    test("deadlock.net11.0: a lock's object in memory, byte by byte from its header word, is what the command-line tool reads, and the keyboard walks its parts", async ({
        page,
    }) => {
        const dump = corpusDump('deadlock.net11.0');
        const locks = await cliJson<CliLocks>('locks', dump);
        const lock = locks.locks.items[0]?.lockObject.address ?? '';
        const [cli] = await Promise.all([cliJson<ObjectReport>('object', dump, lock), analyze(page, dump)]);
        const layout = cli.layout;
        expect(layout?.parts.map((p) => p.kind).slice(0, 3)).toEqual(['header-padding', 'header-word', 'method-table']);
        expect(cli.header?.content).toBe('sync-block');

        await page.keyboard.press('Control+k');
        await page.getByRole('searchbox', { name: 'Go to a view, evidence, a thread, a type or an address' }).fill(lock);
        await page.getByRole('menuitem', { name: `Open the object at ${lock}` }).click();
        const heap = await answered(page, 'Heap', 'object');
        // The object opens on its details, as before: the memory layout is there for whoever asks for it.
        await expect(heap.getByRole('radio', { name: 'Details', exact: true })).toBeChecked();
        await expect(heap.locator('section.layout')).toHaveCount(0);
        await choose(heap, 'Memory layout');
        const view = heap.locator('section.layout');
        await expect(view.getByRole('heading', { name: `${String(cli.target?.size ?? '')} bytes, from the header slot`, level: 3 })).toBeVisible();
        await expect(view).toContainText('How the object lies in memory, byte by byte');

        // Every byte from the header slot, 8 bytes in front of the object, as the command-line tool read them, and each part named.
        expect((await view.locator('.layout-byte').allTextContents()).join('')).toBe(layout?.bytes);
        const parts = view.getByRole('listbox', { name: 'Parts of the object, in address order' }).getByRole('option');
        await expect(parts).toHaveCount(layout?.parts.length ?? 0);
        await expect(parts.first()).toHaveAccessibleName('Unused half of the header slot: bytes −8 to −5, 4 bytes');
        await expect(parts.nth(3)).toHaveAccessibleName(`${layout?.parts[3]?.field ?? ''}: bytes +8 to +15, 8 bytes`);

        // The header word is described first, bit by bit: this lock went to a sync block.
        const detail = view.locator('section.layout-detail');
        await expect(detail.getByRole('heading', { level: 4 })).toHaveText('Header word');
        // Its bytes as memory holds them, turned around into the number the header word is.
        await expect(detail.getByRole('figure', { name: 'The bytes of Header word, in memory and as a number' })).toContainText(`= ${cli.header?.value ?? ''}`);
        const bits = detail.getByRole('table');
        await expect(bits.getByRole('row', { name: /^27 / })).toContainText('Holds a hash code or a sync block index: yes.');
        await expect(bits.getByRole('row', { name: /^25–0 / })).toContainText(
            `Sync block index: ${String(cli.header?.syncBlockIndex ?? '')}, the object’s entry in the sync block table, below.`,
        );

        // The arrows walk the parts in address order; the part reached is the one described.
        const chosen = parts.and(page.locator('[aria-selected="true"]'));
        await chosen.focus();
        await page.keyboard.press('ArrowDown');
        await expect(chosen).toHaveAccessibleName('Method table pointer: bytes +0 to +7, 8 bytes');
        await expect(chosen).toBeFocused();
        await expect(detail.getByRole('heading', { level: 4 })).toHaveText('Method table pointer');
        await expect(detail.getByRole('link', { name: /^Method table / })).toBeVisible();
        await page.keyboard.press('End');
        const last = layout?.parts.at(-1);
        await expect(detail.getByRole('heading', { level: 4 })).toHaveText(last?.field ?? '');
        await expect(detail).toContainText('It is a field of the struct');
        await page.keyboard.press('Home');
        await expect(detail.getByRole('heading', { level: 4 })).toHaveText('Unused half of the header slot');
        // A byte pressed chooses its part.
        await view
            .locator('.layout-byte')
            .nth(8 + 8)
            .click();
        await expect(detail.getByRole('heading', { level: 4 })).toHaveText(layout?.parts[3]?.field ?? '');
        await expect(detail).toContainText('A reference: these 8 bytes are the address of an object stored elsewhere on the heap');
        await expectReadsWell(page, "an object's memory layout");
        await expectReadsWellInChosenThemes(page, "an object's memory layout");
        await expectKeyboardReachesEverything(page);

        // The expert view writes offsets as SOS does, and the address of each part.
        await page.getByRole('button', { name: 'Expert view' }).click();
        await parts.nth(1).click();
        await expect(detail).toContainText(`bytes −0x4 to −0x1 from the object’s address, 4 bytes, at 0x${(BigInt(lock) - 4n).toString(16)}:`);
        await expect(bits).toContainText('BIT_SBLK_IS_HASH_OR_SYNCBLKINDEX');
        await expectReadsWell(page, "an object's memory layout in the expert view", ['light']);
        await page.getByRole('button', { name: 'Expert view' }).click();

        // An address inside the object, as a ref to its first field holds, opens the layout with that byte marked and its part described.
        const inside = `0x${(BigInt(lock) + 8n).toString(16)}`;
        const field = layout?.parts[3]?.field ?? '';
        await page.keyboard.press('Control+k');
        await page.getByRole('searchbox', { name: 'Go to a view, evidence, a thread, a type or an address' }).fill(inside);
        await page.getByRole('menuitem', { name: new RegExp(`^${inside}: .* into `) }).click();
        await expect(heap.getByRole('radio', { name: 'Memory layout', exact: true })).toBeChecked();
        await expect(view.locator('.layout-pointed')).toContainText(
            `A reference points inside this object: +8 from its address, at ${inside}, in its field ${field}.`,
        );
        await expect(view.locator('.layout-byte.pointed')).toHaveCount(1);
        await expect(view.locator('.layout-byte').nth(8 + 8)).toHaveClass(/\bpointed\b/);
        await expect(chosen).toHaveAccessibleName(`${field}: bytes +8 to +15, 8 bytes`);
        await expect(detail.getByRole('heading', { level: 4 })).toHaveText(field);
        await expectReadsWell(page, "an object's memory layout at the byte a reference points to", ['light']);
    });

    test('object-headers.net10.0: each bit of a header word leads to its byte, its row and what it does, and a sync block index to the entry syncblk reads', async ({
        page,
    }) => {
        const dump = corpusDump('object-headers.net10.0');
        const table = await cliJson<SyncBlockReport>('sync-blocks', dump, '--top', '0');
        const entryOf = (type: string) => table.entries?.items.find((e) => e.target?.type === `DumpMiner.Corpus.Scenarios.Specimens.${type}`);
        const hashed = entryOf('HashedThenLocked');
        const waited = entryOf('Waited');
        const address = hashed?.target?.address ?? '';
        const [cli] = await Promise.all([cliJson<ObjectReport>('object', dump, address), analyze(page, dump)]);
        expect(cli.header?.syncBlock?.index).toBe(hashed?.index);
        expect(cli.header?.hashCode).not.toBeNull();

        await page.keyboard.press('Control+k');
        await page.getByRole('searchbox', { name: 'Go to a view, evidence, a thread, a type or an address' }).fill(address);
        await page.getByRole('menuitem', { name: `Open the object at ${address}` }).click();
        const heap = await answered(page, 'Heap', 'object');
        await choose(heap, 'Memory layout');
        const view = heap.locator('section.layout');
        const detail = view.locator('section.layout-detail');
        await expect(detail.getByRole('heading', { level: 4 })).toHaveText('Header word');

        // The header word's bytes, lowest address first, then turned around into its value.
        const order = detail.getByRole('figure', { name: 'The bytes of Header word, in memory and as a number' });
        await expect(order).toContainText(`= ${cli.header?.value ?? ''}`);
        await expect(order).toContainText('the byte at −4 is the number’s lowest, the byte at −1 its highest');

        // Bit 27 says the word holds a sync block index; choosing it marks its byte, at −1, in the map and the byte order.
        const bits = detail.getByRole('listbox', { name: 'Bits of the header word, highest first' }).getByRole('option');
        await expect(bits).toHaveCount(32);
        await bits.and(page.getByRole('option', { name: /^Bit 27: 1,/ })).click();
        const said = detail.locator('.bit-detail');
        await expect(said).toContainText(
            'Bit 27 is 1; its mask is 0x08000000. It is bit 3 of byte 3 counted from the number’s lowest, the byte at −1, 0x08 = 00001000, as 27 = 8 × 3 + 3.',
        );
        await expect(said).toContainText('Holds a hash code or a sync block index: yes.');
        await expect(view.locator('.layout-byte.marked')).toHaveCount(1);
        await expect(view.locator('.layout-byte').nth(7)).toHaveClass(/\bmarked\b/);
        await expect(order.locator('.byte-order-cell.marked')).toHaveCount(2);
        await expect(detail.getByRole('table').locator('tr.chosen')).toHaveText(/^27/);

        // The arrows walk the bits; the lowest is part of the index, which leads to the sync block below.
        const chosen = bits.and(page.locator('[aria-selected="true"]'));
        await page.keyboard.press('ArrowRight');
        await expect(chosen).toHaveAccessibleName(/^Bit 26: 0, It is a hash code$/);
        await expect(chosen).toBeFocused();
        await page.keyboard.press('End');
        await expect(chosen).toHaveAccessibleName(/^Bit 0: [01], Sync block index$/);
        await expect(said).toContainText(`It is one of bits 25–0`);
        await expect(said).toContainText(`Sync block index: ${String(hashed?.index ?? '')}, the object’s entry in the sync block table, below.`);
        await expect(view.locator('.layout-byte').nth(4)).toHaveClass(/\bmarked\b/);
        // Up and down move a byte: from bit 0 to bit 8, in the byte at −3.
        await page.keyboard.press('ArrowUp');
        await expect(chosen).toHaveAccessibleName(/^Bit 8: [01], Sync block index$/);
        await expect(view.locator('.layout-byte').nth(5)).toHaveClass(/\bmarked\b/);
        await page.keyboard.press('ArrowDown');
        await expect(chosen).toHaveAccessibleName(/^Bit 0: [01], Sync block index$/);

        // The entry holds the lock its holder entered twice and the hash code the header had no room for.
        const block = detail.getByRole('region', { name: `Sync block ${String(hashed?.index ?? '')}` });
        await expect(block).toContainText(`held by thread ${String(hashed?.owner?.thread?.managedThreadId ?? '')}, entered 2 times without leaving`);
        await expect(block).toContainText(`Hash code${String(cli.header?.hashCode ?? '')}, as RuntimeHelpers.GetHashCode returns it`);
        await expectReadsWell(page, "a header word's bits and its sync block");
        await expectReadsWellInChosenThemes(page, "a header word's bits and its sync block");
        await expectKeyboardReachesEverything(page);

        // In Expert, the entry's own fields and the way to the table, whose row names the thread in Monitor.Wait.
        await page.getByRole('button', { name: 'Expert view' }).click();
        await expect(block).toContainText(`SyncBlock${hashed?.syncBlock ?? ''}`);
        await block.getByRole('link', { name: `Entry ${String(hashed?.index ?? '')} in the sync block table` }).click();
        await answered(page, 'Heap', 'sync-blocks');
        const sleeper = waited?.pulsableThreads?.[0]?.thread?.managedThreadId;
        expect(sleeper).toBeDefined();
        await expect(heap.getByRole('row').filter({ hasText: /Waited/ })).toContainText(`thread ${String(sleeper)}`);
        await expectReadsWell(page, 'the sync block table in the expert view', ['light']);
        await page.getByRole('button', { name: 'Expert view' }).click();

        // The object a thread waits on in Monitor.Wait: no thread holds it, and its details name the waiting thread.
        await page.keyboard.press('Control+k');
        await page.getByRole('searchbox', { name: 'Go to a view, evidence, a thread, a type or an address' }).fill(waited?.target?.address ?? '');
        await page.getByRole('menuitem', { name: `Open the object at ${waited?.target?.address ?? ''}` }).click();
        await answered(page, 'Heap', 'object');
        await choose(heap, 'Details');
        await expect(heap.locator('section[aria-labelledby="header"]')).toContainText(
            `In Monitor.Wait on it, waiting for a Pulse: thread ${String(sleeper)}. Monitor.Wait lets go of the lock while it waits.`,
        );
    });

    test('memory-shapes.net10.0: an array of two dimensions, a string with a surrogate pair and a pinned GC handle, byte by byte', async ({ page }) => {
        const dump = corpusDump('memory-shapes.net10.0');
        const labels = JSON.parse(await readFile(join(dirname(dump), 'labels.json'), 'utf8')) as {
            facts: { cabinetType: string; handles: { pinned: string } };
        };
        const [found] = await Promise.all([cliJson<ObjectListReport>('objects', dump, '--type', labels.facts.cabinetType), analyze(page, dump)]);
        const cabinet = await cliJson<ObjectReport>('object', dump, found.objects?.items[0]?.address ?? '');
        const field = (name: string) => cabinet.fields?.find((f) => f.name === name)?.address ?? '';
        const heap = page.getByRole('tabpanel', { name: 'Heap' });
        const open = async (address: string) => {
            await page.keyboard.press('Control+k');
            await page.getByRole('searchbox', { name: 'Go to a view, evidence, a thread, a type or an address' }).fill(address);
            await page.getByRole('menuitem', { name: `Open the object at ${address}` }).click();
            await answered(page, 'Heap', 'object');
            await choose(heap, 'Memory layout');
        };
        const view = heap.locator('section.layout');
        const detail = view.locator('section.layout-detail');

        // An int[2, 3] whose indexes start at 5 and 10: its dimensions, and the element a byte is in.
        await open(field('Grid'));
        await view.getByRole('option', { name: /^Dimensions:/ }).click();
        const dimensions = detail.getByRole('region', { name: 'Dimensions of the array' }).getByRole('row');
        await expect(dimensions.nth(1)).toContainText('5 to 6');
        await expect(dimensions.nth(2)).toContainText('10 to 12');
        await expect(detail).toContainText('element [a][b] is number (a − 5) × 3 + (b − 10) in storage');
        // Element 4 in storage starts 32 + 4 × 4 bytes after the address, 8 more after the map's first byte.
        await view
            .locator('.layout-byte')
            .nth(8 + 32 + 16 + 2)
            .click();
        await expect(detail.getByRole('heading', { level: 5 })).toHaveText('Element [6][11] (number 4 in storage)');
        await expect(view.locator('.layout-byte.marked')).toHaveCount(4);
        await expect(detail).toContainText('Its value: 11');
        await detail.getByRole('button', { name: 'Next element' }).click();
        await expect(detail.getByRole('heading', { level: 5 })).toHaveText('Element [6][12] (number 5 in storage)');
        await expect(detail.getByRole('button', { name: 'Next element' })).toBeDisabled();
        await expectReadsWell(page, 'an array of two dimensions in the memory layout');
        await expectKeyboardReachesEverything(page);

        // A Point[] {(1, 2), (3, 4)}: element [1]'s fields, from the array's address.
        await open(field('Points'));
        await view
            .locator('.layout-byte')
            .nth(8 + 16 + 8 + 5)
            .click();
        await expect(detail.getByRole('heading', { level: 5 })).toHaveText('Element [1]');
        const pointFields = detail.getByRole('table', { name: /^Its fields in offset order/ }).getByRole('row');
        await expect(pointFields.nth(1)).toContainText('+24');
        await expect(pointFields.nth(2)).toContainText('+28');
        await expectReadsWell(page, "a struct array's element in the memory layout", ['light']);

        // "a😀b": four code units, the emoji a surrogate pair.
        await open(field('Smile'));
        await view.getByRole('option', { name: /^Characters \(4\):/ }).click();
        await detail.getByRole('button', { name: 'Next character' }).click();
        await expect(detail.getByRole('heading', { level: 5 })).toHaveText('Character [1] U+D83D');
        await expect(detail).toContainText('With the code unit after it, they are one character, U+1F600');
        await expect(view.locator('.layout-byte.marked')).toHaveCount(2);
        await expectReadsWell(page, 'a surrogate pair in the memory layout', ['light']);

        // GCHandle.ToIntPtr of the pinned handle is its slot's address + 1: the table shows the slot, in its block.
        const pinned = `0x${(BigInt(labels.facts.handles.pinned) - 1n).toString(16)}`;
        await heap.getByRole('navigation', { name: 'Where you are in the heap' }).getByRole('link', { name: 'All types' }).click();
        await page.getByRole('navigation', { name: "The heap's lists" }).getByRole('link', { name: 'GC handles' }).click();
        await answered(page, 'Heap', 'handles');
        await heap.getByRole('button', { name: `${pinned}: show where it lies in the handle table` }).click();
        const slot = heap.getByRole('region', { name: `Handle ${pinned} in the handle table` });
        await expect(slot).toContainText('GCHandle.ToIntPtr of a pinned handle gives this address + 1');
        await expect(slot).toContainText('Its block holdspinned handles');
        await expect(slot.locator('.handle-block.chosen')).toHaveCount(1);
        await expectReadsWell(page, "a pinned handle's slot in the handle table");
        await expectKeyboardReachesEverything(page);
    });

    test('finalizer-order.net10.0: the parts of the finalization queue, and the order the finalizer thread takes ready objects in', async ({ page }) => {
        const dump = join(corpus ?? '', 'finalizer-order.net10.0', 'step1.dmp');
        const [queue] = await Promise.all([cliJson<FinalizerQueueReport>('finalizer', dump, '--top', '0'), analyze(page, dump)]);
        await page.getByRole('tab', { name: 'Heap' }).click();
        await page.getByRole('navigation', { name: "The heap's lists" }).getByRole('link', { name: 'Finalizer queue' }).click();
        const heap = await answered(page, 'Heap', 'finalizer');
        const parts = heap.getByRole('figure', { name: /^The queue, as it lies in memory/ }).getByRole('listitem');
        const layout = queue.queues?.[0]?.parts ?? [];
        await expect(parts).toHaveCount(layout.length);
        for (const [i, part] of layout.entries()) {
            await expect(parts.nth(i)).toContainText(plural(part.count, 'object'));
        }

        // Each listed ready object's place in the order, as the command-line tool reads it from the same queue.
        const rows = heap.locator('table.finalizer-objects tbody tr');
        const shown = queue.objects?.items.slice(0, await rows.count()) ?? [];
        for (const [i, item] of shown.entries()) {
            if (item.order !== null) {
                await expect(rows.nth(i).locator('td').nth(3)).toHaveText(item.finalizerSuppressed ? `${ordinal(item.order)}, skipped` : ordinal(item.order));
            }
        }

        await expect(heap.getByRole('row').filter({ hasText: 'finalizer suppressed after it was queued' })).toHaveCount(1);
        await expect(heap).toContainText('One whose finalizer was suppressed is taken and skipped, not run.');
        await expect(heap).toContainText('each new object with a finalizer, made by any thread, moves the first ready object to the end');
        await expectReadsWell(page, 'the parts of the finalization queue and the order of its ready objects');
        await page.getByRole('button', { name: 'Expert view' }).click();
        await expect(heap).toContainText(
            'the lines generation 0, 1 and 2 of SOS finalizequeue show the generation 1, generation 2 and large object heap parts',
        );
        await expectReadsWell(page, 'the finalization queue in the expert view', ['light']);
        await page.getByRole('button', { name: 'Expert view' }).click();
    });

    test("deadlock.net11.0: an object's raw bytes, as bytes and as named pointers, are the bytes the command-line tool reads and saves", async ({ page }) => {
        const dump = corpusDump('deadlock.net11.0');
        const folder = await tempFolder();
        try {
            const locks = await cliJson<CliLocks>('locks', dump);
            const lockObject = locks.locks.items[0]?.lockObject;
            const lock = lockObject?.address ?? '';
            // The raw bytes start at the object's header word, the 8 bytes in front of it.
            const header = `0x${(BigInt(lock) - 8n).toString(16)}`;
            const [asBytes, asPointers, saved] = await Promise.all([
                cliJson<CliMemory>('read', dump, header, '--length', '256'),
                cliJson<CliMemory>('read', dump, header, '--length', '256', '--unit', 'pointers'),
                cliJson<CliMemory>('read', dump, header, '--length', '256', '--save', join(folder, 'cli.bin')),
                analyze(page, dump),
            ]);
            // An object of a dump with the whole heap: every byte is there, so the range saves without zeros.
            expect(asBytes.heldBytes).toBe(256);

            await page.keyboard.press('Control+k');
            await page.getByRole('searchbox', { name: 'Go to a view, evidence, a thread, a type or an address' }).fill(lock);
            await page.getByRole('menuitem', { name: `Open the object at ${lock}` }).click();
            // Raw bytes are for the expert: the plain view offers no page of hexadecimal.
            const object = await answered(page, 'Heap', 'object');
            await expect(object.getByRole('link', { name: 'Raw bytes' })).toHaveCount(0);
            const expertView = page.getByRole('button', { name: 'Expert view' });
            await expertView.click();
            await object.getByRole('link', { name: 'Raw bytes' }).click();
            let heap = await answered(page, 'Heap', 'memory');
            await expect(heap.getByRole('heading', { level: 2 })).toHaveText(`Memory at ${header}`);
            await expect(heap.locator('section[aria-labelledby="memory"] > p').first()).toHaveText(asBytes.meanings[0]?.description ?? '');
            expect(asBytes.meanings[0]?.description).toContain(`In the header word of the ${lockObject?.type ?? ''} at ${lock}`);
            const cells = () =>
                heap.locator('table.memory-grid tbody tr').evaluateAll((rows) => rows.map((row) => [...row.children].map((cell) => cell.textContent)));
            const missing = (report: CliMemory) => '??'.repeat(report.unitSize);
            const asRead = asBytes.rows.map((r) => [r.address, r.values.map((v) => v ?? missing(asBytes)).join(' '), r.text ?? '']);
            expect(await cells()).toEqual(asRead);
            await expect(heap.getByText(`The object at ${lock} is the `)).toContainText(`from its header word at ${header} to `);
            await expect(heap.locator('mark.object-bytes').first()).toHaveText(/^[0-9a-f]{2}( [0-9a-f]{2})*$/);

            // The page keeps its bytes and the object's mark in the plain view, which leaves out the other units and ranges.
            await expertView.click();
            await expect(heap.getByRole('button', { name: 'Next 256 bytes' })).toHaveCount(0);
            expect(await cells()).toEqual(asRead);
            await expect(heap.locator('mark.object-bytes').first()).toBeVisible();
            await expertView.click();
            await expectReadsWell(page, "an object's raw bytes");
            await expectKeyboardReachesEverything(page);

            await choose(heap, 'Pointers, each with what it points to (dps)');
            heap = await answered(page, 'Heap', 'memory');
            await expect(heap.locator('table.memory-grid thead')).toContainText('Points to');
            const labels = new Map((asPointers.symbols ?? []).map((s) => [s.value, s.label]));
            expect(await cells()).toEqual(
                asPointers.rows.map((r) => {
                    const value = r.values[0] ?? null;
                    return [r.address, value ?? missing(asPointers), value === null ? '' : (labels.get(`0x${BigInt(`0x${value}`).toString(16)}`) ?? '')];
                }),
            );
            // The object's method table is its first pointer, and goes to what the runtime keeps of its type.
            expect(labels.size).toBeGreaterThan(0);
            await expectReadsWell(page, "an object's raw bytes as pointers", ['light']);

            await heap.getByLabel('Full path of a folder on this machine').fill(folder);
            await heap.getByRole('button', { name: 'Save them', exact: true }).click();
            const status = heap.locator('section[aria-labelledby="save-memory"] [role="status"]');
            await expect(status).toContainText(`Wrote ${bytes(256)} to `);
            const path = (await status.locator('.mono').textContent()) ?? '';
            expect(path.startsWith(folder)).toBe(true);
            expect(Buffer.compare(await readFile(path), await readFile(saved.saved?.path ?? ''))).toBe(0);

            await heap.getByRole('button', { name: 'Next 256 bytes' }).click();
            await expect(heap.getByRole('heading', { level: 2 })).toHaveText(`Memory at 0x${(BigInt(header) + 256n).toString(16)}`);
            await answered(page, 'Heap', 'memory');
        } finally {
            await rm(folder, { recursive: true, force: true });
        }
    });

    test('deadlock.net11.0: the two locked accounts compared field by field, as the command-line tool compares them', async ({ page }) => {
        const dump = corpusDump('deadlock.net11.0');
        const locks = await cliJson<CliLocks>('locks', dump);
        const [left, right] = locks.locks.items.map((lock) => lock.lockObject.address);
        expect(right).toBeDefined();
        const [cli] = await Promise.all([cliJson<CliComparison>('compare-objects', dump, left ?? '', right ?? ''), analyze(page, dump)]);

        await page.keyboard.press('Control+k');
        await page.getByRole('searchbox', { name: 'Go to a view, evidence, a thread, a type or an address' }).fill(left ?? '');
        await page.getByRole('menuitem', { name: `Open the object at ${left ?? ''}` }).click();
        let heap = await answered(page, 'Heap', 'object');
        // The other account is picked from the objects of its type, not typed.
        await heap.getByRole('button', { name: 'List the other objects of its type' }).click();
        await heap.getByRole('link', { name: right ?? '', exact: true }).click();
        heap = await answered(page, 'Heap', 'compare');
        await expect(heap.getByRole('heading', { level: 2 })).toBeFocused();
        expect(cli.compared).toBe('fields');
        const differing = cli.fields?.filter((f) => f.equal === false).length ?? 0;
        await expect(heap.locator('p.verdict-line')).toHaveText(
            differing === 0
                ? 'They are equal: every field holds the same bytes.'
                : `${plural(cli.differences ?? 0, 'field')} ${cli.differences === 1 ? 'differs' : 'differ'}.`,
        );
        await expect(heap.locator('table.compare-fields tr.differs')).toHaveCount(differing);
        await expectReadsWell(page, 'two objects compared');

        await page.keyboard.press(backKey);
        await expect(heap.getByRole('heading', { level: 2 })).toContainText(left ?? '');
    });

    test("type-layouts.net10.0: a struct's method table byte by byte, a bit of its flags, and the struct lined up in a box, an array and a field", async ({
        page,
    }) => {
        const dump = corpusDump('type-layouts.net10.0');
        const [runtime] = await Promise.all([cliJson<CliRuntime>('runtime', dump, '--type', 'DumpMiner.Corpus.Scenarios.Layouts.Nested'), analyze(page, dump)]);
        const type = runtime.type;
        const shape = type?.struct;
        expect(shape?.size).toBeTruthy();
        const size = shape?.size ?? 0;
        const methodTable = type?.methodTable ?? '';

        await page.keyboard.press('Control+k');
        await page.getByRole('searchbox', { name: 'Go to a view, evidence, a thread, a type or an address' }).fill(methodTable);
        await page
            .getByRole('menuitem', { name: new RegExp(`^${methodTable}: The method table of DumpMiner\\.Corpus\\.Scenarios\\.Layouts\\.Nested`) })
            .click();
        const modules = await answered(page, 'Modules', 'runtime-type');
        const table = modules.locator('section[aria-labelledby="method-table-bytes"]');
        await expect(table).toContainText('which each box of it points to');
        await expect(table.getByRole('table').filter({ hasText: 'Is it a struct?' })).toContainText('a struct');

        // The base size is a box's: the header slot, the method table pointer and the struct, which takes 8 × n bytes here.
        await table.getByRole('option', { name: /^Base size/ }).click();
        const detail = table.locator('section.layout-detail');
        const base = type?.baseSize ?? 0;
        const pieces = [
            'header slot 8',
            'method table pointer 8',
            `the struct ${String(size)}`,
            ...(base - 16 > size ? [`padding ${String(base - 16 - size)}`] : []),
        ];
        await expect(detail).toContainText(`${String(base)} = ${pieces.join(' + ')}.`);

        // Bit 18 of the flags is the category's 0100, a struct: its mask and its byte, and Escape lets it go.
        await table.getByRole('option', { name: /^Flags/ }).click();
        await detail.locator('.bit-cell[data-bit="18"]').click();
        await expect(detail).toContainText('Bit 18 is 1; its mask is 0x00040000. It is bit 2 of the byte at +2');
        await page.keyboard.press('Escape');
        await expect(detail.locator('.bit-detail')).toHaveCount(0);
        await expectReadsWell(page, "a struct's method table byte by byte");

        // The struct's fields, each at its offset in the struct, in a box (8 more) and in element [i] (16 more, then the struct's size times i).
        const places = modules.locator('section[aria-labelledby="struct-places"]');
        const fields = (shape?.parts ?? []).filter((p) => p.kind !== 'padding');
        const rows = places.getByRole('table', { name: /^Its fields in offset order/ }).locator('tbody tr');
        await expect(rows).toHaveCount(fields.length);
        for (const [i, field] of fields.entries()) {
            await expect(rows.nth(i)).toContainText(field.field ?? '');
            await expect(rows.nth(i)).toContainText(`+${String(field.offset)}+${String(field.offset + 8)}+${String(field.offset + 16)} + ${String(size)} × i`);
        }

        await expect(places).toContainText('Element [i] of an array, DumpMiner.Corpus.Scenarios.Layouts.Nested[]');
        await expectReadsWell(page, 'a struct wherever it is stored');
        await expectKeyboardReachesEverything(page);
    });

    test("deadlock.net11.0: what the runtime keeps of a lock object's type, and the domains' loader heaps, as the command-line tool reads them", async ({
        page,
    }) => {
        const dump = corpusDump('deadlock.net11.0');
        const locks = await cliJson<CliLocks>('locks', dump);
        const lock = locks.locks.items[0]?.lockObject;
        expect(lock).toBeDefined();
        const [type, domains] = await Promise.all([
            cliJson<CliRuntime>('runtime', dump, '--type', lock?.type ?? ''),
            cliJson<CliRuntime>('runtime', dump),
            analyze(page, dump),
        ]);

        await page.keyboard.press('Control+k');
        await page.getByRole('searchbox', { name: 'Go to a view, evidence, a thread, a type or an address' }).fill(lock?.address ?? '');
        await page.getByRole('menuitem', { name: `Open the object at ${lock?.address ?? ''}` }).click();
        await (await answered(page, 'Heap', 'object')).getByRole('link', { name: 'What the runtime keeps of it' }).click();
        let modules = await answered(page, 'Modules', 'runtime-type');
        await expect(modules.getByRole('heading', { level: 2 })).toHaveText(`What the runtime keeps of ${type.type?.name ?? ''}`);
        const slots = type.type?.slots ?? [];
        await expect(modules.locator('table.slots tbody tr')).toHaveCount(slots.length);
        await expect(modules.locator('table.slots tbody tr').first()).toContainText(slots[0]?.method ?? '');
        await expectReadsWell(page, "a type's method table");

        await modules.getByRole('link', { name: 'All modules' }).click();
        modules = await answered(page, 'Modules', 'domains');
        const domain = domains.domains?.find((d) => d.kind === 'application');
        const heaps = domain?.heaps ?? [];
        const section = modules.locator('section[aria-labelledby="domains"]');
        // The plain view folds the loader heaps, which only someone chasing the runtime's own memory needs.
        await section.locator('summary', { hasText: 'Show the domains and their loader heaps' }).click();
        await expect(section).toContainText(
            `Application domain ${String(domain?.id)}${domain?.name ? ` (${domain.name})` : ''}: ${plural(domain?.modules ?? 0, 'module')}`,
        );
        if (heaps.length > 0) {
            await expect(section.locator('tfoot').first()).toHaveText(
                `All of them${count(heaps.length)}${bytes(heaps.reduce((t, h) => t + h.size, 0))}${bytes(heaps.reduce((t, h) => t + h.inDumpBytes, 0))}`,
            );
        }
        await expectReadsWell(page, 'the domains and their loader heaps');
    });

    test("deadlock.net11.0: the heap's lists of exceptions, objects to finalize, GC handles and segments show what the command-line tool reports", async ({
        page,
    }) => {
        const dump = corpusDump('deadlock.net11.0');
        const [exceptions, finalizer, handles, segments] = await Promise.all([
            cliJson<CliExceptions>('exceptions', dump),
            cliJson<CliFinalizer>('finalizer', dump),
            cliJson<CliHandles>('handles', dump),
            cliJson<CliSegments>('segments', dump),
            analyze(page, dump),
        ]);
        await page.getByRole('tab', { name: 'Heap' }).click();
        const lists = page.getByRole('navigation', { name: "The heap's lists" });

        await lists.getByRole('link', { name: 'Exceptions' }).click();
        let heap = await answered(page, 'Heap', 'exceptions');
        await expect(heap.locator('table.exception-types tbody tr')).toHaveCount(exceptions.types.length);
        await expect(heap.locator('table.exceptions tbody tr')).toHaveCount(firstPage(exceptions.exceptions?.total ?? 0));
        await expectReadsWell(page, 'the exceptions on the heap');

        await lists.getByRole('link', { name: 'Finalizer queue' }).click();
        heap = await answered(page, 'Heap', 'finalizer');
        const verdict = heap.locator('p.verdict-line');
        await expect(verdict).toContainText(finalizer.ready === 0 ? 'Nothing waits for the finalizer thread' : `${plural(finalizer.ready, 'object')} wait`);
        await expect(verdict).toContainText(count(finalizer.registered));
        await expect(heap.locator('table.finalizer-types tbody tr')).toHaveCount(finalizer.types.length);
        await expect(heap.locator('table.finalizer-objects tbody tr')).toHaveCount(firstPage(finalizer.objects?.total ?? 0));
        await expectAccessible(page);

        await lists.getByRole('link', { name: 'GC handles' }).click();
        heap = await answered(page, 'Heap', 'handles');
        await expect(heap.locator('table.handle-kinds tbody tr')).toHaveCount(handles.kinds.length);
        await expect(heap.locator('table.handles tbody tr')).toHaveCount(firstPage(handles.handles?.total ?? 0));
        await expectAccessible(page);

        await lists.getByRole('link', { name: 'Segments' }).click();
        heap = await answered(page, 'Heap', 'segments');
        await expect(heap.locator('table.segment-kinds tbody tr')).toHaveCount(segments.kinds.length);
        await heap.locator('details.segment-list > summary').click();
        await expect(heap.locator('table.segments tbody tr')).toHaveCount(firstPage(segments.segments.items.length));
        await expectReadsWell(page, "the heap's segments");

        await page.keyboard.press(backKey);
        await expect(heap.getByRole('heading', { level: 2 })).toHaveText('GC handles');
    });

    test("deadlock.net11.0: the objects counted live, dead or by part of the heap, the duplicate strings, the sync block table, the heap check and the locks' raw state show what the command-line tool reports", async ({
        page,
    }) => {
        const dump = corpusDump('deadlock.net11.0');
        const [gen0, byMethodTable, strings, syncBlocks, held, check, locks] = await Promise.all([
            cliJson<CliCensus>('types', dump, '--liveness', 'all', '--generation', 'gen0', '--top', '100'),
            cliJson<CliCensus>('types', dump, '--liveness', 'all', '--generation', 'gen0', '--by-method-table', '--top', '100'),
            cliJson<CliStrings>('strings', dump, '--top', '100'),
            cliJson<CliSyncBlocks>('sync-blocks', dump, '--top', '100'),
            cliJson<CliSyncBlocks>('sync-blocks', dump, '--held-only', '--top', '100'),
            cliJson<CliHeapCheck>('verify-heap', dump, '--top', '100'),
            cliJson<CliLockStates>('locks', dump),
            analyze(page, dump),
        ]);
        await page.getByRole('button', { name: 'Expert view' }).click();
        await page.getByRole('tab', { name: 'Heap' }).click();
        let heap = await answered(page, 'Heap', 'types');

        // Every object of generation 0, live and dead, with the free space between them, as SOS's dumpgen counts it.
        await choose(heap.getByRole('radiogroup', { name: 'Which objects to count' }), 'All');
        await heap.getByRole('button', { name: /Part of the heap/ }).click();
        await page.getByRole('option', { name: 'Generation 0', exact: true }).click();
        const all = gen0.allObjects;
        expect(all).not.toBeNull();
        if (all === null) {
            return;
        }
        const total = all.live.count + all.dead.count + all.free.count;
        await expect(heap.locator('table.heap-tally tbody tr').last().locator('td').first()).toHaveText(count(total));
        await expect(heap.locator('table.heap-tally caption')).toContainText('In generation 0');
        await expect(heap.locator('table.types tbody th')).toHaveText((gen0.types?.items ?? []).map((t) => t.type));
        await expect(heap.locator('table.types tbody tr').first().locator('td').nth(2)).toHaveText(count(gen0.types?.items[0]?.live?.count ?? 0));
        await expect(heap.locator('.sos code')).toHaveText(['dumpheap -stat -gen gen0', 'dumpgen gen0']);
        await expect(heap.getByText('do not follow thread-static fields')).toHaveCount(0);

        // One row per method table, with its module, as SOS lists them.
        await heap.getByText('One row per method table, with its module').click();
        await expect(heap.locator('table.types tbody td.method-table')).toHaveText((byMethodTable.types?.items ?? []).map((t) => t.methodTable ?? 'not read'));
        await expectReadsWell(page, 'the objects of generation 0 by method table, live and dead, in the expert view');

        // The live objects only: SOS's -live does not follow thread-static fields, which the page says.
        await choose(heap.getByRole('radiogroup', { name: 'Which objects to count' }), 'Live');
        await expect(heap.locator('.sos code')).toHaveText(['dumpheap -stat -live -gen gen0']);
        await expect(heap.getByText('do not follow thread-static fields')).toBeVisible();

        const lists = page.getByRole('navigation', { name: "The heap's lists" });
        await lists.getByRole('link', { name: 'Duplicate strings' }).click();
        heap = await answered(page, 'Heap', 'strings');
        await expect(heap.locator('p.verdict-line')).toContainText(plural(strings.strings?.objects ?? 0, 'string'));
        await expect(heap.locator('table.strings tbody td:last-child')).toHaveText((strings.values?.items ?? []).map((v) => v.example));
        await expect(heap.locator('.sos code')).toHaveText(['dumpheap -strings -live']);
        await expectReadsWell(page, 'the duplicate strings in the expert view');

        await lists.getByRole('link', { name: 'Sync blocks' }).click();
        heap = await answered(page, 'Heap', 'sync-blocks');
        await expect(heap.locator('p.verdict-line')).toContainText(
            `${plural(syncBlocks.total, 'entry', 'entries')}, ${count(syncBlocks.free)} of them free and ${count(syncBlocks.held)} held by a thread.`,
        );
        await expect(heap.locator('table.sync-blocks tbody th')).toHaveText((syncBlocks.entries?.items ?? []).map((e) => String(e.index)));
        await expect(heap.locator('table.sync-blocks tbody td:nth-child(9)')).toHaveText(
            (syncBlocks.entries?.items ?? []).map((e) => (e.monitorHeld === null ? 'not read' : count(e.monitorHeld))),
        );
        await expect(heap.locator('.sos code')).toHaveText(['syncblk -all']);
        await heap.getByText('Only the monitors that a thread holds').click();
        await expect(heap.locator('table.sync-blocks tbody th')).toHaveText((held.entries?.items ?? []).map((e) => String(e.index)));
        await expect(heap.locator('.sos code')).toHaveText(['syncblk']);
        await expectReadsWell(page, 'the sync block table in the expert view');

        await lists.getByRole('link', { name: 'Heap check' }).click();
        heap = await answered(page, 'Heap', 'heap-check');
        expect(check.corruptions?.total).toBe(0);
        await expect(heap.locator('p.verdict-line')).toHaveText(
            `No corruption found in ${plural(check.objects, 'object')}, free space included, in ${plural(check.segments, 'segment or region', 'segments or regions')}, and ${plural(check.syncBlocks, 'sync block entry', 'sync block entries')}.`,
        );
        await expect(heap.locator('.sos code')).toHaveText(['verifyheap']);
        await expectAccessible(page);

        // The locks' raw state, with the sync block of each as SOS's syncblk shows it.
        await page.getByRole('tab', { name: 'Threads' }).click();
        const threads = await answered(page, 'Threads', 'threads');
        const lockSection = threads.locator('section[aria-labelledby="locks"]');
        await choose(lockSection, 'Table');
        const rows = lockSection.locator('table.locks tbody tr');
        await expect(rows.locator('th > :first-child')).toHaveText(locks.locks.items.map((l) => l.lockObject.address));
        await expect(rows.locator('td:nth-child(6)')).toHaveText(
            locks.locks.items.map((l) => (l.state?.monitorHeld == null ? 'not read' : count(l.state.monitorHeld))),
        );
        await expect(rows.locator('td:nth-child(9)')).toHaveText(locks.locks.items.map((l) => l.state?.ownerThreadObject ?? 'none'));
        const indexes = locks.locks.items.map((l) => l.state?.syncBlockIndex).filter((index) => index != null);
        await expect(lockSection.locator('.sos code')).toHaveText([...new Set(indexes)].sort((a, b) => a - b).map((index) => `syncblk ${String(index)}`));
        await expectReadsWell(page, "the locks' raw state in the expert view");
    });

    test('stored-orders.net11.0: a query is filled in from what the dump holds, and answers as the command-line tool does, whose command it writes', async ({
        page,
    }) => {
        const dump = corpusDump('stored-orders.net11.0');
        const type = 'DumpMiner.Corpus.Scenarios.Marketplace.Order';
        const [paid, everyPaid, inUtrecht] = await Promise.all([
            cliQuery(dump, 'objects-by-field', `type=${type}`, 'field=Status', 'value=Paid', 'derived=false'),
            cliQuery(dump, 'objects-by-field', `type=${type}`, 'field=Status', 'value=Paid'),
            cliQuery(dump, 'objects-by-field', `type=${type}`, 'field=Buyer.Address.City', 'value=Utrecht'),
            analyze(page, dump),
        ]);
        await page.getByRole('tab', { name: 'Heap' }).click();
        const lists = page.getByRole('navigation', { name: "The heap's lists" });
        await lists.getByRole('link', { name: 'Queries' }).click();
        let heap = await answered(page, 'Heap', 'queries');
        await expect(heap.locator('dl.queries dt')).toHaveText(catalog.queries.map((query) => query.title));
        await expectReadsWell(page, 'the queries');

        // A part of its name finds the type, and the field, in the lists of what the dump holds.
        await heap.getByRole('link', { name: 'Objects by the value of a field' }).click();
        heap = await answered(page, 'Heap', 'query');
        const run = heap.getByRole('button', { name: 'Run the query' });
        await expect(run).toBeDisabled();
        await expect(heap.getByText('Still to fill in: Type, Field, Value.')).toBeVisible();
        const typed = heap.getByRole('combobox', { name: 'Type' });
        await typed.fill('Marketplace.Order');
        const orders = page.getByRole('option', { name: /^DumpMiner\.Corpus\.Scenarios\.Marketplace\.Order [\d,]+ objects$/ });
        await expect(orders).toBeVisible();
        await expectAccessible(page, '[role="listbox"]');
        await orders.click();
        const field = heap.getByRole('combobox', { name: 'Field', exact: true });
        await field.fill('stat');
        await page.keyboard.press('ArrowDown');
        await expect(page.getByRole('option', { name: /^Status / })).toBeVisible();
        await expectAccessible(page, '[role="listbox"]');
        await page.keyboard.press('Enter');
        await expect(heap.getByText('Still to fill in: Value.')).toBeVisible();
        await heap.getByRole('button', { name: 'Pick one Value' }).click();
        await page.getByRole('option', { name: 'Paid', exact: true }).click();
        await heap.getByText('Look at the types that derive from it too').click();
        await expectKeyboardReachesEverything(page);
        await run.click();

        const found = heap.locator('table.query-objects tbody tr');
        await expectQueryAnswer(heap, paid);
        await expect(found.locator('th')).toHaveText((paid.objects?.items ?? []).map((item) => item.address));
        await expect(found.locator('td').first()).toHaveText('Paid (5)');
        await expectReadsWell(page, 'the orders that are paid');

        // What was left out is one step away, and Back returns to the answer without it.
        expect(paid.derivedNotExamined).toBeGreaterThan(0);
        await heap.getByRole('link', { name: 'Look at them too' }).click();
        await expectQueryAnswer(heap, everyPaid);
        await page.keyboard.press(backKey);
        await expectQueryAnswer(heap, paid);

        // The command that the expert view writes, run as it is written, finds the same.
        await page.getByRole('button', { name: 'Expert view' }).click();
        const command = await heap.locator('code.command').textContent();
        expect((await runCommand<HeapQueryReport>(`${command ?? ''} --top 100`)).result).toEqual(paid);
        await expectReadsWell(page, 'the orders that are paid, in the expert view');
        await page.getByRole('button', { name: 'Expert view' }).click();

        // A field of an object that a field holds, through two objects; what is typed after a click replaces the choice made.
        await page.setViewportSize({ width: 1280, height: 900 });
        await heap.getByText('Look at the types that derive from it too').click();
        await field.fill('Buyer');
        await page.getByRole('option', { name: /^Buyer / }).click();
        await heap.getByRole('combobox', { name: 'Field of Buyer', exact: true }).fill('Address');
        await page.getByRole('option', { name: /^Address / }).click();
        await heap.getByRole('combobox', { name: 'Field of Address', exact: true }).click();
        await page.keyboard.type('City');
        await page.getByRole('option', { name: /^City / }).click();
        await heap.getByRole('textbox', { name: 'Value', exact: true }).fill('Utrecht');
        await expect(heap.getByText('The answer below is to what was asked before the change.')).toBeVisible();
        await page.keyboard.press('Enter');
        await expectQueryAnswer(heap, inUtrecht);
        await expect(found.locator('td:nth-child(2)')).toHaveText((inUtrecht.objects?.items ?? []).map(() => '“Utrecht”'));

        // Who comes to the field from the keyboard, on a page that is scrolled, finds the list open, and the page where it was.
        await page.evaluate(() => {
            window.scrollTo(0, 100);

            // The page hears of its scroll with the next frame, and one it hears of after the list opened closes the list.
            return new Promise(requestAnimationFrame);
        });
        await field.fill('Deadline');
        await page.getByRole('option', { name: /^Deadline / }).click();
        expect(await page.evaluate(() => window.scrollY)).toBe(100);

        // A value that the field can't hold is an error that says how to write one, not an answer that nothing matches.
        await heap.getByRole('textbox', { name: 'Value', exact: true }).fill('soon');
        await page.keyboard.press('Enter');
        await expect(heap.getByRole('alert')).toContainText('Deadline is a duration, as "00:30:00" or "1.12:00:00", and "soon" is not.');
        await expectAccessible(page);
    });

    test('stored-orders.net11.0 and collection-shapes.net11.0: the values of a field with the objects of each, and a query that needs nothing filled in', async ({
        page,
    }) => {
        const dump = corpusDump('stored-orders.net11.0');
        const type = 'DumpMiner.Corpus.Scenarios.Marketplace.Order';
        const shapes = corpusDump('collection-shapes.net11.0');
        const [byTenant, south, emptiest, sized] = await Promise.all([
            cliQuery(dump, 'group-by-field', `type=${type}`, 'field=TenantId'),
            cliQuery(dump, 'objects-by-field', `type=${type}`, 'field=TenantId', 'value=south'),
            cliQuery(shapes, 'nearly-empty-collections'),
            cliQuery(shapes, 'nearly-empty-collections', 'capacity=5000'),
            analyze(page, dump),
        ]);

        // From the objects of a type, with the type filled in.
        await page.getByRole('tab', { name: 'Heap' }).click();
        let heap = await answered(page, 'Heap', 'types');
        await heap.getByRole('searchbox').fill('Marketplace.Order');
        await heap.getByRole('link', { name: type, exact: true }).click();
        heap = await answered(page, 'Heap', 'objects');
        await heap.getByRole('link', { name: 'How many objects have each value' }).click();
        heap = await answered(page, 'Heap', 'query');
        await expect(heap.getByRole('combobox', { name: 'Type' })).toHaveValue(type);
        await heap.getByRole('combobox', { name: 'Field to group by' }).fill('TenantId');
        await page.getByRole('option', { name: /^TenantId / }).click();
        await heap.getByRole('button', { name: 'Run the query' }).click();
        const groups = heap.locator('table.query-groups tbody tr');
        await expect(groups.locator('td.num:nth-child(2)')).toHaveText((byTenant.groups?.items ?? []).map((group) => count(group.objects.count)));
        await expect(groups.locator('th')).toHaveText(
            (byTenant.groups?.items ?? []).map(({ keys: [key] }) => (key?.kind === 'null' ? 'null' : `“${key?.text ?? ''}”`)),
        );
        await expectReadsWell(page, 'the tenants of the orders');

        await heap.getByRole('link', { name: 'List them: the objects whose TenantId is “south”', exact: true }).click();
        heap = await answered(page, 'Heap', 'query');
        await expect(heap.getByRole('heading', { level: 2 })).toHaveText(/objects whose TenantId is “south”$/);
        await expect(heap.locator('table.query-objects tbody th')).toHaveText((south.objects?.items ?? []).map((item) => item.address));
        await expectAccessible(page);

        await analyze(page, shapes);
        await page.getByRole('tab', { name: 'Heap' }).click();
        await page.getByRole('navigation', { name: "The heap's lists" }).getByRole('link', { name: 'Queries' }).click();
        heap = await answered(page, 'Heap', 'queries');
        await heap.getByRole('link', { name: 'Collections and arrays with much unused room' }).click();
        heap = await answered(page, 'Heap', 'query');
        await expectQueryAnswer(heap, emptiest);
        await expect(heap.locator('table.query-objects tbody tr > th')).toHaveText((emptiest.objects?.items ?? []).map((item) => item.address));
        await expectReadsWell(page, 'the collections that are nearly empty');
        await heap.getByRole('textbox', { name: 'Room for at least this many items' }).fill('5000');
        await page.keyboard.press('Enter');
        await expectQueryAnswer(heap, sized);
    });

    test('imported-order-crash.net11.0: a crash on a missing value says how many other objects are without it and what they share, and lists them', async ({
        page,
    }) => {
        const dump = corpusDump('imported-order-crash.net11.0');
        const [report] = await Promise.all([cliJson<AnalysisReport>('analyze', dump), analyze(page, dump)]);
        const finding = report.findings.find((f) => f.evidenceIds.some((id) => report.evidence[id]?.kind === 'value-comparison'));
        const compared = Object.values(report.evidence).find((e) => e.kind === 'value-comparison');
        const [trait, ...others] = compared?.traits ?? [];
        if (finding === undefined || compared === undefined || trait === undefined) {
            throw new Error('The command-line tool compares no objects.');
        }

        expect(others).toEqual([]);
        await page
            .getByRole('region', { name: 'Other findings' })
            .getByRole('listitem')
            .filter({ hasText: finding.message.text })
            .getByRole('button')
            .first()
            .click();
        const drawer = page.getByRole('dialog');
        await expect(drawer.getByRole('columnheader')).toHaveText([
            'What they share',
            `Of the ${count(compared.countMissing)} with null`,
            `Of the ${count(compared.count - compared.countMissing)} others`,
            'The one that the code used',
        ]);
        await expect(drawer.getByRole('rowheader')).toHaveText(`${trait.field} is ${trait.value?.member ?? ''} (${trait.value?.text ?? ''})`);
        await expect(drawer.locator('tbody td')).toHaveText([count(trait.count), count(trait.countOfOthers), 'yes']);
        await expectAccessible(page);

        await drawer.getByRole('link', { name: `List the ${count(compared.countMissing)} without it` }).click();
        const heap = await answered(page, 'Heap', 'query');
        await expect(heap.locator('table.query-objects tbody tr')).toHaveCount(compared.countMissing);
        await expect(heap.locator('table.query-objects tbody')).toContainText(compared.used[0]?.address ?? '');
        await expectAccessible(page);

        // A field of an object leads to the code that sets and uses it.
        await heap.locator('table.query-objects tbody').getByRole('link').first().click();
        await answered(page, 'Heap', 'object');
        await heap.getByRole('table').getByRole('link', { name: 'Customer', exact: true }).click();
        const usages = await answered(page, 'Code', 'usages');
        await expect(usages.getByRole('heading', { level: 3 })).toHaveText('Order.Customer');
        await expect(usages.getByRole('table', { name: 'Code that sets it' })).toBeVisible();
    });

    test('imported-order-crash.net11.0: the code that sets and uses the missing value, each place marked in its C#, as the command-line tool finds it', async ({
        page,
    }) => {
        const dump = corpusDump('imported-order-crash.net11.0');
        const contact = 'DumpMiner.CrashPrograms.dll!DumpMiner.CrashPrograms.OrderContacts.Order.Contact';
        const [report, { members }] = await Promise.all([
            cliJson<AnalysisReport>('analyze', dump),
            cliJson<MemberUsageReport>('usages', dump, contact),
            analyze(page, dump),
        ]);
        const evidence = Object.values(report.evidence).find((e) => e.kind === 'member-usage');
        const finding = report.findings.find((f) => f.evidenceIds.some((id) => report.evidence[id]?.kind === 'member-usage'));
        const [searched] = members ?? [];
        if (finding === undefined || evidence === undefined || searched === undefined) {
            throw new Error('The command-line tool finds no code that uses the value.');
        }

        const methods = (usage: MemberUsage) =>
            [usage.sets, usage.creations, usage.uses].flatMap((list) => list?.items.map((place) => csharpMember(place.method)) ?? []);

        // The finding: who leaves it null, and the way to the line that does.
        await page
            .getByRole('region', { name: 'Other findings' })
            .getByRole('listitem')
            .filter({ hasText: finding.message.text })
            .getByRole('button')
            .first()
            .click();
        const drawer = page.getByRole('dialog');
        await expect(drawer.locator('table.usage').getByRole('rowheader').getByRole('link')).toHaveText(methods(evidence.usage));
        await expectAccessible(page);
        const creates = drawer.getByRole('table', { name: 'Code that creates an object and leaves it null' });
        await creates.getByRole('link').first().click();
        const code = await answered(page, 'Code', 'code');
        await expect(code.getByText('The marked line is the place you opened.')).toBeVisible();
        await expect(code.locator('pre.code mark.code-here')).toHaveText(/new Order/);
        await expectAccessible(page);

        // Any other field, by its name.
        await code.getByRole('link', { name: 'Other code' }).click();
        const asked = code.getByLabel('A field, a property or a method, as Namespace.Type.Member');
        await asked.fill(`${contact}s`);
        await asked.press('Enter');
        const usages = await answered(page, 'Code', 'usages');
        await expect(usages.getByText('has no field, property or method named Contacts')).toBeVisible();
        const corrected = usages.getByLabel('Correct the name, or give another');
        await corrected.fill(contact);
        await corrected.press('Enter');
        await expect(usages.locator('table.usage').getByRole('rowheader').getByRole('link')).toHaveText(methods(searched));
        await expect(usages.getByText(`${count(searched.countReaders)} methods read it.`)).toBeVisible();
        await expectReadsWell(page, 'the code that uses a value');
        await usages.getByRole('table', { name: 'Code that uses it without a check for null' }).getByRole('link').first().click();
        await answered(page, 'Code', 'code');
        await expect(code.locator('pre.code mark.code-here')).toHaveText(/Contact/);
        await page.keyboard.press(backKey);
        await expect(usages.locator('table.usage')).toHaveCount(3);
    });

    test('requests-in-flight.net11.0: the web requests that were not answered, and how many of them have each value of a field', async ({ page }) => {
        const dump = corpusDump('requests-in-flight.net11.0');
        const path = '_features.Collection.Path';
        const [requests, byEndpoint, byPath] = await Promise.all([
            cliQuery(dump, 'web-requests'),
            cliQuery(dump, 'web-requests-by-endpoint'),
            cliQuery(dump, 'web-requests-by-endpoint', `by=${path}`),
            analyze(page, dump),
        ]);
        const inWords = (value: HeapQueryValue | undefined) =>
            value?.kind === 'null' ? 'null' : value?.kind === 'text' ? `“${value.text ?? ''}”` : (value?.text ?? '');
        await page.getByRole('tab', { name: 'Heap' }).click();
        await answered(page, 'Heap', 'types');
        await page.getByRole('navigation', { name: "The heap's lists" }).getByRole('link', { name: 'Queries' }).click();
        let heap = await answered(page, 'Heap', 'queries');

        // Nothing to fill in and nothing to change: the answer is all there is.
        await heap.getByRole('link', { name: 'Web requests being served', exact: true }).click();
        heap = await answered(page, 'Heap', 'query');
        await expectQueryAnswer(heap, requests);
        await expect(heap.locator('table.query-objects thead th')).toHaveText([
            'Address',
            'Method',
            'Path',
            'Query string',
            'Endpoint',
            'Client is gone',
            'Own size',
        ]);
        await expect(heap.locator('table.query-objects tbody td:nth-child(3)')).toHaveText(
            (requests.objects?.items ?? []).map((item) => inWords(item.values[1])),
        );
        await expect(heap.getByRole('button', { name: 'Run the query' })).toHaveCount(0);
        await expectReadsWell(page, 'the web requests');

        await page.getByRole('navigation', { name: "The heap's lists" }).getByRole('link', { name: 'Queries' }).click();
        heap = await answered(page, 'Heap', 'queries');
        await heap.getByRole('link', { name: 'Web requests being served, by endpoint' }).click();
        heap = await answered(page, 'Heap', 'query');
        const keys = heap.locator('table.query-groups tbody th');
        await expect(keys).toHaveText((byEndpoint.groups?.items ?? []).map((group) => inWords(group.keys[0])));
        await expectReadsWell(page, 'the endpoints of the web requests');

        // Of the requests that wait in one endpoint, what tells them apart is shown too.
        await heap.getByRole('link', { name: /^List them: .* \/orders / }).click();
        heap = await answered(page, 'Heap', 'query');
        await expect(heap.locator('table.query-objects thead th')).toHaveText(['Address', 'Endpoint', 'Method', 'Path', 'Client is gone', 'Own size']);
        await expect(heap.locator('table.query-objects tbody td:nth-child(4)')).toHaveText(['“/orders”', '“/orders”']);
        await page.getByRole('button', { name: '← Back' }).click();
        heap = await answered(page, 'Heap', 'query');

        // The fields people ask by have a title, and every other field is in a list of its own.
        const by = heap.getByRole('button', { name: /Field to count by$/ });
        await by.click();
        await page.getByRole('option', { name: 'Path', exact: true }).click();
        await heap.getByRole('button', { name: 'Run the query' }).click();
        await expect(keys).toHaveText((byPath.groups?.items ?? []).map((group) => inWords(group.keys[0])));
        await by.click();
        await page.getByRole('option', { name: 'Another field…' }).click();
        await expect(heap.getByRole('combobox', { name: 'Which field', exact: true })).toBeVisible();
        await expectAccessible(page);
    });

    test('loh-fragmentation-oom.net11.0: the allocation that failed for lack of memory reads as the command-line tool reads it', async ({ page }) => {
        const dump = corpusDump('loh-fragmentation-oom.net11.0');
        const [oom] = await Promise.all([cliJson<CliOutOfMemory>('out-of-memory', dump), analyze(page, dump)]);
        await page.getByRole('tab', { name: 'Heap' }).click();
        await answered(page, 'Heap', 'types');
        await page.getByRole('navigation', { name: "The heap's lists" }).getByRole('link', { name: 'Out of memory' }).click();
        const heap = await answered(page, 'Heap', 'out-of-memory');
        expect(oom.records.length).toBeGreaterThan(0);
        await expect(heap.locator('table.out-of-memory tbody th')).toHaveText(oom.records.map((r) => String(r.heap)));
        await expect(heap.locator('table.out-of-memory tbody td:nth-child(2)')).toHaveText(oom.records.map((r) => count(r.allocationBytes)));
        // The scenario's 24 MiB array fails with no failure to get memory, so the runtime leaves its heap unrecorded.
        await expect(heap.locator('table.out-of-memory tbody td:nth-child(3)')).toHaveText(
            oom.records.map((r) =>
                r.largeObjectHeap == null ? 'large object heap, by its size' : r.largeObjectHeap ? 'large object heap' : 'small object heap',
            ),
        );
        await expect(heap.getByText('By its size, an allocation of 85,000 bytes or more is for the large object heap')).toBeVisible();
        await expect(heap.locator('.sos')).toHaveCount(0);
        await expectReadsWell(page, 'an allocation that failed for lack of memory');
    });

    test('sync-over-async.net10.0: the thread pool, the timers and the async calls show what the command-line tool reports, and SOS commands in the expert view', async ({
        page,
    }) => {
        const dump = corpusDump('sync-over-async.net10.0');
        const [pool, timers, chains] = await Promise.all([
            cliJson<CliThreadPool>('threadpool', dump, '--top', '100'),
            cliJson<CliTimers>('timers', dump, '--top', '100'),
            cliJson<AsyncReport>('async', dump, '--top', '100'),
            analyze(page, dump),
        ]);
        const palette = page.getByRole('searchbox', { name: 'Go to a view, evidence, a thread, a type or an address' });
        await page.keyboard.press('Control+k');
        await palette.fill('Thread pool');
        await page.getByRole('menuitem', { name: /^Thread pool/ }).click();
        await expect(selectedTab(page)).toHaveText('Threads');
        let panel = await answered(page, 'Threads', 'pool');
        await expect(panel.getByRole('heading', { level: 2 })).toBeFocused();
        const queued = pool.queuedWorkItems ?? 0;
        await expect(panel.locator('p.verdict-line')).toContainText(`${plural(queued, 'work item')} ${queued === 1 ? 'waits' : 'wait'} in the queues`);
        if (pool.counters !== null) {
            await expect(panel.locator('p.verdict-line')).toContainText(
                `${count(pool.counters.workersRunning)} of ${plural(pool.counters.workersTotal, 'worker')}`,
            );
        }

        await expect(panel.locator('table.pool-callbacks tbody tr')).toHaveCount(pool.callbacks.length);
        await expect(panel.locator('table.pool-items tbody tr')).toHaveCount(firstPage(pool.workItems?.total ?? 0));
        await expectReadsWell(page, 'the thread pool');
        await expectKeyboardReachesEverything(page);

        // The expert view lists every item by its address, which opens the object, and gives the SOS command.
        await page.getByRole('button', { name: 'Expert view' }).click();
        await expect(panel.locator('dl.pool-counters')).toContainText('Workers Total');
        await expect(panel.locator('.sos code')).toHaveText(['threadpool -wi']);
        const item = pool.workItems?.items[0]?.address ?? null;
        if (item !== null) {
            await expect(panel.locator('table.pool-items tbody tr').first().getByRole('link', { name: item, exact: true })).toBeVisible();
        }

        await expectReadsWell(page, 'the thread pool in the expert view', ['light']);

        const lists = page.getByRole('navigation', { name: 'Threads, thread pool, timers and async calls' });
        await lists.getByRole('link', { name: 'Timers' }).click();
        panel = await answered(page, 'Threads', 'timers');
        await expect(panel.locator('table.timer-callbacks tbody tr')).toHaveCount(timers.callbacks.length);
        await expect(panel.locator('table.timers tbody tr')).toHaveCount(firstPage(timers.timers?.total ?? 0));
        await expect(panel.locator('.sos code')).toHaveText(['timerinfo']);

        await lists.getByRole('link', { name: 'Async calls' }).click();
        panel = await answered(page, 'Threads', 'async');
        await expect(panel.locator('table.async-methods tbody tr')).toHaveCount(chains.methods.length);
        await expect(panel.locator('table.async-chain-table')).toHaveCount(firstPage(chains.chains?.total ?? 0));
        await expect(panel.locator('.sos code')).toHaveText(['dumpasync --tasks', 'dumpasync --stats']);
        const first = chains.chains?.items[0];
        if (first !== undefined) {
            await expect(panel.locator(`table[data-chain="${String(first.number)}"] tbody tr`)).toHaveCount(first.frames.length);
        }

        await expectReadsWell(page, 'the async calls in the expert view', ['light']);

        await page.getByRole('button', { name: 'Expert view' }).click();
        await expect(panel.locator('p.verdict-line')).toContainText(`in ${plural(chains.counts.chains, 'chain')} of awaits`);
        await expectAwaitsCountedOnce(panel, chains);
        const waiting = chains.chains?.items.flatMap((c) => c.frames).find((f) => f.waitingThread !== null)?.waitingThread?.managedThreadId;
        if (waiting !== undefined) {
            await panel
                .locator('.async-chains')
                .getByRole('link', { name: String(waiting), exact: true })
                .first()
                .click();
            await expect(page.locator('.thread-group.focused .here')).toHaveText(String(waiting));
            await page.keyboard.press(backKey);
            await expect(page.getByRole('tabpanel', { name: 'Threads' }).getByRole('heading', { level: 2 })).toHaveText('Async calls');
        }

        await expectReadsWell(page, 'the async calls');
        await expectKeyboardReachesEverything(page);
    });

    test('async-waits.net11.0: the timers by what they call, and the async calls a page at a time, as the command-line tool lists them', async ({ page }) => {
        const dump = corpusDump('async-waits.net11.0');
        const [pool, timers, chains, next] = await Promise.all([
            cliJson<CliThreadPool>('threadpool', dump),
            cliJson<CliTimers>('timers', dump, '--top', '100'),
            cliJson<AsyncReport>('async', dump, '--top', '100'),
            cliJson<AsyncReport>('async', dump, '--top', '100', '--skip', '100'),
            analyze(page, dump),
        ]);
        await page.getByRole('tab', { name: 'Threads' }).click();
        const lists = page.getByRole('navigation', { name: 'Threads, thread pool, timers and async calls' });
        await lists.getByRole('link', { name: 'Thread pool' }).click();
        let panel = await answered(page, 'Threads', 'pool');
        await expect(panel.locator('table.pool-items tbody tr')).toHaveCount(firstPage(pool.workItems?.total ?? 0));

        await lists.getByRole('link', { name: 'Timers' }).click();
        panel = await answered(page, 'Threads', 'timers');
        await expect(panel.locator('p.verdict-line')).toContainText(`${plural(timers.count, 'timer')} ${timers.count === 1 ? 'is' : 'are'} set`);
        await expect(panel.locator('table.timer-callbacks tbody tr')).toHaveCount(timers.callbacks.length);
        await expect(panel.locator('table.timers tbody tr')).toHaveCount(firstPage(timers.timers?.total ?? 0));
        const timer = timers.timers?.items[0]?.address ?? '';
        await expectReadsWell(page, 'the timers');
        await panel.locator('table.timers tbody tr').first().getByRole('link').first().click();
        await expect(selectedTab(page)).toHaveText('Heap');
        await expect(page.getByRole('tabpanel', { name: 'Heap' }).getByRole('heading', { level: 2 })).toContainText(timer);
        await page.keyboard.press(backKey);

        await lists.getByRole('link', { name: 'Async calls' }).click();
        panel = await answered(page, 'Threads', 'async');
        await expect(panel.locator('table.async-methods tbody tr')).toHaveCount(chains.methods.length);
        const shown = async () =>
            (await panel.locator('.async-chain').evaluateAll((items) => items.map((i) => i.getAttribute('data-chains') ?? '')))
                .join(' ')
                .split(' ')
                .map(Number);
        expect((await shown()).sort((a, b) => a - b)).toEqual((chains.chains?.items ?? []).map((c) => c.number).sort((a, b) => a - b));
        await expectAwaitsCountedOnce(panel, chains);
        await expectReadsWell(page, 'the async calls');
        if ((chains.chains?.total ?? 0) > 100) {
            await panel.getByRole('button', { name: /^Next/ }).click();
            await expect(panel.locator('.pager [role="status"]')).toContainText('Chains 101 to');
            await expect.poll(async () => (await shown()).sort((a, b) => a - b)).toEqual((next.chains?.items ?? []).map((c) => c.number).sort((a, b) => a - b));
            await expectAwaitsCountedOnce(panel, next);
        }

        // Chains of tasks alone come in too, from the first page again.
        await choose(panel.getByRole('radiogroup', { name: 'Chains to list' }), 'Also tasks no async method awaits');
        await expect(panel.locator('p.verdict-line')).toBeVisible();
        if ((chains.chains?.total ?? 0) > 100) {
            await expect(panel.locator('.pager [role="status"]')).toContainText('Chains 1 to');
        }

        await expectKeyboardReachesEverything(page);
    });

    test('async-dropped-feeds.net11.0-runtime-async: the calls that runtime async runs show as methods that await each other, as the command-line tool lists them', async ({
        page,
    }) => {
        const dump = corpusDump('async-dropped-feeds.net11.0-runtime-async');
        const [chains] = await Promise.all([cliJson<AsyncReport>('async', dump, '--top', '100'), analyze(page, dump)]);
        const suspended = chains.counts.runtimeAsyncMethods ?? 0;
        expect(suspended).toBeGreaterThan(0);
        await page.getByRole('tab', { name: 'Threads' }).click();
        await page.getByRole('navigation', { name: 'Threads, thread pool, timers and async calls' }).getByRole('link', { name: 'Async calls' }).click();
        const panel = await answered(page, 'Threads', 'async');
        await expect(panel.locator('p.verdict-line')).toContainText(`${plural(chains.counts.stateMachines + suspended, 'async method call')} are in progress`);
        await expect(panel.locator('table.async-methods tbody tr')).toHaveCount(chains.methods.length);
        const tree = panel.locator('.async-chains');
        await expect(tree).toContainText('awaited by SessionFeed.WaitForUpdateAsync, suspended at an await');
        await expectAwaitsCountedOnce(panel, chains);
        await expect(tree).toContainText('that nothing but calls that wait references, so no code can complete it: they wait forever.');
        await expectReadsWell(page, 'the calls that runtime async runs');

        // The expert view lists every object of a call, each suspended method by its name, and says how SOS lists them.
        await page.getByRole('button', { name: 'Expert view' }).click();
        const first = chains.chains?.items.find((c) => c.frames.some((f) => f.kind === 'runtime-async-method'));
        const table = panel.locator(`table[data-chain="${String(first?.number)}"]`);
        await expect(table.locator('tbody tr')).toHaveCount(first?.frames.length ?? 0);
        await expect(table).toContainText(first?.frames.find((f) => f.kind === 'runtime-async-method')?.method ?? '');
        await expect(panel.locator('.sos')).toContainText('its numbers differ from those here');
        await expectReadsWell(page, 'the calls that runtime async runs in the expert view', ['light']);
    });

    test('deadlock.net11.0: saves the files of the modules a filter shows into a new folder', async ({ page }) => {
        const dump = corpusDump('deadlock.net11.0');
        const folder = await tempFolder();
        try {
            await analyze(page, dump);
            await page.getByRole('tab', { name: 'Modules' }).click();
            const panel = await answered(page, 'Modules', 'modules');
            await panel.getByLabel('Find modules by name or path').fill('DumpMiner.Corpus');
            const shown = await panel.locator('table.modules tbody tr').count();
            expect(shown).toBeGreaterThan(0);
            await panel.getByLabel('Full path of a folder on this machine').fill(folder);
            await panel.getByRole('button', { name: `Save the ${plural(shown, 'module')} shown` }).click();
            const saved = panel.locator('section[aria-labelledby="save-modules"] [role="status"]');
            await expect(saved).toContainText(`Wrote ${String(shown)} of ${plural(shown, 'module')} into ${folder}`);
            await expect(saved.locator('table.saved-modules tbody tr')).toHaveCount(shown);
            const [made] = await readdir(folder);
            expect(made).toBe('dump-modules');
            expect(await readdir(join(folder, made ?? ''))).toHaveLength(shown);
            await expectAccessible(page);
        } finally {
            await rm(folder, { recursive: true, force: true });
        }
    });

    test('deadlock.net11.0: tells what the file of a module says about itself, as the command-line tool reads it', async ({ page }) => {
        const dump = corpusDump('deadlock.net11.0');
        const report = await cliJson<ModuleReport>('modules', dump, '--image', '--name', 'DumpMiner.Corpus.dll');
        const image = report.images[0];
        const pdb = image?.debug.find((d) => d.pdb !== null)?.pdb;
        expect(image?.assembly?.name).toBe('DumpMiner.Corpus');
        expect(pdb).toBeDefined();

        await analyze(page, dump);
        await page.getByRole('tab', { name: 'Modules' }).click();
        const panel = await answered(page, 'Modules', 'modules');
        const row = panel.locator('table.modules > tbody > tr').filter({ has: page.locator('th > span.mono', { hasText: /^DumpMiner\.Corpus\.dll$/ }) });
        await expect(row).toHaveCount(1);
        const about = row.getByRole('button', { name: 'About its file' });
        await about.click();
        await expect(about).toHaveAttribute('aria-expanded', 'true');
        const file = panel.locator(`#${(await about.getAttribute('aria-controls')) ?? ''}`);
        await expect(file).toContainText(`.NET assembly DumpMiner.Corpus, version ${image?.assembly?.version ?? ''}`);
        await expect(file).toContainText(`Built from commit ${image?.assembly?.sourceRevision ?? ''}`);
        await expect(file).toContainText(`which a symbol server finds by the ID ${pdb?.signature ?? ''} and age ${String(pdb?.age)}`);
        await expect(file).toContainText(image?.source === 'dump' ? "Read from the file's copy in the dump." : 'which has the same build');
        await expectReadsWell(page, 'a module file in the Plain view');

        const expertView = page.getByRole('button', { name: 'Expert view' });
        await expertView.click();
        await expect(file.getByRole('heading', { name: 'PE headers' })).toBeVisible();
        await expect(file.locator('table.image-sections > tbody > tr')).toHaveCount(image?.headers?.sections.length ?? 0);
        await expect(file.locator('table.image-debug > tbody > tr')).toHaveCount(image?.debug.length ?? 0);
        await expect(file).toContainText(image?.headers?.machineValue ?? '');
        // The fact lists share one column of names, so that every value starts at the same x.
        const size = page.viewportSize();
        await page.setViewportSize({ width: 1440, height: 900 });
        const starts = await file
            .locator('.image-fields > .facts > dd')
            .evaluateAll((values) => [...new Set(values.map((v) => Math.round(v.getBoundingClientRect().left)))]);
        const names = await file.locator('.image-fields > .facts > dt').evaluateAll((dts) => dts.map((d) => Math.round(d.getBoundingClientRect().left)));
        expect(starts).toHaveLength(1);
        expect(names.every((x) => x < (starts[0] ?? 0))).toBe(true);
        if (size !== null) {
            await page.setViewportSize(size);
        }
        await expectReadsWell(page, 'a module file in the Expert view');
        await expectReadsWellInChosenThemes(page, 'a module file in the Expert view');
        await expertView.click();

        await about.click();
        await expect(about).toHaveAttribute('aria-expanded', 'false');
        await expect(file).toHaveCount(0);
        await expectKeyboardReachesEverything(page);
    });

    test('deadlock.net11.0: saves the file of one module by itself, which is the file the command-line tool writes', async ({ page }) => {
        const dump = corpusDump('deadlock.net11.0');
        const folder = await tempFolder();
        const cliFolder = join(await tempFolder(), 'cli');
        try {
            await analyze(page, dump);
            await page.getByRole('tab', { name: 'Modules' }).click();
            const panel = await answered(page, 'Modules', 'modules');
            // System.Runtime.dll is part of the names of other modules, such as System.Runtime.InteropServices.dll.
            const row = panel.locator('table.modules tbody tr').filter({ has: page.locator('th > span.mono', { hasText: /^System\.Runtime\.dll$/ }) });
            await expect(row).toHaveCount(1);
            await row.getByRole('button', { name: 'Save its file' }).click();
            const heading = panel.getByRole('heading', { name: 'Save the file of System.Runtime.dll' });
            await expect(heading).toBeFocused();
            await panel.getByLabel('Full path of a folder on this machine').fill(folder);
            await panel.getByRole('button', { name: 'Save System.Runtime.dll' }).click();
            const saved = panel.locator('section[aria-labelledby="save-modules"] [role="status"]');
            await expect(saved).toContainText(`Wrote 1 of 1 module into ${folder}`);
            const [made] = await readdir(folder);
            expect(await readdir(join(folder, made ?? ''))).toEqual(['System.Runtime.dll']);
            await cliJson<unknown>('modules', dump, '--extract', cliFolder, '--name', 'System.Runtime.dll');
            expect(await readFile(join(folder, made ?? '', 'System.Runtime.dll'))).toEqual(await readFile(join(cliFolder, 'System.Runtime.dll')));
            await expectAccessible(page);

            await panel.getByRole('button', { name: 'Choose all' }).click();
            await expect(panel.getByRole('heading', { name: "Save the modules' files" })).toBeVisible();
        } finally {
            await rm(folder, { recursive: true, force: true });
            await rm(dirname(cliFolder), { recursive: true, force: true });
        }
    });

    test('event-handler-leak.net11.0: from the types to an object, what keeps it alive, and what a fix would free, as the command-line tool does', async ({
        page,
    }) => {
        const dump = corpusDump('event-handler-leak.net11.0');
        const [types] = await Promise.all([cliJson<CliTypes>('types', dump, '--name', 'PriceWidget', '--top', '100'), analyze(page, dump)]);
        const type = types.types?.items[0]?.type ?? '';
        const objects = await cliJson<CliObjects>('objects', dump, '--type', type, '--top', '100');
        const address = objects.objects?.items[0]?.address ?? '';
        const [object, roots] = await Promise.all([cliJson<CliObject>('object', dump, address), cliJson<CliRoots>('roots', dump, address)]);
        const heap = page.getByRole('tabpanel', { name: 'Heap' });

        await page.getByRole('tab', { name: 'Heap' }).click();
        await heap.getByLabel('Find types by name').fill('PriceWidget');
        await expect(heap.getByRole('status')).toHaveText(new RegExp(`^${String(types.types?.total)} types? with “PriceWidget” in the name`));
        expect(await heap.locator('table.types tbody th').allTextContents()).toEqual((types.types?.items ?? []).map((t) => t.type));

        await heap.getByRole('link', { name: type, exact: true }).click();
        await answered(page, 'Heap', 'objects');
        expect(await heap.locator('table.objects tbody th > :first-child').allTextContents()).toEqual((objects.objects?.items ?? []).map((o) => o.address));

        await heap.getByRole('link', { name: address, exact: true }).click();
        await answered(page, 'Heap', 'object');
        await expect(heap.locator('dl.facts dd').first().getByRole('link').first()).toHaveText(object.target?.type ?? '');
        await heap.getByRole('button', { name: 'Find what keeps it alive' }).click();
        await answered(page, 'Heap', 'object');
        await expect(heap.locator('li.root-path')).toHaveCount(roots.roots?.items.length ?? 0);
        const root = roots.roots?.items[0]?.root.name ?? '';
        await expect(heap.locator('li.root-path').first()).toContainText(root);

        // What a fix that lets the event go would free.
        const [whatIf] = await Promise.all([cliJson<CliWhatIf>('whatif', dump, '--cut', `root:${root}`, '--top', '50', '--min-bytes', '0')]);
        await heap.getByRole('link', { name: `What would be freed if the static field ${root} let go` }).click();
        await answered(page, 'Heap', 'whatif');
        await expect(heap.locator('.cuts li')).toContainText(`root:${root}`);
        await expect(heap.locator('.figure-text')).toContainText(`in ${(whatIf.freed?.objects ?? 0).toLocaleString('en-US')} objects would be freed`);
        expect(await heap.locator('table.freed tbody th').allTextContents()).toEqual((whatIf.freed?.types.items ?? []).map((t) => csharpName(t.type)));
        await expectReadsWell(page, 'what a fix would free');
        await page.setViewportSize({ width: 1280, height: 900 });

        // Back at the object, its roots are still shown; the crumbs go back to the types, filtered as they were.
        await page.keyboard.press(backKey);
        await expect(heap.locator('li.root-path')).toHaveCount(roots.roots?.items.length ?? 0);
        await heap.getByRole('navigation', { name: 'Where you are in the heap' }).getByRole('link', { name: 'All types' }).click();
        await expect(heap.getByLabel('Find types by name')).toHaveValue('PriceWidget');
    });

    test("unhandled-exception.net11.0: the crash thread's frames run again in a sandbox, as the command-line tool reruns them", async ({ page }) => {
        test.setTimeout(600_000);
        const dump = corpusDump('unhandled-exception.net11.0');
        const [cli] = await Promise.all([cliJson<ReproduceReport>('reproduce', dump), analyze(page, dump)]);
        const thread = String(cli.thread?.managedThreadId ?? 0);
        await page.keyboard.press('Control+k');
        await page.getByRole('searchbox', { name: 'Go to a view, evidence, a thread, a type or an address' }).fill(thread);
        await page
            .getByRole('menuitem', { name: `Thread ${thread}` })
            .first()
            .click();
        const own = page.locator('.thread-group.focused .thread-stack');
        await expect(own.locator('.answer-wait')).toHaveCount(0, { timeout: 150_000 });

        // Nothing runs until the user asks; then the same frames, outcomes and sandbox as the tool's.
        const rerun = own.getByRole('region', { name: 'Run again in a sandbox' });
        await expect(rerun).toContainText('This runs your program’s code, in a sandbox');
        await rerun.getByRole('button', { name: 'Run again in a sandbox' }).click();
        await expect(rerun.getByRole('status')).toContainText('Running the frames again');
        await expect(rerun.locator('.reproduction')).toBeVisible({ timeout: 540_000 });
        if (cli.sandbox.kind === null) {
            await expect(rerun).toContainText(`No frame was run: ${cli.sandbox.unavailable ?? ''}`);
        } else {
            await expect(rerun).toContainText(verdictWords(cli));
        }

        const rows = rerun.locator('ol.frames-run > li');
        await expect(rows).toHaveCount(cli.frames.length);
        for (const [i, frame] of cli.frames.entries()) {
            await expect(rows.nth(i).locator('div').first()).toContainText(`Frame ${String(frame.index)} ${csharpMember(frame.method.name)}`);
            // Where the frame is in its IL, and its code's tier, are for the expert view.
            await expect(rows.nth(i)).not.toContainText(/IL_[0-9a-f]{4}|tier/);
        }

        // What the rerun set to zero is said once, as the tool says it.
        await expect(rerun.locator('.reproduction > ul > li')).toHaveText(cli.notes);
        await expect(rerun.getByText('set to zero')).toHaveCount(cli.notes.filter((note) => note.includes('set to zero')).length);
        expect(cli.notes.filter((note) => note.includes('set to zero')).length).toBeLessThanOrEqual(1);

        await expect(rerun).toContainText(sandboxWords(cli));
        await expectAccessible(page);
        await expect(rerun.getByRole('button', { name: 'Run again', exact: true })).toBeVisible();
    });

    test("deadlock.net11.0: a thread's own stack and a delegate's method, as the command-line tool reads them", async ({ page }) => {
        const dump = corpusDump('deadlock.net11.0');
        const transfer = 'System.Action<DumpMiner.Corpus.Scenarios.Banking.Account, DumpMiner.Corpus.Scenarios.Banking.Account, System.Threading.Barrier>';
        const [locks, actions] = await Promise.all([
            cliJson<CliLocks>('locks', dump),
            cliJson<CliObjects>('objects', dump, '--type', transfer),
            analyze(page, dump),
        ]);
        const thread = String(locks.locks.items[0]?.owner?.managedThreadId ?? 0);
        const action = actions.objects?.items[0]?.address ?? '';
        const [stack, delegate] = await Promise.all([cliJson<CliStack>('stack', dump, '--thread', thread), cliJson<CliDelegate>('object', dump, action)]);
        const palette = page.getByRole('searchbox', { name: 'Go to a view, evidence, a thread, a type or an address' });
        const go = async (text: string, item: string) => {
            await page.keyboard.press('Control+k');
            await palette.fill(text);
            await page.getByRole('menuitem', { name: item }).first().click();
        };

        // The thread's own stack: the tool's frames, each at its IL offset, and the objects they keep alive.
        await go(thread, `Thread ${thread}`);
        const own = page.locator('.thread-group.focused .thread-stack');
        await expect(own.getByRole('heading', { level: 3 })).toHaveText(`Thread ${thread}’s own stack`);
        await expect(own.locator('.answer-wait')).toHaveCount(0, { timeout: 150_000 });
        const every = own.getByRole('button', { name: 'Show every frame' });
        if (await every.isVisible()) {
            await every.click();
        }

        const frames = own.locator('ol.stack-frames > li');
        expect(await own.locator('ol.stack-frames > li > :first-child').allTextContents()).toEqual(
            stack.frames.items.map((f) => (f.kind === 'managed' ? methodTitle(f.name, f.method?.signature ?? null, false) : f.name)),
        );
        for (const [i, frame] of stack.frames.items.entries()) {
            // Outside the expert view a frame says its source line and the call it is in, never its IL offset.
            const callee = stack.frames.items[i - 1];
            if (frame.source !== null) {
                await expect(frames.nth(i)).toContainText(`At line ${String(frame.source.line)} of `);
            } else if (frame.kind === 'managed' && callee?.kind === 'managed') {
                await expect(frames.nth(i)).toContainText(`its call to ${csharpMember(callee.name)}`);
            }

            await expect(frames.nth(i)).not.toContainText(/IL_[0-9a-f]{4}/);
        }

        // Each frame's arguments and locals, with the tool's values where it stands.
        let read = 0;
        for (const [i, frame] of stack.frames.items.entries()) {
            const variables = [
                ...(frame.arguments ?? []).map((v) => ({ ...v, slot: `argument ${String(v.index)}` })),
                ...(frame.locals ?? []).map((v) => ({ ...v, slot: `V_${String(v.index)}` })),
            ];
            if (variables.length === 0) {
                continue;
            }

            const show = frames.nth(i).getByRole('button', { name: /^Show its / });
            if (await show.isVisible()) {
                await show.click();
            }

            const rows = frames.nth(i).locator('table.frame-variable-table tr.variable');
            await expect(rows).toHaveCount(variables.length);
            for (const [k, variable] of variables.entries()) {
                await expect(rows.nth(k).locator('th')).toHaveText(variable.name ?? variable.slot);
                const value = !variable.available
                    ? 'no location recorded'
                    : variable.kind === 'reference'
                      ? (variable.address ?? 'null')
                      : variable.kind === 'value'
                        ? (variable.value ?? 'not in the dump')
                        : '';
                await expect(rows.nth(k).locator('td').nth(1)).toContainText(value);
            }

            read += variables.length;
        }

        expect(read).toBeGreaterThan(0);
        const kept = [...new Set(stack.frames.items.flatMap((f) => (f.roots ?? []).flatMap((r) => (r.target === null ? [] : [r.target.address]))))];
        const shown = (await own.locator('.frame-roots [role="link"]').allTextContents()).filter((text) => text.startsWith('0x'));
        expect([...new Set(shown)].sort()).toEqual(kept.sort());
        await expectAccessible(page);
        if (kept.length > 0) {
            await own.locator('.frame-roots').getByRole('link', { name: kept[0], exact: true }).first().click();
            await expect(page.getByRole('tabpanel', { name: 'Heap' }).getByRole('heading', { level: 2 })).toContainText(kept[0] ?? '');
        }

        // A delegate names the method it calls and the object it calls it on.
        await go(action, `Open the object at ${action}`);
        await answered(page, 'Heap', 'object');
        const calls = page.locator('section[aria-labelledby="calls"]');
        const call = delegate.delegate?.invocations.items[0];
        await expect(calls).toContainText('Invoked, it calls one method.');
        await expect(calls.locator('li').first()).toContainText(csharpMember(call?.method?.name ?? ''));
        if (call?.target != null) {
            await expect(calls.getByRole('link', { name: call.target.address, exact: true })).toBeVisible();
        }

        await expectAccessible(page);
        await calls.locator('li').first().getByRole('link').first().click();
        await expect(selectedTab(page)).toHaveText('Code');
    });

    test('deadlock.net11.0: the expert view lists every thread as clrthreads does, heads a stack with its thread, and lists the stack slots that keep a lock alive', async ({
        page,
    }) => {
        const dump = corpusDump('deadlock.net11.0');
        const [threads, locks] = await Promise.all([cliJson<CliThreadTable>('threads', dump), cliJson<CliLocks>('locks', dump), analyze(page, dump)]);
        const list = threads.threadList;
        const others = list.filter((t) => t.managedThreadId === null).length;

        // The plain view names each thread's role and says how many threads never ran .NET code.
        await page.getByRole('tab', { name: 'Threads' }).click();
        const panel = await answered(page, 'Threads', 'threads');
        // The main thread has a group of its own, so the group is tagged; the finalizer shares one, so its ID is.
        const roles = list.filter((t) => t.isAlive).flatMap((t) => t.roles);
        expect(roles).toEqual(expect.arrayContaining(['main', 'finalizer']));
        await expect(panel.locator('.thread-group .tag.role')).toHaveText(['main thread']);
        await expect(panel.locator('.thread-group').filter({ hasText: /\b\d+ · finalizer\b/ })).toHaveCount(1);
        for (const named of list.filter((t) => t.isAlive && t.name !== null)) {
            await expect(panel.locator('.thread-group').filter({ hasText: `“${named.name ?? ''}”` })).toHaveCount(1);
        }
        if (others > 0) {
            await expect(panel).toContainText(`The process had ${String(others)} other thread`);
        }
        await expect(panel.getByRole('region', { name: 'Every thread, as clrthreads lists them' })).toHaveCount(0);

        // The expert view adds the table: a row for each thread the command-line tool lists, in its order.
        await page.getByRole('button', { name: 'Expert view' }).click();
        const table = panel.getByRole('region', { name: 'Every thread, as clrthreads lists them' });
        const ids = (rows: typeof list) => rows.map((t) => (t.managedThreadId === null ? 'none' : String(t.managedThreadId)));
        await expect(table.locator('tbody tr')).toHaveCount(list.length);
        expect(await table.locator('tbody th').allTextContents()).toEqual(ids(list));
        expect(await table.locator('tbody td:nth-child(3)').allTextContents()).toEqual(
            list.map((t) => (t.osThreadId === 0 ? 'none' : `0x${t.osThreadId.toString(16)}`)),
        );
        await expect(panel.locator('section.thread-table .sos code')).toHaveText(['clrthreads', 'threads']);

        // A header sorts by its column, and pressed again the other way.
        const header = table.getByRole('columnheader', { name: 'OS ID' });
        const byOsId = [...list].sort((a, b) => (a.osThreadId || Number.MAX_SAFE_INTEGER) - (b.osThreadId || Number.MAX_SAFE_INTEGER));
        await header.getByRole('button').click();
        await expect(header).toHaveAttribute('aria-sort', 'ascending');
        expect(await table.locator('tbody th').allTextContents()).toEqual(ids(byOsId));
        await header.getByRole('button').click();
        await expect(header).toHaveAttribute('aria-sort', 'descending');
        expect(await table.locator('tbody th').allTextContents()).toEqual(ids([...byOsId].reverse()));
        await expectReadsWell(page, 'the thread table in the expert view', ['light']);

        // A thread's stack is headed by its row of the table.
        const finalizer = list.find((t) => t.isAlive && t.roles.includes('finalizer'));
        const id = finalizer?.managedThreadId ?? 0;
        await table.getByRole('link', { name: String(id), exact: true }).click();
        const own = page.locator('.thread-group.focused .thread-stack');
        await expect(own.locator('.answer-wait')).toHaveCount(0, { timeout: 150_000 });
        await expect(own).toContainText(`OS thread 0x${(finalizer?.osThreadId ?? 0).toString(16)}`);
        await expect(own.locator('dl.thread-facts')).toContainText(finalizer?.address ?? '');
        // A dump of Linux records no stack bounds, and the facts then leave them out.
        const bounds = own.locator('dl.thread-facts dt').filter({ hasText: /^Stack$/ });
        if (finalizer?.stackBase == null && finalizer?.stackLimit == null) {
            await expect(bounds).toHaveCount(0);
        } else {
            await expect(own.locator('dl.thread-facts')).toContainText(
                `base ${finalizer.stackBase ?? 'not recorded'}, limit ${finalizer.stackLimit ?? 'not recorded'}`,
            );
        }
        await expectAccessible(page);

        // A stack that keeps a lock's object alive is one root, with the slots of its frames that hold it listed under it.
        const lock = locks.locks.items[0]?.lockObject.address ?? '';
        const roots = await cliJson<CliStackRoots>('roots', dump, lock);
        const stackRoots = (roots.roots?.items ?? []).filter((r) => r.stackSlots !== null);
        expect(stackRoots.length).toBeGreaterThan(0);
        await page.locator('section[aria-labelledby="locks"]').getByRole('link', { name: lock, exact: true }).first().click();
        const heap = await answered(page, 'Heap', 'object');
        await heap.getByRole('button', { name: 'Find what keeps it alive' }).click();
        await answered(page, 'Heap', 'object');
        await expect(heap.locator('li.root-path')).toHaveCount(roots.roots?.items.length ?? 0);
        await expect(heap.locator('.stack-slots')).toHaveCount(stackRoots.length);
        await expect(heap.locator('.stack-slots li')).toHaveCount(stackRoots.reduce((sum, r) => sum + (r.stackSlots?.length ?? 0), 0));
        await expect(heap.locator('.stack-slots').first()).toContainText('each a root to gcroot');
        await expectReadsWell(page, 'the stack slots that keep an object alive, in the expert view', ['light']);
    });

    test('deadlock.net11.0: Ctrl K opens a thread, says what an address or a token is and goes there, and opens a module', async ({ page }) => {
        const dump = corpusDump('deadlock.net11.0');
        const [cli, locks, threads] = await Promise.all([
            exploreWithCli(dump),
            cliJson<CliLocks>('locks', dump),
            cliJson<CliThreadFrames>('threads', dump),
            analyze(page, dump),
        ]);
        const ip =
            threads.groups.flatMap((g) => g.frames).find((f) => f.name === 'DumpMiner.Corpus.Scenarios.Banking.Ledger.Transfer')?.instructionPointer ?? '';
        const method = await cliJson<{ method: { signature: string; methodDesc: string | null; metadataToken: string } | null }>('method', dump, ip);
        const palette = page.getByRole('searchbox', { name: 'Go to a view, evidence, a thread, a type or an address' });
        const go = async (text: string, item: string | RegExp) => {
            await page.keyboard.press('Control+k');
            await palette.fill(text);
            await page.getByRole('menuitem', { name: item }).first().click();
        };

        const thread = cli.threads.groups.at(-1)?.threads[0]?.managedThreadId ?? 0;
        await go(String(thread), `Thread ${String(thread)}`);
        await expect(selectedTab(page)).toHaveText('Threads');
        await expect(page.locator('.thread-group.focused .here')).toHaveText(String(thread));

        // An address says what it is, as the command-line tool's whatis does, and goes to the view that shows it. The answer
        // replaces the items made from the address: the first new one is in focus, as the field says, and Enter runs it.
        const lock = locks.locks.items[0]?.lockObject.address ?? '';
        await page.keyboard.press('Control+k');
        await palette.fill(lock.toUpperCase().replace('0X', '0x'));
        await expect(page.getByRole('menuitem').first()).toContainText(`${lock}: An object of the type `);
        await expect(async () => {
            const active = await palette.getAttribute('aria-activedescendant');
            expect(active).not.toBeNull();
            await expect(page.locator(`[id="${active ?? ''}"]`)).toContainText(`${lock}: An object of the type `, { timeout: 100 });
        }).toPass();
        await expectAccessible(page);

        // Text that then matches nothing leaves no item in focus: the field names no item that has gone. The menu sets
        // the item in focus half a second after the user types forward, so the check waits that long.
        await palette.fill('zzqx');
        await expect(page.getByText('Nothing here matches.')).toBeVisible();
        await page.waitForTimeout(700);
        const none = await palette.getAttribute('aria-activedescendant');
        if (none !== null) {
            await expect(page.locator(`[id="${none}"]`)).toHaveCount(1);
        }
        await expectAccessible(page);
        await palette.fill(lock);
        await expect(page.getByRole('menuitem').first()).toContainText(`${lock}: An object of the type `);
        await expect(async () => {
            const active = await palette.getAttribute('aria-activedescendant');
            await expect(page.locator(`[id="${active ?? ''}"]`)).toContainText(`${lock}: An object of the type `, { timeout: 100 });
        }).toPass();
        await page.keyboard.press('Enter');
        await expect(selectedTab(page)).toHaveText('Heap');
        await expect(page.getByRole('tabpanel', { name: 'Heap' }).getByRole('heading', { level: 2 })).toContainText(lock);

        const methodDesc = method.method?.methodDesc ?? '';
        await go(methodDesc, `${methodDesc}: The method descriptor of ${method.method?.signature ?? ''}`);
        await expect(selectedTab(page)).toHaveText('Code');
        await expect((await answered(page, 'Code', 'code')).getByRole('heading', { level: 3 })).toHaveText(method.method?.signature ?? '');

        // Any address also reads the memory there.
        await go(methodDesc, `Read the memory at ${methodDesc}`);
        await expect((await answered(page, 'Heap', 'memory')).getByRole('heading', { level: 2 })).toHaveText(`Memory at ${methodDesc}`);

        // A bare token is looked up in every module, the program's own first.
        const token = method.method?.metadataToken ?? '';
        await page.getByRole('tab', { name: 'Report' }).click();
        await go(token, `${token}: In DumpMiner.Corpus.dll, the method DumpMiner.Corpus.Scenarios.Banking.Ledger.Transfer`);
        await expect(selectedTab(page)).toHaveText('Code');
        await expect((await answered(page, 'Code', 'code')).getByRole('heading', { level: 3 })).toContainText('Ledger.Transfer');

        await expectModules(page, cli);
        const module = cli.modules.modules.at(-1)?.name ?? '';
        await page.getByRole('tab', { name: 'Report' }).click();
        await go(module, module);
        await expect(selectedTab(page)).toHaveText('Modules');
        await expect(page.locator('table.modules tr.focused')).toBeFocused();
        await expect(page.locator('table.modules tr.focused th .mono').first()).toHaveText(module);
    });

    for (const id of ['deadlock.net11.0', 'thread-static-cache.net11.0']) {
        test(`${id}: every view shows what the command-line tool reports, and reads well in both color schemes`, async ({ page }) => {
            const dump = corpusDump(id);
            const [cli] = await Promise.all([exploreWithCli(dump), analyze(page, dump)]);
            await expectExplorer(page, cli);
        });
    }

    // The cycles the graph draws are the deadlock the analysis finds, from the same lock table; a lock convoy is no cycle.
    for (const id of ['deadlock.net11.0', 'deadlock-three-way.net11.0', 'threading-lock-deadlock.net11.0', 'hostile-names.net11.0', 'busy-lock.net11.0']) {
        test(`${id}: the wait-for graph draws every lock the command-line tool reports, and its loop is the deadlock the analysis finds`, async ({ page }) => {
            const dump = corpusDump(id);
            const [locks, report] = await Promise.all([cliJson<CliLocks>('locks', dump), cliJson<CliAnalysis>('analyze', dump), analyze(page, dump)]);
            const deadlocked = report.findings
                .filter((f) => f.ruleId === 'DM0003')
                .map((f) =>
                    f.subjects
                        .filter((s) => s.kind === 'thread')
                        .map((s) => Number(s.id))
                        .sort((a, b) => a - b)
                        .join(' '),
                );
            await page.getByRole('tab', { name: 'Threads' }).click();
            const panel = await answered(page, 'Threads', 'locks');
            const section = panel.locator('section[aria-labelledby="locks"]');
            expect(await waitArrows(section)).toEqual(locks.locks.items.map(lockArrow).sort());
            const loops = await section.locator('figure.graph[data-graph="cycle"]').evaluateAll((figures) =>
                figures.map((f) =>
                    (f.getAttribute('data-threads') ?? '')
                        .split(' ')
                        .map(Number)
                        .sort((a, b) => a - b)
                        .join(' '),
                ),
            );
            expect(loops.sort()).toEqual(deadlocked.sort());
            expect(id === 'busy-lock.net11.0' ? loops : deadlocked).toHaveLength(id === 'busy-lock.net11.0' ? 0 : 1);

            // Each box names the locks its thread holds that others wait for: the objects of the arrows into it.
            const held = new Map<number, Set<string>>();
            for (const lock of locks.locks.items) {
                const owner = lock.owner?.managedThreadId;
                if (owner !== undefined && lock.waiters.length > 0) {
                    held.set(owner, (held.get(owner) ?? new Set()).add(lock.lockObject.address));
                }
            }

            for (const [owner, addresses] of held) {
                // A thread in a deadlock that others wait for too is drawn in two graphs, each with the locks of its own arrows.
                // A lock reads by the first text its object holds, such as an account's name, once the object is read.
                const boxes = section.locator(`.graph .node[data-threads="${String(owner)}"]`);
                for (const address of addresses) {
                    // The box and the label name the lock from the same read of its object, so the label is read after the box:
                    // a box that names the lock by its text has a label that does too.
                    const label = section.locator(`.graph .edge-label[data-lock="${address}"]`).first();
                    const waited = id.startsWith('deadlock') ? await label.locator('.lock-name').textContent({ timeout: 15_000 }) : null;
                    const text = (await boxes.allTextContents()).join(' ');
                    // Elsewhere the name may come at any time, to the box and the label at once: read after the boxes, it is
                    // there if they show it.
                    const name = label.locator('.lock-name');
                    const named = waited ?? ((await name.count()) > 0 ? await name.textContent() : null);
                    const quoted = named === null ? null : /“.*”/.exec(named)?.[0];
                    expect(
                        text.includes(`holds ${address}`) || (quoted != null && text.includes(`holds ${quoted}`)) || /and \d+ more/.test(text),
                        `thread ${String(owner)} holds ${address}`,
                    ).toBe(true);
                }
            }

            if (id.startsWith('deadlock')) {
                // The accounts tell apart by their names, where their addresses differ in a few digits.
                await expect(section.locator('.graph .edge-label .lock-name').first()).toContainText(/^Name “\w+”$/);
            }

            // Each thread drawn opens its stack.
            const first = locks.locks.items[0]?.waiters[0]?.managedThreadId ?? 0;
            await expectGraphTextFits(section);
            await expectReadsWell(page, `${id} wait-for graph`);
            await expectKeyboardReachesEverything(page);
            await section
                .locator('.graph .node')
                .getByRole('link', { name: String(first), exact: false })
                .first()
                .click();
            await expect(page.locator('.thread-group.focused .here')).toHaveText(String(first));
        });
    }

    // Each box and arrow of the reference graph as the command-line tool's object, referrers and roots report them.
    for (const [id, type] of [
        ['event-handler-leak.net11.0', 'DumpMiner.Corpus.Scenarios.Pricing.PriceWidget'],
        ['dictionary-cache.net11.0', 'DumpMiner.Corpus.Scenarios.Sessions.SessionState'],
    ] as const) {
        test(`${id}: the reference graph draws what the object references, what references it and the chains from its roots, as the command-line tool reports them`, async ({
            page,
        }) => {
            const dump = corpusDump(id);
            const [objects] = await Promise.all([cliJson<CliObjects>('objects', dump, '--type', type, '--top', '1'), analyze(page, dump)]);
            const address = objects.objects?.items[0]?.address ?? '';
            const [object, referrers, roots] = await Promise.all([
                cliJson<CliReferences>('object', dump, address),
                cliJson<CliReferrers>('referrers', dump, address, '--top', '20'),
                cliJson<CliChains>('roots', dump, address),
            ]);
            const target = `object ${address}`;

            await page.keyboard.press('Control+k');
            await page.getByRole('searchbox', { name: 'Go to a view, evidence, a thread, a type or an address' }).fill(address);
            await page.getByRole('menuitem').first().click();
            const heap = await answered(page, 'Heap', 'object');
            await choose(heap, 'Graph');
            const graph = heap.locator('figure[data-graph="references"]');
            const arrows = (end: 'from' | 'to', key: string) =>
                graph
                    .locator(`g.edge[data-${end}="${key}"]`)
                    .evaluateAll((edges) =>
                        edges.map((e) => `${e.getAttribute('data-from') ?? ''} > ${e.getAttribute('data-to') ?? ''} ${e.getAttribute('data-label') ?? ''}`),
                    );

            // What it references: each object once, by the first field or element that holds it, 20 at first.
            const references = new Map<string, string>();
            for (const field of object.fields ?? []) {
                if (field.kind === 'reference' && field.address !== null && !references.has(field.address)) {
                    references.set(field.address, `.${field.name}`);
                }
            }

            for (const element of object.elements?.items ?? []) {
                for (const [address, label] of [
                    ...(element.kind === 'reference' ? [[element.address, `[${String(element.index)}]`] as const] : []),
                    ...(element.fields ?? []).filter((f) => f.kind === 'reference').map((f) => [f.address, `[${String(element.index)}].${f.name}`] as const),
                ]) {
                    if (address !== null && !references.has(address)) {
                        references.set(address, label);
                    }
                }
            }

            const shown = [...references].slice(0, 20).map(([to, label]) => `${target} > object ${to} ${label}`);
            const rest = references.size > 20 || object.elements?.truncated === true ? [`${target} > more references ${address} `] : [];
            await expect.poll(() => arrows('from', target)).toEqual([...shown, ...rest]);

            // What references it: its roots, then each referrer by how it holds the object, 20 at first.
            await heap.getByRole('button', { name: 'Show what references it' }).click();
            const list = referrers.referrers;
            const label = (r: CliReferrer) =>
                r.kind === 'dependent-handle'
                    ? 'dependent handle'
                    : `${r.index === null ? '' : `[${String(r.index)}]`}${r.field === null ? '' : `.${r.field}`}`;
            await expect
                .poll(() => arrows('to', target), { timeout: 120_000 })
                .toEqual([
                    ...(referrers.roots ?? []).map((r) => `root ${r.kind} ${r.name} > ${target} `),
                    ...(list?.items ?? []).map((r) => `object ${r.address} > ${target} ${label(r)}`),
                    ...(list !== null && list.items.length < list.total ? [`more referrers ${address} > ${target} `] : []),
                ]);

            // The chains from the roots that keep it alive, drawn and said in words.
            await heap.getByRole('button', { name: 'Find what keeps it alive' }).click();
            for (const path of (roots.roots?.items ?? []).slice(0, 3)) {
                await expect(heap.locator('.kept-alive')).toContainText(`${path.root.name}, `, { timeout: 120_000 });
            }

            for (const path of roots.roots?.items ?? []) {
                const first = path.steps[0]?.address ?? '';
                await expect(graph.locator(`g.edge[data-from="root ${path.root.kind} ${path.root.name}"][data-to="object ${first}"]`)).toHaveCount(1, {
                    timeout: 120_000,
                });
                for (let i = 1; i < path.steps.length; i++) {
                    if (path.omittedAfter !== i || path.length === path.steps.length) {
                        await expect(
                            graph.locator(`g.edge[data-from="object ${path.steps[i - 1]?.address ?? ''}"][data-to="object ${path.steps[i]?.address ?? ''}"]`),
                        ).toHaveCount(1);
                    }
                }
            }

            // The graph shows the chains from their start as far as the object, narrowing its boxes to fit, and says what
            // is out of view; when the object lies beyond the view from the start, it shows the object and a press shows the roots.
            const inView = (key: string) =>
                graph.locator('.graph-scroll').evaluate((view, k) => {
                    const box = view.querySelector(`[data-key="${CSS.escape(k)}"]`);
                    const [outer, inner] = [view.getBoundingClientRect(), box?.getBoundingClientRect()];
                    return inner !== undefined && inner.left >= outer.left - 1 && inner.right <= outer.right + 1;
                }, key);
            await expect.poll(() => inView(target)).toBe(true);
            const left = graph.getByRole('button', { name: /^← Show .+ to the left, where the chains start$/ });
            const firstRoot = roots.roots?.items[0]?.root;
            if (firstRoot !== undefined) {
                const root = `root ${firstRoot.kind} ${firstRoot.name}`;
                const fits = await graph.locator('.graph-scroll').evaluate((view, k) => {
                    const box = view.querySelector<HTMLElement>(`[data-key="${CSS.escape(k)}"]`);
                    return box !== null && box.offsetLeft + box.offsetWidth + 8 <= view.clientWidth;
                }, target);
                if (fits) {
                    await expect.poll(() => inView(root)).toBe(true);
                } else {
                    await left.click();
                    await expect.poll(() => inView(root)).toBe(true);
                    await expect(left).toBeHidden();
                }
            }

            await expectGraphTextFits(graph);
            await expectReadsWell(page, `${id} reference graph`);
            await expectKeyboardReachesEverything(page);

            // A referrer picked opens what references it in turn, one column further left.
            const referrer = list?.items[0];
            if (referrer !== undefined) {
                await graph.locator(`[data-key="object ${referrer.address}"]`).click();
                await heap.getByRole('button', { name: 'Show what references it' }).click();
                await expect.poll(() => arrows('to', `object ${referrer.address}`), { timeout: 60_000 }).not.toEqual([]);
            }
        });
    }

    test('idle.net11.0: a report without findings points at the views of the dump', async ({ page }) => {
        await analyze(page, corpusDump('idle.net11.0'));
        const leads = page.getByRole('region', { name: 'Look for yourself' });
        await expect(leads.getByRole('link')).toHaveText([
            "Every thread's stack",
            'The async calls in progress',
            'the work that waits for the thread pool',
            'the timers',
            'The objects on the heap',
            'Where the memory goes',
            'The loaded modules',
            'What grows over time',
        ]);
        await leads.getByRole('link', { name: 'The objects on the heap' }).click();
        await expect(selectedTab(page)).toHaveText('Heap');
        await expect(page.getByRole('tabpanel', { name: 'Heap' }).getByRole('heading', { level: 2 })).toBeFocused();
        await expectAccessible(page);
    });
});
