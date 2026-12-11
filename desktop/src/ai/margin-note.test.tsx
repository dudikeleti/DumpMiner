import { renderToStaticMarkup } from 'react-dom/server';
import { describe, expect, it } from 'vitest';
import { HostError, type HostClient } from '../host/client';
import type { AnalysisReport, Explanation, RuleCatalog } from '../host/protocol';
import goldenExplanation from '../../../tests/golden/0.2/explanation.json';
import goldenReport from '../../../tests/golden/0.2/analysis-report.json';
import goldenCatalog from '../../../tests/golden/0.2/rule-catalog.json';
import { Report } from '../report/Report';
import { AiContext } from './context';
import { NoteSlot, resolveCitation, SentText } from './MarginNote';
import { AiNotes, type NoteTarget } from './notes';
import { DEFAULT_SETTINGS } from './settings';

const report = () => structuredClone(goldenReport) as unknown as AnalysisReport;
const explanation = () => structuredClone(goldenExplanation) as unknown as Explanation;
const catalog = goldenCatalog as unknown as RuleCatalog;
const tick = () => new Promise((resolve) => setTimeout(resolve, 0));
const MARKUP = '<img src=x onerror=alert(1)>';

const textOf = (markup: string): string =>
    markup
        .replace(/<[^>]*>/g, ' ')
        .replace(/&lt;/g, '<')
        .replace(/&gt;/g, '>')
        .replace(/&quot;/g, '"')
        .replace(/&#x27;/g, "'")
        .replace(/&amp;/g, '&')
        .replace(/\s+/g, ' ');

/** Notes whose host answers the preview with `preview` and the question with `answer`. */
async function sentNote(answer: Explanation | Error, target: NoteTarget = { kind: 'verdict' }) {
    const client = {
        explain: (params: { send?: boolean }) =>
            params.send === true
                ? answer instanceof Error
                    ? Promise.reject(answer)
                    : Promise.resolve(answer)
                : Promise.resolve({ ...explanation(), status: 'not-sent', statements: [] }),
    } as unknown as HostClient;
    const notes = new AiNotes(client, 'h-1');
    notes.ask(target, { provider: 'ollama' });
    await tick();
    notes.send();
    await tick();
    return notes;
}

const render = (notes: AiNotes, target: NoteTarget = { kind: 'verdict' }, on = true) =>
    renderToStaticMarkup(
        <AiContext value={{ notes, settings: { ...DEFAULT_SETTINGS, on } }}>
            <NoteSlot target={target} report={report()} onOpen={() => undefined} />
        </AiContext>,
    );

describe('An AI note', () => {
    it('groups what passed the evidence check and keeps what failed it, with the reason', async () => {
        const text = textOf(render(await sentNote(explanation())));

        expect(text).toContain('AI note on the verdict · test-model, Ollama on this machine');
        const shows = text.indexOf('What the evidence shows');
        const concludes = text.indexOf('What the model concludes from it');
        const next = text.indexOf('What to check or change next');
        const rejected = text.indexOf('Rejected by the evidence check');
        expect([shows, concludes, next, rejected].every((at, i, all) => at >= 0 && (i === 0 || at > (all[i - 1] ?? 0)))).toBe(true);
        expect(text).toContain('An opinion, not a finding');
        expect(text).toContain('Advice to review, not a command to run.');
        expect(text.slice(rejected)).toContain('Thread 9 is waiting too. Rejected: It mentions thread 9, which is not in E1.');
        expect(text.slice(0, rejected)).not.toContain('Thread 9 is waiting too.');
        expect(text).toContain('What was sent');
    });

    it('shows each citation as what it names in the report', async () => {
        const markup = render(await sentNote(explanation()));

        const cites = [...markup.matchAll(/class="cite"[^>]*>(.*?)<\/(?:button|span)>/g)].map((m) => textOf(m[1] ?? '').trim());
        const sample = report();
        expect(cites).toEqual([resolveCitation('F1', sample).label, resolveCitation('E2', sample).label, resolveCitation('F1', sample).label]);
        expect(cites[0]).toBe(sample.rules.find((r) => r.ruleId === 'DM9001')?.title);
    });

    it('shows the model’s text as text', async () => {
        const answer = explanation();
        Object.assign(answer.statements[0] ?? {}, { text: `${MARKUP} Threads 4 and 5 are deadlocked.` });

        const markup = render(await sentNote(answer));

        expect(markup).not.toContain('<img');
        expect(textOf(markup)).toContain(`${MARKUP} Threads 4 and 5 are deadlocked.`);
    });

    it('says why the model gave no answer', async () => {
        const failed = {
            ...explanation(),
            status: 'failed',
            statements: [],
            error: { code: 'ai-model-not-found', message: 'The model is not there.', hint: 'ollama pull <model>' },
        } as unknown as Explanation;

        const text = textOf(render(await sentNote(failed)));

        expect(text).toContain('The model is not there. ollama pull <model>');
        expect(text).toContain('What was sent');
        expect(text).not.toContain('What the evidence shows');
    });

    it('says why the host refused, with no record of anything sent', async () => {
        const refused = new HostError('explain', -32000, 'The environment variable OPENAI_API_KEY holds no API key.', {
            code: 'ai-not-configured',
            message: 'The environment variable OPENAI_API_KEY holds no API key.',
            hint: 'Set OPENAI_API_KEY in your user environment, then start DumpMiner again.',
        });

        const text = textOf(render(await sentNote(refused)));

        expect(text).toContain('OPENAI_API_KEY holds no API key. Set OPENAI_API_KEY in your user environment');
        expect(text).not.toContain('What was sent');
    });

    it('stays where it was asked, and only there', async () => {
        const notes = await sentNote(explanation(), { kind: 'finding', findingId: 'F2' });

        expect(render(notes, { kind: 'verdict' })).toBe('');
        expect(textOf(render(notes, { kind: 'finding', findingId: 'F2' }))).toContain(
            `AI note on ${report().rules.find((r) => r.ruleId === 'DM9002')?.title ?? '?'} · test-model`,
        );
    });
});

describe('The report with AI notes', () => {
    const withNotes = (on: boolean) => {
        const notes = new AiNotes({ explain: () => new Promise(() => undefined) } as unknown as HostClient, 'h-1');
        return renderToStaticMarkup(
            <AiContext value={{ notes, settings: { ...DEFAULT_SETTINGS, on } }}>
                <Report report={report()} catalog={catalog} />
            </AiContext>,
        );
    };

    it('offers to explain the verdict and each finding only when AI notes are on', () => {
        expect(textOf(renderToStaticMarkup(<Report report={report()} catalog={catalog} />))).not.toContain('Explain this');
        expect(textOf(withNotes(false))).not.toContain('Explain this');

        const text = textOf(withNotes(true));
        expect(text).toContain('Explain this verdict');
        expect(text.split('Explain this finding').length - 1).toBe(report().findings.length);
    });
});

describe('What is sent', () => {
    it('says where it goes, what was left out, and shows the messages exactly', () => {
        const sent = explanation();
        const text = textOf(renderToStaticMarkup(<SentText explanation={sent} />));

        expect(text).toContain('6,774 characters in 2 messages to test-model, Ollama on this machine.');
        expect(text).not.toContain('leaves this machine');
        expect(text).toContain('Exception messages: 2 messages withheld.');
        expect(text).toContain('File paths: each one replaced by <path>.');
        expect(text).toContain('Never sent: the dump itself');
        for (const message of sent.sent.messages) {
            expect(text).toContain(textOf(message.text).trim().slice(0, 200));
        }
    });

    it('warns when it leaves this machine', () => {
        const sent = explanation();
        Object.assign(sent.model, { provider: 'openai', name: 'gpt', endpoint: 'https://api.openai.com/v1', isLocal: false });
        Object.assign(sent.request, { includeExceptionMessages: true, includePaths: true });

        const text = textOf(renderToStaticMarkup(<SentText explanation={sent} />));

        expect(text).toContain('to gpt, api.openai.com, a service on the internet. This text leaves this machine.');
        expect(text).toContain('Exception messages: sent.');
        expect(text).toContain('File paths: sent as they are.');
    });
});

describe('A citation', () => {
    it('opens a piece of evidence, a finding’s first evidence, or nothing for a rule', () => {
        const sample = report();
        const finding = sample.findings[0];
        expect(finding).toBeDefined();

        expect(resolveCitation('e2', sample)).toMatchObject({ evidenceIds: ['E2'], open: { evidenceId: 'E2' } });
        expect(resolveCitation('F1', sample).open?.findingId).toBe('F1');
        expect(resolveCitation('F1', sample).evidenceIds).toEqual(expect.arrayContaining(finding?.evidenceIds ?? []));
        expect(resolveCitation('DM9001', sample)).toMatchObject({ open: null });
        expect(resolveCitation('X7', sample)).toEqual({ label: 'X7', evidenceIds: [], open: null });
    });
});
