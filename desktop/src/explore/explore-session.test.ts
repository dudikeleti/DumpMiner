import { describe, expect, it, vi } from 'vitest';
import { HostError, type HostClient } from '../host/client';
import { ask, ExploreSession, PAGE } from './explore-session';

const tick = () => new Promise((resolve) => setTimeout(resolve, 0));

const cancelled = () => new HostError('roots', -32000, 'The request was cancelled.', { code: 'cancelled', message: 'The request was cancelled.', hint: null });

/** A host whose every method answers with what the test settles, and fails as the host does when its request is cancelled. */
function host() {
    const pending: { resolve: (value: unknown) => void; reject: (error: unknown) => void }[] = [];
    const request = vi.fn(
        (_params: unknown, signal?: AbortSignal) =>
            new Promise((resolve, reject) => {
                pending.push({ resolve, reject });
                signal?.addEventListener('abort', () => reject(cancelled()));
            }),
    );
    const client = Object.fromEntries(
        ['threads', 'locks', 'modules', 'types', 'objects', 'object', 'roots', 'whatIf', 'strings', 'syncBlocks', 'verifyHeap', 'outOfMemory'].map((m) => [
            m,
            request,
        ]),
    );
    return {
        client: client as unknown as HostClient,
        request,
        settle: (value: unknown) => pending.shift()?.resolve(value),
        fail: (error: unknown) => pending.shift()?.reject(error),
    };
}

describe('ExploreSession', () => {
    it('asks each query once and keeps its answer', async () => {
        const { client, request, settle } = host();
        const session = new ExploreSession(client, 'h-1');
        expect(session.answer(ask.threads())).toBeUndefined();
        session.ask(ask.threads());
        session.ask(ask.threads());
        expect(request).toHaveBeenCalledTimes(1);
        expect(request).toHaveBeenCalledWith({ handle: 'h-1' }, expect.any(AbortSignal));
        expect(session.answer(ask.threads())).toEqual({ status: 'running' });

        settle({ status: 'complete' });
        await tick();
        expect(session.answer(ask.threads())).toEqual({ status: 'done', result: { status: 'complete' } });
        session.ask(ask.threads());
        expect(request).toHaveBeenCalledTimes(1);
    });

    it("asks the engine with the page's limits, and only a filter that has text", () => {
        const { client, request } = host();
        const session = new ExploreSession(client, 'h-1');
        session.ask(ask.types(100, ' '));
        session.ask(ask.types(100, ' Cache '));
        session.ask(ask.objects('Shop.Cache', 200));
        session.ask(ask.object('0x10', 100));
        session.ask(ask.roots('0x10'));
        session.ask(ask.roots('0x10', 0));
        session.ask(ask.whatif(['root:Shop.Cache.Entries']));
        expect(request.mock.calls.map(([params]) => params)).toEqual([
            { handle: 'h-1', top: 100 },
            { handle: 'h-1', top: 100, nameContains: 'Cache' },
            { handle: 'h-1', type: 'Shop.Cache', skip: 200, top: PAGE },
            { handle: 'h-1', address: '0x10', elementOffset: 100, maxElements: PAGE, maxTextLength: 1024 },
            { handle: 'h-1', address: '0x10', maxPaths: 10 },
            { handle: 'h-1', address: '0x10', maxPaths: 0 },
            { handle: 'h-1', cuts: ['root:Shop.Cache.Entries'], top: 50, minBytes: 0 },
        ]);
    });

    it('asks for other objects than the live ones of the whole heap only when the user picks them', () => {
        const { client, request } = host();
        const session = new ExploreSession(client, 'h-1');
        session.ask(ask.types(100, '', { liveness: 'all', generation: 'large' }, true));
        session.ask(ask.types(100, '', { liveness: 'live', generation: null }, false));
        session.ask(ask.objects('System.String', 0, { liveness: 'dead', generation: null }, '0x7F3A3A206E18'));
        session.ask(ask.strings('all', 100));
        session.ask(ask.strings('live', 0));
        session.ask(ask.syncBlocks(true, 0));
        session.ask(ask.verifyHeap(0));
        session.ask(ask.outOfMemory());
        expect(request.mock.calls.map(([params]) => params)).toEqual([
            { handle: 'h-1', top: 100, liveness: 'all', generation: 'large', byMethodTable: true },
            { handle: 'h-1', top: 100 },
            { handle: 'h-1', methodTable: '0x7f3a3a206e18', liveness: 'dead', skip: 0, top: PAGE },
            { handle: 'h-1', liveness: 'all', skip: 100, top: PAGE },
            { handle: 'h-1', skip: 0, top: PAGE },
            { handle: 'h-1', heldOnly: true, skip: 0, top: PAGE },
            { handle: 'h-1', skip: 0, top: PAGE },
            { handle: 'h-1' },
        ]);
        expect(ask.types(100, '')).toEqual(ask.types(100, '', { liveness: 'live', generation: null }, false));
    });

    it('keeps why a query failed, with the error code, and asks it again on request', async () => {
        const { client, request, fail, settle } = host();
        const session = new ExploreSession(client, 'h-1');
        session.ask(ask.object('0x10'));
        fail(
            new HostError('object', -32000, 'No object of the managed heap starts at 0x10.', { code: 'unknown-object', message: 'm', hint: 'Take addresses…' }),
        );
        await tick();
        expect(session.answer(ask.object('0x10'))).toEqual({
            status: 'failed',
            message: 'No object of the managed heap starts at 0x10.',
            hint: 'Take addresses…',
            code: 'unknown-object',
        });

        session.again(ask.object('0x10'));
        expect(request).toHaveBeenCalledTimes(2);
        settle({ status: 'complete' });
        await tick();
        expect(session.answer(ask.object('0x10'))?.status).toBe('done');
        session.again(ask.object('0x10'));
        expect(request).toHaveBeenCalledTimes(2);
    });

    it('stops a query on request, so that it can be asked again', async () => {
        const { client, request } = host();
        const session = new ExploreSession(client, 'h-1');
        session.ask(ask.roots('0x10'));
        session.stop(ask.roots('0x10'));
        await tick();
        expect(session.answer(ask.roots('0x10'))).toEqual({ status: 'stopped' });
        expect(session.searchedRoots).toBe(false);
        session.again(ask.roots('0x10'));
        expect(request).toHaveBeenCalledTimes(2);
    });

    it('notes once a search for roots has completed, after which the view searches without being asked', async () => {
        const { client, settle } = host();
        const session = new ExploreSession(client, 'h-1');
        session.ask(ask.roots('0x10'));
        settle({ status: 'complete' });
        await tick();
        expect(session.searchedRoots).toBe(true);
    });

    it('stops every query when the dump closes, and asks no more', async () => {
        const { client, request } = host();
        const session = new ExploreSession(client, 'h-1');
        session.ask(ask.threads());
        session.ask(ask.locks());
        session.close();
        await tick();
        expect(session.answer(ask.threads())).toEqual({ status: 'stopped' });
        expect(session.answer(ask.locks())).toEqual({ status: 'stopped' });
        session.ask(ask.modules());
        expect(request).toHaveBeenCalledTimes(2);
    });

    it('tells its listeners of every change, with a new answer each time', async () => {
        const { client, settle } = host();
        const session = new ExploreSession(client, 'h-1');
        const seen: unknown[] = [];
        session.subscribe(() => seen.push(session.answer(ask.modules())));
        session.ask(ask.modules());
        settle({ modules: [] });
        await tick();
        expect(seen).toEqual([{ status: 'running' }, { status: 'done', result: { modules: [] } }]);
    });
});
