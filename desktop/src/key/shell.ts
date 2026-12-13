import { invoke } from '@tauri-apps/api/core';
import { getCurrentWindow } from '@tauri-apps/api/window';

/** Whether a key is saved, and where (src-tauri/src/keys.rs). */
export interface KeyState {
    /** The system's credential store, as the window names it, such as "Windows Credential Manager". */
    store: string;
    /** The last 4 characters of the saved key; null when none is saved. */
    savedEnding: string | null;
    /** Whether the app's environment has OPENAI_API_KEY too, which a saved key takes the place of. */
    environmentKey: boolean;
    /** Why the store could not be read; null when it was. */
    error: string | null;
}

/** What the key window asks of the shell; only this window may (src-tauri/capabilities/key.json). */
export interface KeyShell {
    state(): Promise<KeyState>;
    /** Saves the key, gives it to the host, and has the main window check OpenAI again. Fails with why. */
    save(key: string): Promise<void>;
    remove(): Promise<void>;
    close(): Promise<void>;
}

export const tauriKeyShell: KeyShell = {
    state: () => invoke<KeyState>('openai_key_state'),
    save: (key) => invoke('openai_key_save', { key }),
    remove: () => invoke('openai_key_remove'),
    close: () => getCurrentWindow().close(),
};
