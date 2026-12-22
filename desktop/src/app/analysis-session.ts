import { HostError, type HostClient } from '../host/client';
import type { AnalysisProgress, AnalysisReport, DumpInfo, Finding, RuleRun, Verdict } from '../host/protocol';
import { AskSession } from '../ask/ask-session';
import { CompareSession } from '../compare/compare-session';
import { ExploreSession } from '../explore/explore-session';
import { MemorySession } from '../memory/memory-session';
import { noteProgressReceived } from '../host/launch-test';
import { DEFAULT_OPTIONS, type AnalysisOptions } from './analysis-options';

/** `stopped`: the user stopped before the analysis started, so there is no report. */
export type Phase = 'opening' | 'analyzing' | 'done' | 'stopped' | 'failed';

/** What the page shows of one dump's analysis; a new object on every change. */
export interface AnalysisState {
    readonly path: string;
    readonly phase: Phase;
    readonly info: DumpInfo | null;
    /** The rules that completed so far, by rule ID. */
    readonly runs: ReadonlyMap<string, RuleRun>;
    readonly findings: readonly Finding[];
    /** The verdict at the end of the last stage that completed, before the report arrives. */
    readonly firstVerdict: Verdict | null;
    readonly report: AnalysisReport | null;
    /** Why the dump could not be opened or analysed, with the host's error code, such as `dump-not-found`. */
    readonly error: { readonly message: string; readonly hint: string | null; readonly code: string | null } | null;
    readonly stopping: boolean;
    readonly options: AnalysisOptions;
    /** When the user asked for the dump, in milliseconds since the epoch. */
    readonly started: number;
    /**
     * When the check that runs now started: when the checks began, then when the last one completed, since the engine
     * runs the checks one at a time in the catalog's order. Null before the checks begin.
     */
    readonly checkStarted: number | null;
}

/**
 * Opens a dump and analyses it, outside React's render cycle: the screen subscribes to its state. Started by the
 * user's action, so it runs once however often React renders.
 */
export class AnalysisSession {
    static #count = 0;

    /** Tells sessions apart, also two of the same dump. */
    readonly id = ++AnalysisSession.#count;
    readonly #client: HostClient;
    readonly #listeners = new Set<() => void>();
    readonly #stop = new AbortController();
    #state: AnalysisState;
    readonly #opened: Promise<string | null>;
    #handle: string | null = null;
    #memory: MemorySession | null = null;
    #compare: CompareSession | null = null;
    #ask: AskSession | null = null;
    #explore: ExploreSession | null = null;

    private constructor(client: HostClient, path: string, options: AnalysisOptions) {
        this.#client = client;
        this.#state = {
            path,
            phase: 'opening',
            info: null,
            runs: new Map(),
            findings: [],
            firstVerdict: null,
            report: null,
            error: null,
            stopping: false,
            options,
            started: Date.now(),
            checkStarted: null,
        };
        this.#opened = this.#run();
    }

    static start(client: HostClient, path: string, options: AnalysisOptions = DEFAULT_OPTIONS): AnalysisSession {
        return new AnalysisSession(client, path, options);
    }

    get state(): AnalysisState {
        return this.#state;
    }

    readonly subscribe = (listener: () => void): (() => void) => {
        this.#listeners.add(listener);
        return () => {
            this.#listeners.delete(listener);
        };
    };

    readonly getSnapshot = (): AnalysisState => this.#state;

    /** Stops the analysis; the report still comes, with the rules that finished. */
    stop(): void {
        if (!this.#stop.signal.aborted && (this.#state.phase === 'opening' || this.#state.phase === 'analyzing')) {
            this.#update({ stopping: true });
            this.#stop.abort();
        }
    }

    /**
     * Where the dump's memory goes and what keeps its objects alive, measured once, from the first call on. Null until
     * the analysis has ended, since the host runs one request at a time on a dump.
     */
    memory(): MemorySession | null {
        const ended = this.#state.phase === 'done' || this.#state.phase === 'stopped';
        if (this.#handle === null || !ended || this.#client.closed !== null) {
            return null;
        }

        this.#memory ??= MemorySession.start(this.#client, this.#handle);
        return this.#memory;
    }

    /**
     * Compares the dump with other dumps of its process, which the comparison opens and closes. Null until the analysis
     * has ended, as for memory.
     */
    compare(): CompareSession | null {
        const ended = this.#state.phase === 'done' || this.#state.phase === 'stopped';
        if (this.#handle === null || !ended || this.#client.closed !== null) {
            return null;
        }

        this.#compare ??= new CompareSession(this.#client, this.#state.info?.dump.path ?? this.#state.path, this.#handle, this.#state.info?.dump ?? null);
        return this.#compare;
    }

    /**
     * The explorer's requests on the dump: its threads, locks, heap and modules. Null until the analysis has ended, as
     * for memory.
     */
    explore(): ExploreSession | null {
        const ended = this.#state.phase === 'done' || this.#state.phase === 'stopped';
        if (this.#handle === null || !ended || this.#client.closed !== null) {
            return null;
        }

        this.#explore ??= new ExploreSession(this.#client, this.#handle);
        return this.#explore;
    }

    /**
     * Questions to a model about the dump, which it answers with DumpMiner's tools. Null until the analysis has ended:
     * the model starts from the report the analysis returned, also when it was stopped.
     */
    ask(): AskSession | null {
        const ended = this.#state.phase === 'done' || this.#state.phase === 'stopped';
        if (this.#handle === null || !ended || this.#state.report === null || this.#client.closed !== null) {
            return null;
        }

        this.#ask ??= new AskSession(this.#client, this.#handle);
        return this.#ask;
    }

    /** Stops what runs and closes the dump, and the dumps opened to compare it with, ending their engines. */
    async close(): Promise<void> {
        this.stop();
        this.#memory?.stop();
        this.#explore?.close();
        this.#ask?.close();
        this.#compare?.close();
        const handle = await this.#opened;
        if (handle !== null && this.#client.closed === null) {
            // The host may be gone already; then the dump is closed with it.
            await this.#client.close(handle).catch(() => undefined);
        }
    }

    // Returns the handle of the dump once it is open, or null when it is not.
    async #run(): Promise<string | null> {
        let handle: string | null = null;
        try {
            // Opening is not cancelled: the host finishes an open that others may share, so a stop waits for it.
            const opened = await this.#client.open(this.#state.path, this.#state.options.programFolder);
            handle = opened.handle;
            this.#handle = handle;
            if (this.#stop.signal.aborted) {
                this.#update({ phase: 'stopped', info: opened.info, stopping: false });
                return handle;
            }

            this.#update({ phase: 'analyzing', info: opened.info, checkStarted: Date.now() });
            const { timeLimitSeconds, rules } = this.#state.options;
            const done = this.#client.analyze(
                { handle, timeLimitSeconds, ...(rules === null ? {} : { rules: [...rules] }) },
                (progress) => this.#progress(progress),
                this.#stop.signal,
            );
            this.#update({ phase: 'done', report: await done, stopping: false });
        } catch (error) {
            this.#update({
                phase: 'failed',
                stopping: false,
                error:
                    error instanceof HostError
                        ? { message: error.message, hint: error.detail?.hint ?? null, code: error.errorCode }
                        : { message: error instanceof Error ? error.message : String(error), hint: null, code: null },
            });
        }

        return handle;
    }

    #progress(progress: AnalysisProgress): void {
        if (progress.run !== null) {
            noteProgressReceived();
            const runs = new Map(this.#state.runs);
            runs.set(progress.run.ruleId, progress.run);
            this.#update({ runs, findings: [...this.#state.findings, ...progress.findings], checkStarted: Date.now() });
        } else if (progress.verdict !== null) {
            this.#update({ firstVerdict: progress.verdict });
        }
    }

    #update(change: Partial<AnalysisState>): void {
        this.#state = { ...this.#state, ...change };
        for (const listener of this.#listeners) {
            listener();
        }
    }
}
