import { describe, expect, it } from 'vitest';
import { HostClient, HostError, HostUnavailableError } from './client';
import { PROTOCOL_VERSION, type AnalysisProgress, type AskProgress } from './protocol';
import type { Transport } from './transport';

/** A host played by the test: it records what the page sends and answers by hand. */
class FakeHost implements Transport {
    readonly sent: Record<string, unknown>[] = [];
    stopped = false;
    #onLine: ((line: string) => void) | undefined;
    #onClose: ((reason: string) => void) | undefined;
    #waiters: (() => void)[] = [];

    constructor(private readonly protocolVersion = PROTOCOL_VERSION) {}

    start(onLine: (line: string) => void, onClose: (reason: string) => void): Promise<void> {
        this.#onLine = onLine;
        this.#onClose = onClose;
        return Promise.resolve();
    }

    send(line: string): Promise<void> {
        const message = JSON.parse(line) as Record<string, unknown>;
        this.sent.push(message);
        if (message.method === 'initialize') {
            queueMicrotask(() => {
                this.write({
                    jsonrpc: '2.0',
                    id: message.id,
                    result: { hostVersion: '2.0.0', protocolVersion: this.protocolVersion, schemaVersion: '1.3', methods: [] },
                });
            });
        }

        for (const wake of this.#waiters.splice(0)) {
            wake();
        }
        return Promise.resolve();
    }

    stop(): Promise<void> {
        this.stopped = true;
        return Promise.resolve();
    }

    write(message: object): void {
        this.#onLine?.(JSON.stringify(message));
    }

    end(reason: string): void {
        this.#onClose?.(reason);
    }

    /** Waits until the page has sent a message with this method, and returns it. */
    async next(method: string): Promise<Record<string, unknown>> {
        const [found] = await this.all(method, 1);
        return found ?? {};
    }

    /** Waits until the page has sent this many messages with this method, and returns them. */
    async all(method: string, count: number): Promise<Record<string, unknown>[]> {
        for (;;) {
            const found = this.sent.filter((m) => m.method === method);
            if (found.length >= count) {
                return found;
            }

            await new Promise<void>((wake) => {
                this.#waiters.push(wake);
            });
        }
    }
}

/** The app's shell, which can give the host the OpenAI key saved in the app; it records when it was asked to. */
class FakeShell extends FakeHost {
    readonly order: string[] = [];

    override send(line: string): Promise<void> {
        this.order.push(String((JSON.parse(line) as Record<string, unknown>).method));
        return super.send(line);
    }

    loadOpenAIKey(): Promise<void> {
        this.order.push('loadOpenAIKey');
        return Promise.resolve();
    }
}

describe('HostClient', () => {
    it("names the program's folder only when there is one", async () => {
        const host = new FakeHost();
        const client = await HostClient.connect(host);

        void client.open('/dumps/a.dmp');
        void client.open('/dumps/a.dmp', '/srv/shop');

        expect((await host.all('open', 2)).map((request) => request.params)).toEqual([
            { path: '/dumps/a.dmp' },
            { path: '/dumps/a.dmp', programFolder: '/srv/shop' },
        ]);
    });

    it('has the saved OpenAI key given to the host before a request to OpenAI itself, and only then', async () => {
        const shell = new FakeShell();
        const client = await HostClient.connect(shell);
        const answer = async (method: string, result: object) => {
            const request = await shell.all(method, shell.sent.filter((m) => m.method === method).length + 1).then((all) => all.at(-1) ?? {});
            shell.write({ jsonrpc: '2.0', id: request.id, result });
        };
        const list = {
            provider: 'openai',
            endpoint: 'x',
            isLocal: false,
            apiKeyVariable: null,
            apiKeyFound: false,
            apiKeySource: null,
            models: [],
            error: null,
        };

        await Promise.all([client.models({ provider: 'openai' }), answer('models', list)]);
        await Promise.all([client.models({ provider: 'openai', endpoint: 'http://127.0.0.1:1234/v1' }), answer('models', list)]);
        await Promise.all([client.models({ provider: 'ollama' }), answer('models', list)]);
        await Promise.all([client.explain({ handle: 'h', provider: 'openai', send: false }), answer('explain', {})]);
        await Promise.all([client.explain({ handle: 'h', provider: 'openai', send: true }), answer('explain', {})]);
        await Promise.all([client.ask({ handle: 'h', question: 'Why?', provider: 'openai' }, () => undefined), answer('ask', {})]);
        await Promise.all([client.ask({ handle: 'h', question: 'Why?', provider: 'openai', send: true }, () => undefined), answer('ask', {})]);

        expect(shell.order).toEqual([
            'initialize',
            'loadOpenAIKey',
            'models',
            'models',
            'models',
            'explain',
            'loadOpenAIKey',
            'explain',
            'ask',
            'loadOpenAIKey',
            'ask',
        ]);
    });

    it('initializes first, and refuses and stops a host of another protocol version', async () => {
        const other = new FakeHost('0');
        await expect(HostClient.connect(other)).rejects.toBeInstanceOf(HostUnavailableError);
        expect(other.stopped).toBe(true);

        const host = new FakeHost();
        const client = await HostClient.connect(host);
        expect(host.sent[0]).toMatchObject({ jsonrpc: '2.0', id: 1, method: 'initialize' });
        expect(client.info.protocolVersion).toBe(PROTOCOL_VERSION);
    });

    it('matches answers to requests by id, not by order', async () => {
        const host = new FakeHost();
        const client = await HostClient.connect(host);

        const first = client.open('/dumps/a.dmp');
        const second = client.open('/dumps/b.dmp');
        const [a, b] = await host.all('open', 2);
        host.write({ jsonrpc: '2.0', id: b?.id, result: { handle: 'b' } });
        host.write({ jsonrpc: '2.0', id: a?.id, result: { handle: 'a' } });

        expect((await first).handle).toBe('a');
        expect((await second).handle).toBe('b');
    });

    it('rejects with the error detail the host gave', async () => {
        const host = new FakeHost();
        const client = await HostClient.connect(host);

        const opening = client.open('/dumps/missing.dmp');
        const request = await host.next('open');
        host.write({
            jsonrpc: '2.0',
            id: request.id,
            error: { code: -32000, message: 'Dump not found', data: { code: 'dump-not-found', message: 'Dump not found', hint: null } },
        });

        const error = await opening.catch((e: unknown) => e);
        expect(error).toBeInstanceOf(HostError);
        expect((error as HostError).errorCode).toBe('dump-not-found');
    });

    it('passes on the progress of its own analysis only, and cancels it when the signal aborts', async () => {
        const host = new FakeHost();
        const client = await HostClient.connect(host);
        const progress: AnalysisProgress[] = [];
        const abort = new AbortController();

        const analysis = client.analyze({ handle: 'h' }, (p) => progress.push(p), abort.signal);
        const request = await host.next('analyze');
        const rule = { requestId: request.id, handle: 'h', run: { ruleId: 'DM0001' }, findings: [], stageCost: null, verdict: null };
        host.write({ jsonrpc: '2.0', method: 'analyze/progress', params: rule });
        host.write({ jsonrpc: '2.0', method: 'analyze/progress', params: { ...rule, requestId: 999 } });
        abort.abort();
        const cancel = await host.next('$/cancelRequest');
        host.write({ jsonrpc: '2.0', id: request.id, result: { status: 'partial' } });

        expect(cancel).toEqual({ jsonrpc: '2.0', method: '$/cancelRequest', params: { id: request.id } });
        expect((await analysis).status).toBe('partial');
        expect(progress).toEqual([rule]);

        // After the answer, the analysis no longer listens to progress.
        host.write({ jsonrpc: '2.0', method: 'analyze/progress', params: rule });
        expect(progress).toHaveLength(1);
    });

    it('passes on the steps of its own question only, until the answer', async () => {
        const host = new FakeHost();
        const client = await HostClient.connect(host);
        const progress: AskProgress[] = [];

        const asking = client.ask({ handle: 'h', question: 'Why?', send: true }, (p) => progress.push(p));
        const request = await host.next('ask');
        const step = { requestId: request.id, handle: 'h', calling: null, called: null, asking: 1 };
        host.write({ jsonrpc: '2.0', method: 'ask/progress', params: step });
        host.write({ jsonrpc: '2.0', method: 'ask/progress', params: { ...step, requestId: 999 } });
        host.write({ jsonrpc: '2.0', id: request.id, result: { status: 'complete' } });

        expect(request.params).toEqual({ handle: 'h', question: 'Why?', send: true });
        expect((await asking).status).toBe('complete');
        host.write({ jsonrpc: '2.0', method: 'ask/progress', params: step });
        expect(progress).toEqual([step]);
    });

    it('sends no cancel for a request that was already answered', async () => {
        const host = new FakeHost();
        const client = await HostClient.connect(host);
        const abort = new AbortController();

        const opening = client.open('/dumps/a.dmp', null, abort.signal);
        const request = await host.next('open');
        host.write({ jsonrpc: '2.0', id: request.id, result: { handle: 'a' } });
        await opening;
        abort.abort();
        await new Promise((resolve) => setTimeout(resolve, 0));

        expect(host.sent.some((m) => m.method === '$/cancelRequest')).toBe(false);
    });

    it('sends nothing once the host is stopped, not even a cancel that was on its way', async () => {
        const host = new FakeHost();
        const client = await HostClient.connect(host);
        const abort = new AbortController();

        const opening = client.open('/dumps/a.dmp', null, abort.signal).catch((error: unknown) => error);
        await host.next('open');
        abort.abort();
        await client.stop();
        await new Promise((resolve) => setTimeout(resolve, 0));

        expect(await opening).toBeInstanceOf(HostUnavailableError);
        expect(host.sent.some((m) => m.method === '$/cancelRequest')).toBe(false);
    });

    it('fails the requests still waiting when the host ends, and every later one', async () => {
        const host = new FakeHost();
        const client = await HostClient.connect(host);

        let closedWith = '';
        client.onClose((error) => (closedWith = error.message));
        const waiting = client.rules();
        host.end('The DumpMiner host ended with exit code 3.');

        await expect(waiting).rejects.toThrow('exit code 3');
        expect(closedWith).toContain('exit code 3');
        await expect(client.rules()).rejects.toBeInstanceOf(HostUnavailableError);
        expect(client.closed?.message).toContain('exit code 3');
    });
});
