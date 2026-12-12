import type { ReactNode } from 'react';
import { renderToStaticMarkup } from 'react-dom/server';
import { afterEach, describe, expect, it, vi } from 'vitest';
import goldenLocks from '../../../tests/golden/0.2/lock-report.json';
import goldenModules from '../../../tests/golden/0.2/module-report.json';
import goldenObject from '../../../tests/golden/0.2/object-report.json';
import goldenObjects from '../../../tests/golden/0.2/object-list-report.json';
import goldenRoots from '../../../tests/golden/0.2/root-path-report.json';
import goldenThreads from '../../../tests/golden/0.2/thread-report.json';
import goldenTypes from '../../../tests/golden/0.2/type-report.json';
import goldenWhatIf from '../../../tests/golden/0.2/whatif-report.json';
import goldenAnalysis from '../../../tests/golden/0.2/analysis-report.json';
import goldenMethod from '../../../tests/golden/0.2/method-report.json';
import goldenDecompile from '../../../tests/golden/0.2/decompile-report.json';
import { setExpert } from '../app/expert';
import { HostError, type HostClient } from '../host/client';
import type { AnalysisReport, MethodReport, ModuleReport, RootPath } from '../host/protocol';
import { EvidenceBody } from '../report/Evidence';
import { ExploreContext, PlaceContext, useCurrentPlace, type Explorer } from './context';
import { ask, ExploreSession, type Query } from './explore-session';
import { HeapView } from './HeapView';
import { ExploreLeads } from './Leads';
import { ModulesView } from './ModulesView';
import { chainCuts } from './chains';
import { exploreItems, queryItems } from './palette';
import { objectPlace, threadPlace, typePlace, whatIfPlace, type Place } from './places';
import { ThreadsView } from './ThreadsView';
import { cutProblem } from './WhatIfView';
import { blocksAt, CodeView, ilLabel, mappingAt, withParts } from './CodeView';

const tick = () => new Promise((resolve) => setTimeout(resolve, 0));

const textOf = (markup: string): string =>
    markup
        .replace(/<[^>]*>/g, '')
        .replace(/&lt;/g, '<')
        .replace(/&gt;/g, '>')
        .replace(/&quot;/g, '"')
        .replace(/&#x27;/g, "'")
        .replace(/&amp;/g, '&');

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
        const markup = render(<ThreadsView thread={null} />);
        expect(textOf(markup)).toContain('2 threads wait for a lock. Threads 4, 5 wait for each other in a cycle: a deadlock, so none of them can go on.');
        expect(markup).toContain('<tr class="growing"><th scope="row">');
        expect(textOf(markup)).toContain('0x7f3a2c01e100 Banking.Account · lock statement (Monitor)54');
        expect(textOf(markup)).toContain('0x7f3a2c01e0a8 Banking.Account · lock statement (Monitor)45');
    });

    it('groups the threads by stack, and opens every group when there are few', async () => {
        const { render } = await explorer([ask.threads(), ask.locks()]);
        const markup = render(<ThreadsView thread={null} />);
        expect(textOf(markup)).toContain('5 live .NET threads, in 3 groups: the threads of a group have the same stack.');
        expect(markup.match(/<details open="">/g)).toHaveLength(3);
        expect(textOf(markup)).toContain('Threads 4, 5');
        expect(textOf(markup)).toContain(
            '2 threads in Ledger.Transfer, in a call to Monitor.Enter In the deadlockAt the top of the stack: System.Threading.WaitSubsystem+ThreadWaitInfo.Wait.',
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

    it('adds OS thread IDs, stack signatures and SOS in the expert view', async () => {
        const { text } = await explorer([ask.threads(), ask.locks()]);
        expect(text(<ThreadsView thread={null} />)).not.toContain('clrstack');
        setExpert(true);
        const shown = text(<ThreadsView thread={null} />);
        expect(shown).toContain('(OS 0x');
        expect(shown).toContain('Stack signature');
        expect(shown).toContain('clrstack -all');
        expect(shown).toContain('syncblk');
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
        expect(textOf(markup)).toContain('The heap holds 126.5 KiB in 888 live objects of 282 types.');
        expect(textOf(markup)).toContain('The 3 with the most bytes, of 282.');
        expect(markup).toContain('<span class="go mono" data-rac="" tabindex="0" data-react-aria-pressable="true" role="link">System.String</span>');
        expect(textOf(markup)).toContain('System.String24051.0 KiB');
        expect(textOf(markup)).toContain('Show 100 types');
    });

    it("lists a type's objects a page at a time", async () => {
        const { render } = await explorer([ask.objects('Shop.CacheEntry', 0)]);
        const markup = render(<HeapView place={{ kind: 'objects', type: 'Shop.CacheEntry', skip: 0 }} />);
        expect(textOf(markup)).toContain('96 live objects, 4.5 KiB in all, each counted by its own size.');
        expect(textOf(markup)).toContain('0x7f3a1c02d6e848 bytesgeneration 2');
        expect(textOf(markup)).toContain('Objects 1 to 3 of 96');
    });

    it("shows an object's fields, each reference a link, and waits to be asked before it searches for roots", async () => {
        const { render } = await explorer([ask.object('0x7f3a29c0b088')]);
        const markup = render(<HeapView place={{ kind: 'object', address: '0x7f3a29c0b088', elementOffset: 0 }} />);
        const text = textOf(markup);
        expect(text).toContain('PriceWidget at 0x7f3a29c0b088');
        expect(text).toContain('_buffer');
        expect(text).toContain('0x7f3a29c0b0b0 System.Byte[]');
        expect(text).toContain('LastPrice._flagsSystem.Int320');
        expect(text).toContain('Find what keeps it alive');
        expect(text).not.toContain('One root reaches it');
    });

    it('once a search has run, shows the chains of references from each root, with the fixes it could take', async () => {
        const { render } = await explorer([ask.object('0x7f3a29c0b088'), ask.roots('0x7f3a29c0b088')]);
        const text = textOf(render(<HeapView place={{ kind: 'object', address: '0x7f3a29c0b088', elementOffset: 0 }} />));
        expect(text).toContain('One root reaches it. For each, the shortest chain of references from the root to it:');
        expect(text).toContain('PriceFeed.PriceChanged');
        expect(text).toContain('._target → Pricing.PriceWidget 0x7f3a29c0b088');
        expect(text).toContain('What would be freed if the static field Shop.Pricing.PriceFeed.PriceChanged let go');
        expect(text).toContain('What would be freed if every System.EventHandler<System.Decimal> let go of its _target');
    });

    it('measures what a fix would free, and names what each cut matched', async () => {
        const cuts = ['owner:092af16a80b750c4'];
        const { render } = await explorer([ask.whatif(cuts)]);
        const text = textOf(render(<HeapView place={{ kind: 'whatif', cuts }} />));
        expect(text).toContain('owner:092af16a80b750c4 · 1 reference');
        expect(text).toContain('9.7 MiB in 18,003 objects would be freed: the live heap would go from 9.8 MiB to 73.5 KiB.');
        expect(text).toContain('What would be freed');
    });

    it('asks nothing for what a fix would free until there is a cut', async () => {
        const whatIf = vi.fn();
        const { text } = await explorer([], { whatIf });
        expect(text(<HeapView place={{ kind: 'whatif', cuts: [] }} />)).toContain('No cut yet.');
        expect(whatIf).not.toHaveBeenCalled();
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
    it('counts the assemblies and native modules, and gives the command that saves their files, quoting a path with a space', async () => {
        const { text } = await explorer([ask.modules()], GOLDEN, 'C:\\dumps\\my shop.dmp');
        const shown = text(<ModulesView module={null} />);
        expect(shown).toContain('2 modules loaded: 2 .NET assemblies. The list holds .NET assemblies, and on Windows native DLLs too.');
        expect(shown).toContain('/app/Shop.dll');
        expect(shown).toContain('dumpminer modules "C:\\dumps\\my shop.dmp" --extract <folder>');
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
        expect(shown).toContain(".NET assembly, in your program's folder");
        expect(shown).toContain('Shop.dll/app/Shop.dllyour program');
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
        expect(markup.match(/class="go"/g)).toHaveLength(4);
        expect(textOf(markup)).toContain("Every thread's stack, and the locks threads wait for.");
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
        expect(exploreItems(session, go).map((i) => i.group)).toEqual(['View', 'View', 'View', 'View']);
        expect(queryItems(session, ' ', go)).toEqual([]);
        const items = [...exploreItems(session, go), ...queryItems(session, 's', go)];
        expect(items.map((i) => i.label)).toEqual(
            expect.arrayContaining([
                'Thread 4: 2 threads in Ledger.Transfer, in a call to Monitor.Enter',
                'System.String objects',
                'Shop.dll',
                'What a fix would free',
            ]),
        );
        items.find((i) => i.id === 'thread-4')?.run();
        items.find((i) => i.id === 'type-System.String')?.run();
        items.find((i) => i.id === 'view-whatif')?.run();
        expect(go.mock.calls.map(([place]) => place)).toEqual([threadPlace(4), typePlace('System.String'), whatIfPlace([])]);
    });

    it('opens the object at a typed address, and a typed thread number until the threads are read', async () => {
        const go = vi.fn();
        const { session } = await explorer([]);
        const [object] = queryItems(session, ' 0x7F3A29C0B088 ', go);
        expect(object?.label).toBe('Open the object at 0x7f3a29c0b088');
        object?.run();
        expect(go).toHaveBeenCalledWith(objectPlace('0x7f3a29c0b088'));
        expect(queryItems(session, '12', go).map((i) => i.label)).toEqual(['Thread 12']);
        expect(queryItems(session, 'Cache', go)).toEqual([]);

        const read = await explorer([ask.threads()]);
        expect(queryItems(read.session, '12', go).map((i) => i.label)).not.toContain('Thread 12');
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

    it("shows a frame's method, where in it the frame is, and its C# first", async () => {
        const { text } = await explorer([ask.method(frame), ask.decompile('0x7f49ac7f6e90')]);
        const shown = text(<CodeView target={frame} />);
        expect(shown).toContain(method.method?.signature);
        expect(shown).toContain('Compiledby the JIT, while the process ran');
        expect(shown).toContain('The frameat 0x7f49ac0c4562, in the code for IL_001e');
        expect(shown).toContain('Made by ICSharpCode.Decompiler 11.3.0.10298');
        expect(shown).toContain('public static');
    });

    it('lists the IL with its exception handlers, local variables and the blocks each instruction is in', async () => {
        const { session, text } = await explorer([ask.method(frame)]);
        session.kept.set('code.show', 'il');
        const shown = text(<CodeView target={frame} />);
        expect(shown).toContain('97 bytes of IL, read from the dump');
        expect(shown).toContain('finally 1: protects IL_0016 to IL_004b, handled at IL_004c to IL_0055.');
        expect(shown).toContain('V_0 class DumpMiner.Corpus.Scenarios.Banking.Account');
        expect(shown).toContain('IL_001eThe frameldarg.0try 1, try 2');
    });

    it('marks the native code by the IL it was made for, and names what each call reaches', async () => {
        const { session, text } = await explorer([ask.method(frame)]);
        session.kept.set('code.show', 'native');
        const shown = text(<CodeView target={frame} />);
        expect(shown).toContain('98 x64 instructions');
        expect(shown).toContain('Prolog: sets up the frame0x7f49ac0c44f0push rbp');
        expect(shown).toContain('Monitor.Enter');
        expect(shown).toContain('0x7f49ac0c4562The frame');
    });

    it('finds the part of the code an address is in, and the blocks of an IL offset', () => {
        expect(mappingAt(method.ilToNative, '0x7f49ac0c44f0')?.kind).toBe('prolog');
        expect(mappingAt(method.ilToNative, frame)?.ilOffset).toBe(30);
        expect(mappingAt(method.ilToNative, '0x1')).toBeUndefined();
        const clauses = method.il?.exceptionClauses ?? [];
        expect(blocksAt(clauses, 0)).toBe('');
        expect(blocksAt(clauses, 30)).toBe('try 1, try 2');
        expect(blocksAt(clauses, 86)).toBe('finally 2');
        expect(ilLabel(255)).toBe('IL_00ff');
        const parts = withParts(method.disassembly?.instructions ?? [], method.ilToNative);
        expect(parts.filter((p) => p.part !== undefined).length).toBeGreaterThan(5);
        expect(parts[1]?.part).toBeUndefined();
    });

    it("asks for a method's address or a type's name before one is opened", async () => {
        const { text } = await explorer([]);
        expect(text(<CodeView target={null} />)).toContain("A method's address, or a type's full name");
    });
});
