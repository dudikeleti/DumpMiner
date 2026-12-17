import { HostError, type HostClient } from '../host/client';
import type { DiffReport, DumpFolder, DumpSummary } from '../host/protocol';
import { FULL_DUMP, reasonText } from '../report/reasons';

/** Most dumps one comparison takes: as many as the host keeps open by default, the dump of the report included. */
export const MAX_DUMPS = 8;

/** Most changed types, and as many owners, a comparison lists, as `dumpminer diff` does. */
export const TOP = 50;

/** One dump in the list to compare. */
export interface CompareDump {
    readonly path: string;
    /** Null while it opens. */
    readonly handle: string | null;
    /** The dump of the report, which this view did not open and so never closes. */
    readonly own: boolean;
    /** When the dump was written, as the dump records it; null when it does not, or while it opens. */
    readonly capturedAt: string | null;
    /** The app the dump is of; null when the dump does not name it, or while it opens. */
    readonly app: string | null;
    /** When the file was last written, for a dump in the folder of the report's dump; null when not known. */
    readonly modifiedAt: string | null;
}

/** What the host says about where a dump came from. */
export type DumpOrigin = Pick<DumpSummary, 'capturedAt' | 'entryAssembly'>;

const time = (dump: CompareDump): number | null => (dump.capturedAt === null ? null : Date.parse(dump.capturedAt));

/** Whether every dump records when it was written, so the list can follow that order. */
export const allTimed = (dumps: readonly CompareDump[]): boolean => dumps.every((dump) => dump.capturedAt !== null);

/**
 * How the list is ordered, oldest first: by the time each dump records, when every one records it; otherwise by when
 * their files were written, when those tell every file apart to the second; otherwise by their names; and as the user
 * put them once they move one.
 */
export type ListOrder = 'recorded' | 'file times' | 'names' | 'yours';

const fileSecond = (dump: CompareDump): number => Math.floor(Date.parse(dump.modifiedAt ?? '') / 1000);
const names = new Intl.Collator('en', { numeric: true, sensitivity: 'base' });
const baseName = (path: string): string => path.split(/[\\/]/).at(-1) ?? path;

/** The dumps in the order `ListOrder` describes, with that order; `moved` when the user has moved a dump. */
export function arrange(dumps: readonly CompareDump[], moved: boolean): { readonly dumps: readonly CompareDump[]; readonly order: ListOrder } {
    if (allTimed(dumps)) {
        return { dumps: dumps.toSorted((a, b) => (time(a) ?? 0) - (time(b) ?? 0)), order: 'recorded' };
    }

    if (moved) {
        return { dumps, order: 'yours' };
    }

    const timed = dumps.every((dump) => dump.modifiedAt !== null) && new Set(dumps.map(fileSecond)).size === dumps.length;
    return timed
        ? { dumps: dumps.toSorted((a, b) => fileSecond(a) - fileSecond(b)), order: 'file times' }
        : { dumps: dumps.toSorted((a, b) => names.compare(baseName(a.path), baseName(b.path))), order: 'names' };
}

/** The first dump listed after one written later than it, with that one; null when the list keeps the recorded order. */
export function againstTime(dumps: readonly CompareDump[]): { readonly listedFirst: CompareDump; readonly writtenFirst: CompareDump } | null {
    let previous: CompareDump | null = null;
    for (const dump of dumps) {
        const at = time(dump);
        if (at === null) {
            continue;
        }

        if (previous !== null && (time(previous) ?? 0) > at) {
            return { listedFirst: previous, writtenFirst: dump };
        }

        previous = dump;
    }

    return null;
}

/**
 * For dumps that do not record when they were written, the first one listed before a dump whose file was written
 * earlier, with that one: a hint only, since copying a file changes its time. Null when the file times agree with the
 * list, or are not known for every dump.
 */
export function againstFileTimes(dumps: readonly CompareDump[]): { readonly listedFirst: CompareDump; readonly writtenFirst: CompareDump } | null {
    if (allTimed(dumps) || dumps.some((dump) => dump.modifiedAt === null)) {
        return null;
    }

    for (let i = 1; i < dumps.length; i++) {
        const [before, after] = [dumps[i - 1], dumps[i]];
        if (before !== undefined && after !== undefined && Date.parse(before.modifiedAt ?? '') > Date.parse(after.modifiedAt ?? '')) {
            return { listedFirst: before, writtenFirst: after };
        }
    }

    return null;
}

/** The apps of the dumps when they are not all one, each once; empty when they are or the dumps do not name them. */
export function apps(dumps: readonly CompareDump[]): string[] {
    const named = [...new Set(dumps.map((dump) => dump.app).filter((app) => app !== null))];
    return named.length > 1 ? named : [];
}

export interface CompareFailure {
    readonly message: string;
    readonly hint: string | null;
}

/**
 * Why the engine would leave a dump out of a comparison, as a clause, with what helps; null when it would compare it.
 * As the engine's census decides: the first runtime that opened, and a heap whose walk sees every object and reference.
 * Only an open dump tells: neither its format nor its size says how much of the heap it holds.
 */
export function notComparable(dump: DumpSummary): CompareFailure | null {
    const runtime = dump.runtimes.find((r) => r.error === null);
    if (runtime === undefined) {
        return { message: reasonText('no-runtime'), hint: null };
    }

    if (runtime.managedHeapWalkable === true) {
        return null;
    }

    return runtime.managedHeapCoverage === 1
        ? { message: 'the dump was written during a garbage collection, so a heap walk can miss objects', hint: 'Take the dump again.' }
        : { message: `${reasonText('heap-not-in-dump')}, so a heap walk can miss objects`, hint: FULL_DUMP };
}

/** `opening`: a dump being added is opening; `comparing`: the host measures each heap. */
export type ComparePhase = 'idle' | 'opening' | 'comparing';

/** What the compare view shows; a new object on every change. */
export interface CompareState {
    readonly phase: ComparePhase;
    /** Oldest first, in `order`. */
    readonly dumps: readonly CompareDump[];
    readonly order: ListOrder;
    /** A dump that could not be added, and why. */
    readonly addError: (CompareFailure & { readonly path: string }) | null;
    readonly report: DiffReport | null;
    /** Whether the list changed since the report, so the report no longer compares it. */
    readonly stale: boolean;
    /** Whether the last comparison was stopped before it ended. */
    readonly stopped: boolean;
    readonly error: CompareFailure | null;
    /** The other dumps in the folder of the report's dump; null while the host lists them, or when it could not. */
    readonly beside: DumpFolder | null;
    /** Why the folder could not be listed. */
    readonly besideError: CompareFailure | null;
    /** The dumps that were not added because they cannot be compared, by path, with why (see `notComparable`). */
    readonly cannotCompare: ReadonlyMap<string, CompareFailure>;
}

const failure = (error: unknown): CompareFailure =>
    error instanceof HostError
        ? { message: error.message, hint: error.detail?.hint ?? null }
        : { message: error instanceof Error ? error.message : String(error), hint: null };

/**
 * Compares the dump of a report with other dumps of the same process. The dumps it adds stay open in the host until
 * they are removed or the view closes; the host measures each heap only when asked to compare.
 */
export class CompareSession {
    readonly #client: HostClient;
    readonly #listeners = new Set<() => void>();
    #stop: AbortController | null = null;
    #closed = false;
    /** Whether the user moved a dump, after which their order stays. */
    #moved = false;
    #state: CompareState;

    constructor(client: HostClient, path: string, handle: string, origin: DumpOrigin | null) {
        this.#client = client;
        this.#state = {
            phase: 'idle',
            dumps: [{ path, handle, own: true, capturedAt: origin?.capturedAt ?? null, app: origin?.entryAssembly ?? null, modifiedAt: null }],
            order: origin?.capturedAt == null ? 'names' : 'recorded',
            addError: null,
            report: null,
            stale: false,
            stopped: false,
            error: null,
            beside: null,
            besideError: null,
            cannotCompare: new Map(),
        };
        void this.#listBeside(handle);
    }

    async #listBeside(handle: string): Promise<void> {
        try {
            const beside = await this.#client.dumpsBeside(handle);
            if (!this.#closed) {
                this.#update({ beside, ...this.#arranged(this.#state.dumps.map((d) => ({ ...d, modifiedAt: this.#fileTime(d.path, beside) }))) });
            }
        } catch (error) {
            if (!this.#closed) {
                this.#update({ besideError: failure(error) });
            }
        }
    }

    /** The dumps in their order, while none is opening; as they are, with the order kept, while one is. */
    #arranged(dumps: readonly CompareDump[]): { readonly dumps: readonly CompareDump[]; readonly order: ListOrder } {
        return dumps.some((dump) => dump.handle === null) ? { dumps, order: this.#state.order } : arrange(dumps, this.#moved);
    }

    #fileTime(path: string, beside: DumpFolder | null = this.#state.beside): string | null {
        return beside === null ? null : ([beside.dump, ...beside.dumps].find((file) => file.path === path)?.modifiedAt ?? null);
    }

    readonly subscribe = (listener: () => void): (() => void) => {
        this.#listeners.add(listener);
        return () => {
            this.#listeners.delete(listener);
        };
    };

    readonly getSnapshot = (): CompareState => this.#state;

    /** Why a dump cannot be added now; null when it can. */
    refusal(path: string): string | null {
        const { phase, dumps } = this.#state;
        if (phase !== 'idle') {
            return 'Wait until the dumps are open and compared.';
        }

        if (dumps.some((dump) => dump.path === path)) {
            return 'This dump is in the list already.';
        }

        return dumps.length >= MAX_DUMPS ? `At most ${String(MAX_DUMPS)} dumps can be compared at once.` : null;
    }

    /** Opens a dump and adds it at the end of the list, then puts the list in its order (see `ListOrder`). */
    async add(path: string): Promise<void> {
        const refused = this.refusal(path);
        if (refused !== null) {
            this.#update({ addError: { path, message: refused, hint: null } });
            return;
        }

        this.#update({
            phase: 'opening',
            addError: null,
            dumps: [...this.#state.dumps, { path, handle: null, own: false, capturedAt: null, app: null, modifiedAt: this.#fileTime(path) }],
        });
        try {
            const { handle, info } = await this.#client.open(path);
            if (this.#closed) {
                await this.#client.close(handle).catch(() => undefined);
                return;
            }

            // The same dump by another path: the host gives an open dump's handle again, so it must stay open.
            if (this.#state.dumps.some((d) => d.handle === handle)) {
                this.#update({
                    phase: 'idle',
                    addError: { path, message: 'This dump is in the list already.', hint: null },
                    dumps: this.#state.dumps.filter((d) => d.path !== path),
                });
                return;
            }

            // The engine would only say so once asked to compare; the list keeps none it would leave out.
            const why = notComparable(info.dump);
            if (why !== null) {
                await this.#client.close(handle).catch(() => undefined);
                // A dump the folder offers says why where it is offered; one added by its path, here.
                const offered = this.#state.beside?.dumps.some((file) => file.path === path) === true;
                this.#update({
                    phase: 'idle',
                    addError: offered ? null : { path, message: `It cannot be compared: ${why.message}.`, hint: why.hint },
                    dumps: this.#state.dumps.filter((d) => d.path !== path),
                    cannotCompare: new Map([...this.#state.cannotCompare, [path, why]]),
                });
                return;
            }

            const { capturedAt, entryAssembly } = info.dump;
            this.#update({
                phase: 'idle',
                stale: this.#state.report !== null,
                ...this.#arranged(this.#state.dumps.map((d) => (d.path === path ? { ...d, handle, capturedAt, app: entryAssembly } : d))),
            });
        } catch (error) {
            this.#update({ phase: 'idle', addError: { path, ...failure(error) }, dumps: this.#state.dumps.filter((d) => d.path !== path) });
        }
    }

    /** Moves a dump one place earlier (-1) or later (1). */
    move(index: number, by: -1 | 1): void {
        const dumps = [...this.#state.dumps];
        const to = index + by;
        const moved = dumps[index];
        if (this.#state.phase !== 'idle' || moved === undefined || to < 0 || to >= dumps.length) {
            return;
        }

        dumps.splice(index, 1);
        dumps.splice(to, 0, moved);
        this.#moved = true;
        this.#update({ dumps, order: allTimed(dumps) ? 'recorded' : 'yours', stale: this.#state.report !== null, addError: null });
    }

    /** Takes the list as it is as the order the dumps were taken, as a move would; for dumps listed only by their names. */
    keepOrder(): void {
        if (this.#state.phase !== 'idle' || this.#state.order !== 'names') {
            return;
        }

        this.#moved = true;
        this.#update({ order: 'yours', addError: null });
    }

    /** Removes a dump this view added, and closes it. */
    remove(index: number): void {
        const removed = this.#state.dumps[index];
        if (this.#state.phase !== 'idle' || removed === undefined || removed.own) {
            return;
        }

        this.#update({ dumps: this.#state.dumps.filter((_, i) => i !== index), stale: this.#state.report !== null, addError: null });
        if (removed.handle !== null) {
            void this.#client.close(removed.handle).catch(() => undefined);
        }
    }

    /** Whether the dumps can be compared now: two or more, and in an order known or said, never one guessed from their names. */
    get canCompare(): boolean {
        return this.#state.phase === 'idle' && this.#state.dumps.length >= 2 && !this.orderToSay;
    }

    /** Whether the list is ordered only by the dumps' names, which the user must check before a comparison. */
    get orderToSay(): boolean {
        return this.#state.dumps.length >= 2 && this.#state.order === 'names' && !allTimed(this.#state.dumps);
    }

    /** Compares the dumps in their order; a stop keeps the last report. */
    async compare(): Promise<void> {
        const handles = this.#state.dumps.map((d) => d.handle);
        if (!this.canCompare || handles.some((h) => h === null)) {
            return;
        }

        const stop = new AbortController();
        this.#stop = stop;
        this.#update({ phase: 'comparing', error: null, stopped: false, addError: null });
        try {
            const report = await this.#client.diff({ handles: handles as string[], top: TOP }, stop.signal);
            this.#update(stop.signal.aborted ? { stopped: true } : { report, stale: false });
        } catch (error) {
            // A stop cancels the request; that is not a failure to show.
            this.#update(stop.signal.aborted ? { stopped: true } : { error: failure(error) });
        } finally {
            this.#stop = null;
            this.#update({ phase: 'idle' });
        }
    }

    stop(): void {
        this.#stop?.abort();
    }

    /** Stops what runs and closes the dumps this view opened. */
    close(): void {
        this.#closed = true;
        this.stop();
        for (const dump of this.#state.dumps) {
            if (!dump.own && dump.handle !== null) {
                void this.#client.close(dump.handle).catch(() => undefined);
            }
        }
    }

    #update(change: Partial<CompareState>): void {
        this.#state = { ...this.#state, ...change };
        for (const listener of this.#listeners) {
            listener();
        }
    }
}
