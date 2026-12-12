import { useSyncExternalStore } from 'react';
import type { HostClient } from '../host/client';
import type { PullProgress } from '../host/protocol';

/**
 * The download of the default Ollama model. It lives outside the settings dialog, so closing the dialog does not stop
 * it; only Stop does, or the end of the host.
 */
export type Download =
    | { readonly phase: 'idle' }
    | { readonly phase: 'downloading'; readonly model: string; readonly status: string; readonly completedBytes: number; readonly totalBytes: number }
    | { readonly phase: 'done'; readonly model: string }
    | { readonly phase: 'failed'; readonly model: string; readonly message: string };

const IDLE: Download = { phase: 'idle' };
let current: Download = IDLE;
let abort: AbortController | null = null;
const listeners = new Set<() => void>();

function set(value: Download): void {
    current = value;
    for (const listener of listeners) {
        listener();
    }
}

/**
 * The whole download so far: a model downloads in parts, one after another, each with its own size, so the sum of the
 * parts seen so far is the most that is known.
 */
export function sumParts(parts: ReadonlyMap<string, { completed: number; total: number }>): { completedBytes: number; totalBytes: number } {
    let completedBytes = 0;
    let totalBytes = 0;
    for (const part of parts.values()) {
        completedBytes += part.completed;
        totalBytes += part.total;
    }

    return { completedBytes, totalBytes };
}

/** Starts downloading `model` through the host, unless a download runs. Resolves when it ends: true when the model is there. */
export async function startDownload(client: HostClient, model: string): Promise<boolean> {
    if (current.phase === 'downloading') {
        return false;
    }

    const controller = new AbortController();
    abort = controller;
    const parts = new Map<string, { completed: number; total: number }>();
    set({ phase: 'downloading', model, status: 'Starting', completedBytes: 0, totalBytes: 0 });
    const onStep = (step: PullProgress) => {
        if (step.part !== null && step.totalBytes !== null) {
            parts.set(step.part, { completed: step.completedBytes ?? 0, total: step.totalBytes });
        }

        set({ phase: 'downloading', model, status: step.status, ...sumParts(parts) });
    };
    try {
        await client.pullModel(model, onStep, controller.signal);
        set({ phase: 'done', model });
        return true;
    } catch (error) {
        set(controller.signal.aborted ? IDLE : { phase: 'failed', model, message: error instanceof Error ? error.message : String(error) });
        return false;
    } finally {
        if (abort === controller) {
            abort = null;
        }
    }
}

/** Stops the download. Ollama keeps the parts it has, so the next download goes on from there. */
export function stopDownload(): void {
    abort?.abort();
}

const subscribe = (listener: () => void): (() => void) => {
    listeners.add(listener);
    return () => {
        listeners.delete(listener);
    };
};

export const useDownload = (): Download =>
    useSyncExternalStore(
        subscribe,
        () => current,
        () => current,
    );
