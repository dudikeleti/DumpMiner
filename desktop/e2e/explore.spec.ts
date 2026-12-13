import { expect, type Page } from '@playwright/test';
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
import { analyze, choose, cliJson, corpus, corpusDump, expectAccessible, expectHost, expectKeyboardReachesEverything, expectReadsWell, test } from './support';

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

interface CliWhatIf {
    status: string;
    freed: { bytes: number; objects: number; types: { items: { type: string }[] } } | null;
}

const backKey = process.platform === 'darwin' ? 'Meta+BracketLeft' : 'Alt+ArrowLeft';
const forwardKey = process.platform === 'darwin' ? 'Meta+BracketRight' : 'Alt+ArrowRight';

/** The ID of the selected tab, as the page names its views. */
const selectedTab = (page: Page) => page.getByRole('tab', { selected: true });

test.beforeAll(expectHost);

test.describe('the explorer', () => {
    test.skip(!corpus, 'Set DUMPMINER_CORPUS to a generated corpus to run these tests.');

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
        const lock = locks.locks[0]?.lockObject.address ?? '';
        const [object, roots] = await Promise.all([cliJson<CliObject>('object', dump, lock), cliJson<CliRoots>('roots', dump, lock)]);
        await page.locator('section[aria-labelledby="locks"]').getByRole('link', { name: lock, exact: true }).click();
        const heap = page.getByRole('tabpanel', { name: 'Heap' });
        await expect(heap.getByRole('heading', { level: 2 })).toBeFocused();
        await answered(page, 'Heap', 'object');
        await expect(heap.locator('dl.facts dd').first()).toHaveText(object.target?.type ?? '');
        await heap.getByRole('button', { name: 'Find what keeps it alive' }).click();
        await answered(page, 'Heap', 'object');
        await expect(heap.locator('li.root-path')).toHaveCount(roots.roots?.items.length ?? 0);
        await expectAccessible(page);

        await page.keyboard.press(backKey);
        await expect(selectedTab(page)).toHaveText('Threads');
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
        await expect(heap.locator('dl.facts dd').first()).toHaveText(object.target?.type ?? '');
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
        expect(await heap.locator('table.freed tbody th').allTextContents()).toEqual((whatIf.freed?.types.items ?? []).map((t) => t.type));
        await expectReadsWell(page, 'what a fix would free');
        await page.setViewportSize({ width: 1280, height: 900 });

        // Back at the object, its roots are still shown; the crumbs go back to the types, filtered as they were.
        await page.keyboard.press(backKey);
        await expect(heap.locator('li.root-path')).toHaveCount(roots.roots?.items.length ?? 0);
        await heap.getByRole('navigation', { name: 'Where you are in the heap' }).getByRole('link', { name: 'All types' }).click();
        await expect(heap.getByLabel('Find types by name')).toHaveValue('PriceWidget');
    });

    test('deadlock.net11.0: Ctrl K opens a thread, an object at an address, and a module', async ({ page }) => {
        const dump = corpusDump('deadlock.net11.0');
        const [cli, locks] = await Promise.all([exploreWithCli(dump), cliJson<CliLocks>('locks', dump), analyze(page, dump)]);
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

        const lock = locks.locks[0]?.lockObject.address ?? '';
        await go(lock.toUpperCase().replace('0X', '0x'), `Open the object at ${lock}`);
        await expect(selectedTab(page)).toHaveText('Heap');
        await expect(page.getByRole('tabpanel', { name: 'Heap' }).getByRole('heading', { level: 2 })).toContainText(lock);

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
            expect(await waitArrows(section)).toEqual(locks.locks.map(lockArrow).sort());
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
            for (const lock of locks.locks) {
                const owner = lock.owner?.managedThreadId;
                if (owner !== undefined && lock.waiters.length > 0) {
                    held.set(owner, (held.get(owner) ?? new Set()).add(lock.lockObject.address));
                }
            }

            for (const [owner, addresses] of held) {
                // A thread in a deadlock that others wait for too is drawn in two graphs, each with the locks of its own arrows.
                const boxes = (await section.locator(`.graph .node[data-threads="${String(owner)}"]`).allTextContents()).join(' ');
                for (const address of addresses) {
                    expect(boxes.includes(`holds ${address}`) || /and \d+ more/.test(boxes), `thread ${String(owner)} holds ${address}`).toBe(true);
                }
            }

            // Each thread drawn opens its stack.
            const first = locks.locks[0]?.waiters[0]?.managedThreadId ?? 0;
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

            // Wider than the window, the graph shows the object with as much of the chains as fits, and says what is
            // out of view; a press shows the roots.
            const inView = (key: string) =>
                graph.locator('.graph-scroll').evaluate((view, k) => {
                    const box = view.querySelector(`[data-key="${CSS.escape(k)}"]`);
                    const [outer, inner] = [view.getBoundingClientRect(), box?.getBoundingClientRect()];
                    return inner !== undefined && inner.left >= outer.left - 1 && inner.right <= outer.right + 1;
                }, key);
            await expect.poll(() => inView(target)).toBe(true);
            const left = graph.getByRole('button', { name: /^← Show the \d+ columns? to the left, where the chains start$/ });
            const firstRoot = roots.roots?.items[0]?.root;
            if (firstRoot !== undefined && (await left.isVisible())) {
                await left.click();
                await expect.poll(() => inView(`root ${firstRoot.kind} ${firstRoot.name}`)).toBe(true);
                await expect(left).toBeHidden();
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
