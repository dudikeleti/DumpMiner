import { useSyncExternalStore } from 'react';

/** A choice of how screens look, kept for the next start; off until the user turns it on. */
function storedChoice(key: string) {
    const listeners = new Set<() => void>();
    // Storage can be missing or refuse access (tests, a locked-down web view): the choice then starts off.
    let on = (() => {
        try {
            return globalThis.localStorage.getItem(key) === '1';
        } catch {
            return false;
        }
    })();

    const set = (value: boolean): void => {
        on = value;
        try {
            globalThis.localStorage.setItem(key, value ? '1' : '0');
        } catch {
            // Kept for this window only.
        }

        for (const listener of listeners) {
            listener();
        }
    };

    const subscribe = (listener: () => void): (() => void) => {
        listeners.add(listener);
        return () => {
            listeners.delete(listener);
        };
    };

    const use = (): boolean =>
        useSyncExternalStore(
            subscribe,
            () => on,
            () => on,
        );
    return { set, use };
}

const expert = storedChoice('dumpminer.expert');
const checkIds = storedChoice('dumpminer.checkIds');

/**
 * Turns the expert view on or off. The expert view adds what a debugger user looks for: addresses, OS thread IDs,
 * signatures, every frame, and the same view in SOS.
 */
export const setExpert = expert.set;

/** Whether the expert view is on. */
export const useExpert = expert.use;

/**
 * Shows or hides each check's ID, such as DM0003, beside its name. The ID matters outside the app only: on the
 * command line, in SARIF reports and in the documentation.
 */
export const setShowCheckIds = checkIds.set;

/** Whether the setting that shows each check's ID is on. */
export const useShowCheckIds = checkIds.use;

/** Whether each check's ID is shown beside its name: when its setting is on, and always in the expert view. */
export function useCheckIds(): boolean {
    const shown = checkIds.use();
    return expert.use() || shown;
}
