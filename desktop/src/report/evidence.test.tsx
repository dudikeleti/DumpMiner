import { renderToStaticMarkup } from 'react-dom/server';
import { describe, expect, it } from 'vitest';
import type { AnalysisReport } from '../host/protocol';
import golden from '../../../tests/golden/0.2/analysis-report.json';
import { EvidenceBody, whereItStopped } from './Evidence';

type Evidence = AnalysisReport['evidence'][string];
type Frame = Extract<Evidence, { kind: 'thread-group' }>['frames'][number];

const evidence = (id: string): Evidence => {
    const report = structuredClone(golden) as unknown as AnalysisReport;
    const found = report.evidence[id];
    if (found === undefined) {
        throw new Error(`The golden report changed: it has no evidence ${id}.`);
    }

    return found;
};

const textOf = (markup: string): string => markup.replace(/<[^>]*>/g, '').replace(/&#x27;/g, "'");

const frame = (name: string, module: string | null, kind = 'managed'): Frame => ({ kind, name, module, instructionPointer: '0x1' }) as Frame;

describe('whereItStopped', () => {
    it("names the program's method and the .NET call it waits in, not the runtime's wait at the top", () => {
        const frames = [
            frame('InlinedCallFrame', null, 'runtime'),
            frame('System.Threading.WaitSubsystem+ThreadWaitInfo.Wait', 'System.Private.CoreLib.dll'),
            frame('System.Threading.Thread.Sleep', 'System.Private.CoreLib.dll'),
            frame('Shop.Inventory.StockService.Rebuild', 'Shop.dll'),
        ];
        expect(whereItStopped(frames, 'Thread 4 in System.Threading.WaitSubsystem+ThreadWaitInfo.Wait')).toBe(
            'Your code: StockService.Rebuild, in a call to Thread.Sleep.',
        );
    });

    it('says when the top frame is the program itself, and falls back to the top frame when none is', () => {
        expect(whereItStopped([frame('Shop.Spin', 'Shop.dll')], 'Thread 1 in Shop.Spin')).toBe('Your code at the top of the stack: Shop.Spin.');
        expect(whereItStopped([frame('System.Threading.Monitor.Enter', 'System.Private.CoreLib.dll')], '3 threads in System.Threading.Monitor.Enter')).toBe(
            'The top of the stack: System.Threading.Monitor.Enter.',
        );
    });
});

describe('EvidenceBody', () => {
    it('says where the threads stopped in the user code of the golden report', () => {
        expect(textOf(renderToStaticMarkup(<EvidenceBody evidence={evidence('E1')} />))).toContain('Your code: Ledger.Transfer, in a call to Monitor.Enter.');
    });

    it('names each lock with its address and owner, so that locks on objects of one type read apart, and says who waits for it', () => {
        const text = textOf(renderToStaticMarkup(<EvidenceBody evidence={evidence('E2')} />));
        expect(text).toContain('Lock on Shop.Account 0x7f1000, held by thread 4');
        expect(text).toContain('Thread 5 waits for it.');
        expect(text).toContain('Lock on Shop.Account 0x7f2000, held by no live thread');
        expect(text).toContain('No thread waits for it.');
    });
});
