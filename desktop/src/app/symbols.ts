import { useSyncExternalStore } from 'react';
import { DEFAULT_SYMBOLS, SYMBOL_SOURCES, type HostSymbols, type SymbolSettings } from '../host/symbol-options';

export * from '../host/symbol-options';

const KEY = 'dumpminer.symbols';
const listeners = new Set<() => void>();

// Storage can be missing, refuse access or hold something else: the host then uses Microsoft's server, as by default.
function stored(): SymbolSettings {
    try {
        const value = JSON.parse(globalThis.localStorage.getItem(KEY) ?? 'null') as Partial<SymbolSettings> | null;
        if (value === null || typeof value !== 'object') {
            return DEFAULT_SYMBOLS;
        }

        return {
            source: SYMBOL_SOURCES.find((source) => source === value.source) ?? DEFAULT_SYMBOLS.source,
            server: typeof value.server === 'string' ? value.server : '',
        };
    } catch {
        return DEFAULT_SYMBOLS;
    }
}

let settings = stored();
/** The options the running host started with; null while none runs. */
let applied: HostSymbols | null = null;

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

/** Keeps the settings for the next start; the app starts its host again with them once no dump is open. */
export function setSymbolSettings(next: SymbolSettings): void {
    settings = next;
    try {
        globalThis.localStorage.setItem(KEY, JSON.stringify(next));
    } catch {
        // Kept for this window only.
    }

    notify();
}

export const symbolSettings = (): SymbolSettings => settings;

export const useSymbolSettings = (): SymbolSettings =>
    useSyncExternalStore(
        subscribe,
        () => settings,
        () => settings,
    );

/** Notes the options a host started with, which the settings show as in use. */
export function setAppliedSymbols(next: HostSymbols | null): void {
    applied = next;
    notify();
}

export const useAppliedSymbols = (): HostSymbols | null =>
    useSyncExternalStore(
        subscribe,
        () => applied,
        () => applied,
    );
