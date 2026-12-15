import type { HostSymbols } from './symbol-options';
import type { Transport } from './transport';

/**
 * The development and test relay (dev/host-relay.ts): lines from the host as server-sent events, lines to it by POST
 * with the token of the events stream, so that a line never reaches a host started for another page.
 */
export function relayTransport(symbols: HostSymbols, base = '/__dumpminer'): Transport {
    let events: EventSource | null = null;
    let token = '';
    return {
        start(onLine, onClose) {
            events?.close();
            return new Promise((resolve, reject) => {
                const stream = new EventSource(`${base}/events?symbols=${encodeURIComponent(JSON.stringify(symbols))}`);
                events = stream;
                let started = false;
                stream.addEventListener('ready', (event: MessageEvent<string>) => {
                    started = true;
                    ({ token } = JSON.parse(event.data) as { token: string });
                    resolve();
                });
                stream.addEventListener('message', (event: MessageEvent<string>) => {
                    onLine(event.data);
                });
                stream.addEventListener('exit', (event: MessageEvent<string>) => {
                    stream.close();
                    const { code } = JSON.parse(event.data) as { code: number | null };
                    onClose(code === null ? 'The DumpMiner host ended.' : `The DumpMiner host ended with exit code ${code}.`);
                });
                stream.addEventListener('error', () => {
                    stream.close();
                    if (started) {
                        onClose('The connection to the DumpMiner host was lost.');
                    } else {
                        reject(new Error('Could not start the DumpMiner host through the development relay.'));
                    }
                });
            });
        },
        async send(line) {
            const response = await fetch(`${base}/send`, {
                method: 'POST',
                // A custom header also makes a cross-site request need permission that the relay never gives.
                headers: { 'content-type': 'text/plain', 'x-dumpminer-relay': token },
                body: line,
            });
            if (!response.ok) {
                throw new Error(await response.text());
            }
        },
        stop() {
            // Closing the stream makes the relay end the host.
            events?.close();
            events = null;
            return Promise.resolve();
        },
    };
}
