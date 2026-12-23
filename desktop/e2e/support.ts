import AxeBuilder from '@axe-core/playwright';
import { expect, test as base, type Locator, type Page } from '@playwright/test';
import { exec, execFile } from 'node:child_process';
import { existsSync, readdirSync } from 'node:fs';
import { basename, join } from 'node:path';

export const corpus = process.env.DUMPMINER_CORPUS;
export const host = process.env.DUMPMINER_HOST ?? '';
export const everyDump = process.env.DUMPMINER_E2E_EVERY_DUMP === '1';

/** The corpus cases that have a full dump. */
export const corpusCases = (): string[] =>
    corpus === undefined || !existsSync(corpus)
        ? []
        : readdirSync(corpus, { withFileTypes: true })
              .filter((entry) => entry.isDirectory() && existsSync(join(corpus, entry.name, 'dump.dmp')))
              .map((entry) => entry.name)
              .sort();

/** A dump of the corpus, by its case. */
export const corpusDump = (id: string): string => join(corpus ?? '', id, 'dump.dmp');

/** Every test fails if the page wrote an error to the console or threw. */
export const test = base.extend<{ pageErrors: string[] }>({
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

export function expectHost(): void {
    expect(existsSync(host), 'Set DUMPMINER_HOST to the built dumpminer executable.').toBe(true);
}

async function checkWithAxe(page: Page, part?: string): Promise<void> {
    const axe = new AxeBuilder({ page });
    const { violations } = await (part === undefined ? axe : axe.include(part)).withTags(['wcag2a', 'wcag2aa', 'wcag21a', 'wcag21aa', 'wcag22aa']).analyze();
    expect(violations.map((v) => `${v.id}: ${v.nodes.map((n) => n.target.join(' ')).join(', ')}`)).toEqual([]);
    await expectWholeNames(page);
}

// A .NET name read in pieces, as Chrome names System.<wbr>String when the break point is in the accessibility tree.
const NAME_IN_PIECES = /\b(?:System|Microsoft|DumpMiner)\.\s+[A-Z]/u;

/**
 * Checks that the names Chrome gives assistive technology keep .NET names whole. Playwright computes names on its own and
 * does not read a line break into them, so this asks Chrome for its accessibility tree.
 */
async function expectWholeNames(page: Page): Promise<void> {
    const cdp = await page.context().newCDPSession(page);
    try {
        const { nodes } = await cdp.send('Accessibility.getFullAXTree');
        const names = nodes.map((node) => {
            const name: unknown = node.name?.value;
            return typeof name === 'string' ? name : '';
        });
        expect(names.filter((name) => NAME_IN_PIECES.test(name))).toEqual([]);
    } finally {
        await cdp.detach();
    }
}

/**
 * Checks a state of the page with axe, or only a part of it: an open list hides the rest of the page from assistive
 * technology while it is open, whose buttons axe reports although Tab closes the list before it reaches any.
 */
export async function expectAccessible(page: Page, part?: string): Promise<void> {
    await checkWithAxe(page, part);
    await saveInEachScheme(page);
}

/** Another report of the command-line tool on the same dump, without holding up the page while the tool runs. */
export function cliJson<T>(command: string, ...args: string[]): Promise<T> {
    return new Promise((resolve, reject) => {
        execFile(host, [command, ...args, '--json', '--offline'], { encoding: 'utf8', maxBuffer: 256 * 1024 * 1024 }, (error, stdout, stderr) => {
            // A report the tool could only partly measure still comes as JSON; no JSON is an error.
            if (error !== null && stdout.trim() === '') {
                reject(new Error(`${error.message}\n${stderr}`));
                return;
            }

            resolve(JSON.parse(stdout) as T);
        });
    });
}

/** The JSON of a command that the page shows, run as it is written in the shell that this system's users have. */
export function runCommand<T>(command: string): Promise<T> {
    const tool = command.replace(/^dumpminer /, `"${host}" `);
    expect(tool, 'the command starts with the name of the tool').not.toBe(command);
    return new Promise((resolve, reject) => {
        exec(`${tool} --json --offline`, { encoding: 'utf8', maxBuffer: 256 * 1024 * 1024 }, (error, stdout) => {
            if (error !== null) {
                reject(error);
                return;
            }

            resolve(JSON.parse(stdout) as T);
        });
    });
}

/**
 * Loads the page and waits for the open screen, which the page shows once the host it starts has answered. The first
 * start of a freshly built host can take longer than an assertion's usual 5 s: it did in 2 of 29 Windows CI runs, where
 * the whole first test otherwise takes under 2.5 s.
 */
export async function openPage(page: Page): Promise<void> {
    await page.goto('/');
    await expect(page.getByRole('heading', { name: 'Open a memory dump', level: 1 })).toBeVisible({ timeout: 60_000 });
}

/**
 * Opens a dump by its path and waits until its analysis ended. The open screen stays until the engine opened the dump,
 * which can take longer than an assertion's usual 5 s on a Windows runner while the command-line tool reads the same
 * dump in parallel, as the test of every dump does: it did for one dump in a Windows CI run.
 */
export async function analyze(page: Page, dump: string): Promise<void> {
    await openPage(page);
    await page.getByLabel('Full path of a dump on this machine').fill(dump);
    await page.getByRole('button', { name: 'Open', exact: true }).click();

    await expect(page.getByRole('heading', { name: basename(dump), level: 1 })).toBeFocused({ timeout: 60_000 });
    await analysisEnded(page);
}

/**
 * Waits until the analysis on screen ended, however it ended: Stop turns into Open another dump then. The status line
 * says Done only when every check ran.
 */
export async function analysisEnded(page: Page): Promise<void> {
    await expect(page.getByRole('button', { name: 'Open another dump' })).toBeVisible({ timeout: 150_000 });
    await expect(page.getByRole('status')).not.toBeEmpty();
}

export const WIDTHS = [1440, 720, 400];

/**
 * Fails if the page, or an open dialog, is wider than the window and so scrolls sideways, if a button, a tab or a
 * table cell splits a word over two lines, as a squeezed "Close" or "Version" would, or if the verdict or a heading of the
 * drawer ends a line inside a .NET name, as in "SendReceiptAsyn / c". A name that breaks at its dots is
 * several words here: Breakable puts each piece in a text node of its own.
 */
export async function expectNoOverflow(page: Page, state: string): Promise<void> {
    const wider = await page.evaluate(() =>
        [document.documentElement, ...document.querySelectorAll('[role="dialog"]')]
            .filter((element) => element.scrollWidth > element.clientWidth + 1)
            .map((element) => `${element.tagName.toLowerCase()}.${element.className}`),
    );
    expect(wider, `elements wider than the window: ${state}`).toEqual([]);

    const split = await page.evaluate(() => {
        const found: string[] = [];
        // In running text a word may break where text breaks, as after a hyphen, but a .NET name only at the break points
        // that Breakable gives it, each piece in a text node of its own: a name still whole in one node broke inside a
        // word, which is what a name wider than the line does without them.
        const check = (selector: string, words: RegExp) => {
            for (const element of document.querySelectorAll(selector)) {
                if (!(element instanceof HTMLElement) || element.getClientRects().length === 0) {
                    continue;
                }

                const walker = document.createTreeWalker(element, NodeFilter.SHOW_TEXT);
                for (let node = walker.nextNode(); node !== null; node = walker.nextNode()) {
                    // Text the page doesn't show, such as a closed details' content, takes no width, and the browser lays it
                    // out in whatever width is left.
                    if (node.parentElement?.checkVisibility() === false) {
                        continue;
                    }

                    for (const word of (node.textContent ?? '').matchAll(/\S+/g)) {
                        const range = document.createRange();
                        range.setStart(node, word.index);
                        range.setEnd(node, word.index + word[0].length);
                        const lines = new Set([...range.getClientRects()].filter((rect) => rect.width > 0).map((rect) => Math.round(rect.top)));
                        if (lines.size > 1 && words.test(word[0])) {
                            found.push(`${element.tagName.toLowerCase()}: ${word[0]}`);
                        }
                    }
                }
            }
        };
        check('button, [role="tab"], th, td', /./u);
        check('.verdict .sentence, [role="dialog"] :is(h2, h3)', /[\w>\]]\.[A-Za-z_]/u);
        return found;
    });
    expect(split, `words split over lines: ${state}`).toEqual([]);
}

export const SCHEMES = ['light', 'dark'] as const;

/** The theme setting's choice that follows the system, which the page names after it: the tests' browser says it runs on Windows. */
export const FOLLOW_SYSTEM = 'Follow Windows';

/**
 * Turns the system light or dark and waits until the page has followed it: until a theme is chosen, the page shows Folio
 * or Graphite, which it sets as the browser reports the change, before the next frame. Without motion by default, so
 * that no color is measured halfway through its transition to the other scheme.
 */
export async function emulateScheme(page: Page, colorScheme: (typeof SCHEMES)[number], reducedMotion: 'reduce' | 'no-preference' = 'reduce'): Promise<void> {
    await page.emulateMedia({ colorScheme, reducedMotion });
    await page.evaluate(() => new Promise((resolve) => requestAnimationFrame(() => requestAnimationFrame(resolve))));
}

/**
 * A folder where every state that the tests check with axe is saved as a picture, in each color scheme, so that the
 * pictures of two builds can be compared pixel by pixel. Pictures of a dump hold what the dump holds.
 */
const screenshots = process.env.DUMPMINER_E2E_SCREENSHOTS;

async function saveScreenshot(page: Page, name: string): Promise<void> {
    if (screenshots === undefined) {
        return;
    }

    await page.evaluate(() => document.fonts.ready.then(() => new Promise((resolve) => requestAnimationFrame(() => requestAnimationFrame(resolve)))));
    const title = `${test.info().titlePath.join(' - ').slice(0, 120)} - ${name}`.replace(/[^\w.,() -]+/g, '_');
    const file = (n: number) => join(screenshots, `${title}${n === 0 ? '' : ` (${String(n)})`}.png`);
    let n = 0;
    while (existsSync(file(n))) {
        n++;
    }

    await page.screenshot({ path: file(n), fullPage: true, animations: 'disabled' });
}

/** Saves the page in each color scheme, then gives it back the scheme and motion it had. */
async function saveInEachScheme(page: Page): Promise<void> {
    if (screenshots === undefined) {
        return;
    }

    const [dark, reduce] = await page.evaluate(() => [
        matchMedia('(prefers-color-scheme: dark)').matches,
        matchMedia('(prefers-reduced-motion: reduce)').matches,
    ]);
    for (const colorScheme of SCHEMES) {
        await emulateScheme(page, colorScheme);
        await saveScreenshot(page, `${colorScheme}, ${String(page.viewportSize()?.width ?? 0)} px`);
    }

    await emulateScheme(page, dark ? 'dark' : 'light', reduce ? 'reduce' : 'no-preference');
}

/** Checks a state of the page with axe in each color scheme, and at every width for sideways scrolling. */
export async function expectReadsWell(page: Page, state: string, schemes: readonly (typeof SCHEMES)[number][] = SCHEMES): Promise<void> {
    for (const colorScheme of schemes) {
        await emulateScheme(page, colorScheme);
        await checkWithAxe(page);
        for (const width of WIDTHS) {
            await page.setViewportSize({ width, height: 900 });
            await expectNoOverflow(page, `${state}, ${colorScheme}, ${String(width)} px`);
            await saveScreenshot(page, `${state}, ${colorScheme}, ${String(width)} px`);
        }
    }
}

/** Picks a choice of a group of radio buttons drawn as joined buttons, by clicking its label, since the radio itself is hidden. */
export async function choose(scope: Locator, name: string): Promise<void> {
    await scope.getByRole('radio', { name, exact: true }).locator('xpath=ancestor::label[1]').click();
}

/**
 * Tab alone must reach every control on the page; in a group of radio buttons, Tab reaches the checked one and arrows the
 * others, and the button that opens the list of a combo box is passed over, since the arrow keys open it from the text.
 */
export async function expectKeyboardReachesEverything(page: Page): Promise<void> {
    const reachable = page
        .locator('button:not([disabled]), [role="button"], a[href], input, summary, [tabindex="0"]')
        .and(page.locator(':not([role="combobox"] ~ button)'))
        .and(page.locator(':not([role="radiogroup"] [role="radio"]:not([aria-checked="true"]), [role="radiogroup"] input[type="radio"]:not(:checked))'));
    // A page can still be laying out after a resize, as a graph that fits its boxes to the new width and scrolls to
    // where its chains start, adding and removing the buttons that show what is out of view. Counted before they hold
    // still, a button replaced meanwhile would read as one Tab never reaches.
    const shown = () =>
        reachable.evaluateAll((elements) =>
            elements
                .filter((element) => element.checkVisibility())
                .map((element) => element.textContent)
                .join('\n'),
        );
    await expect
        .poll(async () => {
            const before = await shown();
            await page.evaluate(() => new Promise((resolve) => setTimeout(resolve, 300)));
            return before === (await shown());
        })
        .toBe(true);
    const controls = await reachable.evaluateAll((elements) =>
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
