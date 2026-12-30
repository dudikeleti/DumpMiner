import { test } from '@playwright/test';
import { join } from 'node:path';
import { expectLargestObject, expectThreads, expectTypes, exploreWithCli } from './explorer';
import { analyze, checkWithAxe, corpusCases } from './support';

for (const id of corpusCases()) {
    test(`zz ${id}`, async ({ page }) => {
        test.setTimeout(600_000);
        const dump = join(process.env.DUMPMINER_CORPUS ?? '', id, 'dump.dmp');
        const explorer = await exploreWithCli(dump);
        await analyze(page, dump);
        await expectThreads(page, explorer);
        await expectTypes(page, explorer);
        await expectLargestObject(page, explorer);
        console.log(id, 'type', explorer.largest?.type, 'roots', JSON.stringify(explorer.largest?.roots?.roots?.items.map((r) => r.root)).slice(0, 600));
        const look = () =>
            page.evaluate(() => {
                const d = document.documentElement;
                const out: string[] = [];
                for (const e of document.querySelectorAll('body *')) {
                    const r = e.getBoundingClientRect();
                    if (r.right + scrollX <= d.clientWidth + 1 || r.width === 0) {
                        continue;
                    }
                    let inside = false;
                    for (let p = e.parentElement; p !== null && p !== document.body; p = p.parentElement) {
                        inside ||= getComputedStyle(p).overflowX !== 'visible';
                    }
                    if (!inside) {
                        out.push(`${e.tagName}.${e.getAttribute('class') ?? ''}:${String(Math.round(r.left))}-${String(Math.round(r.right))} len ${String((e.textContent ?? "").length)} longest word ${String(Math.max(...(e.textContent ?? "").split(/\\s+/).map((w) => w.length)))}`);
                    }
                }
                return `${String(d.scrollWidth)}/${String(d.clientWidth)} x${String(out.length)} ${out.slice(0, 6).join(' | ')} LAST ${out.at(-1) ?? ''}`;
            });
        const wide = (seen: string) => {
            const [scroll = 0, client = 0] = (seen.split(' ')[0] ?? '').split('/').map(Number);
            return scroll > client + 1;
        };
        await checkWithAxe(page);
        let found = 0;
        for (let i = 0; i < Number(process.env.ROUNDS ?? '40'); i++) {
            for (const width of [1440, 720, 400]) {
                await page.setViewportSize({ width, height: 900 });
                const now = await look();
                if (wide(now)) {
                    await page.waitForTimeout(500);
                    if (found++ < 6) {
                        console.log(`WIDE ${id} round ${String(i)} at ${String(width)}: ${now}\n   later: ${await look()}`);
                    }
                }
            }
        }
        for (let width = 330; width < 760; width += 5) {
            await page.setViewportSize({ width, height: 900 });
            await page.waitForTimeout(60);
            const now = await look();
            if (wide(now)) {
                console.log(`WIDE ${id} steady at ${String(width)}: ${now}`);
            }
        }
        console.log(`END ${id} wide ${String(found)} of 120`);
    });
}
