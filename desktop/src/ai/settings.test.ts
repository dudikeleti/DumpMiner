import { afterEach, describe, expect, it, vi } from 'vitest';
import { DEFAULT_SETTINGS, isLocalUrl, modelChoice, OPENAI_ENDPOINT, settingsProblem, type AiSettings } from './settings';

const settings = (change: Partial<AiSettings>): AiSettings => ({ ...DEFAULT_SETTINGS, on: true, ...change });

describe('AI notes settings', () => {
    afterEach(() => {
        vi.unstubAllGlobals();
        vi.resetModules();
    });

    it('are off until the user turns them on', () => {
        expect(DEFAULT_SETTINGS.on).toBe(false);
    });

    it('ask Ollama on the host’s own endpoint, with the host’s default model unless one is named', () => {
        expect(modelChoice(settings({ place: 'ollama' }))).toEqual({ provider: 'ollama' });
        expect(modelChoice(settings({ place: 'ollama', model: ' qwen3.5:4b ' }))).toEqual({ provider: 'ollama', model: 'qwen3.5:4b' });
    });

    it('name the server on this machine, or OpenAI’s own endpoint, and never a key', () => {
        expect(modelChoice(settings({ place: 'local', model: 'm', endpoint: ' http://127.0.0.1:1234/v1 ' }))).toEqual({
            provider: 'openai',
            model: 'm',
            endpoint: 'http://127.0.0.1:1234/v1',
        });
        expect(modelChoice(settings({ place: 'openai', model: 'gpt' }))).toEqual({ provider: 'openai', model: 'gpt', endpoint: OPENAI_ENDPOINT });
    });

    it('say what is missing before a model can be asked', () => {
        expect(settingsProblem(settings({ place: 'ollama' }))).toBeNull();
        expect(settingsProblem(settings({ place: 'openai' }))).toBe('Choose a model.');
        expect(settingsProblem(settings({ place: 'local', model: 'm', endpoint: 'https://models.example.com/v1' }))).toMatch(/on this machine/);
        expect(settingsProblem(settings({ place: 'local', model: 'm', endpoint: 'http://localhost:1234/v1' }))).toBeNull();
    });

    it('take only addresses on this machine for a local server', () => {
        expect(isLocalUrl('http://127.0.0.1:8080/v1')).toBe(true);
        expect(isLocalUrl('http://[::1]:8080/v1')).toBe(true);
        expect(isLocalUrl('http://192.168.1.20:8080/v1')).toBe(false);
        expect(isLocalUrl('ftp://localhost/v1')).toBe(false);
        expect(isLocalUrl('not a url')).toBe(false);
    });

    it('start from the defaults when what is stored is not settings', async () => {
        vi.stubGlobal('localStorage', { getItem: () => '{"on":"yes","place":"elsewhere","model":3}', setItem: () => undefined });
        expect((await import('./settings')).aiSettings()).toEqual(DEFAULT_SETTINGS);
    });

    it('are kept for the next start, without a secret', async () => {
        const store = new Map<string, string>();
        vi.stubGlobal('localStorage', { getItem: (key: string) => store.get(key) ?? null, setItem: (key: string, value: string) => store.set(key, value) });
        const first = await import('./settings');
        first.setAiSettings({ on: true, place: 'openai', model: 'gpt' });
        vi.resetModules();

        const next = await import('./settings');

        expect(next.aiSettings()).toEqual({ ...DEFAULT_SETTINGS, on: true, place: 'openai', model: 'gpt' });
        expect(Object.keys(JSON.parse(store.get('dumpminer.ai') ?? '{}') as object).sort()).toEqual(['endpoint', 'model', 'on', 'place']);
    });

    it('start off where storage refuses access', async () => {
        vi.stubGlobal('localStorage', {
            getItem: () => {
                throw new Error('denied');
            },
        });
        expect((await import('./settings')).aiSettings().on).toBe(false);
    });
});
