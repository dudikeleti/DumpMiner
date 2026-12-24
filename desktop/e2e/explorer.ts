import { expect, type Locator, type Page } from '@playwright/test';
import { choose, cliJson, expectReadsWell, SCHEMES } from './support';

export interface CliThreads {
    status: string;
    threads: number;
    groups: { title: string; stackSignature: string; threads: { managedThreadId: number }[] }[];
}

export interface CliLocks {
    status: string;
    locks: { items: { lockObject: { address: string; type: string }; owner: { managedThreadId: number } | null; waiters: { managedThreadId: number }[] }[] };
}

export interface CliTypes {
    status: string;
    types: { total: number; items: { type: string }[] } | null;
}

export interface CliObjects {
    status: string;
    objects: { total: number; items: { address: string }[] } | null;
}

export interface CliObject {
    status: string;
    target: { type: string } | null;
    fields: { name: string }[] | null;
    structs: { name: string; type: string | null }[] | null;
}

/** Structs of the base library that the page reads as one value, in one row that has the name of the field they are in. */
const ONE_VALUE: ReadonlySet<string | null> = new Set(['System.Decimal', 'System.DateTime', 'System.DateTimeOffset', 'System.TimeSpan', 'System.Guid']);

/** The names of the rows that the page shows for the fields of an object. */
function fieldRowsOf({ fields, structs }: CliObject): string[] {
    const values = (structs ?? []).filter(({ type }) => ONE_VALUE.has(type)).sort((a, b) => a.name.length - b.name.length);
    const rows: string[] = [];
    for (const { name } of fields ?? []) {
        const value = values.find((struct) => name.startsWith(`${struct.name}.`));
        if (value === undefined || rows.at(-1) !== value.name) {
            rows.push(value?.name ?? name);
        }
    }

    return rows;
}

export interface CliRoots {
    status: string;
    live: boolean | null;
    roots: { total: number; items: { root: { kind: string; name: string } }[] } | null;
}

export interface CliModules {
    modules: { name: string }[];
    nativeLibraries: { name: string }[];
}

/** The explorer's views of a dump as the command-line tool reports them: the page asks the same of the same engine. */
export interface CliExplorer {
    threads: CliThreads;
    locks: CliLocks;
    types: CliTypes;
    modules: CliModules;
    /** The objects of the type with the most bytes, the largest of them, and what keeps it alive; null when the heap has no type. */
    largest: { type: string; objects: CliObjects; address: string | null; object: CliObject | null; roots: CliRoots | null } | null;
}

/** The command-line tool's answers to what the explorer's views ask, with the page's limits. */
export async function exploreWithCli(dump: string): Promise<CliExplorer> {
    const [threads, locks, types, modules] = await Promise.all([
        cliJson<CliThreads>('threads', dump),
        cliJson<CliLocks>('locks', dump),
        cliJson<CliTypes>('types', dump, '--top', '100'),
        cliJson<CliModules>('modules', dump),
    ]);
    const type = types.types?.items[0]?.type;
    if (type === undefined) {
        return { threads, locks, types, modules, largest: null };
    }

    const objects = await cliJson<CliObjects>('objects', dump, '--type', type, '--top', '100');
    const address = objects.objects?.items[0]?.address ?? null;
    const [object, roots] =
        address === null ? [null, null] : await Promise.all([cliJson<CliObject>('object', dump, address), cliJson<CliRoots>('roots', dump, address)]);
    return { threads, locks, types, modules, largest: { type, objects, address, object, roots } };
}

/** A tab's panel once its view, named by its heading's ID, shows and every answer in it has come. */
export async function answered(page: Page, tab: string, view: string): Promise<Locator> {
    const panel = page.getByRole('tabpanel', { name: tab });
    await expect(panel.locator(`h2#${view}`)).toBeVisible();
    await expect(panel.locator('.answer-wait')).toHaveCount(0, { timeout: 150_000 });
    return panel;
}

/** The first cell of each row of a table, as its text. */
const rowHeads = (table: Locator): Promise<string[]> => table.locator('tbody > tr > th > :first-child').allTextContents();

export async function expectThreads(page: Page, cli: CliExplorer): Promise<void> {
    await page.getByRole('tab', { name: 'Threads' }).click();
    const panel = await answered(page, 'Threads', 'threads');
    const groups = panel.locator('.thread-group');
    await expect(groups).toHaveCount(cli.threads.groups.length);
    expect(await groups.evaluateAll((items) => items.map((item) => item.getAttribute('data-signature')))).toEqual(
        cli.threads.groups.map((g) => g.stackSignature),
    );
    const locks = panel.locator('section[aria-labelledby="locks"]');
    expect(await waitArrows(locks)).toEqual(cli.locks.locks.items.map(lockArrow).sort());
    if (cli.locks.locks.items.length > 0) {
        await choose(locks, 'Table');
        expect(await rowHeads(locks.locator('table'))).toEqual(cli.locks.locks.items.map((l) => l.lockObject.address));
        await choose(locks, 'Graph');
        await expect(locks.locator('figure.graph').first()).toBeVisible();
    }
}

/** A lock as the wait-for graph draws it: its address, the threads that wait for it, and its holder. */
export const lockArrow = (lock: CliLocks['locks']['items'][number]): string =>
    `${lock.lockObject.address} ${lock.waiters
        .map((w) => w.managedThreadId)
        .sort((a, b) => a - b)
        .join(',')} > ${lock.owner === null ? '' : String(lock.owner.managedThreadId)}`;

/** The locks of the wait-for graphs, each with every thread drawn waiting for it and the holder its arrows point at. */
export async function waitArrows(locks: Locator): Promise<string[]> {
    const labels = await locks.locator('figure.graph .edge-label').evaluateAll((elements) =>
        elements.map((e) => ({
            lock: e.getAttribute('data-lock') ?? '',
            waiters: e.getAttribute('data-waiters') ?? '',
            holder: e.getAttribute('data-holder') ?? '',
        })),
    );
    const byLock = new Map<string, { waiters: number[]; holders: Set<string> }>();
    for (const label of labels) {
        const entry = byLock.get(label.lock) ?? { waiters: [], holders: new Set<string>() };
        entry.waiters.push(...label.waiters.split(' ').map(Number));
        entry.holders.add(label.holder);
        byLock.set(label.lock, entry);
    }

    return [...byLock].map(([lock, { waiters, holders }]) => `${lock} ${waiters.sort((a, b) => a - b).join(',')} > ${[...holders].join('|')}`).sort();
}

export async function expectTypes(page: Page, cli: CliExplorer): Promise<void> {
    await page.getByRole('tab', { name: 'Heap' }).click();
    const panel = await answered(page, 'Heap', 'types');
    expect(await rowHeads(panel.locator('table.types'))).toEqual((cli.types.types?.items ?? []).map((t) => t.type));
}

/** From the types, the largest object of the type with the most bytes, and what keeps it alive. */
export async function expectLargestObject(page: Page, cli: CliExplorer): Promise<void> {
    const largest = cli.largest;
    if (largest === null) {
        return;
    }

    const panel = page.getByRole('tabpanel', { name: 'Heap' });
    await panel.locator('table.types tbody th').first().getByRole('link').click();
    await answered(page, 'Heap', 'objects');
    expect(await rowHeads(panel.locator('table.objects'))).toEqual((largest.objects.objects?.items ?? []).map((o) => o.address));
    if (largest.address === null || largest.object?.target == null) {
        return;
    }

    await panel.locator('table.objects').getByRole('link', { name: largest.address, exact: true }).click();
    await expect(panel.getByRole('heading', { level: 2 })).toBeFocused();
    await answered(page, 'Heap', 'object');
    await expect(panel.locator('dl.facts dd').first().getByRole('link').first()).toHaveText(largest.object.target.type);
    const fields = await panel
        .locator('section[aria-labelledby="fields"] > .table-wrap > table > tbody > tr > th')
        .evaluateAll((cells) => cells.map((cell) => cell.childNodes[0]?.textContent ?? ''));
    expect(fields).toEqual(fieldRowsOf(largest.object));

    const roots = largest.roots;
    if (roots === null) {
        return;
    }

    const find = panel.getByRole('button', { name: 'Find what keeps it alive' });
    if (await find.isVisible()) {
        await find.click();
    }

    await answered(page, 'Heap', 'object');
    await expect(panel.locator('li.root-path')).toHaveCount(roots.roots?.items.length ?? 0);
    if (roots.live === false) {
        await expect(panel).toContainText('Nothing keeps it alive');
    }
}

export async function expectModules(page: Page, cli: CliExplorer): Promise<void> {
    await page.getByRole('tab', { name: 'Modules' }).click();
    const panel = await answered(page, 'Modules', 'modules');
    expect(await rowHeads(panel.locator('table.modules'))).toEqual(cli.modules.modules.map((m) => m.name));
    // Linux's and macOS's native libraries are a list of their own; Windows' native DLLs are modules.
    expect(await rowHeads(panel.locator('table.native-libraries'))).toEqual(cli.modules.nativeLibraries.map((l) => l.name));
}

/**
 * Each view of the explorer shows what the command-line tool reports, and reads well at every width, checked with axe in
 * the color schemes given. A scheme changes colors only, the same for every dump, so one suffices across the corpus.
 */
export async function expectExplorer(page: Page, cli: CliExplorer, schemes: readonly (typeof SCHEMES)[number][] = SCHEMES): Promise<void> {
    await expectThreads(page, cli);
    // With every group of threads open, the longest the view gets.
    // Each click opens a group, so the closed ones are found again after it.
    const closed = page.locator('.thread-group details:not([open]) > summary');
    while ((await closed.count()) > 0) {
        await closed.first().click();
    }

    await expectReadsWell(page, 'threads', schemes);
    await expectTypes(page, cli);
    await expectReadsWell(page, 'types', schemes);
    await expectLargestObject(page, cli);
    await expectReadsWell(page, 'the largest object', schemes);
    await expectModules(page, cli);
    await expectReadsWell(page, 'modules', schemes);
}

/**
 * Every box, label, tile and bar segment of the graphs fits its text: its lines together fit inside it, none of them is
 * cut or runs past its edge, except the lines clamped on purpose.
 */
export async function expectGraphTextFits(scope: Locator): Promise<void> {
    const cut = await scope.locator('.node, .edge-label, .tile, .segment').evaluateAll((boxes) =>
        boxes.flatMap((box) => {
            const style = getComputedStyle(box);
            const edge = box.getBoundingClientRect();
            const room = box.clientHeight - parseFloat(style.paddingTop) - parseFloat(style.paddingBottom);
            const lines = [...box.children] as HTMLElement[];
            const used = lines.reduce((sum, line) => sum + line.getBoundingClientRect().height, 0);
            const short = lines.filter((line) => {
                const at = line.getBoundingClientRect();
                const outside = at.width > 0 && (at.right > edge.right + 0.5 || at.left < edge.left - 0.5);
                return (
                    outside || (!line.matches('.two-lines, .clamp') && (line.scrollHeight > line.clientHeight + 1 || line.scrollWidth > line.clientWidth + 1))
                );
            });
            return used > room + 0.5 || short.length > 0 ? [box.textContent] : [];
        }),
    );
    expect(cut).toEqual([]);
}
