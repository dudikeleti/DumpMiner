import AxeBuilder from '@axe-core/playwright';
import { expect, test, type Page } from '@playwright/test';
import { spawnSync } from 'node:child_process';
import { existsSync } from 'node:fs';
import { join } from 'node:path';

const corpus = process.env.DUMPMINER_CORPUS;
const host = process.env.DUMPMINER_HOST ?? '';

async function expectAccessible(page: Page): Promise<void> {
    const { violations } = await new AxeBuilder({ page }).withTags(['wcag2a', 'wcag2aa', 'wcag21a', 'wcag21aa', 'wcag22aa']).analyze();
    expect(violations.map((v) => `${v.id}: ${v.nodes.map((n) => n.target.join(' ')).join(', ')}`)).toEqual([]);
}

/** The command-line tool's report on the same dump, which the page must show. */
function analyzeWithCli(dump: string): { status: string; verdict: { kind: string; text: string }; rules: { ruleId: string; outcome: string }[] } {
    const run = spawnSync(host, ['analyze', dump, '--json', '--offline'], { encoding: 'utf8', maxBuffer: 256 * 1024 * 1024 });
    expect(run.status, run.stderr).toBeLessThanOrEqual(1);
    return JSON.parse(run.stdout) as ReturnType<typeof analyzeWithCli>;
}

test.beforeAll(() => {
    expect(existsSync(host), 'Set DUMPMINER_HOST to the built dumpminer executable.').toBe(true);
});

test('the open screen is accessible and checks the path before it opens anything', async ({ page }) => {
    await page.goto('/');

    await expect(page.getByRole('heading', { name: 'Open a memory dump', level: 1 })).toBeVisible();
    await expectAccessible(page);
    await page.getByLabel('Full path of a dump on this machine').fill('dumps/app.dmp');
    await page.getByRole('button', { name: 'Open', exact: true }).click();

    await expect(page.getByText('Type the full path')).toBeVisible();
    await expect(page.getByRole('heading', { name: 'Open a memory dump', level: 1 })).toBeVisible();
});

test('a dump that does not exist shows the host error, and the user can go back', async ({ page }) => {
    const missing = process.platform === 'win32' ? 'C:\\no-such-folder\\app.dmp' : '/no-such-folder/app.dmp';
    await page.goto('/');

    await page.getByLabel('Full path of a dump on this machine').fill(missing);
    await page.getByRole('button', { name: 'Open', exact: true }).click();

    await expect(page.getByRole('alert')).toContainText('Dump not found');
    await expectAccessible(page);
    await page.getByRole('button', { name: 'Open another dump' }).click();
    await expect(page.getByRole('heading', { name: 'Open a memory dump', level: 1 })).toBeVisible();
});

test.describe('on the corpus', () => {
    test.skip(!corpus, 'Set DUMPMINER_CORPUS to a generated corpus to run these tests.');

    for (const id of ['deadlock.net11.0', 'event-handler-leak.net11.0']) {
        test(`${id}: the page shows every check and the command-line tool's verdict`, async ({ page }) => {
            const dump = join(corpus ?? '', id, 'dump.dmp');
            const expected = analyzeWithCli(dump);
            await page.goto('/');

            await page.getByLabel('Full path of a dump on this machine').fill(dump);
            await page.getByRole('button', { name: 'Open', exact: true }).click();

            await expect(page.getByRole('heading', { name: 'dump.dmp', level: 1 })).toBeFocused();
            await expect(page.getByRole('status')).toContainText('Done', { timeout: 150_000 });
            const verdict = page.getByRole('region', { name: 'Verdict' });
            await expect(verdict.locator('.sentence')).toHaveText(expected.verdict.text);
            await expect(verdict.locator('.kind')).toHaveClass(new RegExp(`\\b${expected.verdict.kind}\\b`));
            await expect(page.locator('.checks li')).toHaveCount(expected.rules.length);
            const items = await page.locator('.checks li').all();
            const shown = await Promise.all(
                items.map(async (item) => `${(await item.locator('.mono').textContent()) ?? ''} ${(await item.getAttribute('class')) ?? ''}`),
            );
            expect(shown.sort()).toEqual(expected.rules.map((rule) => `${rule.ruleId} ${rule.outcome}`).sort());
            await expectAccessible(page);

            await page.getByRole('button', { name: 'Open another dump' }).click();
            await expect(page.getByRole('heading', { name: 'Open a memory dump', level: 1 })).toBeVisible();
        });
    }
});
