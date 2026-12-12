import { HostError, type HostClient } from '../host/client';
import type {
    LockReport,
    ModuleReport,
    ObjectListReport,
    ObjectReport,
    ReferrerReport,
    RootPathReport,
    ThreadReport,
    TypeReport,
    WhatIfReport,
} from '../host/protocol';

/**
 * A request of the explorer on the open dump. Each is built by one of the functions of `ask`, so that the same request
 * always has the same key.
 */
export type Query =
    | { readonly method: 'threads' }
    | { readonly method: 'locks' }
    | { readonly method: 'modules' }
    | { readonly method: 'types'; readonly top: number; readonly nameContains: string }
    | { readonly method: 'objects'; readonly type: string; readonly skip: number }
    | { readonly method: 'object'; readonly address: string; readonly elementOffset: number; readonly maxTextLength: number }
    | { readonly method: 'roots'; readonly address: string; readonly maxPaths: number }
    | { readonly method: 'referrers'; readonly address: string; readonly top: number }
    | { readonly method: 'whatif'; readonly cuts: readonly string[] };

interface Results {
    threads: ThreadReport;
    locks: LockReport;
    modules: ModuleReport;
    types: TypeReport;
    objects: ObjectListReport;
    object: ObjectReport;
    roots: RootPathReport;
    referrers: ReferrerReport;
    whatif: WhatIfReport;
}

export type ResultOf<Q extends Query> = Results[Q['method']];

/** How many objects of a type, and elements of an array, one page lists. */
export const PAGE = 100;

/** How many characters of a string the object view reads before the user asks for all of it. */
export const TEXT_PREVIEW = 1024;

/** How many roots of an object the object view lists before the user asks for all of them. */
export const ROOT_PREVIEW = 10;

/** How many of an object's referrers, and of the objects it references, a graph draws before the user asks for more. */
export const GRAPH_STEP = 20;

type QueryOf<M extends Query['method']> = Extract<Query, { method: M }>;

export const ask = {
    threads: (): QueryOf<'threads'> => ({ method: 'threads' }),
    locks: (): QueryOf<'locks'> => ({ method: 'locks' }),
    modules: (): QueryOf<'modules'> => ({ method: 'modules' }),
    types: (top: number, nameContains: string): QueryOf<'types'> => ({ method: 'types', top, nameContains: nameContains.trim() }),
    objects: (type: string, skip: number): QueryOf<'objects'> => ({ method: 'objects', type, skip }),
    object: (address: string, elementOffset = 0, maxTextLength = TEXT_PREVIEW): QueryOf<'object'> => ({
        method: 'object',
        address,
        elementOffset,
        maxTextLength,
    }),
    roots: (address: string, maxPaths = ROOT_PREVIEW): QueryOf<'roots'> => ({ method: 'roots', address, maxPaths }),
    referrers: (address: string, top = GRAPH_STEP): QueryOf<'referrers'> => ({ method: 'referrers', address, top }),
    whatif: (cuts: readonly string[]): QueryOf<'whatif'> => ({ method: 'whatif', cuts }),
} as const satisfies { [M in Query['method']]: (...args: never[]) => QueryOf<M> };

/** The answer to a query, a new object on every change. */
export type Answer<T> =
    | { readonly status: 'running' }
    | { readonly status: 'done'; readonly result: T }
    | { readonly status: 'failed'; readonly message: string; readonly hint: string | null; readonly code: string | null }
    | { readonly status: 'stopped' };

const key = (query: Query): string => JSON.stringify(query);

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

    /**
     * Whether a search for an object's roots has completed: the engine then has the heap's reference graph, so further
     * searches are quick and the object view searches without being asked.
     */
    get searchedRoots(): boolean {
        return this.#searchedRoots;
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
            case 'modules':
                return this.#client.modules({ handle }, signal);
            case 'types':
                return this.#client.types({ handle, top: query.top, ...(query.nameContains === '' ? {} : { nameContains: query.nameContains }) }, signal);
            case 'objects':
                return this.#client.objects({ handle, type: query.type, skip: query.skip, top: PAGE }, signal);
            case 'object':
                return this.#client.object(
                    { handle, address: query.address, elementOffset: query.elementOffset, maxElements: PAGE, maxTextLength: query.maxTextLength },
                    signal,
                );
            case 'roots':
                return this.#client.roots({ handle, address: query.address, maxPaths: query.maxPaths }, signal);
            case 'referrers':
                return this.#client.referrers({ handle, address: query.address, top: query.top }, signal);
            case 'whatif':
                // Every freed type and owner is listed down to the smallest, since a cut that frees little is an answer too.
                return this.#client.whatIf({ handle, cuts: [...query.cuts], top: 50, minBytes: 0 }, signal);
        }
    }

    #set(id: string, answer: Answer<unknown>): void {
        this.#answers.set(id, answer);
        for (const listener of this.#listeners) {
            listener();
        }
    }
}
