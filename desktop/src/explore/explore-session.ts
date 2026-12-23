import { HostError, type HostClient } from '../host/client';
import type {
    DecompileReport,
    ExceptionListReport,
    FieldListReport,
    FinalizerQueueReport,
    Generation,
    HandleReport,
    HeapQueryGroup,
    HeapQueryReport,
    HeapVerificationReport,
    Liveness,
    LockReport,
    MemberUsageReport,
    MemoryReadReport,
    MemoryUnit,
    MetadataReport,
    MethodReport,
    ModuleReport,
    ObjectComparison,
    ObjectListReport,
    ObjectReport,
    OutOfMemoryReport,
    QueryCatalog,
    ReferrerReport,
    ReproduceReport,
    RootPathReport,
    RuntimeReport,
    SegmentReport,
    StackReport,
    StringReport,
    SyncBlockReport,
    ThreadReport,
    TypeReport,
    WhatIfReport,
    WhatIsReport,
    ThreadPoolReport,
    TimerReport,
    AsyncReport,
} from '../host/protocol';

/**
 * A request of the explorer on the open dump. Each is built by one of the functions of `ask`, so that the same request
 * always has the same key.
 */
export type Query =
    | { readonly method: 'threads' }
    | { readonly method: 'locks' }
    | { readonly method: 'stack'; readonly thread: number; readonly top: number }
    | { readonly method: 'modules' }
    | { readonly method: 'module-image'; readonly imageBase: string }
    | {
          readonly method: 'types';
          readonly top: number;
          readonly nameContains: string;
          readonly liveness: Liveness;
          readonly generation: Generation | null;
          readonly byMethodTable: boolean;
      }
    | {
          readonly method: 'objects';
          readonly type: string;
          readonly skip: number;
          readonly liveness: Liveness;
          readonly generation: Generation | null;
          readonly methodTable: string | null;
      }
    | { readonly method: 'object'; readonly address: string; readonly elementOffset: number; readonly maxTextLength: number; readonly retained: boolean }
    | { readonly method: 'compare'; readonly left: string; readonly right: string; readonly elementOffset: number }
    | { readonly method: 'roots'; readonly address: string; readonly maxPaths: number }
    | { readonly method: 'referrers'; readonly address: string; readonly top: number }
    | { readonly method: 'whatif'; readonly cuts: readonly string[] }
    | { readonly method: 'method'; readonly address: string }
    | { readonly method: 'decompile'; readonly target: string }
    | { readonly method: 'metadata'; readonly target: string; readonly name: string; readonly skip: number }
    | { readonly method: 'usages'; readonly target: string; readonly skip: number }
    | { readonly method: 'exceptions'; readonly skip: number }
    | { readonly method: 'finalizer'; readonly skip: number }
    | { readonly method: 'handles'; readonly skip: number }
    | { readonly method: 'segments' }
    | { readonly method: 'strings'; readonly liveness: Liveness; readonly skip: number }
    | { readonly method: 'syncBlocks'; readonly heldOnly: boolean; readonly skip: number }
    | { readonly method: 'verifyHeap'; readonly skip: number }
    | { readonly method: 'outOfMemory' }
    | { readonly method: 'runtime'; readonly type: string | null }
    | { readonly method: 'whatis'; readonly value: string }
    | { readonly method: 'read-memory'; readonly address: string; readonly length: number; readonly unit: MemoryUnit }
    | { readonly method: 'threadpool'; readonly skip: number }
    | { readonly method: 'timers'; readonly skip: number }
    | { readonly method: 'async'; readonly skip: number; readonly tasks: boolean }
    | { readonly method: 'queries' }
    | {
          readonly method: 'readyQuery';
          readonly ready: string;
          readonly set: readonly string[];
          readonly group: HeapQueryGroup | null;
          readonly skip: number;
      }
    | { readonly method: 'fields'; readonly type: string; readonly derived: boolean; readonly path: string | null };

interface Results {
    threads: ThreadReport;
    locks: LockReport;
    stack: StackReport;
    modules: ModuleReport;
    'module-image': ModuleReport;
    types: TypeReport;
    objects: ObjectListReport;
    object: ObjectReport;
    compare: ObjectComparison;
    roots: RootPathReport;
    referrers: ReferrerReport;
    whatif: WhatIfReport;
    method: MethodReport;
    decompile: DecompileReport;
    metadata: MetadataReport;
    usages: MemberUsageReport;
    exceptions: ExceptionListReport;
    finalizer: FinalizerQueueReport;
    handles: HandleReport;
    segments: SegmentReport;
    strings: StringReport;
    syncBlocks: SyncBlockReport;
    verifyHeap: HeapVerificationReport;
    outOfMemory: OutOfMemoryReport;
    runtime: RuntimeReport;
    whatis: WhatIsReport;
    'read-memory': MemoryReadReport;
    threadpool: ThreadPoolReport;
    timers: TimerReport;
    async: AsyncReport;
    queries: QueryCatalog;
    readyQuery: HeapQueryReport;
    fields: FieldListReport;
}

export type ResultOf<Q extends Query> = Results[Q['method']];

/** How many objects of a type, elements of an array, and entries of the heap's other lists one page lists. */
export const PAGE = 100;

/** How many characters of a string the object view reads before the user asks for all of it. */
export const TEXT_PREVIEW = 1024;

/** How many frames of a thread's stack the threads view lists before the user asks for all of them. */
export const STACK_PREVIEW = 100;

/** How many roots of an object the object view lists before the user asks for all of them. */
export const ROOT_PREVIEW = 10;

/** How many of an object's referrers, and of the objects it references, a graph draws before the user asks for more. */
export const GRAPH_STEP = 20;

type QueryOf<M extends Query['method']> = Extract<Query, { method: M }>;

/** Which of the heap's objects a list counts: the live ones, the dead ones or all, of the whole heap or one part of it. */
export interface HeapFilter {
    readonly liveness: Liveness;
    readonly generation: Generation | null;
}

/** The live objects of the whole heap, which the heap's lists count unless the user picks others. */
export const LIVE: HeapFilter = { liveness: 'live', generation: null };

export const ask = {
    threads: (): QueryOf<'threads'> => ({ method: 'threads' }),
    locks: (): QueryOf<'locks'> => ({ method: 'locks' }),
    stack: (thread: number, top = STACK_PREVIEW): QueryOf<'stack'> => ({ method: 'stack', thread, top }),
    modules: (): QueryOf<'modules'> => ({ method: 'modules' }),
    /** What the file of the module loaded at `imageBase` says about itself: the report lists that module and its image. */
    'module-image': (imageBase: string): QueryOf<'module-image'> => ({ method: 'module-image', imageBase }),
    types: (top: number, nameContains: string, filter: HeapFilter = LIVE, byMethodTable = false): QueryOf<'types'> => ({
        method: 'types',
        top,
        nameContains: nameContains.trim(),
        liveness: filter.liveness,
        generation: filter.generation,
        byMethodTable,
    }),
    /** The objects of a type, or with `methodTable` of that one method table of the type. */
    objects: (type: string, skip: number, filter: HeapFilter = LIVE, methodTable: string | null = null): QueryOf<'objects'> => ({
        method: 'objects',
        type,
        skip,
        liveness: filter.liveness,
        generation: filter.generation,
        methodTable: methodTable === null ? null : methodTable.toLowerCase(),
    }),
    object: (address: string, elementOffset = 0, maxTextLength = TEXT_PREVIEW, retained = false): QueryOf<'object'> => ({
        method: 'object',
        address,
        elementOffset,
        maxTextLength,
        retained,
    }),
    compare: (left: string, right: string, elementOffset = 0): QueryOf<'compare'> => ({
        method: 'compare',
        left: left.toLowerCase(),
        right: right.toLowerCase(),
        elementOffset,
    }),
    roots: (address: string, maxPaths = ROOT_PREVIEW): QueryOf<'roots'> => ({ method: 'roots', address, maxPaths }),
    referrers: (address: string, top = GRAPH_STEP): QueryOf<'referrers'> => ({ method: 'referrers', address, top }),
    whatif: (cuts: readonly string[]): QueryOf<'whatif'> => ({ method: 'whatif', cuts }),
    method: (address: string): QueryOf<'method'> => ({ method: 'method', address: address.toLowerCase() }),
    decompile: (target: string): QueryOf<'decompile'> => ({ method: 'decompile', target }),
    metadata: (target: string, name = '', skip = 0): QueryOf<'metadata'> => ({ method: 'metadata', target, name: name.trim(), skip }),
    /** A page of each kind of place in the code that sets or uses a member: `Module.dll!0x04000012`, or as the user typed it. */
    usages: (target: string, skip = 0): QueryOf<'usages'> => ({ method: 'usages', target: target.trim(), skip }),
    exceptions: (skip: number): QueryOf<'exceptions'> => ({ method: 'exceptions', skip }),
    finalizer: (skip: number): QueryOf<'finalizer'> => ({ method: 'finalizer', skip }),
    handles: (skip: number): QueryOf<'handles'> => ({ method: 'handles', skip }),
    segments: (): QueryOf<'segments'> => ({ method: 'segments' }),
    strings: (liveness: Liveness, skip: number): QueryOf<'strings'> => ({ method: 'strings', liveness, skip }),
    syncBlocks: (heldOnly: boolean, skip: number): QueryOf<'syncBlocks'> => ({ method: 'syncBlocks', heldOnly, skip }),
    verifyHeap: (skip: number): QueryOf<'verifyHeap'> => ({ method: 'verifyHeap', skip }),
    outOfMemory: (): QueryOf<'outOfMemory'> => ({ method: 'outOfMemory' }),
    /** The domains and their loader heaps, or with a method table what the runtime keeps of that type. */
    runtime: (type: string | null = null): QueryOf<'runtime'> => ({ method: 'runtime', type: type === null ? null : type.toLowerCase() }),
    /** What an address or a metadata token is, as typed: `0x…`, or a module's file name, `!` and a token. */
    whatis: (value: string): QueryOf<'whatis'> => ({ method: 'whatis', value: value.trim() }),
    /** A range of memory, as bytes, words, double or quad words, or pointers with what each points to. */
    'read-memory': (address: string, length: number, unit: MemoryUnit): QueryOf<'read-memory'> => ({
        method: 'read-memory',
        address: address.toLowerCase(),
        length,
        unit,
    }),
    /** The thread pool's counters and threads, and a page of its queued work items. */
    threadpool: (skip = 0): QueryOf<'threadpool'> => ({ method: 'threadpool', skip }),
    /** A page of the timers in the timer queues. */
    timers: (skip = 0): QueryOf<'timers'> => ({ method: 'timers', skip }),
    /** A page of the chains of async calls; `tasks` adds the chains with no async method, as `dumpasync --tasks` does. */
    async: (skip = 0, tasks = false): QueryOf<'async'> => ({ method: 'async', skip, tasks }),
    /** The heap queries that come with DumpMiner, and what to fill in. */
    queries: (): QueryOf<'queries'> => ({ method: 'queries' }),
    /** A page of the answer to one of them, with its parameters as `name=value`, or of the objects of one group of the answer. */
    readyQuery: (ready: string, set: readonly string[], skip = 0, group: HeapQueryGroup | null = null): QueryOf<'readyQuery'> => ({
        method: 'readyQuery',
        ready,
        set,
        group,
        skip,
    }),
    /** What a query can read of a type's objects, or with a path of the objects that field of theirs references. */
    fields: (type: string, derived: boolean, path: string | null = null): QueryOf<'fields'> => ({ method: 'fields', type, derived, path }),
} as const satisfies { [M in Query['method']]: (...args: never[]) => QueryOf<M> };

/** The answer to a query, a new object on every change. */
export type Answer<T> =
    | { readonly status: 'running' }
    | { readonly status: 'done'; readonly result: T }
    | { readonly status: 'failed'; readonly message: string; readonly hint: string | null; readonly code: string | null }
    | { readonly status: 'stopped' };

const key = (query: Query): string => JSON.stringify(query);

/** A filter as the engine takes it: what is the default left out. */
const filterParams = ({ liveness, generation }: HeapFilter): { liveness?: Liveness; generation?: Generation } => ({
    ...(liveness === 'live' ? {} : { liveness }),
    ...(generation === null ? {} : { generation }),
});

/**
 * The explorer's requests on one open dump. Each query is asked once and its answer kept, since the dump does not
 * change: going back to a view shows it at once. A request can be stopped and asked again.
 */
export class ExploreSession {
    readonly #client: HostClient;
    readonly #handle: string;
    readonly #listeners = new Set<() => void>();
    readonly #answers = new Map<string, Answer<unknown>>();
    readonly #running = new Map<string, AbortController>();
    #searchedRoots = false;
    #measuredRetained = false;
    #closed = false;

    /** What the views were left with, such as the text of a filter, which they show again when the user comes back. */
    readonly kept = new Map<string, unknown>();

    constructor(client: HostClient, handle: string) {
        this.#client = client;
        this.#handle = handle;
    }

    readonly subscribe = (listener: () => void): (() => void) => {
        this.#listeners.add(listener);
        return () => {
            this.#listeners.delete(listener);
        };
    };

    /** The answer to a query so far; undefined before it is asked. */
    answer<Q extends Query>(query: Q): Answer<ResultOf<Q>> | undefined {
        return this.#answers.get(key(query)) as Answer<ResultOf<Q>> | undefined;
    }

    /** The objects the explorer has read on this dump, each once, the last one opened first. */
    openedObjects(): { readonly address: string; readonly type: string }[] {
        return this.#opened('object', (report) => (report.target === null ? null : [report.target.address, report.target.type])).map(([address, type]) => ({
            address,
            type,
        }));
    }

    /** The methods the explorer has read on this dump, each once, the last one opened first. */
    openedMethods(): { readonly address: string; readonly name: string }[] {
        return this.#opened('method', (report) => (report.method === null ? null : [report.address, report.method.name])).map(([address, name]) => ({
            address,
            name,
        }));
    }

    #opened<M extends Query['method']>(method: M, read: (result: Results[M]) => readonly [string, string] | null): [string, string][] {
        const opened = new Map<string, string>();
        for (const [asked, answer] of this.#answers) {
            if ((JSON.parse(asked) as Query).method === method && answer.status === 'done') {
                const entry = read(answer.result as Results[M]);
                if (entry !== null) {
                    opened.delete(entry[0]);
                    opened.set(entry[0], entry[1]);
                }
            }
        }

        return [...opened].reverse();
    }

    /**
     * Whether a search for an object's roots has completed: the engine then has the heap's reference graph, so further
     * searches are quick and the object view searches without being asked.
     */
    get searchedRoots(): boolean {
        return this.#searchedRoots;
    }

    /**
     * Whether an object's retained size was measured: the engine then has the heap's dominator tree, so further
     * measurements are quick and the object view measures without being asked.
     */
    get measuredRetained(): boolean {
        return this.#measuredRetained;
    }

    /** Asks a query unless it was asked already. */
    ask(query: Query): void {
        if (this.#closed || this.#answers.has(key(query))) {
            return;
        }

        void this.#run(query);
    }

    /** Asks a query again, after it failed or was stopped. */
    again(query: Query): void {
        const answer = this.#answers.get(key(query));
        if (answer?.status === 'failed' || answer?.status === 'stopped') {
            this.#answers.delete(key(query));
            this.ask(query);
        }
    }

    /** Stops a query that runs; it can be asked again. */
    stop(query: Query): void {
        this.#running.get(key(query))?.abort();
    }

    /** Stops every query: the dump is being closed. */
    close(): void {
        this.#closed = true;
        for (const controller of this.#running.values()) {
            controller.abort();
        }
    }

    async #run(query: Query): Promise<void> {
        const id = key(query);
        const controller = new AbortController();
        this.#running.set(id, controller);
        this.#set(id, { status: 'running' });
        try {
            const result = await this.#request(query, controller.signal);
            if (query.method === 'roots' || query.method === 'referrers') {
                this.#searchedRoots = true;
            } else if (query.method === 'object' && query.retained) {
                this.#measuredRetained = true;
            }

            this.#set(id, { status: 'done', result });
        } catch (error) {
            if (controller.signal.aborted) {
                this.#set(id, { status: 'stopped' });
            } else if (error instanceof HostError) {
                this.#set(id, { status: 'failed', message: error.message, hint: error.detail?.hint ?? null, code: error.errorCode });
            } else {
                this.#set(id, { status: 'failed', message: error instanceof Error ? error.message : String(error), hint: null, code: null });
            }
        } finally {
            this.#running.delete(id);
        }
    }

    #request(query: Query, signal: AbortSignal): Promise<unknown> {
        const handle = this.#handle;
        switch (query.method) {
            case 'threads':
                return this.#client.threads({ handle }, signal);
            case 'locks':
                return this.#client.locks({ handle }, signal);
            case 'stack':
                return this.#client.stack({ handle, thread: query.thread, top: query.top }, signal);
            case 'modules':
                return this.#client.modules({ handle }, signal);
            case 'module-image':
                return this.#client.modules({ handle, imageBases: [query.imageBase], image: true }, signal);
            case 'types':
                return this.#client.types(
                    {
                        handle,
                        top: query.top,
                        ...(query.nameContains === '' ? {} : { nameContains: query.nameContains }),
                        ...filterParams(query),
                        ...(query.byMethodTable ? { byMethodTable: true } : {}),
                    },
                    signal,
                );
            case 'objects':
                return this.#client.objects(
                    {
                        handle,
                        ...(query.methodTable === null ? { type: query.type } : { methodTable: query.methodTable }),
                        ...filterParams(query),
                        skip: query.skip,
                        top: PAGE,
                    },
                    signal,
                );
            case 'object':
                return this.#client.object(
                    {
                        handle,
                        address: query.address,
                        elementOffset: query.elementOffset,
                        maxElements: PAGE,
                        maxTextLength: query.maxTextLength,
                        ...(query.retained ? { retained: true } : {}),
                    },
                    signal,
                );
            case 'compare':
                return this.#client.compareObjects(
                    { handle, left: query.left, right: query.right, elementOffset: query.elementOffset, maxElements: PAGE },
                    signal,
                );
            case 'roots':
                return this.#client.roots({ handle, address: query.address, maxPaths: query.maxPaths }, signal);
            case 'referrers':
                return this.#client.referrers({ handle, address: query.address, top: query.top }, signal);
            case 'whatif':
                // Every freed type and owner is listed down to the smallest, since a cut that frees little is an answer too.
                return this.#client.whatIf({ handle, cuts: [...query.cuts], top: 50, minBytes: 0 }, signal);
            case 'method':
                return this.#client.method({ handle, address: query.address }, signal);
            case 'decompile':
                return this.#client.decompile({ handle, target: query.target }, signal);
            case 'metadata':
                return this.#client.metadata(
                    { handle, target: query.target, skip: query.skip, top: PAGE, ...(query.name === '' ? {} : { name: query.name }) },
                    signal,
                );
            case 'usages':
                return this.#client.usages({ handle, target: query.target, skip: query.skip, top: PAGE }, signal);
            case 'exceptions':
                return this.#client.exceptions({ handle, skip: query.skip, top: PAGE }, signal);
            case 'finalizer':
                return this.#client.finalizer({ handle, skip: query.skip, top: PAGE }, signal);
            case 'handles':
                return this.#client.handles({ handle, skip: query.skip, top: PAGE }, signal);
            case 'segments':
                return this.#client.segments({ handle }, signal);
            case 'strings':
                return this.#client.strings(
                    { handle, ...(query.liveness === 'live' ? {} : { liveness: query.liveness }), skip: query.skip, top: PAGE },
                    signal,
                );
            case 'syncBlocks':
                return this.#client.syncBlocks({ handle, ...(query.heldOnly ? { heldOnly: true } : {}), skip: query.skip, top: PAGE }, signal);
            case 'verifyHeap':
                return this.#client.verifyHeap({ handle, skip: query.skip, top: PAGE }, signal);
            case 'outOfMemory':
                return this.#client.outOfMemory({ handle }, signal);
            case 'runtime':
                return this.#client.runtime({ handle, ...(query.type === null ? {} : { type: query.type }) }, signal);
            case 'whatis':
                return this.#client.whatis({ handle, value: query.value }, signal);
            case 'read-memory':
                return this.#client.readMemory({ handle, address: query.address, length: query.length, unit: query.unit }, signal);
            case 'threadpool':
                return this.#client.threadPool({ handle, skip: query.skip, top: PAGE }, signal);
            case 'timers':
                return this.#client.timers({ handle, skip: query.skip, top: PAGE }, signal);
            case 'async':
                return this.#client.asyncCalls({ handle, skip: query.skip, top: PAGE, ...(query.tasks ? { includeTaskOnlyChains: true } : {}) }, signal);
            case 'queries':
                return this.#client.queries(signal);
            case 'readyQuery':
                return this.#client.readyQuery(
                    {
                        handle,
                        ready: query.ready,
                        set: [...query.set],
                        ...(query.group === null ? {} : { group: query.group }),
                        skip: query.skip,
                        top: PAGE,
                    },
                    signal,
                );
            case 'fields':
                return this.#client.fields({ handle, type: query.type, derived: query.derived, ...(query.path === null ? {} : { path: query.path }) }, signal);
        }
    }

    /** Writes one object into a new file in a folder for the dump inside `folder`. Not kept: each call writes a file. */
    saveObject(address: string, folder: string, raw: boolean): Promise<ObjectReport> {
        return this.#client.saveObject({ handle: this.#handle, address, folder, ...(raw ? { raw } : {}) });
    }

    /** Writes a range of memory into a new file in a folder the user chose; with `fillUnreadable`, zeros where the dump holds nothing. */
    saveMemory(address: string, length: number, folder: string, fillUnreadable: boolean): Promise<MemoryReadReport> {
        return this.#client.saveMemory({ handle: this.#handle, address, length, folder, ...(fillUnreadable ? { fillUnreadable } : {}) });
    }

    /** Runs thread `thread`'s frames of its exception again in a sandbox. Not kept: each call runs the program's code again. */
    reproduce(thread: number, signal: AbortSignal): Promise<ReproduceReport> {
        return this.#client.reproduce({ handle: this.#handle, thread }, signal);
    }

    /** Writes the modules loaded at `imageBases`, or all of the dump's modules when it is empty, into a new folder inside `folder`. */
    saveModules(folder: string, imageBases: readonly string[]): Promise<ModuleReport> {
        return this.#client.saveModules({ handle: this.#handle, folder, ...(imageBases.length > 0 ? { imageBases: [...imageBases] } : {}) });
    }

    #set(id: string, answer: Answer<unknown>): void {
        this.#answers.set(id, answer);
        for (const listener of this.#listeners) {
            listener();
        }
    }
}
