import { expect, type Page } from '@playwright/test';
import { execFile, spawnSync } from 'node:child_process';
import { copyFileSync, existsSync, mkdirSync, readdirSync, readFileSync, statSync, truncateSync, writeFileSync } from 'node:fs';
import { createServer, type Server } from 'node:http';
import type { AddressInfo } from 'node:net';
import { basename, dirname, join, sep } from 'node:path';
import { crashAfterRule, hangTimeLimitSeconds, hostArgs } from '../playwright.config';
import { LONGEST_TIME_LIMIT_SECONDS } from '../src/app/analysis-options';
import type { AnalysisReport } from '../src/host/protocol';
import { causalChain } from '../src/report/chain';
import { plural } from '../src/report/format';
import { expectExplorer, expectGraphTextFits, exploreWithCli } from './explorer';
import {
    analysisEnded,
    analyze,
    choose,
    cliJson,
    corpus,
    corpusCases,
    corpusDump,
    emulateScheme,
    everyDump,
    expectAccessible,
    expectHost,
    expectKeyboardReachesEverything,
    expectNoOverflow,
    expectReadsWell,
    FOLLOW_SYSTEM,
    host,
    openPage,
    test,
    WIDTHS,
} from './support';

interface CliReport {
    dump: { entryAssembly: string | null; capturedAt: string | null; programFiles: { notFound: { loadedFromMemory: boolean | null }[] } | null };
    status: string;
    verdict: { kind: string; text: string };
    rules: { ruleId: string; outcome: string; reasonCode?: string | null; message: string | null; exactMessage?: string | null; findingIds: string[] }[];
    findings: {
        id: string;
        ruleId: string;
        role: string;
        message: { text: string; arguments: { text: string; evidenceId: string | null }[] };
        doubt?: string | null;
    }[];
    links: { from: string; to: string; relation: string }[];
    evidence: Record<string, { kind: string; title: string; unit?: string; value?: number; exactTitle?: string | null }>;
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

/** How many of the report's checks did not run, as the status line counts them. */
function notRun(report: CliReport): number {
    return report.rules.filter((rule) => rule.outcome === 'cancelled' || (rule.outcome === 'failed' && (rule.reasonCode ?? null) !== null)).length;
}

/** The parameters of each analysis the page asked its host for, from the lines it sent through the relay. */
function analyses(page: Page): { timeLimitSeconds?: number; rules?: string[] }[] {
    const sent: { timeLimitSeconds?: number; rules?: string[] }[] = [];
    page.on('request', (request) => {
        if (!request.url().endsWith('/__dumpminer/send')) {
            return;
        }

        const line = JSON.parse(request.postData() ?? '{}') as { method?: string; params?: { timeLimitSeconds?: number; rules?: string[] } };
        if (line.method === 'analyze') {
            sent.push(line.params ?? {});
        }
    });
    return sent;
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
    totals: { committedBytes: number | null };
    categories: { category: string; bytes: number | null }[];
}

interface CliRetained {
    status: string;
    heap: { liveBytes: number; sharedBytes: number } | null;
    owners: {
        items: { signature: string; parent: string | null; retainedBytes: number; shallowBytes: number; root: { kind: string; name: string | null } }[];
    } | null;
}

/** The parts of the memory in the order the page's bar draws them. */
const PARTS = ['managed-heap', 'runtime', 'stacks', 'images', 'native-unclaimed', 'mapped-files'];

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
    dumps: { dump: { capturedAt: string | null }; compared: boolean; reasonCode: string | null; note: string | null }[];
    status: string;
    verdict: { kind: string; text: string };
    types: { items: { type: string; growing: boolean; bytes: (number | null)[]; counts: (number | null)[] }[] };
    owners: { items: { signature: string; parent: string | null; growing: boolean; bytes: (number | null)[]; counts: (number | null)[] }[] } | null;
}

interface ModelRequest {
    messages: { content: string }[];
    response_format?: { json_schema?: { name?: string } };
}

/**
 * A model server on this machine that speaks OpenAI's chat API, as LM Studio or llama.cpp do: it lists one model,
 * test-model, records each chat request and answers it with `answer`, or never, while `hang` is set.
 */
async function startModelServer(
    answer: (request: ModelRequest) => object,
): Promise<{ server: Server; url: string; requests: ModelRequest[]; hang: { on: boolean } }> {
    const requests: ModelRequest[] = [];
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
            const parsed = JSON.parse(body) as ModelRequest;
            requests.push(parsed);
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
                    choices: [{ index: 0, message: { role: 'assistant', content: JSON.stringify(answer(parsed)) }, finish_reason: 'stop' }],
                    usage: { prompt_tokens: 100, completion_tokens: 20, total_tokens: 120 },
                }),
            );
        });
    });
    await new Promise<void>((resolve) => server.listen(0, '127.0.0.1', resolve));
    return { server, url: `http://127.0.0.1:${String((server.address() as AddressInfo).port)}/v1`, requests, hang };
}

/** Checks that the page shows the report's verdict and each check with the report's outcome. */
async function expectReport(page: Page, expected: CliReport): Promise<void> {
    const verdict = page.getByRole('region', { name: 'Verdict' });
    // A verdict shows the sentence with its lead, or its first one, as the headline and the rest below it.
    const sentence = (await verdict.locator('.sentence, .detail').allTextContents()).join(' ');
    expect(sentence.replace(/\s+/g, ' ')).toBe(expected.verdict.text.replace(/\s+/g, ' '));
    // A dump that was not analysed says why instead; any other report that is not complete says what it may miss.
    const banner = expected.status === 'complete' || expected.verdict.kind === 'not-analyzed' ? [] : [expected.status === 'partial' ? 'Partial' : 'Failed'];
    // Every file is on this computer, so all that can be missing is what the process loaded from memory, which a heap dump
    // that Windows writes leaves out.
    if (expected.dump.programFiles?.notFound.some((file) => file.loadedFromMemory === true) === true) {
        banner.push('Assemblies missing from the dump');
    }

    await expect(verdict.locator('.banner b')).toHaveText(banner);
    await expect(verdict).toHaveAttribute('data-kind', expected.verdict.kind);
    // Only a diagnosis gets a label above its sentence: every other verdict's sentence opens with its kind.
    await expect(verdict.locator('.kind')).toHaveCount(expected.verdict.kind === 'diagnosed' ? 1 : 0);
    // The summary names the app and says when the dump was written where the dump records them, as the tool's report does.
    const summary = (await page.locator('.summary').textContent()) ?? '';
    expect(summary.startsWith(expected.dump.entryAssembly === null ? '' : `app ${expected.dump.entryAssembly} · `)).toBe(true);
    expect(summary.includes(' written ') || summary.startsWith('written ')).toBe(expected.dump.capturedAt !== null);
    // Every built-in rule has a documentation page, so each finding in the chain says what to do, the first one openly
    // unless it is a fact worth knowing, which is no problem to act on.
    const stations = page.locator('.chain > .station');
    await expect(stations.locator('details.what-to-do')).toHaveCount(await stations.count());
    const first = causalChain(expected as unknown as AnalysisReport).stations[0]?.finding;
    await expect(stations.locator('details.what-to-do[open]')).toHaveCount(first === undefined || first.role === 'info' ? 0 : 1);
    await expect(page.locator('.checks li')).toHaveCount(expected.rules.length);
    const items = await page.locator('.checks li').all();
    const shown = await Promise.all(items.map(async (item) => `${(await item.getAttribute('data-rule')) ?? ''} ${(await item.getAttribute('class')) ?? ''}`));
    // A check that found only facts worth knowing shows them as a fact, not as a problem found.
    const state = (rule: CliReport['rules'][number]) => {
        const found = expected.findings.filter((f) => rule.findingIds.includes(f.id));
        return rule.outcome === 'found' && found.length > 0 && found.every((f) => f.role === 'info') ? 'fact' : rule.outcome;
    };
    expect(shown.sort()).toEqual(expected.rules.map((rule) => `${rule.ruleId} ${state(rule)}`).sort());
}

/**
 * Checks the report in both color schemes at every width, and each piece of evidence it cites in the drawer, with the
 * rest of the finding's evidence opened in place, which must give focus back when it closes.
 */
async function expectEveryState(page: Page): Promise<void> {
    // With every rule's advice and limits open, which are the longest texts of the report, and the key to the checks' words.
    const folded = page.locator('details:is(.help, .check-words):not([open]) > summary');
    while ((await folded.count()) > 0) {
        await folded.first().click();
    }

    await expectReadsWell(page, 'report');

    const drawer = page.getByRole('dialog');
    for (const show of await page.getByRole('button', { name: /^Show the evidence/ }).all()) {
        await show.click();
        await expect(drawer).toBeVisible();
        await expectAccessible(page);
        await expectNoOverflow(page, `evidence ${(await show.textContent()) ?? ''}`);
        const name = (await show.textContent()) ?? '';
        for (const more of await drawer.getByRole('region', { name: "The rest of this finding's evidence" }).locator('details > summary').all()) {
            await more.click();
        }

        await expectAccessible(page);
        for (const width of WIDTHS) {
            await page.setViewportSize({ width, height: 900 });
            await expectNoOverflow(page, `evidence ${name} with the rest of its finding open, ${String(width)} px`);
        }

        await page.keyboard.press('Escape');
        await expect(drawer).toBeHidden();
        await expect(show).toBeFocused();
    }
}

/**
 * Opens the memory view and waits until both its measurements ended, each with a report: "Measured." when both reports are
 * complete, "Partly measured." when either left a part out.
 */
async function openMemory(page: Page, status = 'Measured.'): Promise<void> {
    await page.getByRole('tab', { name: 'Memory' }).click();
    await expect(page.getByRole('tabpanel', { name: 'Memory' }).getByRole('status')).toHaveText(status, { timeout: 150_000 });
}

/**
 * Checks that the memory view draws and lists the command-line tool's composition and owners: the bar's parts with
 * their bytes, the treemap's tiles with theirs (read well in the given schemes), and the owner that keeps the most alive.
 */
async function expectMemory(page: Page, memory: CliMemory, retained: CliRetained, schemes: readonly ('light' | 'dark')[] = ['light']): Promise<void> {
    const measured = memory.categories.filter((c): c is { category: string; bytes: number } => c.bytes !== null && c.bytes > 0);
    const sum = measured.reduce((total, c) => total + c.bytes, 0);
    const committed = memory.totals.committedBytes ?? sum;
    // Largest first, as the list under the bar; parts of the same size in the order of their colors.
    const known = measured
        .filter((c) => PARTS.includes(c.category))
        .sort((a, b) => b.bytes - a.bytes || PARTS.indexOf(a.category) - PARTS.indexOf(b.category))
        .map((c) => `${c.category} ${String(c.bytes)}`);
    const others = measured.filter((c) => !PARTS.includes(c.category)).reduce((total, c) => total + c.bytes, 0);
    const blocks = page.locator('[data-graph="composition"] .segment');
    expect(
        await blocks.evaluateAll((items) => items.map((item) => `${item.getAttribute('data-category') ?? ''} ${item.getAttribute('data-bytes') ?? ''}`)),
    ).toEqual(
        sum === 0 ? [] : [...known, ...(others > 0 ? [`other ${String(others)}`] : []), ...(committed > sum ? [`unmeasured ${String(committed - sum)}`] : [])],
    );
    await expectGraphTextFits(page.locator('[data-graph="composition"]'));
    if (sum > 0) {
        await expectBarToScale(page, committed);
    }

    const items = retained.owners?.items ?? [];
    const switcher = page.getByRole('radiogroup', { name: 'Show what keeps the objects alive as' });
    if (retained.heap !== null && items.length > 0) {
        // At the top, the owners no listed owner holds, and what owners not listed keep alive: what only several roots
        // together keep alive, and the rest. No byte is in two of them.
        const listed = new Set(items.map((o) => o.signature));
        const top = items.filter((o) => o.parent === null || !listed.has(o.parent));
        const shared = retained.heap.sharedBytes - top.filter((o) => o.root.kind === 'multiple').reduce((total, o) => total + o.retainedBytes, 0);
        const rest = retained.heap.liveBytes - shared - top.reduce((total, o) => total + o.retainedBytes, 0);
        const tiles = page.locator('[data-graph="owners"] .tile');
        const drawn = await tiles.evaluateAll((all) =>
            all.map((tile) => ({
                key: tile.getAttribute('data-key') ?? '',
                parent: tile.getAttribute('data-parent') ?? '',
                bytes: Number(tile.getAttribute('data-bytes')),
            })),
        );
        expect(
            drawn
                .filter((t) => t.parent === '')
                .map((t) => `${t.key} ${String(t.bytes)}`)
                .sort(),
        ).toEqual(
            [
                ...top.map((o) => `${o.signature} ${String(o.retainedBytes)}`),
                ...(shared > 0 ? [`shared ${String(shared)}`] : []),
                ...(rest > 0 ? [`rest ${String(rest)}`] : []),
            ].sort(),
        );
        expect(drawn.filter((t) => t.parent === '').reduce((total, t) => total + t.bytes, 0)).toBe(retained.heap.liveBytes);
        // Each owner drawn inside another is inside the owner that holds it, with the bytes it keeps alive, beside the
        // holder's own objects and what owners not listed keep alive through it: together they fill the holder.
        const bySignature = new Map(items.map((o) => [o.signature, o]));
        for (const tile of drawn.filter((t) => t.parent !== '')) {
            const holder = bySignature.get(tile.parent);
            const beside = drawn.filter((t) => t.parent === tile.parent && !t.key.includes('/')).reduce((total, t) => total + t.bytes, 0);
            const own = Math.max(0, Math.min(holder?.shallowBytes ?? 0, (holder?.retainedBytes ?? 0) - beside));
            if (tile.key === `${tile.parent}/own`) {
                expect(tile.bytes).toBe(own);
            } else if (tile.key === `${tile.parent}/unlisted`) {
                expect(tile.bytes).toBe((holder?.retainedBytes ?? 0) - beside - own);
            } else {
                expect(bySignature.get(tile.key)?.parent).toBe(tile.parent);
                expect(bySignature.get(tile.key)?.retainedBytes).toBe(tile.bytes);
            }
        }

        for (const holder of new Set(drawn.map((t) => t.parent).filter((parent) => parent !== ''))) {
            expect(
                drawn.filter((t) => t.parent === holder).reduce((total, t) => total + t.bytes, 0),
                `the tiles inside ${holder}`,
            ).toBe(drawn.find((t) => t.key === holder)?.bytes);
        }

        await expectTreemapToScale(page, retained.heap.liveBytes);
        await expectTreemapNamesItsParts(page);
        for (const colorScheme of schemes) {
            await emulateScheme(page, colorScheme);
            await expectTreemapFills(page, colorScheme);
        }

        await expectGraphTextFits(page.locator('[data-graph="owners"]'));
        await expectReadsWell(page, 'memory graphs', schemes);
        await choose(switcher, 'List');
    } else {
        await expect(switcher).toHaveCount(0);
    }

    const parts = page.locator('section[aria-labelledby="composition"] > ul.parts > li.part');
    expect(await parts.evaluateAll((items) => items.map((item) => item.classList[1]))).toEqual(
        memory.categories
            .filter((category) => category.bytes !== null && category.bytes > 0)
            .sort((a, b) => (b.bytes ?? 0) - (a.bytes ?? 0))
            .map((category) => category.category),
    );

    await expect(page.locator('.owner')).toHaveCount(items.length);
    const top = items.find((owner) => owner.parent === null);
    if (top === undefined) {
        await expect(page.locator('.owner-root')).toHaveCount(0);
    } else if (top.root.name !== null) {
        await expect(page.locator('.owner-root')).toHaveAttribute('title', top.root.name);
    }
}

/** The whole percents a part takes of the whole, in exact arithmetic, as the page prints them: rounded down, and never to nothing. */
function wholePercents(part: number, whole: number): string {
    const percents = (BigInt(part) * 100n) / BigInt(whole);
    return percents === 0n && part > 0 ? '<1%' : `${String(percents)}%`;
}

/** The first share a title gives, such as 19% in "312.5 KiB, 19% of the live heap". */
const shareIn = (title: string): string => /<?\d+%/.exec(title)?.[0] ?? '';

/** Each part of the memory's bar takes as many of its pixels as its share of the committed memory, to the pixel, and prints that share. */
async function expectBarToScale(page: Page, committed: number): Promise<void> {
    const parts = await page.locator('[data-graph="composition"] .segment').evaluateAll((items) =>
        items.map((item) => ({
            name: item.getAttribute('data-category') ?? '',
            bytes: Number(item.getAttribute('data-bytes')),
            width: item.getBoundingClientRect().width,
            title: item.getAttribute('title') ?? '',
            label: item.textContent,
        })),
    );
    const drawn = parts.reduce((total, part) => total + part.width, 0);
    for (const part of parts) {
        expect(Math.abs(part.width - (drawn * part.bytes) / committed), `the width of ${part.name}`).toBeLessThan(1);
        expect([shareIn(part.title), part.label], `the share of ${part.name}`).toEqual(Array(2).fill(wholePercents(part.bytes, committed)));
    }
}

/**
 * Each tile at the top of the treemap covers as much of the drawing as its share of the live heap, to a pixel along its
 * edges, and says that share. A tile leaves a pixel free on each side, so one under 3 px across or down has no size to measure.
 */
async function expectTreemapToScale(page: Page, live: number): Promise<void> {
    const treemap = page.locator('[data-graph="owners"] .treemap');
    const whole = await treemap.evaluate((e) => e.getBoundingClientRect().width * e.getBoundingClientRect().height);
    const tiles = await treemap.locator('.tile').evaluateAll((items) =>
        items.map((item) => ({
            key: item.getAttribute('data-key') ?? '',
            top: item.getAttribute('data-parent') === '',
            bytes: Number(item.getAttribute('data-bytes')),
            width: item.getBoundingClientRect().width,
            height: item.getBoundingClientRect().height,
            title: item.getAttribute('title') ?? '',
        })),
    );
    for (const tile of tiles) {
        expect(shareIn(tile.title), `the share of ${tile.key}`).toBe(wholePercents(tile.bytes, live));
        if (tile.top && Math.min(tile.width, tile.height) >= 3) {
            const area = (tile.width + 2) * (tile.height + 2);
            expect(Math.abs(area - (whole * tile.bytes) / live), `the area of ${tile.key}`).toBeLessThan(tile.width + tile.height + 4);
        }
    }
}

/**
 * Every part of the treemap a reader can see is named, in its box or in the line under the drawing, which names the
 * largest and counts the others, but never leaves out the dashed tiles at the top: a box that names nothing reads as
 * empty. Only a box under 3 px across or down, no more than its border, goes without.
 */
async function expectTreemapNamesItsParts(page: Page): Promise<void> {
    const line = page.locator('[data-graph="owners"] .treemap-unnamed');
    const named = new Set(await line.locator('[data-key]').evaluateAll((all) => all.map((e) => e.getAttribute('data-key'))));
    const more = (await line.count()) === 0 ? 0 : Number(await line.getAttribute('data-more'));
    const nameless = await page.locator('[data-graph="owners"] .tile').evaluateAll((tiles) =>
        tiles.flatMap((tile) => {
            const box = tile.getBoundingClientRect();
            return Math.min(box.width, box.height) >= 3 && tile.querySelector('.tile-label') === null
                ? [{ key: tile.getAttribute('data-key') ?? '', top: tile.getAttribute('data-parent') === '' }]
                : [];
        }),
    );
    const counted = nameless.filter((tile) => !named.has(tile.key));
    expect(counted.filter((tile) => tile.top && !/^[0-9a-f]{16}$/.test(tile.key))).toEqual([]);
    expect(counted.length).toBeLessThanOrEqual(more);
}

/**
 * The owners at the top of the treemap read as fills on the page, not as empty frames: each color at least 10 from the
 * page's in OKLab (in hundredths), some five times the least difference an eye tells; and each owner inside another at
 * least 4 from its holder's.
 */
async function expectTreemapFills(page: Page, scheme: string): Promise<void> {
    const distances = await page.locator('[data-graph="owners"]').evaluate((figure) => {
        const canvas = document.createElement('canvas');
        canvas.width = canvas.height = 1;
        const context = canvas.getContext('2d', { willReadFrequently: true });
        // The color a computed style names, as sRGB channels from 0 to 1, whatever syntax the browser serializes it in.
        const rgb = (color: string): number[] => {
            context?.clearRect(0, 0, 1, 1);
            if (context !== null) {
                context.fillStyle = color;
                context.fillRect(0, 0, 1, 1);
            }

            return [...(context?.getImageData(0, 0, 1, 1).data.slice(0, 3) ?? [])].map((v) => v / 255);
        };
        const oklab = (color: string): number[] => {
            const [r = 0, g = 0, b = 0] = rgb(color).map((c) => (c <= 0.04045 ? c / 12.92 : ((c + 0.055) / 1.055) ** 2.4));
            const l = Math.cbrt(0.4122214708 * r + 0.5363325363 * g + 0.0514459929 * b);
            const m = Math.cbrt(0.2119034982 * r + 0.6806995451 * g + 0.1073969566 * b);
            const s = Math.cbrt(0.0883024619 * r + 0.2817188376 * g + 0.6299787005 * b);
            return [
                0.2104542553 * l + 0.793617785 * m - 0.0040720468 * s,
                1.9779984951 * l - 2.428592205 * m + 0.4505937099 * s,
                0.0259040371 * l + 0.7827717662 * m - 0.808675766 * s,
            ];
        };
        const distance = (a: string, b: string): number => {
            const [x, y] = [oklab(a), oklab(b)];
            return Math.hypot(...x.map((v, i) => v - (y[i] ?? 0))) * 100;
        };
        const page = getComputedStyle(document.documentElement).backgroundColor;
        const fill = (key: string | null) => getComputedStyle(figure.querySelector(`.tile[data-key="${key ?? ''}"]`) ?? figure).backgroundColor;
        return [...figure.querySelectorAll<HTMLElement>('.tile[class*="depth-"]')].map((tile) => {
            const parent = tile.getAttribute('data-parent') ?? '';
            const own = getComputedStyle(tile).backgroundColor;
            return { key: tile.getAttribute('data-key'), top: parent === '', distance: distance(own, parent === '' ? page : fill(parent)) };
        });
    });
    expect(
        distances.filter((d) => d.distance < (d.top ? 10 : 4)),
        `fills too close to what they sit on, ${scheme}`,
    ).toEqual([]);
}

/** Opens every part that has parts of its own, then checks the memory view in both color schemes at every width. */
async function expectMemoryReadsWell(page: Page): Promise<void> {
    for (const summary of await page.locator('.parts summary').all()) {
        await summary.click();
    }

    await expectReadsWell(page, 'memory');
}

// Before each test, not once per file: a beforeAll hook would keep the file's tests in one shard when CI splits them.
test.beforeEach(expectHost);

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

test('a piece of a name longer than a line of a narrow window breaks in text, and stays whole in a table, which scrolls', async ({ page }) => {
    await openPage(page);
    // As Breakable writes such a name (breakable.test.tsx), in the list of what keeps an object alive and in a table.
    await page.locator('main').evaluate((main) => {
        for (const path of ['ol.root-paths li.root-path ol.path-steps li', 'div.table-wrap table tbody tr td']) {
            const cell = path.split(' ').reduce<Element>((parent, step) => {
                const [tag = '', className = ''] = step.split('.');
                const element = parent.appendChild(document.createElement(tag));
                element.className = className;
                return element;
            }, main);
            const name = cell.appendChild(document.createElement('span'));
            name.className = 'nowrap long';
            name.textContent = `${'N'.repeat(60)}>[]`;
        }
    });
    for (const width of WIDTHS) {
        await page.setViewportSize({ width, height: 900 });
        await expectNoOverflow(page, `a long piece of a name, ${String(width)} px`);
    }
});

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

/** The theme the page shows, as `<html data-theme>` names it, and the color scheme that theme sets. */
const shownTheme = (page: Page): Promise<[string | undefined, string]> =>
    page.evaluate(() => [document.documentElement.dataset.theme, getComputedStyle(document.documentElement).colorScheme]);

test('the theme follows the system until one is chosen in Settings, which marks it, and the next start keeps it', async ({ page }) => {
    await openPage(page);
    await emulateScheme(page, 'dark');
    expect(await shownTheme(page)).toEqual(['graphite', 'dark']);
    await emulateScheme(page, 'light');
    expect(await shownTheme(page)).toEqual(['folio', 'light']);

    await page.getByRole('button', { name: 'Settings' }).click();
    const settings = page.getByRole('dialog', { name: 'Settings' });
    const themes = settings.getByRole('radiogroup', { name: 'Theme' });
    await expect(themes.getByRole('radio')).toHaveCount(5);
    for (const [name, checked] of [
        [FOLLOW_SYSTEM, true],
        ['Folio', false],
        ['Graphite', false],
        ['Darkroom', false],
        ['Petrol', false],
    ] as const) {
        await expect(themes.getByRole('radio', { name, exact: true })).toBeChecked({ checked });
    }

    await expect(themes.getByRole('radio', { name: FOLLOW_SYSTEM })).toHaveAccessibleDescription(/^Folio while .+ is light, Graphite while it is dark\.$/);
    await expectReadsWell(page, 'settings');

    await themes.getByText('Darkroom', { exact: true }).click();
    await expect(themes.getByRole('radio', { name: 'Darkroom' })).toBeChecked();
    await expect(page.locator('html')).toHaveAttribute('data-theme', 'darkroom');
    expect((await shownTheme(page))[1]).toBe('dark');
    await expectAccessible(page);
    // A theme chosen stays when the system changes.
    await emulateScheme(page, 'dark');
    await emulateScheme(page, 'light');
    expect(await shownTheme(page)).toEqual(['darkroom', 'dark']);

    await openPage(page);
    expect(await shownTheme(page)).toEqual(['darkroom', 'dark']);
    await page.getByRole('button', { name: 'Settings' }).click();
    await expect(themes.getByRole('radio', { name: 'Darkroom' })).toBeChecked();
    await themes.getByText(FOLLOW_SYSTEM, { exact: true }).click();
    expect(await shownTheme(page)).toEqual(['folio', 'light']);
    await emulateScheme(page, 'dark');
    expect(await shownTheme(page)).toEqual(['graphite', 'dark']);
});

test("each window shows the theme kept before its first paint, without the page's scripts", async ({ page }) => {
    // Every script but the one in the page itself does nothing, so the window shows only what that one set.
    await page.route('**/assets/*.js', (route) => route.fulfill({ contentType: 'text/javascript', body: '' }));
    for (const path of ['/', '/key.html']) {
        await page.emulateMedia({ colorScheme: 'dark' });
        await page.goto(path);
        expect(await shownTheme(page), `${path}, following a dark system`).toEqual(['graphite', 'dark']);
        await page.emulateMedia({ colorScheme: 'light' });
        await page.goto(path);
        expect(await shownTheme(page), `${path}, following a light system`).toEqual(['folio', 'light']);

        await page.evaluate(() => localStorage.setItem('dumpminer.theme', 'petrol'));
        await page.goto(path);
        expect(await shownTheme(page), `${path}, with Petrol chosen`).toEqual(['petrol', 'dark']);
        await expect(page.locator('#root')).toBeEmpty();
        await page.evaluate(() => localStorage.removeItem('dumpminer.theme'));
    }
});

test('a theme chosen in the main window reaches the key window at once', async ({ page }) => {
    const key = await page.context().newPage();
    await openKeyWindow(key, null, false);
    await expect(key.getByRole('status')).toHaveText('No key is saved yet.');
    await openPage(page);
    expect((await shownTheme(key))[0]).toBe('folio');

    await page.getByRole('button', { name: 'Settings' }).click();
    const themes = page.getByRole('dialog', { name: 'Settings' }).getByRole('radiogroup', { name: 'Theme' });
    await themes.getByText('Petrol', { exact: true }).click();
    await expect(key.locator('html')).toHaveAttribute('data-theme', 'petrol');
    await themes.getByText('Folio', { exact: true }).click();
    await expect(key.locator('html')).toHaveAttribute('data-theme', 'folio');
    await key.emulateMedia({ colorScheme: 'dark' });
    await themes.getByText(FOLLOW_SYSTEM, { exact: true }).click();
    await expect(key.locator('html')).toHaveAttribute('data-theme', 'graphite');
    expect(await asked(key)).toEqual(['openai_key_state']);
});

test("each theme loads its own faces and no other's, and sets code in IBM Plex Mono at 0.6em a character, as the reference graph lays out its labels", async ({
    page,
}) => {
    const faces = {
        folio: ['IBM Plex Mono', 'IBM Plex Sans Variable', 'Schibsted Grotesk Variable'],
        graphite: ['IBM Plex Mono', 'IBM Plex Sans Variable'],
        darkroom: ['IBM Plex Mono', 'IBM Plex Sans Variable', 'Newsreader Variable'],
        petrol: ['Atkinson Hyperlegible Next Variable', 'IBM Plex Mono'],
    };
    for (const [theme, families] of Object.entries(faces)) {
        await page.goto('/');
        await page.evaluate((chosen) => localStorage.setItem('dumpminer.theme', chosen), theme);
        await openPage(page);
        const shown = await page.evaluate(async () => {
            // The reference graph takes a label's character as 0.6em at the smallest size of the scale (references.ts,
            // LABEL_CHAR); it is measured at 100px, as at 11.25px Chromium on Linux rounds each character to whole pixels.
            const text = '0x00007ff8a1b2c3d4 System.Collections.Generic.List<Il1|O0>';
            const label = document.createElement('span');
            label.className = 'mono';
            label.style.fontSize = 'var(--fs-1)';
            label.style.whiteSpace = 'nowrap';
            label.textContent = text;
            document.body.append(label);
            const smallest = getComputedStyle(label).fontSize;
            const heading = document.querySelector('h1') ?? document.body;
            await Promise.all([heading, document.body, label].map((element) => document.fonts.load(`16px ${getComputedStyle(element).fontFamily}`)));
            await document.fonts.ready;
            label.style.fontSize = '100px';
            const character = label.getBoundingClientRect().width / text.length;
            label.remove();
            const loaded = [...document.fonts].filter((face) => face.status === 'loaded').map((face) => face.family.replaceAll('"', ''));
            return { smallest, character, loaded: [...new Set(loaded)].sort() };
        });
        expect(shown.loaded, theme).toEqual(families);
        expect(shown.smallest, theme).toBe('11.25px');
        expect(shown.character, theme).toBeCloseTo(60, 1);
    }

    await page.evaluate(() => localStorage.removeItem('dumpminer.theme'));
});

test('a dump that does not exist keeps the open screen and the path, with the host error under it', async ({ page }) => {
    const missing = process.platform === 'win32' ? 'C:\\no-such-folder\\app.dmp' : '/no-such-folder/app.dmp';
    await openPage(page);
    const path = page.getByLabel('Full path of a dump on this machine');

    await path.fill(missing);
    await page.getByRole('button', { name: 'Open', exact: true }).click();

    await expect(page.getByRole('alert')).toHaveText(`Dump not found: ${missing}`);
    await expect(page.getByRole('heading', { name: 'Open a memory dump', level: 1 })).toBeVisible();
    await expect(path).toHaveValue(missing);
    await expect(path).toHaveAccessibleDescription(`Dump not found: ${missing}`);
    await expect(page.getByRole('heading', { name: 'Checks' })).toHaveCount(0);
    await expectAccessible(page);

    // Changing the path takes the error away, as it no longer says anything about the path.
    await path.fill(`${missing}x`);
    await expect(page.getByRole('alert')).toHaveCount(0);
});

test('a folder named as a dump says it is a folder and offers the dumps in it, and a file that is no dump stays on the open screen', async ({
    page,
}, testInfo) => {
    const folder = testInfo.outputPath('dumps');
    mkdirSync(folder, { recursive: true });
    // It starts as a minidump does, so the folder lists it, but holds nothing else, so it does not open.
    const header = Buffer.alloc(8192);
    header.writeUInt32LE(0x504d444d, 0);
    const fake = join(folder, 'app.dmp');
    writeFileSync(fake, header);
    writeFileSync(join(folder, 'notes.txt'), 'not a dump');
    await openPage(page);
    const path = page.getByLabel('Full path of a dump on this machine');

    await path.fill(folder);
    await page.getByRole('button', { name: 'Open', exact: true }).click();

    await expect(page.getByRole('alert')).toHaveText(`This is a folder, not a dump: ${folder} Name a dump file in it.`);
    const offered = page.getByRole('list', { name: 'The dump in this folder:' });
    await expect(offered.getByRole('listitem')).toHaveCount(1);
    await expect(offered.getByRole('listitem')).toContainText(/^app\.dmp 8\.0\u00a0KiB · written /);
    await expect(path).toHaveValue(folder);
    await expectAccessible(page);

    await offered.getByRole('button', { name: 'app.dmp' }).click();

    // What the host says about the file, on the open screen, not an analysis of nothing.
    await expect(page.getByRole('alert')).toContainText('Cannot read the dump');
    await expect(page.getByRole('heading', { name: 'Open a memory dump', level: 1 })).toBeVisible();
    await expect(page.getByRole('heading', { name: 'Checks' })).toHaveCount(0);
    await expect(path).toHaveValue(fake);
    await expectAccessible(page);
});

test.describe('on the corpus', () => {
    test.skip(!corpus, 'Set DUMPMINER_CORPUS to a generated corpus to run these tests.');

    test('deadlock.net11.0: Settings choose the symbol server from a closed list, and the host starts again with it once no dump is open', async ({ page }) => {
        const dump = join(corpus ?? '', 'deadlock.net11.0', 'dump.dmp');
        const extra = hostArgs.split(' ').filter(Boolean);
        // Every host starts with the longest time limit the page offers, unless the options set one, then the symbol options.
        const cap = extra.includes('--call-time-limit') ? [] : ['--call-time-limit', String(LONGEST_TIME_LIMIT_SECONDS)];
        const offline = ['host', ...cap, ...(extra.includes('--offline') ? [] : ['--offline']), ...extra];
        const relay = () => page.evaluate(async () => (await (await fetch('/__dumpminer/args')).json()) as { args: string[]; started: number });
        await openPage(page);
        const first = await relay();
        expect(first.args).toEqual(['host', ...cap, ...extra]);

        await page.getByRole('button', { name: 'Settings' }).click();
        const settings = page.getByRole('dialog', { name: 'Settings' });
        const servers = settings.getByRole('radiogroup', { name: 'Symbol server' });
        const status = settings.getByRole('status');
        await expect(servers.getByRole('radio')).toHaveCount(4);
        await expect(servers.getByRole('radio', { name: "Microsoft's public symbol server" })).toBeChecked();
        await expect(servers).toHaveAccessibleDescription(/Your application's own files are never asked for\.$/);
        await expect(status).toHaveText("In use now: Microsoft's public symbol server.");
        await expectAccessible(page);

        // An address the host would refuse is refused here, and the host that runs stays.
        await servers.getByText("Only my organization's server", { exact: true }).click();
        await expect(status).toHaveText("In use now: Microsoft's public symbol server. Your choice needs the server's address first.");
        const address = settings.getByRole('textbox', { name: "Your organization's symbol server" });
        await expect(address).toHaveAccessibleDescription('An https:// address; plain http:// only for a server on this machine.');
        await address.fill('http://symbols.example.com/');
        await settings.getByRole('button', { name: 'Use this server' }).click();
        // The error takes the rule's place, which would say it twice.
        await expect(address).toHaveAccessibleDescription('Use https://: plain http:// is taken only for a server on this machine.');
        await expectAccessible(page);
        expect((await relay()).started).toBe(first.started);

        // With no dump open, the host starts again at once, with the server.
        await address.fill('https://symbols.example.com/');
        await settings.getByRole('button', { name: 'Use this server' }).click();
        await expect(status).toHaveText('In use now: https://symbols.example.com/.');
        expect(await relay()).toEqual({ args: ['host', ...cap, '--symbol-server', 'https://symbols.example.com/', ...extra], started: first.started + 1 });
        await settings.getByRole('button', { name: 'Done' }).click();

        await page.getByLabel('Full path of a dump on this machine').fill(dump);
        await page.getByRole('button', { name: 'Open', exact: true }).click();
        await expect(page.getByRole('heading', { name: basename(dump), level: 1 })).toBeFocused();
        await expect(page.getByRole('status')).toContainText('Done', { timeout: 150_000 });

        // With a dump open, another choice waits: the dump keeps the host it opened with.
        await page.getByRole('button', { name: 'Settings' }).click();
        await servers.getByText('Nothing from the network (offline)', { exact: true }).click();
        await expect(status).toHaveText(
            'In use now: https://symbols.example.com/. Your choice takes over once no dump is open: DumpMiner starts again for it, and a dump open now keeps what it opened with.',
        );
        await settings.getByRole('button', { name: 'Done' }).click();
        await expect(page.getByRole('heading', { name: basename(dump), level: 1 })).toBeVisible();
        await expect(page.getByRole('status')).toContainText('Done');
        expect((await relay()).started).toBe(first.started + 1);

        await page.getByRole('button', { name: 'Open another dump' }).click();
        await expect(page.getByRole('heading', { name: 'Open a memory dump', level: 1 })).toBeVisible({ timeout: 60_000 });
        expect(await relay()).toEqual({ args: offline, started: first.started + 2 });
        await page.getByRole('button', { name: 'Settings' }).click();
        await expect(status).toHaveText('In use now: this machine and the symbol cache only, offline.');

        // The next start keeps the choice.
        await openPage(page);
        expect((await relay()).args).toEqual(offline);
        await page.getByRole('button', { name: 'Settings' }).click();
        await expect(servers.getByRole('radio', { name: 'Nothing from the network (offline)' })).toBeChecked();
    });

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
        await analysisEnded(page);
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

    test('deadlock.net11.0: the expert view adds addresses, SOS, check and finding IDs and the finding as stored, and stays on after a restart', async ({
        page,
    }) => {
        const dump = join(corpus ?? '', 'deadlock.net11.0', 'dump.dmp');
        await analyze(page, dump);
        const toggle = page.getByRole('button', { name: 'Expert view' });
        await expect(toggle).toHaveAttribute('aria-pressed', 'false');
        await toggle.hover();
        await expect(page.getByRole('tooltip')).toContainText('object addresses, OS thread IDs');

        await toggle.click();
        await expect(toggle).toHaveAttribute('aria-pressed', 'true');
        // The expert view shows each check's ID whatever the setting, and each finding's.
        await expect(page.locator('.checks li .mono').first()).toHaveText(/^ DM\d{4}$/);
        const station = page.locator('ol.chain > li').first();
        await expect(station).toContainText(/ · finding F\d+/);
        await station.getByText('The finding as the report stores it').click();
        const stored = JSON.parse((await station.locator('pre.stored-json').textContent()) ?? '') as { finding: { id: string; ruleId: string } };
        await expect(station).toContainText(` · ${stored.finding.ruleId} · finding ${stored.finding.id}`);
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

    test('deadlock.net11.0: the report copies as the JSON the command-line tool writes, and gives the command that writes it', async ({ page, context }) => {
        const dump = join(corpus ?? '', 'deadlock.net11.0', 'dump.dmp');
        const expected = analyzeWithCli(dump);
        await context.grantPermissions(['clipboard-read', 'clipboard-write']);
        await analyze(page, dump);
        const section = page.getByRole('region', { name: 'Use the report elsewhere' });
        await expect(section.locator('code.command')).toHaveText(`dumpminer analyze ${dump} --json`);

        await section.getByRole('button', { name: 'Copy the report as JSON' }).click();
        await expect(section.getByRole('status')).toHaveText('Copied the report as JSON.');
        const copied = JSON.parse(await page.evaluate(() => navigator.clipboard.readText())) as CliReport;
        expect(copied.verdict).toEqual(expected.verdict);
        expect(copied.findings.map((f) => [f.id, f.ruleId, f.message.text])).toEqual(expected.findings.map((f) => [f.id, f.ruleId, f.message.text]));
        expect(copied.rules.map((r) => [r.ruleId, r.outcome, r.findingIds])).toEqual(expected.rules.map((r) => [r.ruleId, r.outcome, r.findingIds]));

        await section.getByRole('button', { name: 'Copy the command' }).click();
        await expect(section.getByRole('status')).toHaveText('Copied the command.');
        expect(await page.evaluate(() => navigator.clipboard.readText())).toBe(`dumpminer analyze ${dump} --json`);
        await expectAccessible(page);
    });

    test('deadlock.net11.0: the check IDs show only when Settings says so, which says what they are for, and stay after a restart', async ({ page }) => {
        const dump = join(corpus ?? '', 'deadlock.net11.0', 'dump.dmp');
        const expected = analyzeWithCli(dump);
        await analyze(page, dump);
        await expect(page.locator('.checks li .mono')).toHaveCount(0);

        await page.getByRole('button', { name: 'Settings' }).click();
        const settings = page.getByRole('dialog', { name: 'Settings' });
        const show = settings.getByRole('switch', { name: 'Show check IDs' });
        await expect(show).not.toBeChecked();
        await expect(show).toHaveAccessibleDescription(/dumpminer analyze --rule DM0003 runs that check alone/);
        await expectAccessible(page);
        await settings.getByText('Show check IDs').click();
        await expect(show).toBeChecked();
        await settings.getByRole('button', { name: 'Done' }).click();
        await expect(settings).toBeHidden();

        await expect(page.locator('.checks li .mono')).toHaveCount(expected.rules.length);
        const ids = (await page.locator('.checks li .mono').allTextContents()).map((id) => id.trim());
        expect(ids.sort()).toEqual(expected.rules.map((rule) => rule.ruleId).sort());
        await expect(page.getByRole('button', { name: 'Expert view' })).toHaveAttribute('aria-pressed', 'false');
        await expectAccessible(page);

        await page.reload();
        await analyze(page, dump);
        await expect(page.locator('.checks li .mono')).toHaveCount(expected.rules.length);
    });

    test('deadlock.net11.0: Ctrl K goes to a view or a piece of evidence, and focus comes back', async ({ page }) => {
        await analyze(page, join(corpus ?? '', 'deadlock.net11.0', 'dump.dmp'));
        const palette = page.getByRole('dialog', { name: 'Go to' });
        const search = palette.getByRole('searchbox', { name: 'Go to a view, evidence, a thread, a type or an address' });

        await page.keyboard.press('Control+k');
        await expect(search).toBeFocused();
        await expectAccessible(page);
        await search.fill('memory');
        // The field keeps the theme's focus ring while the first item is active, as every other focused field has it.
        await expect(palette.locator('[data-focused]')).toHaveCount(1);
        const ring = await search.evaluate((field) => {
            const style = getComputedStyle(field);
            const probe = document.createElement('div');
            probe.style.color = 'var(--focus-ring)';
            document.body.append(probe);
            const theme = getComputedStyle(probe).color;
            probe.remove();
            return { style: style.outlineStyle, width: style.outlineWidth, color: style.outlineColor, theme };
        });
        expect(ring).toEqual({ style: 'solid', width: '2px', color: ring.theme, theme: ring.theme });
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

        // The themes, the one in use marked.
        await page.keyboard.press('Control+k');
        await search.fill('theme');
        await expect(palette.getByRole('menuitem')).toHaveCount(5);
        await expect(palette.getByRole('menuitem', { name: /\(current\)/ })).toHaveText(`Theme: ${FOLLOW_SYSTEM} (current) Setting`);
        await palette.getByRole('menuitem', { name: /^Theme: Petrol/ }).click();
        await expect(palette).toBeHidden();
        await expect(page.locator('html')).toHaveAttribute('data-theme', 'petrol');
        await page.keyboard.press('Control+k');
        await search.fill('theme');
        await expect(palette.getByRole('menuitem', { name: /\(current\)/ })).toHaveText('Theme: Petrol (current) Setting');
        await page.keyboard.press('Escape');
        await page.keyboard.press('Escape');
        await expect(palette).toBeHidden();

        await page.keyboard.press('Control+k');
        await search.fill('nothing like this');
        await expect(palette).toContainText('Nothing here matches.');
        // As in any search field, Escape clears the text first; the next one closes.
        await page.keyboard.press('Escape');
        await expect(search).toHaveValue('');
        await page.keyboard.press('Escape');
        await expect(palette).toBeHidden();
    });

    test('deadlock.net11.0: Explain this verdict asks Ask AI about the lead finding, once AI help is set up', async ({ page }) => {
        const dump = join(corpus ?? '', 'deadlock.net11.0', 'dump.dmp');
        const report = JSON.parse(spawnSync(host, ['analyze', dump, '--json', '--offline'], { encoding: 'utf8', maxBuffer: 256 * 1024 * 1024 }).stdout) as {
            verdict: { findingIds: string[] };
            findings: { id: string; evidenceIds: string[] }[];
        };
        const lead = report.findings.find((f) => f.id === report.verdict.findingIds[0]);
        expect(lead).toBeDefined();
        // The model concludes from the opening calls, and answers with one statement the results hold and one they do not.
        const model = await startModelServer((request) =>
            request.response_format?.json_schema?.name === 'dumpminer_investigation_step'
                ? { hypotheses: [], next: null }
                : {
                      answer: { text: 'Threads 4 and 5 wait for each other, so neither can go on. <b>bold</b>', citations: ['O2'], cannotTell: false },
                      statements: [
                          { kind: 'suggestion', citations: ['O2'], text: 'Take the locks in one order everywhere.' },
                          { kind: 'fact', citations: ['O2'], text: 'Thread 999 is part of it.' },
                      ],
                      nextCapture: [],
                  },
        );
        try {
            await analyze(page, dump);
            await expect(page.getByRole('button', { name: 'Explain this verdict' })).toHaveCount(0);
            // Ask AI needs AI help: its button says that AI help is off, and its panel says how to turn it on.
            await page.getByRole('button', { name: 'Ask AI (off)', exact: true }).click();
            const off = page.getByRole('complementary', { name: 'Ask AI' });
            await expect(off.locator('strong')).toHaveText('AI help is off.');
            await expect(off).toContainText('Turn it on and choose a model first.');
            await off.getByRole('button', { name: 'Close' }).click();

            await page.getByRole('button', { name: 'AI help: off' }).click();
            const settings = page.getByRole('dialog', { name: 'AI help' });
            await expect(settings).toContainText('Explain this finding and Explain this verdict, in a report, ask Ask AI about them');
            await expect(settings).toContainText("It reads the dump with DumpMiner's own tools, as you would.");
            await settings.getByText('Use a language model').click();
            await settings.getByRole('button', { name: 'Advanced' }).click();
            await settings.getByText('Another server on this machine').click();
            // The usual servers are offered at their own addresses; the test's server is at another one.
            await expect(settings.getByRole('radio', { name: 'LM Studio' })).toBeChecked();
            await settings.getByText('Another address').click();
            await settings.getByLabel('Server address').fill(model.url);
            // The page asks the server for its models and chooses the only one.
            await expect(settings.getByRole('status')).toHaveText(`The server at ${model.url} answers.`);
            await expect(settings.getByRole('button', { name: /^test-model/ })).toBeVisible();
            await expectAccessible(page);
            await settings.getByRole('button', { name: 'Done' }).click();
            await expect(page.getByRole('button', { name: 'AI help: on' })).toBeFocused();
            await expect(page.getByRole('button', { name: 'Ask AI', exact: true })).toBeVisible();

            // A model on this machine is asked at once: nothing leaves the machine.
            await page.getByRole('button', { name: 'Explain this verdict' }).click();
            const ask = page.getByRole('complementary', { name: 'Ask AI' });
            const exchange = ask.getByRole('article', { name: /^“Explain this verdict:/ });
            await expect(exchange).toContainText('About the Deadlock finding');
            const answer = exchange.getByRole('region', { name: 'Answer' });
            await expect(answer).toContainText('Threads 4 and 5 wait for each other, so neither can go on. <b>bold</b>');
            await expect(answer.locator('b', { hasText: 'bold' })).toHaveCount(0);
            // The opening shows the model the finding the question is about.
            expect(model.requests[0]?.messages.map((m) => m.content).join('\n')).toContain(`Explain this verdict`);
            await exchange.getByRole('button', { name: /^What the model read/ }).click();
            await expect(exchange.getByRole('list', { name: 'What the model read' })).toContainText(`Read finding ${lead?.id ?? ''}`);
            await expect(exchange).toContainText('Take the locks in one order everywhere.');
            await exchange.getByRole('button', { name: '1 statement rejected by the evidence check' }).click();
            await expect(exchange).toContainText('Thread 999 is part of it.');
            await expectAccessible(page);

            // Each finding's button follows the same conversation.
            await page.getByRole('button', { name: 'Explain this finding' }).first().click();
            await expect(ask.getByRole('article')).toHaveCount(2);
            await expect(ask.getByRole('article').last().getByRole('region', { name: 'Answer' })).toBeVisible();
            expect(
                model.requests
                    .at(-1)
                    ?.messages.map((m) => m.content)
                    .join('\n'),
            ).toContain('Explain this finding');
        } finally {
            model.server.closeAllConnections();
            model.server.close();
        }
    });

    test('the AI settings say what each place lacks: Ollama that does not run, an OpenAI key that is not set', async ({ page }) => {
        await openPage(page);
        await page.getByRole('button', { name: 'AI help: off' }).click();
        const settings = page.getByRole('dialog', { name: 'AI help' });
        await settings.getByText('Use a language model').click();

        // The host's Ollama is at a port nothing listens on (playwright.config.ts).
        await expect(settings.getByRole('status')).toContainText('Ollama does not answer at http://127.0.0.1:9/.');
        await expect(settings.getByRole('status')).toContainText('Install Ollama from ollama.com and start it, then check again.');
        await expect(settings.getByRole('button', { name: 'Check again' })).toBeVisible();
        // The model that would answer is named while Ollama cannot list it, and the header does not say on.
        await expect(settings.getByRole('status')).toContainText('Model: qwen3.5:9b, the one DumpMiner uses unless you choose another.');
        await expect(settings).toContainText('Where the model runs');
        await expect(settings).toContainText('Experimental');
        // How often the model was right: the model, the day, and one line for each measure.
        await settings.getByRole('button', { name: /How often it is right/ }).click();
        await expect(settings).toContainText(/How often qwen3\.5:9b was right on DumpMiner's own test dumps, measured on \d{1,2} \w+ \d{4}:/);
        await expect(settings.locator('.measured li')).toHaveCount(3);
        await expect(settings).toContainText('The verdict and the findings always come from the checks, never from the model.');
        await expect(page.getByRole('button', { name: 'AI help: not answering', includeHidden: true })).toBeAttached();
        await expectAccessible(page);

        // The host's OPENAI_API_KEY is empty (playwright.config.ts), and the key window is the app's: a page in a browser
        // can only say how to set the variable.
        await settings.getByText('OpenAI', { exact: true }).click();
        await expect(settings.getByRole('status')).toContainText("OPENAI_API_KEY is not set in DumpMiner's environment.");
        await expect(settings.getByRole('status')).toContainText('Then set OPENAI_API_KEY to it.');
        await expect(settings.locator('code').first()).toContainText('OPENAI_API_KEY');
        await expect(page.getByRole('button', { name: 'AI help: no key', includeHidden: true })).toBeAttached();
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
        await expect(preview).toContainText('about the Deadlock finding.');
        await expect(preview).toContainText('To gpt-test, api.openai.com, a service on the internet.');
        await expect(preview).toContainText('The text below leaves this machine.');
        await expect(preview).toContainText('This text leaves this machine.');
        await expectAccessible(page);
        await preview.getByRole('button', { name: 'Cancel' }).click();
        await expect(preview).toBeHidden();
        await expect(page.getByRole('complementary', { name: 'Ask AI' }).getByRole('article')).toHaveCount(0);
    });

    test('busy-lock.net11.0: a likely cause the checks could not prove does not look like a proven cause', async ({ page }) => {
        const dump = join(corpus ?? '', 'busy-lock.net11.0', 'dump.dmp');
        const expected = analyzeWithCli(dump);
        expect(expected.verdict.kind).toBe('inconclusive');
        await analyze(page, dump);
        await expectReport(page, expected);

        const station = page.getByRole('region', { name: 'The finding' }).locator('.station');
        await expect(station).toHaveClass(/\blead\b/);
        await expect(station).toContainText('Likely cause, not proven');
        await expect(station).not.toContainText('Root cause');
        await expectAccessible(page);
    });

    test('event-handler-leak.net11.0: the verdict says what one dump cannot show, and a check that cites the leak says only what its root keeps', async ({
        page,
    }) => {
        const dump = join(corpus ?? '', 'event-handler-leak.net11.0', 'dump.dmp');
        const expected = analyzeWithCli(dump);
        await analyze(page, dump);
        await expectReport(page, expected);
        await expect(page.getByRole('status')).toHaveText('Done. Likely cause found, not proven.');

        const leak = expected.findings.find((f) => f.ruleId === 'DM0100');
        const root = expected.rules.find((r) => r.ruleId === 'DM0102');
        expect(leak?.doubt).toBeTruthy();
        expect(expected.verdict.text).toContain(leak?.doubt ?? '');
        expect(root?.findingIds).toEqual([leak?.id]);
        await expect(page.locator('.checks li[data-rule="DM0100"] .found-text')).toHaveText([leak?.message.text ?? '']);
        await expect(page.locator('.checks li[data-rule="DM0102"] .found-text')).toHaveText([
            (root?.message ?? '').replace(`which ${leak?.id} `, 'which the check “Subscribers kept alive only by their subscriptions” '),
        ]);

        // The expert view says each size of the finding to the byte, as SOS prints sizes, wherever the page repeats it.
        const exactSentence = (leak?.message.arguments ?? []).reduce((text, argument) => {
            const cited = argument.evidenceId === null ? undefined : expected.evidence[argument.evidenceId];
            return cited?.kind === 'counter' && cited.unit === 'bytes'
                ? text.replace(argument.text, `${(cited.value ?? 0).toLocaleString('en-US')}\u00a0bytes`)
                : text;
        }, leak?.message.text ?? '');
        const kept = Object.values(expected.evidence).find((e) => e.kind === 'counter' && e.unit === 'bytes' && e.exactTitle != null);
        expect(exactSentence).not.toBe(leak?.message.text);
        expect(kept?.exactTitle).toMatch(/\d{1,3}(,\d{3})+ bytes/);
        const expertView = page.getByRole('button', { name: 'Expert view' });
        await expertView.click();
        await expect(page.locator('p.sentence')).toContainText(exactSentence);
        await expect(page.locator('.checks li[data-rule="DM0100"] .found-text')).toHaveText([exactSentence]);
        expect(root?.exactMessage).toMatch(/\d{1,3}(,\d{3})+ bytes/);
        await expect(page.locator('.checks li[data-rule="DM0102"] .found-text')).toHaveText([
            (root?.exactMessage ?? '').replace(`which ${leak?.id} `, 'which the check “Subscribers kept alive only by their subscriptions” '),
        ]);
        const reason = expected.rules.find((r) => r.outcome === 'ruled-out' && r.exactMessage != null);
        const ruledOut = page.locator('section[aria-labelledby="ruled-out"]');
        await ruledOut.getByRole('button', { name: /^Show \d+ more$/ }).click();
        await expect(ruledOut).toContainText(reason?.exactMessage ?? 'a ruled-out reason that states a size');
        await ruledOut.getByRole('button', { name: 'Show fewer' }).click();
        await page
            .getByRole('button', { name: /^Show the evidence/ })
            .first()
            .click();
        const rest = page.getByRole('dialog').locator('.rest-of-finding');
        await expect(rest).toContainText(`${kept?.exactTitle ?? ''}.`);
        await expect(rest).not.toContainText('MiB');
        await page.keyboard.press('Escape');
        await expertView.click();
    });

    test('dictionary-cache.net11.0: the memory view shows where the memory goes and what keeps it, as the command-line tool does', async ({ page }) => {
        const dump = join(corpus ?? '', 'dictionary-cache.net11.0', 'dump.dmp');
        const [memory, retained] = await Promise.all([cliJson<CliMemory>('memory', dump), cliJson<CliRetained>('retained', dump), analyze(page, dump)]);
        expect(memory.status).toBe('complete');
        expect(retained.status).toBe('complete');

        await openMemory(page);
        await expectMemory(page, memory, retained, ['light', 'dark']);
        await expect(page.locator('.owner-root')).toHaveText('The static field SessionCache.Sessions');
        await expectMemoryReadsWell(page);
        await expectKeyboardReachesEverything(page);

        // The treemap again, by keyboard too; a tile's name lists the objects of its type.
        await choose(page.getByRole('radiogroup', { name: 'Show what keeps the objects alive as' }), 'Graph');
        await page.setViewportSize({ width: 1440, height: 900 });
        await expect(page.locator('[data-graph="owners"] .tile.depth-0').first()).toContainText('SessionCache.Sessions: ');
        await expectKeyboardReachesEverything(page);
        await page.locator('[data-graph="owners"] .tile').getByRole('link', { name: 'SessionState', exact: true }).click();
        await expect(page.getByRole('tabpanel', { name: 'Heap' }).getByRole('heading', { level: 2 })).toContainText('SessionState');

        // The report is still there, and going back to the memory view does not measure again.
        await page.getByRole('tab', { name: 'Report' }).click();
        await expect(page.getByRole('region', { name: 'Verdict' })).toBeVisible();
        await page.getByRole('tab', { name: 'Memory' }).click();
        await expect(page.getByRole('tabpanel', { name: 'Memory' }).getByRole('status')).toHaveText('Measured.');

        // In the expert view, each category of the table as the report stores it explains itself under its row: what it
        // counts, how it was measured, and where SOS and the other views show it.
        await page.getByRole('button', { name: 'Expert view' }).click();
        const stored = page.getByRole('region', { name: 'The categories as the report stores them' });
        const native = stored.getByRole('button', { name: 'Native memory nothing else accounts for', exact: true });
        await expect(native).toHaveAttribute('aria-expanded', 'false');
        await native.click();
        await expect(native).toHaveAttribute('aria-expanded', 'true');
        await expect(stored.locator(`#${(await native.getAttribute('aria-controls')) ?? ''}`)).toContainText(
            "What is left of the committed memory once the GC's memory, the runtime's heaps, thread stacks, images and mapped files took their parts.",
        );
        const heap = stored.getByRole('button', { name: '.NET objects (the managed heap)', exact: true });
        await heap.click();
        await expect(stored).toContainText("eeheap -gc's GC Committed Heap Size is the object heaps");
        await expectReadsWell(page, 'memory, expert, two categories explained');
        for (const theme of ['darkroom', 'petrol']) {
            await page.evaluate((chosen) => {
                localStorage.setItem('dumpminer.theme', chosen);
                dispatchEvent(new StorageEvent('storage', { key: 'dumpminer.theme' }));
            }, theme);
            await expect(page.locator('html')).toHaveAttribute('data-theme', theme);
            await expectReadsWell(page, `memory, expert, two categories explained, ${theme}`, ['dark']);
        }

        await native.click();
        await expect(native).toHaveAttribute('aria-expanded', 'false');
        await expect(stored).not.toContainText('What is left of the committed memory');
        await stored.getByRole('link', { name: 'The objects on the heap, by type' }).click();
        await expect(page.getByRole('tabpanel', { name: 'Heap' }).getByRole('heading', { level: 2 })).toHaveText('Objects on the heap, by type');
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
        const names = panel.locator('.dump-item .dump-name .mono');

        // The other dumps of the folder are offered by name, with when each file was written; a path adds any other.
        const beside = panel.locator('section.beside');
        await expect(beside.locator('li .mono')).toHaveText(
            readdirSync(series)
                .filter((file) => file.endsWith('.dmp') && file !== 'step1.dmp')
                .sort((a, b) => statSync(join(series, a)).mtimeMs - statSync(join(series, b)).mtimeMs || a.localeCompare(b)),
        );
        // File times that are all one, as when the files were copied together, are left out rather than guessed from.
        const times = ['step1.dmp', ...readdirSync(series).filter((file) => file.endsWith('.dmp') && file !== 'step1.dmp')].map((file) =>
            Math.floor(statSync(join(series, file)).mtimeMs / 1000),
        );
        const timesTell = new Set(times).size === times.length;
        await expect(beside.getByText('file written', { exact: false })).toHaveCount(timesTell ? times.length - 1 : 0);
        // With one dump listed there is no order to tell yet, only what to add.
        await expect(panel).toContainText('Add dumps of this process taken before or after this one');
        await expect(panel.getByText('so the file times cannot tell their order either')).toHaveCount(0);
        const path = panel.getByLabel('Or another dump, by its full path');

        // Added out of order: dumps that record when they were written (Windows minidumps) take that order, the others
        // the order their file times give, or else their names.
        await beside.getByRole('button', { name: 'Add step3.dmp' }).click();
        await expect(names.filter({ hasText: 'step3.dmp' })).toHaveCount(1);
        await expect(beside.getByRole('button', { name: 'Add step3.dmp' })).toHaveCount(0);
        await path.fill(second);
        await panel.getByRole('button', { name: 'Add', exact: true }).click();
        await expect(names.filter({ hasText: 'step2.dmp' })).toHaveCount(1);
        await expect(panel.getByRole('button', { name: 'Add', exact: true })).toBeEnabled();

        const outOfOrder = panel.locator('.banner', { hasText: 'Out of order' });
        const hint = panel.locator('.banner', { hasText: 'Check the order' });
        const [, step2At, step3At] = cli.dumps.map((dump) => dump.dump.capturedAt);
        const steps = ['step1.dmp', 'step2.dmp', 'step3.dmp'];
        if (step2At != null && step3At != null) {
            await expect(panel).toContainText('DumpMiner lists them oldest first, by the time each dump records.');
            if (Date.parse(step2At) < Date.parse(step3At)) {
                await expect(names).toHaveText(steps);
                await panel.getByRole('button', { name: 'Move step3.dmp earlier' }).click();
                await expect(outOfOrder).toContainText('step2.dmp was written before step3.dmp, so it goes first.');
            } else {
                // Minidumps record whole seconds, so steps written in the same second keep the order they were added in.
                await expect(names).toHaveText(['step1.dmp', 'step3.dmp', 'step2.dmp']);
                await expect(outOfOrder).toHaveCount(0);
            }

            await panel.getByRole('button', { name: 'Move step2.dmp earlier' }).click();
        } else {
            const written = (file: string) => statSync(join(series, file)).mtimeMs;
            // The order goes by the times of the dumps listed, which can tell apart when another file of the folder cannot.
            const stepsTell = new Set(steps.map((file) => Math.floor(written(file) / 1000))).size === steps.length;
            await expect(panel).toContainText(
                stepsTell
                    ? 'so DumpMiner lists them oldest first by when their files were written'
                    : 'so DumpMiner lists them in the order of their names, numbers counted as numbers',
            );
            await expect(panel.getByText('so the file times cannot tell their order either')).toHaveCount(stepsTell ? 0 : 1);
            await expect(names).toHaveText(stepsTell ? steps.toSorted((a, b) => written(a) - written(b)) : steps);
            await expect(hint).toHaveCount(0);

            // Once the user moves a dump, the list keeps their order and says so; file times then only hint against it.
            await panel.getByRole('button', { name: 'Move step2.dmp earlier' }).click();
            await expect(panel).toContainText('so they are in the order you put them');
            await expect(hint).toHaveCount(timesTell && written('step1.dmp') < written('step2.dmp') ? 1 : 0);
            await panel.getByRole('button', { name: 'Move step2.dmp later' }).click();
            for (const [i, file] of steps.entries()) {
                // The steps in the order they were taken, whatever their file times say.
                const at = (await names.allTextContents()).indexOf(file);
                for (let k = at; k > i; k--) {
                    await panel.getByRole('button', { name: `Move ${file} earlier` }).click();
                }
            }
        }

        await expect(names).toHaveText(steps);
        await expect(outOfOrder).toHaveCount(0);
        await expect(panel.locator('.banner', { hasText: 'Different apps' })).toHaveCount(0);

        await path.fill(second);
        await panel.getByRole('button', { name: 'Add', exact: true }).click();
        await expect(panel.getByRole('alert')).toContainText('This dump is in the list already.');
        await expect(names).toHaveCount(3);

        await panel.getByRole('button', { name: 'Compare 3 dumps' }).click();
        await expect(panel.getByRole('status')).toHaveText('Compared.', { timeout: 150_000 });
        await expect(panel.locator('.diff-verdict')).toHaveText(cli.verdict.text);

        // Drawn first: a chart per type that grew and per chain of owners that grew (its top), with the tool's objects in
        // every dump, then its bytes; the chain is named down to its end, the widgets that leaked.
        const values = (list: string) =>
            panel
                .getByRole('list', { name: list })
                .locator('figure.growth-chart')
                .evaluateAll((charts) => charts.map((chart) => `${chart.getAttribute('data-row') ?? ''} ${chart.getAttribute('data-values') ?? ''}`));
        const row = (key: string, numbers: (number | null)[]) => `${key} ${numbers.map((n) => (n === null ? '' : String(n))).join(',')}`;
        const grewTypes = cli.types.items.filter((t) => t.growing);
        const grewOwners = (cli.owners?.items ?? []).filter((o) => o.growing);
        const chainTops = grewOwners.filter((o) => o.parent === null || !grewOwners.some((p) => p.signature === o.parent));
        expect(await values('Types that grew')).toEqual(grewTypes.map((t) => row(t.type, t.counts)));
        await expect(panel.getByRole('list', { name: 'Owners that grew' }).locator('.chain-name').first()).toContainText('TileWidget');
        expect(await values('Owners that grew')).toEqual(chainTops.map((o) => row(o.signature, o.counts)));
        await choose(panel.getByRole('radiogroup', { name: 'Draw' }), 'Bytes');
        await expect.poll(() => values('Types that grew')).toEqual(grewTypes.map((t) => row(t.type, t.bytes)));
        expect(await values('Owners that grew')).toEqual(chainTops.map((o) => row(o.signature, o.bytes)));
        await expectReadsWell(page, 'compare graphs');
        await expectKeyboardReachesEverything(page);
        await choose(panel.getByRole('radiogroup', { name: 'Show what grew as' }), 'Table');

        await expect(panel.getByRole('region', { name: 'Types that grew' }).locator('tbody tr')).toHaveCount(cli.types.items.filter((t) => t.growing).length);
        await expect(panel.getByRole('region', { name: 'Owners that grew' }).locator('tbody tr')).toHaveCount(
            (cli.owners?.items ?? []).filter((o) => o.growing).length,
        );
        await expect(panel.getByRole('region', { name: 'Types that grew' })).toContainText('TileWidget');

        for (const summary of await panel.locator('details.others > summary').all()) {
            await summary.click();
        }

        await expectReadsWell(page, 'compare');

        await expectKeyboardReachesEverything(page);

        // A changed list no longer matches the result, which stays until the dumps are compared again.
        await panel.getByRole('button', { name: 'Remove step3.dmp' }).click();
        await expect(names).toHaveText(['step1.dmp', 'step2.dmp']);
        await expect(panel.getByRole('status')).toHaveText('The list changed since the comparison: compare again to update the result.');
        await expect(panel.locator('.diff-verdict')).toHaveText(cli.verdict.text);

        // A type drawn lists its objects in the dump of the report.
        await choose(panel.getByRole('radiogroup', { name: 'Show what grew as' }), 'Graph');
        await panel.getByRole('list', { name: 'Types that grew' }).getByRole('link', { name: 'TileWidget', exact: true }).click();
        await expect(page.getByRole('tabpanel', { name: 'Heap' }).getByRole('heading', { level: 2 })).toContainText('TileWidget');
    });

    test('deadlock.net11.0: a dump of the folder that does not hold the whole heap is not added to compare, and says why, as the command-line tool leaves it out', async ({
        page,
    }) => {
        const dump = corpusDump('deadlock.net11.0');
        const mini = join(corpus ?? '', 'deadlock.net11.0', 'dump.mini.dmp');
        test.skip(!existsSync(mini), 'The corpus has no minidump of the deadlock.');
        const [cli] = await Promise.all([cliJson<CliDiff>('diff', dump, mini), analyze(page, dump)]);
        // The tool opens it only to leave it out: its heap is not whole.
        expect(cli.dumps.map((d) => [d.compared, d.reasonCode])).toEqual([
            [true, null],
            [false, 'heap-not-in-dump'],
        ]);
        // The page says why and what helps in the tool's words.
        const [, because = '', remedy = ''] = /^It was not compared because (.+?)\. (.+)$/.exec(cli.dumps.at(1)?.note ?? '') ?? [];
        expect([because, remedy]).toEqual([expect.stringContaining('whole managed heap'), expect.stringContaining('full dump')]);

        await page.getByRole('tab', { name: 'Compare' }).click();
        const panel = page.getByRole('tabpanel', { name: 'Compare' });
        const beside = panel.locator('section.beside');
        await beside.getByRole('button', { name: 'Add dump.mini.dmp' }).click();
        await expect(beside.getByRole('listitem').filter({ hasText: 'dump.mini.dmp' })).toContainText(`cannot be compared: ${because}.`);
        await expect(beside.getByRole('button', { name: 'Add dump.mini.dmp' })).toHaveCount(0);
        await expect(beside).toContainText(remedy);
        await expect(panel.locator('.dump-item')).toHaveCount(1);
        await expect(panel.getByRole('button', { name: 'Compare dumps' })).toBeDisabled();
        await expect(panel.getByRole('alert')).toHaveCount(0);
        await expectAccessible(page);
    });

    test("sleeping-pool.net11.0 without the program's files: the page names them, and the folder chosen there gives the lead its source line", async ({
        page,
    }, testInfo) => {
        // As a dump from another computer: the folder the program ran from has another name of the same length in every
        // path the dump records.
        const dump = testInfo.outputPath('dump.dmp');
        const bytes = readFileSync(corpusDump('sleeping-pool.net11.0'));
        for (const encoding of ['utf16le', 'utf8'] as const) {
            const [recorded, absent] = ['DumpMiner.Corpus', 'DumpMiner.Absent'].map((name) => Buffer.from(`${sep}${name}${sep}`, encoding)) as [Buffer, Buffer];
            for (let at = bytes.indexOf(recorded); at >= 0; at = bytes.indexOf(recorded, at + recorded.length)) {
                absent.copy(bytes, at);
            }
        }

        mkdirSync(testInfo.outputDir, { recursive: true });
        writeFileSync(dump, bytes);
        const { modules } = await cliJson<{ modules: { name: string; path: string | null }[] }>('modules', corpusDump('sleeping-pool.net11.0'));
        const folder = dirname(modules.find((module) => module.name === 'DumpMiner.Corpus.dll')?.path ?? '');

        await analyze(page, dump);
        const missing = page.getByRole('note').filter({ hasText: 'Program files not found' });
        await expect(missing.getByRole('listitem').filter({ hasText: 'DumpMiner.Corpus.dll' })).toBeVisible();
        await expect(page.getByText('Where in your code')).toContainText('with no source line');
        await expectReadsWell(page, 'program files not found');

        await missing.getByLabel('Full path of a folder on this machine').fill(folder);
        await missing.getByRole('button', { name: "Choose the program's folder" }).click();
        await expect(page.getByText('assemblies can be read, with the files in')).toBeVisible({ timeout: 60_000 });
        await analysisEnded(page);
        await expect(missing).toHaveCount(0);
        await expect(page.getByText('Where in your code')).toContainText(/line \d+ of Dispatch\.cs/u);
    });

    test('deadlock.net11.0 cut short: the page says the dump was not analysed and why, as the command-line tool does', async ({ page }, testInfo) => {
        const dump = testInfo.outputPath('cut-short.dmp');
        const expected = cutUntilNotAnalysed(join(corpus ?? '', 'deadlock.net11.0', 'dump.dmp'), dump);

        await analyze(page, dump);
        await expectReport(page, expected);
        await expect(page.getByRole('status')).toHaveText('Could not analyse this dump.');
        // The views that read the dump through its runtime have nothing to show, and say so once.
        for (const view of ['Memory', 'Compare', 'Threads', 'Heap', 'Modules', 'Code']) {
            await expect(page.getByRole('tab', { name: view })).toBeDisabled();
        }

        await expect(page.getByRole('tab', { name: 'Report' })).toBeEnabled();
        await expect(page.getByRole('group').filter({ has: page.getByRole('tablist') })).toHaveAccessibleDescription(
            /could not read, so they have nothing to show/,
        );
        await expectEveryState(page);
        await expectKeyboardReachesEverything(page);
    });

    test.describe('every dump', () => {
        test.skip(!everyDump, 'Set DUMPMINER_E2E_EVERY_DUMP=1 to run these tests.');

        for (const id of corpusCases()) {
            test(`${id}: the page shows the command-line tool's report, memory and explorer views, and every state of them reads well`, async ({ page }) => {
                const dump = join(corpus ?? '', id, 'dump.dmp');
                const [expected, memory, retained, explorer] = await Promise.all([
                    analyzeWithCliAsync(dump),
                    cliJson<CliMemory>('memory', dump),
                    cliJson<CliRetained>('retained', dump),
                    exploreWithCli(dump),
                    analyze(page, dump),
                ]);
                await expectReport(page, expected);
                // The Report counts the threads that the Threads view lists.
                await expect(page.locator('.summary')).toContainText(plural(explorer.threads.threads, '.NET thread'));
                await expectEveryState(page);

                await openMemory(page, memory.status === 'complete' && retained.status === 'complete' ? 'Measured.' : 'Partly measured.');
                await expectMemory(page, memory, retained);
                await expectMemoryReadsWell(page);

                await expectExplorer(page, explorer, ['light']);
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

            const sent = analyses(page);
            await analyze(page, dump);
            await expect(page.getByText('Partial', { exact: true })).toBeVisible();
            await expectReport(page, expected);
            await expect(page.getByRole('status')).toHaveText(
                `The analysis engine stopped: diagnosed, ${String(notRun(expected))} of ${String(expected.rules.length)} checks did not finish.`,
            );
            await expectAccessible(page);

            // Again without the check that ran when the engine stopped; the engine of this server stops after the same
            // check again, so the next one fails in its place.
            const culprit = expected.rules.find((rule) => rule.outcome === 'failed' && rule.reasonCode === 'engine-crashed');
            expect(culprit).toBeDefined();
            const again = page.getByRole('button', { name: /^Analyse again without “.+”$/ });
            const title = /“(.+)”/.exec((await again.textContent()) ?? '')?.[1] ?? '';
            await again.click();
            await analysisEnded(page);

            const [first, second] = sent;
            expect(first).toEqual({ handle: expect.any(String), timeLimitSeconds: 1800 });
            expect(second?.rules).toHaveLength(expected.rules.length - 1);
            expect(second?.rules).not.toContain(culprit?.ruleId);
            expect(second?.timeLimitSeconds).toBe(1800);
            await expect(page.getByRole('note').filter({ hasText: 'Left out' })).toHaveText(
                `Left out: the check “${title}”, because the analysis engine stopped while it ran when this dump was analysed before. Its problem is not ruled out.`,
            );
            const status = (await page.getByRole('status').textContent()) ?? '';
            expect(status).toMatch(/^The analysis engine stopped: diagnosed, \d+ of \d+ checks did not finish\. /);
            expect(status.endsWith(` The check “${title}” was left out.`)).toBe(true);
            await expect(page.getByRole('button', { name: /^Analyse again without “.+”$/ })).not.toHaveText(`Analyse again without “${title}”`);
            await expectAccessible(page);
        });
    });

    test.describe('with an engine that hangs', () => {
        test.use({ baseURL: 'http://127.0.0.1:4175' });

        test('the page names the check it waits for and counts the seconds, then shows the partial report within the time limit and the grace period to stop', async ({
            page,
        }) => {
            const dump = join(corpus ?? '', 'deadlock.net11.0', 'dump.dmp');
            const expected = analyzeWithCli(dump, { DUMPMINER_ENGINE_HANG_ON: crashAfterRule }, ['--time-limit', String(hangTimeLimitSeconds)]);
            expect(expected.status).toBe('partial');

            const started = Date.now();
            await openPage(page);
            await page.getByLabel('Full path of a dump on this machine').fill(dump);
            await page.getByRole('button', { name: 'Open', exact: true }).click();
            // The engine hangs once the last check of the stacks completes: the first heap check is the one that runs.
            const running = page.locator('.checks li.running');
            await expect(running).toHaveCount(1);
            const firstHeapCheck = await page.locator('ul.checks').nth(1).locator('li').first().getAttribute('data-rule');
            await expect(running).toHaveAttribute('data-rule', firstHeapCheck ?? '');
            await expect(running.locator('.out')).toHaveText('Running');
            const title = (await running.locator('span').nth(1).textContent()) ?? '';
            await expect(page.locator('p.elapsed')).toHaveText(
                new RegExp(`^Running for \\d+\u00a0s\\. Now: ${title.replace(/[.*+?^${}()|[\]\\]/g, '\\$&')}, for [2-9]\u00a0s\\.$`),
            );
            await analysisEnded(page);
            await expect(page.locator('p.elapsed')).toHaveCount(0);
            // The time limit, then up to 10 seconds for the engine to stop before the host ends it, and some slack for
            // opening the dump and a busy machine.
            expect(Date.now() - started).toBeLessThan((hangTimeLimitSeconds + 10 + 15) * 1000);
            await expect(page.getByText('Partial', { exact: true })).toBeVisible();
            await expectReport(page, expected);
            await expect(page.getByRole('status')).toHaveText(
                `Cut off by the time limit: diagnosed, ${String(notRun(expected))} of ${String(expected.rules.length)} checks did not finish.`,
            );
            await expectAccessible(page);
        });

        test('a cut-off analysis runs again with a longer time limit chosen from the list', async ({ page }) => {
            const dump = join(corpus ?? '', 'deadlock.net11.0', 'dump.dmp');
            const sent = analyses(page);
            await analyze(page, dump);
            await expect(page.getByRole('status')).toHaveText(/^Cut off by the time limit: /);

            // The next longer limit is offered first; every choice is in the list.
            const limit = page.getByRole('button', { name: /Time limit/ });
            await expect(limit).toContainText('1 hour');
            await limit.click();
            await expect(page.getByRole('option')).toHaveText(['30 minutes (the default)', '1 hour', '2 hours', '4 hours', '8 hours']);
            await expectAccessible(page);
            await page.getByRole('option', { name: '2 hours' }).click();
            await page.getByRole('button', { name: 'Analyse again', exact: true }).click();
            await analysisEnded(page);

            // The host of this server cuts every request off after its own limit, so the analysis is cut off again.
            expect(sent.map((params) => params.timeLimitSeconds)).toEqual([1800, 7200]);
            expect(sent[1]?.rules).toBeUndefined();
            await expect(page.getByRole('status')).toHaveText(/^Cut off by the time limit: /);
        });

        test('an analysis the user stops says so, and runs again with a time limit chosen from the list', async ({ page }) => {
            const dump = join(corpus ?? '', 'deadlock.net11.0', 'dump.dmp');
            await openPage(page);
            await page.getByLabel('Full path of a dump on this machine').fill(dump);
            await page.getByRole('button', { name: 'Open', exact: true }).click();
            await expect(page.getByRole('status')).toHaveText(/^First verdict: /, { timeout: 60_000 });

            await page.getByRole('button', { name: 'Stop', exact: true }).click();
            await analysisEnded(page);

            await expect(page.getByRole('status')).toHaveText(/^Stopped by you: diagnosed, \d+ of \d+ checks did not finish\.$/);
            await expect(page.getByRole('button', { name: /Time limit/ })).toContainText('30 minutes (the default)');
            await expect(page.getByRole('button', { name: 'Analyse again', exact: true })).toBeVisible();
            await expectAccessible(page);
        });
    });
});
