import { describe, expect, it, vi } from 'vitest';
import { HostError, type HostClient } from '../host/client';
import type { ExplainParams, Explanation } from '../host/protocol';
import golden from '../../../tests/golden/0.2/explanation.json';
import { AiNotes } from './notes';

const answer = () => structuredClone(golden) as unknown as Explanation;
const preview = () => ({ ...answer(), status: 'not-sent', statements: [] }) as unknown as Explanation;
const tick = () => new Promise((resolve) => setTimeout(resolve, 0));
const cancelled = () => new HostError('explain', -32000, 'The explain request was cancelled.', { code: 'cancelled', message: 'cancelled', hint: null });

/** A host whose explain requests wait for the test; an aborted signal fails a request as the host does. */
function host() {
    const calls: { params: ExplainParams; signal: AbortSignal | undefined; resolve: (value: Explanation) => void; reject: (error: unknown) => void }[] = [];
    const explain = vi.fn(
        (params: ExplainParams, signal?: AbortSignal) =>
            new Promise<Explanation>((resolve, reject) => {
                calls.push({ params, signal, resolve, reject });
                signal?.addEventListener('abort', () => {
                    reject(cancelled());
                });
            }),
    );
    return { client: { explain } as unknown as HostClient, calls, explain };
}

const ollama = { provider: 'ollama' } as const;

describe('AiNotes', () => {
    it('prepares what would be sent, and sends nothing until asked', async () => {
        const { client, calls } = host();
        const notes = new AiNotes(client, 'h-1');

        const draft = notes.ask({ kind: 'finding', findingId: 'F2' }, ollama);

        expect(calls.map((c) => c.params)).toEqual([
            { handle: 'h-1', provider: 'ollama', findingIds: ['F2'], includeExceptionMessages: false, includePaths: false, send: false },
        ]);
        expect(draft.state.phase).toBe('preparing');
        calls[0]?.resolve(preview());
        await tick();
        expect(draft.state).toMatchObject({ phase: 'preview', error: null });
        expect(notes.getSnapshot().draft).toBe(draft);
        expect(notes.getSnapshot().notes.size).toBe(0);
        expect(calls).toHaveLength(1);
    });

    it('prepares again for other options, and shows only the latest preview', async () => {
        const { client, calls } = host();
        const notes = new AiNotes(client, 'h-1');
        const draft = notes.ask({ kind: 'verdict' }, ollama);

        draft.setOptions({ includeExceptionMessages: true });
        draft.setOptions({ question: '  Why did it hang?  ' });
        const latest = preview();
        calls[2]?.resolve(latest);
        calls[0]?.resolve(preview());
        calls[1]?.resolve(preview());
        await tick();

        expect(calls[2]?.params).toEqual({
            handle: 'h-1',
            provider: 'ollama',
            question: 'Why did it hang?',
            includeExceptionMessages: true,
            includePaths: false,
            send: false,
        });
        expect(draft.state.preview).toBe(latest);
        expect(draft.state.phase).toBe('preview');
    });

    it('sends with the options of the preview and shows the note on its target', async () => {
        const { client, calls } = host();
        const notes = new AiNotes(client, 'h-1');
        const draft = notes.ask({ kind: 'verdict' }, { provider: 'openai', model: 'm', endpoint: 'https://api.openai.com/v1' });
        draft.setOptions({ includePaths: true });
        calls[1]?.resolve(preview());
        await tick();

        notes.send();

        expect(notes.getSnapshot()).toMatchObject({ draft: null });
        expect(notes.getSnapshot().notes.get('verdict')).toBe(draft);
        expect(calls[2]?.params).toEqual({
            handle: 'h-1',
            provider: 'openai',
            model: 'm',
            endpoint: 'https://api.openai.com/v1',
            includeExceptionMessages: false,
            includePaths: true,
            send: true,
        });
        expect(draft.state.phase).toBe('asking');
        draft.setOptions({ includePaths: false });
        expect(calls).toHaveLength(3);

        const explained = answer();
        calls[2]?.resolve(explained);
        await tick();
        expect(draft.state).toMatchObject({ phase: 'done', answer: explained });
    });

    it('does not send a draft whose preview is not ready', () => {
        const { client, calls } = host();
        const notes = new AiNotes(client, 'h-1');
        notes.ask({ kind: 'verdict' }, ollama);

        notes.send();

        expect(calls).toHaveLength(1);
        expect(notes.getSnapshot().notes.size).toBe(0);
    });

    it('drops a draft that is cancelled, with nothing sent', async () => {
        const { client, calls } = host();
        const notes = new AiNotes(client, 'h-1');
        notes.ask({ kind: 'verdict' }, ollama);
        calls[0]?.resolve(preview());
        await tick();

        notes.discardDraft();

        expect(notes.getSnapshot()).toMatchObject({ draft: null });
        expect(calls.every((c) => c.params.send === false)).toBe(true);
    });

    it('stops waiting for the model when asked, and when a new note replaces it or it is dismissed', async () => {
        const { client, calls } = host();
        const notes = new AiNotes(client, 'h-1');
        const send = async (findingId: string) => {
            const draft = notes.ask({ kind: 'finding', findingId }, ollama);
            calls.at(-1)?.resolve(preview());
            await tick();
            notes.send();
            return draft;
        };

        const first = await send('F1');
        first.stop();
        await tick();
        expect(first.state.phase).toBe('stopped');

        const second = await send('F1');
        const third = await send('F1');
        await tick();
        expect(second.state.phase).toBe('stopped');
        expect(notes.getSnapshot().notes.get('finding:F1')).toBe(third);

        notes.dismiss({ kind: 'finding', findingId: 'F1' });
        await tick();
        expect(third.state.phase).toBe('stopped');
        expect(notes.getSnapshot().notes.size).toBe(0);
    });

    it('shows why the host refused, with its hint, and can prepare again before sending', async () => {
        const { client, calls } = host();
        const notes = new AiNotes(client, 'h-1');
        const draft = notes.ask({ kind: 'verdict' }, { provider: 'openai', endpoint: 'https://api.openai.com/v1' });
        calls[0]?.reject(
            new HostError('explain', -32000, 'No model was chosen for the OpenAI provider.', {
                code: 'ai-not-configured',
                message: 'No model was chosen for the OpenAI provider.',
                hint: 'Choose a model in the AI settings.',
            }),
        );
        await tick();
        expect(draft.state).toMatchObject({
            phase: 'failed',
            preview: null,
            error: { message: 'No model was chosen for the OpenAI provider.', hint: 'Choose a model in the AI settings.' },
        });

        draft.setOptions({ includePaths: true });
        expect(calls).toHaveLength(2);
    });

    it('keeps the explanation of a model that failed, since it records what was sent', async () => {
        const { client, calls } = host();
        const notes = new AiNotes(client, 'h-1');
        const draft = notes.ask({ kind: 'verdict' }, ollama);
        calls[0]?.resolve(preview());
        await tick();
        notes.send();
        const failed = {
            ...answer(),
            status: 'failed',
            statements: [],
            error: { code: 'ai-unavailable', message: 'down', hint: null },
        } as unknown as Explanation;

        calls[1]?.resolve(failed);
        await tick();

        expect(draft.state).toMatchObject({ phase: 'done', answer: failed });
    });

    it('stops every wait when the report is left', async () => {
        const { client, calls } = host();
        const notes = new AiNotes(client, 'h-1');
        notes.ask({ kind: 'verdict' }, ollama);
        calls[0]?.resolve(preview());
        await tick();
        notes.send();

        notes.close();

        expect(calls[1]?.signal?.aborted).toBe(true);
    });
});
