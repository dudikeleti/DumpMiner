import { invoke } from '@tauri-apps/api/core';
import { listen } from '@tauri-apps/api/event';
import { inTauri } from './tauri-transport';

/** The shell's event when dumps wait to be opened (src-tauri/src/opened.rs). */
const OPENED = 'dumpminer://opened';

/**
 * Calls `onPaths` with the dumps the system asked the app to open: at once with those on its command line, as "Open
 * with" passes them, and later with those macOS sends to the running app. Returns a function that stops listening. A
 * page in a browser gets none.
 */
export async function watchOpenedPaths(onPaths: (paths: string[]) => void): Promise<() => void> {
    if (!inTauri()) {
        return () => undefined;
    }

    const take = async () => {
        const paths = await invoke<string[]>('opened_paths');
        if (paths.length > 0) {
            onPaths(paths);
        }
    };
    // Listening first: paths that come between the two calls are then taken by the event's call.
    const stop = await listen(OPENED, () => void take());
    await take();
    return stop;
}
