import type { ReactNode } from 'react';
import { renderToStaticMarkup } from 'react-dom/server';
import { afterEach, describe, expect, it, vi } from 'vitest';
import goldenLocks from '../../../tests/golden/1.3/lock-report.json';
import goldenModules from '../../../tests/golden/1.3/module-report.json';
import goldenObject from '../../../tests/golden/1.3/object-report.json';
import goldenObjects from '../../../tests/golden/1.3/object-list-report.json';
import goldenRoots from '../../../tests/golden/1.3/root-path-report.json';
import goldenThreads from '../../../tests/golden/1.3/thread-report.json';
import goldenTypes from '../../../tests/golden/1.3/type-report.json';
import goldenWhatIf from '../../../tests/golden/1.3/whatif-report.json';
import goldenAnalysis from '../../../tests/golden/1.3/analysis-report.json';
import goldenMethod from '../../../tests/golden/1.3/method-report.json';
import goldenDecompile from '../../../tests/golden/1.3/decompile-report.json';
import goldenWhatIs from '../../../tests/golden/1.3/whatis-report.json';
import goldenMetadata from '../../../tests/golden/1.3/metadata-report.json';
import goldenExceptions from '../../../tests/golden/1.3/exception-list-report.json';
import goldenFinalizer from '../../../tests/golden/1.3/finalizer-queue-report.json';
import goldenHandles from '../../../tests/golden/1.3/handle-report.json';
import goldenSegments from '../../../tests/golden/1.3/segment-report.json';
import goldenComparison from '../../../tests/golden/1.3/object-comparison.json';
import goldenStack from '../../../tests/golden/1.3/stack-report.json';
import goldenReproduce from '../../../tests/golden/1.3/reproduce-report.json';
import goldenRuntime from '../../../tests/golden/1.3/runtime-report.json';
import goldenStrings from '../../../tests/golden/1.3/string-report.json';
import goldenSyncBlocks from '../../../tests/golden/1.3/sync-block-report.json';
import goldenVerification from '../../../tests/golden/1.3/heap-verification-report.json';
import goldenOutOfMemory from '../../../tests/golden/1.3/out-of-memory-report.json';
import goldenMemoryRead from '../../../tests/golden/1.3/memory-read-report.json';
import goldenUsages from '../../../tests/golden/1.3/member-usage-report.json';
import { setExpert } from '../app/expert';
import { csharpName, csharpNames, plural } from '../report/format';
import { HostError, type HostClient } from '../host/client';
import type {
    AnalysisReport,
    DelegateInvocation,
    FrameVariable,
    MetadataReport,
    LockReport,
    MethodReport,
    ModuleReport,
    ObjectComparison,
    ObjectField,
    ObjectReport,
    ReproduceReport,
    RootPath,
    StackFrame,
    StackReport,
    StackRoot,
} from '../host/protocol';
import { declaringType, EvidenceBody, YourCode, YourLine, type Evidence } from '../report/Evidence';
import { ExploreContext, PlaceContext, useCurrentPlace, type Explorer } from './context';
import { ask, ExploreSession, type Query } from './explore-session';
import { CompareWith } from './CompareView';
import { exceptionsSummary, finalizerVerdict } from './HeapLists';
import { HeapView } from './HeapView';
import { ExploreLeads } from './Leads';
import { ModulesView } from './ModulesView';
import { Domains, RuntimeTypeView } from './RuntimeView';
import { CallsSummary, rawBytesPlace, slotNoteWords, unreportedWords, Value } from './ObjectView';
import { chainCuts } from './chains';
import { exploreItems, lookUpQuery, queryItems, whatIsItems, whatIsValue } from './palette';
import {
    codePlace,
    comparePlace,
    describePlace,
    filterOf,
    heapListPlace,
    insidePlace,
    memoryPlace,
    metadataPlace,
    moduleOf,
    objectPlace,
    runtimeTypePlace,
    threadPlace,
    tokenPlace,
    typePlace,
    whatIfPlace,
    type Place,
} from './places';
import {
    calleeOf,
    foldWords,
    foundByWords,
    heldWords,
    mapNotes,
    nativeFramesNoteWords,
    nativeWords,
    rootsNoteWords,
    sourceNotes,
    Stack,
    symbolFromWords,
    unwindNoteWords,
    whereWords,
} from './StackView';
import { frameVariablesNoteWords, unnamedArgumentWords, unnamedWords, whereItLives } from './FrameVariables';
import { lockCommands, ThreadsView } from './ThreadsView';
import { Reproduction } from './ReproduceView';
import { programWords, sandboxWords } from './reproduce-words';
import { CUT_HINT, cutProblem } from './WhatIfView';
import { callBefore, CodeView, csharpPieces, cutPieces, ilCallIn, linesSpan, mappingAt, methodSos, pointAt, withParts } from './CodeView';
import { clauseFields, headerFields, ilBlocks, ilLabel, ilLines, storedHex } from './il';
import { ilOperandClass } from './ILView';
import { partsOf, stopWords } from './JitView';
import { frameRootsNoteWords } from './threads';
import { memberCounts, methodCodeTarget } from './MetadataView';
import { addressAt, MEMORY_RANGE } from './MemoryView';
import { UsagesView } from './UsagesView';
import { textOf } from '../testing/text';

const tick = () => new Promise((resolve) => setTimeout(resolve, 0));

/** The host's answers, by its client's method names, as the golden documents have them. */
const GOLDEN: Record<string, unknown> = {
    threads: goldenThreads,
    locks: goldenLocks,
    types: goldenTypes,
    objects: goldenObjects,
    object: goldenObject,
    roots: goldenRoots,
    whatIf: goldenWhatIf,
    modules: goldenModules,
    method: goldenMethod,
    decompile: goldenDecompile,
    metadata: goldenMetadata,
    exceptions: goldenExceptions,
    finalizer: goldenFinalizer,
    handles: goldenHandles,
    segments: goldenSegments,
    saveObject: goldenObject,
    compareObjects: goldenComparison,
    stack: goldenStack,
    runtime: goldenRuntime,
    whatis: goldenWhatIs,
    strings: goldenStrings,
    syncBlocks: goldenSyncBlocks,
    verifyHeap: goldenVerification,
    outOfMemory: goldenOutOfMemory,
    readMemory: goldenMemoryRead,
    usages: goldenUsages,
};

/** An explorer whose session already holds the answers to the queries given, as a view finds them after its first render. */
async function explorer(queries: readonly Query[], answers: Record<string, unknown> = GOLDEN, dumpPath = '/dumps/shop.dmp') {
    const client = Object.fromEntries(
        Object.entries(answers).map(([method, result]) => [method, typeof result === 'function' ? result : () => Promise.resolve(structuredClone(result))]),
    );
    const session = new ExploreSession(client as unknown as HostClient, 'h-1');
    for (const query of queries) {
        session.ask(query);
    }

    await tick();
    const value: Explorer = { go: vi.fn(), replace: vi.fn(), session, dumpPath };
    const render = (node: ReactNode) => renderToStaticMarkup(<ExploreContext value={value}>{node}</ExploreContext>);
    return { session, explorer: value, render, text: (node: ReactNode) => textOf(render(node)) };
}

afterEach(() => setExpert(false));

describe('ThreadsView', () => {
    it('names the threads that wait for each other in a cycle, and each lock with its holder and waiters', async () => {
        const { render } = await explorer([ask.threads(), ask.locks()]);
        const markup = render(<ThreadsView thread={null} locksTable />);
        expect(textOf(markup)).toContain('2 threads wait for a lock. Threads 4, 5 wait for each other in a cycle: a deadlock, so none of them can go on.');
        expect(markup).toContain('<tr class="growing"><th scope="row">');
        expect(textOf(markup)).toContain('0x7f3a2c01e100 Account · lock statement (Monitor)54');
        expect(textOf(markup)).toContain('0x7f3a2c01e0a8 Account · lock statement (Monitor)45');
    });

    it('shows in Expert view where the runtime keeps each lock, as syncblk shows it, with the command for each lock', async () => {
        const { render } = await explorer([ask.threads(), ask.locks()]);
        expect(render(<ThreadsView thread={null} locksTable />)).not.toContain('MonitorHeld');
        setExpert(true);
        const text = textOf(render(<ThreadsView thread={null} locksTable />));
        expect(text).toContain('MonitorHeldRecursionWaiting, as the runtime countsOwner Thread objectOwner OS thread IDSystem.Threading.Lock');
        expect(text).toContain('a sync block index 20x55d0c1a42148111');
        expect(text).toContain('0x7f3a2c01f420');
        expect(text).toContain('syncblk 2');
        expect(text).not.toContain('syncblk -all');
        expect(lockCommands([])).toEqual([]);
    });

    it('draws the locks as a loop of the threads that wait for each other, unless the table is asked for', async () => {
        const { render } = await explorer([ask.threads(), ask.locks()]);
        const markup = render(<ThreadsView thread={null} />);
        expect(markup).toContain('data-graph="cycle" data-threads="4 5"');
        expect(markup).toContain('data-lock="0x7f3a2c01e100" data-waiters="4" data-holder="5"');
        expect(markup).toContain('data-lock="0x7f3a2c01e0a8" data-waiters="5" data-holder="4"');
        expect(textOf(markup)).toContain('A red loop is a deadlock.');
        expect(markup).not.toContain('<table');
        // The switch's name is shown before it, and is what names the group of buttons.
        const named = /role="radiogroup"[^>]*aria-labelledby="([^"]+)"[^>]*><span class="view-switch-label" id="([^"]+)">Show the locks as<\/span>/.exec(
            markup,
        );
        expect(named?.[1]).toBe(named?.[2]);
        expect(render(<ThreadsView thread={null} locksTable />)).not.toContain('data-graph');
    });

    it('groups the threads by stack, and opens every group when there are few', async () => {
        const { render } = await explorer([ask.threads(), ask.locks()]);
        const markup = render(<ThreadsView thread={null} />);
        expect(textOf(markup)).toContain('5 live .NET threads, in 3 groups: the threads of a group have the same stack.');
        expect(textOf(markup)).toContain(
            'The process had 3 other threads as well, which never ran .NET code: the runtime has no record of them, so they have no .NET stack.',
        );
        expect(markup.match(/<details open="">/g)).toHaveLength(3);
        // What each thread is for and its name, once: a role all threads of a group share tags the group.
        expect(textOf(markup)).toContain('Threads 4 · “Transfer-1”, 5 · “Transfer-2” · press an ID for that thread’s own stack');
        expect(textOf(markup)).toContain('Threads 2 · finalizer, 3 · press an ID');
        expect(markup).toContain('<span class="tag role">main thread</span>');
        expect(markup).not.toContain('<table');
        expect(textOf(markup)).toContain(
            '2 threads in Ledger.Transfer, in a call to Monitor.Enter In the deadlockThe innermost frame is in .NET’s own code: System.Threading.WaitSubsystem+ThreadWaitInfo.Wait.',
        );
        expect(markup).not.toContain('class="here"');
    });

    it('marks the thread gone to, and says when the dump has no such thread', async () => {
        const { render, text } = await explorer([ask.threads(), ask.locks()]);
        const markup = render(<ThreadsView thread={5} />);
        expect(markup).toContain('<span tabindex="-1" class="here">5</span>');
        expect(markup).toContain('class="thread-group focused"');
        expect(text(<ThreadsView thread={99} />)).toContain('Thread 99 is not among the live .NET threads of this dump.');
    });

    it("shows the thread gone to with its own stack: each frame's IL offset and source line, and the objects it keeps alive", async () => {
        const stack = { ...goldenStack, thread: { ...goldenStack.thread, managedThreadId: 5 } };
        const { render } = await explorer([ask.threads(), ask.locks(), ask.stack(5)], { ...GOLDEN, stack });
        const markup = render(<ThreadsView thread={5} />);
        const shown = textOf(markup);
        expect(shown).toContain('Thread 5’s own stack');
        expect(shown).toContain('Thread 5 (named “Checkout-1”). It is throwing or handling InvalidOperationException 0x7f3a29c0d210.');
        expect(shown).not.toContain('ThreadOBJ');
        expect(shown).toContain('Shop.Banking.Account.Transfer(Account, Int32) Shop.dllAt line 28 of /src/Shop/Banking/Account.cs.');
        expect(shown).toContain('Keeps alive Account 0x7f3a29c0b088Keeps alive Account 0x7f3a29c0c100');
        expect(shown).toContain('2 frames outside your code');
        expect(shown).toContain('The first 5 frames of 16. Show all 16 frames');
        expect(markup).toContain('<span tabindex="-1" class="here">5</span>');
        // The other threads of a group go to their own stacks.
        expect(render(<ThreadsView thread={null} />)).toMatch(/Threads <span>(<a|<span)[^>]*role="link"[^>]*>4</);
    });

    it('links a reference into an object to the byte it points to, in the memory layout', async () => {
        const items = goldenStack.frames.items.map((f, i) =>
            i === 2
                ? {
                      ...f,
                      roots: [
                          ...f.roots,
                          { ...f.roots[0], slot: '0x7f3a24ffdc08', interior: true, interiorAddress: '0x7f3a29c0b0a0' },
                          { ...f.roots[0], slot: '0x7f3a24ffdc10', interior: true, interiorAddress: '0x7f3a29c0b090' },
                      ],
                  }
                : f,
        );
        const stack = { ...goldenStack, thread: { ...goldenStack.thread, managedThreadId: 5 }, frames: { ...goldenStack.frames, items } } as StackReport;
        const { render } = await explorer([ask.threads(), ask.locks(), ask.stack(5)], { ...GOLDEN, stack });
        const markup = render(<ThreadsView thread={5} />);
        expect(textOf(markup)).toContain('Keeps alive Account 0x7f3a29c0b088, pointing inside it, as a ref or a span does (to bytes +8 and +24 of it)');
        expect(markup.match(/role="link"><span>\+(8|24)<\/span>/g)).toHaveLength(2);
        setExpert(true);
        expect(textOf(render(<ThreadsView thread={5} />))).toContain('(to bytes +0x8 and +0x18 of it)');
    });

    it("shows each frame's arguments and locals with their values where it stands, open under the user's code", async () => {
        const stack = { ...goldenStack, thread: { ...goldenStack.thread, managedThreadId: 5 } };
        const { text } = await explorer([ask.threads(), ask.locks(), ask.stack(5)], { ...GOLDEN, stack });
        const shown = text(<ThreadsView thread={5} />);
        expect(shown).toContain('Under a frame are its arguments and locals, with their values where it stands, and the objects it keeps alive');
        expect(shown).toContain('Hide its 3 arguments and 5 locals');
        expect(shown).toContain('NameDeclared typeValueArgumentsthisAccount0x7f3a29c0b088 AccounttoAccount0x7f3a29c0b0e0 Accountamountint25');
        expect(shown).toContain('25LocalsV_0Account0x7f3a29c0b088 AccountV_1booltrue');
        expect(shown).toContain('stateTransferState1 Debited');
        // A DateTime reads as its date; the field it keeps it in is for Expert.
        expect(shown).toContain('startedAtDateTime2021-07-11 00:43:19.1684096 UTC');
        expect(shown).not.toContain('_dateData');
        expect(shown).toContain('feedecimalno location recordedNo location recorded: the JIT compiler did not record where the variable is at this point.');
        expect(shown).toContain('V_0 and V_1 have no name: the compiler made them for itself, and the PDB names only the source’s variables.');
        expect(shown).not.toContain('Where it lives');
        // The frame outside the user's code: its button would say what it holds; this one holds no arguments and its locals were not read.
        setExpert(true);
        const expert = text(<ThreadsView thread={5} />);
        expect(expert).toContain('ValueWhere it lives');
        expect(expert).toContain('amountSystem.Int3225a register');
        expect(expert).toContain('thisShop.Banking.Account0x7f3a29c0b088 Shop.Banking.Account0x7f3a24ffdc08');
        expect(expert).toContain('No arguments. Its locals are not read: the dump lacks the method’s IL header, which lists them.');
    });

    it("folds the arguments and locals of frames outside the user's code behind a button that counts them", async () => {
        const items = goldenStack.frames.items.map((f, i) =>
            i === 2 ? { ...f, module: 'System.Private.CoreLib.dll', name: 'System.Threading.Monitor.Enter' } : f,
        );
        const stack = { ...goldenStack, thread: { ...goldenStack.thread, managedThreadId: 5 }, frames: { ...goldenStack.frames, items } } as StackReport;
        setExpert(true);
        const { render } = await explorer([ask.threads(), ask.locks(), ask.stack(5)], { ...GOLDEN, stack });
        const markup = render(<ThreadsView thread={5} />);
        expect(textOf(markup)).toContain('Show its 3 arguments and 5 locals');
        expect(markup).toContain('aria-expanded="false"');
        expect(textOf(markup)).not.toContain('Arguments');
    });

    it("says once why no frame's arguments and locals were read, and why a frame's were not", async () => {
        const note = 'DumpMiner reads arguments and local variables from dumps of x64 processes only.';
        const items = goldenStack.frames.items.map((f) => ({ ...f, arguments: null, locals: null, variablesNote: null }));
        const stack = {
            ...goldenStack,
            thread: { ...goldenStack.thread, managedThreadId: 5 },
            variablesNote: note,
            frames: { ...goldenStack.frames, items },
        } as StackReport;
        const { text } = await explorer([ask.threads(), ask.locks(), ask.stack(5)], { ...GOLDEN, stack });
        const shown = text(<ThreadsView thread={5} />);
        expect(shown.split(note)).toHaveLength(2);
        expect(shown).toContain('Under a frame are the objects it keeps alive');
        expect(shown).not.toMatch(/(Show|Hide) its/);

        const unwalked = goldenStack.frames.items.map((f, i) => (i === 2 ? { ...f, arguments: null, locals: null, variablesNote: 'not-walked' } : f));
        const other = { ...stack, variablesNote: null, frames: { ...goldenStack.frames, items: unwalked } } as StackReport;
        const again = await explorer([ask.threads(), ask.locks(), ask.stack(5)], { ...GOLDEN, stack: other });
        expect(again.text(<ThreadsView thread={5} />)).toContain(
            'Its arguments and locals are not read: the runtime’s data access library, which reads them, walked no frame here.',
        );
        expect(frameVariablesNoteWords('from-a-newer-engine')).toBe('Its arguments and locals are not read.');
    });

    it("says why a local has no name, where a variable lives, and why a struct's fields are not shown", async () => {
        const frame = goldenStack.frames.items[2] as StackFrame;
        const locals = (frame.locals ?? []) as FrameVariable[];
        // The stack says once for each module that its PDB was not read, and so names no local.
        expect(unnamedWords({ ...frame, sourceNote: 'pdb-not-found', source: null }, locals)).toBeNull();
        expect(sourceNotes([{ ...frame, sourceNote: 'pdb-not-found', source: null }])[0]).toBe(
            'The PDB of Shop.dll, the symbol file that maps code to source lines, was not found where it was built, next to the module or in the symbol cache, so its frames have no source line and their locals no name but their slot in the IL, V_0 on.',
        );
        expect(unnamedWords({ ...frame, ilOffset: null, ilOffsetNote: 'prolog' }, locals.slice(1))).toBe(
            'V_1 has no name here: the PDB names a slot for the IL a variable is in scope for, and where this frame is in its IL is not known; a slot the compiler uses for itself has no name at all.',
        );
        expect(unnamedWords(frame, locals.slice(2))).toBeNull();
        const [self, to, amount] = (frame.arguments ?? []) as [FrameVariable, FrameVariable, FrameVariable];
        const args = [self, to, amount];
        expect(unnamedArgumentWords(args)).toBeNull();
        expect(unnamedArgumentWords(args.map((v) => (v.index === 0 ? v : { ...v, name: null })))).toBe(
            'argument 1 and argument 2 have no name: the runtime’s data access library names arguments from their method’s metadata, and has no name for them in this dump.',
        );
        expect(unnamedArgumentWords([{ ...to, name: null }])).toBe(
            'argument 1 has no name: the runtime’s data access library names arguments from their method’s metadata, and has no name for it in this dump.',
        );

        const [, , , startedAt, fee] = locals as [FrameVariable, FrameVariable, FrameVariable, FrameVariable, FrameVariable];
        expect(whereItLives(fee)).toBe('not recorded');
        expect(whereItLives({ ...startedAt, home: null })).toBe('more than one place');
        const inRegisters = { ...startedAt, home: null, inRegister: true, fields: null };
        const generic = { ...startedAt, type: 'System.Collections.Generic.KeyValuePair<System.String, System.Int32>', fields: null };
        const structThis = { ...startedAt, name: 'this', value: '0x7f3a24ffdc40', home: '0x7f3a24ffdc08' };
        const variables = [inRegisters, generic, structThis, { ...startedAt, index: 5, fields: [] }].map((v, i) => ({ ...v, index: i }));
        const items = goldenStack.frames.items.map((f, i) => (i === 2 ? { ...f, locals: variables } : f));
        const stack = { ...goldenStack, thread: { ...goldenStack.thread, managedThreadId: 5 }, frames: { ...goldenStack.frames, items } } as StackReport;
        const { text } = await explorer([ask.threads(), ask.locks(), ask.stack(5)], { ...GOLDEN, stack });
        const shown = text(<ThreadsView thread={5} />);
        expect(shown).toContain('a struct the code keeps in registers; its fields are not read from them');
        expect(shown).toContain('KeyValuePair<string, int>its fields are not read: the dump does not describe its type, as for a generic struct');
        expect(shown).toContain('thisDateTimethe struct at 0x7f3a24ffdc40, 2021-07-11 00:43:19.1684096 UTC');
        expect(shown).toContain('a struct with no fields');
        setExpert(true);
        expect(text(<ThreadsView thread={5} />)).toContain('the struct at 0x7f3a24ffdc40, 2021-07-11 00:43:19.1684096 UTC_dateData = 5249301628419072000');
    });

    it('names the locks a frame keeps alive: the one the thread holds and the one it waits for', async () => {
        const [held, awaited] = (goldenLocks as unknown as LockReport).locks.items;
        const roots = (goldenStack.frames.items[2] as StackFrame).roots ?? [];
        const items = goldenStack.frames.items.map((f, i) =>
            i === 2
                ? {
                      ...f,
                      roots: roots.map((r, k) => ({
                          ...r,
                          target: { address: k === 0 ? (held?.lockObject.address ?? '') : (awaited?.lockObject.address ?? ''), type: 'Shop.Banking.Account' },
                      })),
                  }
                : f,
        );
        const stack = { ...goldenStack, thread: { ...goldenStack.thread, managedThreadId: 5 }, frames: { ...goldenStack.frames, items } } as StackReport;
        const { text } = await explorer([ask.threads(), ask.locks(), ask.stack(5)], { ...GOLDEN, stack });
        const shown = text(<ThreadsView thread={5} />);
        expect(shown).toContain('Keeps alive Account 0x7f3a2c01e100: the lock this thread holds, which thread 4 waits for');
        expect(shown).toContain('Keeps alive Account 0x7f3a2c01e0a8: the lock this thread waits for, held by thread 4');
        setExpert(true);
        expect(text(<ThreadsView thread={5} />)).toContain('the lock this thread holds, which thread 4 waits for, in rbp-0x30');
    });

    it('shows native frames by module and export, folded outside the user’s code, with how each was found in the expert view', async () => {
        const stack = { ...goldenStack, thread: { ...goldenStack.thread, managedThreadId: 5 } };
        const { text } = await explorer([ask.threads(), ask.locks(), ask.stack(5)], { ...GOLDEN, stack });
        const plain = text(<ThreadsView thread={5} />);
        expect(plain).toContain(
            'A native frame names its module and the function that holds it, from the module’s symbol table, debug file, PDB or exports; each frame says which in the Expert view.',
        );
        expect(plain).not.toContain('libc.so.6!pthread_cond_wait+0x20d');
        setExpert(true);
        const expert = text(<ThreadsView thread={5} />);
        expect(expert).toContain(
            'libc.so.6!pthread_cond_wait+0x20d, native code ip 0x7f4a1209b8ad sp 0x7f3a24ffd740, from the registers the dump saved for the thread',
        );
        expect(expert).toContain(
            'libcoreclr.so+0x3b1e69, native code ip 0x7f4a11db1e69 sp 0x7f3a24ffde10, from the registers the runtime recorded where managed code was left',
        );
        expect(expert).not.toContain('libc.so.6!pthread_cond_wait+0x20d libc.so.6');
    });

    it('says what a native frame’s name leaves out and why unwinding stopped', () => {
        const native = goldenStack.frames.items[0] as StackFrame;
        expect(nativeWords(native)).toBe(', native code');
        expect(nativeWords({ ...native, symbolIsExact: false, foundBy: 'interrupted-context' })).toBe(
            ', native code, named by the nearest function its module exports before it, where the thread was interrupted, as by a signal or an exception',
        );
        expect(unwindNoteWords('no-caller-registers')).toBe(
            'The native frames past this one are not shown: native code called it; the runtime kept no record of the caller’s registers, and DumpMiner reads unwind information only for precompiled methods.',
        );
        expect(unwindNoteWords('caller-memory-missing')).toBe(
            'This is not where the thread started. The frames past this one are not shown: the dump lacks what .NET needs to find them, such as what it keeps about the caller’s code.',
        );
        expect(unwindNoteWords('from-a-newer-engine')).toBe('The native frames past this one are not shown: native unwinding could not go on.');
        expect(foundByWords('from-a-newer-engine')).toBe('found by native unwinding');
        expect(nativeWords({ ...native, symbolIsExact: false, symbolFrom: 'pdb' })).toBe(
            ', native code, named by the nearest function its PDB names before it',
        );
        expect(symbolFromWords('debug-file')).toBe('named by its module’s debug file');
        expect(symbolFromWords('from-a-newer-engine')).toBe('named by its module’s symbols');
        expect(nativeFramesNoteWords('unsupported-platform')).toContain('DumpMiner unwinds native code on x64 Windows and Linux dumps only');
        expect(nativeFramesNoteWords('from-a-newer-engine')).toBe('Native frames are not shown.');
    });

    it('says why a frame has no IL offset or source line, and where a frame holds an object', () => {
        const frame = goldenStack.frames.items[2] as StackFrame;
        expect(whereWords({ ...frame, ilOffset: null, ilOffsetNote: 'prolog', source: null, sourceNote: 'no-il-offset' })).toBe(
            'In the prolog, before the method’s first IL instruction.',
        );
        expect(whereWords({ ...frame, source: null, sourceNote: 'pdb-not-found' })).toBe('In the code for IL_002a.');
        const enter: StackFrame = { ...frame, name: 'System.Threading.Monitor.Enter' };
        expect(whereWords({ ...frame, source: null, sourceNote: 'pdb-not-found' }, enter)).toBe('In the code for IL_002a, in its call to Monitor.Enter.');
        expect(whereWords(frame, enter)).toBe('In the code for IL_002a, line 28 of /src/Shop/Banking/Account.cs, in its call to Monitor.Enter.');
        expect(whereWords(frame, enter, csharpNames, false)).toBe('At line 28 of /src/Shop/Banking/Account.cs, in its call to Monitor.Enter.');
        // Outside the expert view, no IL offset: without a source line, the call is where the frame is in words the user reads.
        expect(whereWords({ ...frame, source: null, sourceNote: 'pdb-not-found' }, enter, csharpNames, false)).toBe('In its call to Monitor.Enter.');
        expect(whereWords({ ...frame, source: null, sourceNote: 'pdb-not-found' }, null, csharpNames, false)).toBe('');
        expect(whereWords({ ...frame, source: null, sourceNote: 'no-sequence-point' }, enter, csharpNames, false)).toBe(
            'In its call to Monitor.Enter; no source line for this instruction, as for code the compiler generated.',
        );
        expect(whereWords({ ...frame, source: null, sourceNote: 'no-sequence-point' }, null, csharpNames, false)).toBe(
            'No source line for this instruction, as for code the compiler generated.',
        );
        expect(whereWords({ ...frame, ilOffset: null, ilOffsetNote: 'prolog', source: null, sourceNote: 'no-il-offset' }, null, csharpNames, false)).toBe(
            'At the method’s start, before its first line runs.',
        );
        expect(whereWords({ ...frame, ilOffset: null, ilOffsetNote: 'no-map', source: null, sourceNote: 'no-il-offset' }, enter, csharpNames, false)).toBe(
            'In code the runtime made for the method, such as a stub, in its call to Monitor.Enter.',
        );
        const wrapper: StackFrame = { ...frame, ilOffset: null, ilOffsetNote: 'async-wrapper', source: null, sourceNote: 'no-il-offset' };
        expect(whereWords(wrapper, enter)).toBe(
            'In the wrapper the runtime writes around an async method, for callers that want its task; it runs none of the method’s IL, in its call to Monitor.Enter.',
        );
        expect(whereWords(wrapper, null, csharpNames, false)).toBe('In code the runtime made to start the async method.');
        expect(mapNotes([wrapper])).toEqual([]);
        expect(frameVariablesNoteWords('async-wrapper')).toContain('its locals are its own, not the method’s');
        const runtime = goldenStack.frames.items[1] as StackFrame;
        expect(calleeOf([runtime, frame, enter], enter)).toBe(frame);
        expect(calleeOf([runtime, frame, enter], frame)).toBeNull();
        expect(whereWords({ ...frame, source: null, sourceNote: 'no-sequence-point' })).toBe(
            'In the code for IL_002a; no source line for this instruction, as for code the compiler generated.',
        );
        const without = (module: string, sourceNote: StackFrame['sourceNote']): StackFrame => ({ ...frame, module, source: null, sourceNote, locals: [] });
        expect(
            sourceNotes([
                without('Shop.dll', 'pdb-not-found'),
                without('Shop.dll', 'pdb-not-found'),
                without('System.Private.CoreLib.dll', 'pdb-not-found'),
                without('Legacy.dll', 'windows-pdb'),
            ]),
        ).toEqual([
            'The PDBs of Shop.dll and System.Private.CoreLib.dll, the symbol files that map code to source lines, were not found where they were built, next to the module or in the symbol cache, so their frames have no source line.',
            'The PDB of Legacy.dll is a Windows PDB, which DumpMiner does not read, so its frames have no source line; portable PDBs are read.',
            'Nothing is wrong with the dump: each frame still names its method and where it is in its IL.',
        ]);
        expect(sourceNotes([without('Gen.dll', 'no-pdb')])).toEqual([
            'Gen.dll has no PDB, the symbol file that maps code to source lines, so its frames have no source line.',
            'Nothing is wrong with the dump: each frame still names its method and where it is in its IL.',
        ]);
        expect(sourceNotes([without('Gen.dll', 'no-pdb')], false).at(-1)).toBe('Nothing is wrong with the dump: each frame still names its method.');
        expect(sourceNotes([frame])).toEqual([]);
        const unmapped: StackFrame = { ...frame, ilOffset: null, ilOffsetNote: 'map-not-read', source: null, sourceNote: 'no-il-offset' };
        expect(whereWords(unmapped)).toBe('At an IL offset that is not known.');
        expect(mapNotes([unmapped, unmapped, frame, { ...unmapped, ilOffsetNote: 'other-code' }])).toEqual([
            'For 2 frames, the runtime’s map from native code to IL could not be read from the dump, so where they are in their method’s IL, and their source line, are not known.',
            '1 frame runs another version of its method’s native code than the one the runtime maps to IL, such as the first, quickly compiled version or code that replaced a long-running loop, so where it is in its method’s IL, and its source line, is not known.',
        ]);
        expect(whereWords({ ...unmapped, ilOffsetNote: 'other-code' })).toBe('At an IL offset that is not known.');
        expect(mapNotes([frame])).toEqual([]);
        expect(whereWords(goldenStack.frames.items[1] as StackFrame)).toBe('');
        const root: StackRoot = {
            slot: '0x7f3a24ffdc00',
            register: 'rbp-0x30',
            target: { address: '0x7f3a29c0b088', type: 'Shop.Banking.Account' },
            interior: false,
            pinned: false,
            interiorAddress: null,
        };
        const twice = [root, { ...root, slot: '0x7f3a24ffdc08', register: 'rbp-0x28', interior: true, interiorAddress: '0x7f3a29c0b0a0' }];
        expect(heldWords(twice, true)).toBe('in rbp-0x30 (0x7f3a24ffdc00) and rbp-0x28 (0x7f3a24ffdc08), pointing inside it, as a ref or a span does');
        expect(heldWords([{ ...root, register: null }], true)).toBe('in slot 0x7f3a24ffdc00');
        expect(heldWords(twice, false)).toBe('pointing inside it, as a ref or a span does');
        expect(heldWords([root], false)).toBe('');
        expect(heldWords([{ ...root, slot: null, register: null, pinned: true }], true)).toBe('in register not named, pinned, as fixed does');
        expect(foldWords([frame, frame])).toBe('2 frames outside your code, folded; they keep 2 objects alive');
    });

    it("says when a thread's roots were not read, and that the thread had ended", async () => {
        const stack = {
            ...goldenStack,
            thread: { ...goldenStack.thread, managedThreadId: 5, isAlive: false, isFinalizer: true },
            threadDetails: { ...goldenStack.threadDetails, name: null, roles: ['finalizer'] },
            rootsNote: 'exception-dispatch',
            frames: { ...goldenStack.frames, items: goldenStack.frames.items.map((f) => ({ ...f, roots: null })) },
        } as StackReport;
        const { text } = await explorer([ask.threads(), ask.locks(), ask.stack(5)], { ...GOLDEN, stack });
        const shown = text(<ThreadsView thread={5} />);
        expect(shown).toContain('Thread 5 · finalizer. It had ended when the dump was written; its ID was not yet reused.');
        // A thread that has not started is in the runtime's list as well.
        const row = { ...goldenStack.threadDetails, name: null, roles: [], isAlive: false, stateFlags: ['background', 'unstarted', 'clr-owns'] };
        const { text: early } = await explorer([ask.threads(), ask.locks(), ask.stack(5)], {
            ...GOLDEN,
            stack: { ...stack, thread: { ...stack.thread, isFinalizer: false }, threadDetails: row },
        });
        expect(early(<ThreadsView thread={5} />)).toContain('Thread 5. It had not started when the dump was written.');
        // Without the thread's row, the runtime's flags still name the finalizer.
        const { text: older } = await explorer([ask.threads(), ask.locks(), ask.stack(5)], { ...GOLDEN, stack: { ...stack, threadDetails: null } });
        expect(older(<ThreadsView thread={5} />)).toContain('Thread 5, the thread that runs finalizers. It had ended');
        expect(shown).toContain('The objects the frames keep alive are not read: this thread is throwing an exception on .NET 10 or earlier');
        expect(shown).not.toContain('Keeps alive');
        expect(rootsNoteWords('from-a-newer-engine')).toBe('The objects the frames keep alive are not read.');
    });

    it('says when the thread stopped where the runtime does not report its frame exactly, under that frame', async () => {
        const stack = {
            ...goldenStack,
            thread: { ...goldenStack.thread, managedThreadId: 5 },
            // The frame the thread runs is the top one; here the method's frame below a runtime frame stands in for it.
            frames: { ...goldenStack.frames, items: goldenStack.frames.items.map((f, i) => (i === 2 ? { ...f, rootsNote: 'stopped-outside-safe-point' } : f)) },
        } as StackReport;
        const { text } = await explorer([ask.threads(), ask.locks(), ask.stack(5)], { ...GOLDEN, stack });
        const shown = text(<ThreadsView thread={5} />);
        expect(shown.split('The objects listed for this frame may be wrong: the thread stopped in it where the runtime never stops a thread')).toHaveLength(2);
        expect(frameRootsNoteWords('from-a-newer-engine')).toBe('The objects listed for this frame may not be those it keeps alive.');
    });

    it('says under each frame whose GC information the dump lacks that the runtime reports nothing it holds', async () => {
        const stack = {
            ...goldenStack,
            thread: { ...goldenStack.thread, managedThreadId: 5 },
            frames: {
                ...goldenStack.frames,
                items: goldenStack.frames.items.map((f, i) => (i === 2 ? { ...f, roots: [], rootsNote: 'gc-information-missing' } : f)),
            },
        } as StackReport;
        const { text } = await explorer([ask.threads(), ask.locks(), ask.stack(5)], { ...GOLDEN, stack });
        const shown = text(<ThreadsView thread={5} />);
        expect(
            shown.split(
                'The runtime reports nothing this frame holds, though it may hold objects: neither the dump nor the module’s file holds the GC information of its code',
            ),
        ).toHaveLength(2);
    });

    it("says when a thread's stack cannot be walked, without frames to describe", async () => {
        const stack = {
            ...goldenStack,
            thread: { ...goldenStack.thread, managedThreadId: 5 },
            rootsNote: 'no-thread-context',
            frames: { ...goldenStack.frames, total: 0, truncated: false, items: [] },
        } as StackReport;
        const { text } = await explorer([ask.threads(), ask.locks(), ask.stack(5)], { ...GOLDEN, stack });
        const shown = text(<ThreadsView thread={5} />);
        expect(shown).toContain(
            'This thread’s stack cannot be read: a stack is walked from the registers the dump saved for the thread, and the dump holds none for this one.',
        );
        expect(shown).not.toContain('Each frame says');
        expect(shown).not.toContain('0 frames');
    });

    it('says when a thread runs no managed code, whose stack words are not references', async () => {
        const stack = {
            ...goldenStack,
            thread: { ...goldenStack.thread, managedThreadId: 5 },
            rootsNote: 'no-managed-code',
            frames: { ...goldenStack.frames, total: 0, truncated: false, items: [] },
        } as StackReport;
        const { text } = await explorer([ask.threads(), ask.locks(), ask.stack(5)], { ...GOLDEN, stack });
        const shown = text(<ThreadsView thread={5} />);
        expect(shown).toContain('This thread runs no managed code, so the garbage collector finds no references on its stack.');
        expect(shown).not.toContain('Keeps alive');
    });

    it('adds OS thread IDs, stack signatures, the thread table and SOS in the expert view', async () => {
        const { text, render } = await explorer([ask.threads(), ask.locks()]);
        expect(text(<ThreadsView thread={null} />)).not.toContain('clrstack');
        setExpert(true);
        const shown = text(<ThreadsView thread={null} />);
        expect(shown).toContain('(OS 0x');
        expect(shown).toMatch(/Stack signature \w+: an ID made from the names of this stack's methods, not from addresses\./);
        expect(shown).toContain('clrstack -all');
        expect(shown).toContain('syncblk');
        // Every thread in a table, as clrthreads lists them, sorted by a column's header.
        expect(shown).toContain(
            '6 threads the runtime knows, 1 of them ended and waiting for their Thread object to be collected, and 3 operating system threads',
        );
        expect(shown).toContain('A lock count of −1 means this runtime does not count the monitors a thread holds');
        expect(shown).toContain('clrthreadsthreads');
        const table = render(<ThreadsView thread={null} />);
        expect(table).toContain('aria-label="Every thread, as clrthreads lists them" tabindex="0"');
        expect(table.match(/<th scope="col" aria-sort="none">/g)).toHaveLength(10);
        expect(table.match(/<tr( class="mute")?><td class="num">/g)).toHaveLength(goldenThreads.threadList.length);
        expect(textOf(table)).toContain('no .NET thread');
        expect(textOf(table)).toContain('legal-to-join, background, clr-owns');
        // The boxes of the wait-for graph name each thread's OS thread too, as syncblk does.
        expect(render(<ThreadsView thread={null} />)).toMatch(
            /class="node wait[^"]*"[^>]*><span class="node-title thread-title"[^>]*><span class="go"[^>]*>Thread \d+<\/span><span class="os mute mono"> · OS 0x[0-9a-f]+</,
        );
        // A lock's label keeps to one line, so it names the type as C# does, in full in its tooltip, rather than cut to a namespace.
        expect(render(<ThreadsView thread={null} />)).toMatch(/<span class="clamp"><span class="go mono"[^>]*><span title="Shop\.Banking\.Account">Account</);
        // A thread's own stack names its OS thread only here.
        const stack = { ...goldenStack, thread: { ...goldenStack.thread, managedThreadId: 5 } };
        const own = await explorer([ask.threads(), ask.locks(), ask.stack(5)], { ...GOLDEN, stack });
        expect(own.text(<ThreadsView thread={5} />)).toContain('Thread 5 (OS thread 0x5f6, named “Checkout-1”). It is throwing');
    });

    it('shows what the runtime records of a thread, each frame’s signature and method descriptor, in the expert view', async () => {
        const stack = { ...goldenStack, thread: { ...goldenStack.thread, managedThreadId: 5 } } as StackReport;
        setExpert(true);
        const { text } = await explorer([ask.threads(), ask.locks(), ask.stack(5)], { ...GOLDEN, stack });
        const shown = text(<ThreadsView thread={5} />);
        expect(shown).toContain(
            'DBG9ThreadOBJ0x55c41f503050State0x2021220 legal-to-join, background, clr-owns, fully-initialized, interruptibleGC modecooperative: it runs .NET code, which a garbage collection waits forLock count−1, not counted by the runtimeGC alloc context0x7f3a2a013060:0x7f3a2a015010',
        );
        expect(shown).toContain('clrthreadsthreadstate 0x2021220');
        expect(shown).toContain('Shop.Banking.Account.Transfer(Shop.Banking.Account, Int32) Shop.dll');
        expect(shown).toContain('MethodDesc 0x7f3a3a2071c8');
    });

    it('says why an OS thread the runtime has no record of has no stack', async () => {
        const report = {
            ...goldenStack,
            thread: null,
            threadNote: 'no-runtime-thread',
            threadDetails: { ...goldenStack.threadDetails, managedThreadId: null, osThreadId: 0x6d2, address: null, name: null, state: null, stateFlags: null },
            frames: { ...goldenStack.frames, total: 0, truncated: false, items: [] },
        } as StackReport;
        const { text } = await explorer([]);
        expect(text(<Stack report={report} onAll={vi.fn()} />)).toBe(
            'OS thread 0x6d2. The runtime has no record of this thread, so it never ran .NET code and has no .NET stack: it is a thread of native code, such as one the runtime or a native library started.',
        );
    });

    it('lists the native frames of an OS thread the runtime has no record of, unfolded', async () => {
        const native = goldenStack.frames.items.filter((f) => f.kind === 'native').map((f, index) => ({ ...f, index }));
        const report = {
            ...goldenStack,
            thread: null,
            threadNote: 'no-runtime-thread',
            threadDetails: { ...goldenStack.threadDetails, managedThreadId: null, osThreadId: 0x6d2, address: null, name: null, state: null, stateFlags: null },
            frames: { total: 2, totalIsLowerBound: false, skip: 0, truncated: false, items: native },
        } as StackReport;
        const { text } = await explorer([]);
        const shown = text(<Stack report={report} onAll={vi.fn()} />);
        expect(shown).toContain(
            'OS thread 0x6d2. The runtime has no record of this thread, so it never ran .NET code and has no .NET stack: it is a thread of native code, such as one the runtime or a native library started. A native frame names its module and the function that holds it, from the module’s symbol table, debug file, PDB or exports; each frame says which in the Expert view.',
        );
        expect(shown).not.toContain('Each frame says where it is');
        expect(shown).toContain('libc.so.6!pthread_cond_wait+0x20d');
        expect(shown).toContain('libcoreclr.so+0x3b1e69');
        expect(shown).toContain('Fold the frames outside your code');
    });

    it('says when the walk of a stack stopped before its outermost frame', async () => {
        const { text } = await explorer([]);
        const cut = text(<Stack report={{ ...goldenStack, frames: { ...goldenStack.frames, totalIsLowerBound: true } } as StackReport} onAll={vi.fn()} />);
        expect(cut).toContain(`${String(goldenStack.frames.total)} frames read`);
        expect(cut).toContain(
            'The runtime’s walk stopped at 4,096 frames, as in runaway recursion or a corrupt stack: the thread has more, and its outermost frames are not listed.',
        );
        expect(text(<Stack report={goldenStack as StackReport} onAll={vi.fn()} />)).not.toContain('walk stopped');
    });

    it('says why the stack of an OS thread the runtime has no record of is not read', async () => {
        const report = {
            ...goldenStack,
            thread: null,
            threadNote: 'no-runtime-thread',
            threadDetails: { ...goldenStack.threadDetails, managedThreadId: null, osThreadId: 0x6d2, address: null },
            frames: { total: 0, totalIsLowerBound: false, skip: 0, truncated: false, items: [] },
            nativeFramesNote: 'unsupported-platform',
        } as StackReport;
        const { text } = await explorer([]);
        expect(text(<Stack report={report} onAll={vi.fn()} />)).toContain('DumpMiner unwinds native code on x64 Windows and Linux dumps only');
    });

    it('says what it is reading while the host works, and why it cannot read once the host stopped', async () => {
        const { session, render } = await explorer([]);
        expect(textOf(render(<ThreadsView thread={null} />))).toContain("Reading every thread's stack");
        session.close();
        const gone = renderToStaticMarkup(
            <ExploreContext value={{ go: vi.fn(), replace: vi.fn(), session: null, dumpPath: '' }}>
                <ThreadsView thread={null} />
            </ExploreContext>,
        );
        expect(textOf(gone)).toContain('The DumpMiner host stopped, so the dump cannot be read any more.Open the dump again.');
    });
});

describe('HeapView', () => {
    it('counts the heap and lists the types with the most bytes first, each a link to its objects', async () => {
        const { render } = await explorer([ask.types(100, '')]);
        const markup = render(<HeapView place={{ kind: 'types' }} />);
        expect(textOf(markup)).toContain(
            'The heap holds 126.5\u00a0KiB in 888 live objects of 282 types: the objects the program can still reach, without dead ones and free space.',
        );
        expect(textOf(markup)).toContain('The 3 with the most bytes, of 282.');
        expect(markup).toContain(
            '<span class="go mono" data-rac="" tabindex="0" data-react-aria-pressable="true" role="link">System.<wbr aria-hidden="true"/>String</span>',
        );
        // The numbers first, as SOS lists them, so that a long name in a narrow window hides none of them.
        expect(textOf(markup)).toContain('ObjectsOwn sizeType');
        expect(textOf(markup)).toContain('24051.0\u00a0KiBSystem.String');
        expect(textOf(markup)).toContain('Show 100 types');
    });

    it('counts all objects of one part of the heap by method table, with their tally and the SOS commands', async () => {
        const filter = { liveness: 'all', generation: 'gen0' } as const;
        const types = {
            ...goldenTypes,
            thresholds: { ...goldenTypes.thresholds, liveness: 'all', generation: 'gen0', byMethodTable: true },
            types: {
                total: 1,
                truncated: false,
                items: [
                    {
                        type: 'System.String',
                        count: 408,
                        bytes: 65512,
                        methodTable: '0x7f3a3a206e18',
                        module: 'System.Private.CoreLib.dll',
                        live: { count: 246, bytes: 52970 },
                        dead: { count: 162, bytes: 12542 },
                    },
                ],
            },
            allObjects: { live: { count: 636, bytes: 71358 }, dead: { count: 145, bytes: 14648 }, free: { count: 10, bytes: 368 }, segments: 1 },
        };
        setExpert(true);
        const { session, render } = await explorer([ask.types(100, '', filter, true)], { ...GOLDEN, types });
        session.kept.set('types.counted', filter);
        session.kept.set('types.byMethodTable', true);
        const markup = render(<HeapView place={{ kind: 'types' }} />);
        const text = textOf(markup);
        expect(text).toContain('In generation 0, as a walk of its 1 segment or region finds it');
        expect(text).toContain('Live objects63671,358Dead objects, not yet freed14514,648Free space between objects10368In all79186,374');
        expect(text).toContain('ObjectsOwn sizeLiveDeadTypeMethod tableModule');
        expect(text).toContain('40865,512246162System.String0x7f3a3a206e18System.Private.CoreLib.dll');
        expect(text).toContain('dumpheap -stat -gen gen0');
        expect(text).toContain('dumpgen gen0');
        expect(text).not.toContain('thread-static fields: an object');
        expect(markup).toMatch(/role="radiogroup"[^>]*><span class="view-switch-label" id="[^"]+">Which objects to count<\/span>/);
    });

    it('says why SOS can count fewer live objects, beside the command that counts them', async () => {
        setExpert(true);
        const { text } = await explorer([ask.types(100, '')]);
        const shown = text(<HeapView place={{ kind: 'types' }} />);
        expect(shown).toContain('dumpheap -stat -live');
        expect(shown).toContain(
            "SOS's -live and -dead do not follow thread-static fields: an object that only a thread-static field keeps alive is live here and dead to SOS",
        );
        expect(shown).not.toContain('Method table');
    });

    it('offers no SOS command and no filter where the dump does not hold the heap, as dumpheap prints nothing there', async () => {
        setExpert(true);
        const notRead = { ...goldenTypes, status: 'failed', reasonCode: 'heap-not-in-dump' };
        const { text } = await explorer([ask.types(100, '')], { ...GOLDEN, types: notRead });
        const shown = text(<HeapView place={{ kind: 'types' }} />);
        expect(shown).toContain('Not read: the dump does not hold the whole managed heap.');
        expect(shown).not.toContain('The same in SOS');
        expect(shown).not.toContain('thread-static fields');
        // Choices for a list that cannot exist would do nothing.
        expect(shown).not.toContain('Which objects to count');
        expect(shown).not.toContain('Find types by name');
        expect(shown).not.toContain('One row per method table');
        expect(shown).not.toContain('Pick a type to list its objects');
        // Nor in the plain view: the heading and the banner, with what to capture instead, and no help for a list it cannot show.
        setExpert(false);
        const plain = text(<HeapView place={{ kind: 'types' }} />);
        expect(plain).toMatch(/Objects on the heap, by typeNot read: the dump does not hold the whole managed heap\.Take a full dump/);
        expect(plain).not.toContain('Find what keeps it alive');
    });

    it('lists the dead objects of one method table, and the command that lists them in SOS', async () => {
        const place = { kind: 'objects', type: 'Shop.CacheEntry', skip: 0, methodTable: '0x7f3a3a206e18', liveness: 'dead' } as const;
        const objects = {
            ...goldenObjects,
            type: null,
            methodTable: '0x7f3a3a206e18',
            liveness: 'dead',
            objects: { ...goldenObjects.objects, items: goldenObjects.objects.items.map((item) => ({ ...item, live: false })) },
        };
        setExpert(true);
        const { text } = await explorer([ask.objects('Shop.CacheEntry', 0, filterOf(place), place.methodTable)], { ...GOLDEN, objects });
        const shown = text(<HeapView place={place} />);
        expect(shown).toContain('Of method table 0x7f3a3a206e18 only');
        expect(shown).toContain('96 dead objects, 4.5\u00a0KiB in all');
        expect(shown).toContain('dumpheap -mt 0x7f3a3a206e18 -dead');
    });

    it('lists the duplicate strings, the most bytes in extra copies first, each with a copy to open', async () => {
        const { render, text } = await explorer([ask.strings('live', 0)]);
        const plain = text(<HeapView place={{ kind: 'strings', skip: 0 }} />);
        expect(plain).toContain('2,790 strings, 184.0\u00a0KiB, hold 1,893 distinct values. Copies beyond the first of each value take 39.7\u00a0KiB.');
        expect(plain).toContain('“Pending”64022.5\u00a0KiB22.5\u00a0KiB0x7f3a2c020a18');
        expect(plain).toContain('Values 1 to 2 of 205.');
        expect(plain).not.toContain('dumpheap');
        setExpert(true);
        const expert = textOf(render(<HeapView place={{ kind: 'strings', skip: 0 }} />));
        expect(expert).toContain('“Pending”64023,04023,0040f3e1c2a9b8d7c6e5f4a3b2c1d0e9f8a');
        expect(expert).toContain('dumpheap -strings -live');
        // The summary gives exact bytes too, as the table below it and SOS do.
        expect(expert).toMatch(/2,790 strings, [\d,]+\u00a0bytes, hold 1,893 distinct values\. Copies beyond the first of each value take [\d,]+\u00a0bytes\./);
    });

    it('lists the sync block table with each monitor’s holder, and in Expert view its raw fields', async () => {
        const { render, text } = await explorer([ask.syncBlocks(false, 0)]);
        const plain = text(<HeapView place={{ kind: 'sync-blocks', skip: 0 }} />);
        expect(plain).toContain('3 entries, 1 of them free and 1 held by a thread.');
        expect(plain).toContain('10x7f3a2c01c5f0 OrderBook421none');
        expect(plain).toContain('2free: no object uses itnone00none');
        // A thread in Monitor.Wait on an object does not hold its monitor: the sync block lists it apart.
        expect(plain).toContain('30x7f3a2c01c7a8 objectnone00thread 6');
        expect(plain).not.toContain('48212374');
        setExpert(true);
        const expert = textOf(render(<HeapView place={{ kind: 'sync-blocks', skip: 0 }} />));
        expect(expert).toContain("Read through the runtime's data access library, as SOS reads it.");
        expect(expert).toContain('In Monitor.WaitHash codeSyncBlock');
        expect(expert).toContain('thread 6482123740x55d0c1a42178');
        // The holder's Thread object and OS thread ID under it, as SOS's owning thread info; then SyncBlock and MonitorHeld.
        expect(expert).toContain('Held by thread (managed ID), its Thread object and OS thread ID');
        expect(expert).toContain('Times entered (SOS Recursion)');
        expect(expert).toContain('MonitorHeld as SOS prints it: 1 while a thread holds the lock, plus 2 for each thread waiting to take it.');
        expect(expert).toContain('OrderBook40x55d0c19e7a40OS 0x189f21none');
        expect(expert).toContain('0x55d0c1a4211810x7f3a2c01f3d0none');
        expect(expert).toContain('syncblk -all');
    });

    it('names each corruption the heap check finds, where in its object, and as verifyheap names it', async () => {
        const { render, text } = await explorer([ask.verifyHeap(0)]);
        const plain = text(<HeapView place={{ kind: 'heap-check', skip: 0 }} />);
        expect(plain).toContain('2 corruptions found in 1,702 objects, free space included, in 6 segments or regions, and 2 sync block entries.');
        expect(plain).toContain('0x7f3a2c0122b8 Ordera reference it holds points to no objectoffset 0x80x7f3a2c012008');
        expect(plain).toContain('0x7f3a2c012310 OrderBookits header and the sync block table disagreeits header0x08000002');
        setExpert(true);
        const expert = textOf(render(<HeapView place={{ kind: 'heap-check', skip: 0 }} />));
        expect(expert).toContain('SyncBlockMismatchgeneration 00x55d0c1b0c9102, 3');
        expect(expert).toContain('InvalidObjectReferencegeneration 00x55d0c1b0c910not about sync blocks');
        expect(expert).toContain('verifyheap');

        const healthy = { ...goldenVerification, corruptions: { total: 0, skip: 0, truncated: false, items: [] } };
        const clean = await explorer([ask.verifyHeap(0)], { ...GOLDEN, verifyHeap: healthy });
        expect(clean.text(<HeapView place={{ kind: 'heap-check', skip: 0 }} />)).toContain(
            'No corruption found in 1,702 objects, free space included, in 6 segments or regions, and 2 sync block entries.',
        );
    });

    it('says which allocation failed for lack of memory and why, or that none did', async () => {
        const { render, text } = await explorer([ask.outOfMemory()]);
        const plain = text(<HeapView place={{ kind: 'out-of-memory' }} />);
        expect(plain).toContain('An allocation failed for lack of memory, on the only GC heap.');
        const servers = await explorer([ask.outOfMemory()], { ...GOLDEN, outOfMemory: { ...goldenOutOfMemory, heaps: 8 } });
        expect(servers.text(<HeapView place={{ kind: 'out-of-memory' }} />)).toContain('An allocation failed for lack of memory, on 1 of the 8 GC heaps.');
        // The runtime leaves the heap unrecorded without a failure to get memory: the size tells, and the page says so.
        expect(plain).toContain('016,777,240large object heap, by its sizethe garbage collector could not commit more memory');
        // Which garbage collection it was is a debugger's measure.
        expect(plain).not.toContain('During collection');
        expect(plain).toContain('By its size, an allocation of 85,000 bytes or more is for the large object heap');
        expect(plain).not.toContain('small object heap');
        setExpert(true);
        const expert = textOf(render(<HeapView place={{ kind: 'out-of-memory' }} />));
        expect(expert).toContain("Didn't have enough memory to commitnonenot recorded");
        expect(expert).toContain('analyzeoom');
        // Which of the values SOS prints, so that the others are not looked for in its output.
        expect(expert).toContain("but not the bytes asked for or the collection's number");

        const [record] = goldenOutOfMemory.records;
        const recorded = await explorer([ask.outOfMemory()], {
            ...GOLDEN,
            outOfMemory: {
                ...goldenOutOfMemory,
                records: [
                    { ...record, failure: 'commit-segment-begin', largeObjectHeap: false, failureBytes: 65_536, availableCommitMegabytes: 12 },
                    { ...record, heap: 1, reason: 'budget', largeObjectHeap: null },
                ],
            },
        });
        const both = textOf(recorded.render(<HeapView place={{ kind: 'out-of-memory' }} />));
        expect(both).toContain('016,777,240small object heap');
        expect(both).toContain("SOH Didn't have enough memory to commit beginning of the segment 65,536\u00a0bytes12 MB");
        expect(both).toContain('1not recordednot recorded');

        const none = await explorer([ask.outOfMemory()], { ...GOLDEN, outOfMemory: { ...goldenOutOfMemory, records: [] } });
        expect(none.text(<HeapView place={{ kind: 'out-of-memory' }} />)).toContain('No allocation failed for lack of memory: the GC heap recorded none.');
    });

    it('lists the runtime’s own structures among the heap’s lists only in Expert view', async () => {
        const { text } = await explorer([ask.strings('live', 0)]);
        expect(text(<HeapView place={{ kind: 'strings', skip: 0 }} />)).not.toContain('Sync blocks');
        setExpert(true);
        expect(text(<HeapView place={{ kind: 'strings', skip: 0 }} />)).toContain('Duplicate stringsSync blocksHeap checkOut of memory');
    });

    it("lists a type's objects a page at a time", async () => {
        const { render } = await explorer([ask.objects('Shop.CacheEntry', 0)]);
        const markup = render(<HeapView place={{ kind: 'objects', type: 'Shop.CacheEntry', skip: 0 }} />);
        expect(textOf(markup)).toContain('96 live objects, 4.5\u00a0KiB in all, each counted by its own size.');
        expect(textOf(markup)).toContain('0x7f3a1c02d6e848\u00a0bytesgeneration 2');
        expect(textOf(markup)).toContain('Objects 1 to 3 of 96');
    });

    it('gives SOS commands that run and count what the view counts, in the expert view', async () => {
        const { render } = await explorer([ask.types(100, ''), ask.objects('Shop.CacheEntry', 0)]);
        expect(textOf(render(<HeapView place={{ kind: 'types' }} />))).not.toContain('dumpheap');
        setExpert(true);
        const types = textOf(render(<HeapView place={{ kind: 'types' }} />));
        expect(types).toContain('dumpheap -stat -live');
        expect(types).toContain("SOS's -live and -dead do not follow thread-static fields");
        // By method table: a name with spaces, as a generic one has, would split into several arguments.
        const objects = textOf(render(<HeapView place={{ kind: 'objects', type: 'Shop.CacheEntry', skip: 0 }} />));
        expect(objects).toContain('dumpheap -mt 0x7f3a1d4c8a10 -live');
        expect(objects).not.toContain('dumpheap -type');
    });

    it("shows an object's fields, each reference a link, and waits to be asked before it searches for roots", async () => {
        const { render } = await explorer([ask.object('0x7f3a29c0b088')]);
        const markup = render(<HeapView place={{ kind: 'object', address: '0x7f3a29c0b088', elementOffset: 0 }} />);
        const text = textOf(markup);
        expect(text).toContain('PriceWidget at 0x7f3a29c0b088');
        expect(text).toContain('_buffer');
        expect(text).toContain('0x7f3a29c0b0b0 byte[]');
        // A decimal reads as one value; its fields, as the runtime keeps them, are for Expert.
        expect(text).toContain('LastPricedecimal0');
        expect(text).not.toContain('LastPrice._flags');
        expect(text).toContain('Find what keeps it alive');
        expect(text).not.toContain('One root reaches it');
        // The raw bytes start at the header word in front of the object, which its size counts, and mark the object's.
        const object = goldenObject as ObjectReport;
        expect(rawBytesPlace(object, '0x7f3a29c0b088')).toEqual(
            memoryPlace('0x7f3a29c0b080', 'bytes', { object: '0x7f3a29c0b088', start: '0x7f3a29c0b080', length: 40 }),
        );
        expect(rawBytesPlace({ ...object, header: null }, '0x7f3a29c0b088')).toEqual(memoryPlace('0x7f3a29c0b088'));
        expect(markup).toContain('title="System.Byte[]"');
        // Its bytes are for the expert, who reads them in a debugger's units.
        expect(text).not.toContain('Raw bytes');
        // The expert view names each type in full, as SOS does.
        setExpert(true);
        const expertMarkup = render(<HeapView place={{ kind: 'object', address: '0x7f3a29c0b088', elementOffset: 0 }} />);
        expect(expertMarkup).toMatch(/role="link"[^>]*>Raw bytes</);
        const expert = textOf(expertMarkup);
        expect(expert).toContain('0x7f3a29c0b0b0 System.Byte[]');
        expect(expert).toContain('LastPrice._flags0x10System.Int32');
        // An expert finds the header by its name, and a method table says that it opens in the Modules tab.
        expect(expert).toContain('Object header: lock and hash code');
        expect(text).not.toContain('Object header');
        expect(expertMarkup).toMatch(
            /aria-label="Method table 0x7f3a3a206e18, in the Modules tab"[^>]*><span title="Opens the method table in the Modules tab/,
        );
    });

    it('sets struct elements in one table, a column for each field, and in the expert view lists each struct as it is stored', async () => {
        // A struct element's address is where it is held in the array, as dumparray prints it.
        const element = (index: number, address: string) => ({
            index,
            kind: 'struct',
            value: null,
            enumMember: null,
            address: `0x7fa0d60200${(0x90 + index * 8).toString(16)}`,
            objectType: null,
            fields: [
                {
                    name: 'Value',
                    declaringType: null,
                    type: null,
                    offset: 0,
                    token: '0x04000001',
                    kind: 'reference',
                    value: null,
                    enumMember: null,
                    address,
                    objectType: 'System.EventHandler<System.Decimal>',
                    typeMethodTable: null,
                },
            ],
        });
        const decimal = (index: number, lo: string) => ({
            index,
            kind: 'struct',
            value: null,
            enumMember: null,
            address: null,
            objectType: null,
            fields: [
                {
                    name: '_flags',
                    declaringType: null,
                    type: 'System.Int32',
                    offset: 0,
                    token: null,
                    kind: 'value',
                    value: '131072',
                    enumMember: null,
                    address: null,
                    objectType: null,
                    typeMethodTable: null,
                },
                {
                    name: '_hi32',
                    declaringType: null,
                    type: 'System.UInt32',
                    offset: 4,
                    token: null,
                    kind: 'value',
                    value: '0',
                    enumMember: null,
                    address: null,
                    objectType: null,
                    typeMethodTable: null,
                },
                {
                    name: '_lo64',
                    declaringType: null,
                    type: 'System.UInt64',
                    offset: 8,
                    token: null,
                    kind: 'value',
                    value: lo,
                    enumMember: null,
                    address: null,
                    objectType: null,
                    typeMethodTable: null,
                },
            ],
        });
        const array = (elementType: string, items: unknown[]) => ({
            ...goldenObject,
            target: { address: '0x7fa0d6020080', type: `${elementType}[]`, size: 1024, generation: 'large' },
            fields: null,
            elements: { total: items.length, skip: 0, elementType, elementMethodTable: '0x7fa0d7bbbef0', truncated: false, items },
        });
        const place = { kind: 'object', address: '0x7fa0d6020080', elementOffset: 0 } as const;
        const wrappers = await explorer([ask.object('0x7fa0d6020080')], {
            ...GOLDEN,
            object: array('System.Delegate+Wrapper', [element(0, '0x7fa0d5c0c0c8'), element(1, '0x7fa0d5c0d158')]),
        });
        const plain = wrappers.render(<HeapView place={place} />);
        expect(textOf(plain)).toContain('IndexValue00x7fa0d5c0c0c8 EventHandler<decimal>10x7fa0d5c0d158 EventHandler<decimal>');
        expect(textOf(plain)).not.toContain('a struct, its fields follow');
        expect(plain.match(/<table/g)).toHaveLength(1);
        setExpert(true);
        const expert = wrappers.text(<HeapView place={place} />);
        expect(expert).toContain(
            '0a struct, its fields follow at 0x7fa0d6020090FieldOffsetDeclared typeMTTokenValueValue0x0generic reference0x040000010x7fa0d5c0c0c8',
        );
        expect(expert).toContain('1a struct, its fields follow at 0x7fa0d6020098Field');
        // The element method table once, and the dumpvc of an element, which takes it with the element's address.
        expect(expert).toContain('Its element method table, as dumparray prints it: 0x7fa0d7bbbef0.');
        expect(expert).toContain('dumpvc 0x7fa0d7bbbef0 0x7fa0d6020090dumpvc reads any other element the same way, with the address beside it.');
        expect(textOf(plain)).not.toContain('0x7fa0d6020090');
        expect(textOf(plain)).not.toContain('element method table');
        setExpert(false);

        const decimals = await explorer([ask.object('0x7fa0d6020080')], {
            ...GOLDEN,
            object: array('System.Decimal', [decimal(0, '150'), decimal(1, '2500')]),
        });
        expect(decimals.text(<HeapView place={place} />)).toContain('IndexValue01.50125.00');
        setExpert(true);
        expect(decimals.text(<HeapView place={place} />)).toContain('01.50 System.DecimalFieldOffsetDeclared typeMTTokenValue_flags0x0System.Int32131072');
    });

    it("draws the object's bytes when asked, from its header word, each part named and the header word bit by bit", async () => {
        const { render } = await explorer([ask.object('0x7f3a29c0b088')]);
        const place = { kind: 'object', address: '0x7f3a29c0b088', elementOffset: 0 } as const;
        // Details stay what the view shows first; the layout is a mode of its own.
        expect(render(<HeapView place={place} />)).not.toContain('class="layout"');
        const markup = render(<HeapView place={{ ...place, layout: true }} />);
        const text = textOf(markup);
        // The heading says what the view shows, and in the plain view a line says what it is for.
        expect(markup).toContain('<h3 id="layout">40 bytes, from the header slot</h3>');
        expect(text).toContain('How the object lies in memory, byte by byte: what the runtime keeps with it, and where each of its parts is. Details gives');
        expect(text).toContain(
            'On 64-bit, they start with the header, 8 bytes in front of the object’s address: a reference to the object points at its method table pointer, not at its first byte.',
        );
        expect(text).toContain('The runtime’s own bytesValuesReferencesUnderlined: the fields of a struct the object holds, stored in the object itself');
        expect(markup).toContain('role="listbox" aria-label="Parts of the object, in address order"');
        // Its 7 parts, and the header word's 32 bits, none chosen yet.
        expect(markup.match(/role="option"/g)).toHaveLength(7 + 32);
        expect(markup.match(/aria-selected="true"/g)).toHaveLength(1);
        expect(markup).toContain('aria-label="Header word: bytes −4 to −1, 4 bytes"');
        expect(markup).toContain('aria-label="LastPrice._lo64: bytes +24 to +31, 8 bytes"');
        // The header word is the part described first: its bytes as memory holds them, then turned into the number,
        // 0x08000003, sync block 3, which holds the object's lock.
        expect(text).toContain('In memory, lowest address first−403−300−200−108As a number, highest byte first−108−200−300−403= 0x08000003');
        expect(text).toContain(
            'x64, Arm64 and x86 store a number lowest byte first, little-endian: the byte at −4 is the number’s lowest, the byte at −1 its highest. To read the number, take the bytes from the last to the first.',
        );
        expect(markup).toContain('aria-label="The bytes of Header word, in memory and as a number"');
        // The bits under their bytes, the highest byte first, each a choice of the keyboard's list.
        expect(markup).toContain('role="listbox" aria-label="Bits of the header word, highest first"');
        expect(markup).toContain('role="group" aria-label="Bits 31 to 24"');
        expect(markup).toContain('aria-label="Bit 27: 1, Holds a hash code or a sync block index"');
        expect(markup).toContain('aria-label="Bit 0: 1, Sync block index"');
        expect(markup.match(/class="bit-cell one/g)).toHaveLength(3);
        expect(markup.match(/tabindex="0" data-bit/g)).toHaveLength(1);
        expect(text).toContain('Holds a hash code or a sync block index: yes.');
        expect(text).toContain('It is a hash code: no.');
        expect(text).toContain('Sync block index: 3, the object’s entry in the sync block table, below.');
        expect(text).toContain('Bits from the highest, laid out as in .NET 7.0.11, 8.0 and later');
        // A run of more than 8 bits is given in hexadecimal: the strip above shows its bits.
        expect(text).toContain('25–00x3Sync block index: 3,');
        expect(markup).toContain('aria-label="binary 0"');
        // The sync block that the index leads to, field by field.
        // What the word holds, in a sentence; what the entry holds that the header word could not; why objects get one, on request.
        expect(text).toContain('This one holds the index of the object’s sync block, 3, which keeps its lock, its hash code and any interop data.');
        expect(text).toContain('Sync block 3The header word holds only this index and its flag bits.');
        expect(text).toContain('Here it holds threads waiting to take its lock.When the runtime gives an object a sync block');
        expect(text).toContain('Lockheld by thread 7Waiting to take it2 threads');
        expect(text).not.toContain('Entry 3 in the sync block table');
        expect(text).not.toContain('BIT_SBLK');
        setExpert(true);
        const expert = textOf(render(<HeapView place={{ ...place, layout: true }} />));
        expect(expert).toContain('bytes −0x4 to −0x1 from the object’s address, 4 bytes, at 0x7f3a29c0b084: 03 00 00 08');
        // The names, masks and shifts of syncblk.h, in a column of their own.
        expect(expert).toContain('In syncblk.h');
        expect(expert).toContain('Holds a hash code or a sync block index: yes.BIT_SBLK_IS_HASH_OR_SYNCBLKINDEX0x08000000');
        expect(expert).toContain('Sync block index: 3, the object’s entry in the sync block table, below.MASK_SYNCBLOCKINDEX0x03FFFFFF');
        expect(expert).toContain('UnusedBIT_SBLK_UNUSED0x80000000');
        expect(expert).toContain('As a number, highest byte first−0x108−0x200−0x300−0x403= 0x08000003');
        expect(expert).toContain('Entry 3 in the sync block table');
        expect(expert).not.toContain('How the object lies in memory');
    });

    it("explains an array's dimensions and each element, and a string's code units, in the layout", async () => {
        const value = (index: number, text: string) => ({
            index,
            kind: 'value',
            value: text,
            enumMember: null,
            address: null,
            objectType: null,
            fields: null,
            structNote: null,
        });
        const headerless = { ...goldenObject.header, value: '0x00000000', content: 'none', syncBlockIndex: null, monitor: null, syncBlock: null };
        // An int[2, 3] whose indexes start at 5 and 10, as a .NET 11 dump holds it.
        const grid = {
            ...goldenObject,
            target: { address: '0x7f3ebdc0a070', type: 'System.Int32[,]', size: 64, generation: 'gen0' },
            header: headerless,
            fields: null,
            structs: null,
            text: null,
            elements: {
                total: 6,
                skip: 0,
                elementType: 'System.Int32',
                elementMethodTable: '0x7f4b52697b88',
                truncated: false,
                items: ['0', '1', '2', '10', '11', '12'].map((v, i) => value(i, v)),
            },
            layout: {
                pointerSize: 8,
                boxed: false,
                headerWord: 'wide',
                parts: [
                    { offset: -8, size: 4, kind: 'header-padding', field: null, count: null },
                    { offset: -4, size: 4, kind: 'header-word', field: null, count: null },
                    { offset: 0, size: 8, kind: 'method-table', field: null, count: null },
                    { offset: 8, size: 4, kind: 'array-length', field: null, count: null },
                    { offset: 12, size: 4, kind: 'padding', field: null, count: null },
                    { offset: 16, size: 16, kind: 'array-bounds', field: null, count: 2 },
                    { offset: 32, size: 24, kind: 'elements', field: null, count: 6 },
                ],
                bytes:
                    '0000000000000000' +
                    '606eec524b7f0000' +
                    '0600000000000000' +
                    '0200000003000000' +
                    '050000000a000000' +
                    '0000000001000000' +
                    '020000000a000000' +
                    '0b0000000c000000',
                element: null,
                alignedSize: 64,
            },
        };
        const place = { kind: 'object', address: '0x7f3ebdc0a070', elementOffset: 0, layout: true } as const;
        const arrays = await explorer([ask.object('0x7f3ebdc0a070')], { ...GOLDEN, object: grid });
        // The bounds: a length and a lower bound for each dimension, and where an element's indexes put it.
        const bounds = arrays.text(<HeapView place={{ ...place, at: 16 }} />);
        expect(bounds).toContain('The length of each of its 2 dimensions, then the lower bound of each, the first index of that dimension: 4 bytes each.');
        expect(bounds).toContain('DimensionLengthLower boundIndexes0255 to 6131010 to 12');
        expect(bounds).toContain(
            'Its elements are stored row by row, the last index changing fastest: element [a][b] is number (a − 5) × 3 + (b − 10) in storage, from 0, and starts at +32 + 4 × that number.',
        );
        // The length counts the elements of all dimensions.
        expect(arrays.text(<HeapView place={{ ...place, at: 8 }} />)).toContain(
            'The number of elements: 6, of all 2 dimensions together, 2 × 3. It takes 4 bytes, and the 4 after it are unused',
        );
        // A byte of an element chooses that element: its indexes, its bytes, its value.
        const markup = arrays.render(<HeapView place={{ ...place, at: 37 }} />);
        const element = textOf(markup);
        expect(element).toContain('Element [5][11] (number 1 in storage)');
        expect(element).toContain('bytes +36 to +39 from the object’s address: +32 + 4 × 1: 01 00 00 00');
        expect(element).toContain('Its value: 1');
        expect(element).toContain('As a number, highest byte first+3900+3800+3700+3601= 0x00000001 = 1');
        // Its four bytes are marked in the map, and the row's note names elements by their indexes.
        expect(markup.match(/class="layout-byte[^"]*marked/g)).toHaveLength(4);
        expect(element).toContain('[5][10]–[5][11]');
        expect(element).not.toContain('GetBoundsPtr');
        setExpert(true);
        expect(arrays.text(<HeapView place={{ ...place, at: 16 }} />)).toContain('Stored at0255 to 6+0x10, +0x18131010 to 12+0x14, +0x1c');
        setExpert(false);

        // "a😀b" as the memory-shapes dump on .NET 10 holds it: four code units for three characters, the emoji a surrogate pair.
        const smile = {
            ...goldenObject,
            target: { address: '0x7f4b49a14a40', type: 'System.String', size: 30, generation: 'frozen' },
            header: headerless,
            fields: null,
            structs: null,
            elements: null,
            text: { length: 4, value: 'a\u{1F600}b', truncated: false },
            layout: {
                pointerSize: 8,
                boxed: false,
                headerWord: 'wide',
                parts: [
                    { offset: -8, size: 4, kind: 'header-padding', field: null, count: null },
                    { offset: -4, size: 4, kind: 'header-word', field: null, count: null },
                    { offset: 0, size: 8, kind: 'method-table', field: null, count: null },
                    { offset: 8, size: 4, kind: 'string-length', field: null, count: null },
                    { offset: 12, size: 8, kind: 'characters', field: null, count: 4 },
                    { offset: 20, size: 2, kind: 'terminator', field: null, count: null },
                ],
                bytes: '0000000000000000' + '60f46c524b7f0000' + '04000000' + '61003dd800de6200' + '0000',
                element: null,
                alignedSize: 32,
            },
        };
        const strings = await explorer([ask.object('0x7f4b49a14a40')], { ...GOLDEN, object: smile });
        const stringPlace = { kind: 'object', address: '0x7f4b49a14a40', elementOffset: 0, layout: true } as const;
        expect(strings.text(<HeapView place={{ ...stringPlace, at: 8 }} />)).toContain(
            'A character from U+10000 up, such as most emoji, takes two code units, a surrogate pair: these 4 code units are 3 Unicode characters.',
        );
        const high = strings.text(<HeapView place={{ ...stringPlace, at: 14 }} />);
        expect(high).toContain('Character [1] U+D83D');
        expect(high).toContain(
            'The first half of a surrogate pair, a high surrogate (D800 to DBFF). With the code unit after it, they are one character, U+1F600 “😀”: 0x10000 + (0xD83D − 0xD800) × 0x400 + (0xDE00 − 0xDC00).',
        );
        expect(strings.text(<HeapView place={{ ...stringPlace, at: 12 }} />)).toContain('Character [0] U+0061 “a”');

        // After the terminator: up to the smallest object, as the empty string has on .NET Core 3.0 and later; and on 64-bit
        // .NET Framework the 4 bytes every string ends with.
        const stringOf = (address: string, size: number, length: number, end: typeof smile.layout.parts) => ({
            ...smile,
            target: { ...smile.target, address, size },
            text: { length, value: 'ab'.slice(0, length), truncated: false },
            layout: {
                ...smile.layout,
                parts: [
                    ...smile.layout.parts.slice(0, 4),
                    ...(length > 0 ? [{ offset: 12, size: 2 * length, kind: 'characters' as const, field: null, count: length }] : []),
                    ...end,
                ],
                bytes: '00'.repeat(size),
                alignedSize: size + ((8 - (size % 8)) % 8),
            },
        });
        const empty = stringOf('0x7f4b49a14b00', 24, 0, [
            { offset: 12, size: 2, kind: 'terminator', field: null, count: null },
            { offset: 14, size: 2, kind: 'padding', field: null, count: null },
        ]);
        const emptyView = await explorer([ask.object('0x7f4b49a14b00')], { ...GOLDEN, object: empty });
        expect(emptyView.text(<HeapView place={{ ...stringPlace, address: '0x7f4b49a14b00', at: 14 }} />)).toContain(
            'Unused: the smallest object the heap holds is 24 bytes, header slot included, so these bytes fill the string up to it.',
        );
        const framework = stringOf('0x7f4b49a14c00', 30, 2, [
            { offset: 16, size: 2, kind: 'terminator', field: null, count: null },
            { offset: 18, size: 4, kind: 'padding', field: null, count: null },
        ]);
        const frameworkView = await explorer([ask.object('0x7f4b49a14c00')], { ...GOLDEN, object: framework });
        expect(frameworkView.text(<HeapView place={{ ...stringPlace, address: '0x7f4b49a14c00', at: 18 }} />)).toContain(
            'Unused: .NET Framework and .NET Core up to 2.2 count a string',
        );
    });

    it("places the fields of a struct array's chosen element, from the array's address", async () => {
        const field = (name: string, offset: number, value: string) => ({
            name,
            storedName: null,
            declaringType: null,
            type: 'System.Int32',
            typeMethodTable: '0x7fad740374e8',
            offset,
            token: null,
            kind: 'value',
            structNote: null,
            value,
            enumMember: null,
            address: null,
            objectType: null,
        });
        const point = (index: number, x: string, y: string) => ({
            index,
            kind: 'struct',
            value: null,
            enumMember: null,
            address: `0x${(0x7fa0d9c19600 + index * 8).toString(16)}`,
            objectType: null,
            fields: [field('X', 0, x), field('Y', 4, y)],
            structNote: null,
        });
        // A Point[] {(1, 2), (3, 4)} of a .NET 10 dump: two 8-byte elements, each only X and Y.
        const points = {
            ...goldenObject,
            target: { address: '0x7fa0d9c195f0', type: 'Shapes.Point[]', size: 40, generation: 'gen0' },
            header: { ...goldenObject.header, value: '0x00000000', content: 'none', syncBlockIndex: null, monitor: null, syncBlock: null },
            fields: null,
            structs: null,
            text: null,
            elements: {
                total: 2,
                skip: 0,
                elementType: 'Shapes.Point',
                elementMethodTable: '0x7fad7477dbf0',
                truncated: false,
                items: [point(0, '1', '2'), point(1, '3', '4')],
            },
            layout: {
                pointerSize: 8,
                boxed: false,
                headerWord: 'wide',
                parts: [
                    { offset: -8, size: 4, kind: 'header-padding', field: null, count: null },
                    { offset: -4, size: 4, kind: 'header-word', field: null, count: null },
                    { offset: 0, size: 8, kind: 'method-table', field: null, count: null },
                    { offset: 8, size: 4, kind: 'array-length', field: null, count: null },
                    { offset: 12, size: 4, kind: 'padding', field: null, count: null },
                    { offset: 16, size: 16, kind: 'elements', field: null, count: 2 },
                ],
                bytes: '0000000000000000a0dc7774ad7f0000020000000000000001000000020000000300000004000000',
                element: {
                    type: 'Shapes.Point',
                    methodTable: '0x7fad7477dbf0',
                    size: 8,
                    sizeFrom: 'array-element',
                    parts: [
                        { offset: 0, size: 4, kind: 'field', field: 'X', count: null },
                        { offset: 4, size: 4, kind: 'field', field: 'Y', count: null },
                    ],
                    fields: ['X', 'Y'].map((name) => ({
                        name,
                        storedName: null,
                        type: 'System.Int32',
                        typeMethodTable: '0x7fad740374e8',
                        kind: 'value',
                        structNote: null,
                    })),
                },
                alignedSize: 40,
            },
        };
        const { text } = await explorer([ask.object('0x7fa0d9c195f0')], { ...GOLDEN, object: points });
        const place = { kind: 'object', address: '0x7fa0d9c195f0', elementOffset: 0, layout: true } as const;
        // The second element, chosen by a byte of its Y: its fields at +24 and +28 from the array's address.
        const second = text(<HeapView place={{ ...place, at: 29 }} />);
        expect(second).toContain(
            '2 elements of 8 bytes, one after another with nothing between them. Press an element in the map, or step through them below.',
        );
        expect(second).toContain('Element [1]');
        expect(second).toContain('Each element is a Point of 8 bytes: only its fields, no header word and no method table pointer');
        expect(second).toContain('In element [1], from the array’s address');
        expect(second).toMatch(/X\s*int\s*4\s*\+0\s*\+24/);
        expect(second).toMatch(/Y\s*int\s*4\s*\+4\s*\+28/);
        expect(second).not.toContain('Each holds a struct');
        setExpert(true);
        expect(text(<HeapView place={{ ...place, at: 29 }} />)).toContain('dumpvc 0x7fad7477dbf0 0x7fa0d9c19608');
        setExpert(false);
    });

    it('names a thin lock in a sentence and, in Expert, the SOS commands that read it and what dumpobj misreads', async () => {
        const place = { kind: 'object', address: '0x7f3a29c0b088', elementOffset: 0, layout: true } as const;
        const thin = structuredClone(goldenObject) as unknown as ObjectReport;
        if (thin.header === null || thin.layout === null) {
            throw new Error('The golden object report changed: it has no header or layout.');
        }
        Object.assign(thin.header, {
            value: '0x00020004',
            content: 'thin-lock',
            syncBlock: null,
            syncBlockIndex: null,
            hashCode: null,
            hashCodeKnown: true,
            monitor: { ownerThreadId: 4, owner: null, acquisitions: 3, lock: null },
        });
        thin.layout.bytes = `0000000004000200${thin.layout.bytes?.slice(16) ?? ''}`;
        const { text } = await explorer([ask.object('0x7f3a29c0b088')], { ...GOLDEN, object: thin });
        const plain = text(<HeapView place={place} />);
        expect(plain).toContain(
            'This one holds a thin lock: managed thread 4 holds the object’s lock, entered 3 times, with no sync block, so SOS syncblk does not list it.',
        );
        expect(plain).toContain('Lock recursion level, the entries beyond the first: 2, so the thread entered it 3 times.');
        expect(plain).not.toContain('dumpobj');
        setExpert(true);
        const expert = text(<HeapView place={place} />);
        expect(expert).toContain('SOS dumpobj reads bits 15–10 here, as runtimes before .NET 7.0.11 lay them out, so its Recursive is wrong for this dump.');
        expect(expert).toContain('dumpobj 0x7f3a29c0b088');
        expect(expert).toContain('dumpheap -thinlock');
        // Bits that hold no number get no shift, and unused ones no name.
        expect(expert).toContain('Unusedno name0x07C00000');
        expect(expert).toContain('SBLK_MASK_LOCK_RECLEVEL0x003F0000, >> 16');
        setExpert(false);
    });

    it("reads a field's bytes as a number, a string's note of its characters on .NET Framework, and a header that names another object's sync block", async () => {
        const details = { kind: 'object', address: '0x7f3a29c0b088', elementOffset: 0 } as const;
        const place = { ...details, layout: true } as const;
        // A count in a field reads in decimal too, from its bytes turned around.
        const { text } = await explorer([ask.object('0x7f3a29c0b088')]);
        expect(text(<HeapView place={{ ...place, at: 16 }} />)).toContain('As a number, highest byte first+1900+1800+1700+1600= 0x00000000 = 0');
        expect(text(<HeapView place={{ ...place, at: 0 }} />)).toContain('= 0x00007f3a3a206e18');
        // Int32 reads signed, a Double as the bits of its value; the unused half of the header slot is always zero.
        const values = structuredClone(goldenObject) as unknown as ObjectReport;
        const bytes = values.layout?.bytes;
        const lo64 = values.fields?.find((f) => f.name === 'LastPrice._lo64');
        if (values.layout == null || bytes == null || lo64 === undefined) {
            throw new Error('The golden object report changed: it has no layout bytes or LastPrice._lo64.');
        }
        values.layout.bytes = `0000000103000008${bytes.slice(16, 48)}ffffffff00000000000000000000f83f`;
        lo64.type = 'System.Double';
        const read = await explorer([ask.object('0x7f3a29c0b088')], { ...GOLDEN, object: values });
        expect(read.text(<HeapView place={{ ...place, at: 16 }} />)).toContain('= 0xffffffff = -1');
        expect(read.text(<HeapView place={{ ...place, at: 24 }} />)).toContain(
            'Its bits, highest byte first+313f+30f8+2900+2800+2700+2600+2500+2400= 0x3ff8000000000000, the bits of 1.5',
        );
        expect(read.text(<HeapView place={{ ...place, at: -8 }} />)).toContain('They are not all zero, so something overwrote them.');

        // .NET Framework noted in bits 31 and 30 that the string sorts fast: no finalizer flag, a note of its characters.
        const framework = structuredClone(goldenObject) as unknown as ObjectReport;
        if (framework.header === null || framework.layout === null) {
            throw new Error('The golden object report changed: it has no header or layout.');
        }
        Object.assign(framework.header, {
            value: '0x80000000',
            content: 'empty',
            monitor: null,
            syncBlock: null,
            syncBlockIndex: null,
            stringChars: 'fast-ops',
        });
        Object.assign(framework.layout, { headerWord: 'narrow-with-app-domain', bytes: `0000000000000080${framework.layout.bytes?.slice(16) ?? ''}` });
        const strings = await explorer([ask.object('0x7f3a29c0b088')], { ...GOLDEN, object: framework });
        const shown = strings.text(<HeapView place={place} />);
        expect(shown).toContain('Bits from the highest, laid out for a string as in .NET Framework and .NET Core up to 2.2');
        expect(shown).toContain(
            'What the runtime found in the string’s characters: only characters below 0x80, none that sorts specially, so a culture-aware comparison may compare it ordinally.',
        );
        expect(shown).not.toContain('Finalizer suppressed');
        setExpert(true);
        expect(strings.text(<HeapView place={place} />)).toContain('BIT_SBLK_STRING_HIGH_CHAR_MASK0xC0000000, >> 30');
        expect(strings.text(<HeapView place={place} />)).toContain('App domain index: 0.SBLK_MASK_APPDOMAININDEX0x07FF0000, >> 16');
        expect(strings.text(<HeapView place={place} />)).toContain('STRING_STATE_FAST_OPS');
        setExpert(false);

        // A header whose index leads to another object's entry is damaged; a thread in Monitor.Wait is named apart.
        const damaged = structuredClone(goldenObject) as unknown as ObjectReport;
        const entry = damaged.header?.syncBlock;
        if (entry == null) {
            throw new Error('The golden object report changed: its header names no sync block.');
        }
        Object.assign(entry, { target: { address: '0x7f3a29c0beef', type: 'Shop.Pricing.Quote' } });
        const wrong = await explorer([ask.object('0x7f3a29c0b088')], { ...GOLDEN, object: damaged });
        expect(wrong.text(<HeapView place={details} />)).toContain(
            'Its header word is damaged: it names sync block 3, which belongs to another object, 0x7f3a29c0beef.',
        );
        expect(wrong.text(<HeapView place={place} />)).toContain(
            'Entry 3 of the sync block table belongs to another object, 0x7f3a29c0beef Quote. This header word is damaged: something overwrote it.',
        );
        const waited = structuredClone(goldenObject) as unknown as ObjectReport;
        Object.assign(waited.header?.syncBlock ?? {}, {
            held: false,
            recursion: 0,
            owner: null,
            waiting: 0,
            pulsable: 1,
            pulsableThreads: [{ threadObject: '0x5581e2b9c7b0', thread: { managedThreadId: 9, osThreadId: 1289 } }],
        });
        Object.assign(waited.header ?? {}, { monitor: null });
        const sleeper = await explorer([ask.object('0x7f3a29c0b088')], { ...GOLDEN, object: waited });
        expect(sleeper.text(<HeapView place={details} />)).toContain(
            'In Monitor.Wait on it, waiting for a Pulse: thread 9. Monitor.Wait lets go of the lock while it waits.',
        );
        expect(sleeper.text(<HeapView place={place} />)).toContain(
            'Locknot heldWaiting to take itnoneIn Monitor.Wait, waiting for a Pulsethread 9. Monitor.Wait lets go of the lock while it waits, and takes it again once pulsed.',
        );
    });

    it('names a field in the expert layout as metadata stores it, and a reference field by its type once', async () => {
        const stored = (name: string) => (name.startsWith('LastPrice.') ? `<LastPrice>k__BackingField.${name.slice('LastPrice.'.length)}` : null);
        const object = {
            ...goldenObject,
            fields: goldenObject.fields.map((f) => ({ ...f, storedName: stored(f.name), type: f.name === '_buffer' ? 'System.Byte[]' : f.type })),
        };
        const { render } = await explorer([ask.object('0x7f3a29c0b088')], { ...GOLDEN, object });
        const place = { kind: 'object', address: '0x7f3a29c0b088', elementOffset: 0, layout: true } as const;
        // Plain names a field as C# does.
        expect(render(<HeapView place={{ ...place, at: 24 }} />)).toContain('aria-label="LastPrice._lo64: bytes +24 to +31, 8 bytes"');
        setExpert(true);
        const markup = render(<HeapView place={{ ...place, at: 24 }} />);
        expect(markup).toContain('aria-label="&lt;LastPrice&gt;k__BackingField._lo64: bytes +0x18 to +0x1f, 8 bytes"');
        expect(textOf(markup)).toContain('<LastPrice>k__BackingField._lo64 (shown as LastPrice._lo64)bytes +0x18 to +0x1f');
        // The bytes of a part stay on one line, 8 to a group.
        expect(markup).toContain('<span class="nowrap">00 00 00 00 00 00 00 00</span>');
        // The chosen part is marked as chosen, not with the focus ring.
        expect(markup).toMatch(/class="layout-name fill-value chosen"[^>]*>&lt;LastPrice&gt;k__BackingField\._lo64</);
        const buffer = textOf(render(<HeapView place={{ ...place, at: 8 }} />));
        expect(buffer).toMatch(/A reference points inside this object: \+0x8 from its address, at 0x7f3a29c0b090, in its field _buffer\./);
        expect(buffer).toContain(
            'bytes +0x8 to +0xf from the object’s address, 8 bytes, at 0x7f3a29c0b090: b0 b0 c0 29 3a 7f 00 000x7f3a29c0b0b0 System.Byte[]',
        );
    });

    it('marks the byte a reference into the object points to, and describes its part first', async () => {
        const { render } = await explorer([ask.object('0x7f3a29c0b088')]);
        const place = { kind: 'object', address: '0x7f3a29c0b088', elementOffset: 0, layout: true } as const;
        expect(render(<HeapView place={place} />)).not.toContain('pointed');
        const markup = render(<HeapView place={{ ...place, at: 24 }} />);
        const text = textOf(markup);
        expect(text).toContain(
            'A reference points inside this object: +24 from its address, at 0x7f3a29c0b0a0, in its field LastPrice._lo64. A ref local or return, an in, out or ref argument, or a Span<T> holds an address like this, an interior pointer',
        );
        expect(text).toContain('Outlined: the byte the reference points to');
        expect(markup.match(/class="layout-byte[^"]* pointed"/g)).toHaveLength(1);
        expect(markup).toMatch(
            /aria-selected="true"[^>]*aria-label="LastPrice\._lo64: bytes \+24 to \+31, 8 bytes"|aria-label="LastPrice\._lo64: bytes \+24 to \+31, 8 bytes"[^>]*aria-selected="true"/,
        );
        // Into the header word, and past the object's bytes.
        expect(textOf(render(<HeapView place={{ ...place, at: -3 }} />))).toContain(
            'inside this object: −3 from its address, at 0x7f3a29c0b085, in its header word.',
        );
        const past = textOf(render(<HeapView place={{ ...place, at: 4096 }} />));
        expect(past).toContain('A reference points +4096 from this object’s address, at 0x7f3a29c0c088, past its last part. A ref local');
        expect(past).not.toContain('Outlined');
    });

    it('says what the graph does not show before the roots are searched', async () => {
        const { render } = await explorer([ask.object('0x7f3a29c0b088')]);
        const text = textOf(render(<HeapView place={{ kind: 'object', address: '0x7f3a29c0b088', elementOffset: 0, graph: true }} />));
        expect(text).toContain('The graph below shows what this object references, not what keeps it alive. To see the whole chain at once');
    });

    it('draws the object and what it references as a graph, with the chains from its roots once searched', async () => {
        const { render } = await explorer([ask.object('0x7f3a29c0b088'), ask.roots('0x7f3a29c0b088')]);
        const markup = render(<HeapView place={{ kind: 'object', address: '0x7f3a29c0b088', elementOffset: 0, graph: true }} />);
        expect(markup).toContain('data-graph="references"');
        expect(markup).toContain('data-from="object 0x7f3a29c0b088" data-to="object 0x7f3a29c0b0b0" data-label="._buffer"');
        expect(markup).toContain('data-from="root static-field Shop.Pricing.PriceFeed.PriceChanged"');
        expect(markup).toContain('data-label="._target"');
        expect(textOf(markup)).toContain('Show what references it');
        expect(markup).not.toContain('Find what keeps it alive');
        expect(markup).not.toContain('LastPrice._flags');
        const text = textOf(markup);
        expect(text).toContain('EventHandler<decimal> (the delegate the event calls, which calls each subscriber in turn)');
        expect(text).toContain("EventHandler<decimal> (one subscriber's own delegate, an entry of that list)");
        expect(text).toContain('._target is the object the delegate calls its method on, or binds a static method to as its first argument.');
        expect(text).not.toContain('dumpobj');
        // Two boxes of one delegate type say which is the event and which one subscriber, in place of their addresses.
        expect(markup.match(/<span class="small clip role">the event<\/span>/g)).toHaveLength(1);
        expect(markup.match(/<span class="small clip role">one subscriber<\/span>/g)).toHaveLength(1);
        setExpert(true);
        const expertMarkup = render(<HeapView place={{ kind: 'object', address: '0x7f3a29c0b088', elementOffset: 0, graph: true }} />);
        expect(expertMarkup).not.toContain('class="small clip role"');
        // A box keeps its name to two lines, so it names the type without namespaces, as the runtime stores it in the expert
        // view, in full in its tooltip, rather than cut to a namespace.
        expect(expertMarkup).toMatch(
            /<span class="node-title two-lines"><span title="System\.EventHandler&lt;System\.Decimal&gt;">.*?EventHandler&lt;.*?Decimal&gt;/,
        );
        expect(expertMarkup).toMatch(
            /<span class="node-title mono two-lines"><span title="Shop\.Pricing\.PriceFeed\.PriceChanged">.*?PriceFeed\..*?PriceChanged/,
        );
        const expert = textOf(expertMarkup);
        expect(expert).toContain('The same in SOS (dotnet-dump analyze, or WinDbg with !):dumpobj 0x7f3a29c0b088gcroot 0x7f3a29c0b088');
    });

    it('once a search has run, shows the chains of references from each root, with the fixes it could take', async () => {
        const { render } = await explorer([ask.object('0x7f3a29c0b088'), ask.roots('0x7f3a29c0b088')]);
        const text = textOf(render(<HeapView place={{ kind: 'object', address: '0x7f3a29c0b088', elementOffset: 0 }} />));
        expect(text).toContain(
            '2 roots reach it: a root is where the garbage collector starts, such as a static field, a thread’s local variable or a GC handle, and what it references stays alive. For each, the shortest chain of references from the root to it: a thread’s stack counts as one root, with the slots of its frames that lead to it listed under it, where SOS’s gcroot counts each slot as a root.',
        );
        // A thread's stack, with each reference of its frames that leads to the object.
        expect(text).toContain('the local variables of thread 4 · 2 objects on the chain');
        expect(text).toContain(
            '1 reference in its frames holds it or what leads to it:Frame 3, Shop.Pricing.PriceFeed.Publish(Decimal): an object 1 reference away from it, EventHandler<decimal>',
        );
        expect(text).not.toContain('This slot may be wrong');
        expect(text).toContain('static field Shop.Pricing.PriceFeed.PriceChanged, which lives as long as the program');
        expect(text).toContain(
            'EventHandler<decimal> 0x7f3a30df9390: the delegate the event calls, which calls each subscriber in turn; press it for the methods it calls and the objects it calls them on',
        );
        expect(text).toContain("EventHandler<decimal> 0x7f3a29c0c0c8: one subscriber's own delegate, an entry of that list");
        expect(text).toContain('._target → PriceWidget 0x7f3a29c0b088');
        expect(text).toContain('What would be freed if the static field Shop.Pricing.PriceFeed.PriceChanged let go');
        expect(text).toContain('What would be freed if every EventHandler<decimal> let go of its _target');
        setExpert(true);
        const expert = textOf(render(<HeapView place={{ kind: 'object', address: '0x7f3a29c0b088', elementOffset: 0 }} />));
        expect(expert).toContain(
            "gcroot 0x7f3a29c0b088name2ee *!Shop.Pricing.PriceFeedSOS's gcroot may print another static field's name for this root, Shop.Pricing.PriceFeed.PriceChanged.",
        );
        const graph = textOf(render(<HeapView place={{ kind: 'object', address: '0x7f3a29c0b088', elementOffset: 0, graph: true }} />));
        expect(graph).toContain('gcroot 0x7f3a29c0b088name2ee *!Shop.Pricing.PriceFeed');
    });

    it('says when a slot may be wrong because the thread stopped in its frame where the runtime does not report it exactly', async () => {
        const roots = structuredClone(goldenRoots);
        const slot = roots.roots.items.flatMap((p) => p.stackSlots ?? [])[0];
        expect(slot).toBeDefined();
        Object.assign(slot ?? {}, { rootsNote: 'stopped-outside-safe-point' });
        const { render } = await explorer([ask.object('0x7f3a29c0b088'), ask.roots('0x7f3a29c0b088')], { ...GOLDEN, roots });
        const text = textOf(render(<HeapView place={{ kind: 'object', address: '0x7f3a29c0b088', elementOffset: 0 }} />));
        expect(text).toContain(
            'an object 1 reference away from it, EventHandler<decimal>This slot may be wrong: the thread stopped in this frame where the runtime never stops a thread for a garbage collection',
        );
        expect(slotNoteWords('from-a-newer-engine')).toBe('This slot may not hold what the runtime reports.');
    });

    it('counts the slots and registers that hold an object for an expert', async () => {
        const roots = structuredClone(goldenRoots);
        const path = roots.roots.items.find((p) => p.stackSlots !== null);
        const slots = path?.stackSlots ?? [];
        expect(slots).toHaveLength(1);
        slots.push(...structuredClone(slots));
        const { render } = await explorer([ask.object('0x7f3a29c0b088'), ask.roots('0x7f3a29c0b088')], { ...GOLDEN, roots });
        setExpert(true);
        const text = textOf(render(<HeapView place={{ kind: 'object', address: '0x7f3a29c0b088', elementOffset: 0 }} />));
        expect(text).toContain('2 slots or registers of its frames hold it or what leads to it, each a root to gcroot:');
    });

    it('names the frames the runtime reports nothing of where a stack root may hold the object through them', async () => {
        const roots = structuredClone(goldenRoots);
        const path = roots.roots.items.find((p) => p.stackSlots !== null);
        expect(path).toBeDefined();
        const held = {
            ...GOLDEN,
            roots: { ...roots, roots: { ...roots.roots, items: roots.roots.items.map((p) => (p === path ? { ...p, unreportedFrames: [3, 6] } : p)) } },
        };
        const none = {
            ...GOLDEN,
            roots: {
                ...roots,
                roots: { ...roots.roots, items: roots.roots.items.map((p) => (p === path ? { ...p, stackSlots: [], unreportedFrames: [3] } : p)) },
            },
        };
        const place = { kind: 'object', address: '0x7f3a29c0b088', elementOffset: 0 } as const;
        const { render } = await explorer([ask.object('0x7f3a29c0b088'), ask.roots('0x7f3a29c0b088')], held);
        expect(textOf(render(<HeapView place={place} />))).toContain(
            'Other frames may hold it too: the runtime reports nothing of frames 3, 6, as neither the dump nor the module’s file holds the GC information of their code.',
        );
        const { render: renderNone } = await explorer([ask.object('0x7f3a29c0b088'), ask.roots('0x7f3a29c0b088')], none);
        expect(textOf(renderNone(<HeapView place={place} />))).toContain(
            'No reference a frame reports leads to it, but the runtime reports nothing of frame 3, as neither the dump nor the module’s file holds the GC information of their code: one of them may hold it',
        );
        expect(unreportedWords([])).toBeNull();
    });

    it("names the type's module and the way to its C#, which thread holds its lock, and in the expert view its method table and offsets", async () => {
        const { render, text } = await explorer([ask.object('0x7f3a29c0b088')]);
        const place = { kind: 'object', address: '0x7f3a29c0b088', elementOffset: 0 } as const;
        const shown = text(<HeapView place={place} />);
        expect(shown).toContain('Shop.Pricing.PriceWidget · Read its C# · What the runtime keeps of itModuleShop.Pricing.dll');
        // The sync block counts the threads that wait for the lock before the Threads view names them.
        expect(shown).toContain(
            'Lock and hash codeThread 7 holds its lock, taken on this object itself by a lock statement, Monitor.Enter or TryEnter, or a [MethodImpl(Synchronized)] method; 2 threads wait for it.',
        );
        expect(shown).not.toContain('Sync block 3');
        expect(shown).not.toContain('Method table');
        expect(shown).not.toContain('0x7f3a29c0b0e0');
        expect(shown).toContain('Size40\u00a0bytes: this object alone');
        expect(shown).not.toContain('dumpvc');
        setExpert(true);
        const expert = text(<HeapView place={place} />);
        expect(expert).toContain('.NET keeps the held lock’s state in a System.Threading.Lock it made for the object, at 0x7f3a29c0b0e0.');
        expect(expert).toContain('Method table0x7f3a3a206e18Type token0x02000014');
        expect(expert).toContain('Header word 0x08000003: the index of its sync block, sync block 3.');
        // The entry the header names, field by field, as syncblk prints it.
        expect(expert).toContain('Sync block 3The header word holds only this index and its flag bits.');
        expect(expert).toContain(
            'Lockheld by thread 7Waiting to take it2 threadsIn Monitor.Wait, waiting for a PulsenoneHash codenoneSystem.Threading.Lock0x7f3a29c0b0e0, which .NET 11 makes',
        );
        expect(expert).toContain('COM interopnoneSyncBlock0x5581e2c04a10MonitorHeld1Owner Thread object0x5581e2b9c7b0Owner OS thread ID0x');
        expect(expert).toContain('dumpmt -md 0x7f3a3a206e18');
        expect(expert).toContain('syncblk 3');
        expect(expert).toContain('_buffer0x8');
        // The field that holds a struct: its method table, token and address, as dumpvc takes them; the struct's own
        // fields have tokens of the module that defines it, named once under the table and on each token's tooltip.
        expect(expert).toContain(
            'LastPrice0x10System.Decimal0x7f3a2c4b3d200x040000320 at 0x7f3a29c0b098LastPrice._flags0x10System.Int320x04000a1c0LastPrice._hi320x14System.UInt320x04000a1d0LastPrice._lo640x18System.UInt640x04000a1e0',
        );
        expect(expert).toContain('The fields of System.Decimal have tokens of System.Private.CoreLib.dll, which declares it.');
        expect(render(<HeapView place={place} />)).toContain('<td class="mono small" title="A token of System.Private.CoreLib.dll">0x04000a1c</td>');
        setExpert(false);
        expect(text(<HeapView place={place} />)).not.toContain('have tokens of');
        setExpert(true);
        expect(expert).toContain('dumpvc 0x7f3a2c4b3d20 0x7f3a29c0b098');
        // Its size exact, as dumpobj prints it.
        expect(expert).toContain('Size40\u00a0bytes (0x28): this object alone');
    });

    it('waits to be asked before it measures what an object keeps alive, then names the object that holds it', async () => {
        const place = { kind: 'object', address: '0x7f3a29c0b088', elementOffset: 0 } as const;
        const before = await explorer([ask.object('0x7f3a29c0b088')]);
        expect(before.text(<HeapView place={place} />)).toContain('Measure what it keeps alive');
        const { text, session } = await explorer([ask.object('0x7f3a29c0b088'), ask.object('0x7f3a29c0b088', 0, undefined, true)]);
        expect(session.measuredRetained).toBe(true);
        const shown = text(<HeapView place={place} />);
        expect(shown).toContain('If nothing referenced it, the garbage collector would free 1.1\u00a0KiB in 2 objects');
        expect(shown).toContain('passes through the PriceBoard at 0x7f3a29c0a010: freeing that object frees this one too.');
    });

    it('calls an object that no root reaches in a damaged dump neither garbage nor kept', async () => {
        const damaged = { status: 'partial', reasonCode: 'dump-damaged' } as const;
        const place = { kind: 'object', address: '0x7f3a29c0b088', elementOffset: 0 } as const;
        const answers = {
            ...GOLDEN,
            object: ({ retained }: { retained?: boolean }) =>
                Promise.resolve(retained === true ? { ...goldenObject, ...damaged, retained: null } : goldenObject),
            roots: { ...goldenRoots, ...damaged, live: null, roots: { ...goldenRoots.roots, total: 0, items: [], truncated: false } },
        };
        const { text } = await explorer(
            [ask.object('0x7f3a29c0b088'), ask.object('0x7f3a29c0b088', 0, undefined, true), ask.roots('0x7f3a29c0b088'), ask.referrers('0x7f3a29c0b088')],
            answers,
        );
        for (const shown of [text(<HeapView place={place} />), text(<HeapView place={{ ...place, graph: true }} />)]) {
            expect(shown).toContain('No root reaches it in what is left of the dump. What kept it alive can be in the lost part.');
            expect(shown).not.toContain('it is garbage');
        }

        const shown = text(<HeapView place={place} />);
        expect(shown.split('Partly read: part of the dump is damaged.')).toHaveLength(3);
        expect(shown).toContain('Copy the dump file again from where it was written, and open the copy.');
    });

    it("saves an object's memory into a folder typed in a browser, and says what it wrote", async () => {
        const { render, session } = await explorer([ask.object('0x7f3a29c0b088')]);
        const shown = textOf(render(<HeapView place={{ kind: 'object', address: '0x7f3a29c0b088', elementOffset: 0 }} />));
        expect(shown).toContain('The file holds the object as the heap stores it');
        expect(shown).toContain('Full path of a folder on this machine');
        const saved = await session.saveObject('0x7f3a29c0b088', '/srv/saved', false);
        expect(saved.saved?.path).toBe('/srv/saved/0x7f3a29c0b088-PriceWidget.bin');
    });

    it('compares two objects side by side, the fields that differ first, each marked in words', async () => {
        const comparison = goldenComparison as unknown as ObjectComparison;
        const [left, right] = [comparison.left?.address ?? '', comparison.right?.address ?? ''];
        const { render } = await explorer([ask.compare(left, right)]);
        const markup = render(<HeapView place={{ kind: 'compare', left, right, elementOffset: 0 }} />);
        const shown = textOf(markup);
        expect(shown).toContain('Two objects compared');
        expect(shown).toContain(`Object${left}${right}`);
        expect(shown).toContain(`${plural(comparison.differences ?? 0, 'field')} ${comparison.differences === 1 ? 'differs' : 'differ'}.`);
        expect(markup.match(/<tr class="differs">/g)).toHaveLength(comparison.fields?.filter((f) => f.equal === false).length ?? 0);
        expect(shown).toContain('differs');
        expect(shown).toContain(`compared with ${right}`);
        expect(shown).toContain('no: two objects');
        expect(shown).toContain('Same in both: LastPrice._flags');
        expect(shown).toContain('A reference field differs when the two refer to two objects');
        expect(shown).toContain('Own size40\u00a0bytes40\u00a0bytes');
    });

    it('names the fields as metadata stores them and gives exact sizes in the expert view of two objects compared', async () => {
        const comparison = structuredClone(goldenComparison) as unknown as ObjectComparison;
        for (const pair of comparison.fields ?? []) {
            for (const side of [pair.left, pair.right]) {
                if (side?.name.startsWith('LastPrice.') === true) {
                    side.storedName = side.name.replace('LastPrice.', '<LastPrice>k__BackingField.');
                }
            }
        }
        const [left, right] = [comparison.left?.address ?? '', comparison.right?.address ?? ''];
        const { text } = await explorer([ask.compare(left, right)], { ...GOLDEN, compareObjects: comparison });
        const place = { kind: 'compare', left, right, elementOffset: 0 } as const;
        expect(text(<HeapView place={place} />)).toContain('Same in both: LastPrice._flags');
        setExpert(true);
        const expert = text(<HeapView place={place} />);
        expect(expert).toContain('Own size40\u00a0bytes (0x28)40\u00a0bytes (0x28)');
        expect(expert).toContain('Same in both: <LastPrice>k__BackingField._flags, <LastPrice>k__BackingField._hi32');
        expect(expert).toContain('_buffer0x');
    });

    it('says which of the elements that differ a later page of two arrays shows, and where the next ones start', async () => {
        const golden = goldenComparison as unknown as ObjectComparison;
        const [left, right] = [golden.left?.address ?? '', golden.right?.address ?? ''];
        const element = (index: number, value: string) => ({
            index,
            kind: 'value',
            value,
            enumMember: null,
            address: null,
            objectType: null,
            fields: null,
            structNote: null,
        });
        const comparison = {
            ...golden,
            compared: 'elements',
            differences: 7,
            notCompared: 0,
            fields: null,
            elements: {
                leftLength: 10,
                rightLength: 10,
                total: 7,
                skip: 2,
                truncated: true,
                nextElement: 8,
                items: [
                    { index: 4, left: element(4, '1'), right: element(4, '2'), equal: false },
                    { index: 6, left: element(6, '3'), right: element(6, '4'), equal: false },
                ],
            },
        };
        const { text } = await explorer([ask.compare(left, right, 4)], { ...GOLDEN, compareObjects: comparison });
        const shown = text(<HeapView place={{ kind: 'compare', left, right, elementOffset: 4 }} />);
        expect(shown).toContain('The elements that differ from index 4 on:');
        expect(shown).toContain('Elements that differ 3 to 4 of 7.');
        expect(shown).toContain('From the first element');
        expect(shown).toContain('Next elements that differ');
    });

    it('offers the other locked object of the same type to compare a locked object with, once the locks are read', async () => {
        const [first, second] = (goldenLocks as unknown as LockReport).locks.items;
        expect(second).toBeDefined();
        const locks = structuredClone(goldenLocks) as unknown as LockReport;
        for (const lock of locks.locks.items) {
            lock.lockObject.type = 'Shop.Banking.Account';
        }
        const { text } = await explorer([ask.locks()], { ...GOLDEN, locks });
        const shown = text(<CompareWith address={first?.lockObject.address ?? ''} type="Shop.Banking.Account" />);
        expect(shown).toContain(`Compare it with ${second?.lockObject.address ?? ''}, the other locked Account`);
        expect(text(<CompareWith address="0x1" type="Shop.Banking.Account" />)).not.toContain('the other locked');
    });

    it('lists the methods a delegate calls, each with the object it is called on, a page at a time', async () => {
        const object = {
            ...goldenObject,
            delegate: {
                invocations: {
                    total: 3,
                    skip: 0,
                    truncated: true,
                    items: [
                        {
                            index: 0,
                            delegate: '0x7f3a29c0e000',
                            method: { name: 'Shop.Orders.OnSaved', signature: null, module: 'Shop.dll', metadataToken: null, methodDesc: '0x7f3a3a207000' },
                            isStatic: false,
                            target: { address: '0x7f3a29c0b088', type: 'Shop.Orders' },
                            methodNote: null,
                            dynamicMethod: null,
                            nativeFunction: null,
                        },
                        {
                            index: 1,
                            delegate: '0x7f3a29c0e040',
                            method: null,
                            isStatic: null,
                            target: null,
                            methodNote: 'not-named',
                            dynamicMethod: null,
                            nativeFunction: null,
                        },
                    ],
                },
            },
        } as ObjectReport;
        const { text, render } = await explorer([ask.object('0x7f3a29c0b088')], { ...GOLDEN, object });
        const place = { kind: 'object', address: '0x7f3a29c0b088', elementOffset: 0 } as const;
        const shown = text(<HeapView place={place} />);
        expect(shown).toContain('What it callsA multicast delegate: invoked, it calls 3 methods, in this order.');
        expect(shown).toContain('1. Orders.OnSaved on Orders 0x7f3a29c0b088 (held by the delegate 0x7f3a29c0e000)');
        expect(shown).toContain(
            '2. a method the runtime does not name: none is at the code its _methodPtr and _methodPtrAux fields point to, and the delegate records no method descriptor or DynamicMethod (held by the delegate 0x7f3a29c0e040)',
        );
        expect(shown).not.toContain(', a static method');
        expect(shown).not.toContain('listed here are');
        expect(shown).toContain('Methods 1 to 2 of 3.');
        expect(render(<HeapView place={place} />).indexOf('id="calls"')).toBeLessThan(render(<HeapView place={place} />).indexOf('id="fields"'));
        const single = {
            ...object,
            delegate: { invocations: { total: 1, skip: 0, truncated: false, items: object.delegate?.invocations.items.slice(0, 1) } },
        } as ObjectReport;
        const one = (await explorer([ask.object('0x7f3a29c0b088')], { ...GOLDEN, object: single })).text(<HeapView place={place} />);
        expect(one).toContain('Invoked, it calls one method.');
        expect(one).toContain('Orders.OnSaved on Orders 0x7f3a29c0b088');
        expect(one).not.toContain('held by the delegate');
    });

    it('says what each method a delegate calls is, and what its target is to it', async () => {
        const method = (name: string) => ({ name, signature: null, module: 'Shop.dll', metadataToken: null, methodDesc: '0x7f3a3a207000' });
        const none = { methodNote: null, dynamicMethod: null, nativeFunction: null };
        const invocations: DelegateInvocation[] = [
            {
                index: 0,
                delegate: '0x7f3a29c0e000',
                method: method('System.Linq.Enumerable.Take'),
                isStatic: true,
                target: { address: '0x7f3a29c0f000', type: 'System.Linq.Enumerable+RangeIterator<System.Int32>' },
                ...none,
            },
            { index: 1, delegate: '0x7f3a29c0e040', method: method('Shop.Pricing.PriceRule.Round'), isStatic: true, target: null, ...none },
            { index: 2, delegate: '0x7f3a29c0e080', method: method('Shop.Pricing.CodeFormatter.Format'), isStatic: false, target: null, ...none },
            {
                index: 3,
                delegate: '0x7f3a29c0e0c0',
                method: null,
                isStatic: true,
                target: { address: '0x7f3a29c0f040', type: 'System.Runtime.CompilerServices.Closure' },
                methodNote: 'dynamic-method',
                dynamicMethod: { address: '0x7f3a29c0f080', type: 'System.Reflection.Emit.DynamicMethod', name: 'lambda_method1' },
                nativeFunction: null,
            },
            {
                index: 4,
                delegate: '0x7f3a29c0e100',
                method: null,
                isStatic: null,
                target: null,
                methodNote: 'native-function',
                dynamicMethod: null,
                nativeFunction: '0x7f3a3a2f0000',
            },
            {
                index: 5,
                delegate: '0x7f3a29c0e140',
                method: null,
                isStatic: null,
                target: null,
                methodNote: 'entry-not-read',
                dynamicMethod: null,
                nativeFunction: null,
            },
            {
                index: 6,
                delegate: '0x7f3a29c0e180',
                method: method('Shop.Pricing.Rules.Apply'),
                isStatic: null,
                target: { address: '0x7f3a29c0f0c0', type: 'Shop.Pricing.Rules' },
                ...none,
            },
        ];
        const object = {
            ...goldenObject,
            delegate: { invocations: { total: invocations.length, skip: 0, truncated: false, items: invocations } },
        } as ObjectReport;
        const { text } = await explorer([ask.object('0x7f3a29c0b088')], { ...GOLDEN, object });
        const shown = text(<HeapView place={{ kind: 'object', address: '0x7f3a29c0b088', elementOffset: 0 }} />);
        expect(shown).toContain(
            'The object after a method is the delegate’s Target: the object an instance method is called on, or the first argument a static method is bound to.',
        );
        expect(shown).toContain('1. static Enumerable.Take, bound to its first argument Enumerable.RangeIterator<int> 0x7f3a29c0f000 (held by');
        expect(shown).toContain('2. static PriceRule.Round (held by');
        expect(shown).toContain('3. CodeFormatter.Format, called on the object each call passes first (held by');
        expect(shown).toContain(
            '4. static lambda_method1, emitted at run time by the DynamicMethod 0x7f3a29c0f080, bound to its first argument Closure 0x7f3a29c0f040 (held by',
        );
        expect(shown).toContain('5. the native function at 0x7f3a3a2f0000, called through a stub the runtime made (held by');
        expect(shown).toContain('6. an entry the dump does not hold, so neither its method nor its target is known (held by');
        expect(shown).toContain('7. Rules.Apply, with the target Rules 0x7f3a29c0f0c0 (held by');
        expect(shown).not.toContain(', a static method');
    });

    it("says why a struct's fields are not listed, where they are not", () => {
        const struct = (structNote: ObjectField['structNote']) =>
            ({ kind: 'struct', value: null, enumMember: null, address: null, objectType: null, structNote }) satisfies Partial<ObjectField>;
        const said = (structNote: ObjectField['structNote']) => textOf(renderToStaticMarkup(<Value item={struct(structNote)} />));
        expect(said('no-fields')).toBe('a struct with no fields: it holds nothing');
        expect(said('too-deep')).toBe('a struct nested 4 levels deep: DumpMiner lists the fields of structs 3 levels deep, no deeper');
        expect(said('type-not-described')).toBe('a struct of a type the dump does not describe, so its fields are not listed');
        expect(said('not-located')).toBe('a struct whose fields are not read: the runtime does not say where the array’s elements start');
        expect(said('unknown' as ObjectField['structNote'])).toBe('a struct whose fields are not listed');
        expect(said(null)).toBe('a struct, its fields follow');
    });

    it('says what the listed calls of a delegate have in common when they all call one method', () => {
        const call = (
            index: number,
            target: string | null,
            type = 'Shop.Pricing.PriceWidget',
            isStatic: boolean | null = target === null,
        ): DelegateInvocation => ({
            index,
            delegate: `0x7f3a29c0e0${String(index)}0`,
            method: { name: 'Shop.Pricing.PriceWidget.OnPriceChanged', signature: null, module: 'Shop.dll', metadataToken: null, methodDesc: '0x7f3a3a207000' },
            isStatic,
            target: target === null ? null : { address: target, type },
            methodNote: null,
            dynamicMethod: null,
            nativeFunction: null,
        });
        const summary = (invocations: DelegateInvocation[], invocationCount = invocations.length) =>
            textOf(
                renderToStaticMarkup(
                    <CallsSummary calls={{ total: invocationCount, skip: 0, truncated: invocations.length < invocationCount, items: invocations }} />,
                ),
            );
        expect(summary([call(0, '0x1'), call(1, '0x2')], 20000)).toBe('The 2 listed here are PriceWidget.OnPriceChanged, each on a different PriceWidget.');
        expect(summary([call(0, '0x1'), call(1, '0x1'), call(2, '0x2')])).toBe('All 3 are PriceWidget.OnPriceChanged, on 2 PriceWidgets.');
        expect(summary([call(0, '0x1'), call(1, '0x2', 'Shop.Other')])).toBe('All 2 are PriceWidget.OnPriceChanged, each on a different object.');
        expect(summary([call(0, null), call(1, null)])).toBe('All 2 are PriceWidget.OnPriceChanged, a static method.');
        expect(summary([call(0, null, undefined, false), call(1, null, undefined, false)])).toBe(
            'All 2 are PriceWidget.OnPriceChanged, called on the object each call passes first.',
        );
        expect(summary([call(0, null, undefined, null), call(1, null, undefined, null)])).toBe('All 2 are PriceWidget.OnPriceChanged.');
        expect(summary([call(0, '0x1', undefined, true), call(1, '0x2', undefined, true)])).toBe(
            'All 2 are PriceWidget.OnPriceChanged, a static method bound each time to a different PriceWidget as its first argument.',
        );
        expect(summary([call(0, '0x1', undefined, true), call(1, '0x1', undefined, true)])).toBe(
            'All 2 are PriceWidget.OnPriceChanged, a static method bound to 1 PriceWidget as its first argument.',
        );
        expect(summary([call(0, '0x1', undefined, null), call(1, '0x2', undefined, false)])).toBe(
            'All 2 are PriceWidget.OnPriceChanged, each with a different PriceWidget as its target.',
        );
        expect(summary([call(0, '0x1')])).toBe('');
        expect(summary([call(0, '0x1'), { ...call(1, '0x2'), method: null }])).toBe('');
    });

    it("says that a monitor's Lock is not the one a field of the object refers to", async () => {
        const object = structuredClone(goldenObject) as unknown as ObjectReport;
        const monitor = object.header?.monitor;
        expect(monitor?.lock).not.toBeNull();
        const field = object.fields?.find((f) => f.kind === 'reference');
        if (field === undefined) {
            throw new Error('The golden object report changed: it has no reference field.');
        }
        Object.assign(field, { name: 'Guard', objectType: 'System.Threading.Lock', address: '0x7f3a29c0dead' });
        const { text } = await explorer([ask.object('0x7f3a29c0b088')], { ...GOLDEN, object });
        expect(text(<HeapView place={{ kind: 'object', address: '0x7f3a29c0b088', elementOffset: 0 }} />)).toContain(
            '[MethodImpl(Synchronized)] method; 2 threads wait for it. The System.Threading.Lock in its Guard field is a different lock.',
        );
    });

    it('names the threads that wait for an object’s lock, once the Threads view has read the locks', async () => {
        const locks = structuredClone(goldenLocks) as unknown as LockReport;
        const [first] = locks.locks.items;
        if (first === undefined) {
            throw new Error('The golden lock report changed: it has no lock.');
        }
        first.lockObject.address = '0x7f3a29c0b088';
        first.waiters = [
            { managedThreadId: 4, osThreadId: 6303 },
            { managedThreadId: 9, osThreadId: 6309 },
        ];
        const { text } = await explorer([ask.object('0x7f3a29c0b088'), ask.locks()], { ...GOLDEN, locks });
        expect(text(<HeapView place={{ kind: 'object', address: '0x7f3a29c0b088', elementOffset: 0 }} />)).toContain(
            'Thread 7 holds its lock, taken on this object itself by a lock statement, Monitor.Enter or TryEnter, or a [MethodImpl(Synchronized)] method; threads 4 and 9 wait for it.',
        );
    });

    it('quotes the start of a string a field references, so two references read apart without opening them', async () => {
        const name = { kind: 'reference', address: '0x10', objectType: 'System.String' } as const;
        const field = { ...structuredClone(goldenComparison.fields[0]?.left), ...name };
        const long = 'x'.repeat(70);
        const string = (address: string) => ({
            ...structuredClone(goldenObject),
            text: { length: 5, truncated: false, value: address === '0x10' ? 'Alice' : long },
        });
        const answers = { ...GOLDEN, object: ({ address }: { address: string }) => Promise.resolve(string(address)) };
        const { text } = await explorer([ask.object('0x10'), ask.object('0x20')], answers);
        expect(text(<Value item={field as ObjectField} quote />)).toContain('0x10 string “Alice”');
        expect(text(<Value item={{ ...field, address: '0x20' } as ObjectField} quote />)).toContain(`“${'x'.repeat(60)}…”`);
        expect(text(<Value item={field as ObjectField} />)).not.toContain('Alice');
    });

    it('offers to compare an object with another, and the palette compares two typed addresses', async () => {
        const go = vi.fn();
        const { text, session } = await explorer([ask.object('0x7f3a29c0b088')]);
        expect(text(<HeapView place={{ kind: 'object', address: '0x7f3a29c0b088', elementOffset: 0 }} />)).toContain(
            'Or paste the address of an object from elsewhere',
        );
        const [item] = queryItems(session, '0x7F3A29C0B088 0x7f3a29c0b0e0', go);
        expect(item?.label).toBe('Compare the objects at 0x7f3a29c0b088 and 0x7f3a29c0b0e0');
        item?.run();
        expect(go).toHaveBeenCalledWith(comparePlace('0x7f3a29c0b088', '0x7f3a29c0b0e0'));
    });

    it('lists the exceptions on the heap, with where each was thrown and the thread throwing it', async () => {
        const { render } = await explorer([ask.exceptions(0)]);
        const markup = render(<HeapView place={{ kind: 'exceptions', skip: 0 }} />);
        const shown = textOf(markup);
        expect(shown).toContain('Objects by typeQueriesExceptionsFinalizer queueGC handlesSegments');
        expect(markup).toContain('<li aria-current="page"><b>Exceptions</b></li>');
        // By type as C# names them, in full in the expert view.
        expect(shown).toContain('By type, most firstTypeExceptionsStill referencedExecutionEngineException11NullReferenceException11');
        expect(markup).toContain('title="System.NullReferenceException"');
        expect(shown).toContain('Object reference not set to an instance of an object.OrderService.ApplyThread 4 is throwing it');
        expect(shown).toContain('never thrown: no stack trace recorded; the runtime makes one at start, to have it ready');
        expect(shown).toContain('Exceptions 1 to 2 of 4.');
        expect(shown).toContain('Of the first 2: 1 is being thrown (NullReferenceException), by thread 4.');
        setExpert(true);
        expect(textOf(render(<HeapView place={{ kind: 'exceptions', skip: 0 }} />))).toContain('System.NullReferenceException11');
    });

    it('names the method that threw an exception first when .NET kept that stack as text', async () => {
        const listed = structuredClone(goldenExceptions);
        const [thrown, atStart] = listed.exceptions.items as unknown as Parameters<typeof exceptionsSummary>[0];
        Object.assign(thrown ?? {}, { keptThrowSite: 'Shop.Tariffs.Read' });
        Object.assign(atStart ?? {}, { keptThrowSite: 'Shop.Quotas.Read', type: 'System.FormatException' });
        const { text } = await explorer([ask.exceptions(0)], { ...GOLDEN, exceptions: listed });
        const shown = text(<HeapView place={{ kind: 'exceptions', skip: 0 }} />);
        expect(shown).toContain('Tariffs.Read, then again in OrderService.Apply');
        expect(shown).toContain('Quotas.Read');
        expect(shown).not.toContain('never thrown');
        // It was thrown, so it is not one that the runtime made at start.
        expect(exceptionsSummary(listed.exceptions.items as unknown as Parameters<typeof exceptionsSummary>[0], true)).toContain(
            '1 was thrown before the dump',
        );
    });

    it('shows the kept stack of an exception object and how many exceptions it holds', async () => {
        const thrown = (goldenAnalysis.evidence.E6 as unknown as { exception: NonNullable<ObjectReport['exception']> }).exception;
        const object = {
            ...structuredClone(goldenObject),
            exception: { ...thrown, frames: [], frameCount: 0, keptStack: thrown.innerException?.keptStack, innerExceptionCount: 3 },
        };
        const { text } = await explorer([ask.object('0x7f3a29c0b088')], { ...GOLDEN, object });
        const shown = text(<HeapView place={{ kind: 'object', address: '0x7f3a29c0b088', elementOffset: 0 }} />);
        expect(shown).toContain('Where it was thrownIts stack, as text');
        expect(shown).toContain(thrown.innerException?.keptStack?.lines[0]);
        expect(shown).not.toContain('It was never thrown');
        expect(shown).toContain('It holds 3 exceptions. Here is the first');
    });

    it('sums up the exceptions: being thrown, thrown before, and the ones the runtime made at start', () => {
        const items = structuredClone(goldenExceptions.exceptions.items) as unknown as Parameters<typeof exceptionsSummary>[0];
        const atStart = items.find((i) => i.thread === null);
        expect(atStart).toBeDefined();
        const before = { ...items[0], thread: null, live: false } as (typeof items)[number];
        expect(exceptionsSummary([...items, before], true)).toBe(
            '1 is being thrown (NullReferenceException), by thread 4. 1 was thrown before the dump: 0 still referenced. 1 was never thrown: the runtime makes it at start, to have it ready.',
        );
        // The exception of a stack overflow is one the runtime made at start, with no stack, and is being thrown.
        const overflow = { ...atStart, type: 'System.StackOverflowException', thread: items.find((i) => i.thread !== null)?.thread } as (typeof items)[number];
        expect(exceptionsSummary([overflow, ...items.filter((i) => i.thread === null)], true)).toBe(
            '1 is being thrown (StackOverflowException), by thread 4. 1 was never thrown: the runtime makes it at start, to have it ready.',
        );
    });

    it('lists the finalizer queue, the handles and the segments', async () => {
        const { text, render } = await explorer([ask.finalizer(0), ask.handles(0), ask.segments()]);
        const queue = text(<HeapView place={{ kind: 'finalizer', skip: 0 }} />);
        expect(queue).toMatch(/(Nothing waits for the finalizer thread|wait for the finalizer thread)/);
        expect(queue).toContain('NativeBuffer10,0000234.4\u00a0KiB');
        // The order in words; the SOS command and the runtime's type that say the same are for the expert. On the first of
        // several pages, "the last ready one" says which object it is.
        // The table's name is its caption, so the caption stays short, and the order the thread takes them in follows the table.
        expect(render(<HeapView place={{ kind: 'finalizer', skip: 0 }} />)).toMatch(
            /<caption[^>]*>Ready ones first, in the order the runtime stores them<\/caption>/,
        );
        expect(queue).toContain(
            'The finalizer thread works backwards from the last ready one, object 10,001 of this list, and leaves objects with a critical finalizer, such as SafeHandles, for last: Taken is the place each has in that order.',
        );
        // The order is the queue's as dumped: a new object with a finalizer, or a collection, changes it.
        expect(queue).toContain(
            'The order holds only while the queue stays as it is: each new object with a finalizer, made by any thread, moves the first ready object to the end, so the thread takes it next;',
        );
        // Why a ready object stays: the queue's slot is its root.
        expect(queue).toContain('A ready object is f-reachable: nothing of the program references it any more, only the queue');
        // The queue's parts in address order, with how many slots each holds, and each ready object's place in the order.
        expect(queue).toContain('Generation 230 objectsGeneration 10 objectsGeneration 06 objectsReady, critical1 objectReady10,000 objects');
        expect(queue).toContain('Gen2GcCallback 0x7f679dc0a25840\u00a0bytesgeneration 2ready, critical finalizer10,001st');
        expect(queue).toContain('NativeBuffer 0x7f679d40029024\u00a0bytesgeneration 2ready10,000th');
        expect(queue).not.toContain('finalizequeue');
        expect(queue).not.toContain('finalizequeue');
        expect(queue).not.toContain('CriticalFinalizerObject');
        const onePage = structuredClone(goldenFinalizer);
        Object.assign(onePage, { ready: 2, registered: 1, objects: { ...onePage.objects, total: 3, truncated: false } });
        const { text: textOfOnePage } = await explorer([ask.finalizer(0)], { ...GOLDEN, finalizer: onePage });
        expect(textOfOnePage(<HeapView place={{ kind: 'finalizer', skip: 0 }} />)).toContain(
            'The finalizer thread works backwards from the last ready one and leaves objects with a critical finalizer, such as SafeHandles, for last: Taken is the place each has in that order.',
        );
        expect(textOfOnePage(<HeapView place={{ kind: 'finalizer', skip: 0 }} />)).not.toContain('skipped');
        // A ready object whose finalizer was suppressed: the thread takes it in its turn, then skips it.
        const skipped = structuredClone(onePage);
        Object.assign(skipped.objects.items[1] ?? {}, { finalizerSuppressed: true });
        const { text: textOfSkipped } = await explorer([ask.finalizer(0)], { ...GOLDEN, finalizer: skipped });
        const skippedQueue = textOfSkipped(<HeapView place={{ kind: 'finalizer', skip: 0 }} />);
        expect(skippedQueue).toContain('so the finalizer thread will skip it10,000th, skipped');
        expect(skippedQueue).toContain('Taken is the place each has in that order. One whose finalizer was suppressed is taken and skipped, not run.');
        expect(finalizerVerdict(0, 44)).toBe(
            'Nothing waits for the finalizer thread: no object is ready. 44 objects are registered, which is normal, not a backlog.',
        );
        expect(finalizerVerdict(1, 3)).toBe('1 object waits for the finalizer thread, with everything it references; 3 more are registered.');
        const handles = text(<HeapView place={{ kind: 'handles', skip: 0 }} />);
        expect(handles).toContain('keeps its object alive');
        expect(handles).not.toContain('WeakShort');
        // The first handle's slot in the handle table, its block, and the segment's blocks by type.
        expect(handles).toContain('Handle 0x7f74afb41390 in the handle table');
        expect(handles).toContain('Slotnumber 114 of the segment, in block 1');
        expect(handles).toContain('Its block holdsstrong handles');
        expect(handles).toMatch(/The segment’s 120 blocks, as its header types them: \d+ blocks? weak, /);
        expect(handles).not.toContain('HNDTYPE_');
        setExpert(true);
        const expertHandles = text(<HeapView place={{ kind: 'handles', skip: 0 }} />);
        expect(expertHandles).toContain('HandleKindObject addressSizeType');
        expect(expertHandles).toContain('0x7f74afb41bf0dependent Dependent0x7f679dc03a1048Shop.Session keeps Shop.SessionState alive');
        expect(expertHandles).toContain('gchandles');
        expect(expertHandles).toContain('(0x1390 − 0x1000) / 8 = 114; 114 / 64 = 1');
        expect(expertHandles).toContain('(byte 2, HNDTYPE_STRONG, at 0x');
        // Exact, as finalizequeue prints them.
        const expertQueue = text(<HeapView place={{ kind: 'finalizer', skip: 0 }} />);
        expect(expertQueue).toContain('Shop.NativeBuffer10,0000240,000');
        expect(expertQueue).toContain('Ready ones first, as the queue stores them and finalizequeue lists them');
        expect(expertQueue).toContain(
            'The finalizer thread takes the last ready one first, those with a critical finalizer (CriticalFinalizerObject) after all others: Taken is the place each has in that order (CFinalize::GetNextFinalizableObject).',
        );
        expect(expertQueue).toContain(
            'moves the first entry of each ready part to its end, where the thread takes it next (CFinalize::RegisterForFinalization)',
        );
        // Where each part and each object's slot is, and what SOS's finalizequeue gets wrong about the parts.
        expect(expertQueue).toMatch(/Ready10,000 objects\[0x[0-9a-f]+, 0x[0-9a-f]+\)/);
        expect(expertQueue).toContain('ready, critical finalizer10,001st0x');
        expect(expertQueue).toContain('the lines generation 0, 1 and 2 of SOS finalizequeue show the generation 1, generation 2 and large object heap parts');
        setExpert(false);
        expect(text(<HeapView place={{ kind: 'segments' }} />)).toMatch(/The (server|workstation) garbage collector, with \d+ heaps?/);
    });

    it('says in one line what a range of memory is and how much of it the dump holds, with its values, and keeps the other units and ranges for the expert', async () => {
        const place = { kind: 'memory', address: '0x7ffd5e3a1f80', unit: 'pointers' } as const;
        const { render } = await explorer([ask['read-memory'](place.address, MEMORY_RANGE, place.unit)]);
        const plain = render(<HeapView place={place} />);
        expect(textOf(plain)).toContain('Memory at 0x7ffd5e3a1f80');
        expect(textOf(plain)).toContain('On the stack of thread 1 (OS thread 0x5c1), among its frames. The dump holds 24\u00a0bytes of these 32\u00a0bytes.');
        expect(plain).toMatch(/role="link"[^>]*>On the stack of thread 1/);
        // The bytes themselves too: a page named after them shows them.
        expect(plain).toContain('<table');
        expect(textOf(plain)).not.toContain('Previous 256 bytes');
        // A range with bytes the dump lacks is saved only with zeros asked for in their place.
        expect(textOf(plain)).toContain('Write zeros for the 8\u00a0bytes the dump does not hold');

        setExpert(true);
        const expert = render(<HeapView place={place} />);
        const shown = textOf(expert);
        expect(expert).toContain('role="region" aria-label="The memory at 0x7ffd5e3a1f80" tabindex="0"');
        expect(shown).toContain('AddressValuePoints to');
        expect(shown).toContain(
            '0x7ffd5e3a1f8000007f49ac7f7960method descriptor of DumpMiner.Corpus.Scenarios.Banking.Ledger.Transfer(Account, Account, Barrier)',
        );
        expect(shown).toContain('0x7ffd5e3a1f8800007f3a2c4e1000System.Byte[]');
        expect(expert).toMatch(/role="link"[^>]*>System.<wbr aria-hidden="true"\/>Byte\[\]</);
        expect(shown).toContain('0x7ffd5e3a1f98????????????????');
        expect(shown).toContain('Not in the dump0x7ffd5e3a1f98, 8\u00a0bytes: The dump holds no bytes here and describes no memory of the process here');
        expect(shown).toContain('Pointers, each with what it points to (dps)');
        expect(shown).toContain('The same in dotnet-dump analyze:dp -c 4 0x7ffd5e3a1f80');
        expect(shown).toContain('Previous 256 bytesNext 256 bytes');
    });

    it("leads from a frame's stack pointer and its variables' stack addresses to the memory there, as pointers", async () => {
        const stack = { ...goldenStack, thread: { ...goldenStack.thread, managedThreadId: 5 } };
        setExpert(true);
        const { render } = await explorer([ask.threads(), ask.locks(), ask.stack(5)], { ...GOLDEN, stack });
        const markup = render(<ThreadsView thread={5} />);
        expect(markup).toMatch(/sp <(a|span)[^>]*role="link"[^>]*>0x[0-9a-f]+</);
        expect(markup).toMatch(/<td class="mono"><(a|span)[^>]*role="link"[^>]*>0x7f3a24ffdc08</);
    });

    it('shows bytes, words and the rest with the bytes as ASCII, and moves a range at a time within the address space', async () => {
        const bytesRead = {
            ...goldenMemoryRead,
            unit: 'bytes',
            unitSize: 1,
            heldBytes: 32,
            symbols: null,
            unreadable: [],
            rows: [
                { address: '0x7ffd5e3a1f80', values: ['4d', '5a', '90', '00'], text: 'MZ..' },
                { address: '0x7ffd5e3a1f90', values: ['41', null], text: 'A?' },
            ],
        };
        setExpert(true);
        const { text, render } = await explorer([ask['read-memory']('0x7ffd5e3a1f80', MEMORY_RANGE, 'bytes')], { ...GOLDEN, readMemory: bytesRead });
        const shown = text(<HeapView place={{ kind: 'memory', address: '0x7ffd5e3a1f80', unit: 'bytes' }} />);
        expect(shown).toContain('AddressValuesASCII');
        expect(shown).toContain('0x7ffd5e3a1f804d 5a 90 00MZ..');
        expect(shown).toContain('0x7ffd5e3a1f9041 ??A?');
        expect(shown).toContain('db -c 32 0x7ffd5e3a1f80');
        expect(shown).not.toContain('Write zeros');
        expect(shown).not.toContain('header word');

        // Opened from an object, the view marks the object's bytes, from its header word on, and says where they are.
        const mark = { object: '0x7ffd5e3a1f8a', start: '0x7ffd5e3a1f82', length: 16 };
        const marked = render(<HeapView place={{ kind: 'memory', address: '0x7ffd5e3a1f80', unit: 'bytes', mark }} />);
        expect(textOf(marked)).toContain(
            'The object at 0x7ffd5e3a1f8a is the 16\u00a0bytes from its header word at 0x7ffd5e3a1f82 to 0x7ffd5e3a1f91, marked below.',
        );
        expect(marked).toContain('4d 5a <mark class="object-bytes">90 00</mark>');
        expect(marked).toContain('<mark class="object-bytes">41 ??</mark>');
        expect(textOf(marked)).toContain('0x7ffd5e3a1f804d 5a 90 00MZ..');
        const beyond = { ...mark, start: '0x7ffd5e3a2082' };
        expect(text(<HeapView place={{ kind: 'memory', address: '0x7ffd5e3a1f80', unit: 'bytes', mark: beyond }} />)).toContain(
            'to 0x7ffd5e3a2091, none of them in this range.',
        );
        expect([addressAt('0x100', -256), addressAt('0x10', -256), addressAt('0xfffffffffffffe00', 256), addressAt('0xffffffffffffff01', 256)]).toEqual([
            '0x0',
            null,
            '0xffffffffffffff00',
            null,
        ]);
    });

    it('measures what a fix would free, and names what each cut matched', async () => {
        const cuts = ['owner:092af16a80b750c4'];
        const { render } = await explorer([ask.whatif(cuts)]);
        const text = textOf(render(<HeapView place={{ kind: 'whatif', cuts }} />));
        expect(text).toContain('owner:092af16a80b750c4 · 1 reference');
        expect(text).toContain('9.7\u00a0MiB in 18,003 objects would be freed: the live heap would go from 9.8\u00a0MiB to 73.5\u00a0KiB.');
        expect(text).toContain('What would be freed');
        expect(text).toContain('TypeObjectsSizebyte[]9,0009.0\u00a0MiB');
        setExpert(true);
        expect(textOf(render(<HeapView place={{ kind: 'whatif', cuts }} />))).toContain('TypeObjectsSizeSystem.Byte[]9,0009,432,000');
    });

    it('asks nothing for what a fix would free until there is a cut', async () => {
        const whatIf = vi.fn();
        const { text } = await explorer([], { whatIf });
        expect(text(<HeapView place={{ kind: 'whatif', cuts: [] }} />)).toContain('No cut yet.');
        expect(whatIf).not.toHaveBeenCalled();
    });

    it('says in Plain view where to take a cut from, never an owner signature it does not show nor the command line', async () => {
        const failure = new HostError('whatif', -32000, 'No reference in the dump matches root:Shop.Nothing.', {
            code: 'invalid-arguments',
            message: 'No reference in the dump matches root:Shop.Nothing.',
            hint: 'Take root names, fields and owner signatures from a retained report of this dump (dumpminer retained, or get_retained over MCP).',
        });
        const cuts = ['root:Shop.Nothing'];
        const { text } = await explorer([ask.whatif(cuts)], { whatIf: () => Promise.reject(failure) });
        const plain = text(<HeapView place={{ kind: 'whatif', cuts }} />);
        expect(plain).toContain('No reference in the dump matches root:Shop.Nothing.');
        expect(plain).toContain(CUT_HINT);
        expect(plain).not.toContain('dumpminer retained');
        expect(plain).not.toContain('owner:');
        expect(plain).not.toContain('owners below');
        setExpert(true);
        expect(text(<HeapView place={{ kind: 'whatif', cuts }} />)).toContain(
            "owner: and an owner's signature, as what would still keep the most alive shows it",
        );
    });

    it('says why an address names no object, without an offer to try again', async () => {
        const failure = new HostError('object', -32000, 'No object of the managed heap starts at 0x10.', {
            code: 'unknown-object',
            message: 'No object of the managed heap starts at 0x10.',
            hint: 'Take addresses from a type list, an object view or a root path.',
        });
        const { text } = await explorer([ask.object('0x10')], { object: () => Promise.reject(failure) });
        const shown = text(<HeapView place={{ kind: 'object', address: '0x10', elementOffset: 0 }} />);
        expect(shown).toContain('No object of the managed heap starts at 0x10.');
        expect(shown).toContain('Take addresses from a type list, an object view or a root path.');
        expect(shown).not.toContain('Try again');
    });
});

describe('Reproduction', () => {
    const report = goldenReproduce as unknown as ReproduceReport;

    it('offers to run a thread’s frames again under its exception, and never runs them by itself', async () => {
        const reproduce = vi.fn(() => Promise.resolve(structuredClone(report)));
        const stack = { ...goldenStack, thread: { ...goldenStack.thread, managedThreadId: 5 } };
        const { render } = await explorer([ask.threads(), ask.locks(), ask.stack(5)], { ...GOLDEN, stack, reproduce });
        const shown = textOf(render(<ThreadsView thread={5} />));
        expect(shown).toContain('Run again in a sandbox');
        expect(shown).toContain('This runs your program’s code, in a sandbox that cannot reach the network or your files');
        expect(reproduce).not.toHaveBeenCalled();
    });

    it('says whether the exception came back, from which frame, and each frame’s rerun, arguments and sandbox', () => {
        const markup = renderToStaticMarkup(<Reproduction report={report} />);
        const shown = textOf(markup);
        expect(shown).toContain(
            '2 frames threw DivideByZeroException again with the dump’s state, the outermost frame 1, Program.<>c.<Main>b__0_7: the failure reproduces outside the process. The fixed build no longer throws it.',
        );
        expect(shown).toContain('The dump’s exception: DivideByZeroException, “Attempted to divide by zero.”.');
        expect(shown).toContain('2 frames of your program, the innermost first:');
        expect(shown).toContain(
            'Arguments: this not read from the dump, guessed as 0x7f894dc05028; order not read from the dump, guessed as 0x7f894dc05098 of 2 candidates.',
        );
        expect(shown).toContain('Threw the dump’s exception againWith the fixed build: Returned without throwingFrame 1 ');
        // Where each frame is in its IL, and the tier of its code, are for the expert.
        expect(shown).not.toContain('IL_0023');
        expect(shown).not.toContain('Code compiled once');
        setExpert(true);
        expect(textOf(renderToStaticMarkup(<Reproduction report={report} />))).toContain('At IL_0023. Code compiled once, without tiering, optimized.');
        setExpert(false);
        expect(sandboxWords(report)).toBe(
            'Sandbox: Linux namespaces, with no capabilities; no network, no reading your files, writing only in an empty temporary folder, deleted after, no other processes, the real clock; each rerun up to 20 seconds and 2.0\u00a0GiB of heap. The reruns ran on .NET 11.0.0; the process ran on .NET 11.0.0.',
        );
        expect(programWords(report)).toBe('The program’s assemblies, loaded from: Shop from /app/Shop.dll.');
    });

    it('says plainly why nothing ran where no sandbox can be made, and still shows what the dump holds of each frame', () => {
        const unavailable: ReproduceReport = {
            ...report,
            status: 'failed',
            reasonCode: 'sandbox-unavailable',
            reproduced: false,
            fixConfirmed: null,
            sandbox: { ...report.sandbox, kind: null, unavailable: 'Windows has no sandbox for the reruns yet.' },
            frames: report.frames.map((f) => ({ ...f, outcome: 'not-run', thrown: null, fixed: null, tried: null, reason: null })),
        };
        const markup = renderToStaticMarkup(<Reproduction report={unavailable} />);
        const shown = textOf(markup);
        expect(shown).toContain('No frame was run: Windows has no sandbox for the reruns yet.');
        expect(markup).not.toContain('error');
        expect(shown).not.toContain('Not read');
        expect(shown).toContain('Not run');
        expect(shown).toContain('The reruns would run on .NET 11.0.0; the process ran on .NET 11.0.0.');
    });
});

describe('chainCuts', () => {
    const path = (): RootPath => structuredClone(goldenRoots.roots.items[0]) as unknown as RootPath;

    it("takes the root's name and each field on the chain, once each, and no array element", () => {
        expect(chainCuts(path()).map((c) => c.cut)).toEqual([
            'root:Shop.Pricing.PriceFeed.PriceChanged',
            'field:System.EventHandler<System.Decimal>._helperObject',
            'field:System.EventHandler<System.Decimal>._target',
        ]);
    });

    it('takes no root a cut cannot name, such as a local variable', () => {
        const local = path();
        Object.assign(local, { root: { kind: 'stack', name: 'Shop.Program.Main' } });
        expect(chainCuts(local).map((c) => c.cut)).not.toContain('root:Shop.Program.Main');
    });
});

describe('cutProblem', () => {
    it('takes the three kinds of cut the engine reads', () => {
        expect(cutProblem('root:Shop.Cache.Entries', [])).toBeNull();
        expect(cutProblem(' field:Shop.Tile._image ', [])).toBeNull();
        expect(cutProblem('owner:9a705cb02b2248a7', [])).toBeNull();
    });

    it('says what is wrong with any other text', () => {
        expect(cutProblem('Shop.Cache.Entries', [])).toContain('Start with root:, field: or owner:');
        expect(cutProblem('owner:9a70', [])).toContain('16 hexadecimal digits');
        expect(cutProblem('root:Shop.Cache.Entries', ['root:Shop.Cache.Entries'])).toBe('This cut is already in the list.');
    });
});

describe('ModulesView', () => {
    it('counts the assemblies and native modules, and offers to save their files in a folder typed in a browser', async () => {
        const { text } = await explorer([ask.modules()]);
        const shown = text(<ModulesView module={null} />);
        expect(shown).toContain(
            '4 modules loaded: 2 .NET assemblies and 2 native libraries. The list holds .NET assemblies; the native libraries are in their own list, below it.',
        );
        expect(shown).toContain('/app/Shop.dll');
        // The native libraries, with the version only .NET's own record; the build ID is for the expert.
        expect(shown).toContain('Native librariesThe native code the process loaded, as ELF files: the executable and its .so libraries:');
        // The native libraries come before the save form, which saves the modules of the list above them only.
        expect(shown.indexOf('Native libraries')).toBeLessThan(shown.indexOf("Save the modules' files"));
        expect(shown).toContain('LibraryVersionSizelibcoreclr.so/usr/share/dotnet/shared/Microsoft.NETCore.App/11.0.0/libcoreclr.so11.0.26.530185.4\u00a0MiB');
        expect(shown).toContain('libc.so.6/usr/lib/x86_64-linux-gnu/libc.so.6not read2.1\u00a0MiB');
        expect(shown).not.toContain('2e5299ab22fd653a381ea8fe12c9b89646056681');
        expect(shown).toContain("Save the modules' filesTo read a module's code in a decompiler, save its file.");
        expect(shown).toContain('Full path of a folder on this machine');
        expect(shown).toContain('Save all 2 modules');
        // Where a module was loaded is for the expert; without it the table fits a 400 px window.
        expect(shown).toContain('ModuleKindSize');
        expect(shown).not.toContain('Loaded at');
        expect(shown).not.toContain('clrmodules');
    });

    it('shows what the runtime keeps of each module, as clrmodules -v prints it, in the expert view', async () => {
        const { text } = await explorer([ask.modules()]);
        setExpert(true);
        const shown = text(<ModulesView module={null} />);
        expect(shown).toContain("SizeImageBaseRuntime's sizeLayoutModule addressAssembly address");
        expect(shown).toContain(
            'Shop.dll/app/Shop.dll▸ About its fileIts typesSave its file.NET assembly0x500000x7f3aff7840000x4d350Flat0x7f3a8059be300x55d0c1e981c0',
        );
        expect(shown).toContain('0x11556000x7f3a802600000x1155600Mapped0x7f3a802440000x55d0c1ec3540');
        expect(shown).toContain(
            "Size is what the loader's list in the dump gives for the image at the row's ImageBase; for a module not in that list, it is the runtime's. lm can list a file at another base, with another size, where the file is mapped too;",
        );
        expect(shown).not.toContain('as lm prints it');
        expect(shown).toContain("The runtime's size is clrmodules -v's Size: the file's size for a Flat layout");
        expect(shown).toContain('The same in SOS (dotnet-dump analyze, or WinDbg with !):clrmodules -vlmNative libraries');
        expect(shown).toContain("Size is the span of the library's loadable segments in memory, from its ImageBase, the zero-filled .bss at the end included;");
        expect(shown).toContain('LibraryVersionSizeImageBaseBuild IDlibcoreclr.so');
        expect(shown).toContain('11.0.26.530180x55e9080x7f3a814000002e5299ab22fd653a381ea8fe12c9b89646056681');
    });

    it('says the list holds native DLLs on Windows, where no native library is apart', async () => {
        const report = structuredClone(goldenModules) as unknown as ModuleReport;
        report.nativeLibraries = [];
        const { text } = await explorer([ask.modules()], { ...GOLDEN, modules: report });
        const shown = text(<ModulesView module={null} />);
        expect(shown).toContain('2 modules loaded: 2 .NET assemblies. The list holds .NET assemblies, and on Windows native DLLs too.');
        expect(shown).not.toContain('Native libraries');
    });

    it('finds native libraries by name too, and marks the one gone to', async () => {
        const { text, render, session } = await explorer([ask.modules()]);
        expect(render(<ModulesView module="libc.so.6" />)).toContain(
            '<tr tabindex="-1" class="focused"><th scope="row"><span class="mono">libc.<wbr aria-hidden="true"/>so.<wbr aria-hidden="true"/>6',
        );
        session.kept.set('modules.filter', 'libc.so');
        const shown = text(<ModulesView module={null} />);
        expect(shown).toContain('0 modules of 2, 1 native library of 2.');
        expect(shown).not.toContain('libcoreclr.so/usr');
    });

    it("names a module from the program's folder as such", async () => {
        const report = structuredClone(goldenModules) as unknown as ModuleReport;
        Object.assign(report.dump, { entryAssembly: 'Shop' });
        const shop = report.modules.find((m) => m.name === 'Shop.dll');
        if (shop === undefined) {
            throw new Error('The golden module report changed: it has no Shop.dll.');
        }

        report.modules.push({ ...shop, name: 'Shop.Data.dll', path: '/app/Shop.Data.dll', imageBase: '0x7f3aff800000' });
        const { text } = await explorer([ask.modules()], { ...GOLDEN, modules: report });
        const shown = text(<ModulesView module={null} />);
        expect(shown).toContain('Your program is Shop.dll. Shop.Data.dll ships with it, in the same folder: your own code or a package your program uses.');
        report.modules.push({ ...shop, name: 'System.CommandLine.dll', path: '/app/System.CommandLine.dll', imageBase: '0x7f3aff900000' });
        const more = await explorer([ask.modules()], { ...GOLDEN, modules: report });
        const named = more.text(<ModulesView module={null} />);
        expect(named).toContain(
            "System.CommandLine.dll, in the same folder, is a package from Microsoft: names that begin with System. or Microsoft. are Microsoft's.",
        );
        expect(named).toContain(".NET assembly, a Microsoft package in your program's folder");
        expect(shown).toContain(".NET assembly, in your program's folder");
        expect(shown).toContain('Shop.dll/app/Shop.dll▸ About its fileIts typesSave its fileyour program');
    });

    it('marks the module gone to', async () => {
        const { render } = await explorer([ask.modules()]);
        expect(render(<ModulesView module="Shop.dll" />)).toContain('<tr tabindex="-1" class="focused">');
    });
});

describe('ExploreLeads', () => {
    it('is not shown outside the views of a dump', () => {
        expect(renderToStaticMarkup(<ExploreLeads />)).toBe('');
    });

    it('points at every view of the dump', async () => {
        const { render } = await explorer([]);
        const markup = render(<ExploreLeads />);
        expect(markup.match(/class="go"/g)).toHaveLength(8);
        expect(textOf(markup)).toContain("Every thread's stack, and the locks threads wait for.");
        expect(textOf(markup)).toContain(
            "The async calls in progress, which no thread's stack shows, the work that waits for the thread pool, and the timers.",
        );
        expect(textOf(markup)).toContain('What grows over time, which one dump cannot show: compare this dump with later dumps of the same process.');
    });
});

describe('links from the evidence', () => {
    const evidence = (id: string) => {
        const found = (goldenAnalysis as unknown as AnalysisReport).evidence[id];
        if (found === undefined) {
            throw new Error(`The golden report changed: it has no evidence ${id}.`);
        }

        return found;
    };

    it('are plain text in a report rendered on its own', () => {
        expect(renderToStaticMarkup(<EvidenceBody evidence={evidence('E2')} />)).not.toContain('class="go');
    });

    it("go to the threads, the lock objects and the objects on a root's chain in the views of a dump", async () => {
        const { render, explorer: value } = await explorer([]);
        expect(render(<EvidenceBody evidence={evidence('E2')} />).match(/class="go/g)?.length).toBeGreaterThanOrEqual(4);
        expect(render(<EvidenceBody evidence={evidence('E3')} />)).toContain('class="go mono"');
        expect(value.go).not.toHaveBeenCalled();
    });
});

describe('the palette', () => {
    it('offers nothing of the explorer outside the views of a dump', () => {
        expect(exploreItems(null, vi.fn())).toEqual([]);
        expect(queryItems(null, '0x10', vi.fn())).toEqual([]);
    });

    it('offers its views, and once the user types, the threads, types and modules read so far', async () => {
        const go = vi.fn<(place: Place) => void>();
        const { session } = await explorer([ask.threads(), ask.types(100, ''), ask.modules()]);
        expect(exploreItems(session, go).map((i) => i.group)).toEqual(['View', 'View', 'View', 'View', 'View', 'View', 'View', 'View']);
        expect(queryItems(session, ' ', go)).toEqual([]);
        const items = [...exploreItems(session, go), ...queryItems(session, 's', go)];
        expect(items.map((i) => i.label)).toEqual(
            expect.arrayContaining([
                'Thread 4 (with thread 5) in Ledger.Transfer, in a call to Monitor.Enter',
                'string objects',
                'Shop.dll',
                'What a fix would free',
            ]),
        );
        items.find((i) => i.id === 'thread-4')?.run();
        items.find((i) => i.id === 'type-System.String')?.run();
        items.find((i) => i.id === 'view-whatif')?.run();
        expect(go.mock.calls.map(([place]) => place)).toEqual([threadPlace(4), typePlace('System.String'), whatIfPlace([])]);
    });

    it('opens the object or the method at a typed address, and a typed thread number until the threads are read', async () => {
        const go = vi.fn();
        const { session } = await explorer([]);
        const [object, method] = queryItems(session, ' 0x7F3A29C0B088 ', go);
        expect(object?.label).toBe('Open the object at 0x7f3a29c0b088');
        expect(method?.label).toBe('Open the method whose code is at 0x7f3a29c0b088');
        object?.run();
        method?.run();
        expect(go.mock.calls).toEqual([[objectPlace('0x7f3a29c0b088')], [codePlace('0x7f3a29c0b088')]]);
        expect(queryItems(session, '12', go).map((i) => i.label)[0]).toBe('Thread 12');
        expect(queryItems(session, 'Cache', go).map((i) => i.id)).toEqual([
            'list-exceptions',
            'list-finalizer',
            'list-handles',
            'list-segments',
            'list-strings',
            'list-sync-blocks',
            'list-heap-check',
            'list-queries',
            'list-out-of-memory',
        ]);

        const read = await explorer([ask.threads()]);
        expect(queryItems(read.session, '12', go).map((i) => i.label)).not.toContain('Thread 12');
    });

    it('looks up what an address or a metadata token is, and goes to the view of each thing it is', async () => {
        expect(['0x7F49AC7F7960', ' 0x06000002 ', 'App.dll!0x06000002', 'My App.exe!0x0600000A', '0x12', 'App.dll', 'x0x1234'].map(whatIsValue)).toEqual([
            '0x7f49ac7f7960',
            '0x06000002',
            'App.dll!0x06000002',
            null,
            null,
            null,
            null,
        ]);
        const go = vi.fn<(place: Place) => void>();
        const { session } = await explorer([]);
        // Until the lookup answers: what an address usually is, and that it is being looked up.
        expect(queryItems(session, '0x7f49ac7f7960', go).map((i) => i.label)).toEqual([
            'Open the object at 0x7f49ac7f7960',
            'Open the method whose code is at 0x7f49ac7f7960',
            'Read the memory at 0x7f49ac7f7960',
            'Finding what 0x7f49ac7f7960 is…',
        ]);
        expect(queryItems(session, 'App.dll!0x06000002', go).map((i) => i.label)).toEqual([
            'Open the method or type App.dll!0x06000002',
            'Finding what App.dll!0x06000002 is…',
        ]);
        lookUpQuery(session, '0x7F49AC7F7960');
        lookUpQuery(session, 'Shop');
        await tick();
        expect(session.answer(ask.whatis('0x7f49ac7f7960'))?.status).toBe('done');
        expect(session.answer(ask.whatis('Shop'))).toBeUndefined();

        const items = queryItems(session, ' 0x7F49AC7F7960 ', go);
        expect(items.map((i) => [i.label, i.group])).toEqual([
            [
                "0x7f49ac7f7960: The method descriptor of DumpMiner.Corpus.Scenarios.Banking.Ledger.Transfer(Account, Account, Barrier): the runtime's record of the method.",
                'Code',
            ],
            [
                '0x7f49ac7f7960: In a high frequency loader heap of the application domain 1 (clrhost), where the runtime keeps its data of the types and methods it loaded.',
                'Runtime',
            ],
            ['Read the memory at 0x7f49ac7f7960', 'Memory'],
        ]);
        items.forEach((item) => item.run());
        expect(go.mock.calls.map(([place]) => place)).toEqual([codePlace('0x7f49ac7f7960'), { tab: 'modules', module: null }, memoryPlace('0x7f49ac7f7960')]);

        // Each kind goes to its view; a value nothing of the dump is at says so.
        const meaning = goldenWhatIs.meanings[0];
        const report = (meanings: Record<string, unknown>[]) =>
            ({ ...structuredClone(goldenWhatIs), value: '0x10', meanings: meanings.map((m) => ({ ...meaning, ...m })) }) as never;
        go.mockClear();
        whatIsItems(
            report([
                { kind: 'inside-object', objectAddress: '0x7f00' },
                { kind: 'inside-object', objectAddress: '0x7f00', offset: 20 },
                { kind: 'method-table', methodTable: '0x7f10' },
                { kind: 'metadata-token', member: 'type', module: 'Shop.dll', token: '0x02000004' },
                { kind: 'metadata-token', member: 'field', module: 'Shop.dll', token: '0x04000001', type: 'Shop.Cache' },
                { kind: 'metadata-token', member: 'standalone-signature', module: 'Shop.dll', token: '0x11000002' },
                { kind: 'module-image', module: 'libc.so.6' },
                { kind: 'stack', thread: 7 },
                { kind: 'free' },
            ]),
            go,
        ).forEach((item) => item.run());
        expect(go.mock.calls.map(([place]) => place)).toEqual([
            objectPlace('0x7f00'),
            insidePlace('0x7f00', 20),
            runtimeTypePlace('0x7f10'),
            metadataPlace('Shop.dll!0x02000004'),
            tokenPlace('Shop.dll!0x04000001'),
            tokenPlace('Shop.dll!0x11000002'),
            { tab: 'modules', module: 'libc.so.6' },
            threadPlace(7),
            heapListPlace('segments'),
        ]);
        const nothing = whatIsItems({ ...structuredClone(goldenWhatIs), value: '0x10', meanings: [] } as never, go);
        expect(nothing.map((i) => [i.label, i.group])).toEqual([
            ['Nothing of the dump is at 0x10: no object, method table, method, code, module, stack, GC handle or loader heap is at it.', 'Not in the dump'],
            ['Read the memory at 0x10', 'Memory'],
        ]);
    });
});

describe('TokenView', () => {
    const meaning = goldenWhatIs.meanings[0];
    const report = (value: string, meanings: Record<string, unknown>[], notes: string[] = []) =>
        ({
            ...structuredClone(goldenWhatIs),
            value,
            notes,
            meanings: meanings.map((m) => ({ ...meaning, kind: 'metadata-token', method: null, module: 'Shop.dll', ...m })),
        }) as never;

    it('says what a token names: its signature, locals, string or reference, and in the expert view the bytes', async () => {
        const locals = report('Shop.dll!0x11000002', [
            {
                token: '0x11000002',
                member: 'standalone-signature',
                description: 'The signature of the local variables of 2 methods.',
                signature: '.locals (class Shop.Cart V_0, int32& pinned V_1)',
                blob: '070212081d1008',
                locals: [
                    { index: 0, type: 'class Shop.Cart', pinned: false, byRef: false, bytes: '1208' },
                    { index: 1, type: 'int32&', pinned: true, byRef: true, bytes: '1d1008' },
                ],
            },
        ]);
        let { text } = await explorer([ask.whatis('Shop.dll!0x11000002')], { ...GOLDEN, whatis: locals });
        let shown = text(<ModulesView module={null} token="Shop.dll!0x11000002" />);
        expect(shown).toContain('All modules › Shop.dllThe metadata token 0x11000002A standalone signatureThe signature of the local variables of 2 methods.');
        expect(shown).toContain('.locals ([0] class Shop.Cart V_0,[1] int32& pinned V_1)');
        expect(shown).not.toContain('07 02 12 08');
        setExpert(true);
        shown = text(<ModulesView module={null} token="Shop.dll!0x11000002" />);
        expect(shown).toContain('[0] class Shop.Cart V_0, // 12 08');
        expect(shown).toContain('The signature as the metadata stores it: 07 02 12 08 1d 10 08');
        setExpert(false);

        const reference = report('Shop.dll!0x0a000012', [
            {
                token: '0x0a000012',
                member: 'member-reference',
                description: 'A reference to a method of System.Threading.Monitor, in System.Threading.',
                signature: 'void [System.Threading]System.Threading.Monitor::Exit(object)',
                links: [
                    { role: 'definition', value: 'System.Private.CoreLib.dll!0x06001234', name: 'System.Threading.Monitor.Exit(Object)' },
                    { role: 'forwarded-by', value: 'System.Threading.dll!0x27000010', name: 'System.Threading.Monitor' },
                ],
            },
        ]);
        ({ text } = await explorer([ask.whatis('Shop.dll!0x0a000012')], { ...GOLDEN, whatis: reference }));
        shown = text(<ModulesView module={null} token="Shop.dll!0x0a000012" />);
        expect(shown).toContain('A member reference');
        expect(shown).toContain('void [System.Threading]System.Threading.Monitor::Exit(object)');
        expect(shown).toContain('Defined asSystem.Threading.Monitor.Exit(Object)Forwarded bySystem.Threading.Monitor');

        const literal = report('Shop.dll!0x70000001', [
            { token: '0x70000001', member: 'user-string', description: 'A string literal of 6 characters.', text: 'prices' },
        ]);
        ({ text } = await explorer([ask.whatis('Shop.dll!0x70000001')], { ...GOLDEN, whatis: literal }));
        expect(text(<ModulesView module={null} token="Shop.dll!0x70000001" />)).toContain('A string literalA string literal of 6 characters.prices');

        const none = report('Shop.dll!0x11000099', [], ['Shop.dll has no 0x11000099: no metadata row of its table is at that number.']);
        ({ text } = await explorer([ask.whatis('Shop.dll!0x11000099')], { ...GOLDEN, whatis: none }));
        expect(text(<ModulesView module={null} token="Shop.dll!0x11000099" />)).toContain(
            'Shop.dll has no 0x11000099: no metadata row of its table is at that number.',
        );
        expect(describePlace(tokenPlace('Shop.dll!0x11000002'))).toBe('the metadata token Shop.dll!0x11000002');
    });
});

describe('useCurrentPlace', () => {
    const Where = () => <>{JSON.stringify(useCurrentPlace())}</>;

    it('gives the place on screen, and null outside the views of a dump', () => {
        expect(
            renderToStaticMarkup(
                <PlaceContext value={threadPlace(4)}>
                    <Where />
                </PlaceContext>,
            ),
        ).toBe(JSON.stringify(threadPlace(4)).replace(/"/g, '&quot;'));
        expect(renderToStaticMarkup(<Where />)).toBe('null');
    });
});

describe('CodeView', () => {
    const frame = '0x7f49ac0c4562';
    const method = goldenMethod as MethodReport;

    it("shows a type's C#, naming apart the module the object view found it in", async () => {
        const target = 'Shop.Pricing.dll!Shop.Pricing.PriceWidget';
        const { render } = await explorer([ask.decompile(target)]);
        const markup = render(<CodeView target={target} />);
        expect(markup).toContain(
            '<h3 class="mono code-title">Shop.<wbr aria-hidden="true"/>Pricing.<wbr aria-hidden="true"/>PriceWidget</h3><p class="small mute">In Shop.Pricing.dll</p>',
        );
        expect(textOf(markup)).toContain('Made by ICSharpCode.Decompiler');
        expect(describePlace(codePlace(target))).toBe('the code of PriceWidget');
    });

    it('offers the name the dump has no type of to correct, not to ask for it again', async () => {
        const target = 'Shop.Pricing.PriceWidgt';
        const message = 'No type named Shop.Pricing.PriceWidgt is in the dump.';
        const failure = new HostError('decompile', -32000, message, { code: 'unknown-type', message, hint: 'Give the full name.' });
        const { render } = await explorer([ask.decompile(target)], { decompile: () => Promise.reject(failure) });
        const markup = render(<CodeView target={target} />);
        expect(textOf(markup)).toContain(message);
        expect(textOf(markup)).not.toContain('Try again');
        expect(markup).toContain('Correct the address or the name, or paste another');
        expect(markup).toContain(`value="${target}"`);

        const busy = new HostError('decompile', -32000, 'The engine stopped.', { code: 'engine-exited', message: 'The engine stopped.', hint: null });
        const { render: again } = await explorer([ask.decompile(target)], { decompile: () => Promise.reject(busy) });
        expect(textOf(again(<CodeView target={target} />))).toContain('Try again');
        expect(again(<CodeView target={target} />)).not.toContain('Correct the address');
    });

    it("shows a frame's method, where in it the frame is, and its C# first", async () => {
        const { text } = await explorer([ask.method(frame), ask.decompile('0x7f49ac7f6e90')]);
        const shown = text(<CodeView target={frame} />);
        expect(shown).toContain(method.method?.signature);
        expect(shown).toContain('Compiledby the JIT, while the process ran');
        // Where the frame is, in words: IL offsets and addresses are for the expert.
        expect(shown).toContain('The framein the call to Monitor.Enter.C#');
        expect(shown).not.toMatch(/IL_0019|0x7f49ac0c455c|0x7f49ac0c4562/);
        expect(shown).toMatch(/Native code\d[\d,]* bytes(, and [\d,]+ bytes of rarely run code)?The frame/);
        expect(shown).toContain('Made by ICSharpCode.Decompiler 11.3.0.10298');
        expect(shown).toContain('public static');
        // The IL offset the native code's map gives for the call, when it is not the call's own, is for the expert.
        setExpert(true);
        expect(text(<CodeView target={frame} />)).toContain(
            'The framein the call to System.Threading.Monitor.Enter at IL_0019 in the IL, at 0x7f49ac0c455c in the native code for IL_0016. The stack records 0x7f49ac0c4562: not where the thread is, but where it goes on once the call returns.',
        );
    });

    it('gives ip2md the call a frame waits in, whose source line is the one the stack names, not the return address after it', async () => {
        setExpert(true);
        const { text } = await explorer([ask.method(frame), ask.decompile('0x7f49ac7f6e90')]);
        const shown = text(<CodeView target={frame} />);
        expect(shown).toContain('ip2md 0x7f49ac0c455cdumpmd');
        expect(shown).not.toContain('ip2md 0x7f49ac0c4562');
        expect(shown).not.toContain('where the call returns to, and ip2md');
        // Without the native code the call is not known: the address stays, with what ip2md then gives.
        expect(methodSos('0x1000', '0x2008', false, true)).toEqual({
            commands: ['ip2md 0x2008', 'dumpmd 0x1000', 'dumpil 0x1000'],
            note: 'If the frame waits in a call, its address is where the call returns to, and ip2md can give the source line after the call.',
        });
    });

    it('marks the C# line of the call the frame waits in, the lock statement for the call that takes its lock', async () => {
        const { render, text } = await explorer([ask.method(frame), ask.decompile('0x7f49ac7f6e90')]);
        const markup = render(<CodeView target={frame} />);
        expect(textOf(/<mark class="code-here">([\s\S]*?)<\/mark>/.exec(markup)?.[1] ?? '')).toBe('\t\tlock (to)\n');
        expect(text(<CodeView target={frame} />)).toContain('The marked line makes the call the frame waits in.');
        setExpert(true);
        expect(text(<CodeView target={frame} />)).toContain(
            'The marked line makes the call the frame waits in: the decompiler made it from IL_0019 to the instruction before IL_001e, and the call is at IL_0019.',
        );
        // The code reads the same with its mark.
        expect(textOf(/<pre[^>]*>([\s\S]*?)<\/pre>/.exec(markup)?.[1] ?? '')).toBe(goldenDecompile.code);
    });

    it('names the source line of the threads in the verdict and the drawer, with the way to the C# that marks it', async () => {
        const group = goldenAnalysis.evidence.E1 as Extract<Evidence, { kind: 'thread-group' }>;
        const transfer = {
            ...goldenStack.frames.items[0],
            kind: 'managed',
            name: 'Shop.Ledger.Transfer',
            module: 'Shop.dll',
            instructionPointer: '0x7f00002000',
            source: { file: '/src/Shop/Ledger.cs', line: 28, column: 13 },
        };
        const stack = { ...goldenStack, frames: { ...goldenStack.frames, items: [transfer] } };
        const { render, text } = await explorer([ask.stack(4)], { ...GOLDEN, stack });
        expect(text(<EvidenceBody evidence={group} />)).toContain('At line 28 of Ledger.cs. Read its C#');
        expect(text(<YourLine evidence={group} lead />)).toBe('Where in your code: Ledger.Transfer, line 28 of Ledger.cs. Read its C#');
        expect(render(<YourLine evidence={group} lead />)).toContain('Read its C#');
        setExpert(true);
        expect(text(<YourLine evidence={group} />)).toBe('At line 28 of /src/Shop/Ledger.cs. Read its C#');
        // Without a line from the PDB, it says why, so that a missing line does not read as nothing to show.
        setExpert(false);
        const { text: without } = await explorer([ask.stack(4)], {
            ...GOLDEN,
            stack: { ...stack, frames: { ...stack.frames, items: [{ ...transfer, source: null, sourceNote: 'pdb-not-found' }] } },
        });
        expect(without(<YourLine evidence={group} lead />)).toBe(
            'Where in your code: Ledger.Transfer, with no source line: the PDB of Shop.dll, the symbol file that maps code to source lines, was not found where it was built, next to the module or in the symbol cache. Read its C#',
        );
        expect(without(<EvidenceBody evidence={group} />)).toContain('No source line: the PDB of Shop.dll, the symbol file');
    });

    it('names the methods and fields of the program a finding that is not about threads names, and the handler an event calls', async () => {
        type Finding = AnalysisReport['findings'][number];
        const leak = {
            ...goldenAnalysis.findings[0],
            evidenceIds: ['P1'],
            subjects: [
                { kind: 'type', id: 'Shop.PriceWidget' },
                { kind: 'field', id: 'Shop.PriceFeed.PriceChanged' },
                { kind: 'method', id: 'System.Threading.Monitor.Enter' },
            ],
        } as Finding;
        const steps = [
            { address: '0x7f0000001000', type: 'System.EventHandler<System.Decimal>', field: null },
            { address: '0x7f0000002000', type: 'Shop.PriceWidget', field: '_target' },
        ];
        const report = {
            ...goldenAnalysis,
            evidence: {
                P1: { kind: 'object-path', title: 'path', root: { kind: 'static-field', name: 'Shop.PriceFeed.PriceChanged' }, steps, signature: '1' },
            },
        } as unknown as AnalysisReport;
        const call = {
            index: 0,
            delegate: '0x7f0000001000',
            method: { name: 'Shop.PriceWidget.OnPriceChanged', signature: '', module: 'Shop.dll', metadataToken: '0x06000001', methodDesc: '0x7f0000009000' },
            isStatic: false,
            target: null,
            methodNote: null,
            dynamicMethod: null,
            nativeFunction: null,
        };
        const object = { ...goldenObject, delegate: { invocations: { total: 1, skip: 0, truncated: false, items: [call] } } };
        const { text } = await explorer([ask.object('0x7f0000001000')], { ...GOLDEN, object });
        expect(text(<YourCode report={report} finding={leak} />)).toBe(
            'Where in your code: the field PriceFeed.PriceChanged and the handler PriceWidget.OnPriceChanged it calls.',
        );
        const timer = { ...leak, evidenceIds: [], subjects: [{ kind: 'method', id: 'Shop.Watch+<>c__DisplayClass2_0.<Start>b__1' }] } as Finding;
        expect(text(<YourCode report={report} finding={timer} />)).toBe('Where in your code: a lambda in Watch.Start.');
        // Memory that no .NET code accounts for names no code.
        expect(text(<YourCode report={report} finding={{ ...leak, evidenceIds: [], subjects: [] }} />)).toBe('');
        // A hung async method, with the await its calls wait at.
        const hung = { ...leak, evidenceIds: ['E8'], subjects: [{ kind: 'method', id: 'Shop.Checkout.PayAsync' }] } as Finding;
        expect(text(<YourCode report={goldenAnalysis as unknown as AnalysisReport} finding={hung} />)).toBe(
            'Where in your code: Checkout.PayAsync, waiting at the await on line 41 of Checkout.cs.',
        );
        expect(declaringType('Shop.Cache<System.String>.Get')).toBe('Shop.Cache<System.String>');
        expect(declaringType('Shop.Watch+<>c__DisplayClass2_0.<Start>b__1')).toBe('Shop.Watch');
    });

    it('says why no line is marked when the dump maps the frame to no IL', async () => {
        const unmapped = { ...structuredClone(goldenMethod), ilToNative: [] } as MethodReport;
        const { render, text } = await explorer([ask.method(frame), ask.decompile('0x7f49ac7f6e90')], { ...GOLDEN, method: unmapped });
        expect(render(<CodeView target={frame} />)).not.toContain('<mark');
        expect(text(<CodeView target={frame} />)).toContain('No line is marked: the dump keeps no map from the method’s native code to its IL.');
    });

    it('finds the range of IL that holds an offset, or the nearest before it, and the lines it became', () => {
        const point = (ilOffset: number, endIlOffset: number, line: number, method = '0x06000001') => ({
            method,
            ilOffset,
            endIlOffset,
            line,
            column: 1,
            endLine: line,
            endColumn: 2,
        });
        const points = [point(0, 4, 1), point(6, 9, 2), point(9, 12, 4), point(0, 20, 9, '0x06000002')];
        expect(pointAt(points, '0x06000001', 7)?.line).toBe(2);
        // IL no line holds: the nearest range before it.
        expect(pointAt(points, '0x06000001', 5)?.line).toBe(1);
        expect(pointAt(points, '0x06000001', 30)?.line).toBe(4);
        expect(pointAt(points, '0x06000003', 0)).toBeUndefined();
        expect(linesSpan('a\nbb\nccc', 2, 2)).toEqual({ start: 2, end: 5 });
        expect(linesSpan('a\nbb\nccc', 2, 3)).toEqual({ start: 2, end: 8 });
        expect(linesSpan('a\nbb', 4, 4)).toBeNull();
        const pieces = csharpPieces('lock (to)\n{', []);
        const [before, after] = cutPieces(pieces, 6);
        expect(before.map((piece) => piece.text).join('')).toBe('lock (');
        expect(after.map((piece) => piece.text).join('')).toBe('to)\n{');
    });

    it('colors few things in the C#: the name it defines and its numbers, not its keywords', async () => {
        const { render } = await explorer([ask.method(frame), ask.decompile('0x7f49ac7f6e90')]);
        const markup = render(<CodeView target={frame} />);
        expect(markup).toContain('<span class="code-def">Transfer</span>');
        expect(markup.match(/<span class="code-number">1m<\/span>/g)).toHaveLength(2);
        expect(markup).toContain('public static void ');
        expect(textOf(/<pre[^>]*>([\s\S]*?)<\/pre>/.exec(markup)?.[1] ?? '')).toBe(goldenDecompile.code);
    });

    it('opens the types the C# uses and the methods it calls, keeping the code as it is', async () => {
        const { render } = await explorer([ask.method(frame), ask.decompile('0x7f49ac7f6e90')]);
        const markup = render(<CodeView target={frame} />);
        const code = /<pre[^>]*>([\s\S]*?)<\/pre>/.exec(markup)?.[1] ?? '';
        const named = [...code.matchAll(/<span class="go"[^>]*role="link">([^<]*)<\/span>/g)].map((match) => match[1]);
        expect(named).toEqual(['MethodImpl', 'MethodImplOptions', 'Account', 'Account', 'Barrier', 'SignalAndWait']);
        expect(textOf(code)).toBe(goldenDecompile.code);
        expect(code).toContain('<span class="code-def">Transfer</span>');
    });

    it('lists the assemblies read on this machine: their version, why the module needs each and the types each forwards', async () => {
        const facade = {
            ...goldenDecompile.readOnThisMachine[0],
            name: 'System.Runtime',
            requestedVersion: '11.0.0.0',
            direct: false,
            referencedBy: ['A', 'B', 'C', 'D', 'E'],
            path: '/app/System.Runtime.dll',
            folder: 'module',
        };
        const report = { ...structuredClone(goldenDecompile), readOnThisMachine: [...goldenDecompile.readOnThisMachine, facade] };
        const { text } = await explorer([ask.method(frame), ask.decompile('0x7f49ac7f6e90')], { ...GOLDEN, decompile: report });
        const shown = text(<CodeView target={frame} />);
        expect(shown).toContain('The 3 assemblies read on this machine: where each came from and why the module needs it');
        expect(shown).toContain('11.0.0.0 (the reference asks for 8.0.0.0; the runtime takes this later version for it)');
        expect(shown).toContain('The module references it.');
        expect(shown).toContain('Referenced by A, B, C and 2 others.');
        expect(shown).toContain('11 types, to System.Private.CoreLib');
        expect(shown).toContain('System.Reflection.Emit.AssemblyBuilder lives in System.Private.CoreLib');
        expect(shown).toContain("/app/System.Runtime.dll (the folder of the module's file)");
        // A module the process had loaded needs nothing from this machine, and the list is left out.
        const none = { ...structuredClone(goldenDecompile), readOnThisMachine: [] };
        const { text: again } = await explorer([ask.method(frame), ask.decompile('0x7f49ac7f6e90')], { ...GOLDEN, decompile: none });
        expect(again(<CodeView target={frame} />)).not.toContain('where each came from');
    });

    it('cuts the C# at its links, and leaves out a link that does not fit the code', () => {
        const link = (start: number, length: number, target = 'A!T') => ({ start, length, kind: 'type' as const, target });
        const code = 'new Account(1);';
        const account = link(4, 7);
        expect(csharpPieces(code, [account]).map((piece) => [piece.text, piece.link === account])).toEqual([
            ['new ', false],
            ['Account', true],
            ['(', false],
            ['1', false],
            [');', false],
        ]);
        // Overlapping, empty and out of range links are dropped; the text stays whole.
        const pieces = csharpPieces(code, [link(4, 7), link(6, 3), link(0, 0), link(12, 9)]);
        expect(pieces.map((piece) => piece.text).join('')).toBe(code);
        expect(pieces.filter((piece) => piece.link !== null).map((piece) => piece.text)).toEqual(['Account']);
        // A link that starts inside a word still cuts there.
        expect(csharpPieces('Account', [link(3, 4)]).map((piece) => piece.text)).toEqual(['Acc', 'ount']);
    });

    it('names a method that a link gives by its token, and says why it has C# only', async () => {
        const target = 'System.Private.CoreLib.dll!0x06003b60';
        const item = {
            kind: 'method',
            name: 'System.Threading.Lock.EnterScope',
            module: 'System.Private.CoreLib.dll',
            metadataToken: '0x06003b60',
            method: null,
        };
        const report = { ...structuredClone(goldenDecompile), target, item, links: [] };
        const { text } = await explorer([ask.decompile(target)], { ...GOLDEN, decompile: report });
        const shown = text(<CodeView target={target} />);
        expect(shown).toContain('System.Threading.Lock.EnterScope');
        expect(shown).toContain(
            'In System.Private.CoreLib.dll, by its metadata token 0x06003b60. The runtime in the dump lists no method for it, so there is its C# only, without IL or native code.',
        );
        expect(describePlace(codePlace(target))).toBe('the method 0x06003b60 of System.Private.CoreLib.dll');

        const loaded = { ...report, item: { ...item, method: { ...goldenDecompile.item.method, methodDesc: '0x7f49ac7f7960' } } };
        const { text: again } = await explorer([ask.decompile(target)], { ...GOLDEN, decompile: loaded });
        expect(again(<CodeView target={target} />)).toContain('Its IL and native code: the method at 0x7f49ac7f7960.');
    });

    it('marks the C# of the place that a list of places opens, and says when the decompiler placed none of it', async () => {
        const target = 'DumpMiner.Corpus.dll!0x060004CC';
        const { render, text } = await explorer([ask.decompile(target)]);
        const markup = render(<CodeView target={target} at={0x19} />);
        expect(textOf(/<mark class="code-here">([\s\S]*?)<\/mark>/.exec(markup)?.[1] ?? '')).toBe('\t\tlock (to)\n');
        expect(textOf(markup)).toContain('The marked line is the place you opened.');
        expect(text(<CodeView target={target} />)).not.toContain('marked');
        setExpert(true);
        expect(text(<CodeView target={target} at={0x19} />)).toContain(
            'The marked line is the place you opened: the decompiler made it from IL_0019 to the instruction before IL_001e, and the place is at IL_0019.',
        );

        const unplaced = { ...structuredClone(goldenDecompile), sequencePoints: [] };
        const { text: none } = await explorer([ask.decompile(target)], { ...GOLDEN, decompile: unplaced });
        expect(none(<CodeView target={target} at={0x19} />)).toContain('No line is marked: the decompiler placed none of the IL before the place’s.');
    });

    it("colors the IL by what the engine says each part is, and marks the frame's line in the gutter", async () => {
        const { session, render } = await explorer([ask.method(frame)]);
        session.kept.set('code.show', 'il');
        const markup = render(<CodeView target={frame} />);
        expect(markup).toContain(
            '<tr class="here" data-offset="25"><th scope="row" class="mono"><span class="code-punct">IL_0019</span><span class="tag">The frame</span></th>',
        );
        const il = (opCode: string, operand: string | null, token: string | null = null) => ({ offset: 0, opCode, operand, token, bytes: '00' });
        expect(ilOperandClass(il('ldstr', '"prices"', '0x70000001'))).toBe('code-string');
        expect(ilOperandClass(il('ldc.i4.s', '-3'))).toBe('code-number');
        expect(ilOperandClass(il('ldc.r8', '1.5'))).toBe('code-number');
        expect(ilOperandClass(il('call', '0x0A000012', '0x0A000012'))).toBeNull();
        expect(ilOperandClass(il('br.s', 'IL_001a'))).toBeNull();
        expect(ilOperandClass(il('ldloc.s', 'V_2'))).toBeNull();
        expect(ilOperandClass(il('ret', null))).toBeNull();
    });

    it('lists the IL with its exception handlers, local variables and the blocks each instruction is in', async () => {
        const { session, text } = await explorer([ask.method(frame)]);
        session.kept.set('code.show', 'il');
        const shown = text(<CodeView target={frame} />);
        expect(shown).toContain(
            'IL is what the C# compiler made of the method; .NET compiles it to native code as the program runs. 97 bytes of IL, read from the dump',
        );
        expect(shown).toContain(
            'finally 1: the try block IL_0016 to IL_004a, inside try 2; the finally block IL_004c to IL_0055. A lock statement: it releases the lock on V_2 (Account, a copy of argument 1), taken at IL_0019.',
        );
        expect(shown).toContain(
            'finally 2: the try block IL_0004 to IL_0055; the finally block IL_0056 to IL_005f. A lock statement: it releases the lock on V_0 (Account, a copy of argument 0), taken at IL_0007.',
        );
        expect(shown).toContain(
            'At the frame, the method holds the lock on V_0 (Account, a copy of argument 0), taken at IL_0007, and is taking the lock on V_2 (Account, a copy of argument 1).',
        );
        expect(shown).toContain(
            'As the standalone signature 0x110000d1 declares them:.locals init ([0] class DumpMiner.Corpus.Scenarios.Banking.Account V_0,[1] bool V_1,',
        );
        // The protected blocks open and close in the listing, as IL assembly writes them.
        expect(shown).toContain('IL_0003stloc.1.try {IL_0004ldloc.0');
        expect(shown).toContain('IL_0015stloc.3.try {IL_0016ldloc.2');
        expect(shown).toContain('IL_0019The framecall void [System.Threading]System.Threading.Monitor::Enter(object, bool&)IL_001e');
        expect(shown).toContain('}  // end .tryfinally {IL_004cldloc.3');
        expect(shown).toContain('}  // end handler}  // end .tryfinally {IL_0056ldloc.1');
        expect(shown).toContain('IL_005fendfinally}  // end handlerIL_0060ret');
        expect(shown).not.toContain('Method body header');
    });

    it('shows the method body and its clauses as stored, and links each token, in the expert view', async () => {
        const { session, text, render } = await explorer([ask.method(frame)]);
        session.kept.set('code.show', 'il');
        setExpert(true);
        const shown = text(<CodeView target={frame} />);
        expect(shown).toContain('Method body headerFormatFat, 12 bytes: 1b 30 03 00 61 00 00 00 d1 00 00 11');
        expect(shown).toContain('Flags0x001b: FatFormat (0x3), MoreSects (0x8), InitLocals (0x10)Size0x0003: 12 bytes of header');
        expect(shown).toContain('MaxStack0x0003CodeSize0x00000061: 97 bytes of ILLocalVarSigTok0x110000d1');
        expect(shown).toContain('As the method body stores them, in the small form, 12 bytes each, after the code and aligned to 4 bytes:');
        expect(shown).toContain('finally 10x00020x00160x360x004c0x0a0x0000000002 00 16 00 36 4c 00 0a 00 00 00 00');
        expect(shown).toContain('The signature as the metadata stores it: 07 04 12 83 54 02 12 83 54 02');
        expect(shown).toContain('[0] class DumpMiner.Corpus.Scenarios.Banking.Account V_0, // 12 83 54');
        const markup = render(<CodeView target={frame} />);
        expect(markup).toMatch(/LocalVarSigTok<\/dt><dd><span class="go mono"[^>]*role="link">0x110000d1</);
        expect(markup).toMatch(/<th scope="col">Offset<\/th><th scope="col">Bytes<\/th><th scope="col">Instruction<\/th><th scope="col">Token<\/th>/);
        expect(shown).toContain('IL_0019The frame28 1d 02 00 0acall void [System.Threading]System.Threading.Monitor::Enter(object, bool&)0x0a00021d');
        expect(markup).toMatch(
            /Monitor::<wbr aria-hidden="true"\/>Exit\(<wbr aria-hidden="true"\/>object\)<\/span><\/span><\/td><td class="mono small"><span class="go mono"[^>]*role="link">0x0a00021e</,
        );
    });

    it('says when a profiler gave the method its IL, marks what the runtime meets in it, and offers the IL the module defines', async () => {
        const rewritten = structuredClone(goldenMethod) as MethodReport;
        if (rewritten.il === null) {
            throw new Error('The golden method has IL.');
        }

        rewritten.moduleIL = { ...structuredClone(rewritten.il), origin: 'module' };
        rewritten.il = { ...rewritten.il, origin: 'profiler' };
        rewritten.ilCheck = {
            problems: [
                {
                    offset: 0x19,
                    effect: 'rejected',
                    code: 'StackUnderflow',
                    message: 'The instruction takes more values than the evaluation stack holds.',
                    found: null,
                    expected: null,
                    token: null,
                    exception: 'System.InvalidProgramException',
                },
                {
                    offset: null,
                    effect: 'unverifiable',
                    code: 'InitLocals',
                    message: 'Locals start at zero.',
                    found: null,
                    expected: null,
                    token: null,
                    exception: null,
                },
            ],
            limits: null,
        };
        const { session, text } = await explorer([ask.method(frame)], { ...GOLDEN, method: rewritten });
        session.kept.set('code.show', 'il');
        const shown = text(<CodeView target={frame} />);
        expect(shown).toContain(
            'A profiler gave the method this IL while the program ran, in place of the IL its module defines: the runtime compiles this IL. 97 bytes',
        );
        expect(shown).toContain('Show the IL the module defines');
        expect(shown).toContain('The runtime meets 1 problem:');
        expect(shown).toContain(
            'IL_0019Refuses to compile the method: InvalidProgramExceptionThe instruction takes more values than the evaluation stack holds.',
        );
        expect(shown).toContain('1 place is only unverifiable');
        expect(shown).toContain('IL_0019The frameRejectedcall void');

        // The golden method runs its module's IL, which the check finds nothing wrong with.
        const { session: plain, text: plainText } = await explorer([ask.method(frame)]);
        plain.kept.set('code.show', 'il');
        const unchanged = plainText(<CodeView target={frame} />);
        expect(unchanged).toContain('The runtime meets no problem in it.');
        expect(unchanged).not.toContain('Show the IL the module defines');
    });

    it('opens a method on its IL when there is no C# to read, until the user picks a tab', async () => {
        const failed = { ...structuredClone(goldenDecompile), status: 'failed', reasonCode: 'image-not-found', code: null, notes: ['No file.'] };
        const { session, text } = await explorer([ask.method(frame), ask.decompile('0x7f49ac7f6e90')], { ...GOLDEN, decompile: failed });
        expect(text(<CodeView target={frame} />)).toContain('IL is what the C# compiler made of the method');
        session.kept.set('code.show', 'csharp');
        expect(text(<CodeView target={frame} />)).toContain('No C# on this machine.');
    });

    it('opens a method a profiler gave IL of its own on that IL, says its C# is not what runs, and links the method its frame calls', async () => {
        const rewritten = structuredClone(goldenMethod) as MethodReport;
        if (rewritten.il === null) {
            throw new Error('The golden method has IL.');
        }

        rewritten.moduleIL = { ...structuredClone(rewritten.il), origin: 'module' };
        rewritten.il = { ...rewritten.il, origin: 'rejit', rejitId: 3 };
        const { render, text } = await explorer([ask.method(frame)], { ...GOLDEN, method: rewritten });
        const shown = text(<CodeView target={frame} />);
        expect(shown).toContain('A profiler gave this method IL of its own while the program ran. The C# is the method as it was built');
        expect(shown).toContain('A profiler had the runtime compile the method again from this IL (ReJIT version 3)');
        expect(render(<CodeView target={frame} />)).toMatch(/in the call to <span class="go mono"[^>]*role="link">/);

        // A ReJIT version the profiler gave no IL of its own compiles the module's, which its C# shows.
        const own = structuredClone(goldenMethod) as MethodReport;
        own.il = own.il === null ? null : { ...own.il, origin: 'rejit', rejitId: 2, originNote: 'The profiler gave ReJIT version 2 no IL of its own.' };
        const { text: ownText } = await explorer([ask.method(frame)], { ...GOLDEN, method: own });
        expect(ownText(<CodeView target={frame} />)).not.toContain('A profiler gave this method IL of its own');
    });

    it('marks the native code by the IL it was made for, and names what each call reaches', async () => {
        const { session, text } = await explorer([ask.method(frame)]);
        session.kept.set('code.show', 'native');
        const shown = text(<CodeView target={frame} />);
        expect(shown).toContain('98 x64 instructions');
        expect(shown).toContain('Prolog: sets up the frame0x7f49ac0c44f0push rbp');
        expect(shown).toContain('Monitor.Enter');
        expect(shown).toContain('0x7f49ac0c455cThe framecall qword ptr [0x7f49ac2aeaa8]');
    });

    it('lists the versions of the code, its parts, and its handlers as compiled, with the ones the frame is in', async () => {
        const { session, text } = await explorer([ask.method(frame)]);
        session.kept.set('code.show', 'jit');
        const shown = text(<CodeView target={frame} />);
        expect(shown).toContain('tier 0, the quick first compilation0x7f49ac0c44f0411 bytesthe runtime calls this version now; the frame runs this version');
        expect(shown).toContain('Prolog0x7f49ac0c44f00x7f49ac0c452048 bytes');
        expect(shown).toContain(
            'finally 1: protects the code from 0x7f49ac0c4554 up to 0x7f49ac0c45c0; its finally block runs from 0x7f49ac0c4650 up to 0x7f49ac0c4668. Compiled from the IL’s finally 1.The frame is in its protected code',
        );
        expect(shown).not.toContain('The GC information');
        setExpert(true);
        const expert = text(<CodeView target={frame} />);
        expect(expert).toContain('The GC information is at 0x7f49ac4b2e18');
        expect(expert).toContain('The address the stack records for the frame, 0x7f49ac0c4562, is a safe point.15 safe points and 0 interruptible ranges');
        expect(expert).toContain('Safe points: 0x7f49ac0c453b, 0x7f49ac0c4547');
        expect(shown).toContain('The local variables, with their types and their signature’s token, are in the IL tab.');
    });

    it('says whether the runtime can stop the code where the stack records the frame for a garbage collection, or why that is not read', async () => {
        const stops = { safePoints: ['0x7f49ac0c4562'], interruptibleRanges: [{ start: '0x7f49ac0c4600', end: '0x7f49ac0c4620' }] };
        expect(stopWords(stops, null, false)).toBe('');
        expect(stopWords(stops, '0x7f49ac0c4562', true)).toBe('The address the stack records for the frame, 0x7f49ac0c4562, is a safe point.');
        expect(stopWords(stops, '0x7f49ac0c4610', false)).toBe(
            'The address the stack records for the frame, 0x7f49ac0c4610, is in a range compiled to be interruptible.',
        );
        // The end of a range is the byte after it.
        expect(stopWords(stops, '0x7f49ac0c4620', false)).toBe(
            'The address the stack records for the frame, 0x7f49ac0c4620, is neither a safe point nor in an interruptible range: a garbage collection never stops the code there, and what the runtime reports this frame holds may be wrong.',
        );
        // A frame that waits in a call the compiler lists no safe point for is reported by the slots no tracking covers.
        expect(stopWords({ ...stops, interruptibleRanges: [] }, '0x7f49ac0c4610', true)).toBe(
            'The address the stack records for the frame, 0x7f49ac0c4610, where the call it waits in returns, is no safe point: the compiler lists only the calls across which a register or a slot it tracks holds a reference, and for the others the runtime reports the slots it does not track.',
        );
        const unread = structuredClone(method);
        const header = unread.codeHeader;
        expect(header).not.toBeNull();
        if (header !== null) {
            header.stopPoints = null;
            header.stopPointsNote = 'DumpMiner reads the GC information of x64 and Arm64 code, and this is X86 code.';
        }
        const { session, text } = await explorer([ask.method(frame)], { ...GOLDEN, method: unread });
        session.kept.set('code.show', 'jit');
        setExpert(true);
        const shown = text(<CodeView target={frame} />);
        expect(shown).toContain('Where it can stop the code is not read: DumpMiner reads the GC information of x64 and Arm64 code, and this is X86 code.');
        expect(shown).not.toContain('safe points and');
    });

    it('says a fault compiled from an IL finally runs it for an exception only', async () => {
        const copied = structuredClone(method);
        const first = copied.nativeExceptionClauses?.[0];
        expect(first?.ilClause).toBe(0);
        expect(copied.il?.exceptionClauses[0]?.kind).toBe('finally');
        if (first !== undefined) {
            first.kind = 'fault';
        }

        const { session, text } = await explorer([ask.method(frame)], { ...GOLDEN, method: copied });
        session.kept.set('code.show', 'jit');
        expect(text(<CodeView target={frame} />)).toContain(
            'Compiled from the IL’s finally 1. The JIT compiler copied that finally into every way out of the protected code, so this clause runs it for an exception only.',
        );
    });

    it('draws the blocks of the clauses as IL assembly does, and reads the stored header and clauses', () => {
        const il = method.il;
        expect(il).not.toBeNull();
        const clauses = il?.exceptionClauses ?? [];
        const blocks = ilBlocks(clauses);
        expect(blocks.map((b) => [b.kind, b.start, b.end, b.clauses])).toEqual([
            ['try', 4, 86, [1]],
            ['try', 22, 76, [0]],
            ['handler', 76, 86, [0]],
            ['handler', 86, 96, [1]],
        ]);
        const lines = ilLines(il?.instructions ?? [], blocks);
        const words = lines.map(
            (l) => `${'  '.repeat(l.depth)}${l.kind === 'instruction' ? ilLabel(l.instruction.offset) : l.kind === 'open' ? l.block.open : l.block.close}`,
        );
        expect(words.slice(0, 6)).toEqual(['IL_0000', 'IL_0001', 'IL_0002', 'IL_0003', '.try {', '  IL_0004']);
        expect(words).toContain('  .try {');
        expect(words).toContain('    IL_0019');
        expect(words.slice(-9, -6)).toEqual(['}  // end .try', 'finally {', '  IL_0056']);
        expect(words.slice(-3)).toEqual(['  IL_005f', '}  // end handler', 'IL_0060']);
        // A listing cut short leaves open the blocks that go on past it.
        expect(ilLines(il?.instructions ?? [], blocks, 10).filter((l) => l.kind === 'close')).toHaveLength(0);

        // Two catches of one protected block share it; a filter opens its own block before its handler.
        const clause = (kind: 'catch' | 'filter', handlerOffset: number, filterOffset: number | null = null) => ({
            flags: kind === 'catch' ? 0 : 1,
            classToken: kind === 'catch' ? '0x01000001' : null,
            fat: false,
            bytes: '',
            kind,
            tryOffset: 0,
            tryLength: 10,
            handlerOffset,
            handlerLength: 5,
            catchType: kind === 'catch' ? '[System.Runtime]System.Exception' : null,
            filterOffset,
        });
        expect(ilBlocks([clause('catch', 10), clause('filter', 20, 15)]).map((b) => [b.open, b.start, b.end, b.clauses])).toEqual([
            ['.try {', 0, 10, [0, 1]],
            ['catch [System.Runtime]System.Exception {', 10, 15, [0]],
            ['filter {', 15, 20, [1]],
            ['{  // handler', 20, 25, [1]],
        ]);

        const header = il?.header ?? { format: 'tiny', bytes: '56', flags: null };
        expect(headerFields(header).map((f) => `${f.name} ${storedHex(f)}`)).toEqual([
            'Flags 0x001b',
            'Size 0x0003',
            'MaxStack 0x0003',
            'CodeSize 0x00000061',
            'LocalVarSigTok 0x110000d1',
        ]);
        expect(headerFields({ format: 'tiny', bytes: '56', flags: null }).map((f) => `${f.name} ${storedHex(f)}`)).toEqual(['Flags 0x2', 'CodeSize 0x15']);
        expect(clauseFields(clauses[0] ?? clause('catch', 0)).map(storedHex)).toEqual(['0x0002', '0x0016', '0x36', '0x004c', '0x0a', '0x00000000']);
        const fat = { ...clause('catch', 10), fat: true, bytes: '000000000000000010000000100000000500000001000001' };
        expect(clauseFields(fat).map((f) => `${f.name} ${storedHex(f)}`)).toEqual([
            'Flags 0x00000000',
            'TryOffset 0x00000000',
            'TryLength 0x00000010',
            'HandlerOffset 0x00000010',
            'HandlerLength 0x00000005',
            'ClassToken 0x01000001',
        ]);
    });

    it('names a prolog or epilog of a handler by its handler', () => {
        const part = (kind: 'prolog' | 'epilog', start: string, end: string) => ({ ilOffset: null, kind, start, end });
        const report: MethodReport = {
            ...structuredClone(method),
            ilToNative: [
                part('prolog', '0x7f49ac0c44f0', '0x7f49ac0c4520'),
                part('epilog', '0x7f49ac0c4640', '0x7f49ac0c4650'),
                part('prolog', '0x7f49ac0c4650', '0x7f49ac0c4651'),
                part('epilog', '0x7f49ac0c4667', '0x7f49ac0c4668'),
            ],
        };
        expect(partsOf(report).map((p) => p.name)).toEqual(['Prolog', 'Epilog', 'Prolog of finally 1', 'Epilog of finally 1']);
    });

    it('says why the runtime’s records of the code are missing', async () => {
        const note = 'DumpMiner reads these records through the runtime’s data access library, which it does not use for this dump.';
        const missing = {
            ...structuredClone(method),
            codeHeader: null,
            codeHeaderNote: note,
            codeVersions: null,
            codeVersionsNote: note,
            nativeExceptionClauses: null,
            nativeExceptionClausesNote: note,
        };
        const { session, text } = await explorer([ask.method(frame)], { ...GOLDEN, method: missing });
        session.kept.set('code.show', 'jit');
        // The versions and the handlers say it; the expert view also says it where the GC information would be.
        expect(text(<CodeView target={frame} />).split(note)).toHaveLength(3);
        setExpert(true);
        const shown = text(<CodeView target={frame} />);
        expect(shown.split(note)).toHaveLength(4);
        expect(shown).not.toContain('The GC information');
    });

    it('says why the code is not the one a frame runs, and why its native code is not marked by IL', async () => {
        const other = {
            ...structuredClone(method),
            codeNote: 'The address is in another version of the method’s code.',
            ilToNative: [],
            ilToNativeNote: 'The IL-to-native map describes another version of the code.',
        };
        const { session, text } = await explorer([ask.method(frame)], { ...GOLDEN, method: other });
        session.kept.set('code.show', 'native');
        const shown = text(<CodeView target={frame} />);
        expect(shown).toContain('The address is in another version of the method’s code.');
        expect(shown).toContain('The IL-to-native map describes another version of the code.');
        expect(shown).not.toContain('Each part is marked with the IL it was made for.');
    });

    it("says once why there is no C#, points at the IL, and where to put the module's file when a file could help", async () => {
        const target = 'Shop.Pricing.dll!Shop.Pricing.PriceWidget';
        const missing = (note: string) => ({ ...structuredClone(goldenDecompile), status: 'failed', reasonCode: 'image-not-found', code: null, notes: [note] });
        const modules = structuredClone(goldenModules);
        const module = goldenDecompile.item.module;
        const entry = modules.modules.find((m) => m.name === 'Shop.dll');
        if (entry !== undefined) {
            entry.name = module;
        }
        const lacking = 'The dump lacks part of the module’s image, and no file of the same build of the module was found on this machine.';
        let { text } = await explorer([ask.decompile(target), ask.modules()], { ...GOLDEN, decompile: missing(lacking), modules });
        let shown = text(<CodeView target={target} />);
        expect(shown).toContain(`No C# on this machine.${lacking}`);
        expect(shown).toContain(`To see the C#, put the same build of ${module} at /app/Shop.dll, or in DumpMiner's symbol cache, and open the dump again.`);
        expect(shown).not.toContain("neither the dump nor this machine holds the module's file");

        const generated = 'The module was generated at run time (Reflection.Emit), so the dump holds no image of it.';
        ({ text } = await explorer([ask.decompile(target)], { ...GOLDEN, decompile: missing(generated) }));
        shown = text(<CodeView target={target} />);
        expect(shown).toContain(generated);
        expect(shown).not.toContain('To see the C#');
    });

    it('finds the part of the code an address is in, and the blocks of an IL offset', () => {
        expect(mappingAt(method.ilToNative, '0x7f49ac0c44f0')?.kind).toBe('prolog');
        expect(mappingAt(method.ilToNative, frame)?.ilOffset).toBe(30);
        expect(mappingAt(method.ilToNative, '0x1')).toBeUndefined();
        expect(ilLabel(255)).toBe('IL_00ff');
        expect(callBefore(method.disassembly?.instructions ?? [], frame)?.address).toBe('0x7f49ac0c455c');
        expect(callBefore(method.disassembly?.instructions ?? [], '0x7f49ac0c455c')).toBeUndefined();
        const il = method.il?.instructions ?? [];
        expect(ilCallIn(il, method.ilToNative, 22, 'System.Threading.Monitor.Enter')?.offset).toBe(0x19);
        expect(ilCallIn(il, method.ilToNative, 22, null)?.offset).toBe(0x19);
        expect(ilCallIn(il, method.ilToNative, 30, 'System.Decimal.op_Subtraction')?.offset).toBe(0x2a);
        expect(ilCallIn(il, method.ilToNative, 30, null)).toBeUndefined();
        const parts = withParts(method.disassembly?.instructions ?? [], method.ilToNative);
        expect(parts.filter((p) => p.part !== undefined).length).toBeGreaterThan(5);
        expect(parts[1]?.part).toBeUndefined();
    });
});

describe('MetadataView', () => {
    const module = 'DumpMiner.Corpus.dll';
    const target = `${module}!DumpMiner.Corpus.Scenarios.Banking.Ledger`;

    /** The golden module report made into the report of one type, as the engine answers `Module.dll!Type`. */
    function typeReport(): MetadataReport {
        const report = structuredClone(goldenMetadata) as unknown as MetadataReport;
        const attribute = { type: 'System.Runtime.CompilerServices.NullableContextAttribute', arguments: '1' };
        return {
            ...report,
            target,
            item: { kind: 'type', name: 'DumpMiner.Corpus.Scenarios.Banking.Ledger', module, metadataToken: '0x02000011', method: null },
            module: null,
            references: null,
            types: null,
            type: {
                token: '0x02000011',
                name: 'DumpMiner.Corpus.Scenarios.Banking.Ledger',
                kind: 'class',
                declaration: 'internal sealed class Ledger',
                baseType: 'System.Object',
                interfaces: [],
                attributes: [attribute],
                layout: { kind: 'auto', packing: 0, size: 0 },
                methodTable: '0x7f49ac7f6e90',
                members: {
                    total: 4,
                    skip: 0,
                    truncated: false,
                    fields: [
                        { token: '0x04000020', name: '_gate', declaration: 'private readonly object _gate', constant: null, offset: null, attributes: [] },
                    ],
                    methods: [
                        {
                            token: '0x06000040',
                            name: 'Transfer',
                            declaration: 'public static void Transfer(Account from, Account to, decimal amount)',
                            rva: '0x2050',
                            attributes: [],
                            methodDesc: '0x7f49ac7f6f00',
                            compiled: true,
                        },
                        {
                            token: '0x06000041',
                            name: 'Audit',
                            declaration: 'private void Audit()',
                            rva: '0x2090',
                            attributes: [],
                            methodDesc: '0x7f49ac7f6f18',
                            compiled: false,
                        },
                    ],
                    properties: [],
                    events: [],
                    nestedTypes: [{ token: '0x02000012', name: 'DumpMiner.Corpus.Scenarios.Banking.Ledger+Entry' }],
                },
            },
        };
    }

    it("lists a module's identity, references and types, a page at a time, each type a link to its members", async () => {
        const { render } = await explorer([ask.metadata(module)]);
        const markup = render(<ModulesView module={module} metadata={module} />);
        const shown = textOf(markup);
        expect(shown).toContain('DumpMiner.Corpus.dll: what it defines and references');
        expect(shown).toContain("Read from the module's file on this machine, the same build.");
        expect(shown).toContain('AssemblyDumpMiner.Corpus, Version=2.0.0.0, Culture=neutral, PublicKeyToken=null');
        expect(shown).toContain('5 assembly attributes');
        expect(shown).toContain('References 6 assemblies');
        expect(shown).toContain('392 types in metadata order.');
        expect(shown).toContain('<>z__ReadOnlyArray`1: System.Objectclass1 field, 32 methods, 11 propertiesyes');
        expect(shown).toContain('Types 1 to 2 of 392.');
        expect(shown).not.toContain('MVID');
        expect(markup.match(/class="go mono"/g)?.length).toBeGreaterThanOrEqual(2);
    });

    it("shows a type's declaration and members, and opens a compiled method's native code and any other's C#", async () => {
        const report = typeReport();
        const { text } = await explorer([ask.metadata(target)], { ...GOLDEN, metadata: report });
        const shown = text(<ModulesView module={module} metadata={target} />);
        expect(shown).toContain('All modules › DumpMiner.Corpus.dll');
        expect(shown).toContain('internal sealed class Ledger');
        expect(shown).toContain('[System.Runtime.CompilerServices.NullableContextAttribute(1)]');
        expect(shown).toContain('Loaded by the runtimeyes · What the runtime keeps of it · Its live objects');
        expect(shown).not.toContain('Kindclass');
        expect(shown).toContain('Fields (1)A field opens the code that sets and uses it; a constant has none.private readonly object _gate');
        expect(shown).toContain('public static void Transfer(Account from, Account to, decimal amount) · compiled');
        expect(shown).toContain('private void Audit() · not compiled');
        expect(shown).toContain('Nested types (1)DumpMiner.Corpus.Scenarios.Banking.Ledger+Entry');
        const [transfer, audit] = report.type?.members.methods ?? [];
        expect(transfer && methodCodeTarget(module, transfer)).toBe('0x7f49ac7f6f00');
        expect(audit && methodCodeTarget(module, audit)).toBe(`${module}!0x06000041`);
        setExpert(true);
        const expert = text(<ModulesView module={module} metadata={target} />);
        expect(expert).toContain('method table 0x7f49ac7f6e90');
        expect(expert).toContain('MethodDesc 0x7f49ac7f6f00');
        expect(expert).toContain('dumpmt -md 0x7f49ac7f6e90');
    });

    it('names its places, and counts members in words', () => {
        expect(metadataPlace(module)).toEqual({ tab: 'modules', module, metadata: module });
        expect(moduleOf(target)).toBe(module);
        expect(describePlace(metadataPlace(module))).toBe('the types of DumpMiner.Corpus.dll');
        expect(describePlace(metadataPlace(target))).toBe('the members of Ledger');
        const entry = (goldenMetadata as unknown as MetadataReport).types?.items[0];
        expect(entry && memberCounts(entry)).toBe('no members');
    });

    it('gives each .NET module a link to its types', async () => {
        const { render } = await explorer([ask.modules()]);
        expect(textOf(render(<ModulesView module={null} />))).toContain('Its types');
    });
});

describe('RuntimeView', () => {
    it('prints what the runtime keeps of a type: its method table, statics with their values per thread, and its slots', async () => {
        const { text } = await explorer([ask.runtime('0x7F29A5ED3650')]);
        const shown = text(<RuntimeTypeView methodTable="0x7f29a5ed3650" />);
        expect(shown).toContain('What the runtime keeps of System.Threading.Thread');
        expect(shown).toContain("EEClassnot given: the runtime's data access library gives no EEClass address from .NET 9");
        expect(shown).toContain('Base typeSystem.Runtime.ConstrainedExecution.CriticalFinalizerObjectModuleSystem.Private.CoreLib.dll');
        expect(shown).toContain("Fields12 instance (its base types' included), 3 static, 1 thread-static");
        expect(shown).toContain('OptimalMaxSpinWaitsPerSpinIterationSystem.Int320s_asyncLocalPrincipala referencenull');
        expect(shown).toContain('t_currentThreada referencethread 10x7f1d0dc0c6f0 System.Threading.Thread');
        expect(shown).toContain('2System.Object.Equals(System.Object)precompiled (ReadyToRun)');
        expect(shown).not.toContain('dumpmt');
        expect(describePlace(runtimeTypePlace('0x7F29A5ED3650'))).toBe('the method table 0x7f29a5ed3650');

        setExpert(true);
        const expert = text(<RuntimeTypeView methodTable="0x7f29a5ed3650" />);
        expect(expert).toContain('dumpmt -md 0x7f29a5ed3650');
        expect(expert).toContain('dumpclass 0x7f29a5ed3650');
        expect(expert).toContain('CriticalFinalizerObject · parent method table 0x7f29a5ed2028');
        // Reached from a method table's address, the expert view names what it opened.
        expect(expert).toContain('Method table of System.Threading.Thread');
        expect(expert).not.toContain('What the runtime keeps of');
        expect(expert).toContain('· BaseSize 0x58');
        expect(expert).toContain('Metadata sayssealed · Class Attributes 0x00100101');
        expect(shown).not.toContain('BaseSize');
    });

    it('lists the domains with their loader heaps by kind, and the heaps of JIT-compiled code', async () => {
        const heap = (kind: string, address: string, size: number, inDumpBytes: number) => ({ kind, address, size, inDumpBytes });
        const report = {
            ...structuredClone(goldenRuntime),
            type: null,
            domains: [
                {
                    kind: 'application',
                    address: '0x555bf7a2c4a0',
                    id: 1,
                    name: 'clrhost',
                    loaderAllocator: '0x555bf7a2c4f0',
                    modules: 16,
                    sharesHeaps: false,
                    heaps: [
                        heap('low-frequency', '0x7f29a4c60000', 65536, 4096),
                        heap('low-frequency', '0x7f29a4c70000', 65536, 8192),
                        heap('stub', '0x7f29a4c80000', 4096, 4096),
                    ],
                },
            ],
            codeManagers: [{ address: '0x555bf7a2e260', heaps: [heap('code', '0x7f29a5000000', 262144, 98304)] }],
        };
        const { text } = await explorer([ask.runtime()], { ...GOLDEN, runtime: report });
        const shown = text(<Domains />);
        expect(shown).toContain('Application domain 1 (clrhost): 16 modules');
        expect(shown).toContain(
            'Low-frequency heap: data the runtime reads rarely once a type is loaded, such as EEClasses and field descriptors2128.0\u00a0KiB12.0\u00a0KiB',
        );
        expect(shown).toContain('All of them3132.0\u00a0KiB16.0\u00a0KiB');
        expect(shown).toContain("The JIT compiler's codeKindHeapsReservedIn the dumpCode heap: the JIT compiler's code1256.0\u00a0KiB96.0\u00a0KiB");

        // Folded in the plain view, which is for anyone; open in the expert view.
        const { render } = await explorer([ask.runtime()], { ...GOLDEN, runtime: report });
        expect(render(<Domains />)).toContain('<details><summary>Show the domains and their loader heaps</summary>');
        setExpert(true);
        expect(render(<Domains />)).not.toContain('<details><summary>Show the domains');
        // Exact, as eeheap -loader prints them, which calls what the dump holds their Size.
        expect(text(<Domains />)).toContain('All of them3135,16816,384');
        expect(text(<Domains />)).toContain("KindHeapsReservedIn the dump (eeheap -loader's Size)");
    });

    it('offers to compare an object with the objects opened, those of its type first, and with the other objects of its type', async () => {
        const opened = (address: string, type: string) => ({
            ...structuredClone(goldenObject),
            target: { ...structuredClone(goldenObject.target), address, type },
        });
        const types: Record<string, string> = { '0x10': 'Shop.Cart', '0x20': 'Shop.Order', '0x30': 'Shop.Cart' };
        const answers = { ...GOLDEN, object: ({ address }: { address: string }) => Promise.resolve(opened(address, types[address] ?? '')) };
        const { render, session } = await explorer([ask.object('0x20'), ask.object('0x30'), ask.object('0x10')], answers);
        expect(session.openedObjects().map((o) => o.address)).toEqual(['0x10', '0x30', '0x20']);
        const markup = render(<CompareWith address="0x10" type="Shop.Cart" />);
        expect(textOf(markup)).toContain('Objects you opened0x30 Cart0x20 Order');
        expect(markup).toContain('title="Shop.Order"');
        expect(textOf(markup)).toContain('List the other objects of its type');
        expect(textOf(markup)).toContain('Or paste the address of an object from elsewhere');

        const type = goldenObjects.type;
        const first = goldenObjects.objects.items[0]?.address ?? '';
        const listed = await explorer([ask.objects(type, 0)]);
        const shown = listed.text(<CompareWith address={first} type={type} />);
        expect(shown).toContain(`Other objects of type ${csharpName(type)}`);
        expect(shown).not.toContain(`${first} `);
        expect(shown).toContain('Find one by its address');
    });
});

describe('CodeView', () => {
    it('offers the methods opened and the method each stack was running, before one is opened', async () => {
        const { text } = await explorer([ask.method('0x7f49ac0c4560'), ask.threads()]);
        const shown = text(<CodeView target={null} />);
        expect(shown).toContain(`Methods you opened${goldenMethod.method.name}`);
        const group = goldenThreads.groups.find((g) => g.frames.some((f) => f.kind === 'managed'));
        const frame = group?.frames.find((f) => f.kind === 'managed');
        expect(shown).toContain(`What the threads were running${frame?.name ?? ''} ${group?.title ?? ''}`);
        expect(shown).toContain("Or paste a method's address, or a type's full name for the type's C#");
    });
});

describe('UsagesView', () => {
    const target = 'Shop.dll!0x04000012';

    it('names the member and what reads it, then lists the places of each kind, with one pager for them all', async () => {
        const { render } = await explorer([ask.usages(target, 0)]);
        const shown = textOf(render(<UsagesView target={target} skip={0} />));
        expect(shown).toContain('Account.OwnerA field of type Customer, defined in Shop.dll. 17 methods read it. The type that has it');
        expect(shown).toContain('Code that sets it: 2 places');
        expect(shown).toContain('Code that uses it without a check for null in the same method: 2 of 14 places');
        expect(shown).toContain('Places of each kind 1 to 2 of 14.');
        expect(shown).not.toContain('List every place');
    });

    it('says when it is still at work, and offers to correct a name that no member has', async () => {
        const message = 'There is no member Ownr.';
        const refused = new HostError('usages', -32000, message, { code: 'unknown-type', message, hint: null });
        const { text } = await explorer([ask.usages('Shop.Account.Ownr', 0)], { ...GOLDEN, usages: () => Promise.reject(refused) });
        const shown = text(<UsagesView target="Shop.Account.Ownr" skip={0} />);
        expect(shown).toContain('There is no member Ownr.');
        expect(shown).toContain('Correct the name, or give another');
        expect(text(<UsagesView target="Shop.Account.Other" skip={0} />)).toContain('Searching the code of the program’s modules');
    });

    it('lists a method of each parameter list by itself, with the way to its code and none to a type', async () => {
        const [owner] = goldenUsages.members;
        const find = { ...owner, member: 'Shop.Bank.Find', kind: 'method', metadataToken: '0x06000050', sets: null, creations: null, countReaders: 1 };
        const members = [
            { ...find, parameters: ['int'] },
            { ...find, parameters: ['string', 'bool'], metadataToken: '0x06000051' },
        ];
        const { text } = await explorer([ask.usages('Shop.Bank.Find', 0)], { ...GOLDEN, usages: { ...goldenUsages, members } });
        const shown = text(<UsagesView target="Shop.Bank.Find" skip={0} />);
        expect(shown).toContain('Bank.Find(int)A method that returns Customer, defined in Shop.dll. 1 method calls it. Its code');
        expect(shown).toContain('Bank.Find(string, bool)');
        expect(shown).not.toContain('Code that sets it');
        expect(shown).not.toContain('The type that has it');
    });
});
