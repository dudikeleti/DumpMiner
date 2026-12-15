import { describe, expect, it } from 'vitest';
import type { ModelList } from '../host/protocol';
import { aiState, modelName, type Check } from './model-check';
import { DEFAULT_SETTINGS, type AiSettings } from './settings';

const settings = (change: Partial<AiSettings>): AiSettings => ({ ...DEFAULT_SETTINGS, on: true, ...change });
const list = (change: Partial<ModelList>): Check => ({
    phase: 'listed',
    list: {
        provider: 'ollama',
        endpoint: 'http://127.0.0.1:11434',
        isLocal: true,
        apiKeyVariable: null,
        apiKeyFound: false,
        apiKeySource: null,
        models: [{ name: 'qwen3.5:9b', recommended: true, sizeBytes: 6_600_000_000 }],
        error: null,
        ...change,
    },
});

describe('AI help state', () => {
    it('is on only when the place answered and lists the model that would be asked', () => {
        expect(aiState(settings({}), list({}))).toEqual({ ready: true, label: 'on', problem: null });
        expect(aiState({ ...settings({}), on: false }, list({}))).toMatchObject({ ready: false, label: 'off' });
        expect(aiState(settings({}), null)).toMatchObject({ ready: false, label: 'checking…' });
        expect(aiState(settings({}), { phase: 'checking' })).toMatchObject({ ready: false, label: 'checking…' });
    });

    it('says when the place does not answer, or lacks the key or the model, with what is wrong', () => {
        const down = list({ models: [], error: { code: 'ai-unreachable', message: 'Ollama does not answer at http://127.0.0.1:9/.', hint: null } });
        expect(aiState(settings({}), down)).toEqual({ ready: false, label: 'not answering', problem: 'Ollama does not answer at http://127.0.0.1:9/.' });
        expect(aiState(settings({}), { phase: 'failed', message: 'The host stopped.' })).toMatchObject({
            label: 'not answering',
            problem: 'Ollama on this machine could not be asked: The host stopped.',
        });
        const noKey = list({ provider: 'openai', models: [], error: { code: 'ai-key-missing', message: 'OPENAI_API_KEY is not set.', hint: null } });
        expect(aiState(settings({ place: 'openai', model: 'gpt-test' }), noKey)).toMatchObject({ label: 'no key', problem: 'OPENAI_API_KEY is not set.' });
        expect(aiState(settings({}), list({ models: [{ name: 'llama3', recommended: false, sizeBytes: null }] }))).toMatchObject({
            label: 'no model',
            problem: expect.stringContaining('Ollama does not have qwen3.5:9b') as unknown,
        });
        expect(aiState(settings({ model: 'gone' }), list({}))).toMatchObject({
            label: 'no model',
            problem: expect.stringContaining('does not list gone') as unknown,
        });
        expect(aiState(settings({ place: 'openai' }), list({}))).toMatchObject({ label: 'not set up', problem: 'Choose a model.' });
        // A missing key comes before a model, which only a key lists.
        expect(aiState(settings({ place: 'openai' }), noKey)).toMatchObject({ label: 'no key' });
        expect(aiState(settings({ place: 'local', model: 'm', endpoint: 'https://models.example.com/v1' }), null)).toMatchObject({ label: 'not set up' });
    });

    it('names the model that would answer: the chosen one, or Ollama’s default', () => {
        expect(modelName(settings({}))).toBe('qwen3.5:9b');
        expect(modelName(settings({ model: ' llama3 ' }))).toBe('llama3');
        expect(modelName(settings({ place: 'openai' }))).toBeNull();
    });
});
