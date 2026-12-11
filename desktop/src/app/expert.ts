import { useSyncExternalStore } from 'react';

const KEY = 'dumpminer.expert';
const listeners = new Set<() => void>();

// Storage can be missing or refuse access (tests, a locked-down web view): the view then starts plain.
function stored(): boolean {
    try {
        return globalThis.localStorage.getItem(KEY) === '1';
    } catch {
        return false;
    }
}

let expert = stored();

/**
 * Turns the expert view on or off, and keeps the choice for the next start. The expert view adds what a debugger user
 * looks for: rule IDs, addresses, OS thread IDs, signatures, every frame, and the same view in SOS.
 */
export function setExpert(on: boolean): void {
    expert = on;
    try {
        globalThis.localStorage.setItem(KEY, on ? '1' : '0');
    } catch {
        // Kept for this window only.
    }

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

/** Whether the expert view is on. */
export const useExpert = (): boolean =>
    useSyncExternalStore(
        subscribe,
        () => expert,
        () => expert,
    );
