import { renderToStaticMarkup } from 'react-dom/server';
import { describe, expect, it } from 'vitest';
import type { AnalysisReport, RuleCatalog } from '../host/protocol';
import golden from '../../../tests/golden/0.2/analysis-report.json';
import goldenCatalog from '../../../tests/golden/0.2/rule-catalog.json';
import { EvidenceBody } from './Evidence';
import { Report } from './Report';

const catalog = goldenCatalog as unknown as RuleCatalog;
const sample = () => structuredClone(golden) as unknown as AnalysisReport;

/** The text a page shows for some markup: its tags dropped and its entities read. */
const textOf = (markup: string): string =>
    markup
        .replace(/<[^>]*>/g, '')
        .replace(/&lt;/g, '<')
        .replace(/&gt;/g, '>')
        .replace(/&quot;/g, '"')
        .replace(/&#x27;/g, "'")
        .replace(/&amp;/g, '&');

// Text from a dump is the program's own text, and may hold anything, markup included.
const MARKUP = '<img src=x onerror=alert(1)>';
const FREE_TEXT = new Set(['title', 'name', 'module', 'type', 'field', 'message', 'operationName']);

function withMarkup(report: AnalysisReport): AnalysisReport {
    const lead = report.findings[0];
    const argument = lead?.message.arguments[1];
    if (lead === undefined || argument === undefined) {
        throw new Error('The golden report changed: its lead finding has no second argument.');
    }

    const text = lead.message.text.replace(argument.text, MARKUP + argument.text);
    Object.assign(argument, { text: MARKUP + argument.text });
    Object.assign(lead.message, { text });
    Object.assign(report.verdict, { text });
    for (const run of report.rules) {
        Object.assign(run, { title: MARKUP + run.title, message: MARKUP });
    }

    const mark = (value: unknown): void => {
        if (Array.isArray(value)) {
            value.forEach(mark);
        } else if (value !== null && typeof value === 'object') {
            for (const [key, inner] of Object.entries(value)) {
                if (typeof inner === 'string' && FREE_TEXT.has(key)) {
                    (value as Record<string, unknown>)[key] = MARKUP + inner;
                } else {
                    mark(inner);
                }
            }
        }
    };
    mark(report.evidence);
    return report;
}

describe('Report', () => {
    it('shows the verdict sentence exactly as the report has it', () => {
        const report = sample();
        const markup = renderToStaticMarkup(<Report report={report} catalog={catalog} />);
        const sentence = /<p class="sentence">([\s\S]*?)<\/p>/.exec(markup)?.[1] ?? '';
        expect(textOf(sentence)).toBe(report.verdict.text);
    });

    it('makes the lead finding words that cite evidence into claims', () => {
        const markup = renderToStaticMarkup(<Report report={sample()} catalog={catalog} />);
        const claims = [...markup.matchAll(/<span class="claim" role="button" tabindex="0">([^<]*)<\/span>/g)].map((m) => m[1]);
        expect(claims).toEqual(['4 and 5', 'Shop.Account']);
    });

    it('says a partial report may miss problems and lists the checks that could not decide', () => {
        const text = textOf(renderToStaticMarkup(<Report report={sample()} catalog={catalog} />));
        expect(text).toContain('Diagnosed, partly checked');
        expect(text).toContain('Partial: 4 of the 8 checks could not finish or decide.');
        expect(text).toContain('Not ruled out');
        expect(text).toContain('Ruled out 1 of 8 checks');
    });

    it('shows text from the dump as text, never as markup', () => {
        const report = withMarkup(sample());
        const markup = renderToStaticMarkup(<Report report={report} catalog={catalog} />);
        expect(markup).not.toContain('<img');
        expect(textOf(markup)).toContain(MARKUP);
        expect(textOf(/<p class="sentence">([\s\S]*?)<\/p>/.exec(markup)?.[1] ?? '')).toBe(report.verdict.text);
    });

    it.each(Object.entries(withMarkup(sample()).evidence))('shows evidence %s from the dump as text', (_id, evidence) => {
        const markup = renderToStaticMarkup(<EvidenceBody evidence={evidence} />);
        expect(markup).not.toContain('<img');
        // A GC state holds numbers and generations only.
        expect(textOf(markup).includes(MARKUP)).toBe(evidence.kind !== 'gc-state');
    });
});
