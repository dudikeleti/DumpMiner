import { describe, expect, it, vi } from 'vitest';
import type { HostClient } from '../host/client';
import { HostError } from '../host/client';
import type { AnalysisProgress, AnalysisReport, OpenResult } from '../host/protocol';
import { DEFAULT_OPTIONS } from './analysis-options';
import { AnalysisSession, type AnalysisState } from './analysis-session';

const run = (ruleId: string, outcome = 'ruled-out') => ({ ruleId, outcome }) as unknown as NonNullable<AnalysisProgress['run']>;
const opened = {
    handle: 'h-1',
    info: { dump: { path: '/dumps/app.dmp', capturedAt: '2026-12-11T05:00:00+00:00', entryAssembly: 'Shop' } },
} as unknown as OpenResult;

function fakeClient(analyze: HostClient['analyze'], open: () => Promise<OpenResult> = () => Promise.resolve(opened)) {
    const openMock = vi.fn(open);
    const close = vi.fn<(handle: string) => Promise<void>>(() => Promise.resolve());
    return { client: { closed: null, open: openMock, analyze, close } as unknown as HostClient, open: openMock, close };
}

const settled = async (session: AnalysisSession) => {
    for (let i = 0; i < 20 && (session.state.phase === 'opening' || session.state.phase === 'analyzing'); i++) {
        await new Promise((resolve) => setTimeout(resolve, 0));
    }
};

describe('AnalysisSession', () => {
    it('shows each rule and the first verdict as they complete, then the report', async () => {
        const report = { status: 'complete', verdict: { kind: 'diagnosed', text: 'Deadlock.', findingIds: [] } } as unknown as AnalysisReport;
        let finish: () => void = () => undefined;
        let progress: (p: AnalysisProgress) => void = () => undefined;
        const { client } = fakeClient((_params, onProgress) => {
            progress = onProgress;
            return new Promise((resolve) => (finish = () => resolve(report)));
        });
        const session = AnalysisSession.start(client, '/dumps/app.dmp');
        const states: AnalysisState[] = [];
        session.subscribe(() => states.push(session.state));
        await new Promise((resolve) => setTimeout(resolve, 0));

        progress({ requestId: 2, handle: 'h-1', run: run('DM0001', 'found'), findings: [{ id: 'f1' } as never], stageCost: null, verdict: null });
        progress({
            requestId: 2,
            handle: 'h-1',
            run: null,
            findings: [],
            stageCost: 'stacks',
            verdict: { kind: 'diagnosed', text: 'Deadlock.', findingIds: ['f1'] },
        });
        finish();
        await settled(session);

        expect(states.map((s) => [s.phase, s.runs.size, s.firstVerdict?.kind ?? null])).toEqual([
            ['analyzing', 0, null],
            ['analyzing', 1, null],
            ['analyzing', 1, 'diagnosed'],
            ['done', 1, 'diagnosed'],
        ]);
        expect(session.state.report).toBe(report);
        expect(session.state.findings).toHaveLength(1);
    });

    it('keeps when the dump was asked for and when the check that runs now started', async () => {
        vi.useFakeTimers({ toFake: ['Date'] });
        try {
            vi.setSystemTime(1_000);
            let progress: (p: AnalysisProgress) => void = () => undefined;
            const { client } = fakeClient((_params, onProgress) => {
                progress = onProgress;
                return new Promise(() => undefined);
            });
            const session = AnalysisSession.start(client, '/dumps/app.dmp');
            expect([session.state.started, session.state.checkStarted]).toEqual([1_000, null]);
            vi.setSystemTime(4_000);
            await new Promise((resolve) => setTimeout(resolve, 0));
            expect([session.state.phase, session.state.checkStarted]).toEqual(['analyzing', 4_000]);
            vi.setSystemTime(9_000);
            progress({ requestId: 2, handle: 'h-1', run: run('DM0001'), findings: [], stageCost: null, verdict: null });
            expect(session.state.checkStarted).toBe(9_000);
            // A verdict at the end of a stage is no check completing.
            vi.setSystemTime(9_500);
            progress({
                requestId: 2,
                handle: 'h-1',
                run: null,
                findings: [],
                stageCost: 'stacks',
                verdict: { kind: 'healthy', text: 'x', findingIds: [] } as never,
            });
            expect([session.state.started, session.state.checkStarted]).toEqual([1_000, 9_000]);
        } finally {
            vi.useRealTimers();
        }
    });

    it('shows the host error and its hint when the dump cannot be opened', async () => {
        const { client } = fakeClient(
            () => Promise.reject(new Error('not reached')),
            () =>
                Promise.reject(
                    new HostError('open', -32000, 'Dump not found: /dumps/x.dmp', {
                        code: 'dump-not-found',
                        message: 'Dump not found',
                        hint: 'Check the path.',
                    }),
                ),
        );

        const session = AnalysisSession.start(client, '/dumps/x.dmp');
        await settled(session);

        expect(session.state.phase).toBe('failed');
        expect(session.state.error).toEqual({ message: 'Dump not found: /dumps/x.dmp', hint: 'Check the path.', code: 'dump-not-found' });
        // Nothing was opened: the open screen takes the error back, under the path.
        expect(session.state.info).toBeNull();
    });

    it('gives every analysis a time limit, the default unless one was picked, and runs only the checks not left out', async () => {
        const report = { status: 'complete', verdict: { kind: 'no-findings', text: '', findingIds: [] } } as unknown as AnalysisReport;
        const analyze = vi.fn<HostClient['analyze']>(() => Promise.resolve(report));
        const { client } = fakeClient(analyze);

        const first = AnalysisSession.start(client, '/dumps/app.dmp');
        await settled(first);
        const again = AnalysisSession.start(client, '/dumps/app.dmp', {
            ...DEFAULT_OPTIONS,
            timeLimitSeconds: 7200,
            rules: ['DM0001', 'DM0003'],
            leftOut: ['DM0002'],
        });
        await settled(again);

        expect(analyze.mock.calls.map(([params]) => params)).toEqual([
            { handle: 'h-1', timeLimitSeconds: 1800 },
            { handle: 'h-1', timeLimitSeconds: 7200, rules: ['DM0001', 'DM0003'] },
        ]);
        expect(again.state.options.leftOut).toEqual(['DM0002']);
    });

    it("opens the dump with the program's folder that was chosen, and with none by default", async () => {
        const { client, open } = fakeClient(() => Promise.resolve({ status: 'complete' } as AnalysisReport));

        await settled(AnalysisSession.start(client, '/dumps/app.dmp'));
        await settled(AnalysisSession.start(client, '/dumps/app.dmp', { ...DEFAULT_OPTIONS, programFolder: '/srv/shop' }));

        expect(open.mock.calls).toEqual([
            ['/dumps/app.dmp', null],
            ['/dumps/app.dmp', '/srv/shop'],
        ]);
    });

    it('stops an analysis through its signal and keeps the partial report, then closes the dump', async () => {
        let signal: AbortSignal | undefined;
        const { client, close } = fakeClient((_params, _onProgress, s) => {
            signal = s;
            return new Promise((resolve) => s?.addEventListener('abort', () => resolve({ status: 'partial' } as AnalysisReport)));
        });
        const session = AnalysisSession.start(client, '/dumps/app.dmp');
        await new Promise((resolve) => setTimeout(resolve, 0));

        session.stop();
        expect(session.state.stopping).toBe(true);
        await settled(session);
        await session.close();

        expect(signal?.aborted).toBe(true);
        expect(session.state.phase).toBe('done');
        expect(session.state.report?.status).toBe('partial');
        expect(close).toHaveBeenCalledWith('h-1');
    });

    it('lets a stop during opening wait for the open, then closes the dump without analysing it', async () => {
        let finishOpen: () => void = () => undefined;
        const analyze = vi.fn(() => Promise.reject(new Error('not reached')));
        const { client, close } = fakeClient(analyze, () => new Promise((resolve) => (finishOpen = () => resolve(opened))));
        const session = AnalysisSession.start(client, '/dumps/app.dmp');

        session.stop();
        const closing = session.close();
        finishOpen();
        await closing;

        expect(session.state.phase).toBe('stopped');
        expect(session.state.error).toBeNull();
        expect(analyze).not.toHaveBeenCalled();
        expect(close).toHaveBeenCalledWith('h-1');
    });

    it('measures memory only once the analysis has ended, once per dump, and stops it on close', async () => {
        let finish: () => void = () => undefined;
        const report = { status: 'complete', verdict: { kind: 'healthy', text: 'Healthy.', findingIds: [] } } as unknown as AnalysisReport;
        const { client, close } = fakeClient(() => new Promise((resolve) => (finish = () => resolve(report))));
        const memory = vi.fn(
            (_params: unknown, signal?: AbortSignal) =>
                new Promise((_resolve, reject) => signal?.addEventListener('abort', () => reject(new Error('cancelled')))),
        );
        const retained = vi.fn();
        Object.assign(client, { memory, retained });
        const session = AnalysisSession.start(client, '/dumps/app.dmp');
        await new Promise((resolve) => setTimeout(resolve, 0));

        // The host runs one request at a time on a dump: memory waits for the analysis.
        expect(session.memory()).toBeNull();
        finish();
        await settled(session);

        const measuring = session.memory();
        expect(measuring).not.toBeNull();
        expect(session.memory()).toBe(measuring);
        expect(memory).toHaveBeenCalledOnce();
        expect(memory).toHaveBeenCalledWith({ handle: 'h-1' }, expect.any(AbortSignal));

        await session.close();
        await new Promise((resolve) => setTimeout(resolve, 0));
        expect(measuring?.getSnapshot().phase).toBe('stopped');
        expect(retained).not.toHaveBeenCalled();
        expect(close).toHaveBeenCalledWith('h-1');
    });

    it('compares only once the analysis has ended, and closes the dumps it compared with when it closes', async () => {
        const report = { status: 'complete', verdict: { kind: 'healthy', text: 'Healthy.', findingIds: [] } } as unknown as AnalysisReport;
        let finish: () => void = () => undefined;
        const { client, open, close } = fakeClient(() => new Promise((resolve) => (finish = () => resolve(report))));
        const session = AnalysisSession.start(client, '/dumps/app.dmp');
        await new Promise((resolve) => setTimeout(resolve, 0));
        expect(session.compare()).toBeNull();
        finish();
        await settled(session);

        const comparing = session.compare();
        expect(comparing).not.toBeNull();
        expect(session.compare()).toBe(comparing);
        expect(comparing?.getSnapshot().dumps).toEqual([
            { path: '/dumps/app.dmp', handle: 'h-1', own: true, capturedAt: '2026-12-11T05:00:00+00:00', app: 'Shop', modifiedAt: null },
        ]);
        open.mockResolvedValueOnce({ handle: 'h-2', info: { dump: { capturedAt: null, entryAssembly: 'Shop' } }, notCompared: null } as unknown as OpenResult);
        await comparing?.add('/dumps/app-2.dmp');

        await session.close();
        expect(close.mock.calls.map(([handle]) => handle).sort()).toEqual(['h-1', 'h-2']);
    });
});
