import { renderToStaticMarkup } from 'react-dom/server';
import { describe, expect, it } from 'vitest';
import type { AnalysisReport } from '../host/protocol';
import golden from '../../../tests/golden/0.2/analysis-report.json';
import { EvidenceBody, hasBody, lockSos, RestOfFinding, whereItStopped } from './Evidence';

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

const textOf = (markup: string): string =>
    markup
        .replace(/<[^>]*>/g, '')
        .replace(/&#x27;/g, "'")
        .replace(/&lt;/g, '<')
        .replace(/&gt;/g, '>');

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

describe('the calls of an async hang', () => {
    const calls = evidence('E8') as Extract<Evidence, { kind: 'async-calls' }>;

    it('says once which task calls that all await one task await, and lists each call, which opens its state machine', () => {
        const text = textOf(renderToStaticMarkup(<EvidenceBody evidence={calls} />));
        expect(text).toContain('All 2 calls of Checkout.PayAsync, which all await Tasks.Task<System.Int32> 0x7f8000.');
        expect(text).toContain('0x7f7000');
        expect(text).toContain('0x7f9000');
    });

    it('lists each call with the task it awaits when they await different tasks, and says how many it leaves out', () => {
        const [first, second] = calls.calls;
        if (first === undefined || second === undefined) {
            throw new Error('The golden report changed: E8 lists fewer than 2 calls.');
        }

        const apart: typeof calls = {
            ...calls,
            count: 150,
            calls: [first, { ...second, awaits: { address: '0x7fa000', type: 'System.Threading.SemaphoreSlim+TaskNode' } }],
        };
        const text = textOf(renderToStaticMarkup(<EvidenceBody evidence={apart} />));
        expect(text).toContain('The first 2 of the 150 calls, by address, of Checkout.PayAsync, each with the task it awaits.');
        expect(text).toContain('CallAwaits0x7f7000Tasks.Task<System.Int32> 0x7f80000x7f9000Threading.SemaphoreSlim+TaskNode 0x7fa000');
    });
});

describe('a fatal error', () => {
    const method = (name: string) => ({ name, signature: null, module: 'Shop.dll', metadataToken: null, methodDesc: null });
    const fatal = (fields: Partial<Extract<Evidence, { kind: 'fatal-error' }>>): Evidence => ({
        kind: 'fatal-error',
        title: 'Fatal error on thread 4',
        error: 'stack-overflow',
        thread: { managedThreadId: 4, osThreadId: 0x4d2 },
        osThreadId: 0x4d2,
        recursion: [],
        recursionSource: null,
        returnAddresses: null,
        message: null,
        nativeMethod: null,
        caller: null,
        ...fields,
    });

    it('lists the methods of a stack overflow in the order they call each other', () => {
        const text = textOf(
            renderToStaticMarkup(<EvidenceBody evidence={fatal({ recursion: ['Shop.Menu.Trail', 'Shop.Menu.Prefix'], recursionSource: 'stack-walk' })} />),
        );
        expect(text).toContain('What ended the processA stack overflow');
        expect(text).toContain('Methods that called each other, in orderMenu.TrailMenu.Prefix');
        expect(text).not.toContain('Read from');
    });

    it('says when the methods of a stack overflow were read from return addresses', () => {
        const text = textOf(
            renderToStaticMarkup(
                <EvidenceBody evidence={fatal({ recursion: ['Shop.Menu.Walk'], recursionSource: 'return-addresses', returnAddresses: 10701 })} />,
            ),
        );
        expect(text).toContain('Method that called itselfMenu.Walk');
        expect(text).toContain('Read from10,701 return addresses on the stack: the stack walk stopped before the recursion');
    });

    it('names the caller of Environment.FailFast and its message, and the native method a crash went through', () => {
        const failFast = textOf(
            renderToStaticMarkup(
                <EvidenceBody evidence={fatal({ error: 'fail-fast', caller: method('Shop.Ledger.Post'), message: 'Ledger out of balance.' })} />,
            ),
        );
        expect(failFast).toContain('Called Environment.FailFastLedger.Post');
        expect(failFast).toContain('MessageLedger out of balance.');
        const native = textOf(
            renderToStaticMarkup(
                <EvidenceBody
                    evidence={fatal({ error: 'native-crash', thread: null, caller: method('Shop.Pixels.Clear'), nativeMethod: method('Shop.Pixels.Memset') })}
                />,
            ),
        );
        expect(native).toContain('OS thread 0x4d2, which runs no managed code');
        expect(native).toContain('Called native codePixels.ClearThroughPixels.Memset');
    });

    it('says when a later version names an error this one does not know', () => {
        expect(textOf(renderToStaticMarkup(<EvidenceBody evidence={fatal({ error: 'out-of-stack-space' as 'stack-overflow' })} />))).toContain(
            'A fatal error this version of DumpMiner does not name',
        );
    });
});

describe('a counter', () => {
    const counter = evidence('E4') as Extract<Evidence, { kind: 'counter' }>;

    it('shows its value only when its title does not say it, and never its machine name', () => {
        expect(hasBody(counter)).toBe(true);
        expect(textOf(renderToStaticMarkup(<EvidenceBody evidence={counter} />))).toBe('64.0 MiB');
        const said = { ...counter, title: '64.0 MiB in Shop.Cache' };
        expect(hasBody(said)).toBe(false);
        expect(renderToStaticMarkup(<EvidenceBody evidence={said} />)).toBe('');
    });
});

describe("the rest of a finding's evidence", () => {
    const report = structuredClone(golden) as unknown as AnalysisReport;
    const finding = (id: string) => {
        const found = report.findings.find((f) => f.id === id);
        if (found === undefined) {
            throw new Error(`The golden report changed: it has no finding ${id}.`);
        }

        return found;
    };

    it('shows every other piece in place, folded under its title, so that no drawer leads to another', () => {
        const markup = renderToStaticMarkup(<RestOfFinding report={report} finding={finding('F1')} current="E1" />);
        expect(markup).not.toContain('<button');
        expect([...markup.matchAll(/<summary>(.*?)<\/summary>/g)].map((m) => textOf(m[1] ?? ''))).toEqual([
            report.evidence.E2?.title,
            report.evidence.E7?.title,
            report.evidence.E8?.title,
        ]);
    });

    it('says what the rule counted as a line, with its value where the title lacks it', () => {
        const text = textOf(renderToStaticMarkup(<RestOfFinding report={report} finding={finding('F2')} current="E3" />));
        expect(text).toContain('64 MB in Shop.Cache: 64.0 MiB.');
        expect(text).not.toContain('retained-bytes');
    });
});

describe('lockSos', () => {
    const lock = (address: string, type: string) => ({ lockObject: { address, type } });

    it("lists the sync blocks, which name each lock statement's owner, and a System.Threading.Lock's own fields", () => {
        expect(lockSos([lock('0x10', 'Shop.Account'), lock('0x20', 'Shop.Account')])).toEqual(['syncblk']);
        expect(lockSos([lock('0x30', 'System.Threading.Lock')])).toEqual(['dumpobj 0x30']);
        expect(lockSos([lock('0x10', 'Shop.Account'), lock('0x30', 'System.Threading.Lock')])).toEqual(['syncblk', 'dumpobj 0x30']);
        expect(lockSos([])).toEqual([]);
    });
});
