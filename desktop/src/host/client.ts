import {
    Methods,
    PROTOCOL_VERSION,
    type AnalysisProgress,
    type AnalysisReport,
    type AnalyzeParams,
    type AskParams,
    type AskProgress,
    type CompareObjectsParams,
    type DecompileParams,
    type DecompileReport,
    type DiffParams,
    type DiffReport,
    type ErrorDetail,
    type ExceptionListReport,
    type ExceptionsParams,
    type ExplainParams,
    type Explanation,
    type FinalizerParams,
    type FinalizerQueueReport,
    type FieldListReport,
    type FieldsParams,
    type HandleParams,
    type HandleReport,
    type HandlesParams,
    type HeapQueryReport,
    type HeapVerificationReport,
    type HostInfo,
    type Investigation,
    type LockReport,
    type MemoryParams,
    type MemberUsageReport,
    type MemoryReadReport,
    type MemoryReport,
    type MetadataParams,
    type MetadataReport,
    type RuntimeParams,
    type RuntimeReport,
    type UsagesParams,
    type WhatIsParams,
    type ThreadPoolParams,
    type ThreadPoolReport,
    type TimersParams,
    type TimerReport,
    type AsyncParams,
    type AsyncReport,
    type WhatIsReport,
    type MethodParams,
    type MethodReport,
    type ModelList,
    type ModelsParams,
    type ModuleReport,
    type ModulesParams,
    type ObjectComparison,
    type ObjectListReport,
    type ObjectReport,
    type ObjectRetainedParams,
    type ObjectsParams,
    type OpenResult,
    type OutOfMemoryReport,
    type PullModelProgress,
    type PullProgress,
    type RetainedParams,
    type RetainedReport,
    type QueryCatalog,
    type ReadyQueryParams,
    type ReferrerReport,
    type ReferrersParams,
    type RootPathReport,
    type RootsParams,
    type RuleCatalog,
    type SaveModulesParams,
    type SaveMemoryParams,
    type SaveObjectParams,
    type DumpFolder,
    type DumpList,
    type SegmentReport,
    type ReadMemoryParams,
    type ReproduceParams,
    type ReproduceReport,
    type StackParams,
    type StackReport,
    type StringReport,
    type StringsParams,
    type SyncBlockReport,
    type SyncBlocksParams,
    type ThreadReport,
    type TypeReport,
    type TypesParams,
    type VerifyHeapParams,
    type WhatIfParams,
    type WhatIfReport,
} from './protocol';
import type { Transport } from './transport';

/** A request the host answered with an error. */
export class HostError extends Error {
    constructor(
        readonly method: string,
        readonly code: number,
        message: string,
        readonly detail: ErrorDetail | null,
    ) {
        super(message);
        this.name = 'HostError';
    }

    /** The command-line tool's error code, such as `dump-not-found`; null for a protocol error. */
    get errorCode(): string | null {
        return this.detail?.code ?? null;
    }
}

/** The host is gone, or is of a version this page cannot speak to. */
export class HostUnavailableError extends Error {
    constructor(message: string) {
        super(message);
        this.name = 'HostUnavailableError';
    }
}

interface Pending {
    method: string;
    resolve: (result: unknown) => void;
    reject: (error: Error) => void;
}

type Listener = (params: unknown) => void;

/**
 * Speaks the host protocol over a transport: matches answers to requests by id, passes notifications to listeners,
 * and turns an aborted signal into `$/cancelRequest`. A cancelled request still gets its answer, such as the partial
 * report of a cancelled analysis.
 */
export class HostClient {
    readonly #transport: Transport;
    readonly #pending = new Map<number, Pending>();
    readonly #listeners = new Map<string, Set<Listener>>();
    #nextId = 1;
    #sending: Promise<unknown> = Promise.resolve();
    #closed: HostUnavailableError | null = null;
    readonly #closeListeners = new Set<(error: HostUnavailableError) => void>();
    #info: HostInfo | null = null;

    private constructor(transport: Transport) {
        this.#transport = transport;
    }

    /** Starts a host and checks that it speaks this page's protocol version. */
    static async connect(transport: Transport): Promise<HostClient> {
        const client = new HostClient(transport);
        await transport.start(
            (line) => {
                client.#receive(line);
            },
            (reason) => {
                client.#close(reason);
            },
        );
        try {
            const info = await client.#request<HostInfo>(Methods.initialize).result;
            if (info.protocolVersion !== PROTOCOL_VERSION) {
                throw new HostUnavailableError(
                    `The DumpMiner host speaks protocol ${info.protocolVersion}, and this window needs ${PROTOCOL_VERSION}. Reinstall DumpMiner.`,
                );
            }

            client.#info = info;
            return client;
        } catch (error) {
            // A host this page cannot use must not keep running.
            await client.stop();
            throw error;
        }
    }

    /** Stops the host; requests still waiting fail. */
    async stop(): Promise<void> {
        this.#close('The DumpMiner host was stopped.');
        await this.#transport.stop().catch(() => undefined);
    }

    /** Calls listener once, when the host is gone; returns how to stop listening. */
    onClose(listener: (error: HostUnavailableError) => void): () => void {
        if (this.#closed !== null) {
            listener(this.#closed);
            return () => undefined;
        }

        this.#closeListeners.add(listener);
        return () => {
            this.#closeListeners.delete(listener);
        };
    }

    /** What the host is. */
    get info(): HostInfo {
        if (this.#info === null) {
            throw new HostUnavailableError('The host is not initialized.');
        }

        return this.#info;
    }

    /** Why the host is gone; null while it runs. */
    get closed(): HostUnavailableError | null {
        return this.#closed;
    }

    rules(): Promise<RuleCatalog> {
        return this.#request<RuleCatalog>(Methods.rules).result;
    }

    /** Opens a dump; `programFolder` holds the program's files, for the code the dump leaves to them. */
    open(path: string, programFolder: string | null = null, signal?: AbortSignal): Promise<OpenResult> {
        return this.#request<OpenResult>(Methods.open, programFolder === null ? { path } : { path, programFolder }, signal).result;
    }

    /** Analyses an open dump; onProgress gets each rule and stage of this analysis as it completes. */
    async analyze(params: AnalyzeParams, onProgress: (progress: AnalysisProgress) => void, signal?: AbortSignal): Promise<AnalysisReport> {
        const request = this.#request<AnalysisReport>(Methods.analyze, params, signal, (id) =>
            this.on(Methods.analyzeProgress, (value) => {
                const progress = value as AnalysisProgress;
                if (progress.requestId === id) {
                    onProgress(progress);
                }
            }),
        );
        try {
            return await request.result;
        } finally {
            request.dispose();
        }
    }

    /** What keeps the open dump's objects alive, by owner. */
    retained(params: RetainedParams, signal?: AbortSignal): Promise<RetainedReport> {
        return this.#request<RetainedReport>(Methods.retained, params, signal).result;
    }

    /** Where the dumped process's memory goes. */
    memory(params: MemoryParams, signal?: AbortSignal): Promise<MemoryReport> {
        return this.#request<MemoryReport>(Methods.memory, params, signal).result;
    }

    /** Compares open dumps of one process, oldest first: which live objects grew and what keeps them alive. */
    diff(params: DiffParams, signal?: AbortSignal): Promise<DiffReport> {
        return this.#request<DiffReport>(Methods.diff, params, signal).result;
    }

    /**
     * Prepares, or with `send`, asks a language model for, an explanation of the report of the dump's last analysis. A
     * model's failure comes back in the explanation; a request the host refuses, such as a destination the app does not
     * send to, fails.
     */
    async explain(params: ExplainParams, signal?: AbortSignal): Promise<Explanation> {
        if (params.send === true) {
            await this.#loadOpenAIKey(params);
        }

        return this.#request<Explanation>(Methods.explain, params, signal).result;
    }

    /**
     * Prepares, or with `send`, asks a model a question about an open dump; onProgress gets each tool call as it starts and
     * ends, and each request to the model. A model's failure comes back in the investigation; a request the host refuses,
     * such as a second question while one is answered, fails.
     */
    async ask(params: AskParams, onProgress: (progress: AskProgress) => void, signal?: AbortSignal): Promise<Investigation> {
        if (params.send === true) {
            await this.#loadOpenAIKey(params);
        }

        const request = this.#request<Investigation>(Methods.ask, params, signal, (id) =>
            this.on(Methods.askProgress, (value) => {
                const progress = value as AskProgress;
                if (progress.requestId === id) {
                    onProgress(progress);
                }
            }),
        );
        try {
            return await request.result;
        } finally {
            request.dispose();
        }
    }

    /** The open dump's live managed threads, grouped by identical stack. */
    threads(params: HandleParams, signal?: AbortSignal): Promise<ThreadReport> {
        return this.#request<ThreadReport>(Methods.threads, params, signal).result;
    }

    /** The locks that the open dump's threads wait for, with who holds each. */
    locks(params: HandleParams, signal?: AbortSignal): Promise<LockReport> {
        return this.#request<LockReport>(Methods.locks, params, signal).result;
    }

    /** The open dump's objects by type, most bytes first: the live ones, the dead ones or all. */
    types(params: TypesParams, signal?: AbortSignal): Promise<TypeReport> {
        return this.#request<TypeReport>(Methods.types, params, signal).result;
    }

    /** The objects of one type or method table, a page at a time. */
    objects(params: ObjectsParams, signal?: AbortSignal): Promise<ObjectListReport> {
        return this.#request<ObjectListReport>(Methods.objects, params, signal).result;
    }

    /** One object: its fields, its array elements or its text. */
    object(params: ObjectRetainedParams, signal?: AbortSignal): Promise<ObjectReport> {
        return this.#request<ObjectReport>(Methods.object, params, signal).result;
    }

    /** One method by its descriptor or an address in its native code: its IL, exception clauses, locals and native code. */
    method(params: MethodParams, signal?: AbortSignal): Promise<MethodReport> {
        return this.#request<MethodReport>(Methods.method, params, signal).result;
    }

    /** Runs the program's frames of a thread's exception again in a sandbox; aborting `signal` ends the rerun that runs. */
    reproduce(params: ReproduceParams, signal?: AbortSignal): Promise<ReproduceReport> {
        return this.#request<ReproduceReport>(Methods.reproduce, params, signal).result;
    }

    /** One thread's stack: each frame's IL offset and source line, and the objects it keeps alive. */
    stack(params: StackParams, signal?: AbortSignal): Promise<StackReport> {
        return this.#request<StackReport>(Methods.stack, params, signal).result;
    }

    /** The C# the decompiler makes of a method or a type, from the module's image in the dump or on this machine. */
    decompile(params: DecompileParams, signal?: AbortSignal): Promise<DecompileReport> {
        return this.#request<DecompileReport>(Methods.decompile, params, signal).result;
    }

    /** What a module defines and references, or one type's members, from the module's metadata. */
    metadata(params: MetadataParams, signal?: AbortSignal): Promise<MetadataReport> {
        return this.#request<MetadataReport>(Methods.metadata, params, signal).result;
    }

    /** The code of the open dump's modules that sets a member, leaves it without a value and uses it without a check. */
    usages(params: UsagesParams, signal?: AbortSignal): Promise<MemberUsageReport> {
        return this.#request<MemberUsageReport>(Methods.usages, params, signal).result;
    }

    /** What the runtime keeps of the code it loaded: its domains and loader heaps, or one type's method table. */
    runtime(params: RuntimeParams, signal?: AbortSignal): Promise<RuntimeReport> {
        return this.#request<RuntimeReport>(Methods.runtime, params, signal).result;
    }

    /** What an address or a metadata token is in the open dump. */
    whatis(params: WhatIsParams, signal?: AbortSignal): Promise<WhatIsReport> {
        return this.#request<WhatIsReport>(Methods.whatis, params, signal).result;
    }

    /** A range of the open dump's memory, with what its pointers point to and the bytes the dump does not hold. */
    readMemory(params: ReadMemoryParams, signal?: AbortSignal): Promise<MemoryReadReport> {
        return this.#request<MemoryReadReport>(Methods.readMemory, params, signal).result;
    }

    /** The open dump's GC handles, every one counted by kind. */
    handles(params: HandlesParams, signal?: AbortSignal): Promise<HandleReport> {
        return this.#request<HandleReport>(Methods.handles, params, signal).result;
    }

    /** The objects whose finalizers are still to run, those queued for the finalizer thread first. */
    finalizer(params: FinalizerParams, signal?: AbortSignal): Promise<FinalizerQueueReport> {
        return this.#request<FinalizerQueueReport>(Methods.finalizer, params, signal).result;
    }

    /** The managed heap's segments or regions, and the garbage collector's mode. */
    segments(params: HandleParams, signal?: AbortSignal): Promise<SegmentReport> {
        return this.#request<SegmentReport>(Methods.segments, params, signal).result;
    }

    /** The strings on the heap by value, those whose copies waste the most bytes first. */
    strings(params: StringsParams, signal?: AbortSignal): Promise<StringReport> {
        return this.#request<StringReport>(Methods.strings, params, signal).result;
    }

    /** The runtime's sync block table: each entry's object, monitor, waiters and interop data. */
    syncBlocks(params: SyncBlocksParams, signal?: AbortSignal): Promise<SyncBlockReport> {
        return this.#request<SyncBlockReport>(Methods.syncBlocks, params, signal).result;
    }

    /** Checks every object on the heap, and the sync block table against the headers, for corruption. */
    verifyHeap(params: VerifyHeapParams, signal?: AbortSignal): Promise<HeapVerificationReport> {
        return this.#request<HeapVerificationReport>(Methods.verifyHeap, params, signal).result;
    }

    /** The last allocation each GC heap could not satisfy for lack of memory, and why. */
    outOfMemory(params: HandleParams, signal?: AbortSignal): Promise<OutOfMemoryReport> {
        return this.#request<OutOfMemoryReport>(Methods.outOfMemory, params, signal).result;
    }

    /** The heap queries that come with DumpMiner: what each lists and what to fill in, the operators and the computed values. */
    queries(signal?: AbortSignal): Promise<QueryCatalog> {
        return this.#request<QueryCatalog>(Methods.queries, undefined, signal).result;
    }

    /** One of those queries, asked of the open dump: a page of the objects that match, or of the groups they form. */
    readyQuery(params: ReadyQueryParams, signal?: AbortSignal): Promise<HeapQueryReport> {
        return this.#request<HeapQueryReport>(Methods.readyQuery, params, signal).result;
    }

    /** What a query can read of the objects of a type: their fields, and the values computed from them. */
    fields(params: FieldsParams, signal?: AbortSignal): Promise<FieldListReport> {
        return this.#request<FieldListReport>(Methods.fields, params, signal).result;
    }

    /** The exception objects on the heap, those threads are throwing first. */
    exceptions(params: ExceptionsParams, signal?: AbortSignal): Promise<ExceptionListReport> {
        return this.#request<ExceptionListReport>(Methods.exceptions, params, signal).result;
    }

    threadPool(params: ThreadPoolParams, signal?: AbortSignal): Promise<ThreadPoolReport> {
        return this.#request<ThreadPoolReport>(Methods.threadPool, params, signal).result;
    }

    timers(params: TimersParams, signal?: AbortSignal): Promise<TimerReport> {
        return this.#request<TimerReport>(Methods.timers, params, signal).result;
    }

    asyncCalls(params: AsyncParams, signal?: AbortSignal): Promise<AsyncReport> {
        return this.#request<AsyncReport>(Methods.async, params, signal).result;
    }

    compareObjects(params: CompareObjectsParams, signal?: AbortSignal): Promise<ObjectComparison> {
        return this.#request<ObjectComparison>(Methods.compareObjects, params, signal).result;
    }

    /** Writes the dump's modules into a new folder inside the one the user chose. */
    saveModules(params: SaveModulesParams, signal?: AbortSignal): Promise<ModuleReport> {
        return this.#request<ModuleReport>(Methods.saveModules, params, signal).result;
    }

    /** Writes one object into a new file, in a folder for the dump inside the one the user chose. */
    saveObject(params: SaveObjectParams, signal?: AbortSignal): Promise<ObjectReport> {
        return this.#request<ObjectReport>(Methods.saveObject, params, signal).result;
    }

    /** Writes a range of memory into a new file, in the dump's folder of saved objects inside the one the user chose. */
    saveMemory(params: SaveMemoryParams, signal?: AbortSignal): Promise<MemoryReadReport> {
        return this.#request<MemoryReadReport>(Methods.saveMemory, params, signal).result;
    }

    /** The other dumps in the folder of an open dump, so the page offers them instead of asking for paths. */
    dumpsBeside(handle: string, signal?: AbortSignal): Promise<DumpFolder> {
        return this.#request<DumpFolder>(Methods.dumpsBeside, { handle }, signal).result;
    }

    /** The dumps in a folder, the one written last first, for a path that is a folder and not a dump. */
    dumpsIn(folder: string, signal?: AbortSignal): Promise<DumpList> {
        return this.#request<DumpList>(Methods.dumpsIn, { folder }, signal).result;
    }

    /** The roots that keep one object alive, each with a shortest chain of references to it. */
    roots(params: RootsParams, signal?: AbortSignal): Promise<RootPathReport> {
        return this.#request<RootPathReport>(Methods.roots, params, signal).result;
    }

    referrers(params: ReferrersParams, signal?: AbortSignal): Promise<ReferrerReport> {
        return this.#request<ReferrerReport>(Methods.referrers, params, signal).result;
    }

    /** What the garbage collector would free if the cut references were gone. */
    whatIf(params: WhatIfParams, signal?: AbortSignal): Promise<WhatIfReport> {
        return this.#request<WhatIfReport>(Methods.whatif, params, signal).result;
    }

    /** The modules loaded in the open dump's process. */
    modules(params: ModulesParams, signal?: AbortSignal): Promise<ModuleReport> {
        return this.#request<ModuleReport>(Methods.modules, params, signal).result;
    }

    /** The models a provider has, and whether the API key it needs is set. A provider that cannot be asked is reported in the list. */
    async models(params: ModelsParams, signal?: AbortSignal): Promise<ModelList> {
        await this.#loadOpenAIKey(params);
        return this.#request<ModelList>(Methods.models, params, signal).result;
    }

    // Before a request to OpenAI itself, the key saved in the app goes to the host, ahead of the request. A key that
    // cannot be read is reported by the host, which then has no key.
    async #loadOpenAIKey({ provider, endpoint }: ModelsParams): Promise<void> {
        if (provider === 'openai' && endpoint === undefined) {
            await this.#transport.loadOpenAIKey?.().catch(() => undefined);
        }
    }

    /** Downloads the default Ollama model; onProgress gets each step. Fails with Ollama's reason. */
    async pullModel(model: string, onProgress: (step: PullProgress) => void, signal?: AbortSignal): Promise<void> {
        const request = this.#request<object>(Methods.pullModel, { model }, signal, (id) =>
            this.on(Methods.pullModelProgress, (value) => {
                const progress = value as PullModelProgress;
                if (progress.requestId === id) {
                    onProgress(progress.step);
                }
            }),
        );
        try {
            await request.result;
        } finally {
            request.dispose();
        }
    }

    async close(handle: string): Promise<void> {
        await this.#request<object>(Methods.close, { handle }).result;
    }

    /** Listens to a notification; returns how to stop. */
    on(method: string, listener: Listener): () => void {
        let listeners = this.#listeners.get(method);
        if (listeners === undefined) {
            listeners = new Set();
            this.#listeners.set(method, listeners);
        }

        listeners.add(listener);
        return () => {
            listeners.delete(listener);
        };
    }

    #request<T>(
        method: string,
        params?: object,
        signal?: AbortSignal,
        // Registered before the request is sent, so no notification of the request can arrive before it.
        before?: (id: number) => () => void,
    ): { result: Promise<T>; dispose: () => void } {
        const id = this.#nextId++;
        const dispose = before?.(id) ?? (() => undefined);
        const result = new Promise<T>((resolve, reject) => {
            if (this.#closed !== null) {
                reject(this.#closed);
                return;
            }

            // The cancel listener goes when the answer comes, so a signal that aborts later sends nothing.
            let forget: () => void = () => undefined;
            this.#pending.set(id, {
                method,
                resolve: (value) => {
                    forget();
                    resolve(value as T);
                },
                reject: (error) => {
                    forget();
                    reject(error);
                },
            });
            const message: Record<string, unknown> = { jsonrpc: '2.0', id, method };
            if (params !== undefined) {
                message.params = params;
            }

            this.#send(JSON.stringify(message)).catch((error: unknown) => {
                const pending = this.#pending.get(id);
                this.#pending.delete(id);
                pending?.reject(new HostUnavailableError(`Could not send ${method} to the DumpMiner host: ${String(error)}`));
            });
            if (signal !== undefined) {
                // A cancel that cannot be sent finds the host gone, which fails the request anyway.
                const cancel = () => void this.#send(JSON.stringify({ jsonrpc: '2.0', method: Methods.cancelRequest, params: { id } })).catch(() => undefined);
                if (signal.aborted) {
                    cancel();
                } else {
                    signal.addEventListener('abort', cancel, { once: true });
                    forget = () => {
                        signal.removeEventListener('abort', cancel);
                    };
                }
            }
        });
        return { result, dispose };
    }

    // Lines go out one at a time, so a cancel never overtakes the request it cancels. A line whose turn comes after the
    // host was stopped stays here: a host started after it, as for other settings, must not get it.
    #send(line: string): Promise<void> {
        const sent = this.#sending.then(() => (this.#closed === null ? this.#transport.send(line) : Promise.reject(this.#closed)));
        this.#sending = sent.catch(() => undefined);
        return sent;
    }

    #receive(line: string): void {
        let message: { id?: unknown; method?: unknown; params?: unknown; result?: unknown; error?: { code: number; message: string; data?: ErrorDetail } };
        try {
            message = JSON.parse(line) as typeof message;
        } catch {
            console.error('The DumpMiner host wrote a line that is not JSON:', line);
            return;
        }

        if (typeof message.method === 'string') {
            for (const listener of this.#listeners.get(message.method) ?? []) {
                listener(message.params);
            }

            return;
        }

        if (typeof message.id !== 'number') {
            // An answer to a line the host could not read; every line this page sends has a numeric id.
            console.error('The DumpMiner host answered a message it could not read:', line);
            return;
        }

        const pending = this.#pending.get(message.id);
        if (pending === undefined) {
            return;
        }

        this.#pending.delete(message.id);
        if (message.error !== undefined) {
            pending.reject(new HostError(pending.method, message.error.code, message.error.message, message.error.data ?? null));
        } else {
            pending.resolve(message.result);
        }
    }

    #close(reason: string): void {
        if (this.#closed !== null) {
            return;
        }

        const closed = new HostUnavailableError(reason);
        this.#closed = closed;
        const pending = [...this.#pending.values()];
        this.#pending.clear();
        for (const request of pending) {
            request.reject(closed);
        }

        for (const listener of this.#closeListeners) {
            listener(closed);
        }

        this.#closeListeners.clear();
    }
}
