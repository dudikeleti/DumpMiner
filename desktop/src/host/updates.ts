import { Channel, invoke } from '@tauri-apps/api/core';
import { inTauri } from './tauri-transport';

/** A release newer than the app (src-tauri/src/update.rs). */
export interface Update {
    version: string;
    notes: string | null;
}

/** How much of an update has arrived; `total` is null when the server does not say. */
export interface Progress {
    received: number;
    total: number | null;
}

/** Whether the page can ask for updates: only the app's window can, never a page in a browser. */
export const canUpdate = inTauri;

/** Asks the app whether a newer release exists. The app never asks by itself. */
export const checkForUpdate = (): Promise<Update | null> => invoke<Update | null>('update_check');

/**
 * Downloads the update the last check found, checks its signature and installs it; the app then starts again, so the
 * promise only settles when that fails.
 */
export async function installUpdate(onProgress: (progress: Progress) => void): Promise<void> {
    const progress = new Channel<Progress>();
    progress.onmessage = onProgress;
    await invoke('update_install', { progress });
}
