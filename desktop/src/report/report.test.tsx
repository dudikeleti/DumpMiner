import { readFileSync } from 'node:fs';
import { renderToStaticMarkup } from 'react-dom/server';
import { describe, expect, it } from 'vitest';
import type { AnalysisReport, Finding, RuleCatalog, RuleRun } from '../host/protocol';
import { DEFAULT_OPTIONS } from '../app/analysis-options';
import { setExpert } from '../app/expert';
import { withoutCulprit } from './AnalyseAgain';
import { FULL_DUMP } from './reasons';
import golden from '../../../tests/golden/1.3/analysis-report.json';
import goldenCatalog from '../../../tests/golden/1.3/rule-catalog.json';
import { checkSentences } from '../app/labels';
import { EvidenceBody, evidenceTitle, RestOfFinding } from './Evidence';
import { csharpNames, ruleGloss, when } from './format';
import { findingText, Message, Report, runText } from './Report';
import { textOf } from '../testing/text';

const catalog = goldenCatalog as unknown as RuleCatalog;
const sample = () => structuredClone(golden) as unknown as AnalysisReport;

/** The text a page shows for some markup: its tags dropped and its entities read. */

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

    it("sets the sentences after the lead's below the headline, never inside its line", () => {
        const report = sample();
        const lead = report.findings.find((finding) => finding.id === report.verdict.findingIds[0]);
        const split = (text: string) => {
            Object.assign(report.verdict, { text });
            const markup = renderToStaticMarkup(<Report report={report} catalog={catalog} />);
            return [textOf(/<p class="sentence">([\s\S]*?)<\/p>/.exec(markup)?.[1] ?? ''), textOf(/<p class="detail">([\s\S]*?)<\/p>/.exec(markup)?.[1] ?? '')];
        };
        const words = lead?.message.text ?? '';
        expect(words.endsWith('.')).toBe(true);
        expect(split(`Likely cause, not proven: ${words} One dump shows one moment. Take another.`)).toEqual([
            `Likely cause, not proven: ${words}`,
            'One dump shows one moment. Take another.',
        ]);

        // Words that do not end their sentence keep its end in the headline.
        Object.assign(lead?.message ?? {}, { text: words.slice(0, -1) });
        expect(split(`${words.slice(0, -1)}, which keeps 80 MiB alive. One dump shows one moment.`)).toEqual([
            `${words.slice(0, -1)}, which keeps 80 MiB alive.`,
            'One dump shows one moment.',
        ]);
    });

    it('names the app and says when the dump was written, where the dump records them', () => {
        const summary = (report: AnalysisReport): string =>
            textOf(/<p class="summary[^"]*">(.*?)<\/p>/.exec(renderToStaticMarkup(<Report report={report} catalog={catalog} />))?.[1] ?? '');
        expect(summary(sample())).toMatch(/^app Shop · linux X64 · /);
        // The heap's size says what it counts, apart from the live objects of the Heap tab and the memory of the Memory tab.
        expect(summary(sample())).toMatch(/ · whole heap read: [\d.]+\u00a0[KMG]iB of allocated heap space · /);

        const at = '2026-12-11T05:12:30+00:00';
        const windows = sample();
        Object.assign(windows.dump, { capturedAt: at, entryAssembly: null });
        expect(summary(windows).startsWith(`written ${when(at)} · linux X64 · `)).toBe(true);
    });

    it('shows the first sentence of a verdict without a lead as the headline, and the rest below it', () => {
        const report = sample();
        Object.assign(report.verdict, {
            kind: 'not-analyzed',
            findingIds: [],
            text: 'The dump was not analysed: this machine does not have the runtime (libmscordaccore.so 11.0.1). Copy the file to the cache. Then open the dump again.',
        });
        const markup = renderToStaticMarkup(<Report report={report} catalog={catalog} />);
        expect(textOf(/<p class="sentence">([\s\S]*?)<\/p>/.exec(markup)?.[1] ?? '')).toBe(
            'The dump was not analysed: this machine does not have the runtime (libmscordaccore.so 11.0.1).',
        );
        expect(textOf(/<p class="detail">([\s\S]*?)<\/p>/.exec(markup)?.[1] ?? '')).toBe('Copy the file to the cache. Then open the dump again.');
    });

    it('says each thing about a verdict once: a label only for a diagnosis, whose sentence does not name its kind', () => {
        const verdictOf = (kind: string, text: string): string => {
            const report = sample();
            if (kind !== 'diagnosed') {
                Object.assign(report.verdict, { kind, findingIds: [], text });
                Object.assign(report, { findings: [], links: [] });
            }

            return renderToStaticMarkup(<Report report={report} catalog={catalog} />);
        };
        expect(verdictOf('diagnosed', '')).toContain('<p class="kind diagnosed">Diagnosed');

        const clean = verdictOf(
            'no-findings',
            'No known problem was found. Ruled out 16 of 19 checks; 3 were left out by the cost limit. Only the problems the checks look for were checked, so this does not show that the process is healthy.',
        );
        expect(clean).not.toContain('class="kind');
        const text = textOf(clean);
        expect(text.match(/No known problem/g)).toHaveLength(1);
        expect(text.match(/healthy/g)).toHaveLength(1);

        expect(
            verdictOf('inconclusive', 'Inconclusive. No known problem was found, but 1 of 8 checks could not decide, so its problem may be present.'),
        ).not.toContain('class="kind');
        expect(verdictOf('not-analyzed', 'The dump was not analysed: it was cut short.')).not.toContain('class="kind');
    });

    it("says once what one dump can't show about a finding", () => {
        const report = sample();
        const doubt = report.findings[1]?.doubt;
        if (doubt == null) {
            throw new Error('The golden report changed: its second finding has no doubt.');
        }

        const count = (r: AnalysisReport) => textOf(renderToStaticMarkup(<Report report={r} catalog={catalog} />)).split(doubt).length - 1;
        expect(count(report)).toBe(1);
        Object.assign(report.verdict, { kind: 'inconclusive', text: `Best lead, not proven: Sentence. ${doubt}`, findingIds: ['F2'] });
        expect(count(report)).toBe(1);
    });

    it('says why a dump was not analysed instead of listing its checks as undecided', () => {
        const report = sample();
        Object.assign(report.verdict, { kind: 'not-analyzed', findingIds: [], text: 'The dump was not analysed.' });
        Object.assign(report, { findings: [], links: [] });
        const runtime = report.dump.runtimes[0];
        if (runtime === undefined) {
            throw new Error('The golden report changed: it has no runtime.');
        }

        Object.assign(runtime, {
            error: 'The DAC for this runtime build is not on this machine.',
            dacNotes: ['No runtime build on this machine matches the dump.'],
        });
        const text = textOf(renderToStaticMarkup(<Report report={report} catalog={catalog} />));
        expect(text).toContain('What happenedThe DAC for this runtime build is not on this machine.');
        // The steps name build IDs and cache paths: folded, for whoever fetches the file by hand.
        expect(text).toContain('What DumpMiner triedThe 1 step, with the names of the files it looked forNo runtime build on this machine matches the dump.');
        expect(renderToStaticMarkup(<Report report={report} catalog={catalog} />)).toContain('<details><summary class="small">The 1 step');
        expect(text).toContain('None of the 8 checks ran.');
        expect(text).not.toContain('Not ruled out');
        expect(text).not.toContain('could not finish or decide');
        expect(text).not.toContain('Analyse again');
        expect(text).not.toContain('Use the report elsewhere');
    });

    it('gives the command that writes the same report and the MCP tools that read it, and copies either', () => {
        const report = sample();
        expect(textOf(renderToStaticMarkup(<Report report={report} catalog={catalog} />))).toContain(
            "dumpminer analyze /dumps/shop.dmp --program /srv/shop --json. An AI agent reads it through DumpMiner's MCP server: open_dump with programFolder /srv/shop, then analyze_dump",
        );
        report.dump.programFiles = null;
        const text = textOf(renderToStaticMarkup(<Report report={report} catalog={catalog} />));
        expect(text).toContain(
            "Use the report elsewhereThe command-line tool writes the same report as JSON, with the same IDs: dumpminer analyze /dumps/shop.dmp --json. An AI agent reads it through DumpMiner's MCP server: open_dump, then analyze_dump, and get_finding for each finding.Copy the commandCopy the report as JSON",
        );
        report.dump.path = 'C:\\dumps\\my shop.dmp';
        expect(textOf(renderToStaticMarkup(<Report report={report} catalog={catalog} />))).toContain('dumpminer analyze "C:\\dumps\\my shop.dmp" --json');
    });

    it('offers to analyse a dump again, and to choose the symbol server, when the DAC could not be had yet, and only then', () => {
        const report = sample();
        Object.assign(report.verdict, { kind: 'not-analyzed', findingIds: [], text: 'The dump was not analysed.' });
        Object.assign(report, { findings: [], links: [] });
        const runtime = report.dump.runtimes[0];
        if (runtime === undefined) {
            throw new Error('The golden report changed: it has no runtime.');
        }

        const again = (errorCode: string) => {
            Object.assign(runtime, { error: 'The DAC could not be had.', errorCode, dacNotes: [] });
            return textOf(renderToStaticMarkup(<Report report={report} catalog={catalog} onAgain={() => undefined} />)).includes('Analyse again');
        };
        expect(again('dac-fetch-failed')).toBe(true);
        expect(textOf(renderToStaticMarkup(<Report report={report} catalog={catalog} onAgain={() => undefined} />))).toContain(
            'Analysing again helps once this machine can reach the symbol server, or once the files are where the steps below say.Analyse againChoose the symbol server',
        );
        expect(again('dac-unavailable-offline')).toBe(true);
        expect(again('dac-not-found')).toBe(true);
        expect(textOf(renderToStaticMarkup(<Report report={report} catalog={catalog} onAgain={() => undefined} />))).toContain(
            'Analysing again helps once Settings name a symbol server that has this runtime build, or once the files are where the steps below say.',
        );
        expect(again('cross-platform')).toBe(false);
    });

    it("gives each finding its rule's advice, the first one open, and its limits folded", () => {
        const report = sample();
        for (const finding of report.findings) {
            Object.assign(finding, { ruleId: 'DM0006' });
        }

        const rule = catalog.rules.find((r) => r.id === 'DM0006');
        const markup = renderToStaticMarkup(<Report report={report} catalog={catalog} />);
        const advice = [...markup.matchAll(/<details class="help what-to-do"( open="")?><summary>What to do<\/summary>([\s\S]*?)<\/details>/g)];
        expect(advice.length).toBeGreaterThan(1);
        expect(advice.map((m) => m[1] !== undefined)).toEqual([true, ...advice.slice(1).map(() => false)]);
        expect(textOf(advice[0]?.[2] ?? '')).toBe((rule?.whatToDo ?? '').replace(/`/g, '').replace(/\n\n/g, ''));
        expect(markup).toContain('<details class="help"><summary>When this can be wrong</summary><ul><li>');
    });

    it("gives a caught exception the rule's texts about a fact worth knowing, its advice folded, and not those about one in flight", () => {
        const report = sample();
        const caught = report.findings[1];
        if (caught === undefined) {
            throw new Error('The golden report changed: it has fewer than two findings.');
        }

        Object.assign(caught, { ruleId: 'DM0001', role: 'info', confidence: 'high', subjects: [] });
        Object.assign(report, { links: [] });
        Object.assign(report.verdict, { kind: 'inconclusive', findingIds: [caught.id], text: `A fact worth knowing, to check: ${caught.message.text}` });
        const rule = catalog.rules.find((r) => r.id === 'DM0001');
        if (rule?.fact?.whatToDo == null || rule.fact.whenItCanBeWrong === null) {
            throw new Error('The rule catalog changed: DM0001 has no texts about a caught exception.');
        }

        const markup = renderToStaticMarkup(<Report report={report} catalog={catalog} />);
        const station = /<li class="station info">([\s\S]*?)<\/li>/.exec(markup)?.[1] ?? '';
        const text = textOf(station);
        expect(text).toContain(ruleGloss(rule.fact.description));
        expect(text).not.toContain(ruleGloss(rule.description));
        expect(station).toContain('<details class="help what-to-do"><summary>What to do</summary>');
        expect(text).toContain(textOf(rule.fact.whatToDo.replace(/\[(DM\d{4})\]\(DM\d{4}\.md\)/g, '')).slice(0, 40));
        expect(text).not.toContain('NullReferenceException');
        expect(text).not.toContain('likely cause');
    });

    it('makes the lead finding words that cite evidence into claims', () => {
        const markup = renderToStaticMarkup(<Report report={sample()} catalog={catalog} />);
        const claims = [...markup.matchAll(/<span class="claim" role="button" aria-label="([^"]*)" tabindex="0">([\s\S]*?)<\/span>/g)];
        expect(claims.map((m) => m[1])).toEqual(['4 and 5', 'Shop.Account']);
        // A name breaks at its dots, never inside a word, and its break points are no part of the claim's name.
        expect(claims.map((m) => m[2])).toEqual(['4 and 5', 'Shop.<wbr aria-hidden="true"/>Account']);
    });

    it('says a partial report may miss problems and lists the checks that could not decide', () => {
        const text = textOf(renderToStaticMarkup(<Report report={sample()} catalog={catalog} />));
        expect(text).toContain('Diagnosed, partly checked');
        expect(text).toContain('Partial: 4 of the 8 checks could not finish or decide.');
        expect(text).toContain('Not ruled out');
        expect(text).toContain('Ruled out 1 of 8 checks');
        expect(text).toContain('What was found is real; what was not found is not ruled out.');
    });

    it('does not count the checks that could not decide again when the verdict counts them, nor speak of findings when there are none', () => {
        const report = sample();
        Object.assign(report, {
            findings: [],
            verdict: { kind: 'inconclusive', text: 'Inconclusive. No known problem was found, but 4 of 8 checks could not decide.', findingIds: [] },
        });
        const text = textOf(renderToStaticMarkup(<Report report={report} catalog={catalog} />));
        expect(text).toContain('Partial: we do not know whether the problems of those checks are there.');
        expect(text).not.toContain('could not finish or decide');
        expect(text).toContain('What was not found is not ruled out.');
        expect(text).not.toContain('What was found is real');
    });

    it('says that a check which does not read the runtime could not decide, and that another dump cannot help', () => {
        const report = sample();
        Object.assign(report, { status: 'partial' });
        report.rules = report.rules.map((r) =>
            r.outcome === 'ruled-out' ? { ...r, outcome: 'inconclusive', reasonCode: 'runtime-not-supported', title: 'Thread-pool starvation' } : r,
        );
        const text = textOf(renderToStaticMarkup(<Report report={report} catalog={catalog} />));
        expect(text).toContain(
            '1 check could not decide: it does not read the data of this kind of .NET runtime, such as .NET Framework. Another dump of the same process cannot decide either.',
        );
        expect(text).toContain('Thread-pool starvation');
        expect(text).not.toContain('Ruled out');
    });

    it('says that the checks cover only one runtime when another could not be read', () => {
        const report = sample();
        report.rules = report.rules.map((r) => ({ ...r, outcome: r.outcome === 'found' ? 'found' : 'ruled-out', reasonCode: null }));
        const runtime = report.dump.runtimes[0];
        if (runtime === undefined) {
            throw new Error('The golden report changed: it has no runtime.');
        }

        report.dump.runtimes = [runtime, { ...runtime, kind: 'framework', version: null, error: 'No heap.', errorCode: 'no-managed-heap' }];
        const text = textOf(renderToStaticMarkup(<Report report={report} catalog={catalog} />));
        expect(text).toContain(
            'Partial: the checks cover only one of the 2 .NET runtimes in the process: DumpMiner could not read another one, as the verdict says.',
        );
        expect(text).not.toContain('could not finish or decide');
    });

    it('says in plain words what each ruled-out check looks for', () => {
        const report = sample();
        const rule = catalog.rules.find((r) => r.id === 'DM0005');
        report.rules = report.rules.map((r) => (r.outcome === 'ruled-out' ? { ...r, ruleId: 'DM0005', title: 'Blocked finalizer' } : r));
        const text = textOf(renderToStaticMarkup(<Report report={report} catalog={catalog} />));
        expect(text).toContain(`Blocked finalizer: ${ruleGloss(rule?.description ?? 'missing')}`);
        expect(text).toContain('Blocked finalizer: A finalizer thread that is blocked in a finalizer');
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
        // A GC state holds numbers and generations only; a counter shows its machine name only in the expert view.
        expect(textOf(markup).includes(MARKUP)).toBe(evidence.kind !== 'gc-state' && evidence.kind !== 'counter');
    });

    it('gives a size that a sentence cites from a count of bytes exact in the expert view, in the sentence and in its drawer', () => {
        const report = sample();
        const [, holds] = report.findings;
        if (holds === undefined) {
            throw new Error('The golden report changed: it has fewer than two findings.');
        }

        // The finding cites the counter of 64 MiB as the engine writes sizes.
        Object.assign(holds, {
            message: { text: 'Shop.Cache holds 64.0 MiB.', template: 'Shop.Cache holds {0}.', arguments: [{ text: '64.0 MiB', evidenceId: 'E4' }] },
        });
        const counter = report.evidence.E4;
        if (counter?.kind !== 'counter') {
            throw new Error('The golden report changed: E4 is not a counter.');
        }

        const sentence = () => textOf(renderToStaticMarkup(<Message report={report} finding={holds} onOpen={() => undefined} />));
        expect(sentence()).toBe('Shop.Cache holds 64.0 MiB.');
        setExpert(true);
        try {
            expect(sentence()).toBe('Shop.Cache holds 67,108,864\u00a0bytes.');
            expect(textOf(renderToStaticMarkup(<EvidenceBody evidence={counter} />))).toContain('67,108,864\u00a0bytes');
        } finally {
            setExpert(false);
        }
    });

    it('gives the sizes of an argument to the byte in the expert view as the engine wrote them, also where the evidence it cites counts something else', () => {
        const report = sample();
        const [, holds] = report.findings;
        if (holds === undefined) {
            throw new Error('The golden report changed: it has fewer than two findings.');
        }

        // E1 counts no bytes, so only the engine's own exact text can say this size to the byte.
        Object.assign(holds, {
            message: {
                text: 'Nothing points to 64 allocations of 4.0 MiB.',
                template: 'Nothing points to {0}.',
                arguments: [{ text: '64 allocations of 4.0 MiB', evidenceId: 'E1', exactText: '64 allocations of 4,194,304 bytes' }],
            },
        });
        const sentence = () => textOf(renderToStaticMarkup(<Message report={report} finding={holds} onOpen={() => undefined} />));
        expect(sentence()).toBe('Nothing points to 64 allocations of 4.0 MiB.');
        expect(findingText(report, holds, false)).toBe('Nothing points to 64 allocations of 4.0 MiB.');
        setExpert(true);
        try {
            expect(sentence()).toBe('Nothing points to 64 allocations of 4,194,304 bytes.');
            expect(findingText(report, holds, true)).toBe('Nothing points to 64 allocations of 4,194,304 bytes.');
        } finally {
            setExpert(false);
        }
    });

    it('gives one finding and its evidence one form per view: the checks list, the evidence titles and lines say the sizes as the sentence does', () => {
        const report = sample();
        const [, holds] = report.findings;
        const counter = report.evidence.E4;
        if (holds === undefined || counter?.kind !== 'counter') {
            throw new Error('The golden report changed: it has fewer than two findings, or E4 is not a counter.');
        }

        Object.assign(holds, {
            message: { text: 'Shop.Cache holds 64.0 MiB.', template: 'Shop.Cache holds {0}.', arguments: [{ text: '64.0 MiB', evidenceId: 'E4' }] },
            evidenceIds: ['E4'],
        });
        // The engine writes a title that states sizes twice: rounded, and to the byte.
        Object.assign(counter, {
            title: '64.0 MiB of the 80.0 MiB heap kept alive by Shop.Cache',
            exactTitle: '67,108,864 bytes of the 83,886,080 bytes heap kept alive by Shop.Cache',
        });
        const run = { ...report.rules[0], ruleId: holds.ruleId, message: null, findingIds: [holds.id] } as unknown as RuleRun;
        const rest = () => textOf(renderToStaticMarkup(<RestOfFinding report={report} finding={holds} current="none" />));

        expect(findingText(report, holds, false)).toBe('Shop.Cache holds 64.0 MiB.');
        expect(
            checkSentences(
                run,
                [holds],
                () => undefined,
                (f) => findingText(report, f, false),
            ),
        ).toEqual(['Shop.Cache holds 64.0 MiB.']);
        expect(evidenceTitle(counter)).toBe('64.0 MiB of the 80.0 MiB heap kept alive by Shop.Cache');
        expect(rest()).toContain('64.0 MiB of the 80.0 MiB heap kept alive by Shop.Cache.');
        setExpert(true);
        try {
            expect(findingText(report, holds, true)).toBe('Shop.Cache holds 67,108,864\u00a0bytes.');
            expect(
                checkSentences(
                    run,
                    [holds],
                    () => undefined,
                    (f) => findingText(report, f, true),
                ),
            ).toEqual(['Shop.Cache holds 67,108,864\u00a0bytes.']);
            expect(evidenceTitle(counter, csharpNames, true)).toBe('67,108,864 bytes of the 83,886,080 bytes heap kept alive by Shop.Cache');
            expect(rest()).toContain('67,108,864 bytes of the 83,886,080 bytes heap kept alive by Shop.Cache.');
            expect(rest()).not.toContain('MiB');
            // The exact title states the value, so the drawer does not say it again under it.
            expect(textOf(renderToStaticMarkup(<EvidenceBody evidence={counter} />))).not.toContain('67,108,864');
        } finally {
            setExpert(false);
        }
    });

    it("gives a check's own sentence one form per view: a ruled-out reason and a note on a cited finding say sizes to the byte in the expert view", () => {
        const report = sample();
        const out = report.rules.find((r) => r.outcome === 'ruled-out');
        const [cited] = report.findings;
        if (out === undefined || cited === undefined) {
            throw new Error('The golden report changed: it has no ruled-out check or no finding.');
        }

        Object.assign(out, { message: 'No collection holds more than 4.0 MiB.', exactMessage: 'No collection holds more than 4,194,304 bytes.' });
        const page = () => textOf(renderToStaticMarkup(<Report report={report} catalog={catalog} />));
        const noting = {
            ...out,
            ruleId: 'DM9999',
            message: `The object keeps 80.7 MiB alive by itself, which ${cited.id} already reports.`,
            exactMessage: `The object keeps 84,620,000 bytes alive by itself, which ${cited.id} already reports.`,
            findingIds: [cited.id],
        } as RuleRun;
        const note = (expert: boolean) =>
            checkSentences(
                noting,
                [cited],
                () => 'Large retention',
                (f) => f.message.text,
                runText(noting, expert),
            ).at(-1);

        expect(page()).toContain('No collection holds more than 4.0 MiB.');
        expect(note(false)).toBe('The object keeps 80.7 MiB alive by itself, which the check “Large retention” already reports.');
        setExpert(true);
        try {
            expect(page()).toContain('No collection holds more than 4,194,304 bytes.');
            expect(page()).not.toContain('4.0 MiB');
            expect(note(true)).toBe('The object keeps 84,620,000 bytes alive by itself, which the check “Large retention” already reports.');
            // A report from an older engine has no exact sentence: the view shows the one it has.
            expect(runText({ ...out, exactMessage: undefined } as unknown as RuleRun, true)).toBe('No collection holds more than 4.0 MiB.');
        } finally {
            setExpert(false);
        }
    });

    it("gives the GC's generation sizes rounded, and exact in the expert view as eeheap -gc prints them", () => {
        const gc = Object.values(sample().evidence).find((evidence) => evidence.kind === 'gc-state');
        if (gc === undefined) {
            throw new Error('The golden report changed: it has no GC state.');
        }

        expect(textOf(renderToStaticMarkup(<EvidenceBody evidence={gc} />))).toContain('loh64.0\u00a0MiB');
        setExpert(true);
        try {
            expect(textOf(renderToStaticMarkup(<EvidenceBody evidence={gc} />))).toContain('loh67,108,864\u00a0bytes');
        } finally {
            setExpert(false);
        }
    });

    it('labels every other finding as the lead is labelled, with its confidence, in the order the lead is picked', () => {
        const report = sample();
        const [lead, other] = report.findings;
        if (lead === undefined || other === undefined) {
            throw new Error('The golden report changed: it has fewer than two findings.');
        }

        const finding = (id: string, role: Finding['role'], confidence: Finding['confidence'], severity: Finding['severity'], text: string): Finding => ({
            ...other,
            id,
            role,
            confidence,
            severity,
            subjects: [],
            message: { ...other.message, text, arguments: [] },
        });
        Object.assign(report, {
            links: [],
            findings: [
                lead,
                finding('F2', 'contributing', 'high', 'critical', 'Something makes it worse.'),
                finding('F3', 'cause', 'low', 'critical', '55 calls may wait forever.'),
                finding('F4', 'cause', 'high', 'medium', '30 calls wait forever.'),
            ],
        });
        const others =
            /<section aria-labelledby="others">([\s\S]*?)<\/section>/.exec(renderToStaticMarkup(<Report report={report} catalog={catalog} />))?.[1] ?? '';
        const items = [...others.matchAll(/<li>([\s\S]*?)<\/li>/g)].map((m) =>
            textOf(m[1] ?? '')
                .replace(/Explain this finding$/, '')
                .trim(),
        );
        expect(items).toEqual([
            'Root cause · high confidence 30 calls wait forever.',
            'Likely cause, not proven · low confidence 55 calls may wait forever.',
            'Makes it worse · high confidence Something makes it worse.',
        ]);
        // Only the proven cause takes the cause's color.
        expect(others.match(/class="role cause"/g)).toHaveLength(1);
    });

    it('gives a key to the words of the verdict and of the labels the page shows, each once, and to no other', () => {
        const markup = renderToStaticMarkup(<Report report={sample()} catalog={catalog} />);
        const at = markup.indexOf('What the verdict&#x27;s words mean');
        const key = textOf(markup.slice(at, markup.indexOf('</details>', at)));
        // The golden report's verdict is a diagnosis next to checks that could not decide, and its chain runs from a finding
        // that makes it worse to the cause it leads to.
        expect(key).toBe(
            "What the verdict's words mean" +
                'Diagnosed, partly checkedA check proved what caused the trouble, but some checks could not decide or were left out, so their problems may be present too.' +
                'Makes it worseMakes a failure worse or more likely, but does not cause it.' +
                'low confidenceSigns that match the problem, which another reason can also give.' +
                'Result, provenSomething the check is sure causes trouble, but another finding leads to it, so it is not where the trouble starts.' +
                'high confidenceThe dump proves it, as threads that wait for each other’s locks prove a deadlock.',
        );

        // "Inconclusive" is explained only where the verdict's sentence starts with it: a verdict with a lead names its label instead.
        const keyOf = (verdict: Partial<AnalysisReport['verdict']>): string => {
            const report = sample();
            Object.assign(report.verdict, verdict);
            const html = renderToStaticMarkup(<Report report={report} catalog={catalog} />);
            const from = html.indexOf('What the verdict&#x27;s words mean');
            return from < 0 ? '' : textOf(html.slice(from, html.indexOf('</details>', from)));
        };
        const withLead = sample().verdict.findingIds;
        expect(keyOf({ kind: 'inconclusive', text: 'Likely cause, not proven: 30 calls wait forever.', findingIds: withLead })).not.toContain('Inconclusive');
        expect(
            keyOf({ kind: 'inconclusive', text: 'Inconclusive. This dump cannot answer most checks: 17 of 23 checks could not decide.', findingIds: [] }),
        ).toContain('InconclusiveNo check proved what caused the trouble.');
    });

    it('calls a lead that is a fact worth knowing just that, and its confidence that of the measurement', () => {
        const report = sample();
        const other = report.findings[1];
        if (other === undefined) {
            throw new Error('The golden report changed: it has fewer than two findings.');
        }

        Object.assign(other, { role: 'info', confidence: 'high', subjects: [] });
        Object.assign(report, { links: [] });
        Object.assign(report.verdict, {
            kind: 'inconclusive',
            findingIds: [other.id],
            text: `A fact worth knowing, to check: ${other.message.text}`,
        });
        const markup = renderToStaticMarkup(<Report report={report} catalog={catalog} />);
        const station = /<li class="station info">([\s\S]*?)<\/li>/.exec(markup)?.[1] ?? '';
        expect(textOf(station)).toContain('Fact worth knowing');
        expect(textOf(station)).toContain('high confidence in the measurement');
        expect(textOf(markup)).not.toContain('Best lead');
    });

    it('offers to analyse again with a time limit picked from a list after a stop or the time limit, and only with a way to do it', () => {
        const report = sample();
        // The golden report was stopped by its caller.
        const stopped = renderToStaticMarkup(<Report report={report} catalog={catalog} onAgain={() => undefined} />);
        expect(textOf(stopped)).toContain('Time limit30 minutes (the default)');
        expect(textOf(stopped)).toContain('Analyse again');
        expect(textOf(renderToStaticMarkup(<Report report={report} catalog={catalog} />))).not.toContain('Analyse again');

        const cancelled = report.rules.find((r) => r.outcome === 'cancelled');
        Object.assign(cancelled ?? {}, { reasonCode: 'time-limit' });
        // A cut by the time limit offers the next longer one first.
        expect(textOf(renderToStaticMarkup(<Report report={report} catalog={catalog} onAgain={() => undefined} />))).toContain('Time limit1 hour');

        Object.assign(report, { status: 'complete', rules: report.rules.filter((r) => r.outcome !== 'cancelled' && r.outcome !== 'failed') });
        expect(textOf(renderToStaticMarkup(<Report report={report} catalog={catalog} onAgain={() => undefined} />))).not.toContain('Analyse again');
    });

    it('offers to analyse again without the check that stopped the engine, and then says which check was left out and why', () => {
        const report = sample();
        const failed = report.rules.find((r) => r.outcome === 'failed');
        const cancelled = report.rules.find((r) => r.outcome === 'cancelled');
        Object.assign(failed ?? {}, { reasonCode: 'engine-crashed' });
        Object.assign(cancelled ?? {}, { reasonCode: 'engine-crashed' });
        const own = { ...catalog, rules: report.rules.map((r) => ({ ...catalog.rules[0], id: r.ruleId, title: r.title })) } as RuleCatalog;
        expect(textOf(renderToStaticMarkup(<Report report={report} catalog={own} onAgain={() => undefined} />))).toContain(
            `Analyse again without “${failed?.title ?? ''}”`,
        );

        const again = withoutCulprit(report, own, { ...DEFAULT_OPTIONS, leftOut: ['DM9001'] });
        expect(again?.title).toBe(failed?.title);
        expect(again?.options.leftOut).toEqual(['DM9001', failed?.ruleId]);
        expect(again?.options.rules).toEqual(report.rules.map((r) => r.ruleId).filter((id) => id !== 'DM9001' && id !== failed?.ruleId));
        expect(again?.options.timeLimitSeconds).toBe(DEFAULT_OPTIONS.timeLimitSeconds);

        const rerun = sample();
        Object.assign(rerun, { status: 'complete', rules: rerun.rules.filter((r) => r.ruleId !== failed?.ruleId && r.outcome !== 'cancelled') });
        const text = textOf(
            renderToStaticMarkup(<Report report={rerun} catalog={own} options={again?.options ?? DEFAULT_OPTIONS} onAgain={() => undefined} />),
        );
        expect(text).toContain(
            `Left out: the checks “${rerun.rules[0]?.title ?? ''}” and “${failed?.title ?? ''}”, because the analysis engine stopped while each ran when this dump was analysed before. Their problems are not ruled out.`,
        );
        expect(text).toContain('Diagnosed, partly checked');
    });

    it('gives the instruction to take a full dump once, in the verdict, the same words as the command-line tool', () => {
        const heapState = readFileSync(new URL('../../../src/DumpMiner.Core/Analysis/HeapState.cs', import.meta.url), 'utf8');
        const core = /FullDumpInstruction = "([^"]+)"/.exec(heapState)?.[1] ?? '';
        expect(FULL_DUMP).toBe(`${core.charAt(0).toUpperCase()}${core.slice(1)}.`);

        const report = sample();
        const undecided = report.rules.find((r) => r.outcome === 'inconclusive');
        Object.assign(undecided ?? {}, { reasonCode: 'heap-not-in-dump' });
        Object.assign(report.verdict, { text: `${report.verdict.text} 1 of 8 problems could not be checked fully. To check them, ${core}.` });
        const text = textOf(renderToStaticMarkup(<Report report={report} catalog={catalog} />));
        expect(text.split('dotnet-dump collect')).toHaveLength(2);
        expect(text).toContain('1 check could not decide: the dump does not hold the whole managed heap.');
    });
});
