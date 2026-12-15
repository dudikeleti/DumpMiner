import { useEffect, useSyncExternalStore } from 'react';
import type { HostClient } from '../host/client';
import type { ModelList } from '../host/protocol';
import { useKeyChanges } from './key-window';
import { DEFAULT_OLLAMA_MODEL, isLocalUrl, modelChoice, settingsProblem, type AiSettings } from './settings';

/** What the host found for the chosen model place; null before it is asked. */
export type Check =
    { readonly phase: 'checking' } | { readonly phase: 'listed'; readonly list: ModelList } | { readonly phase: 'failed'; readonly message: string };

/**
 * One check for the whole page: the header, the settings and the Ask AI panel all show the same answer, and "Check
 * again" anywhere updates them all.
 */
let attempt = 0;
let result: { readonly key: string; readonly check: Check } | null = null;
const listeners = new Set<() => void>();

function notify(): void {
    for (const listener of listeners) {
        listener();
    }
}

const subscribe = (listener: () => void): (() => void) => {
    listeners.add(listener);
    return () => {
        listeners.delete(listener);
    };
};

/** Asks the host about the chosen place again, as after the person started Ollama or changed the key. */
export function checkModelsAgain(): void {
    attempt += 1;
    notify();
}

/** The key of what is asked: the place and its address, and the attempt; null when nothing can be asked. */
function checkKey(client: HostClient | null, settings: AiSettings, extra: number): string | null {
    const askable = client !== null && settings.on && (settings.place !== 'local' || isLocalUrl(settings.endpoint.trim()));
    return askable ? JSON.stringify([settings.place, modelChoice(settings).endpoint ?? null, attempt + extra]) : null;
}

let knownClient: HostClient | null = null;

/** The question on its way, which a newer one replaces: only the latest place and address count. */
let pending: { readonly key: string; readonly stop: () => void } | null = null;

function ensure(client: HostClient, key: string, settings: AiSettings): void {
    if (result?.key === key || pending?.key === key) {
        return;
    }

    pending?.stop();
    const { provider, endpoint } = modelChoice(settings);
    const controller = new AbortController();
    const settle = (check: Check) => {
        if (pending?.key === key) {
            pending = null;
            result = { key, check };
            notify();
        }
    };
    // An address is asked once the user stops typing it.
    const timer = setTimeout(
        () => {
            client
                .models(
                    { ...(provider !== undefined && { provider }), ...(settings.place === 'local' && endpoint !== undefined && { endpoint }) },
                    controller.signal,
                )
                .then((list) => {
                    settle({ phase: 'listed', list });
                })
                .catch((error: unknown) => {
                    if (!controller.signal.aborted) {
                        settle({ phase: 'failed', message: error instanceof Error ? error.message : String(error) });
                    }
                });
        },
        settings.place === 'local' ? 500 : 0,
    );
    pending = {
        key,
        stop: () => {
            clearTimeout(timer);
            controller.abort();
        },
    };
}

/**
 * Asks the host what the chosen place has: whether it answers, whether the key it needs is set, and its models. Asks
 * again when the place or the address changes, after `checkModelsAgain`, and when the key window saved or removed a key.
 */
export function useModelCheck(given: HostClient | null, settings: AiSettings): Check | null {
    const keyChanges = useKeyChanges();
    // The page has one host: views that have no client of their own see the check the header asked for.
    useEffect(() => {
        if (given !== null && given !== knownClient) {
            knownClient = given;
            notify();
        }
    }, [given]);
    const known = useSyncExternalStore(
        subscribe,
        () => knownClient,
        () => knownClient,
    );
    const client = given ?? known;
    useSyncExternalStore(
        subscribe,
        () => attempt,
        () => attempt,
    );
    const shown = useSyncExternalStore(
        subscribe,
        () => result,
        () => result,
    );
    const key = checkKey(client, settings, keyChanges);
    useEffect(() => {
        if (key !== null && client !== null) {
            ensure(client, key, settings);
        }
        // The key covers what the question depends on.
        // eslint-disable-next-line react-hooks/exhaustive-deps
    }, [client, key]);
    if (key === null) {
        return null;
    }

    return shown?.key === key ? shown.check : { phase: 'checking' };
}

/** The model that answers with these settings: the chosen one, or Ollama's default when none is chosen. */
export function modelName(settings: AiSettings): string | null {
    const chosen = settings.model.trim();
    return chosen !== '' ? chosen : settings.place === 'ollama' ? DEFAULT_OLLAMA_MODEL : null;
}

/** Whether AI help can answer now, in the words the header and the Ask AI panel show. */
export interface AiState {
    /** True only when the place answered and lists the model that would be asked. */
    readonly ready: boolean;
    /** A few words for the header: "on", "off", "checking…", "not answering", … */
    readonly label: string;
    /** What is wrong and what helps, in a sentence; null when ready or off. */
    readonly problem: string | null;
}

/** Whether AI help can answer now, from the settings and the page's check of their place. */
export function useAiState(settings: AiSettings, client: HostClient | null = null): AiState {
    return aiState(settings, useModelCheck(client, settings));
}

/** What the settings and the latest check of their place say about AI help. */
export function aiState(settings: AiSettings, check: Check | null): AiState {
    if (!settings.on) {
        return { ready: false, label: 'off', problem: null };
    }

    // An address that is not on this machine is never asked.
    const setup = settingsProblem(settings);
    if (setup !== null && settings.place === 'local') {
        return { ready: false, label: 'not set up', problem: setup };
    }

    const where = placeName(settings);
    if (check === null || check.phase === 'checking') {
        return { ready: false, label: 'checking…', problem: null };
    }

    if (check.phase === 'failed') {
        return { ready: false, label: 'not answering', problem: `${where} could not be asked: ${check.message}` };
    }

    const { list } = check;
    if (list.error !== null) {
        if (settings.place === 'openai' && !list.apiKeyFound) {
            return { ready: false, label: 'no key', problem: list.error.message };
        }

        return { ready: false, label: 'not answering', problem: list.error.message };
    }

    if (setup !== null) {
        return { ready: false, label: 'not set up', problem: setup };
    }

    const model = modelName(settings);
    if (list.models.length === 0 || model === null) {
        return { ready: false, label: 'no model', problem: `${where} has no model that can answer yet.` };
    }

    if (!list.models.some((m) => m.name === model)) {
        return {
            ready: false,
            label: 'no model',
            problem:
                settings.place === 'ollama' && settings.model.trim() === ''
                    ? `Ollama does not have ${model}, the model DumpMiner uses unless you choose one: download it or choose another in AI help.`
                    : `${where} does not list ${model} any more: choose another model in AI help.`,
        };
    }

    return { ready: true, label: 'on', problem: null };
}

function placeName(settings: AiSettings): string {
    switch (settings.place) {
        case 'ollama':
            return 'Ollama on this machine';
        case 'local':
            return `The server at ${settings.endpoint.trim()}`;
        case 'openai':
            return 'OpenAI';
    }
}
