import { HostError, type HostClient } from '../host/client';
import type { MemoryReport, RetainedReport } from '../host/protocol';

/** `composition`: measuring where memory goes; `owners`: measuring what keeps objects alive. */
export type MemoryPhase = 'composition' | 'owners' | 'done' | 'stopped';

export interface MemoryFailure {
    readonly message: string;
    readonly hint: string | null;
}

/** What the memory view shows of one dump; a new object on every change. */
export interface MemoryState {
    readonly phase: MemoryPhase;
    readonly composition: MemoryReport | null;
    readonly compositionError: MemoryFailure | null;
    readonly retained: RetainedReport | null;
    readonly retainedError: MemoryFailure | null;
}

const failure = (error: unknown): MemoryFailure =>
    error instanceof HostError
        ? { message: error.message, hint: error.detail?.hint ?? null }
        : { message: error instanceof Error ? error.message : String(error), hint: null };

/**
 * Measures an open dump's memory once: first where the process's memory goes, which reads the memory map, then what
 * keeps the managed heap's objects alive, which walks the heap. Either can fail without the other.
 */
export class MemorySession {
    readonly #client: HostClient;
    readonly #handle: string;
    readonly #listeners = new Set<() => void>();
    readonly #stop = new AbortController();
    #state: MemoryState = { phase: 'composition', composition: null, compositionError: null, retained: null, retainedError: null };

    private constructor(client: HostClient, handle: string) {
        this.#client = client;
        this.#handle = handle;
        void this.#run();
    }

    static start(client: HostClient, handle: string): MemorySession {
        return new MemorySession(client, handle);
    }

    readonly subscribe = (listener: () => void): (() => void) => {
        this.#listeners.add(listener);
        return () => {
            this.#listeners.delete(listener);
        };
    };

    readonly getSnapshot = (): MemoryState => this.#state;

    get running(): boolean {
        return this.#state.phase === 'composition' || this.#state.phase === 'owners';
    }

    /** Stops the measuring; what was measured stays. */
    stop(): void {
        if (this.running && !this.#stop.signal.aborted) {
            this.#stop.abort();
        }
    }

    async #run(): Promise<void> {
        const signal = this.#stop.signal;
        // A function, since the signal can abort while a request runs.
        const stopped = (): boolean => signal.aborted;
        try {
            this.#update({ composition: await this.#client.memory({ handle: this.#handle }, signal) });
        } catch (error) {
            // A stop cancels the request; that is not a failure to show.
            if (!stopped()) {
                this.#update({ compositionError: failure(error) });
            }
        }

        if (stopped()) {
            this.#update({ phase: 'stopped' });
            return;
        }

        this.#update({ phase: 'owners' });
        try {
            this.#update({ retained: await this.#client.retained({ handle: this.#handle }, signal) });
        } catch (error) {
            if (!stopped()) {
                this.#update({ retainedError: failure(error) });
            }
        }

        this.#update({ phase: stopped() ? 'stopped' : 'done' });
    }

    #update(change: Partial<MemoryState>): void {
        this.#state = { ...this.#state, ...change };
        for (const listener of this.#listeners) {
            listener();
        }
    }
}
