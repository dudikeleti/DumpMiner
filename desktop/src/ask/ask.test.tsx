import { renderToStaticMarkup } from 'react-dom/server';
import { afterEach, describe, expect, it, vi } from 'vitest';
import goldenInvestigation from '../../../tests/golden/1.3/investigation.json';
import goldenReport from '../../../tests/golden/1.3/analysis-report.json';
import goldenCatalog from '../../../tests/golden/1.3/rule-catalog.json';
import { DEFAULT_SETTINGS, setAiSettings } from '../ai/settings';
import { ExploreContext, PlaceContext, type Explorer } from '../explore/context';
import { objectPlace, threadPlace, typePlace, type Place } from '../explore/places';
import { HostError, type HostClient } from '../host/client';
import type { AnalysisReport, AskParams, AskProgress, Investigation, RuleCatalog } from '../host/protocol';
import { Report } from '../report/Report';
import { csharpNames, fullNames } from '../report/format';
import { AskContext } from './context';
import {
    askPlace,
    MAX_NAMED_PLACES,
    mentionPlace,
    namedPlaces,
    placeWords,
    splitMentions,
    stepWords,
    suggestions,
    whyQuestion,
    type Mention,
} from './ask-places';
import { AskPanel, carriedWords } from './AskPanel';
import { AskSession, EVERYTHING, MAX_QUESTION, NOTHING_MORE } from './ask-session';
import { wordsOf } from '../testing/text';

const tick = () => new Promise((resolve) => setTimeout(resolve, 0));
const cancelled = () => new HostError('ask', -32000, 'The ask request was cancelled.', { code: 'cancelled', message: 'cancelled', hint: null });

const OBJECT = '0x7f1000';
const MARKUP = '<img src=x onerror=alert(1)>';

/** The host's record of an answered question about the object, with a mention in each accepted statement. */
function answered(question = 'Why is this object still alive?'): Investigation {
    const investigation = structuredClone(goldenInvestigation) as unknown as Investigation;
    const summary = `Thread 4 keeps the object at ${OBJECT} alive. ${MARKUP}`;
    return {
        ...investigation,
        request: { ...investigation.request, question, place: { kind: 'object', value: OBJECT } },
        conclusion: null,
        hypotheses: [],
        alternatives: [],
        answer: {
            summary: {
                kind: 'fact',
                text: summary,
                citations: ['O6'],
                status: 'accepted',
                rejection: null,
                mentions: [
                    { text: 'Thread 4', start: 0, kind: 'thread', value: '4' },
                    { text: OBJECT, start: summary.indexOf(OBJECT), kind: 'object', value: OBJECT },
                ],
            },
            cannotTell: false,
            nextQuestions: null,
        },
        statements: [
            {
                kind: 'suggestion',
                text: 'Release the lock in Shop.Cart.Add.',
                citations: ['O6'],
                status: 'accepted',
                rejection: null,
                mentions: [{ text: 'Shop.Cart', start: 16, kind: 'type', value: 'Shop.Cart' }],
            },
            {
                kind: 'fact',
                text: 'Thread 9 holds it too.',
                citations: ['O6'],
                status: 'rejected',
                rejection: { code: 'ungrounded-thread', message: 'Thread 9 is not in what it cites.' },
                mentions: null,
            },
        ],
    };
}

/** A host whose ask requests wait for the test; an aborted signal fails a request as the host does. */
function host() {
    const calls: {
        params: AskParams;
        progress: (p: AskProgress) => void;
        resolve: (value: Investigation) => void;
        reject: (error: unknown) => void;
    }[] = [];
    const ask = vi.fn(
        (params: AskParams, progress: (p: AskProgress) => void, signal?: AbortSignal) =>
            new Promise<Investigation>((resolve, reject) => {
                calls.push({ params, progress, resolve, reject });
                signal?.addEventListener('abort', () => {
                    reject(cancelled());
                });
            }),
    );
    return { client: { ask } as unknown as HostClient, calls };
}

const progress = (change: Partial<AskProgress>): AskProgress => ({ requestId: 1, handle: 'h-1', calling: null, called: null, asking: null, ...change });
const ollama = { provider: 'ollama' } as const;
const place = { kind: 'object', value: OBJECT } as const;

describe('AskSession', () => {
    it('asks a model on this machine at once, with everything the tools show, and shows each step as it runs', async () => {
        const { client, calls } = host();
        const session = new AskSession(client, 'h-1');

        session.ask('  Why is this object still alive?  ', place, ollama, EVERYTHING);

        expect(calls.map((c) => c.params)).toEqual([
            {
                handle: 'h-1',
                question: 'Why is this object still alive?',
                place,
                maxToolCalls: 8,
                includePaths: true,
                includeExceptionMessages: true,
                includeObjectContents: true,
                provider: 'ollama',
                send: true,
            },
        ]);
        expect(session.busy).toBe(true);
        const call = calls[0];
        const step = { observationId: 'O1', origin: 'opening' as const, tool: 'get_object', arguments: { address: OBJECT }, reason: null };
        call?.progress(progress({ calling: step }));
        expect(session.state.exchanges[0]?.steps).toEqual([{ ...step, result: null }]);
        const result = { ...step, error: null, characters: 120, truncated: false, durationMs: 3 };
        call?.progress(progress({ called: result }));
        call?.progress(progress({ asking: 1 }));
        expect(session.state.exchanges[0]).toMatchObject({ phase: 'asking', asking: 1, steps: [{ ...step, result }] });

        const investigation = answered();
        call?.resolve(investigation);
        await tick();
        expect(session.state.exchanges[0]).toMatchObject({ phase: 'done', asking: null, investigation, error: null });
        expect(session.busy).toBe(false);
        expect(session.follows(ollama)).toBe(true);
        expect(session.privacy).toEqual(EVERYTHING);
    });

    it('follows the conversation with its own model and privacy settings, until the model changes', async () => {
        const { client, calls } = host();
        const session = new AskSession(client, 'h-1');
        session.ask('Why?', null, ollama, EVERYTHING);
        calls[0]?.resolve(answered('Why?'));
        await tick();

        expect(session.follows({ provider: 'ollama', model: 'other' })).toBe(false);
        session.followUp('And then?', place);
        expect(calls[1]?.params).toMatchObject({ question: 'And then?', place, continue: true, includePaths: true, provider: 'ollama' });
        calls[1]?.resolve(answered('And then?'));
        await tick();
        expect(session.state.exchanges.map((e) => e.question)).toEqual(['Why?', 'And then?']);

        // A new conversation leaves the earlier questions behind.
        session.ask('Something else?', null, { provider: 'openai', model: 'm', endpoint: 'http://127.0.0.1:1/v1' }, EVERYTHING);
        expect(calls[2]?.params.continue).toBeUndefined();
        expect(session.state.exchanges.map((e) => e.question)).toEqual(['Something else?']);
        expect(session.state.follows).toBe(false);
    });

    it('ends the conversation when a question fails or is stopped, so that the next one starts a new one', async () => {
        const { client, calls } = host();
        const session = new AskSession(client, 'h-1');
        session.ask('Why?', null, ollama, EVERYTHING);
        const failed = {
            ...answered('Why?'),
            status: 'failed',
            answer: null,
            error: { code: 'resource-limit', message: 'No room.', hint: 'Start a new conversation.' },
        };
        calls[0]?.resolve(failed as Investigation);
        await tick();
        expect(session.state.exchanges[0]).toMatchObject({ phase: 'failed', error: { message: 'No room.', hint: 'Start a new conversation.' } });
        expect(session.follows(ollama)).toBe(false);

        session.ask('Why again?', null, ollama, EVERYTHING);
        session.ask('Not while one is answered', null, ollama, EVERYTHING);
        expect(calls).toHaveLength(2);
        session.stop();
        await tick();
        expect(session.state.exchanges.at(-1)).toMatchObject({ question: 'Why again?', phase: 'stopped' });
        expect(session.follows(ollama)).toBe(false);

        session.ask('Refused?', null, ollama, EVERYTHING);
        calls[2]?.reject(new HostError('ask', -32602, 'There is no analysis of h-1 to ask about: analyze the dump first.', null));
        await tick();
        expect(session.state.exchanges.at(-1)).toMatchObject({
            phase: 'failed',
            error: { message: 'There is no analysis of h-1 to ask about: analyze the dump first.' },
        });
    });

    it('counts as read by the model only the results of a request it answered', async () => {
        const { client, calls } = host();
        const session = new AskSession(client, 'h-1');
        const opening = (id: string) => ({ observationId: id, origin: 'opening' as const, tool: 'analyze_dump', arguments: {}, reason: null });

        // The first request fails: DumpMiner read the opening results, and none reached the model.
        session.ask('Why?', null, ollama, EVERYTHING);
        calls[0]?.progress(progress({ calling: opening('O1') }));
        calls[0]?.progress(progress({ calling: opening('O2') }));
        calls[0]?.progress(progress({ asking: 1 }));
        calls[0]?.reject(new HostError('ask', -32000, 'The request to http://127.0.0.1:9/ failed: Connection refused', null));
        await tick();
        expect(session.state.exchanges[0]).toMatchObject({ phase: 'failed', sent: 2, reached: 0 });

        // The model answers the first request with a call of its own, and the second request fails.
        session.ask('Why again?', null, ollama, EVERYTHING);
        calls[1]?.progress(progress({ calling: opening('O1') }));
        calls[1]?.progress(progress({ asking: 1 }));
        calls[1]?.progress(
            progress({ calling: { observationId: 'O2', origin: 'model', tool: 'get_finding', arguments: { findingId: 'F1' }, reason: 'To see it.' } }),
        );
        calls[1]?.progress(progress({ asking: 2 }));
        calls[1]?.reject(new HostError('ask', -32000, 'Timed out.', null));
        await tick();
        expect(session.state.exchanges[0]).toMatchObject({ phase: 'failed', sent: 2, reached: 1 });

        // An answer read everything.
        session.ask('And now?', null, ollama, EVERYTHING);
        calls[2]?.progress(progress({ calling: opening('O1') }));
        calls[2]?.progress(progress({ asking: 1 }));
        calls[2]?.resolve(answered('And now?'));
        await tick();
        expect(session.state.exchanges[0]).toMatchObject({ phase: 'done', reached: 1 });
    });

    it('shows what a first question to the internet would send, sends nothing until asked, and only the latest preview', async () => {
        const { client, calls } = host();
        const session = new AskSession(client, 'h-1');
        const openai = { provider: 'openai', model: 'gpt-test', endpoint: 'https://api.openai.com/v1' } as const;

        session.prepare('Why?', place, openai, NOTHING_MORE);
        session.setDraftPrivacy({ includeObjectContents: true });
        expect(calls.map((c) => c.params.send)).toEqual([false, false]);
        expect(calls[1]?.params).toMatchObject({ includeObjectContents: true, includePaths: false, includeExceptionMessages: false, place });
        const latest = { ...answered('Why?'), status: 'not-sent' } as Investigation;
        calls[1]?.resolve(latest);
        calls[0]?.resolve({ ...answered('Why?'), status: 'not-sent' });
        await tick();
        expect(session.state.draft).toMatchObject({ phase: 'preview', preview: latest });
        expect(session.state.exchanges).toHaveLength(0);

        session.send();
        expect(session.state.draft).toBeNull();
        expect(calls[2]?.params).toMatchObject({ send: true, includeObjectContents: true, provider: 'openai', model: 'gpt-test' });
        calls[2]?.resolve(answered('Why?'));
        await tick();
        expect(session.privacy).toEqual({ ...NOTHING_MORE, includeObjectContents: true });

        session.prepare('Dropped?', null, openai, NOTHING_MORE);
        session.discardDraft();
        calls[3]?.resolve({ ...answered('Dropped?'), status: 'not-sent' });
        await tick();
        expect(session.state.draft).toBeNull();
        expect(calls).toHaveLength(4);
    });
});

describe('Places to ask about', () => {
    it('asks about the object, the type, the thread or the module a view shows, and about the whole dump elsewhere', () => {
        expect(askPlace(objectPlace(OBJECT))).toEqual({ kind: 'object', value: OBJECT });
        expect(askPlace(typePlace('Shop.Cart'))).toEqual({ kind: 'type', value: 'Shop.Cart' });
        expect(askPlace(threadPlace(4))).toEqual({ kind: 'thread', value: '4' });
        expect(askPlace({ tab: 'modules', module: 'Shop.dll' })).toEqual({ kind: 'module', value: 'Shop.dll' });
        for (const whole of [
            { tab: 'report' },
            { tab: 'threads', thread: null },
            { tab: 'heap', heap: { kind: 'types' } },
            { tab: 'modules', module: null },
        ] as Place[]) {
            expect(askPlace(whole)).toBeNull();
        }

        expect(placeWords(null)).toBe('the whole dump');
        expect(placeWords({ kind: 'type', value: 'Shop.Orders.Cart' })).toBe('the Cart objects');
        expect(placeWords({ kind: 'type', value: 'Shop.Orders.Cart' }, fullNames)).toBe('the Shop.Orders.Cart objects');
        expect(placeWords({ kind: 'finding', value: 'F1' })).toBe('finding F1');
        expect(placeWords({ kind: 'finding', value: 'F1' }, csharpNames, () => 'Deadlock')).toBe('the Deadlock finding');
        expect(suggestions(null)).toContain('What is wrong with this process?');
        expect(suggestions(place)).toContain('Why is this object still alive?');
        expect(suggestions({ kind: 'lock', value: OBJECT })).toEqual([`Is the lock on ${OBJECT} part of the problem?`]);
    });

    it('links what an answer mentions to its view, and cuts the text around the mentions that match it', () => {
        const mention = (kind: Mention['kind'], value: string): Mention => ({ text: value, start: 0, kind, value });
        expect(mentionPlace(mention('object', OBJECT))).toEqual(objectPlace(OBJECT));
        expect(mentionPlace(mention('lock', OBJECT))).toEqual(objectPlace(OBJECT));
        expect(mentionPlace(mention('thread', '4'))).toEqual(threadPlace(4));
        expect(mentionPlace(mention('module', 'Shop.dll'))).toEqual({ tab: 'modules', module: 'Shop.dll' });
        expect(mentionPlace(mention('method', '0x7f2000'))).toBeNull();

        const text = 'Thread 4 holds 0x10.';
        expect(
            splitMentions(text, [
                { text: '0x10', start: 15, kind: 'object', value: '0x10' },
                { text: 'Thread 4', start: 0, kind: 'thread', value: '4' },
                { text: 'elsewhere', start: 3, kind: 'type', value: 'X' },
            ]),
        ).toEqual([{ text: 'Thread 4', start: 0, kind: 'thread', value: '4' }, ' holds ', { text: '0x10', start: 15, kind: 'object', value: '0x10' }, '.']);
        expect(stepWords('get_object', { address: OBJECT })).toBe(`Read the object at ${OBJECT}`);
        expect(stepWords('get_evidence', { evidenceIds: ['E1', 'E2'] })).toBe('Read evidence E1, E2');
        expect(stepWords('get_method', { address: '0x7f2000' })).toBe('Read the IL of the method at 0x7f2000');
        expect(stepWords('decompile', { target: '0x7f2000' })).toBe('Decompile the method at 0x7f2000 into C#');
        expect(stepWords('find_usages', { target: 'Shop.dll!Shop.Orders.Order.Customer' })).toBe('Find the code that uses Order.Customer');
        expect(stepWords('find_usages', { target: 'Shop.dll!0x04000012' })).toBe('Find the code that uses 0x04000012 of Shop.dll');
        expect(stepWords('get_metadata', { target: 'Shop.Banking.Ledger' })).toBe('Read the metadata of Shop.Banking.Ledger');
        expect(stepWords('list_async', { method: 'Shop.Orders.OrderDesk.ReserveAsync' })).toBe('List the async calls of OrderDesk.ReserveAsync');
        expect(stepWords('list_async', {})).toBe('List the chains of async calls');
        expect(stepWords('get_threadpool', {})).toBe('Read the thread pool and its queued work');
        expect(stepWords('list_timers', {})).toBe('List the timers');
        expect(stepWords('unknown_tool', {})).toBe('unknown_tool');
    });

    it('offers the places an answer names to ask about next, the summary’s first, each once, not the one it was about', () => {
        const investigation = answered();
        expect(namedPlaces(investigation, place)).toEqual([
            { kind: 'thread', value: '4' },
            { kind: 'type', value: 'Shop.Cart' },
        ]);
        expect(namedPlaces(investigation, null)).toEqual([
            { kind: 'thread', value: '4' },
            { kind: 'object', value: OBJECT },
            { kind: 'type', value: 'Shop.Cart' },
        ]);

        // Rejected statements name nothing to go on with, and a long answer offers a few places only.
        const many = answered();
        const answer = many.answer;
        if (answer == null) {
            throw new Error('The answered question has no answer.');
        }
        const threads = Array.from({ length: 10 }, (_, i) => `thread ${String(i + 1)}`);
        const text = `${threads.join(', ')}.`;
        many.answer = {
            ...answer,
            summary: {
                ...answer.summary,
                text,
                mentions: threads.map((t, i) => ({ text: t, start: text.indexOf(t), kind: 'thread' as const, value: String(i + 1) })),
            },
        };
        many.statements = many.statements.filter((s) => s.status === 'rejected');
        expect(namedPlaces(many, null)).toHaveLength(MAX_NAMED_PLACES);
        expect(namedPlaces(many, null)[0]).toEqual({ kind: 'thread', value: '1' });
    });

    it('asks why a statement holds by quoting it, within the length of a question', () => {
        expect(whyQuestion('Thread 4 holds the lock.')).toBe(
            'Why do you say “Thread 4 holds the lock.”? Show which results support it, and read more of the dump if they do not settle it.',
        );
        expect(whyQuestion('x'.repeat(5000)).length).toBeLessThanOrEqual(MAX_QUESTION);
    });
});

describe('The Ask AI panel', () => {
    afterEach(() => {
        setAiSettings(DEFAULT_SETTINGS);
    });

    const render = (session: AskSession | null, at: Place = objectPlace(OBJECT)) => {
        const go = vi.fn();
        const explorer: Explorer = { go, replace: go, session: null, dumpPath: '/dumps/dump.dmp' };
        const markup = renderToStaticMarkup(
            <ExploreContext value={explorer}>
                <PlaceContext value={at}>
                    <AskPanel session={session} report={null} heading={{ current: null }} onClose={() => undefined} onEvidence={() => undefined} />
                </PlaceContext>
            </ExploreContext>,
        );
        return { markup, text: wordsOf(markup) };
    };

    it('asks for a model before anything else, while AI help is off', () => {
        const { text } = render(new AskSession(host().client, 'h-1'));
        expect(text).toContain('AI help is off. A language model answers');
        expect(text).toContain('Turn it on and choose a model first.');
        expect(text).toContain('Set up AI help');
        expect(text).not.toContain('Suggested');
    });

    it('offers questions about the place on screen, says where they go, and whether they follow the conversation', async () => {
        setAiSettings({ on: true, place: 'ollama', model: '' });
        const { client, calls } = host();
        const session = new AskSession(client, 'h-1');
        const shown = render(session);
        let text = shown.text;
        expect(text).toContain(`Your next question is about the object at ${OBJECT} the whole dump`);
        expect(text).toContain('Why is this object still alive?');
        expect(text).toContain('Asks qwen3.5:9b, in Ollama on this machine. Nothing leaves this machine.');
        expect(shown.markup).not.toContain('New conversation');

        text = render(session, { tab: 'report' }).text;
        expect(text).toContain('Your next question is about the whole dump . To ask about an object');
        expect(text).toContain('What is wrong with this process?');

        session.ask('Why is this object still alive?', place, { provider: 'ollama' }, EVERYTHING);
        calls[0]?.resolve(answered());
        await tick();
        text = render(session).text;
        expect(text).toContain('Follows the conversation above: the model remembers it.');
        expect(text).toContain('New conversation');

        setAiSettings({ place: 'openai', model: 'gpt-test' });
        text = render(session).text;
        expect(text).toContain('Asks gpt-test, at api.openai.com, a service on the internet. Starts a new conversation, because the AI settings changed.');
    });

    it('says how many results reached the model after a failed request, the way to the settings, and that AI help is experimental', async () => {
        setAiSettings({ on: true, place: 'ollama', model: '' });
        const { client, calls } = host();
        const session = new AskSession(client, 'h-1');
        session.ask('Why?', null, ollama, EVERYTHING);
        calls[0]?.progress(progress({ calling: { observationId: 'O1', origin: 'opening', tool: 'analyze_dump', arguments: {}, reason: null } }));
        calls[0]?.progress(progress({ asking: 1 }));
        calls[0]?.reject(new HostError('ask', -32000, 'The request to http://127.0.0.1:9/ failed: Connection refused', null));
        await tick();
        const { text, markup } = render(session);
        expect(text).toContain('What DumpMiner read: 1 result, none of which reached the model');
        expect(text).not.toContain('What the model read');
        expect(markup).toContain('aria-label="What DumpMiner read"');
        expect(text).toContain('The request to http://127.0.0.1:9/ failed: Connection refused');
        expect(text).toContain('AI help settings');
        expect(text).toContain('Experimental');
        expect(text).toContain('How often qwen3.5:9b was right');
    });

    it('shows the answer first, links what it mentions, groups the statements and keeps the rejected ones apart, as text', async () => {
        setAiSettings({ on: true, place: 'ollama', model: '' });
        const { client, calls } = host();
        const session = new AskSession(client, 'h-1');
        session.ask('Why is this object still alive?', place, { provider: 'ollama' }, EVERYTHING);
        calls[0]?.progress(
            progress({ calling: { observationId: 'O6', origin: 'model', tool: 'get_finding', arguments: { findingId: 'F1' }, reason: 'To see the lock.' } }),
        );
        const waiting = render(session).text;
        expect(waiting).toContain('Read finding F1 (reading) To see the lock.');
        expect(waiting).toContain('Reading the dump…');
        expect(waiting).toContain('Stop');

        calls[0]?.resolve(answered());
        await tick();
        const { text, markup } = render(session);
        expect(text).toContain(`Thread 4 keeps the object at ${OBJECT} alive. ${MARKUP}`);
        expect(markup).not.toContain('<img');
        expect(text).toContain('(rests on O6, read finding f1)');
        expect(markup).toContain('class="go"');
        expect(markup).toContain('class="go mono"');
        // Each name the statement cites is marked as the AI's, around its link.
        expect(markup).toMatch(/<mark class="ai-mark"><[^>]*class="go mono"/);
        expect(text).toContain('What to check or change next');
        expect(text).toContain('1 statement rejected by the evidence check');
        expect(text).toContain('What the model read: 1 result');
        expect(text).toContain('What was sent');
        expect(text.indexOf('keeps the object')).toBeLessThan(text.indexOf('What to check or change next'));
    });

    it('goes on from the latest answer only: why each statement holds, and the places it names to ask about next', async () => {
        setAiSettings({ on: true, place: 'ollama', model: '' });
        const { client, calls } = host();
        const session = new AskSession(client, 'h-1');
        session.ask('Why is this object still alive?', place, { provider: 'ollama' }, EVERYTHING);
        calls[0]?.resolve(answered());
        await tick();
        let { text, markup } = render(session);
        // The summary and the accepted suggestion; not the rejected statement.
        expect(markup.match(/>Why\?</g)).toHaveLength(2);
        expect(markup).toContain(`aria-label="Why? Release the lock in Shop.Cart.Add."`);
        expect(markup).not.toContain('aria-label="Why? Thread 9 holds it too."');
        expect(text).toContain('Ask next about a place this answer names: thread 4 the Cart objects');

        // While the next question is answered, nothing else can be asked.
        session.followUp('Is it part of the problem?', null);
        ({ markup } = render(session));
        expect(markup.match(/<button[^>]*disabled=""[^>]*>Why\?</g)).toHaveLength(2);
        expect(markup).toMatch(/<button[^>]*disabled=""[^>]*>thread 4</);

        calls[1]?.resolve(answered('Is it part of the problem?'));
        await tick();
        ({ text, markup } = render(session));
        expect(markup.match(/>Why\?</g)).toHaveLength(2);
        expect(text.match(/Ask next about a place this answer names/g)).toHaveLength(1);
        expect(text.lastIndexOf('Ask next about')).toBeGreaterThan(text.indexOf('“Is it part of the problem?”'.slice(1, -1)));

        // With another model the next question starts a new conversation, so nothing goes on from the answer.
        setAiSettings({ on: true, place: 'ollama', model: 'another-model' });
        ({ text, markup } = render(session));
        expect(markup).not.toContain('>Why?<');
        expect(text).not.toContain('Ask next about');
        expect(text).toContain('Starts a new conversation');
    });

    it('says when a question went on in a new window, with what came along and what the model can no longer cite', async () => {
        setAiSettings({ on: true, place: 'ollama', model: '' });
        const { client, calls } = host();
        const session = new AskSession(client, 'h-1');
        session.ask('Why is this object still alive?', place, { provider: 'ollama' }, EVERYTHING);
        const investigation = answered();
        calls[0]?.resolve({
            ...investigation,
            sent: { ...investigation.sent, carried: { questions: 2, questionsLeftOut: 1, results: ['O1', 'O6'], dropped: ['O2', 'O3'] } },
        });
        await tick();
        const { text } = render(session);
        expect(text).toContain(
            'The conversation had run out of room, so this question went on in a new one with what the evidence check accepted of 2 earlier answers (1 older question left out), and O1, O6 shown again. The model can no longer cite O2, O3.',
        );
        expect(carriedWords({ questions: 0, questionsLeftOut: 0, results: [], dropped: [] })).toBe(
            'The conversation had run out of room, so this question went on in a new one with none of the earlier answers, since none had a statement the evidence check accepted.',
        );
    });

    it('offers the questions the model suggests asking next, each asked at once about its place', async () => {
        setAiSettings({ on: true, place: 'ollama', model: '' });
        const { client, calls } = host();
        const session = new AskSession(client, 'h-1');
        session.ask('Why is this object still alive?', place, { provider: 'ollama' }, EVERYTHING);
        const investigation = answered();
        const suggested = [
            { question: 'What is thread 4 doing?', about: { kind: 'thread', value: '4' } },
            { question: 'Which threads wait?', about: null },
        ] as const;
        calls[0]?.resolve({ ...investigation, answer: investigation.answer && { ...investigation.answer, nextQuestions: [...suggested] } });
        await tick();
        const { text, markup } = render(session);
        expect(text).toContain(
            'Questions the model suggests asking next, each asked at once: What is thread 4 doing? About thread 4. Which threads wait? About the whole dump.',
        );
        expect(markup.match(/class="react-aria-Button suggestion"[^>]*>What is thread 4 doing\?</g)).toHaveLength(1);
    });

    it('says when the dump cannot tell, and what to capture next time', async () => {
        setAiSettings({ on: true, place: 'ollama', model: '' });
        const { client, calls } = host();
        const session = new AskSession(client, 'h-1');
        session.ask('Why?', null, { provider: 'ollama' }, EVERYTHING);
        const investigation = answered('Why?');
        const summary = investigation.answer?.summary ?? answered().answer?.summary;
        if (summary === undefined) {
            throw new Error('The test investigation has an answer.');
        }

        calls[0]?.resolve({
            ...investigation,
            answer: {
                summary: {
                    ...summary,
                    status: 'rejected',
                    rejection: { code: 'ungrounded-address', message: '0x1 is not in what it cites.' },
                    mentions: null,
                },
                cannotTell: true,
                nextQuestions: null,
            },
            nextCapture: [
                {
                    id: 'full-dump',
                    title: 'A full dump',
                    reason: 'To read the stacks.',
                    commands: [{ platform: 'any', command: 'dotnet-dump collect -p <pid> --type Full' }],
                },
            ],
        });
        await tick();
        const { text } = render(session);
        expect(text).toContain('Rejected by the evidence check: 0x1 is not in what it cites. Do not rely on this answer.');
        expect(text).toContain('This dump cannot tell. What to capture next time:');
        expect(text).toContain('A full dump : To read the stacks.');
        expect(text).toContain('dotnet-dump collect -p <pid> --type Full');
    });
});

describe('The report with AI help', () => {
    afterEach(() => {
        setAiSettings(DEFAULT_SETTINGS);
    });

    const report = () => structuredClone(goldenReport) as unknown as AnalysisReport;
    const render = (ask: boolean) =>
        wordsOf(
            renderToStaticMarkup(
                <AskContext value={ask ? { about: () => undefined } : null}>
                    <Report report={report()} catalog={goldenCatalog as unknown as RuleCatalog} />
                </AskContext>,
            ),
        );

    it('offers to explain the verdict and each finding in Ask AI only with AI help on, on the screen of a dump', () => {
        expect(render(true)).not.toContain('Explain this');
        setAiSettings({ on: true });
        const text = render(true);
        expect(text).toContain('Explain this verdict');
        expect(text.split('Explain this finding').length - 1).toBe(report().findings.length);
        expect(render(false)).not.toContain('Explain this');
    });
});
