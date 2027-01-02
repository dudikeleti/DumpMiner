import { renderToStaticMarkup } from 'react-dom/server';
import { afterEach, describe, expect, it } from 'vitest';
import type { AnalysisReport, Finding } from '../host/protocol';
import golden from '../../../tests/golden/1.3/analysis-report.json';
import goldenUsages from '../../../tests/golden/1.3/member-usage-report.json';
import { setExpert } from '../app/expert';
import { BrokenIL, EvidenceBody, hasBody, lockSos, RestOfFinding, statesValue, whereItStopped } from './Evidence';
import { textOf } from '../testing/text';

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

    it('names a lambda by the method it is written in, not by the name the compiler gave it', () => {
        const frames = [
            frame('System.Threading.Monitor.Enter', 'System.Private.CoreLib.dll'),
            frame('Shop.Ledger+<>c__DisplayClass20_1.<Arrange>b__2', 'Shop.dll'),
        ];
        expect(whereItStopped(frames, 'Thread 4 in System.Threading.Monitor.Enter')).toBe('Your code: a lambda in Ledger.Arrange, in a call to Monitor.Enter.');
    });
});

describe('EvidenceBody', () => {
    it('says where the threads stopped in the user code of the golden report', () => {
        expect(textOf(renderToStaticMarkup(<EvidenceBody evidence={evidence('E1')} />))).toContain('Your code: Ledger.Transfer, in a call to Monitor.Enter.');
    });

    it('names each lock with its address and owner, so that locks on objects of one type read apart, and says who waits for it', () => {
        const text = textOf(renderToStaticMarkup(<EvidenceBody evidence={evidence('E2')} />));
        expect(text).toContain('Lock on Account 0x7f1000, held by thread 4');
        expect(text).toContain('Thread 5 waits for it.');
        expect(text).toContain('Lock on Account 0x7f2000, held by no live thread');
        expect(text).toContain('No thread waits for it.');
    });
});

describe('a caught exception', () => {
    afterEach(() => setExpert(false));
    const exception = evidence('E6') as Extract<Evidence, { kind: 'exception' }>;
    const caught = {
        ...exception,
        caughtBy: {
            method: 'Shop.Ledger.TryTransfer',
            methodDesc: '0x7f5a0c3b1f28',
            catchType: 'System.InvalidOperationException',
            filterOffset: null,
            passedAt: 0x0,
            tryOffset: 0x0,
            tryLength: 0x9,
            handlerOffset: 0x9,
            handlerLength: 0x15,
            runsAt: 0x10,
            source: { file: '/src/Shop/Ledger.cs', line: 57, column: 13 },
            sourceNote: null,
        },
    } satisfies Evidence;

    it('says where it was caught: the catch, the method, and the line of the catch block the thread runs, with no IL in the plain view', () => {
        const text = textOf(renderToStaticMarkup(<EvidenceBody evidence={caught} />));
        expect(text).toContain(
            'Where it was caughtBy the catch for InvalidOperationException in Ledger.TryTransfer: the exception came out of a call inside its try block, and the thread runs the catch block, at line 57 of Ledger.cs.',
        );
        expect(text).not.toContain('IL_');
        expect(text).not.toContain('dumpil');
    });

    it('gives the clause as the IL stores it in the expert view, and says why a line is not known', () => {
        setExpert(true);
        const text = textOf(renderToStaticMarkup(<EvidenceBody evidence={caught} />));
        expect(text).toContain('/src/Shop/Ledger.cs');
        expect(text).toContain(
            'The exception passed through IL_0000, in the try block from IL_0000 up to IL_0009; the thread runs IL_0010, in the handler from IL_0009 up to IL_001e. ' +
                "Both offsets are where the method's IL-to-native map starts a statement, so the call the exception came out of, and the instruction the thread runs, can come a few bytes after them.",
        );
        expect(text).toContain('for the method that caught it:dumpil 0x7f5a0c3b1f28ehinfo 0x7f5a0c3b1f28');
        setExpert(false);
        const unknown = { ...caught, caughtBy: { ...caught.caughtBy, source: null, sourceNote: 'pdb-not-found' as const } };
        expect(textOf(renderToStaticMarkup(<EvidenceBody evidence={unknown} />))).toContain('runs the catch block, with no source line: the PDB of its module');
    });

    it('says that a filter accepted the exception', () => {
        const filtered = { ...caught, caughtBy: { ...caught.caughtBy, filterOffset: 0x9 } };
        expect(textOf(renderToStaticMarkup(<EvidenceBody evidence={filtered} />))).toContain(
            'By the catch for InvalidOperationException in Ledger.TryTransfer, whose when accepted it: the exception came out of a call',
        );
    });

    it('says which finally block runs before the catch block that takes the exception', () => {
        const cleaning = {
            ...exception,
            runsFinally: {
                method: 'Shop.Ledger.Post',
                methodDesc: '0x7f5a0c3b1f40',
                catchMethod: 'Shop.Ledger.TryTransfer',
                passedAt: 0x6,
                tryOffset: 0x6,
                tryLength: 0xa,
                handlerOffset: 0x10,
                handlerLength: 0x7,
                runsAt: 0x12,
                source: { file: '/src/Shop/Ledger.cs', line: 81, column: 9 },
                sourceNote: null,
            },
        } satisfies Evidence;
        const plain = textOf(renderToStaticMarkup(<EvidenceBody evidence={cleaning} />));
        expect(plain).toContain(
            'Where it is handledA catch block in Ledger.TryTransfer takes the exception. Before that, the thread runs the finally block, or the end of a using statement, in Ledger.Post, at line 81 of Ledger.cs.',
        );
        expect(plain).not.toContain('IL_');
        setExpert(true);
        const text = textOf(renderToStaticMarkup(<EvidenceBody evidence={cleaning} />));
        expect(text).toContain('the thread runs IL_0012, in the handler from IL_0010 up to IL_0017.');
        expect(text).toContain('for the method with the finally block:dumpil 0x7f5a0c3b1f40ehinfo 0x7f5a0c3b1f40');
    });

    it('says nothing of a catch when the dump does not show the exception caught', () => {
        expect(textOf(renderToStaticMarkup(<EvidenceBody evidence={exception} />))).not.toContain('caught');
    });
});

describe('an exception that holds others', () => {
    const { exception, thread } = evidence('E6') as Extract<Evidence, { kind: 'exception' }>;
    const inner = exception.innerException;
    const kept = inner?.keptStack;
    if (inner == null || kept == null) {
        throw new Error('The golden report changed: the exception has no inner one with a kept stack.');
    }

    const shown = (of: Partial<typeof exception>): string =>
        textOf(renderToStaticMarkup(<EvidenceBody evidence={{ kind: 'exception', title: '', thread, exception: { ...exception, ...of } } as Evidence} />));

    it('says how many there are when it holds more than the one it shows', () => {
        expect(shown({ innerExceptionCount: 3 })).toContain('Inner exception, the first of 3: ');
        expect(shown({ innerExceptionCount: null })).toContain('Inner exception: ');
    });

    it('shows a stack that .NET kept as text, and the frames when it was thrown again', () => {
        const once = shown({ innerException: { ...inner, frames: [], frameCount: 0 } });
        expect(once).toContain('Its stack, as text, which .NET keeps when it throws an exception again:');
        expect(once).toContain(kept.lines.join('\n'));
        expect(once).not.toContain('Then it was thrown again here');

        const again = shown({ innerException: { ...inner, frames: exception.frames, frameCount: exception.frameCount } });
        expect(again).toContain('Where it was thrown first, as text');
        expect(again.indexOf('Then it was thrown again here:')).toBeGreaterThan(again.indexOf(kept.lines[0] ?? '?'));
    });

    it('says that lines are left out of a kept stack, and how many when that is known', () => {
        const cut = (of: Partial<typeof kept>): string => shown({ innerException: { ...inner, keptStack: { ...kept, ...of } } });
        expect(cut({ lineCount: kept.lines.length + 1200 })).toContain('… 1,200 more lines');
        expect(cut({ lineCount: kept.lines.length, lineCountIsLowerBound: true })).toContain('… more lines');
        expect(cut({ lineCount: kept.lines.length, lineCountIsLowerBound: false })).not.toContain('more lines');
    });
});

describe('what was null or zero', () => {
    afterEach(() => setExpert(false));
    const exception = evidence('E6') as Extract<Evidence, { kind: 'exception' }>;
    const value = exception.exception.faultingValue;
    if (value === null) {
        throw new Error('The golden report says what was null.');
    }

    const textWith = (change: Partial<typeof value>): string =>
        textOf(
            renderToStaticMarkup(<EvidenceBody evidence={{ ...exception, exception: { ...exception.exception, faultingValue: { ...value, ...change } } }} />),
        );

    it('says which expression it was, where the source uses it, the places the null came through, and how this is known', () => {
        expect(textWith({})).toContain(
            'quotas["images"].Limit was null in Cache.Add, at line 42 of Cache.cs.' +
                'Back to where the null came from:the local variable limit of Cache.Addthe field Quota._limit, which the property Limit returns, of the Quota 0x7f7000' +
                'How this is known: the dump still shows it null, and the instruction that failed read its null from there.',
        );
    });

    it('gives names and the path in full in the expert view', () => {
        setExpert(true);
        const text = textWith({});
        expect(text).toContain('was null in Shop.Cache.Add, at line 42 of /src/Shop/Cache.cs.');
        expect(text).toContain('the field Shop.Quota._limit');
    });

    it('names a single place in a sentence, and says what the dump does not show', () => {
        const returned = { kind: 'return' as const, name: 'Shop.Prices.Find', property: null, method: null, holder: null };
        expect(
            textWith({ missing: 'zero', source: null, sources: [returned], from: 'a.Count - b.Count', basis: ['only-candidate'], setSince: true }),
        ).toContain(
            'quotas["images"].Limit was zero in Cache.Add.The zero came from what Prices.Find gave back.' +
                'That is the result of a.Count - b.Count. The dump does not show which part of it was zero.' +
                'How this is known: nothing else in the statement can throw this exception. It has a value in the dump, so the program set one after the exception was thrown.',
        );
    });

    it('says nothing when the dump does not show what it was', () => {
        const unknown = { ...exception, exception: { ...exception.exception, faultingValue: null } };
        expect(textOf(renderToStaticMarkup(<EvidenceBody evidence={unknown} />))).not.toContain('How this is known');
    });
});

describe('how an object compares with the others of its type', () => {
    type Compared = Extract<Evidence, { kind: 'value-comparison' }>;
    const text = (value: string) => ({ kind: 'text' as const, text: value, member: null, type: null, length: null });
    const comparison: Compared = {
        kind: 'value-comparison',
        title: '3 of 1,420 live Shop.Account objects have null in Owner',
        missing: 'null',
        field: 'Shop.Account.Owner',
        property: null,
        type: 'Shop.Account',
        compared: 'type',
        count: 1420,
        countMissing: 3,
        countNotRead: 0,
        used: [{ address: '0x7f1000', type: 'Shop.Account' }],
        traits: [
            { kind: 'value', field: 'Source', value: text('import of 14 March'), count: 3, countOfOthers: 1005, used: true },
            { kind: 'value', field: 'State', value: { ...text('4'), kind: 'integer', member: 'Frozen' }, count: 3, countOfOthers: 12, used: true },
            { kind: 'type', field: 'Bank', value: { ...text('Shop.OldBank'), kind: 'type' }, count: 3, countOfOthers: 0, used: true },
            { kind: 'empty', field: 'Entries', value: null, count: 3, countOfOthers: 31, used: false },
        ],
        noTraits: null,
        query: {
            name: null,
            description: null,
            from: { type: 'Shop.Account', derived: false, liveness: 'live', generation: null },
            where: [{ field: 'Owner', op: 'eq', value: null, ignoreCase: false }],
            groupBy: null,
            minCount: null,
            sum: null,
            orderBy: null,
            descending: null,
            show: ['Source'],
            holders: false,
        },
    };
    const textWith = (change: Partial<Compared>): string => textOf(renderToStaticMarkup(<EvidenceBody evidence={{ ...comparison, ...change }} />));

    it('puts what the objects without the value share beside the others, and leads to all of them', () => {
        expect(textWith({})).toBe(
            'The code used Account 0x7f1000.' +
                'What they shareOf the 3 with nullOf the 1,417 othersThe one that the code used' +
                'Source is “import of 14 March”31,005yes' +
                'State is Frozen (4)312yes' +
                'Bank is an object of OldBank30yes' +
                'Entries is empty331no' +
                'Chance alone rarely gives this, but it does not say that one caused the other.' +
                'List the 3 without it',
        );
    });

    it('says when it compares every object that has the field, and does not say what the unknown one has', () => {
        const others = comparison.traits.slice(0, 1).map((trait) => ({ ...trait, used: null }));
        const all = textWith({ compared: 'derived-types', missing: 'zero', used: [], traits: others, countNotRead: 2 });
        expect(all).toContain(
            'The dump does not show which object the code used, so these are all the live objects that have the field, those of the types that derive from Account too.' +
                'The dump lacks the field of 2 objects.' +
                'What they shareOf the 3 with 0Of the 1,415 othersSource is',
        );
        expect(all).not.toContain('The code used');
    });

    it('says why nothing is shared, and lists only what is there', () => {
        expect(textWith({ traits: [] })).toBe(
            'The code used Account 0x7f1000.Nothing in their other fields sets them apart from the others.List the 3 without it',
        );
        expect(textWith({ traits: [], noTraits: 'too-few-objects' })).toContain('There are too few objects to tell');
        expect(textWith({ traits: [], noTraits: 'all-missing', countMissing: 1420 })).toBe('The code used Account 0x7f1000.List the 1,420 without it');
        expect(textWith({ traits: [], noTraits: 'set-since', countMissing: 0 })).toBe(
            'The code used Account 0x7f1000.The one that the code used has a value in the dump, so the program set one after the exception was thrown.',
        );
        expect(textWith({ traits: [], noTraits: 'elements', compared: 'elements', query: null })).toBe('The elements are those of Account 0x7f1000.');
    });
});

describe('the code that sets and uses the value that was missing', () => {
    type Usage = Extract<Evidence, { kind: 'member-usage' }>['usage'];
    afterEach(() => setExpert(false));

    const [golden] = goldenUsages.members as [Usage];
    const markupWith = (change: Partial<Usage> = {}): string =>
        renderToStaticMarkup(
            <EvidenceBody evidence={{ kind: 'member-usage', title: 'Code that sets and uses Shop.Account.Owner', usage: { ...golden, ...change } }} />,
        );
    const textWith = (change: Partial<Usage> = {}): string => textOf(markupWith(change));

    it('lists what each method stores, what it creates without a value, and what it needs the value for, then what was not searched', () => {
        expect(textWith()).toBe(
            'Neither the dump nor this machine has the code of Shop.Plugins.dll, so it was not searched, and there can be more places than these.' +
                'Code that sets it: 2 placesMethodStores' +
                'Ledger.Release Ledger.cs:88null' +
                'Account.Account Account.cs:14owner, its parameter' +
                'Code that creates an object and leaves it null: 1 placeMethodCreates' +
                'Import.Read Shop.Import.dllAccount, on some ways through the method' +
                'Code that uses it without a check for null in the same method: 2 of 14 placesMethodUses' +
                'Mail.Greet Mail.cs:23account.Owner, for Customer.Name' +
                'Mail.Remind Mail.cs:31accounts["acting owner"].Owner, which it passes to Mail.Send' +
                'Not searched for a use without a check, as it has no code to read or too many ways through it: Rules.Evaluate.' +
                'This is the code of the 6 modules that the dump or this machine has. ' +
                'Reflection, serializers and native code can set the field too, and a caller may have checked it.' +
                'List every place',
        );
    });

    it('leads to every place only when it lists a part, and says nothing of what there is none of', () => {
        const none = { total: 0, skip: 0, truncated: false, items: [] };
        const text = textWith({ sets: { ...none, countClearing: 0 }, creations: none, uses: none, notFollowed: [], modulesNotRead: [], countModules: 1 });
        expect(text).toBe(
            'No code was found that sets it.' +
                'No code was found that uses it without a check for null in the same method.' +
                'This is the code of the module that the dump or this machine has. ' +
                'Reflection, serializers and native code can set the field too, and a caller may have checked it.',
        );
    });

    it('says what a method stores that names no expression, and that a struct needs no check', () => {
        const sets = (expression: string | null) =>
            golden.sets && { ...golden.sets, total: 1, items: golden.sets.items.slice(0, 1).map((set) => ({ ...set, clears: false, expression })) };
        expect(textWith({ sets: sets('…') })).toContain('Ledger.Release Ledger.cs:88a computed value');
        expect(textWith({ sets: sets(null) })).toContain('Ledger.cs:88whatever a method stores that it passes the field’s address to');
        expect(textWith({ missing: 'zero' })).toContain('Ledger.Release Ledger.cs:880Account.Account');
        expect(textWith({ uses: null, type: 'System.DateTime' })).toContain('A DateTime is never null, so no code has to check it.');
        expect(textWith({ kind: 'method', sets: null, creations: null })).toContain('native code can set the value too');
    });

    it('adds the IL offset of each place in the expert view', () => {
        setExpert(true);
        expect(textWith()).toContain('Shop.Ledger.Release /src/Shop/Ledger.cs:88 · IL_0009');
        expect(textWith()).toContain('Shop.Import.Read Shop.Import.dll · IL_001a');
    });
});

describe('the calls of an async hang', () => {
    const calls = evidence('E8') as Extract<Evidence, { kind: 'async-calls' }>;

    it('says once which task calls that all await one task await, and lists each call, which opens the object that holds it', () => {
        const text = textOf(renderToStaticMarkup(<EvidenceBody evidence={calls} />));
        expect(text).toContain('All 2 calls of Checkout.PayAsync, which all await Task<int> 0x7f8000.');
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
        expect(text).toContain('CallAwaits0x7f7000Task<int> 0x7f80000x7f9000SemaphoreSlim.TaskNode 0x7fa000');
    });

    it('says where in the source the calls wait: one await for all, each await with its calls, or why it has no line', () => {
        const [first, second] = calls.calls;
        if (first?.waitsAt == null || second === undefined) {
            throw new Error('The golden report changed: E8 lists fewer than 2 calls, or the first has no await.');
        }

        const say = (listed: typeof calls.calls) => textOf(renderToStaticMarkup(<EvidenceBody evidence={{ ...calls, calls: listed }} />));
        expect(say([first, { ...second, waitsAt: first.waitsAt }])).toContain('They all wait at the await on line 41 of Checkout.cs.');
        expect(say([first])).toContain('It waits at the await on line 41 of Checkout.cs.');
        expect(say([first, second])).toContain(
            'Where the calls wait: 1 call at the await on line 41 of Checkout.cs, and 1 call at an await whose state could not be read.',
        );
        const unread = { ...first.waitsAt, source: null, sourceNote: 'pdb-not-found' as const };
        expect(say([first, { ...second, waitsAt: unread }])).toContain(
            'Where the calls wait: 1 call at the await on line 41 of Checkout.cs and 1 call at an await with no line: the PDB of its module, the symbol file that maps code to source lines, was not found where it was built, next to the module or in the symbol cache.',
        );
        expect(say([{ ...first, waitsAt: unread }])).toContain('The await it waits at has no line: the PDB of its module');
        expect(say([{ ...second }])).not.toContain('wait at');
        expect(say([{ ...first, waitsAt: { ...first.waitsAt, ilOffset: null, source: null, sourceNote: 'no-il-offset' } }])).toContain(
            'The await it waits at has no line: the code that waits could not be read, or does not say where the call waits.',
        );
    });

    it('leads to every chain of async calls, and gives dumpasync for the first call in the expert view', () => {
        expect(textOf(renderToStaticMarkup(<EvidenceBody evidence={calls} />))).toContain('Every chain of async calls, with the state of each call and task');
        setExpert(true);
        const markup = renderToStaticMarkup(<EvidenceBody evidence={calls} />);
        setExpert(false);
        expect(markup).toContain('<code>dumpasync</code>');
        expect(markup).toContain('<code>dumpasync --address 0x7f7000 --fields</code>');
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
        faultLocation: null,
        duringGarbageCollection: null,
        abortMessage: null,
        fault: null,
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

    it('names where native code faulted, a garbage collection in progress and the C library message', () => {
        const runtime = textOf(
            renderToStaticMarkup(
                <EvidenceBody
                    evidence={fatal({
                        error: 'native-crash',
                        faultLocation: {
                            address: '0x7f22160a706d',
                            module: 'libcoreclr.so',
                            function: null,
                            offset: 0x4a706d,
                            inRuntime: true,
                            symbolFrom: null,
                        },
                        duringGarbageCollection: true,
                    })}
                />,
            ),
        );
        expect(runtime).toContain("Where it faultedlibcoreclr.so+0x4a706d, in the .NET runtime's own code");
        expect(runtime).toContain('Garbage collectionIn progress when the dump was written');
        const library = textOf(
            renderToStaticMarkup(
                <EvidenceBody
                    evidence={fatal({
                        error: 'native-crash',
                        faultLocation: {
                            address: '0x7fe505ffc19d',
                            module: 'libcrash.so',
                            function: 'write_record',
                            offset: 4,
                            inRuntime: false,
                            symbolFrom: 'debug-file',
                        },
                        abortMessage: 'free(): double free detected in tcache 2',
                    })}
                />,
            ),
        );
        expect(library).toContain('Where it faultedlibcrash.so!write_record+0x4');
        expect(library).not.toContain("runtime's own code");
        expect(library).not.toContain('Garbage collection');
        expect(library).toContain('C library messagefree(): double free detected in tcache 2');
    });

    const fault = {
        registersFrom: 'exception-dispatch',
        contextAddress: '0xae5237ddc0',
        instruction: { address: '0x7fffc03cbdbf', bytes: 'c5fc1101', text: 'vmovups ymmword ptr [rcx], ymm0', codeFrom: 'file' },
        operands: [{ text: 'ymmword ptr [rcx]', address: '0x10', size: 32, access: 'write', registers: [{ name: 'rcx', value: '0x10' }], faulted: true }],
        address: { address: '0x10', kind: 'near-null', from: 'record', meanings: [], protection: null },
        registers: [
            { name: 'rcx', value: '0x10', pointsTo: null },
            { name: 'rsp', value: '0xae5237e4e8', pointsTo: 'On the stack of thread 2 (OS thread 0x197c), 0x1b18 bytes below its base.' },
        ],
        pointerOrigin: {
            register: 'rcx',
            value: '0x10',
            frame: 9,
            method: method('Shop.Pixels.Clear'),
            isArgument: true,
            name: 'buffer',
            index: 0,
            type: 'System.IntPtr',
        },
        call: null,
        guardCheckedTarget: null,
        cxxException: null,
        failFast: null,
        heapFailure: null,
        explanation: ['Address 0x10 lies in the first 64 KiB, where no memory is ever mapped.'],
        limits: ["The managed frames' arguments and locals could not be read."],
    } satisfies Extract<Evidence, { kind: 'fatal-error' }>['fault'];

    it('says why native code faulted, and what it could not read', () => {
        const text = textOf(renderToStaticMarkup(<EvidenceBody evidence={fatal({ error: 'native-crash', fault })} />));
        expect(text).toContain('Why it faultedAddress 0x10 lies in the first 64 KiB, where no memory is ever mapped.');
        expect(text).toContain("Not shownThe managed frames' arguments and locals could not be read.");
        // The registers and the instruction are the expert view's.
        expect(text).not.toContain('vmovups');
        expect(text).not.toContain('Registers');
    });

    it('shows the instruction, the address, the managed variable, the registers and WinDbg commands in the expert view', () => {
        setExpert(true);
        try {
            const text = textOf(renderToStaticMarkup(<EvidenceBody evidence={fatal({ error: 'native-crash', fault })} />));
            expect(text).toContain('Instruction0x7fffc03cbdbf vmovups ymmword ptr [rcx], ymm0 (c5fc1101, read from the module’s file');
            expect(text).toContain('Address0x10: near 0: null plus an offset');
            expect(text).toContain('Same value in managed codercx = 0x10, as argument buffer of Shop.Pixels.Clear holds it (frame 9)');
            expect(text).toContain('rsp0xae5237e4e8On the stack of thread 2');
            expect(text).toContain('.cxr 0xae5237ddc0');
            expect(text).toContain('.exr 0xae5237ddc0+0x4f0');
        } finally {
            setExpert(false);
        }
    });

    it.each([
        ['call rax', 'Call'],
        ['jmp rax', 'Jump in place of a call'],
    ])('names the instruction that went to an address without code in the expert view: %s', (instruction, title) => {
        const call = {
            address: '0x7f5eedc51166',
            location: 'libshelves.so!sort_shelves+0x26',
            module: 'libshelves.so',
            function: 'sort_shelves',
            text: instruction,
            slot: null,
            registers: [],
        };
        setExpert(true);
        try {
            const text = textOf(renderToStaticMarkup(<EvidenceBody evidence={fatal({ error: 'native-crash', fault: { ...fault, call } })} />));
            expect(text).toContain(`${title}libshelves.so!sort_shelves+0x26 ${instruction}`);
        } finally {
            setExpert(false);
        }
    });

    const raised = {
        ...fault,
        registersFrom: null,
        contextAddress: null,
        instruction: null,
        operands: [],
        address: null,
        registers: [],
        pointerOrigin: null,
        explanation: ['C++ code in crashlib.dll threw an exception of type OrderError (a std::runtime_error), at crashlib.dll!throw_order+0x3b.'],
        limits: [],
    } satisfies Extract<Evidence, { kind: 'fatal-error' }>['fault'];
    const cxx = {
        ...raised,
        cxxException: {
            types: ['OrderError', 'std::runtime_error', 'std::exception'],
            message: 'order total is negative',
            module: 'crashlib.dll',
            thrownAt: { address: '0x7ffb1c2a10bb', module: 'crashlib.dll', function: 'throw_order', symbolFrom: 'pdb', offset: 0x3b, inRuntime: false },
            objectAddress: '0xae5237e5a0',
        },
    } satisfies Extract<Evidence, { kind: 'fatal-error' }>['fault'];
    const thrownAt = { address: '0x7ffb1c2a10bb', module: 'crashlib.dll', function: 'throw_order', symbolFrom: 'pdb' as const, offset: 0x3b, inRuntime: false };

    it('says what happened when C++ code threw an exception no catch clause took, with its type and message', () => {
        const text = textOf(renderToStaticMarkup(<EvidenceBody evidence={fatal({ error: 'native-crash', fault: cxx, faultLocation: thrownAt })} />));
        expect(text).toContain('Where it was throwncrashlib.dll!throw_order+0x3b');
        expect(text).toContain('C++ exceptionOrderError (a std::runtime_error)');
        expect(text).toContain('Its messageorder total is negative');
        expect(text).toContain('What happenedC++ code in crashlib.dll threw');
        expect(text).not.toContain('Why it faulted');
        // The types and the thrown object are the expert view's.
        expect(text).not.toContain('Thrown object');
    });

    it('names the thrown type alone when no std:: type is among the ones a catch clause can catch it as', () => {
        const plain = { ...cxx, cxxException: { ...cxx.cxxException, types: ['int'], message: null } };
        const text = textOf(renderToStaticMarkup(<EvidenceBody evidence={fatal({ error: 'native-crash', fault: plain })} />));
        expect(text).toContain('C++ exceptionint');
        expect(text).not.toContain('Its message');
    });

    it("shows a C++ exception's types, thrown object and throw statement in the expert view", () => {
        setExpert(true);
        try {
            const text = textOf(renderToStaticMarkup(<EvidenceBody evidence={fatal({ error: 'native-crash', fault: cxx })} />));
            expect(text).toContain('Types a catch clause can catch it asOrderErrorstd::runtime_errorstd::exception');
            expect(text).toContain('Thrown object0xae5237e5a0, thrown by crashlib.dll');
            expect(text).toContain('Throw statementcrashlib.dll!throw_order+0x3b');
            // A raised exception has no instruction, registers or exception dispatch context to show.
            expect(text).not.toContain('Registers');
            expect(text).not.toContain('.cxr');
        } finally {
            setExpert(false);
        }
    });

    it("shows a fail-fast's reason and a damaged heap's report in the expert view", () => {
        setExpert(true);
        try {
            const failFast = { ...raised, failFast: { code: 2, name: 'FAST_FAIL_STACK_COOKIE_CHECK_FAILURE' } };
            const unknown = { ...raised, failFast: { code: 90, name: null } };
            const heap = {
                ...raised,
                heapFailure: { type: 'HEAP_FAILURE_BUFFER_OVERRUN', heap: '0x1f0000', block: '0x1f8a40', blockBefore: '0x1f8a00', blockAfter: null },
            };
            const text = (value: Extract<Evidence, { kind: 'fatal-error' }>['fault']) =>
                textOf(renderToStaticMarkup(<EvidenceBody evidence={fatal({ error: 'native-crash', fault: value })} />));
            expect(text(failFast)).toContain('Fail-fast reason2 FAST_FAIL_STACK_COOKIE_CHECK_FAILURE');
            expect(text(failFast)).toContain('What happened');
            expect(text(unknown)).toContain('Fail-fast reason90, a code this version of DumpMiner does not name');
            expect(text(heap)).toContain('What the heap reportedHEAP_FAILURE_BUFFER_OVERRUN, block 0x1f8a40 of heap 0x1f0000');
            expect(text(heap)).toContain('Nearest blocks it could still read: before, 0x1f8a00');
            expect(text(heap)).not.toContain('after,');
            expect(text(heap)).toContain('!heap -s');
        } finally {
            setExpert(false);
        }
    });

    it("says when the crash record was read from the thread's stack", () => {
        const crash: Evidence = {
            kind: 'crash',
            title: 'exception 0xc0000005 (an access violation) on OS thread 0x4d2',
            osThreadId: 0x4d2,
            signal: null,
            exceptionCode: '0xc0000005',
            unhandled: null,
            signalCode: null,
            faultAddress: '0x10',
            faultAccess: 'write',
            instructionAddress: '0x7fffc03cbdbf',
            recordedIn: 'thread-stack',
        };
        expect(textOf(renderToStaticMarkup(<EvidenceBody evidence={crash} />))).toContain('where the operating system saved it when it dispatched the fault');
        const thrown = { ...crash, exceptionCode: '0xe06d7363', faultAddress: null, faultAccess: null };
        expect(textOf(renderToStaticMarkup(<EvidenceBody evidence={thrown} />))).toContain(
            'where the code that raised the exception and Windows’ dispatch of it left copies',
        );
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
        expect(textOf(renderToStaticMarkup(<EvidenceBody evidence={counter} />))).toBe('64.0\u00a0MiB');
        // As the engine writes it, with a plain space before the unit.
        const said = { ...counter, title: '64.0 MiB in Shop.Cache' };
        expect(hasBody(said)).toBe(false);
        expect(renderToStaticMarkup(<EvidenceBody evidence={said} />)).toBe('');
        expect(hasBody({ ...counter, title: '64.0\u00a0MiB in Shop.Cache' })).toBe(false);
    });

    it('takes its value as said only as a whole number of the title, not as part of another', () => {
        const two = { ...counter, unit: 'count', value: 2 } as typeof counter;
        const titled = (title: string) => ({ ...two, title });
        // As the thread pool starvation check words it: 200 holds a 2, but does not say it.
        const pool = titled('Times the thread pool raised its thread count because threads blocked on tasks, among the last 200 changes it logged');
        expect(statesValue(pool)).toBe(false);
        expect(hasBody(pool)).toBe(true);
        expect(textOf(renderToStaticMarkup(<EvidenceBody evidence={pool} />))).toBe('2');
        for (const title of ['2 threads wait', 'Waiting threads: 2', 'Waiting threads: 2.', 'The 2, of 9']) {
            expect(statesValue(titled(title)), title).toBe(true);
        }

        for (const title of ['12 threads wait', '2.5 seconds', '2,000 objects', 'A 25% share', 'v1.2']) {
            expect(statesValue(titled(title)), title).toBe(false);
        }
    });
});

describe('a counter of objects', () => {
    afterEach(() => setExpert(false));
    const base = evidence('E4') as Extract<Evidence, { kind: 'counter' }>;
    const timers = {
        ...base,
        title: '300 objects, most of them Shop.PriceWatcher, that only periodic timers calling Shop.PriceWatcher.Poll keep alive',
        name: 'objects-kept-alive-by-timers',
        value: 300,
        unit: 'count',
        objects: [
            { address: '0x7f1000', type: 'Shop.PriceWatcher' },
            { address: '0x7f2000', type: 'Shop.PriceWatcher' },
        ],
    } as typeof base;

    it('opens even when its title states the value: it lists the first objects, each a link, and where the explorer lists them all', () => {
        expect(hasBody(timers)).toBe(true);
        const text = textOf(renderToStaticMarkup(<EvidenceBody evidence={timers} />));
        expect(text).toContain('The first 2 of the 300 by address, each a PriceWatcher. Each opens its object');
        expect(text).toContain('0x7f10000x7f2000');
        expect(text).toContain('The timers: what each one calls, when it is due and how often');
        expect(text).not.toContain('300 objects');
        expect(text).not.toContain('timerinfo');
    });

    it('gives the SOS command that lists them and the one that opens the first, in the expert view', () => {
        setExpert(true);
        const markup = renderToStaticMarkup(<EvidenceBody evidence={timers} />);
        expect(markup).toContain('<code>timerinfo</code>');
        expect(markup).toContain('<code>dumpobj 0x7f1000</code>');
    });

    it('names the type of each object when they differ, and says when it lists them all', () => {
        const mixed = { ...timers, value: 2, objects: [timers.objects?.[0], { address: '0x7f3000', type: 'Shop.AuditFlusher' }] } as typeof base;
        const text = textOf(renderToStaticMarkup(<EvidenceBody evidence={mixed} />));
        expect(text).toContain('All 2. Each opens its object');
        expect(text).toContain('0x7f1000 PriceWatcher');
        expect(text).toContain('0x7f3000 AuditFlusher');
    });

    it('leads a thread pool counter to the thread pool and threadpool -wi, and native memory to a command only WinDbg runs', () => {
        setExpert(true);
        const queued = {
            ...base,
            title: '23 work items in the thread pool',
            name: 'queued-work-items',
            value: 23,
            unit: 'count',
            objects: null,
        } as typeof base;
        const pool = textOf(renderToStaticMarkup(<EvidenceBody evidence={queued} />));
        expect(pool).toContain('The thread pool: its counters, its threads and every queued work item');
        expect(pool).toContain('threadpool -wi');
        // What hill climbing changed is in the pool's log, which only -hc prints.
        const blocking = { ...queued, name: 'thread-pool-blocking-adjustments', value: 2 } as typeof base;
        const raised = textOf(renderToStaticMarkup(<EvidenceBody evidence={blocking} />));
        expect(raised).toContain('threadpool -hcThey are the CooperativeBlocking entries that threadpool -hc lists, those that raise the thread count.');
        expect(raised).not.toContain('threadpool -wi');
        const native = { ...base, name: 'unclaimed-native-bytes', objects: null } as typeof base;
        const memory = textOf(renderToStaticMarkup(<EvidenceBody evidence={native} />));
        expect(memory).toContain('maddress -summary');
        expect(memory).toContain('maddress runs in WinDbg and cdb, not in dotnet-dump.');
    });

    it('lists the native allocations it counts, each opening the memory from its header, and reads the first with db and dq', () => {
        const allocation = (start: number) => ({
            start: `0x${start.toString(16)}`,
            address: `0x${(start + 0x10).toString(16)}`,
            sizeBytes: 4_198_400,
        });
        const lost = {
            ...base,
            title: 'Nothing points to the start of 64 of its allocations, 256.3 MiB',
            name: 'unreferenced-native-bytes',
            value: 268_697_600,
            unit: 'bytes',
            objects: null,
            allocations: Array.from({ length: 20 }, (_, i) => allocation(0x7f3d00000000 + i * 0x401000)),
        } as typeof base;
        expect(hasBody(lost)).toBe(true);
        const plain = textOf(renderToStaticMarkup(<EvidenceBody evidence={lost} />));
        expect(plain).toContain(
            "The first 20 by address, each at the address the program got from the allocator. Each opens the memory from the allocator's header in front of it.",
        );
        expect(plain).toContain('0x7f3d00000010 4.0\u00a0MiB');
        setExpert(true);
        const expert = textOf(renderToStaticMarkup(<EvidenceBody evidence={lost} />));
        expect(expert).toContain('0x7f3d00000010 4,198,400\u00a0bytes, from 0x7f3d00000000');
        expect(expert).toContain('db -c 64 0x7f3d00000010dq -c 2 0x7f3d00000000');
        expect(expert).toContain('WinDbg and cdb take db <address> L40');
        expect(expert).not.toContain('maddress');
        // A counter of allocations counts them all, so it says how many it leaves out.
        const sized = { ...lost, name: 'native-allocations-of-one-size', unit: 'count', value: 64 } as typeof base;
        expect(textOf(renderToStaticMarkup(<EvidenceBody evidence={sized} />))).toContain('The first 20 of the 64 by address');
        const two = { ...sized, value: 2, allocations: lost.allocations?.slice(0, 2) ?? null } as typeof base;
        expect(textOf(renderToStaticMarkup(<EvidenceBody evidence={two} />))).toContain('All 2, each at the address');
    });

    it('leads exceptions to the exceptions on the heap, live or dropped as dumpexceptions takes them, and threads with one stack to the stacks', () => {
        setExpert(true);
        const read = (name: string) => textOf(renderToStaticMarkup(<EvidenceBody evidence={{ ...base, name, objects: null }} />));
        const dropped = read('dropped-exceptions');
        expect(dropped).toContain('The exceptions on the heap: those that threads are throwing first, then the live ones, then garbage');
        expect(dropped).toContain('dumpexceptions -dead');
        expect(read('live-exceptions')).toContain('dumpexceptions -live');
        expect(read('threads-throwing')).toContain('clrthreads names the exception each thread throws in its last column.');
        for (const name of ['threads-with-one-stack', 'threads-waiting-for-the-lock']) {
            const stacks = read(name);
            expect(stacks).toContain('The threads, grouped by identical stacks');
            expect(stacks).toContain('pstacks');
        }
    });
});

describe('a crash', () => {
    afterEach(() => setExpert(false));
    const crash = { kind: 'crash', title: 'SIGSEGV on thread 0xa4b', osThreadId: 0xa4b, signal: 11, exceptionCode: null, unhandled: null } as Evidence;

    it('leaves the signal, the address and the thread to its title, and says what ended the process', () => {
        const fault = { ...crash, signalCode: 1, faultAddress: '0xc', faultAccess: null, instructionAddress: null } as Evidence;
        const text = textOf(renderToStaticMarkup(<EvidenceBody evidence={fault} />));
        expect(text).toBe('No .NET exception was thrown for it: the signal ended the process.');
        const abort = { ...crash, signal: 6 } as Evidence;
        expect(textOf(renderToStaticMarkup(<EvidenceBody evidence={abort} />))).toBe('The signal ended the process.');
        const write = { ...crash, signal: null, exceptionCode: '0xc0000005', faultAddress: '0x10', faultAccess: 'write' } as Evidence;
        expect(textOf(renderToStaticMarkup(<EvidenceBody evidence={write} />))).toBe('');
    });

    it('gives the commands that show the crashing thread, with the OS thread ID in decimal as setthread takes it', () => {
        setExpert(true);
        const markup = renderToStaticMarkup(<EvidenceBody evidence={crash} />);
        expect(markup).toContain('<code>setthread -t 2635</code>');
        expect(markup).toContain('<code>clrstack -f</code>');
        expect(textOf(markup)).toContain('~~[0xa4b]s');
        // A fault signal that ended the process threw no .NET exception, so pe has none to print.
        expect(markup).not.toContain('<code>pe -nested</code>');
        expect(textOf(markup)).toContain('No SOS command shows the signal');
        const abort = renderToStaticMarkup(<EvidenceBody evidence={{ ...crash, signal: 6 } as Evidence} />);
        expect(abort).toContain('<code>pe -nested</code>');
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

    it('lists the first ten of a kind, and what is of another kind after them', () => {
        const one = finding('F1');
        const thrown = Object.values(report.evidence).find((e) => e.kind === 'exception');
        const many = Array.from({ length: 1_400 }, (_, i) => [`X${String(i)}`, { ...thrown, title: `Exception ${String(i)}` } as Evidence] as const);
        const large = { ...report, evidence: { ...report.evidence, ...Object.fromEntries(many) } } as AnalysisReport;
        const markup = renderToStaticMarkup(
            <RestOfFinding report={large} finding={{ ...one, evidenceIds: ['E1', ...many.map(([id]) => id), 'E2'] }} current="E1" />,
        );
        expect([...markup.matchAll(/<summary>(.*?)<\/summary>/g)].map((m) => textOf(m[1] ?? ''))).toEqual([
            ...Array.from({ length: 10 }, (_, i) => `Exception ${String(i)}`),
            report.evidence.E2?.title,
        ]);
        expect(textOf(markup)).toContain('Show 1,390 more');
    });

    it('says what the rule counted as a line, with its value where the title lacks it', () => {
        const text = textOf(renderToStaticMarkup(<RestOfFinding report={report} finding={finding('F2')} current="E3" />));
        expect(text).toContain('64 MB in Shop.Cache: 64.0\u00a0MiB.');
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

describe('a check of IL', () => {
    afterEach(() => setExpert(false));
    const check = (fields: Partial<Extract<Evidence, { kind: 'il-check' }>>): Evidence => ({
        kind: 'il-check',
        title: 'The IL of ILProbe.Target.StackUnderflow: 1 problem the runtime meets',
        method: {
            name: 'ILProbe.Target.StackUnderflow',
            signature: 'ILProbe.Target.StackUnderflow(Int32)',
            module: 'ILProbe.dll',
            metadataToken: '0x06000005',
            methodDesc: '0x7f3f1119f038',
        },
        origin: 'profiler',
        rejitId: null,
        problems: [
            {
                offset: 1,
                effect: 'rejected',
                code: 'StackUnderflow',
                message: 'The instruction takes more values than the evaluation stack holds.',
                found: null,
                expected: null,
                token: null,
                exception: 'System.InvalidProgramException',
            },
        ],
        unverifiable: 0,
        limits: null,
        ...fields,
    });

    it('says whose IL the method runs and what the runtime does with each problem, where it is', () => {
        const text = textOf(renderToStaticMarkup(<EvidenceBody evidence={check({})} />));
        expect(text).toContain('Its ILA profiler gave it, in place of the IL its module defines');
        expect(text).toContain(
            'IL_0001Refuses to compile the method: InvalidProgramExceptionThe instruction takes more values than the evaluation stack holds.',
        );
        expect(text).not.toContain('dumpil');
    });

    it('names a ReJIT version, IL that only a verifier objects to, and what was not checked', () => {
        const text = textOf(
            renderToStaticMarkup(
                <EvidenceBody
                    evidence={check({ origin: 'rejit', rejitId: 2, problems: [], unverifiable: 3, limits: 'tokens a profiler added could not be read.' })}
                />,
            ),
        );
        expect(text).toContain('A version a profiler had the runtime compile again (ReJIT version 2)');
        expect(text).toContain('The runtime meets no problem in it.');
        expect(text).toContain('3 places are only unverifiable');
        expect(text).toContain('Not checked: tokens a profiler added could not be read.');
    });

    it('gives the types on the stack, the code and SOS for a body a profiler gave in the expert view', () => {
        setExpert(true);
        const unsafe = check({
            problems: [
                {
                    offset: 1,
                    effect: 'type-unsafe',
                    code: 'StackUnexpected',
                    message: "The instruction needs ref 'string' on the stack but finds Int32.",
                    found: 'Int32',
                    expected: "ref 'string'",
                    token: '0x0a000007',
                    exception: null,
                },
            ],
        });
        const text = textOf(renderToStaticMarkup(<EvidenceBody evidence={unsafe} />));
        expect(text).toContain(
            "IL_0001Runs it as written, using a value as a type it is notThe instruction needs ref 'string' on the stack but finds Int32.StackUnexpectedInt32ref 'string'0x0a000007",
        );
        expect(text).toContain('dumpil 0x7f3f1119f038');
    });

    it('offers dumpmd, whose IL address names the body, for a ReJIT version in the expert view', () => {
        setExpert(true);
        const text = textOf(renderToStaticMarkup(<EvidenceBody evidence={check({ origin: 'rejit', rejitId: 3 })} />));
        expect(text).toContain('dumpmd 0x7f3f1119f038');
        expect(text).not.toContain('dumpil');
    });

    it('leads from a finding that causes another to the IL it found broken, and not to IL only a verifier objects to', () => {
        const report = {
            evidence: { E1: check({}), E2: check({ method: { ...methodOf(check({})), name: 'ILProbe.Target.Unsafe' }, problems: [], unverifiable: 2 }) },
        } as unknown as AnalysisReport;
        const finding = { evidenceIds: ['E1', 'E2'] } as unknown as Finding;
        const text = textOf(renderToStaticMarkup(<BrokenIL report={report} finding={finding} />));
        expect(text).toContain('Read the IL a profiler gave');
        expect(text).toContain('StackUnderflow');
        expect(text).not.toContain('Unsafe');
        expect(renderToStaticMarkup(<BrokenIL report={report} finding={{ evidenceIds: ['E2'] } as unknown as Finding} />)).toBe('');
    });
});

function methodOf(evidence: Evidence) {
    if (evidence.kind !== 'il-check') {
        throw new Error('not an IL check');
    }

    return evidence.method;
}
