import AxeBuilder from '@axe-core/playwright';
import { expect, test as base, type Page } from '@playwright/test';
import { execFile, spawnSync } from 'node:child_process';
import { copyFileSync, existsSync, readdirSync, statSync, truncateSync } from 'node:fs';
import { createServer, type Server } from 'node:http';
import type { AddressInfo } from 'node:net';
import { basename, dirname, join } from 'node:path';
import { crashAfterRule, hangTimeLimitSeconds } from '../playwright.config';

const corpus = process.env.DUMPMINER_CORPUS;
const host = process.env.DUMPMINER_HOST ?? '';
const everyDump = process.env.DUMPMINER_E2E_EVERY_DUMP === '1';

/** The corpus cases that have a full dump. */
const corpusCases = (): string[] =>
    corpus === undefined || !existsSync(corpus)
        ? []
        : readdirSync(corpus, { withFileTypes: true })
              .filter((entry) => entry.isDirectory() && existsSync(join(corpus, entry.name, 'dump.dmp')))
              .map((entry) => entry.name)
              .sort();

/** Every test fails if the page wrote an error to the console or threw. */
const test = base.extend<{ pageErrors: string[] }>({
    pageErrors: [
        async ({ page }, provide) => {
            const errors: string[] = [];
            page.on('console', (message) => {
                if (message.type() === 'error') {
                    errors.push(`${message.text()} (${message.location().url})`);
                }
            });
            page.on('pageerror', (error) => errors.push(error.message));
            await provide(errors);
            expect(errors, 'errors in the page').toEqual([]);
        },
        { auto: true },
    ],
});

interface CliReport {
    dump: { entryAssembly: string | null; capturedAt: string | null };
    status: string;
    verdict: { kind: string; text: string };
    rules: { ruleId: string; outcome: string }[];
    links: { from: string; to: string; relation: string }[];
}

async function expectAccessible(page: Page): Promise<void> {
    const { violations } = await new AxeBuilder({ page }).withTags(['wcag2a', 'wcag2aa', 'wcag21a', 'wcag21aa', 'wcag22aa']).analyze();
    expect(violations.map((v) => `${v.id}: ${v.nodes.map((n) => n.target.join(' ')).join(', ')}`)).toEqual([]);
}

/** The command-line tool's report on the same dump, which the page must show. */
function analyzeWithCli(dump: string, env: NodeJS.ProcessEnv = {}, options: string[] = []): CliReport {
    const run = spawnSync(host, ['analyze', dump, '--json', '--offline', ...options], {
        encoding: 'utf8',
        maxBuffer: 256 * 1024 * 1024,
        env: { ...process.env, ...env },
    });
    expect(run.status, run.stderr).toBeLessThanOrEqual(1);
    return JSON.parse(run.stdout) as CliReport;
}

/**
 * Copies a dump and cuts the copy shorter until the command-line tool reports it as not analysed: the file still opens,
 * but the runtime in it cannot. How much must go depends on where the runtime's own memory lies in the file, which on
 * Windows differs from one generated corpus to the next.
 */
function cutUntilNotAnalysed(source: string, dump: string): CliReport {
    const size = statSync(source).size;
    copyFileSync(source, dump);
    const seen: string[] = [];
    for (const share of [2, 4, 8, 16, 32, 64]) {
        truncateSync(dump, Math.floor(size / share));
        const report = analyzeWithCli(dump);
        if (report.verdict.kind === 'not-analyzed') {
            return report;
        }

        seen.push(`1/${String(share)}: ${report.verdict.kind}`);
    }

    throw new Error(`No cut of ${source} made a dump that the tool does not analyse: ${seen.join(', ')}.`);
}

/** The command-line tool's report on the same dump, without holding up the page while the tool runs. */
function analyzeWithCliAsync(dump: string): Promise<CliReport> {
    return new Promise((resolve, reject) => {
        execFile(host, ['analyze', dump, '--json', '--offline'], { encoding: 'utf8', maxBuffer: 256 * 1024 * 1024 }, (error, stdout, stderr) => {
            // Exit code 1 means the analysis found a problem; only a higher one is an error.
            if (error !== null && (typeof error.code !== 'number' || error.code > 1)) {
                reject(new Error(`${error.message}\n${stderr}`));
                return;
            }

            resolve(JSON.parse(stdout) as CliReport);
        });
    });
}

interface CliMemory {
    status: string;
    categories: { category: string; bytes: number | null }[];
}

interface CliRetained {
    status: string;
    owners: { items: { parent: string | null; root: { name: string | null } }[] } | null;
}

/** Another report of the command-line tool on the same dump, without holding up the page while the tool runs. */
function cliJson<T>(command: 'memory' | 'retained' | 'diff', ...dumps: string[]): Promise<T> {
    return new Promise((resolve, reject) => {
        execFile(host, [command, ...dumps, '--json', '--offline'], { encoding: 'utf8', maxBuffer: 256 * 1024 * 1024 }, (error, stdout, stderr) => {
            // A report the tool could only partly measure still comes as JSON; no JSON is an error.
            if (error !== null && stdout.trim() === '') {
                reject(new Error(`${error.message}\n${stderr}`));
                return;
            }

            resolve(JSON.parse(stdout) as T);
        });
    });
}

interface CliCatalog {
    rules: { id: string; whatToDo: string | null; whenItCanBeWrong: string | null }[];
}

/** The rule catalog of the command-line tool, which the page shows the rules' advice from. */
function catalogWithCli(): CliCatalog {
    const run = spawnSync(host, ['rules', '--json'], { encoding: 'utf8' });
    expect(run.status, run.stderr).toBe(0);
    return JSON.parse(run.stdout) as CliCatalog;
}

/** A section of a rule's documentation as the page shows it: the text of its paragraphs and items, run together. */
const helpText = (markdown: string | null): string => (markdown ?? '').replace(/`/g, '').replace(/^- /gm, '').replace(/\s+/g, '');

interface CliDiff {
    dumps: { dump: { capturedAt: string | null } }[];
    status: string;
    verdict: { kind: string; text: string };
    types: { items: { growing: boolean }[] };
    owners: { items: { growing: boolean }[] } | null;
}

/**
 * A model server on this machine that speaks OpenAI's chat API, as LM Studio or llama.cpp do: it lists one model,
 * test-model, records each chat request and answers it with `answer`, or never, while `hang` is set.
 */
async function startModelServer(
    answer: () => object,
): Promise<{ server: Server; url: string; requests: { messages: { content: string }[] }[]; hang: { on: boolean } }> {
    const requests: { messages: { content: string }[] }[] = [];
    const hang = { on: false };
    const server = createServer((request, response) => {
        if (request.method === 'GET' && request.url === '/v1/models') {
            response.writeHead(200, { 'content-type': 'application/json' });
            response.end(JSON.stringify({ object: 'list', data: [{ id: 'test-model', object: 'model', created: 1, owned_by: 'test' }] }));
            return;
        }

        let body = '';
        request.on('data', (chunk: Buffer) => (body += chunk.toString('utf8')));
        request.on('end', () => {
            requests.push(JSON.parse(body) as { messages: { content: string }[] });
            if (hang.on) {
                return;
            }

            response.writeHead(200, { 'content-type': 'application/json' });
            response.end(
                JSON.stringify({
                    id: 'chatcmpl-1',
                    object: 'chat.completion',
                    created: 1,
                    model: 'test-model',
                    choices: [{ index: 0, message: { role: 'assistant', content: JSON.stringify(answer()) }, finish_reason: 'stop' }],
                    usage: { prompt_tokens: 100, completion_tokens: 20, total_tokens: 120 },
                }),
            );
        });
    });
    await new Promise<void>((resolve) => server.listen(0, '127.0.0.1', resolve));
    return { server, url: `http://127.0.0.1:${String((server.address() as AddressInfo).port)}/v1`, requests, hang };
}

/**
 * Loads the page and waits for the open screen, which the page shows once the host it starts has answered. The first
 * start of a freshly built host can take longer than an assertion's usual 5 s: it did in 2 of 29 Windows CI runs, where
 * the whole first test otherwise takes under 2.5 s.
 */
async function openPage(page: Page): Promise<void> {
    await page.goto('/');
    await expect(page.getByRole('heading', { name: 'Open a memory dump', level: 1 })).toBeVisible({ timeout: 60_000 });
}

/** Opens a dump by its path and waits until its analysis ended. */
async function analyze(page: Page, dump: string): Promise<void> {
    await openPage(page);
    await page.getByLabel('Full path of a dump on this machine').fill(dump);
    await page.getByRole('button', { name: 'Open', exact: true }).click();

    await expect(page.getByRole('heading', { name: basename(dump), level: 1 })).toBeFocused();
    await expect(page.getByRole('status')).toContainText('Done', { timeout: 150_000 });
}

/** Checks that the page shows the report's verdict and each check with the report's outcome. */
async function expectReport(page: Page, expected: CliReport): Promise<void> {
    const verdict = page.getByRole('region', { name: 'Verdict' });
    // A verdict without a lead shows its first sentence as the headline and the rest below it.
    const sentence = (await verdict.locator('.sentence, .detail').allTextContents()).join(' ');
    expect(sentence.replace(/\s+/g, ' ')).toBe(expected.verdict.text.replace(/\s+/g, ' '));
    // A dump that was not analysed says why instead; any other report that is not complete says what it may miss.
    const banner = expected.status === 'complete' || expected.verdict.kind === 'not-analyzed' ? [] : [expected.status === 'partial' ? 'Partial' : 'Failed'];
    await expect(verdict.locator('.banner b')).toHaveText(banner);
    await expect(verdict).toHaveAttribute('data-kind', expected.verdict.kind);
    // Only a diagnosis gets a label above its sentence: every other verdict's sentence opens with its kind.
    await expect(verdict.locator('.kind')).toHaveCount(expected.verdict.kind === 'diagnosed' ? 1 : 0);
    // The summary names the app and says when the dump was written where the dump records them, as the tool's report does.
    const summary = (await page.locator('.summary').textContent()) ?? '';
    expect(summary.startsWith(expected.dump.entryAssembly === null ? '' : `app ${expected.dump.entryAssembly} · `)).toBe(true);
    expect(summary.includes(' written ') || summary.startsWith('written ')).toBe(expected.dump.capturedAt !== null);
    // Every built-in rule has a documentation page, so each finding in the chain says what to do, the first one openly.
    const stations = page.locator('.chain > .station');
    await expect(stations.locator('details.what-to-do')).toHaveCount(await stations.count());
    await expect(stations.locator('details.what-to-do[open]')).toHaveCount(Math.min(1, await stations.count()));
    await expect(page.locator('.checks li')).toHaveCount(expected.rules.length);
    const items = await page.locator('.checks li').all();
    const shown = await Promise.all(items.map(async (item) => `${(await item.getAttribute('data-rule')) ?? ''} ${(await item.getAttribute('class')) ?? ''}`));
    expect(shown.sort()).toEqual(expected.rules.map((rule) => `${rule.ruleId} ${rule.outcome}`).sort());
}

const WIDTHS = [1440, 720, 400];

/** Fails if the page, or an open dialog, is wider than the window and so scrolls sideways. */
async function expectNoOverflow(page: Page, state: string): Promise<void> {
    const wider = await page.evaluate(() =>
        [document.documentElement, ...document.querySelectorAll('[role="dialog"]')]
            .filter((element) => element.scrollWidth > element.clientWidth + 1)
            .map((element) => `${element.tagName.toLowerCase()}.${element.className}`),
    );
    expect(wider, `elements wider than the window: ${state}`).toEqual([]);
}

/**
 * Checks the report in both color schemes at every width, and each piece of evidence it cites in the drawer, which
 * must give focus back when it closes.
 */
async function expectEveryState(page: Page): Promise<void> {
    // With every rule's advice and limits open, which are the longest texts of the report.
    const folded = page.locator('details.help:not([open]) > summary');
    while ((await folded.count()) > 0) {
        await folded.first().click();
    }

    for (const colorScheme of ['light', 'dark'] as const) {
        // Without motion, so that no color is measured halfway through its transition to the other scheme.
        await page.emulateMedia({ colorScheme, reducedMotion: 'reduce' });
        await expectAccessible(page);
        for (const width of WIDTHS) {
            await page.setViewportSize({ width, height: 900 });
            await expectNoOverflow(page, `report, ${colorScheme}, ${String(width)} px`);
        }
    }

    const drawer = page.getByRole('dialog');
    for (const show of await page.getByRole('button', { name: /^Show the evidence/ }).all()) {
        await show.click();
        await expect(drawer).toBeVisible();
        await expectAccessible(page);
        await expectNoOverflow(page, `evidence ${(await show.textContent()) ?? ''}`);
        for (const more of await drawer.getByRole('region', { name: 'More evidence for this finding' }).getByRole('button').all()) {
            const name = (await more.textContent()) ?? '';
            await more.click();
            await expect(drawer).toHaveAccessibleName(name);
            await expectAccessible(page);
            await expectNoOverflow(page, `evidence ${name}`);
        }

        await page.keyboard.press('Escape');
        await expect(drawer).toBeHidden();
        await expect(show).toBeFocused();
    }
}

/** Opens the memory view and waits until both its measurements ended, each with a report. */
async function openMemory(page: Page): Promise<void> {
    await page.getByRole('tab', { name: 'Memory' }).click();
    await expect(page.getByRole('tabpanel', { name: 'Memory' }).getByRole('status')).toHaveText('Measured.', { timeout: 150_000 });
}

/** Checks that the memory view shows the command-line tool's composition and the owner that keeps the most alive. */
async function expectMemory(page: Page, memory: CliMemory, retained: CliRetained): Promise<void> {
    const parts = page.locator('section[aria-labelledby="composition"] > ul.parts > li.part');
    expect(await parts.evaluateAll((items) => items.map((item) => item.classList[1]))).toEqual(
        memory.categories
            .filter((category) => category.bytes !== null && category.bytes > 0)
            .sort((a, b) => (b.bytes ?? 0) - (a.bytes ?? 0))
            .map((category) => category.category),
    );

    const items = retained.owners?.items ?? [];
    await expect(page.locator('.owner')).toHaveCount(items.length);
    const top = items.find((owner) => owner.parent === null);
    if (top === undefined) {
        await expect(page.locator('.owner-root')).toHaveCount(0);
    } else if (top.root.name !== null) {
        await expect(page.locator('.owner-root')).toHaveAttribute('title', top.root.name);
    }
}

/** Opens every part that has parts of its own, then checks the memory view in both color schemes at every width. */
async function expectMemoryReadsWell(page: Page): Promise<void> {
    for (const summary of await page.locator('.parts summary').all()) {
        await summary.click();
    }

    for (const colorScheme of ['light', 'dark'] as const) {
        await page.emulateMedia({ colorScheme, reducedMotion: 'reduce' });
        await expectAccessible(page);
        for (const width of WIDTHS) {
            await page.setViewportSize({ width, height: 900 });
            await expectNoOverflow(page, `memory, ${colorScheme}, ${String(width)} px`);
        }
    }
}

/** Tab alone must reach every control on the page. */
async function expectKeyboardReachesEverything(page: Page): Promise<void> {
    const controls = await page
        .locator('button:not([disabled]), [role="button"], a[href], input, summary, [tabindex="0"]')
        .evaluateAll((elements) =>
            elements.filter((element) => element.checkVisibility()).map((element, i) => ((element as HTMLElement).dataset.control = String(i))),
        );
    const reached: string[] = [];
    await page.locator('body').focus();
    for (let i = 0; i < controls.length + 5; i++) {
        await page.keyboard.press('Tab');
        reached.push(await page.evaluate(() => (document.activeElement as HTMLElement | null)?.dataset.control ?? 'other'));
    }

    expect(new Set(reached.filter((control) => control !== 'other'))).toEqual(new Set(controls));
}

test.beforeAll(() => {
    expect(existsSync(host), 'Set DUMPMINER_HOST to the built dumpminer executable.').toBe(true);
});

test('the open screen is accessible and checks the path before it opens anything', async ({ page }) => {
    await openPage(page);

    await expectAccessible(page);
    await page.getByLabel('Full path of a dump on this machine').fill('dumps/app.dmp');
    await page.getByRole('button', { name: 'Open', exact: true }).click();

    await expect(page.getByText('Type the full path')).toBeVisible();
    await expect(page.getByRole('heading', { name: 'Open a memory dump', level: 1 })).toBeVisible();
});

/** The app's shell, as the key window sees it: a store that starts with `saved`, and a record of what was asked. */
async function openKeyWindow(page: Page, saved: string | null, environmentKey: boolean, storeError: string | null = null): Promise<void> {
    await page.addInitScript(
        ({ initial, environment, error }) => {
            let key = initial;
            const asked: string[] = [];
            Object.assign(window, {
                asked,
                __TAURI_INTERNALS__: {
                    metadata: { currentWindow: { label: 'key' }, currentWebview: { windowLabel: 'key', label: 'key' } },
                    invoke: (command: string, args: { key?: string }) => {
                        asked.push(command === 'openai_key_save' ? `${command} ${args.key ?? ''}` : command);
                        switch (command) {
                            case 'openai_key_state':
                                return Promise.resolve({
                                    store: 'the test store',
                                    savedEnding: key?.slice(-4) ?? null,
                                    environmentKey: environment,
                                    error,
                                });
                            case 'openai_key_save':
                                if (/\s/.test((args.key ?? '').trim())) {
                                    // As the shell refuses it (src-tauri/src/keys.rs).
                                    return Promise.reject(new Error('An API key has no spaces or line breaks: copy only the key.'));
                                }
                                key = (args.key ?? '').trim();
                                return Promise.resolve(null);
                            case 'openai_key_remove':
                                key = null;
                                return Promise.resolve(null);
                            case 'plugin:window|close':
                                return Promise.resolve(null);
                            default:
                                return Promise.reject(new Error(`The key window may not ask for ${command}.`));
                        }
                    },
                },
            });
        },
        { initial: saved, environment: environmentKey, error: storeError },
    );
    await page.goto('/key.html');
}

const asked = (page: Page): Promise<string[]> => page.evaluate(() => (window as unknown as { asked: string[] }).asked);

test('the key window says whether a key is saved, refuses what is not one, and closes once it saved one', async ({ page }) => {
    await openKeyWindow(page, null, false);
    await expect(page.getByRole('status')).toHaveText('No key is saved yet.');
    await expect(page.getByText('DumpMiner keeps it in the test store')).toBeVisible();
    await expect(page.getByRole('button', { name: 'Save' })).toBeDisabled();
    await expect(page.getByRole('button', { name: 'Remove the saved key' })).toHaveCount(0);
    await expectAccessible(page);

    const field = page.getByLabel('Key', { exact: true });
    await expect(field).toHaveAttribute('type', 'password');
    await field.fill('sk-test 0123');
    await page.getByRole('button', { name: 'Save' }).click();
    await expect(page.getByText('An API key has no spaces or line breaks: copy only the key.')).toBeVisible();
    await expect(field).toHaveAttribute('aria-invalid', 'true');
    // What was typed is wrong, not the store: the environment is no way out.
    await expect(page.getByText('set OPENAI_API_KEY in DumpMiner’s environment instead')).toHaveCount(0);
    await expectAccessible(page);

    await field.fill('  sk-test-0123456789abcd\n');
    await field.press('Enter');
    await expect.poll(() => asked(page)).toContain('plugin:window|close');
    expect(await asked(page)).toEqual(['openai_key_state', 'openai_key_save sk-test 0123', 'openai_key_save   sk-test-0123456789abcd', 'plugin:window|close']);
});

test('the key window says which key the app uses, and the saved key can be removed', async ({ page }) => {
    await openKeyWindow(page, 'sk-test-0123456789abcd', true);
    await expect(page.getByRole('status')).toHaveText(
        'A key ending in abcd is saved, and DumpMiner uses it. OPENAI_API_KEY is set in DumpMiner’s environment too, but the saved key comes first.',
    );
    await expect(page.getByLabel('New key', { exact: true })).toBeVisible();
    await expectAccessible(page);

    await page.getByRole('button', { name: 'Remove the saved key' }).click();
    await expect(page.getByRole('status')).toHaveText(
        'No key is saved here. OPENAI_API_KEY is set in DumpMiner’s environment, and DumpMiner uses that key until you save one here.',
    );
    await expect(page.getByRole('button', { name: 'Remove the saved key' })).toHaveCount(0);

    await page.keyboard.press('Escape');
    await expect.poll(() => asked(page)).toEqual(['openai_key_state', 'openai_key_remove', 'openai_key_state', 'plugin:window|close']);
});

test('the key window says when the store is out of reach, and what to do then', async ({ page }) => {
    const locked = 'DumpMiner could not read the key saved in the test store, which may be locked: unlock it, then try again. (locked)';
    await openKeyWindow(page, null, false, locked);
    await expect(page.getByRole('status')).toHaveText(locked);
    await expect(
        page.getByText('If the store stays out of reach, set OPENAI_API_KEY in DumpMiner’s environment instead: the AI settings say how.'),
    ).toBeVisible();
    await expectAccessible(page);
});

test('a dump that does not exist shows the host error, and the user can go back', async ({ page }) => {
    const missing = process.platform === 'win32' ? 'C:\\no-such-folder\\app.dmp' : '/no-such-folder/app.dmp';
    await openPage(page);

    await page.getByLabel('Full path of a dump on this machine').fill(missing);
    await page.getByRole('button', { name: 'Open', exact: true }).click();

    await expect(page.getByRole('alert')).toContainText('Dump not found');
    await expectAccessible(page);
    await page.getByRole('button', { name: 'Open another dump' }).click();
    await expect(page.getByRole('heading', { name: 'Open a memory dump', level: 1 })).toBeVisible();
});

test.describe('on the corpus', () => {
    test.skip(!corpus, 'Set DUMPMINER_CORPUS to a generated corpus to run these tests.');

    test('when the host ends during an analysis, the page says so, and starting again opens dumps again', async ({ page }) => {
        const dump = join(corpus ?? '', 'deadlock.net11.0', 'dump.dmp');
        await openPage(page);
        const path = page.getByLabel('Full path of a dump on this machine');
        await path.fill(dump);
        await page.getByRole('button', { name: 'Open', exact: true }).click();
        await expect(page.getByRole('heading', { name: basename(dump), level: 1 })).toBeFocused();

        // As a crash would: the relay kills the host the page started.
        expect(await page.evaluate(async () => (await fetch('/__dumpminer/kill', { method: 'POST' })).status)).toBe(204);
        await expect(page.getByRole('heading', { name: 'DumpMiner stopped working', level: 1 })).toBeFocused();
        await expect(page.getByRole('alert')).toContainText('The DumpMiner host ended');
        await expectAccessible(page);

        await page.getByRole('button', { name: 'Start again' }).click();
        await path.fill(dump);
        await page.getByRole('button', { name: 'Open', exact: true }).click();
        await expect(page.getByRole('heading', { name: basename(dump), level: 1 })).toBeFocused();
        await expect(page.getByRole('status')).toContainText('Done', { timeout: 150_000 });
        await expectReport(page, analyzeWithCli(dump));
    });

    for (const id of ['deadlock.net11.0', 'event-handler-leak.net11.0']) {
        test(`${id}: the page shows every check and the command-line tool's verdict`, async ({ page }) => {
            const dump = join(corpus ?? '', id, 'dump.dmp');
            const expected = analyzeWithCli(dump);
            expect(expected.status).toBe('complete');

            await analyze(page, dump);
            await expectReport(page, expected);
            await expectAccessible(page);

            await page.getByRole('button', { name: 'Open another dump' }).click();
            await expect(page.getByRole('heading', { name: 'Open a memory dump', level: 1 })).toBeVisible();
        });
    }

    test('sync-over-async.net11.0: the report reads from cause to effect, and each claim opens its evidence', async ({ page }) => {
        const dump = join(corpus ?? '', 'sync-over-async.net11.0', 'dump.dmp');
        const expected = analyzeWithCli(dump);
        await analyze(page, dump);
        await expectReport(page, expected);

        // Whether the thread pool still had work queued when the dump was written, and so whether the report links the
        // starvation it caused, depends on the machine that generated the corpus.
        const linked = expected.links.length > 0;
        const chain = page.getByRole('region', { name: linked ? 'How it happens' : 'The finding' });
        if (linked) {
            await expect(chain.locator('.station')).toHaveCount(2);
            await expect(chain.locator('.station').nth(1)).toContainText('which causes');
        }

        const claim = page.getByRole('region', { name: 'Verdict' }).getByRole('button').first();
        await claim.focus();
        await page.keyboard.press('Enter');
        const drawer = page.getByRole('dialog');
        await expect(drawer).toBeVisible();
        await expect(drawer).toHaveAccessibleName(/threads stopped in/);
        await expectAccessible(page);
        await page.keyboard.press('Escape');
        await expect(drawer).toBeHidden();
        await expect(claim).toBeFocused();

        // The cause's advice is the rule's, from its documentation page; its limits open from the keyboard.
        const rule = catalogWithCli().rules.find((r) => r.id === 'DM0006');
        const cause = chain.locator('.station').first();
        expect(helpText(await cause.locator('details.what-to-do').textContent())).toBe(`Whattodo${helpText(rule?.whatToDo ?? null)}`);
        const limits = cause.locator('details.help', { hasText: 'When this can be wrong' });
        await limits.locator('summary').focus();
        await page.keyboard.press('Enter');
        await expect(limits).toHaveAttribute('open', '');
        expect(helpText(await limits.textContent())).toBe(`Whenthiscanbewrong${helpText(rule?.whenItCanBeWrong ?? null)}`);
        await expectAccessible(page);

        await expectKeyboardReachesEverything(page);

        const show = chain
            .locator('.station')
            .last()
            .getByRole('button', { name: /^Show the evidence/ });
        await show.click();
        await expect(drawer).toBeVisible();
        await drawer.getByRole('button', { name: 'Close' }).click();
        await expect(drawer).toBeHidden();
        await expect(show).toBeFocused();
    });

    test('deadlock.net11.0: the expert view adds rule IDs, addresses and SOS, and stays on after a restart', async ({ page }) => {
        const dump = join(corpus ?? '', 'deadlock.net11.0', 'dump.dmp');
        const expected = analyzeWithCli(dump);
        await analyze(page, dump);
        const toggle = page.getByRole('button', { name: 'Expert view' });
        await expect(toggle).toHaveAttribute('aria-pressed', 'false');
        await expect(page.locator('.checks li .mono')).toHaveCount(0);
        await toggle.hover();
        await expect(page.getByRole('tooltip')).toContainText("each check's rule ID, object addresses, OS thread IDs");

        await toggle.click();
        await expect(toggle).toHaveAttribute('aria-pressed', 'true');
        await expect(page.locator('.checks li .mono')).toHaveCount(expected.rules.length);
        const ids = (await page.locator('.checks li .mono').allTextContents()).map((id) => id.trim());
        expect(ids.sort()).toEqual(expected.rules.map((rule) => rule.ruleId).sort());
        await page
            .getByRole('button', { name: /^Show the evidence/ })
            .first()
            .click();
        const drawer = page.getByRole('dialog');
        await expect(drawer).toContainText('The same in SOS');
        await expectAccessible(page);
        await page.keyboard.press('Escape');
        await expectKeyboardReachesEverything(page);

        await page.reload();
        await expect(page.getByRole('heading', { name: 'Open a memory dump', level: 1 })).toBeVisible();
        await expect(page.getByRole('button', { name: 'Expert view' })).toHaveAttribute('aria-pressed', 'true');
    });

    test('deadlock.net11.0: Ctrl K goes to a view or a piece of evidence, and focus comes back', async ({ page }) => {
        await analyze(page, join(corpus ?? '', 'deadlock.net11.0', 'dump.dmp'));
        const palette = page.getByRole('dialog', { name: 'Go to' });
        const search = palette.getByRole('searchbox', { name: 'Go to a view, a finding or evidence' });

        await page.keyboard.press('Control+k');
        await expect(search).toBeFocused();
        await expectAccessible(page);
        await search.fill('memory');
        await page.keyboard.press('Enter');
        await expect(palette).toBeHidden();
        await expect(page.getByRole('tab', { name: 'Memory' })).toHaveAttribute('aria-selected', 'true');

        await page.getByRole('button', { name: /^Go to/ }).click();
        await search.fill('locks in the cycle');
        await expect(palette.getByRole('menuitem')).toHaveCount(1);
        await page.keyboard.press('Enter');
        const drawer = page.getByRole('dialog', { name: /^Locks in the cycle/ });
        await expect(drawer).toBeVisible();
        await expect(page.getByRole('tab', { name: 'Report' })).toHaveAttribute('aria-selected', 'true');
        await page.keyboard.press('Escape');
        await expect(drawer).toBeHidden();
        await expect(page.getByRole('heading', { name: 'dump.dmp', level: 1 })).toBeFocused();

        await page.keyboard.press('Control+k');
        await search.fill('nothing like this');
        await expect(palette).toContainText('Nothing here matches.');
        // As in any search field, Escape clears the text first; the next one closes.
        await page.keyboard.press('Escape');
        await expect(search).toHaveValue('');
        await page.keyboard.press('Escape');
        await expect(palette).toBeHidden();
    });

    test('deadlock.net11.0: an AI note explains the verdict, after a preview of exactly what will be sent', async ({ page }) => {
        const dump = join(corpus ?? '', 'deadlock.net11.0', 'dump.dmp');
        const report = JSON.parse(spawnSync(host, ['analyze', dump, '--json', '--offline'], { encoding: 'utf8', maxBuffer: 256 * 1024 * 1024 }).stdout) as {
            verdict: { findingIds: string[] };
            findings: { id: string; evidenceIds: string[] }[];
        };
        const lead = report.findings.find((f) => f.id === report.verdict.findingIds[0]);
        expect(lead).toBeDefined();
        const model = await startModelServer(() => ({
            statements: [
                { kind: 'fact', citations: [lead?.id], text: 'Two threads wait for each other, so neither can go on. <b>bold</b>' },
                { kind: 'inference', citations: ['F99'], text: 'A third thread is part of it.' },
                { kind: 'suggestion', citations: [lead?.evidenceIds[0]], text: 'Take the locks in one order everywhere.' },
            ],
        }));
        try {
            await analyze(page, dump);
            await expect(page.getByRole('button', { name: 'Explain this verdict' })).toHaveCount(0);

            await page.getByRole('button', { name: 'AI notes: off' }).click();
            const settings = page.getByRole('dialog', { name: 'AI notes' });
            await expect(settings).toContainText('press Explain this finding or Explain this verdict in a report');
            await expect(settings).toContainText('reads the report, not the dump, so it finds nothing the checks did not');
            await settings.getByText('Explain with a language model').click();
            await settings.getByRole('button', { name: 'Advanced' }).click();
            await settings.getByText('Another server on this machine').click();
            await settings.getByLabel('Server address').fill(model.url);
            // The page asks the server for its models and chooses the only one.
            await expect(settings.getByRole('status')).toHaveText(`The server at ${model.url} answers.`);
            await expect(settings.getByRole('button', { name: /^test-model/ })).toBeVisible();
            await expectAccessible(page);
            await settings.getByRole('button', { name: 'Done' }).click();
            await expect(page.getByRole('button', { name: 'AI notes: on' })).toBeFocused();

            await page.getByRole('button', { name: 'Explain this verdict' }).click();
            const preview = page.getByRole('dialog', { name: 'Before anything is sent' });
            await expect(preview).toContainText(`To test-model, a server on this machine (${new URL(model.url).host}).`);
            await expect(preview).toContainText('Nothing leaves this machine.');
            await preview.getByLabel('Your question (optional)').fill('Why is it stuck?');
            await expect(preview.locator('pre.sent').last()).toContainText('Why is it stuck?');
            await expect(preview.getByRole('button', { name: 'Send' })).toBeEnabled();
            await expect(preview).not.toContainText(dirname(dump));
            await expectAccessible(page);
            const shown = await preview.locator('pre.sent').allTextContents();
            expect(model.requests).toHaveLength(0);

            await preview.getByRole('button', { name: 'Send' }).click();
            const note = page.getByRole('note', { name: 'AI note on “Why is it stuck?”' });
            await expect(note).toContainText('What the evidence shows');
            expect(model.requests.map((r) => r.messages.map((m) => m.content))).toEqual([shown]);
            await expect(note).toContainText('Two threads wait for each other, so neither can go on. <b>bold</b>');
            await expect(note.locator('b', { hasText: 'bold' })).toHaveCount(0);
            await expect(note.getByRole('listitem').filter({ hasText: 'A third thread is part of it.' })).toContainText('Rejected:');
            await expectAccessible(page);

            const cite = note.getByRole('button', { name: /^Cites/ }).last();
            await cite.hover();
            await expect(page.locator('.claim.cited').first()).toBeVisible();
            await cite.click();
            const drawer = page.getByRole('dialog');
            await expect(drawer).toBeVisible();
            await page.keyboard.press('Escape');
            await expect(drawer).toBeHidden();
            await expect(cite).toBeFocused();

            await note.getByRole('button', { name: 'What was sent' }).click();
            const sent = page.getByRole('dialog', { name: 'What was sent' });
            expect(await sent.locator('pre.sent').allTextContents()).toEqual(shown);
            await page.keyboard.press('Escape');

            // Waiting for a slow model can be stopped; the host cancels the request.
            model.hang.on = true;
            await page.getByRole('button', { name: 'Explain this verdict' }).click();
            await preview.getByRole('button', { name: 'Send' }).click();
            const waiting = page.getByRole('note', { name: 'AI note on the verdict' });
            await expect(waiting).toContainText('Asking test-model…');
            await expect(page.getByRole('note', { name: 'AI note on “Why is it stuck?”' })).toHaveCount(0);
            await waiting.getByRole('button', { name: 'Stop' }).click();
            await expect(waiting).toContainText('Stopped.');
            await waiting.getByRole('button', { name: 'Dismiss' }).click();
            await expect(page.getByRole('note')).toHaveCount(0);
        } finally {
            model.server.closeAllConnections();
            model.server.close();
        }
    });

    test('the AI settings say what each place lacks: Ollama that does not run, an OpenAI key that is not set', async ({ page }) => {
        await openPage(page);
        await page.getByRole('button', { name: 'AI notes: off' }).click();
        const settings = page.getByRole('dialog', { name: 'AI notes' });
        await settings.getByText('Explain with a language model').click();

        // The host's Ollama is at a port nothing listens on (playwright.config.ts).
        await expect(settings.getByRole('status')).toContainText('Ollama does not answer at http://127.0.0.1:9/.');
        await expect(settings.getByRole('status')).toContainText('Install Ollama from ollama.com and start it, then check again.');
        await expect(settings.getByRole('button', { name: 'Check again' })).toBeVisible();
        await expectAccessible(page);

        // The host's OPENAI_API_KEY is empty (playwright.config.ts), and the key window is the app's: a page in a browser
        // can only say how to set the variable.
        await settings.getByText('OpenAI', { exact: true }).click();
        await expect(settings.getByRole('status')).toContainText("OPENAI_API_KEY is not set in DumpMiner's environment.");
        await expect(settings.getByRole('status')).toContainText('Then set OPENAI_API_KEY to it.');
        await expect(settings.locator('code').first()).toContainText('OPENAI_API_KEY');
        await expectAccessible(page);
    });

    test('deadlock.net11.0: before anything goes to OpenAI, the preview says it leaves this machine', async ({ page }) => {
        // A model chosen earlier, from the list a key gave then.
        await page.addInitScript(() => {
            localStorage.setItem('dumpminer.ai', JSON.stringify({ on: true, place: 'openai', model: 'gpt-test', endpoint: '' }));
        });
        await analyze(page, join(corpus ?? '', 'deadlock.net11.0', 'dump.dmp'));

        // Not sent: there is no key, and a preview needs none.
        await page.getByRole('button', { name: 'Explain this finding' }).first().click();
        const preview = page.getByRole('dialog', { name: 'Before anything is sent' });
        await expect(preview).toContainText('To gpt-test, api.openai.com, a service on the internet.');
        await expect(preview).toContainText('The text below leaves this machine.');
        await expect(preview).toContainText('This text leaves this machine.');
        await expectAccessible(page);
        await preview.getByRole('button', { name: 'Cancel' }).click();
        await expect(preview).toBeHidden();
        await expect(page.getByRole('note')).toHaveCount(0);
    });

    test('busy-lock.net11.0: a lead the checks could not prove does not look like a cause', async ({ page }) => {
        const dump = join(corpus ?? '', 'busy-lock.net11.0', 'dump.dmp');
        const expected = analyzeWithCli(dump);
        expect(expected.verdict.kind).toBe('inconclusive');
        await analyze(page, dump);
        await expectReport(page, expected);

        const station = page.getByRole('region', { name: 'The finding' }).locator('.station');
        await expect(station).toHaveClass(/\blead\b/);
        await expect(station).toContainText('Best lead, not proven');
        await expect(station).not.toContainText('Root cause');
        await expectAccessible(page);
    });

    test('dictionary-cache.net11.0: the memory view shows where the memory goes and what keeps it, as the command-line tool does', async ({ page }) => {
        const dump = join(corpus ?? '', 'dictionary-cache.net11.0', 'dump.dmp');
        const [memory, retained] = await Promise.all([cliJson<CliMemory>('memory', dump), cliJson<CliRetained>('retained', dump), analyze(page, dump)]);
        expect(memory.status).toBe('complete');
        expect(retained.status).toBe('complete');

        await openMemory(page);
        await expectMemory(page, memory, retained);
        await expect(page.locator('.owner-root')).toHaveText('The static field SessionCache.Sessions');
        await expectMemoryReadsWell(page);
        await expectKeyboardReachesEverything(page);

        // The report is still there, and going back to the memory view does not measure again.
        await page.getByRole('tab', { name: 'Report' }).click();
        await expect(page.getByRole('region', { name: 'Verdict' })).toBeVisible();
        await page.getByRole('tab', { name: 'Memory' }).click();
        await expect(page.getByRole('tabpanel', { name: 'Memory' }).getByRole('status')).toHaveText('Measured.');
    });

    test('event-subscriber-growth.net11.0: comparing dumps of one process shows what grew, as the command-line tool does', async ({ page }) => {
        const series = join(corpus ?? '', 'event-subscriber-growth.net11.0');
        const [first, second, third] = ['step1.dmp', 'step2.dmp', 'step3.dmp'].map((file) => join(series, file));
        test.skip(
            first === undefined || second === undefined || third === undefined || !existsSync(first),
            'The corpus has no event-subscriber-growth series.',
        );
        if (first === undefined || second === undefined || third === undefined) {
            return;
        }

        const [cli] = await Promise.all([cliJson<CliDiff>('diff', first, second, third), analyze(page, first)]);
        expect(cli.status).toBe('complete');
        await page.getByRole('tab', { name: 'Compare' }).click();
        const panel = page.getByRole('tabpanel', { name: 'Compare' });
        const path = panel.getByLabel('Full path of another dump of this process');
        const names = panel.locator('.dump-item .dump-name .mono');

        // Added out of order: dumps that record when they were written (Windows minidumps) take that order, the others
        // the order the user gives them.
        for (const dump of [third, second]) {
            await path.fill(dump);
            await panel.getByRole('button', { name: 'Add', exact: true }).click();
            await expect(names.filter({ hasText: basename(dump) })).toHaveCount(1);
            await expect(panel.getByRole('button', { name: 'Add', exact: true })).toBeEnabled();
        }

        // Minidumps record whole seconds, so steps written in the same second keep the order they were added in.
        const outOfOrder = panel.locator('.banner', { hasText: 'Out of order' });
        const [, step2At, step3At] = cli.dumps.map((dump) => dump.dump.capturedAt);
        if (step2At != null && step3At != null) {
            await expect(panel).toContainText('DumpMiner lists them oldest first, by the time each dump records.');
        } else {
            await expect(panel).toContainText('only Windows dumps record when they were written');
        }

        if (step2At != null && step3At != null && Date.parse(step2At) < Date.parse(step3At)) {
            await expect(names).toHaveText(['step1.dmp', 'step2.dmp', 'step3.dmp']);
            await panel.getByRole('button', { name: 'Move step3.dmp earlier' }).click();
            await expect(outOfOrder).toContainText('step2.dmp was written before step3.dmp, so it goes first.');
        } else {
            await expect(names).toHaveText(['step1.dmp', 'step3.dmp', 'step2.dmp']);
            await expect(outOfOrder).toHaveCount(0);
        }

        await panel.getByRole('button', { name: 'Move step2.dmp earlier' }).click();

        await expect(names).toHaveText(['step1.dmp', 'step2.dmp', 'step3.dmp']);
        await expect(outOfOrder).toHaveCount(0);
        await expect(panel.locator('.banner', { hasText: 'Different apps' })).toHaveCount(0);

        await path.fill(second);
        await panel.getByRole('button', { name: 'Add', exact: true }).click();
        await expect(panel.getByRole('alert')).toContainText('This dump is in the list already.');
        await expect(names).toHaveCount(3);

        await panel.getByRole('button', { name: 'Compare 3 dumps' }).click();
        await expect(panel.getByRole('status')).toHaveText('Compared.', { timeout: 150_000 });
        await expect(panel.locator('.diff-verdict')).toHaveText(cli.verdict.text);
        await expect(panel.getByRole('region', { name: 'Types that grew' }).locator('tbody tr')).toHaveCount(cli.types.items.filter((t) => t.growing).length);
        await expect(panel.getByRole('region', { name: 'Owners that grew' }).locator('tbody tr')).toHaveCount(
            (cli.owners?.items ?? []).filter((o) => o.growing).length,
        );
        await expect(panel.getByRole('region', { name: 'Types that grew' })).toContainText('TileWidget');

        for (const summary of await panel.locator('details.others > summary').all()) {
            await summary.click();
        }

        for (const colorScheme of ['light', 'dark'] as const) {
            await page.emulateMedia({ colorScheme, reducedMotion: 'reduce' });
            await expectAccessible(page);
            for (const width of WIDTHS) {
                await page.setViewportSize({ width, height: 900 });
                await expectNoOverflow(page, `compare, ${colorScheme}, ${String(width)} px`);
            }
        }

        await expectKeyboardReachesEverything(page);

        // A changed list no longer matches the result, which stays until the dumps are compared again.
        await panel.getByRole('button', { name: 'Remove step3.dmp' }).click();
        await expect(names).toHaveText(['step1.dmp', 'step2.dmp']);
        await expect(panel.getByRole('status')).toHaveText('The list changed since the comparison: compare again to update the result.');
        await expect(panel.locator('.diff-verdict')).toHaveText(cli.verdict.text);
    });

    test('deadlock.net11.0 cut short: the page says the dump was not analysed and why, as the command-line tool does', async ({ page }, testInfo) => {
        const dump = testInfo.outputPath('cut-short.dmp');
        const expected = cutUntilNotAnalysed(join(corpus ?? '', 'deadlock.net11.0', 'dump.dmp'), dump);

        await analyze(page, dump);
        await expectReport(page, expected);
        await expectEveryState(page);
        await expectKeyboardReachesEverything(page);
    });

    test.describe('every dump', () => {
        test.skip(!everyDump, 'Set DUMPMINER_E2E_EVERY_DUMP=1 to run these tests.');

        for (const id of corpusCases()) {
            test(`${id}: the page shows the command-line tool's report and memory, and every state of them reads well`, async ({ page }) => {
                const dump = join(corpus ?? '', id, 'dump.dmp');
                const [expected, memory, retained] = await Promise.all([
                    analyzeWithCliAsync(dump),
                    cliJson<CliMemory>('memory', dump),
                    cliJson<CliRetained>('retained', dump),
                    analyze(page, dump),
                ]);
                await expectReport(page, expected);
                await expectEveryState(page);

                await openMemory(page);
                await expectMemory(page, memory, retained);
                await expectMemoryReadsWell(page);
            });
        }
    });

    test.describe('with an engine that crashes', () => {
        test.use({ baseURL: 'http://127.0.0.1:4174' });

        test('the page shows the partial report, as the command-line tool does', async ({ page }) => {
            const dump = join(corpus ?? '', 'deadlock.net11.0', 'dump.dmp');
            const expected = analyzeWithCli(dump, { DUMPMINER_ENGINE_CRASH_ON: crashAfterRule });
            expect(expected.status).toBe('partial');
            expect(expected.rules.filter((rule) => rule.outcome === 'failed').length).toBeGreaterThan(0);

            await analyze(page, dump);
            await expect(page.getByText('Partial', { exact: true })).toBeVisible();
            await expectReport(page, expected);
            await expectAccessible(page);
        });
    });

    test.describe('with an engine that hangs', () => {
        test.use({ baseURL: 'http://127.0.0.1:4175' });

        test('the page shows the partial report within the time limit and the grace period to stop', async ({ page }) => {
            const dump = join(corpus ?? '', 'deadlock.net11.0', 'dump.dmp');
            const expected = analyzeWithCli(dump, { DUMPMINER_ENGINE_HANG_ON: crashAfterRule }, ['--time-limit', String(hangTimeLimitSeconds)]);
            expect(expected.status).toBe('partial');

            const started = Date.now();
            await analyze(page, dump);
            // The time limit, then up to 10 seconds for the engine to stop before the host ends it, and some slack for
            // opening the dump and a busy machine.
            expect(Date.now() - started).toBeLessThan((hangTimeLimitSeconds + 10 + 15) * 1000);
            await expect(page.getByText('Partial', { exact: true })).toBeVisible();
            await expectReport(page, expected);
            await expectAccessible(page);
        });
    });
});
