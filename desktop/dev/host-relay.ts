// Development and test only: relays the page's host protocol lines to a `dumpminer host` process over HTTP, so the
// page runs in a normal browser, where developer tools and Playwright work. The app's shell does the same over Tauri's
// IPC. Never part of a build.
import { spawn, type ChildProcessWithoutNullStreams } from 'node:child_process';
import { randomUUID } from 'node:crypto';
import type { IncomingMessage, ServerResponse } from 'node:http';
import { createInterface } from 'node:readline';
import type { Connect, Plugin } from 'vite';
import { LONGEST_TIME_LIMIT_SECONDS } from '../src/app/analysis-options.ts';
import { parseHostSymbols } from '../src/host/symbol-options.ts';

/** The longest line the page may send, as in the shell. */
export const MAX_LINE_BYTES = 1024 * 1024;

const BASE = '/__dumpminer';

/**
 * Serves `${BASE}/events` (server-sent events: `ready` with a token, a `message` per host line, `exit`) and
 * `${BASE}/send` (POST one line with the token). Each events stream starts its own host and ends the previous one, as
 * reloading the app's window does. DUMPMINER_HOST names the dumpminer executable; DUMPMINER_HOST_ARGS adds options
 * such as --offline, and --call-time-limit in place of the longest time limit the page offers; the page's symbol
 * options come after that time limit, as the shell passes them. With DUMPMINER_RELAY_TEST_HOOKS=1, `${BASE}/kill` (POST)
 * kills the host and `${BASE}/args` (GET) returns the options it started with and how many hosts the relay started, for
 * the page tests.
 */
export function hostRelay(): Plugin {
    const relay = createRelay();
    return {
        name: 'dumpminer-host-relay',
        configureServer: (server) => void server.middlewares.use(relay),
        configurePreviewServer: (server) => void server.middlewares.use(relay),
    };
}

/** The host options for the symbol options the page sends, as the shell builds them (src-tauri/src/host.rs). */
export function symbolArguments(json: string | null): string[] | null {
    const symbols = json === null ? { offline: false, servers: [] } : parseHostSymbols(json);
    if (symbols === null) {
        return null;
    }

    return symbols.offline ? ['--offline'] : symbols.servers.flatMap((server) => ['--symbol-server', server]);
}

interface Host {
    token: string;
    process: ChildProcessWithoutNullStreams;
    args: string[];
}

function createRelay(): Connect.NextHandleFunction {
    let current: Host | null = null;
    let started = 0;

    const end = (host: Host) => {
        if (current === host) {
            current = null;
        }

        // The host stops when its input ends: it cancels what runs and ends its engines.
        host.process.stdin.end();
        setTimeout(() => host.process.exitCode === null && host.process.kill(), 15_000).unref();
    };

    return (request, response, next) => {
        const url = request.url ?? '';
        if (!url.startsWith(`${BASE}/`)) {
            next();
            return;
        }

        // Only the page this server serves may use the relay: a site in another tab must not reach the host, and a
        // name that resolves to this machine through DNS rebinding is refused.
        if (!localHost(request) || !sameOrigin(request)) {
            reply(response, 403, 'Only the page this server serves may use the host relay.');
            return;
        }

        if (url.split('?')[0] === `${BASE}/events` && request.method === 'GET') {
            const executable = process.env.DUMPMINER_HOST;
            if (!executable) {
                reply(response, 503, 'Set DUMPMINER_HOST to the dumpminer executable to use the host from the page.');
                return;
            }

            if (current !== null) {
                end(current);
            }

            const symbols = symbolArguments(new URLSearchParams(url.split('?')[1] ?? '').get('symbols'));
            if (symbols === null) {
                reply(response, 400, 'The symbol options are not valid.');
                return;
            }

            // The host lets an analysis work as long as the longest time limit the page offers, as the shell starts it,
            // unless the options say otherwise, as the tests of a hung engine do. The environment's options come last;
            // an option they repeat, such as --offline for the tests, counts once.
            const extra = (process.env.DUMPMINER_HOST_ARGS ?? '').split(' ').filter(Boolean);
            const cap = extra.includes('--call-time-limit') ? [] : ['--call-time-limit', String(LONGEST_TIME_LIMIT_SECONDS)];
            const args = ['host', ...cap, ...(extra.includes('--offline') ? symbols.filter((arg) => arg !== '--offline') : symbols), ...extra];
            const host: Host = { token: randomUUID(), process: spawn(executable, args, { stdio: ['pipe', 'pipe', 'pipe'] }), args };
            current = host;
            started += 1;
            response.writeHead(200, { 'content-type': 'text/event-stream', 'cache-control': 'no-store', connection: 'keep-alive' });
            response.write(`event: ready\ndata: ${JSON.stringify({ token: host.token })}\n\n`);
            createInterface({ input: host.process.stdout, crlfDelay: Infinity }).on('line', (line) => response.write(`data: ${line}\n\n`));
            createInterface({ input: host.process.stderr, crlfDelay: Infinity }).on('line', (line) => console.error(`[dumpminer host] ${line}`));
            host.process.on('error', (error) => console.error(`[dumpminer host] ${error.message}`));
            // A write after the host ended fails here instead of stopping the server.
            host.process.stdin.on('error', (error) => console.error(`[dumpminer host] input: ${error.message}`));
            host.process.on('close', (code) => {
                response.end(`event: exit\ndata: ${JSON.stringify({ code })}\n\n`);
                if (current === host) {
                    current = null;
                }
            });
            request.on('close', () => end(host));
            return;
        }

        // Tests only: ends the host as a crash would, so that a test can check what the page does when its host dies.
        if (url === `${BASE}/kill` && request.method === 'POST' && process.env.DUMPMINER_RELAY_TEST_HOOKS === '1') {
            if (current === null) {
                reply(response, 409, 'No host is running.');
                return;
            }

            current.process.kill('SIGKILL');
            reply(response, 204);
            return;
        }

        // Tests only: the options the running host started with, and how many hosts started, so that a test can check what
        // the settings passed on and when.
        if (url === `${BASE}/args` && request.method === 'GET' && process.env.DUMPMINER_RELAY_TEST_HOOKS === '1') {
            if (current === null) {
                reply(response, 409, 'No host is running.');
                return;
            }

            response.writeHead(200, { 'content-type': 'application/json', 'cache-control': 'no-store' });
            response.end(JSON.stringify({ args: current.args, started }));
            return;
        }

        if (url === `${BASE}/send` && request.method === 'POST') {
            const host = current;
            if (host === null || request.headers['x-dumpminer-relay'] !== host.token || !host.process.stdin.writable) {
                reply(response, 409, "This page's host is not running: it ended, or another page started its own.");
                return;
            }

            readLine(request)
                .then((line) => {
                    host.process.stdin.write(`${line}\n`);
                    reply(response, 204);
                })
                .catch((error: unknown) => reply(response, 400, error instanceof Error ? error.message : String(error)));
            return;
        }

        reply(response, 404, 'Not found.');
    };
}

function localHost(request: IncomingMessage): boolean {
    const name = (request.headers.host ?? '').replace(/:\d+$/, '');
    return name === '127.0.0.1' || name === 'localhost' || name === '[::1]';
}

function sameOrigin(request: IncomingMessage): boolean {
    const origin = request.headers.origin;
    if (origin !== undefined) {
        return origin === `http://${request.headers.host ?? ''}`;
    }

    // Browsers send Origin on cross-site requests of these kinds; without it, a request comes from the page itself or
    // from a tool on this machine.
    const site = request.headers['sec-fetch-site'];
    return site === undefined || site === 'same-origin';
}

async function readLine(request: IncomingMessage): Promise<string> {
    const chunks: Buffer[] = [];
    let length = 0;
    for await (const chunk of request as AsyncIterable<Buffer>) {
        length += chunk.length;
        if (length > MAX_LINE_BYTES) {
            throw new Error(`A line may have at most ${MAX_LINE_BYTES} bytes.`);
        }

        chunks.push(chunk);
    }

    const line = Buffer.concat(chunks).toString('utf8');
    if (line.includes('\n') || line.includes('\r')) {
        throw new Error('Send one line at a time.');
    }

    return line;
}

function reply(response: ServerResponse, status: number, text?: string): void {
    response.writeHead(status, text === undefined ? {} : { 'content-type': 'text/plain; charset=utf-8' });
    response.end(text);
}
