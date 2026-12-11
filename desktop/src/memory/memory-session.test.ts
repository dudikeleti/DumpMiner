import { describe, expect, it, vi } from 'vitest';
import { HostError, type HostClient } from '../host/client';
import type { MemoryReport, RetainedReport } from '../host/protocol';
import { MemorySession } from './memory-session';

const composition = { status: 'complete' } as unknown as MemoryReport;
const owners = { status: 'complete' } as unknown as RetainedReport;

/** A request that waits for the test to settle it; an aborted signal fails it as the host answers a cancelled request. */
function pending<T>() {
    let resolve: (value: T) => void = () => undefined;
    let reject: (error: unknown) => void = () => undefined;
    const request = vi.fn(
        (_params: unknown, signal?: AbortSignal) =>
            new Promise<T>((res, rej) => {
                resolve = res;
                reject = rej;
                signal?.addEventListener('abort', () =>
                    rej(
                        new HostError('memory', -32000, 'The request was cancelled.', { code: 'cancelled', message: 'The request was cancelled.', hint: null }),
                    ),
                );
            }),
    );
    return { request, resolve: (value: T) => resolve(value), reject: (error: unknown) => reject(error) };
}

const tick = () => new Promise((resolve) => setTimeout(resolve, 0));

function start() {
    const memory = pending<MemoryReport>();
    const retained = pending<RetainedReport>();
    const client = { memory: memory.request, retained: retained.request } as unknown as HostClient;
    const session = MemorySession.start(client, 'h-1');
    const phases: string[] = [];
    session.subscribe(() => phases.push(session.getSnapshot().phase));
    return { session, memory, retained, phases };
}

describe('MemorySession', () => {
    it('measures the composition first, then the owners, on the dump it was given', async () => {
        const { session, memory, retained } = start();
        expect(session.getSnapshot().phase).toBe('composition');
        expect(memory.request).toHaveBeenCalledWith({ handle: 'h-1' }, expect.any(AbortSignal));
        expect(retained.request).not.toHaveBeenCalled();

        memory.resolve(composition);
        await tick();
        expect(session.getSnapshot()).toMatchObject({ phase: 'owners', composition });
        expect(retained.request).toHaveBeenCalledWith({ handle: 'h-1' }, expect.any(AbortSignal));

        retained.resolve(owners);
        await tick();
        expect(session.getSnapshot()).toMatchObject({ phase: 'done', composition, retained: owners, compositionError: null, retainedError: null });
        expect(session.running).toBe(false);
    });

    it('still measures the owners when the composition fails, and keeps the host hint', async () => {
        const { session, memory, retained } = start();
        memory.reject(
            new HostError('memory', -32000, 'The dump has no memory map.', { code: 'memory-map-not-in-dump', message: 'x', hint: 'Write a full dump.' }),
        );
        await tick();
        expect(session.getSnapshot().compositionError).toEqual({ message: 'The dump has no memory map.', hint: 'Write a full dump.' });
        expect(retained.request).toHaveBeenCalledOnce();

        retained.reject(new Error('The host stopped.'));
        await tick();
        expect(session.getSnapshot()).toMatchObject({ phase: 'done', retainedError: { message: 'The host stopped.', hint: null } });
    });

    it('stops without a failure, and skips the owners, when stopped while measuring the composition', async () => {
        const { session, retained } = start();
        session.stop();
        await tick();
        expect(session.getSnapshot()).toMatchObject({ phase: 'stopped', composition: null, compositionError: null });
        expect(retained.request).not.toHaveBeenCalled();
    });

    it('keeps the composition when stopped while measuring the owners', async () => {
        const { session, memory, phases } = start();
        memory.resolve(composition);
        await tick();
        session.stop();
        await tick();
        expect(session.getSnapshot()).toMatchObject({ phase: 'stopped', composition, retained: null, retainedError: null });
        expect(phases.at(-1)).toBe('stopped');

        // A second stop changes nothing.
        session.stop();
        await tick();
        expect(phases.filter((p) => p === 'stopped')).toHaveLength(1);
    });
});
