import { renderToStaticMarkup } from 'react-dom/server';
import type { ReactNode } from 'react';
import { describe, expect, it, vi } from 'vitest';
import type { MemoryReport, RetainedReport } from '../host/protocol';
import goldenMemory from '../../../tests/golden/1.3/memory-report.json';
import goldenRetained from '../../../tests/golden/1.3/retained-report.json';
import { ExploreContext, PlaceContext } from '../explore/context';
import type { Place } from '../explore/places';
import type { MemorySession, MemoryState } from './memory-session';
import { Composition, MemoryView, Owners } from './MemoryView';
import { setExpert } from '../app/expert';
import { textOf } from '../testing/text';

const memory = () => structuredClone(goldenMemory) as unknown as MemoryReport;
const retained = () => structuredClone(goldenRetained) as unknown as RetainedReport;

const MARKUP = '<img src=x onerror=alert(1)>';

/** The categories of the outermost list of parts, in the order shown. */
const topLevelParts = (markup: string): string[] => {
    let depth = 0;
    const parts: string[] = [];
    for (const [tag, category] of markup.matchAll(/<ul\b|<\/ul>|<li class="part ([^" ]+)[^"]*"/g)) {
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
        expect(textOf(markup)).toContain(
            'The process had 371.8\u00a0MiB committed. The largest part: Native memory nothing else accounts for, 260.4\u00a0MiB (70%).',
        );
        expect(topLevelParts(markup)).toEqual(['native-unclaimed', 'images', 'stacks', 'runtime', 'managed-heap', 'mapped-files']);
    });

    it('says that the stacks count every thread, native ones too, each of its own size, and that a Linux stack counts in full', () => {
        const text = textOf(renderToStaticMarkup(<Composition report={memory()} />));
        // Threads have stacks of different sizes, so no size per thread is given: an average would be a size no thread has.
        expect(text).toContain(
            'Each thread has its own size, which the program or the runtime chose when the thread started, so this total does not tell what one thread costs.',
        );
        expect(text).not.toMatch(/ each\. It counts/);
        expect(text).toContain('It counts every thread of the process, native ones too, where the Report counts the 3 threads .NET knows.');
        expect(text).toContain('On Linux a stack counts in full');
        const windows = memory();
        windows.dump.os = 'windows';
        expect(textOf(renderToStaticMarkup(<Composition report={windows} />))).not.toContain('On Linux');
    });

    it('in the expert view, lists every category as the report stores it, to the byte, with the SOS commands that show the same', () => {
        expect(renderToStaticMarkup(<Composition report={memory()} />)).not.toContain('As the report stores it');
        setExpert(true);
        try {
            const text = textOf(renderToStaticMarkup(<Composition report={memory()} />));
            expect(text).toContain("Read from the dump's elf-core: committed 389,849,088\u00a0bytes, private 327,614,464, reserved –, resident –.");
            // The share's private memory leaves out the native pages that hold no data, so the sentence names both bases.
            expect(text).toContain(
                'DM0200 counts 270,348,288\u00a0bytes of native memory, 83% of 324,935,680\u00a0bytes of private memory: the private 327,614,464 less the 2,678,784\u00a0bytes of native pages that hold no data or that the dump lacks, which it leaves out of the native memory too.',
            );
            expect(text).toContain('Native memory nothing else accounts for native-unclaimed273,027,072––270,348,2880');
            expect(text).toContain('└▸ .NET assemblies managed-images');
            expect(text).toContain('maddress -summaryeeheap -gc');
        } finally {
            setExpert(false);
        }
    });

    it('in the expert view, names each category as the plain view does, with its ID, and says what each column holds', () => {
        setExpert(true);
        try {
            const markup = renderToStaticMarkup(<Composition report={memory()} />);
            // Each name is a button that shows its explanation under its row; none is open at first.
            const buttons = [
                ...markup.matchAll(
                    /<button class="react-aria-Button link toggle"[^>]*aria-expanded="false"[^>]*><span class="twisty" aria-hidden="true">▸<\/span> ([^<]+)<\/button> <span class="mono mute nowrap">([a-z0-9-]+)<\/span>/g,
                ),
            ];
            expect(buttons.map(([, label, id]) => `${id ?? ''}: ${label ?? ''}`)).toContain('native-unclaimed: Native memory nothing else accounts for');
            expect(buttons).toHaveLength(memory().categories.reduce((sum, c) => sum + 1 + c.children.length, 0));
            expect(markup).not.toContain('category-help');
            const text = textOf(markup);
            expect(text).toContain(
                "Each byte counts once, in the first category that claims it, in this order: the GC's memory, the runtime's heaps, thread stacks, images, mapped files; native memory nothing else accounts for is what is left.",
            );
            expect(text).toContain('Count: the threads of the stacks, the modules of the images.');
            expect(text).toContain('Free: of the bytes of the managed heap and its parts, the free space between objects, as gcheapstat prints it.');
            expect(text).toContain('Written: of the native memory nothing else accounts for, the bytes in pages that hold data.');
            expect(text).toContain('Missing: of the same, the bytes in pages the dump lacks, which may or may not hold data.');
        } finally {
            setExpert(false);
        }
    });

    it('says how much of the native memory holds data, and the share of the private memory the Report gives it', () => {
        // Linux charges only the pages that hold data, and the Report counts those: its 83% is of the private memory, the list's 70% of the committed.
        expect(textOf(renderToStaticMarkup(<Composition report={memory()} />))).toContain(
            '257.8\u00a0MiB of it holds data. The Report counts that part: 83% of 309.9\u00a0MiB of private memory, which, like the 257.8\u00a0MiB, leaves out native pages that hold no data. The 70% above is of all the memory the process committed. A native leak',
        );
        // Windows charges every committed page, and the Report counts them all.
        const windows = memory();
        const native = windows.categories.find((c) => c.category === 'native-unclaimed');
        if (native === undefined || native.bytes === null) {
            throw new Error('The golden memory report changed: it has no native memory.');
        }

        Object.assign(windows, { source: 'minidump-memory-info', nativeShare: { nativeBytes: native.bytes, privateBytes: 327_614_464, percent: 83 } });
        expect(textOf(renderToStaticMarkup(<Composition report={windows} />))).toContain(
            '257.8\u00a0MiB of it holds data. The Report counts all of it: 83% of 312.4\u00a0MiB of private memory. The 70% above is of all the memory the process committed.',
        );
        // The share comes from the engine, never from a formula of the page's own.
        Object.assign(windows, { nativeShare: null });
        const without = textOf(renderToStaticMarkup(<Composition report={windows} />));
        expect(without).toContain('257.8\u00a0MiB of it holds data. A native leak');
        expect(without).not.toContain('The Report counts');
    });

    it('says what could not be measured, and why', () => {
        const report = memory();
        Object.assign(report, { status: 'partial', reasonCode: 'memory-map-not-in-dump', note: `${MARKUP} note`, nativeShare: null });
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

    it('leaves saying that nothing was measured to the status, when no part could be', () => {
        const report = memory();
        const note = "The dump leaves out the process's private memory, such as the managed heap, so nothing can be measured.";
        Object.assign(report, { status: 'partial', reasonCode: 'memory-not-in-dump', note });
        for (const category of report.categories) {
            Object.assign(category, { bytes: null });
            for (const part of category.children) {
                Object.assign(part, { bytes: null });
            }
        }

        Object.assign(report.totals, { committedBytes: null });
        const text = textOf(renderToStaticMarkup(<Composition report={report} />));
        expect(text).not.toContain('could be measured');
        expect(text).not.toContain('add up to');
        // The note starts with what the reason code says, so the reason is not repeated before it.
        expect(text).toContain(`Not measured: ${note}`);
    });

    it('names the parts a minidump measures, the generations from the runtime, instead of saying nothing was measured', () => {
        const report = memory();
        Object.assign(report, { status: 'partial', reasonCode: 'memory-not-in-dump', note: null });
        for (const category of report.categories) {
            Object.assign(category, { bytes: null });
            for (const part of category.children) {
                Object.assign(part, { bytes: category.category === 'managed-heap' ? part.bytes : null });
            }
        }

        Object.assign(report.totals, { committedBytes: null });
        const markup = renderToStaticMarkup(<Composition report={report} />);
        expect(textOf(markup)).toContain('Only these parts of the managed heap could be measured:');
        // One line each, largest first, the empty ones too, called empty: a generation measured at nothing was measured.
        expect(
            [...markup.matchAll(/<ul class="plain measured-parts">(.*?)<\/ul>/g)].flatMap(([, list]) =>
                [...(list ?? '').matchAll(/<li>(.*?)<\/li>/g)].map(([, item]) => item),
            ),
        ).toEqual([
            'The GC&#x27;s own structures: 120.0\u00a0KiB',
            'Generation 0: 103.2\u00a0KiB',
            'Committed for new objects: 101.3\u00a0KiB',
            'Frozen objects, such as string literals: 63.5\u00a0KiB',
            'GC handles: 8.0\u00a0KiB',
            'Pinned objects: 8.0\u00a0KiB',
            'Generation 1: empty',
            'Generation 2: empty',
            'Large objects: empty',
            'Free regions the GC keeps: empty',
        ]);
        expect(textOf(markup)).toContain('Partly measured:');
        // The heap's parts are listed, so the heap is not said to be unmeasured as a whole.
        expect(textOf(markup)).not.toContain('.NET objects (the managed heap)');
        expect(textOf(markup)).not.toContain('No part');
        // What was not measured of the heap is its objects: its parts were, as the list has just said.
        expect(textOf(markup)).toContain(
            'Not measured: Native memory nothing else accounts for; Loaded modules; Thread stacks; The .NET runtime; The objects of the managed heap; Mapped files.',
        );
        setExpert(true);
        try {
            expect(textOf(renderToStaticMarkup(<Composition report={report} />))).toContain('Generation 0: 105,672\u00a0bytes');
        } finally {
            setExpert(false);
        }
    });
});

/** Renders inside the views of a dump, at a place of the memory view. */
const explored = (node: ReactNode, place: Place = { tab: 'memory' }): string =>
    renderToStaticMarkup(
        <ExploreContext value={{ go: vi.fn(), replace: vi.fn(), session: null, dumpPath: '' }}>
            <PlaceContext value={place}>{node}</PlaceContext>
        </ExploreContext>,
    );

describe('the graphs of the memory view', () => {
    it('draws the parts as one bar in the order of the list below it, largest first, each part in its color in the bar, the legend and the list', () => {
        const markup = renderToStaticMarkup(<Composition report={memory()} />);
        const order = ['native-unclaimed', 'images', 'stacks', 'runtime', 'managed-heap', 'mapped-files'];
        expect([...markup.matchAll(/data-category="([^"]+)"/g)].map((m) => m[1])).toEqual(order);
        expect(markup).toContain('aria-label="The parts of the memory: Native memory nothing else accounts for, 260.4\u00a0MiB (70%); ');
        expect(markup).toContain('data-bytes="273027072" title="Native memory nothing else accounts for: 260.4\u00a0MiB (70%)"');
        expect(topLevelParts(markup)).toEqual(order);
        // The slot of a part is its color, the same in the bar's block, the legend's swatch and the list's row.
        const slots = { 'managed-heap': 1, runtime: 2, stacks: 3, images: 4, 'native-unclaimed': 5, 'mapped-files': 6 } as const;
        for (const [part, slot] of Object.entries(slots)) {
            expect(markup).toContain(`class="segment slot-${String(slot)}" data-category="${part}"`);
            expect(markup).toContain(`<li class="part ${part} slot-${String(slot)}">`);
        }

        expect([...markup.matchAll(/<span class="swatch slot-(\d)"( aria-hidden="true")?><\/span>/g)].map((m) => Number(m[1]))).toEqual([
            ...order.map((part) => slots[part as keyof typeof slots]),
            ...order.map((part) => slots[part as keyof typeof slots]),
        ]);
    });

    it('draws what keeps the objects alive as a treemap in the views of a dump, and lists it on request', () => {
        const drawn = explored(<Owners report={retained()} />);
        expect(drawn).toContain('data-graph="owners"');
        expect([...drawn.matchAll(/data-key="([^"]+)" data-parent="([^"]*)" data-bytes="(\d+)"/g)].map((m) => [m[1], m[2], Number(m[3])])).toEqual([
            ['092af16a80b750c4', '', 10210660],
            ['48b922710edcdf2c', '092af16a80b750c4', 10140480],
            ['a347159348721205', '48b922710edcdf2c', 9720000],
            // Beside the owner it holds, each holder's own objects and what owners not listed keep alive through it.
            ['48b922710edcdf2c/own', '48b922710edcdf2c', 10140480 - 9720000],
            ['092af16a80b750c4/unlisted', '092af16a80b750c4', 10210660 - 10140480 - 80],
            ['092af16a80b750c4/own', '092af16a80b750c4', 80],
            ['rest', '', 10285954 - 18518 - 10210660],
            ['shared', '', 18518],
        ]);
        expect(drawn).not.toContain('class="owner"');
        expect(drawn).toContain('AuditEntry: 9.3\u00a0MiB, 94% of the live heap · 9,000 objects"');
        expect(textOf(drawn)).toContain('The static field AuditTrail.Entries keeps 9.7\u00a0MiB alive');

        const listed = explored(<Owners report={retained()} />, { tab: 'memory', owners: 'list' });
        expect(listed).not.toContain('data-graph="owners"');
        expect([...listed.matchAll(/<li class="owner"/g)]).toHaveLength(3);
    });

    it('only lists the owners outside the views of a dump', () => {
        const markup = renderToStaticMarkup(<Owners report={retained()} />);
        expect(markup).not.toContain('data-graph="owners"');
        expect(markup).not.toContain('role="radiogroup"');
    });
});

describe('Owners', () => {
    it('says so when several roots together, and none of them alone, keep the most alive', () => {
        const report = retained();
        const items = (report.owners?.items ?? []).map((owner) => ({ ...owner, root: { kind: 'multiple', name: null } }));
        Object.assign(report, { heap: { ...report.heap, sharedBytes: items[0]?.retainedBytes }, owners: { ...report.owners, items } });
        const text = textOf(renderToStaticMarkup(<Owners report={report} />));
        expect(text).toContain('Several roots together keep 9.7\u00a0MiB alive: 99.3% of the 9.8\u00a0MiB in 18,566 live objects.');
        expect(text).toContain('9.7\u00a0MiB is kept alive only by several roots together, so letting go of one of them frees none of it.');
    });

    it('names the root that keeps the most alive, and its share of the live heap', () => {
        expect(textOf(renderToStaticMarkup(<Owners report={retained()} />))).toContain(
            'The static field AuditTrail.Entries keeps 9.7\u00a0MiB alive: 99.3% of the 9.8\u00a0MiB in 18,566 live objects.',
        );
        // Exact in the expert view, as SOS prints sizes.
        setExpert(true);
        try {
            expect(textOf(renderToStaticMarkup(<Owners report={retained()} />))).toMatch(
                /The static field Shop\.Auditing\.AuditTrail\.Entries keeps [\d,]+\u00a0bytes alive: 99\.3% of the [\d,]+\u00a0bytes in 18,566 live objects\./,
            );
        } finally {
            setExpert(false);
        }
    });

    it('names the finalization queue once, though its name only says its kind', () => {
        const report = retained();
        for (const owner of report.owners?.items ?? []) {
            Object.assign(owner, { root: { kind: 'finalizer-queue', name: 'finalization queue' } });
        }

        const text = textOf(renderToStaticMarkup(<Owners report={report} />));
        expect(text).toContain('The finalization queue keeps 9.7\u00a0MiB alive');
        expect(text).not.toContain('finalization queue finalization queue');
    });

    it('says what each size of the heap counts, and why a check of the Report says at least', () => {
        const alone = textOf(renderToStaticMarkup(<Owners report={retained()} />));
        expect(alone).toContain('Sizes of the heap count different things: the live objects, 9.8\u00a0MiB, are those still in use. An owner');
        expect(alone).toContain('Where a check of the Report says “at least”, it counts only objects that a single reference holds');
        const composition = memory();
        Object.assign(composition.categories.find((c) => c.category === 'managed-heap') ?? {}, { bytes: 12 * 1024 * 1024 });
        expect(textOf(renderToStaticMarkup(<Owners report={retained()} composition={composition} />))).toContain(
            'the live objects, 9.8\u00a0MiB, are those still in use; the GC holds 12.0\u00a0MiB, with objects it has not freed yet, free space and its own tables.',
        );
    });

    it('puts each owner under the owner that holds it', () => {
        const markup = renderToStaticMarkup(<Owners report={retained()} />);
        const indents = [...markup.matchAll(/<li class="owner" style="padding-inline-start:calc\((\d+) \* min\(1\.25rem, 40% \/ (\d+)\)\)"/g)];
        expect(indents.map(([, level, deepest]) => [level, deepest])).toEqual([
            ['0', '2'],
            ['1', '2'],
            ['2', '2'],
        ]);
    });

    it("in the expert view, gives each owner's signature and its own objects' size, and what SOS has for owners", () => {
        expect(textOf(renderToStaticMarkup(<Owners report={retained()} />))).not.toContain('its own objects');
        setExpert(true);
        try {
            const text = textOf(renderToStaticMarkup(<Owners report={retained()} />));
            expect(text).toContain('092af16a80b750c4 · its own objects: 80\u00a0bytes');
            expect(text).toContain('dumpheap -stat -liveSOS has no view of what each owner keeps alive.');
            expect(text).toContain('do not follow thread-static fields: an object that only a thread-static field keeps alive is live here and dead to SOS');
        } finally {
            setExpert(false);
        }
    });

    it('says which owners are left out', () => {
        expect(textOf(renderToStaticMarkup(<Owners report={retained()} />))).toContain(
            'Owners that keep less than 1.0\u00a0MiB alive are not listed, nor any past the first 3.',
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
        expect(text).toContain('Part of it could not be measured.');
        expect(text).not.toContain('Measured.');
        expect(text).not.toContain('Stop measuring');
        expect(text).toContain('Where the memory goes could not be measured. <img src=x onerror=alert(1)> The dump has no memory map.');
        expect(text).toContain('Write a full dump.');
        expect(text).toContain('alive: 99.3%');
        expect(markup).not.toContain('<img');
    });

    it('calls a run partly measured when a report left a part out, as on a minidump', () => {
        const composition = memory();
        Object.assign(composition, { status: 'partial', reasonCode: 'memory-not-in-dump', note: null });
        const owners = retained();
        Object.assign(owners, { status: 'partial', reasonCode: 'heap-not-in-dump', heap: null, roots: null, owners: null });
        expect(textOf(view({ composition, retained: owners }))).toContain('Partly measured.');
        expect(textOf(view({ composition: memory(), retained: owners }))).toContain('Partly measured.');
        expect(textOf(view({ composition: memory(), retained: retained() }))).toContain('Measured.');
        expect(textOf(view({ composition: memory(), retained: retained() }))).not.toContain('Partly');
    });

    it('does not call a run measured when it measured nothing', () => {
        const composition = memory();
        for (const category of composition.categories) {
            Object.assign(category, { bytes: null });
            for (const part of category.children) {
                Object.assign(part, { bytes: null });
            }
        }

        const owners = retained();
        Object.assign(owners, { status: 'failed', reasonCode: 'no-runtime', heap: null, roots: null, owners: null });
        const text = textOf(view({ composition, retained: owners }));
        expect(text).toContain('Nothing could be measured.');
        // Once: the composition does not say it again.
        expect(text).not.toContain('No part of the memory');
        expect(text).not.toContain('Done');
        expect(text).not.toContain('Measured.');
    });
});
