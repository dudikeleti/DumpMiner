import { describe, expect, it, vi } from 'vitest';
import { HostError, type HostClient } from '../host/client';
import type { DiffReport, DumpFolder, OpenResult } from '../host/protocol';
import { renderToStaticMarkup } from 'react-dom/server';
import { when } from '../report/format';
import { FULL_DUMP } from '../report/reasons';
import { wordsOf } from '../testing/text';
import { CompareSession, MAX_DUMPS, TOP, againstFileTimes, againstTime, apps, notComparable, type DumpOrigin } from './compare-session';
import { CompareView } from './CompareView';

const report = { status: 'complete', verdict: { kind: 'growth', text: 'Grew.' } } as unknown as DiffReport;
const tick = () => new Promise((resolve) => setTimeout(resolve, 0));

/** A runtime of a dump as the host describes it: whether it opened, and how much of its heap the dump holds. */
const runtime = (managedHeapCoverage: number | null, managedHeapWalkable: boolean | null, error: string | null = null) => ({
    error,
    managedHeapCoverage,
    managedHeapWalkable,
});

/** What the host returns for an open dump: its handle, where it came from as far as the dump records it, and its heap. */
const opened = (handle: string, capturedAt: string | null = null, entryAssembly: string | null = null, runtimes = [runtime(1, true)]): OpenResult =>
    ({ handle, info: { schemaVersion: '1.0', dump: { capturedAt, entryAssembly, runtimes } } }) as unknown as OpenResult;

/** The folder of the report's dump: the dump itself, then each other dump with when its file was written. */
const folder = (others: Record<string, string>): DumpFolder => ({
    folder: '/d',
    dump: { path: '/d/a.dmp', bytes: 100, modifiedAt: '2026-12-11T03:00:00Z' },
    dumps: Object.entries(others).map(([path, modifiedAt]) => ({ path, bytes: 100, modifiedAt })),
    truncated: false,
});

function fake(
    open: (path: string) => Promise<OpenResult> = (path) => Promise.resolve(opened(`h-${path}`)),
    origin: DumpOrigin | null = null,
    beside: () => Promise<DumpFolder> = () => Promise.resolve(folder({})),
) {
    const client = {
        dumpsBeside: vi.fn(beside),
        open: vi.fn(open),
        close: vi.fn<(handle: string) => Promise<void>>(() => Promise.resolve()),
        diff: vi.fn<(params: unknown, signal?: AbortSignal) => Promise<DiffReport>>(() => Promise.resolve(report)),
    };
    const session = new CompareSession(client as unknown as HostClient, '/d/a.dmp', 'h-own', origin);
    return { client, session };
}

const handles = (session: CompareSession) => session.getSnapshot().dumps.map((d) => d.handle);

describe('CompareSession', () => {
    it('opens each dump it adds, latest last, and compares them in the order listed', async () => {
        const { client, session } = fake();
        expect(session.canCompare).toBe(false);
        await session.add('/d/b.dmp');
        await session.add('/d/c.dmp');
        expect(handles(session)).toEqual(['h-own', 'h-/d/b.dmp', 'h-/d/c.dmp']);

        session.move(2, -1);
        session.move(0, -1);
        expect(handles(session)).toEqual(['h-own', 'h-/d/c.dmp', 'h-/d/b.dmp']);

        await session.compare();
        expect(client.diff).toHaveBeenCalledWith({ handles: ['h-own', 'h-/d/c.dmp', 'h-/d/b.dmp'], top: TOP }, expect.any(AbortSignal));
        expect(session.getSnapshot()).toMatchObject({ phase: 'idle', report, stale: false, error: null });
    });

    it('lists the other dumps of the folder, and hints at the order by their file times when the dumps record none', async () => {
        const { client, session } = fake(undefined, null, () =>
            Promise.resolve(folder({ '/d/b.dmp': '2026-12-11T05:00:00Z', '/d/c.dmp': '2026-12-11T04:00:00Z' })),
        );
        await tick();
        expect(client.dumpsBeside).toHaveBeenCalledWith('h-own');
        expect(session.getSnapshot().beside?.dumps.map((d) => d.path)).toEqual(['/d/b.dmp', '/d/c.dmp']);
        expect(session.getSnapshot().dumps[0]?.modifiedAt).toBe('2026-12-11T03:00:00Z');

        // Added out of order, they are listed by when their files were written.
        await session.add('/d/b.dmp');
        await session.add('/d/c.dmp');
        expect(session.getSnapshot()).toMatchObject({ order: 'file times' });
        expect(session.getSnapshot().dumps.map((d) => d.path)).toEqual(['/d/a.dmp', '/d/c.dmp', '/d/b.dmp']);
        expect(againstFileTimes(session.getSnapshot().dumps)).toBeNull();

        // The user's order wins, and the file times only hint against it.
        session.move(1, 1);
        expect(session.getSnapshot()).toMatchObject({ order: 'yours' });
        expect(againstFileTimes(session.getSnapshot().dumps)).toMatchObject({ listedFirst: { path: '/d/b.dmp' }, writtenFirst: { path: '/d/c.dmp' } });

        // A dump from elsewhere has no file time, so there is nothing to hint with, and it goes last.
        await session.add('/e/d.dmp');
        expect(session.getSnapshot().dumps.map((d) => d.path)).toEqual(['/d/a.dmp', '/d/b.dmp', '/d/c.dmp', '/e/d.dmp']);
        expect(againstFileTimes(session.getSnapshot().dumps)).toBeNull();
    });

    it('lists dumps that record no time by name, numbers counted as numbers, when their file times cannot tell them apart', async () => {
        const same = '2026-12-11T03:00:00.250Z';
        const { session } = fake(undefined, null, () =>
            Promise.resolve({
                ...folder({ '/d/step10.dmp': same, '/d/step2.dmp': '2026-12-11T03:00:00.900Z' }),
                dump: { path: '/d/a.dmp', bytes: 1, modifiedAt: same },
            }),
        );
        await tick();
        await session.add('/d/step10.dmp');
        await session.add('/d/step2.dmp');
        expect(session.getSnapshot()).toMatchObject({ order: 'names' });
        expect(session.getSnapshot().dumps.map((d) => d.path)).toEqual(['/d/a.dmp', '/d/step2.dmp', '/d/step10.dmp']);

        // A dump from elsewhere, with no file time, is put by its name too.
        await session.add('/e/b.dmp');
        expect(session.getSnapshot().dumps.map((d) => d.path)).toEqual(['/d/a.dmp', '/e/b.dmp', '/d/step2.dmp', '/d/step10.dmp']);
    });

    it('says why the folder could not be listed, and works without it', async () => {
        const { session } = fake(undefined, null, () => Promise.reject(new HostError('dumpsBeside', -32000, 'Access denied', null)));
        await tick();
        expect(session.getSnapshot()).toMatchObject({ beside: null, besideError: { message: 'Access denied' } });
        await session.add('/d/b.dmp');
        // Ordered only by their names, which say nothing of when they were taken: the user says the order first.
        expect(session.getSnapshot().order).toBe('names');
        expect(session.orderToSay).toBe(true);
        expect(session.canCompare).toBe(false);
        session.keepOrder();
        expect(session.getSnapshot().order).toBe('yours');
        expect(session.canCompare).toBe(true);
    });

    it('lists the dumps by when each was written when every one records it, and as the user orders them otherwise', async () => {
        const times: Record<string, string> = { '/d/b.dmp': '2026-12-11T05:00:00+00:00', '/d/c.dmp': '2026-12-11T04:00:00+00:00' };
        const { session } = fake((path) => Promise.resolve(opened(`h-${path}`, times[path] ?? null, 'Shop')), {
            capturedAt: '2026-12-11T03:00:00+00:00',
            entryAssembly: 'Shop',
        });
        await session.add('/d/b.dmp');
        await session.add('/d/c.dmp');
        expect(handles(session)).toEqual(['h-own', 'h-/d/c.dmp', 'h-/d/b.dmp']);
        expect(againstTime(session.getSnapshot().dumps)).toBeNull();

        session.move(1, 1);
        expect(againstTime(session.getSnapshot().dumps)).toMatchObject({ listedFirst: { path: '/d/b.dmp' }, writtenFirst: { path: '/d/c.dmp' } });

        // A dump that records no time goes last, and the order the user gave stays.
        await session.add('/d/d.dmp');
        expect(handles(session)).toEqual(['h-own', 'h-/d/b.dmp', 'h-/d/c.dmp', 'h-/d/d.dmp']);
        expect(againstTime(session.getSnapshot().dumps)).toMatchObject({ listedFirst: { path: '/d/b.dmp' }, writtenFirst: { path: '/d/c.dmp' } });
    });

    it('keeps dumps written in the same second in the order the user gives them, and never calls them out of order', async () => {
        // Minidumps record whole seconds, so dumps written in a quick series can share one.
        const { session } = fake((path) => Promise.resolve(opened(`h-${path}`, '2026-12-11T05:00:00+00:00')), {
            capturedAt: '2026-12-11T04:00:00+00:00',
            entryAssembly: null,
        });
        await session.add('/d/c.dmp');
        await session.add('/d/b.dmp');
        expect(handles(session)).toEqual(['h-own', 'h-/d/c.dmp', 'h-/d/b.dmp']);

        session.move(2, -1);
        expect(handles(session)).toEqual(['h-own', 'h-/d/b.dmp', 'h-/d/c.dmp']);
        expect(againstTime(session.getSnapshot().dumps)).toBeNull();
    });

    it('names the apps when the dumps are of more than one, and none when the dumps do not say', async () => {
        const app: Record<string, string> = { '/d/b.dmp': 'Shop', '/d/c.dmp': 'Billing' };
        const { session } = fake((path) => Promise.resolve(opened(`h-${path}`, null, app[path] ?? null)));
        await session.add('/d/b.dmp');
        expect(apps(session.getSnapshot().dumps)).toEqual([]);
        await session.add('/d/c.dmp');
        expect(apps(session.getSnapshot().dumps)).toEqual(['Shop', 'Billing']);
    });

    it('marks the result stale when the list changes, and removes and closes only the dumps it added', async () => {
        const { client, session } = fake();
        await session.add('/d/b.dmp');
        await session.add('/d/c.dmp');
        session.keepOrder();
        await session.compare();

        session.remove(0);
        expect(handles(session)).toHaveLength(3);
        session.remove(1);
        expect(handles(session)).toEqual(['h-own', 'h-/d/c.dmp']);
        expect(client.close).toHaveBeenCalledExactlyOnceWith('h-/d/b.dmp');
        expect(session.getSnapshot()).toMatchObject({ report, stale: true });
    });

    it('forgets why the last dump was not added once the list is moved or compared', async () => {
        const { session } = fake();
        await session.add('/d/b.dmp');
        await session.add('/d/b.dmp');
        expect(session.getSnapshot().addError?.message).toBe('This dump is in the list already.');
        session.move(1, -1);
        expect(session.getSnapshot().addError).toBeNull();

        await session.add('/d/b.dmp');
        expect(session.getSnapshot().addError).not.toBeNull();
        await session.compare();
        expect(session.getSnapshot().addError).toBeNull();
    });

    it('refuses a dump twice, by path or by the handle the host gives an open dump, and past the limit', async () => {
        const { client, session } = fake((path) => Promise.resolve(opened(path === '/d/A.dmp' ? 'h-own' : `h-${path}`)));
        await session.add('/d/a.dmp');
        expect(session.getSnapshot().addError?.message).toBe('This dump is in the list already.');
        expect(client.open).not.toHaveBeenCalled();

        await session.add('/d/A.dmp');
        expect(session.getSnapshot().addError).toMatchObject({ path: '/d/A.dmp', message: 'This dump is in the list already.' });
        expect(handles(session)).toEqual(['h-own']);
        expect(client.close).not.toHaveBeenCalled();

        for (let i = 2; i <= MAX_DUMPS; i++) {
            await session.add(`/d/${String(i)}.dmp`);
        }

        expect(handles(session)).toHaveLength(MAX_DUMPS);
        await session.add('/d/more.dmp');
        expect(session.getSnapshot().addError?.message).toBe(`At most ${String(MAX_DUMPS)} dumps can be compared at once.`);
    });

    it('says why the engine would leave a dump out of a comparison, as its census decides', () => {
        const summary = (...runtimes: ReturnType<typeof runtime>[]) => ({ runtimes }) as unknown as Parameters<typeof notComparable>[0];
        expect(notComparable(summary(runtime(1, true)))).toBeNull();
        // Only the first runtime that opened counts, as in the engine.
        expect(notComparable(summary(runtime(null, null, 'No DAC.'), runtime(1, true)))).toBeNull();
        expect(notComparable(summary(runtime(0.04, false)))).toEqual({
            message: 'the dump does not hold the whole managed heap, so a heap walk can miss objects',
            hint: FULL_DUMP,
        });
        expect(notComparable(summary(runtime(1, false)))).toEqual({
            message: 'the dump was written during a garbage collection, so a heap walk can miss objects',
            hint: 'Take the dump again.',
        });
        expect(notComparable(summary(runtime(null, null, 'No DAC.')))).toEqual({
            message: 'DumpMiner could not read the .NET runtime in the dump',
            hint: null,
        });
    });

    it('does not add a dump whose heap it cannot compare, closes it, and marks it where the folder offers it', async () => {
        const mini = (path: string) => Promise.resolve(opened(`h-${path}`, null, null, path.includes('mini') ? [runtime(0.04, false)] : undefined));
        const { client, session } = fake(mini, null, () => Promise.resolve(folder({ '/d/dump.mini.dmp': '2026-12-11T04:00:00Z' })));
        await tick();
        await session.add('/d/dump.mini.dmp');
        expect(handles(session)).toEqual(['h-own']);
        expect(client.close).toHaveBeenCalledWith('h-/d/dump.mini.dmp');
        // Offered by the folder, it says why where it is offered, in place of its Add button; the hint is said once.
        expect(session.getSnapshot().addError).toBeNull();
        const shown = wordsOf(renderToStaticMarkup(<CompareView session={session} />));
        expect(shown).toContain(
            `dump.mini.dmp · file written ${when('2026-12-11T04:00:00Z')} · 100 bytes · cannot be compared: the dump does not hold the whole managed heap, so a heap walk can miss objects.`,
        );
        expect(shown.split(FULL_DUMP)).toHaveLength(2);
        expect(renderToStaticMarkup(<CompareView session={session} />)).not.toContain('aria-label="Add dump.mini.dmp"');

        // Added by its path, the same dump from elsewhere says why where the path was typed.
        await session.add('/e/other.mini.dmp');
        expect(session.getSnapshot().addError).toEqual({
            path: '/e/other.mini.dmp',
            message: 'It cannot be compared: the dump does not hold the whole managed heap, so a heap walk can miss objects.',
            hint: FULL_DUMP,
        });
        expect(handles(session)).toEqual(['h-own']);
        expect(session.canCompare).toBe(false);
    });

    it('shows why a dump could not be opened, with the host hint, and leaves it out', async () => {
        const { session } = fake(() =>
            Promise.reject(new HostError('open', -32000, 'Dump not found: /d/x.dmp', { code: 'dump-not-found', message: 'x', hint: 'Check the path.' })),
        );
        await session.add('/d/x.dmp');
        expect(session.getSnapshot()).toMatchObject({
            phase: 'idle',
            addError: { path: '/d/x.dmp', message: 'Dump not found: /d/x.dmp', hint: 'Check the path.' },
        });
        expect(handles(session)).toEqual(['h-own']);
    });

    it('keeps the last result when a comparison fails or is stopped', async () => {
        const { client, session } = fake();
        await session.add('/d/b.dmp');
        session.keepOrder();
        await session.compare();

        client.diff.mockRejectedValueOnce(
            new HostError('diff', -32000, 'The dumps cannot be compared.', { code: 'dump-unreadable', message: 'x', hint: null }),
        );
        await session.compare();
        expect(session.getSnapshot()).toMatchObject({ report, error: { message: 'The dumps cannot be compared.', hint: null } });

        client.diff.mockImplementationOnce(
            (_params: unknown, signal?: AbortSignal) =>
                new Promise((_resolve, reject) => signal?.addEventListener('abort', () => reject(new HostError('diff', -32000, 'cancelled', null)))),
        );
        const comparing = session.compare();
        expect(session.getSnapshot().phase).toBe('comparing');
        session.stop();
        await comparing;
        expect(session.getSnapshot()).toMatchObject({ phase: 'idle', report, stopped: true, error: null });
    });

    it('closes the dumps it added when it closes, also one still opening, and never the dump of the report', async () => {
        let finish: (result: OpenResult) => void = () => undefined;
        const { client, session } = fake();
        await session.add('/d/b.dmp');
        client.open.mockImplementationOnce(() => new Promise((resolve) => (finish = resolve)));
        const adding = session.add('/d/c.dmp');

        session.close();
        finish({ handle: 'h-late' } as OpenResult);
        await adding;
        await tick();
        expect(client.close.mock.calls.map(([handle]) => handle).sort()).toEqual(['h-/d/b.dmp', 'h-late']);
    });
});
