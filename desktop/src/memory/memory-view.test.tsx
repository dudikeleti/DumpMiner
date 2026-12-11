import { renderToStaticMarkup } from 'react-dom/server';
import { describe, expect, it } from 'vitest';
import type { MemoryReport, RetainedReport } from '../host/protocol';
import goldenMemory from '../../../tests/golden/0.2/memory-report.json';
import goldenRetained from '../../../tests/golden/0.2/retained-report.json';
import type { MemorySession, MemoryState } from './memory-session';
import { Composition, MemoryView, Owners } from './MemoryView';

const memory = () => structuredClone(goldenMemory) as unknown as MemoryReport;
const retained = () => structuredClone(goldenRetained) as unknown as RetainedReport;

const textOf = (markup: string): string =>
    markup
        .replace(/<[^>]*>/g, '')
        .replace(/&lt;/g, '<')
        .replace(/&gt;/g, '>')
        .replace(/&quot;/g, '"')
        .replace(/&#x27;/g, "'")
        .replace(/&amp;/g, '&');

const MARKUP = '<img src=x onerror=alert(1)>';

/** The categories of the outermost list of parts, in the order shown. */
const topLevelParts = (markup: string): string[] => {
    let depth = 0;
    const parts: string[] = [];
    for (const [tag, category] of markup.matchAll(/<ul\b|<\/ul>|<li class="part ([^"]+)"/g)) {
        if (tag === '</ul>') {
            depth--;
        } else if (tag.startsWith('<ul')) {
            depth++;
        } else if (depth === 1 && category !== undefined) {
            parts.push(category);
        }
    }

    return parts;
};

describe('Composition', () => {
    it('gives the total and the largest part, and lists the parts largest first', () => {
        const markup = renderToStaticMarkup(<Composition report={memory()} />);
        expect(textOf(markup)).toContain('The process had 371.8 MiB committed. The largest part: Native memory nothing else accounts for, 260.4 MiB (70%).');
        expect(topLevelParts(markup)).toEqual(['native-unclaimed', 'images', 'stacks', 'runtime', 'managed-heap', 'mapped-files']);
    });

    it('says how much of the native memory holds data', () => {
        expect(textOf(renderToStaticMarkup(<Composition report={memory()} />))).toContain('257.8 MiB of it holds data.');
    });

    it('says what could not be measured, and why', () => {
        const report = memory();
        Object.assign(report, { status: 'partial', reasonCode: 'memory-map-not-in-dump', note: `${MARKUP} note` });
        const stacks = report.categories.find((c) => c.category === 'stacks');
        if (stacks === undefined) {
            throw new Error('The golden memory report changed: it has no stacks.');
        }

        Object.assign(stacks, { bytes: null });
        Object.assign(report.totals, { committedBytes: null });
        const markup = renderToStaticMarkup(<Composition report={report} />);
        expect(textOf(markup)).toContain('Partly measured');
        expect(textOf(markup)).toContain('The parts that could be measured add up to');
        expect(textOf(markup)).not.toContain('committed');
        expect(textOf(markup)).toContain('Not measured: Thread stacks.');
        expect(markup).not.toContain('<img');
    });

    it('says nothing was measured, once, when no part could be', () => {
        const report = memory();
        const note = "The dump leaves out the process's private memory, such as the managed heap, so nothing can be measured.";
        Object.assign(report, { status: 'partial', reasonCode: 'memory-not-in-dump', note });
        for (const category of report.categories) {
            Object.assign(category, { bytes: null });
        }

        Object.assign(report.totals, { committedBytes: null });
        const text = textOf(renderToStaticMarkup(<Composition report={report} />));
        expect(text).toContain('No part of the memory could be measured.');
        expect(text).not.toContain('add up to');
        // The note starts with what the reason code says, so the reason is not repeated before it.
        expect(text).toContain(`Not measured: ${note}`);
    });
});

describe('Owners', () => {
    it('names the root that keeps the most alive, and its share of the live heap', () => {
        expect(textOf(renderToStaticMarkup(<Owners report={retained()} />))).toContain(
            'The static field AuditTrail.Entries keeps 9.7 MiB alive: 99.3% of the 9.8 MiB in 18,566 live objects.',
        );
    });

    it('puts each owner under the owner that holds it', () => {
        const markup = renderToStaticMarkup(<Owners report={retained()} />);
        const indents = [...markup.matchAll(/<li class="owner" style="padding-inline-start:([\d.]+)rem"/g)].map((m) => Number(m[1]));
        expect(indents).toEqual([0, 1.25, 2.5]);
    });

    it('says which owners are left out', () => {
        expect(textOf(renderToStaticMarkup(<Owners report={retained()} />))).toContain(
            'Owners that keep less than 1.0 MiB alive are not listed, nor any past the first 3.',
        );
    });

    it('says that the bottom of a chain is what the memory is made of, not why it stays', () => {
        const text = textOf(renderToStaticMarkup(<Owners report={retained()} />));
        expect(text).toContain('Each row keeps the rows under it alive.');
    });

    it('says why nothing was measured when the heap could not be read', () => {
        const report = retained();
        Object.assign(report, { status: 'failed', reasonCode: 'no-runtime', heap: null, roots: null, owners: null });
        const text = textOf(renderToStaticMarkup(<Owners report={report} />));
        expect(text).toContain('Not measured: DumpMiner could not read the .NET runtime in the dump.');
        expect(text).not.toContain('alive:');
    });

    it('shows names from the dump as text, never as markup', () => {
        const report = retained();
        for (const owner of report.owners?.items ?? []) {
            Object.assign(owner.root, { name: MARKUP + (owner.root.name ?? '') });
            for (const step of owner.steps) {
                Object.assign(step, { type: MARKUP + step.type, field: step.field === null ? null : MARKUP + step.field });
            }
        }

        const markup = renderToStaticMarkup(<Owners report={report} />);
        expect(markup).not.toContain('<img');
        expect(textOf(markup)).toContain(MARKUP);
    });
});

describe('MemoryView', () => {
    const view = (state: Partial<MemoryState>) => {
        const snapshot: MemoryState = { phase: 'done', composition: null, compositionError: null, retained: null, retainedError: null, ...state };
        const session = { subscribe: () => () => undefined, getSnapshot: () => snapshot, stop: () => undefined } as unknown as MemorySession;
        return renderToStaticMarkup(<MemoryView session={session} />);
    };

    it('offers a stop while it measures', () => {
        const markup = view({ phase: 'owners', composition: memory() });
        expect(textOf(markup)).toContain('Measuring what keeps the objects alive');
        expect(textOf(markup)).toContain('Stop measuring');
        expect(textOf(markup)).toContain('Where the memory goes');
    });

    it('shows a part that failed next to the part that was measured, and does not call the whole measured', () => {
        const markup = view({ compositionError: { message: `${MARKUP} The dump has no memory map.`, hint: 'Write a full dump.' }, retained: retained() });
        const text = textOf(markup);
        expect(text).toContain('Done: part of it could not be measured.');
        expect(text).not.toContain('Measured.');
        expect(text).not.toContain('Stop measuring');
        expect(text).toContain('Where the memory goes could not be measured. <img src=x onerror=alert(1)> The dump has no memory map.');
        expect(text).toContain('Write a full dump.');
        expect(text).toContain('alive: 99.3%');
        expect(markup).not.toContain('<img');
    });

    it('does not call a run measured when it measured nothing', () => {
        const composition = memory();
        for (const category of composition.categories) {
            Object.assign(category, { bytes: null });
        }

        const owners = retained();
        Object.assign(owners, { status: 'failed', reasonCode: 'no-runtime', heap: null, roots: null, owners: null });
        const text = textOf(view({ composition, retained: owners }));
        expect(text).toContain('Done: none of it could be measured.');
        expect(text).not.toContain('Measured.');
    });
});
