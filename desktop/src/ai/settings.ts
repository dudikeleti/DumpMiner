import { useSyncExternalStore } from 'react';
import type { ModelChoice } from '../host/protocol';

/**
 * Where the model runs. The app sends only to a model on this machine or to OpenAI's own API; the host refuses any
 * other destination, whatever the page asks for.
 */
export type ModelPlace = 'ollama' | 'local' | 'openai';

/** The AI help settings. No secret is among them: the host reads API keys from its own environment. */
export interface AiSettings {
    /** AI help is off until the user turns them on. */
    readonly on: boolean;
    readonly place: ModelPlace;
    /** The model's name, chosen from the place's list; empty for the host's default, which only Ollama has. */
    readonly model: string;
    /** The OpenAI-compatible server on this machine, for `local`. */
    readonly endpoint: string;
}

export const OPENAI_ENDPOINT = 'https://api.openai.com/v1';
export const DEFAULT_OLLAMA_MODEL = 'qwen3.5:9b';
/** What the default model takes on disk, as ollama.com lists its default tag (December 2026). */
export const DEFAULT_OLLAMA_MODEL_SIZE = '6.6 GB';
/** The OpenAI-compatible servers people run on their own machine, each at the address it listens on by default. */
export const LOCAL_SERVERS = [
    { name: 'LM Studio', endpoint: 'http://127.0.0.1:1234/v1' },
    { name: 'llama.cpp', endpoint: 'http://127.0.0.1:8080/v1' },
    { name: 'vLLM', endpoint: 'http://127.0.0.1:8000/v1' },
] as const;

export const DEFAULT_SETTINGS: AiSettings = { on: false, place: 'ollama', model: '', endpoint: LOCAL_SERVERS[0].endpoint };

const KEY = 'dumpminer.ai';
const listeners = new Set<() => void>();
const PLACES: readonly ModelPlace[] = ['ollama', 'local', 'openai'];

// Storage can be missing, refuse access or hold something else: the notes then start off.
function stored(): AiSettings {
    try {
        const value = JSON.parse(globalThis.localStorage.getItem(KEY) ?? 'null') as Partial<AiSettings> | null;
        if (value === null || typeof value !== 'object') {
            return DEFAULT_SETTINGS;
        }

        return {
            on: value.on === true,
            place: PLACES.find((place) => place === value.place) ?? DEFAULT_SETTINGS.place,
            model: typeof value.model === 'string' ? value.model : DEFAULT_SETTINGS.model,
            endpoint: typeof value.endpoint === 'string' ? value.endpoint : DEFAULT_SETTINGS.endpoint,
        };
    } catch {
        return DEFAULT_SETTINGS;
    }
}

let settings = stored();
let dialogOpen = false;

function notify(): void {
    for (const listener of listeners) {
        listener();
    }
}

/** Changes the AI help settings and keeps them for the next start. */
export function setAiSettings(change: Partial<AiSettings>): void {
    settings = { ...settings, ...change };
    try {
        globalThis.localStorage.setItem(KEY, JSON.stringify(settings));
    } catch {
        // Kept for this window only.
    }

    notify();
}

/** Opens or closes the settings dialog, which the header shows, from anywhere in the page. */
export function showAiSettings(open: boolean): void {
    dialogOpen = open;
    notify();
}

const subscribe = (listener: () => void): (() => void) => {
    listeners.add(listener);
    return () => {
        listeners.delete(listener);
    };
};

/** The settings now, outside React. */
export const aiSettings = (): AiSettings => settings;

export const useAiSettings = (): AiSettings =>
    useSyncExternalStore(
        subscribe,
        () => settings,
        () => settings,
    );

export const useAiSettingsOpen = (): boolean =>
    useSyncExternalStore(
        subscribe,
        () => dialogOpen,
        () => dialogOpen,
    );

/** What the host is asked to use for these settings. */
export function modelChoice(value: AiSettings): ModelChoice {
    // Left out when empty, for the host's default.
    const model = value.model.trim() === '' ? {} : { model: value.model.trim() };
    switch (value.place) {
        case 'ollama':
            // The endpoint is the host's: OLLAMA_HOST, or Ollama's own port on this machine.
            return { provider: 'ollama', ...model };
        case 'local':
            return { provider: 'openai', ...model, endpoint: value.endpoint.trim() };
        case 'openai':
            return { provider: 'openai', ...model, endpoint: OPENAI_ENDPOINT };
    }
}

/** Why the settings cannot be used yet; null when they can. */
export function settingsProblem(value: AiSettings): string | null {
    if (value.place !== 'ollama' && value.model.trim() === '') {
        return 'Choose a model.';
    }

    if (value.place === 'local' && !isLocalUrl(value.endpoint.trim())) {
        return 'Give the address of the server on this machine, such as http://127.0.0.1:1234/v1.';
    }

    return null;
}

/** Whether `text` is an http or https URL on this machine; the host checks the same and decides. */
export function isLocalUrl(text: string): boolean {
    try {
        const url = new URL(text);
        return (url.protocol === 'http:' || url.protocol === 'https:') && ['localhost', '127.0.0.1', '[::1]'].includes(url.hostname);
    } catch {
        return false;
    }
}
