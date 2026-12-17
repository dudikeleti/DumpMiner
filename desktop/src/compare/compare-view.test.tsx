import { renderToStaticMarkup } from 'react-dom/server';
import { setExpert } from '../app/expert';
import type { ReactNode } from 'react';
import { describe, expect, it, vi } from 'vitest';
import type { DiffReport } from '../host/protocol';
import golden from '../../../tests/golden/1.0/diff-report.json';
import { when } from '../report/format';
import { ExploreContext, PlaceContext } from '../explore/context';
import { growthPlot } from '../explore/graphs/growth';
import type { Place } from '../explore/places';
import { DiffResult } from './CompareView';
import { wordsOf } from '../testing/text';

/** Renders inside the views of a dump, at a place of the comparison. */
const explored = (node: ReactNode, place: Place = { tab: 'compare' }): string =>
    renderToStaticMarkup(
        <ExploreContext value={{ go: vi.fn(), replace: vi.fn(), session: null, dumpPath: '' }}>
            <PlaceContext value={place}>{node}</PlaceContext>
        </ExploreContext>,
    );

/** Each chart of the list of this name: its row and the values it draws. */
const charts = (markup: string, list: string): string[] => {
    const start = markup.indexOf(`aria-label="${list}"`);
    const end = markup.indexOf('</ul>', start);
    return start < 0 ? [] : [...markup.slice(start, end).matchAll(/data-row="([^"]*)" data-values="([^"]*)"/g)].map((m) => `${m[1] ?? ''} ${m[2] ?? ''}`);
};

const report = () => structuredClone(golden) as unknown as DiffReport;

/** The first cell of each row of the table the region of this name holds. */
const rowNames = (markup: string, region: string): string[] => {
    const start = markup.indexOf(`aria-label="${region}"`);
    if (start < 0) {
        return [];
    }

    const table = markup.slice(start, markup.indexOf('</table>', start));
    return [...table.matchAll(/<th scope="row">(.*?)<\/th>/g)].map((m) => wordsOf(m[1] ?? '').trim());
};

const MARKUP = '<img src=x onerror=alert(1)>';

describe('DiffResult', () => {
    it('leads with the verdict, unchanged, and gives each dump its letter and live heap', () => {
        const markup = renderToStaticMarkup(<DiffResult report={report()} />);
        const text = wordsOf(markup);
        expect(text).toContain(golden.verdict.text);
        // Its first sentence is the headline; a name in it breaks at its dots, a number such as 12,000 does not.
        expect(markup).toContain(
            '<span class="lead">The static field Shop.<wbr aria-hidden="true"/>Auditing.<wbr aria-hidden="true"/>AuditTrail.<wbr aria-hidden="true"/>Entries kept more and more objects alive over the 3 dumps compared: 6.5 MiB and 12,000 objects more.</span> 2 types grew',
        );
        expect(text).toContain('A shop-1.dmp : 3.3 MiB live in 6,565 objects.');
        expect(text).toContain('C shop-3.dmp : 9.8 MiB live in 18,566 objects.');
        expect(text).not.toContain('Different processes');
        expect(text).not.toContain('written');
    });

    it('says when each dump was written, where the dump records it', () => {
        const timed = report();
        const at = '2026-12-11T05:12:30+00:00';
        Object.assign(timed.dumps[0]?.dump ?? {}, { capturedAt: at });
        const text = wordsOf(renderToStaticMarkup(<DiffResult report={timed} />));
        expect(text).toContain(`A shop-1.dmp (written ${when(at)}) : 3.3 MiB live in 6,565 objects.`);
        expect(text).toContain('B shop-2.dmp :');
    });

    it('lists what grew first, folds what only changed, and says how many the report left out', () => {
        const markup = renderToStaticMarkup(<DiffResult report={report()} />);
        expect(rowNames(markup, 'Types that grew')).toEqual(['byte[] Growing', 'AuditEntry Growing']);
        expect(rowNames(markup, 'Types that changed without growing')).toEqual(['Dictionary<long, AuditEntry>.Entry[]']);
        expect(wordsOf(markup)).toContain('1 more type changed without growing from each dump to the next');
        expect(wordsOf(markup)).toContain(
            'A type or an owner counts as growing when it gains at least 512.0 KiB or 500 objects in each step, A to B and B to C: 1.0 MiB or 1,000 objects in all.',
        );
        expect(wordsOf(markup)).toContain('Only the first 3 of 5 changed types are listed.');
        expect(wordsOf(markup)).toContain('Only the first 3 of 8 changed owners are listed.');
        expect(wordsOf(markup)).toContain('+6.0 MiB +6,000 objects');
    });

    it('names the root of each top owner and puts an owner under the owner that holds it', () => {
        const markup = renderToStaticMarkup(<DiffResult report={report()} />);
        const owners = rowNames(markup, 'Owners that grew');
        expect(owners[0]).toBe('static field AuditTrail.Entries → Dictionary<long, AuditEntry> Growing');
        const indents = [...markup.matchAll(/padding-inline-start:([\d.]+)rem/g)].map((m) => Number(m[1]));
        expect(indents[0]).toBe(0);
        expect(indents.slice(1).every((indent) => indent > 0)).toBe(true);
    });

    it('says which dump was not compared and why, and warns when the dumps are of different processes', () => {
        const changed = report();
        Object.assign(changed, { sameProcess: false, status: 'partial' });
        Object.assign(changed.dumps[1] ?? {}, {
            compared: false,
            liveBytes: null,
            liveObjects: null,
            reasonCode: 'heap-not-in-dump',
            note: 'The dump holds no heap.',
        });
        for (const item of changed.types.items) {
            item.bytes[1] = null;
            item.counts[1] = null;
        }

        const text = wordsOf(renderToStaticMarkup(<DiffResult report={changed} />));
        expect(text).toContain('B shop-2.dmp : not compared. The dump holds no heap.');
        expect(text).toContain('not compared');
        expect(text).toContain('Different processes');
    });

    it('says why owners are missing', () => {
        const changed = report();
        Object.assign(changed, { owners: null });
        expect(wordsOf(renderToStaticMarkup(<DiffResult report={changed} />))).toContain('Owners were not measured in every compared dump');
    });

    it('shows names from the dumps as text, never as markup', () => {
        const changed = report();
        Object.assign(changed.verdict, { text: `${MARKUP} grew.` });
        Object.assign(changed.dumps[0]?.dump ?? {}, { path: `/dumps/${MARKUP}.dmp` });
        for (const item of changed.types.items) {
            item.type = MARKUP + item.type;
        }

        for (const owner of changed.owners?.items ?? []) {
            Object.assign(owner.root, { name: MARKUP });
            for (const step of owner.steps) {
                Object.assign(step, { type: MARKUP, field: MARKUP });
            }
        }

        const markup = renderToStaticMarkup(<DiffResult report={changed} />);
        expect(markup).not.toContain('<img');
        expect(wordsOf(markup)).toContain(`${MARKUP} grew.`);
    });
});

describe('the growth charts', () => {
    it('draw each type and chain that grew with its number of objects in every dump, and list the rest', () => {
        const markup = explored(<DiffResult report={report()} />);
        expect(charts(markup, 'Types that grew')).toEqual(['System.Byte[] 3015,6015,9015', 'Shop.Auditing.AuditEntry 3000,6000,9000']);
        // One chart per chain, its top's values, named from the root down to the chain's end, with the types on it that grew.
        expect(charts(markup, 'Owners that grew')).toEqual(['092af16a80b750c4 6003,12003,18003']);
        expect(wordsOf(markup)).toContain('The type on it that grew in the heap: AuditEntry +6,000 objects.');
        expect(wordsOf(markup)).toContain(
            'static field AuditTrail.Entries → Dictionary<long, AuditEntry> ._entries → Dictionary<long, AuditEntry>.Entry[] → AuditEntry ',
        );
        expect(markup).not.toContain('role="region" aria-label="Types that grew"');
        expect(rowNames(markup, 'Types that changed without growing')).not.toEqual([]);
        expect(markup).toContain('aria-label="A 3,015 objects, B 6,015 objects, C 9,015 objects"');
    });

    it('draw the bytes on request, and list everything as tables on request', () => {
        const sizes = explored(<DiffResult report={report()} />, { tab: 'compare', measure: 'bytes' });
        expect(charts(sizes, 'Types that grew')).toEqual(['System.Byte[] 3165018,6309018,9453018', 'Shop.Auditing.AuditEntry 96000,192000,288000']);
        expect(charts(sizes, 'Owners that grew')).toEqual(['092af16a80b750c4 3353500,6715860,10210660']);
        const tables = explored(<DiffResult report={report()} />, { tab: 'compare', changes: 'table' });
        expect(charts(tables, 'Types that grew')).toEqual([]);
        expect(rowNames(tables, 'Types that grew')).toHaveLength(2);
        expect(tables).not.toContain('aria-label="Draw"');
    });

    it('give the SOS commands to compare by hand in the expert view only', () => {
        expect(wordsOf(explored(<DiffResult report={report()} />))).not.toContain('dumpheap');
        setExpert(true);
        try {
            const text = wordsOf(explored(<DiffResult report={report()} />));
            expect(text).toContain(
                'The same in SOS (dotnet-dump analyze, or WinDbg with !), on each dump, to compare by hand: dumpheap -stat -live dumpheap -stat -live -type System.Byte[] dumpheap -stat -live -type Shop.Auditing.AuditEntry',
            );
        } finally {
            setExpert(false);
        }
    });

    it('give exact bytes in the expert view, as dumpheap -stat prints them, each number with its unit', () => {
        setExpert(true);
        try {
            const text = wordsOf(renderToStaticMarkup(<DiffResult report={report()} />));
            expect(text).toContain('A shop-1.dmp : 3,428,342 bytes live in 6,565 objects.');
            expect(text).toContain(
                'System.Byte[] Growing 3,165,018 bytes 3,015 objects 6,309,018 bytes 6,015 objects 9,453,018 bytes 9,015 objects +6,288,000 bytes +6,000 objects',
            );
        } finally {
            setExpert(false);
        }

        // The plain view rounds the bytes, and still says which number counts objects.
        expect(wordsOf(renderToStaticMarkup(<DiffResult report={report()} />))).toContain(
            'byte[] Growing 3.0 MiB 3,015 objects 6.0 MiB 6,015 objects 9.0 MiB 9,015 objects +6.0 MiB +6,000 objects',
        );
    });

    it('are only tables outside the views of a dump', () => {
        const markup = renderToStaticMarkup(<DiffResult report={report()} />);
        expect(markup).not.toContain('growth-chart');
        expect(markup).not.toContain('role="radiogroup"');
    });

    it('plot from zero, the dumps evenly apart, with a gap where a dump was not compared', () => {
        const plot = growthPlot([100, null, 400, 200]);
        expect(plot.top).toBe(400);
        expect(plot.points.map((p) => p.dump)).toEqual([0, 2, 3]);
        expect(plot.points.map((p) => p.y)).toEqual([plot.baseline - (plot.baseline - 18) / 4, 18, plot.baseline - (plot.baseline - 18) / 2]);
        const [a = 0, b = 0, c = 0, d = 0] = plot.xs;
        expect(b - a).toBeCloseTo(d - c);
        expect(plot.path.split(' ').map((step) => step[0])).toEqual(['M', 'M', 'L']);
        expect(growthPlot([0, 0]).points.every((p) => p.y === growthPlot([0, 0]).baseline)).toBe(true);
    });

    it('share one scale across a list, so that heights compare, and say every value and the change in both measures', () => {
        expect(growthPlot([100, 200], 400).top).toBe(400);
        expect(growthPlot([100, 200], 400).points.at(-1)?.y).toBe(growthPlot([100, 200, 400]).points[1]?.y);
        const counts = wordsOf(explored(<DiffResult report={report()} />));
        expect(counts).toContain('A 3,015 · B 6,015 · C 9,015 objects +6,000 objects , +6.0 MiB');
        expect(counts).toContain('A 3,000 · B 6,000 · C 9,000 objects +6,000 objects , +187.5 KiB');
        const sizes = wordsOf(explored(<DiffResult report={report()} />, { tab: 'compare', measure: 'bytes' }));
        expect(sizes).toContain('A 3.0 MiB · B 6.0 MiB · C 9.0 MiB +6.0 MiB , +6,000 objects');
        // AuditEntry's 187.5 KiB rise is a few pixels under System.Byte[]'s 9 MiB, so its chart has a scale of its own and says so.
        expect(sizes.match(/Drawn to its own scale, 0 to 281\.3 KiB: on the scale the other charts share, its rise would look flat\./g)).toHaveLength(1);
        const markup = explored(<DiffResult report={report()} />, { tab: 'compare', measure: 'bytes' });
        expect(markup.match(/class="growth-chart own-scale"/g)).toHaveLength(1);
        expect(markup).toContain('own scale: 281.3\u00a0KiB at the top</text>');
        expect(sizes).toContain("A type's bytes are its objects' own size");
        expect(counts).not.toContain("A type's bytes are its objects' own size");
        // The expert view gives the bytes exactly, as the tables do; the plot's own labels stay short.
        setExpert(true);
        try {
            const exact = explored(<DiffResult report={report()} />, { tab: 'compare', measure: 'bytes' });
            expect(wordsOf(exact)).toContain('A 3,165,018 · B 6,309,018 · C 9,453,018 bytes +6,288,000 bytes , +6,000 objects');
            expect(exact).toContain('own scale: 281.3\u00a0KiB at the top</text>');
            // The caption gives the scale in the form of the plot's own label.
            expect(wordsOf(exact)).toContain('Drawn to its own scale, 0 to 281.3\u00a0KiB');
            // The verdict's sizes are exact too, as the engine writes them for the expert view.
            expect(wordsOf(exact)).toContain(
                'compared: 6,857,160 bytes and 12,000 objects more. 2 types grew, 1 of them on its chain; the most, System.Byte[], by 6,288,000 bytes and 6,000 objects.',
            );
        } finally {
            setExpert(false);
        }
    });
});
