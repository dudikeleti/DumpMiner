import { Channel, invoke } from '@tauri-apps/api/core';
import type { Transport } from './transport';

/** What the shell sends on the host's channel (src-tauri/src/host.rs). */
type HostEvent = { event: 'line'; line: string } | { event: 'exit'; code: number | null };

/** Whether the page runs in the app's window rather than in a browser. */
export const inTauri = (): boolean => '__TAURI_INTERNALS__' in globalThis;

/** The shell: it starts `dumpminer host` and passes lines both ways without changing them. */
export function tauriTransport(): Transport {
    return {
        async start(onLine, onClose) {
            const events = new Channel<HostEvent>();
            events.onmessage = (message) => {
                if (message.event === 'line') {
                    onLine(message.line);
                } else {
                    onClose(message.code === null ? 'The DumpMiner host ended.' : `The DumpMiner host ended with exit code ${message.code}.`);
                }
            };
            await invoke('host_start', { events });
        },
        async send(line) {
            await invoke('host_send', { line });
        },
        async stop() {
            await invoke('host_stop');
        },
        async loadOpenAIKey() {
            await invoke('openai_key_load');
        },
    };
}
