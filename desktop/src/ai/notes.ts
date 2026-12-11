import { HostError, type HostClient } from '../host/client';
import type { Explanation, ModelChoice } from '../host/protocol';

/** What a note is about: the verdict, or one finding. */
export type NoteTarget = { readonly kind: 'verdict' } | { readonly kind: 'finding'; readonly findingId: string };

export const targetKey = (target: NoteTarget): string => (target.kind === 'verdict' ? 'verdict' : `finding:${target.findingId}`);

/** What the user chose to send besides the report summary. */
export interface SendOptions {
    readonly question: string;
    readonly includeExceptionMessages: boolean;
    readonly includePaths: boolean;
}

/**
 * `preparing`: the host prepares what would be sent; `preview`: the user sees it and has sent nothing; `asking`: sent,
 * waiting for the model; `done`: the model answered (`answer` says whether it could); `failed`: the host refused or the
 * request failed; `stopped`: the user stopped the wait.
 */
export type NotePhase = 'preparing' | 'preview' | 'asking' | 'done' | 'failed' | 'stopped';

export interface NoteFailure {
    readonly message: string;
    readonly hint: string | null;
}

/** One question to a model, from its preview to its answer; a new object on every change. */
export interface NoteState {
    readonly target: NoteTarget;
    readonly phase: NotePhase;
    readonly options: SendOptions;
    /** What would be sent with `options`; null while it is prepared, or when it could not be. */
    readonly preview: Explanation | null;
    /** The explanation of the request that was sent; it records what was sent, also when the model failed. */
    readonly answer: Explanation | null;
    readonly error: NoteFailure | null;
}

const failure = (error: unknown): NoteFailure =>
    error instanceof HostError
        ? { message: error.message, hint: error.detail?.hint ?? null }
        : { message: error instanceof Error ? error.message : String(error), hint: null };

/** One question to a model about the report of one dump. Nothing is sent before `send`. */
export class Note {
    readonly #client: HostClient;
    readonly #handle: string;
    readonly #model: ModelChoice;
    readonly #listeners = new Set<() => void>();
    readonly #stop = new AbortController();
    #state: NoteState;
    #preparing = 0;
    #sent = false;

    constructor(client: HostClient, handle: string, model: ModelChoice, target: NoteTarget) {
        this.#client = client;
        this.#handle = handle;
        this.#model = model;
        this.#state = {
            target,
            phase: 'preparing',
            options: { question: '', includeExceptionMessages: false, includePaths: false },
            preview: null,
            answer: null,
            error: null,
        };
        void this.#prepare();
    }

    readonly subscribe = (listener: () => void): (() => void) => {
        this.#listeners.add(listener);
        return () => {
            this.#listeners.delete(listener);
        };
    };

    readonly getSnapshot = (): NoteState => this.#state;

    get state(): NoteState {
        return this.#state;
    }

    /** Prepares the preview again for other options; only before sending. */
    setOptions(change: Partial<SendOptions>): void {
        if (this.#sent) {
            return;
        }

        this.#update({ options: { ...this.#state.options, ...change }, phase: 'preparing' });
        void this.#prepare();
    }

    /** Asks the model with the options of the preview the user saw. */
    async send(): Promise<void> {
        if (this.#state.phase !== 'preview') {
            return;
        }

        this.#sent = true;
        this.#update({ phase: 'asking', error: null });
        try {
            const answer = await this.#client.explain({ ...this.#params(), send: true }, this.#stop.signal);
            this.#update({ phase: this.#stop.signal.aborted ? 'stopped' : 'done', answer });
        } catch (error) {
            this.#update(this.#stop.signal.aborted ? { phase: 'stopped' } : { phase: 'failed', error: failure(error) });
        }
    }

    /** Stops waiting for the model; the host cancels the request. */
    stop(): void {
        if (!this.#stop.signal.aborted) {
            this.#stop.abort();
        }
    }

    #params() {
        const { question, includeExceptionMessages, includePaths } = this.#state.options;
        const target = this.#state.target;
        return {
            handle: this.#handle,
            ...this.#model,
            ...(question.trim() === '' ? {} : { question: question.trim() }),
            ...(target.kind === 'finding' ? { findingIds: [target.findingId] } : {}),
            includeExceptionMessages,
            includePaths,
        };
    }

    // Only the latest preparation counts: the options may change while one is on its way.
    async #prepare(): Promise<void> {
        const attempt = ++this.#preparing;
        try {
            const preview = await this.#client.explain({ ...this.#params(), send: false });
            if (attempt === this.#preparing && this.#state.phase === 'preparing') {
                this.#update({ phase: 'preview', preview, error: null });
            }
        } catch (error) {
            if (attempt === this.#preparing && this.#state.phase === 'preparing') {
                this.#update({ phase: 'failed', preview: null, error: failure(error) });
            }
        }
    }

    #update(change: Partial<NoteState>): void {
        this.#state = { ...this.#state, ...change };
        for (const listener of this.#listeners) {
            listener();
        }
    }
}

/** The notes of one report: the one being previewed, and those sent, by what they are about. */
export interface NotesState {
    readonly draft: Note | null;
    readonly notes: ReadonlyMap<string, Note>;
}

/**
 * The AI notes of one dump's report. A note is first a draft, which the user previews and then sends or drops; a sent
 * note replaces the earlier note on the same thing.
 */
export class AiNotes {
    readonly #client: HostClient;
    readonly #handle: string;
    readonly #listeners = new Set<() => void>();
    #state: NotesState = { draft: null, notes: new Map() };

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

    readonly getSnapshot = (): NotesState => this.#state;

    /** Starts a draft about `target`, with the model `model`; the host prepares what would be sent. */
    ask(target: NoteTarget, model: ModelChoice): Note {
        const draft = new Note(this.#client, this.#handle, model, target);
        this.#update({ draft });
        return draft;
    }

    /** Drops the draft; nothing was sent. */
    discardDraft(): void {
        this.#update({ draft: null });
    }

    /** Sends the draft, if its preview is ready, and shows it as the note on its target. */
    send(): void {
        const draft = this.#state.draft;
        if (draft?.state.phase !== 'preview') {
            return;
        }

        const key = targetKey(draft.state.target);
        this.#state.notes.get(key)?.stop();
        const notes = new Map(this.#state.notes);
        notes.set(key, draft);
        this.#update({ draft: null, notes });
        void draft.send();
    }

    /** Removes a note, and stops waiting for its answer. */
    dismiss(target: NoteTarget): void {
        const key = targetKey(target);
        const note = this.#state.notes.get(key);
        if (note === undefined) {
            return;
        }

        note.stop();
        const notes = new Map(this.#state.notes);
        notes.delete(key);
        this.#update({ notes });
    }

    /** Stops every wait; the report is being left. */
    close(): void {
        for (const note of this.#state.notes.values()) {
            note.stop();
        }
    }

    #update(change: Partial<NotesState>): void {
        this.#state = { ...this.#state, ...change };
        for (const listener of this.#listeners) {
            listener();
        }
    }
}
