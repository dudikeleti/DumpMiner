import { expect, type Page } from '@playwright/test';
import {
    answered,
    expectExplorer,
    type CliLocks,
    type CliObject,
    type CliObjects,
    type CliRoots,
    type CliTypes,
    exploreWithCli,
    expectModules,
    expectThreads,
} from './explorer';
import { analyze, cliJson, corpus, corpusDump, expectAccessible, expectHost, expectKeyboardReachesEverything, expectReadsWell, test } from './support';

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

    test('idle.net11.0: a report without findings points at the views of the dump', async ({ page }) => {
        await analyze(page, corpusDump('idle.net11.0'));
        const leads = page.getByRole('region', { name: 'Look for yourself' });
        await expect(leads.getByRole('link')).toHaveText(["Every thread's stack", 'The objects on the heap', 'Where the memory goes', 'The loaded modules']);
        await leads.getByRole('link', { name: 'The objects on the heap' }).click();
        await expect(selectedTab(page)).toHaveText('Heap');
        await expect(page.getByRole('tabpanel', { name: 'Heap' }).getByRole('heading', { level: 2 })).toBeFocused();
        await expectAccessible(page);
    });
});
