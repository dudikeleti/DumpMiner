import { renderToStaticMarkup } from 'react-dom/server';
import { describe, expect, it } from 'vitest';
import type { DiffReport } from '../host/protocol';
import golden from '../../../tests/golden/0.2/diff-report.json';
import { when } from '../report/format';
import { DiffResult } from './CompareView';

const report = () => structuredClone(golden) as unknown as DiffReport;

const textOf = (markup: string): string =>
    markup
        .replace(/<[^>]*>/g, ' ')
        .replace(/&lt;/g, '<')
        .replace(/&gt;/g, '>')
        .replace(/&quot;/g, '"')
        .replace(/&#x27;/g, "'")
        .replace(/&amp;/g, '&')
        .replace(/\s+/g, ' ');

/** The first cell of each row of the table the region of this name holds. */
const rowNames = (markup: string, region: string): string[] => {
    const start = markup.indexOf(`aria-label="${region}"`);
    if (start < 0) {
        return [];
    }

    const table = markup.slice(start, markup.indexOf('</table>', start));
    return [...table.matchAll(/<th scope="row">(.*?)<\/th>/g)].map((m) => textOf(m[1] ?? '').trim());
};

const MARKUP = '<img src=x onerror=alert(1)>';

describe('DiffResult', () => {
    it('leads with the verdict, unchanged, and gives each dump its letter and live heap', () => {
        const text = textOf(renderToStaticMarkup(<DiffResult report={report()} />));
        expect(text).toContain(golden.verdict.text);
        expect(text).toContain('A shop-1.dmp : 3.3 MiB live in 6,565 objects.');
        expect(text).toContain('C shop-3.dmp : 9.8 MiB live in 18,566 objects.');
        expect(text).not.toContain('Different processes');
        expect(text).not.toContain('written');
    });

    it('says when each dump was written, where the dump records it', () => {
        const timed = report();
        const at = '2026-12-11T05:12:30+00:00';
        Object.assign(timed.dumps[0]?.dump ?? {}, { capturedAt: at });
        const text = textOf(renderToStaticMarkup(<DiffResult report={timed} />));
        expect(text).toContain(`A shop-1.dmp (written ${when(at)}) : 3.3 MiB live in 6,565 objects.`);
        expect(text).toContain('B shop-2.dmp :');
    });

    it('lists what grew first, folds what only changed, and says how many the report left out', () => {
        const markup = renderToStaticMarkup(<DiffResult report={report()} />);
        expect(rowNames(markup, 'Types that grew')).toEqual(['System.Byte[] Growing', 'Auditing.AuditEntry Growing']);
        expect(rowNames(markup, 'Types that changed without growing')).toEqual(['Generic.Dictionary<System.Int64, Shop.Auditing.AuditEntry>+Entry[]']);
        expect(textOf(markup)).toContain('1 more type changed without growing in every interval');
        expect(textOf(markup)).toContain('Only the first 3 of 5 changed types are listed.');
        expect(textOf(markup)).toContain('Only the first 3 of 8 changed owners are listed.');
        expect(textOf(markup)).toContain('+6.0 MiB +6,000 objects');
    });

    it('names the root of each top owner and puts an owner under the owner that holds it', () => {
        const markup = renderToStaticMarkup(<DiffResult report={report()} />);
        const owners = rowNames(markup, 'Owners that grew');
        expect(owners[0]).toBe('static field AuditTrail.Entries → Generic.Dictionary<System.Int64, Shop.Auditing.AuditEntry> Growing');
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

        const text = textOf(renderToStaticMarkup(<DiffResult report={changed} />));
        expect(text).toContain('B shop-2.dmp : not compared. The dump holds no heap.');
        expect(text).toContain('not compared');
        expect(text).toContain('Different processes');
    });

    it('says why owners are missing', () => {
        const changed = report();
        Object.assign(changed, { owners: null });
        expect(textOf(renderToStaticMarkup(<DiffResult report={changed} />))).toContain('Owners were not measured in every compared dump');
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
        expect(textOf(markup)).toContain(`${MARKUP} grew.`);
    });
});
