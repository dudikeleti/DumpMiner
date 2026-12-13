import { invoke } from '@tauri-apps/api/core';
import { listen } from '@tauri-apps/api/event';
import { useSyncExternalStore } from 'react';
import { inTauri } from '../host/tauri-transport';

/** What the main window hears when the key window saved or removed the key (src-tauri/src/lib.rs). */
const KEY_CHANGED = 'openai-key-changed';

/**
 * Opens the window where the person types the OpenAI key, which the system's credential store keeps; null outside the
 * app, where only the host's environment can give a key.
 */
export function keyWindow(): (() => void) | null {
    return inTauri()
        ? () => {
              void invoke('key_window_open');
          }
        : null;
}

let changes = 0;
const listeners = new Set<() => void>();
let listening = false;

function subscribe(listener: () => void): () => void {
    if (!listening && inTauri()) {
        listening = true;
        void listen(KEY_CHANGED, () => {
            changes += 1;
            for (const notify of listeners) {
                notify();
            }
        });
    }

    listeners.add(listener);
    return () => {
        listeners.delete(listener);
    };
}

/** How many times the saved key changed, so that what depends on it is checked again. */
export function useKeyChanges(): number {
    return useSyncExternalStore(
        subscribe,
        () => changes,
        () => 0,
    );
}
