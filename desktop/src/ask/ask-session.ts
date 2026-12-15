import { HostError, type HostClient } from '../host/client';
import type { AskProgress, Investigation, InvestigationPlace, InvestigationStep, ModelChoice } from '../host/protocol';

/** What the tools may give the model besides what they always give. */
export interface Privacy {
    readonly includePaths: boolean;
    readonly includeExceptionMessages: boolean;
    readonly includeObjectContents: boolean;
}

/** A model on this machine reads everything the tools show: nothing leaves the machine. */
export const EVERYTHING: Privacy = { includePaths: true, includeExceptionMessages: true, includeObjectContents: true };

/** Before anything goes to a service on the internet, the user chooses what else may go; nothing until they do. */
export const NOTHING_MORE: Privacy = { includePaths: false, includeExceptionMessages: false, includeObjectContents: false };

export interface Failure {
    readonly message: string;
    readonly hint: string | null;
}

/** A tool call of the question being answered: running while `result` is null. */
export interface LiveStep {
    readonly observationId: string;
    readonly origin: InvestigationStep['origin'];
    readonly tool: string;
    readonly arguments: Readonly<Record<string, unknown>>;
    /** Why the model asked for it; null for a call DumpMiner chose. */
    readonly reason: string | null;
    readonly result: InvestigationStep | null;
}

/**
 * `asking`: tools run and the model thinks; `done`: the model answered (the answer says whether it could tell);
 * `failed`: the host refused, the model failed, or its answer was unusable; `stopped`: the user stopped it.
 */
export type ExchangePhase = 'asking' | 'done' | 'failed' | 'stopped';

/** One question and its answer, a new object on every change. */
export interface Exchange {
    readonly id: number;
    readonly question: string;
    /** What the question is about; null for the whole dump. */
    readonly place: InvestigationPlace | null;
    readonly phase: ExchangePhase;
    readonly steps: readonly LiveStep[];
    /** The request to the model being waited for, counted from 1; null while a tool runs, and after the answer. */
    readonly asking: number | null;
    /** How many of the steps went in the latest request to the model. */
    readonly sent: number;
    /**
     * How many of the steps the model is known to have read: those of a request it answered. A request that failed, or
     * was stopped, leaves the steps it carried unread.
     */
    readonly reached: number;
    /** The host's record of the question; it records what was sent also when the model failed. */
    readonly investigation: Investigation | null;
    readonly error: Failure | null;
}

/** A first question to a service on the internet, which the user sees before anything is sent. */
export interface Draft {
    readonly question: string;
    readonly place: InvestigationPlace | null;
    readonly privacy: Privacy;
    readonly phase: 'preparing' | 'preview' | 'failed';
    /** What the first request would send; null while it is prepared, or when it could not be. */
    readonly preview: Investigation | null;
    readonly error: Failure | null;
}

export interface AskState {
    /** The questions of the conversation, oldest first. */
    readonly exchanges: readonly Exchange[];
    /** Whether the next question follows the conversation: false before its first answer, and after a failure. */
    readonly follows: boolean;
    readonly draft: Draft | null;
}

/** The most tool calls the model may choose for one question, as the host's default. */
export const MAX_TOOL_CALLS = 8;

/** The most characters of a question, as the host allows. */
export const MAX_QUESTION = 2000;

const failure = (error: unknown): Failure =>
    error instanceof HostError
        ? { message: error.message, hint: error.detail?.hint ?? null }
        : { message: error instanceof Error ? error.message : String(error), hint: null };

const modelKey = (model: ModelChoice): string => JSON.stringify([model.provider ?? null, model.model ?? null, model.endpoint ?? null]);

/**
 * The conversation with a model about one open dump. The model answers each question with DumpMiner's tools on the
 * dump. A question follows the conversation, with its model and privacy settings, once the last one was answered; a
 * question that fails or is stopped ends it, and the next starts a new one.
 */
export class AskSession {
    readonly #client: HostClient;
    readonly #handle: string;
    readonly #listeners = new Set<() => void>();
    #state: AskState = { exchanges: [], follows: false, draft: null };
    // The model and privacy settings the conversation started with; null when there is none.
    #conversation: { key: string; model: ModelChoice; privacy: Privacy } | null = null;
    #draftTerms: { model: ModelChoice; privacy: Privacy } | null = null;
    #stop: AbortController | null = null;
    #preparing = 0;
    #next = 1;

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

    readonly getSnapshot = (): AskState => this.#state;

    get state(): AskState {
        return this.#state;
    }

    /** Whether a question is being answered; the host answers one question about a dump at a time. */
    get busy(): boolean {
        return this.#state.exchanges.at(-1)?.phase === 'asking';
    }

    /** Whether a question to this model would follow the conversation rather than start a new one. */
    follows(model: ModelChoice): boolean {
        return this.#state.follows && this.#conversation !== null && this.#conversation.key === modelKey(model);
    }

    /** What the tools may give the model in the conversation; null when there is none to follow. */
    get privacy(): Privacy | null {
        return this.#state.follows ? (this.#conversation?.privacy ?? null) : null;
    }

    /** Asks the first question of a new conversation now, with nothing shown first. */
    ask(question: string, place: InvestigationPlace | null, model: ModelChoice, privacy: Privacy): void {
        if (this.busy || question.trim() === '') {
            return;
        }

        void this.#ask(question.trim(), place, model, privacy, false);
    }

    /** Asks a question that follows the conversation, with its model and privacy settings. */
    followUp(question: string, place: InvestigationPlace | null): void {
        const conversation = this.#conversation;
        if (this.busy || question.trim() === '' || !this.#state.follows || conversation === null) {
            return;
        }

        void this.#ask(question.trim(), place, conversation.model, conversation.privacy, true);
    }

    /** Prepares a new conversation's first question and shows what it would send; nothing is sent before `send`. */
    prepare(question: string, place: InvestigationPlace | null, model: ModelChoice, privacy: Privacy): void {
        if (this.busy || question.trim() === '') {
            return;
        }

        this.#draftTerms = { model, privacy };
        this.#update({ draft: { question: question.trim(), place, privacy, phase: 'preparing', preview: null, error: null } });
        void this.#prepare();
    }

    /** Prepares the draft again with other privacy settings. */
    setDraftPrivacy(change: Partial<Privacy>): void {
        const draft = this.#state.draft;
        if (draft === null || this.#draftTerms === null) {
            return;
        }

        const privacy = { ...draft.privacy, ...change };
        this.#draftTerms = { ...this.#draftTerms, privacy };
        this.#update({ draft: { ...draft, privacy, phase: 'preparing' } });
        void this.#prepare();
    }

    /** Drops the draft; nothing was sent. */
    discardDraft(): void {
        this.#preparing++;
        this.#update({ draft: null });
    }

    /** Sends the draft whose preview the user saw, as the first question of a new conversation. */
    send(): void {
        const draft = this.#state.draft;
        const terms = this.#draftTerms;
        if (draft?.phase !== 'preview' || terms === null || this.busy) {
            return;
        }

        this.#update({ draft: null });
        void this.#ask(draft.question, draft.place, terms.model, terms.privacy, false);
    }

    /** Stops waiting for the answer; the host cancels the question. */
    stop(): void {
        this.#stop?.abort();
    }

    /** Forgets the conversation: the next question starts a new one. */
    restart(): void {
        this.stop();
        this.#conversation = null;
        this.#update({ exchanges: [], follows: false, draft: null });
    }

    /** Stops every wait; the dump is being closed. */
    close(): void {
        this.stop();
    }

    async #ask(question: string, place: InvestigationPlace | null, model: ModelChoice, privacy: Privacy, follows: boolean): Promise<void> {
        const stop = new AbortController();
        this.#stop = stop;
        const id = this.#next++;
        let exchange: Exchange = { id, question, place, phase: 'asking', steps: [], asking: null, sent: 0, reached: 0, investigation: null, error: null };
        const exchanges = follows ? this.#state.exchanges : [];
        const change = (next: Partial<Exchange>) => {
            exchange = { ...exchange, ...next };
            this.#update({ exchanges: [...this.#state.exchanges.filter((e) => e.id !== id), exchange] });
        };
        // Until the answer comes, nothing can follow; a new conversation replaces the earlier one once it is asked.
        if (!follows) {
            this.#conversation = { key: modelKey(model), model, privacy };
        }

        this.#update({ exchanges: [...exchanges, exchange], follows: false });
        try {
            const investigation = await this.#client.ask(
                {
                    handle: this.#handle,
                    question,
                    ...(place === null ? {} : { place }),
                    ...(follows ? { continue: true } : {}),
                    maxToolCalls: MAX_TOOL_CALLS,
                    ...privacy,
                    ...model,
                    send: true,
                },
                (progress) => {
                    change(progressed(exchange, progress));
                },
                stop.signal,
            );
            if (stop.signal.aborted) {
                change({ phase: 'stopped', asking: null });
            } else if (investigation.status === 'complete') {
                change({ phase: 'done', asking: null, reached: exchange.steps.length, investigation });
                this.#update({ follows: true });
            } else {
                change({
                    phase: 'failed',
                    asking: null,
                    investigation,
                    error: investigation.error ?? { message: 'The model gave no usable answer.', hint: null },
                });
            }
        } catch (error) {
            change(stop.signal.aborted ? { phase: 'stopped', asking: null } : { phase: 'failed', asking: null, error: failure(error) });
        } finally {
            if (this.#stop === stop) {
                this.#stop = null;
            }
        }
    }

    // Only the latest preparation counts: the settings may change while one is on its way.
    async #prepare(): Promise<void> {
        const attempt = ++this.#preparing;
        const draft = this.#state.draft;
        const terms = this.#draftTerms;
        if (draft === null || terms === null) {
            return;
        }

        try {
            const preview = await this.#client.ask(
                {
                    handle: this.#handle,
                    question: draft.question,
                    ...(draft.place === null ? {} : { place: draft.place }),
                    maxToolCalls: MAX_TOOL_CALLS,
                    ...terms.privacy,
                    ...terms.model,
                    send: false,
                },
                () => undefined,
            );
            this.#settle(attempt, { phase: 'preview', preview, error: null });
        } catch (error) {
            this.#settle(attempt, { phase: 'failed', preview: null, error: failure(error) });
        }
    }

    #settle(attempt: number, change: Partial<Draft>): void {
        const draft = this.#state.draft;
        if (attempt === this.#preparing && draft?.phase === 'preparing') {
            this.#update({ draft: { ...draft, ...change } });
        }
    }

    #update(change: Partial<AskState>): void {
        this.#state = { ...this.#state, ...change };
        for (const listener of this.#listeners) {
            listener();
        }
    }
}

/** What a progress notification changes in the question it is about. */
export function progressed(exchange: Exchange, progress: AskProgress): Partial<Exchange> {
    if (progress.calling !== null) {
        const { observationId, origin, tool, arguments: args, reason } = progress.calling;
        return {
            asking: null,
            // A call the model asked for answers the request before it, so the model read what that request carried.
            ...(origin === 'model' && { reached: Math.max(exchange.reached, exchange.sent) }),
            steps: [...exchange.steps, { observationId, origin, tool, arguments: args, reason, result: null }],
        };
    }

    if (progress.called !== null) {
        const called = progress.called;
        const known = exchange.steps.some((s) => s.observationId === called.observationId);
        return {
            steps: known
                ? exchange.steps.map((s) => (s.observationId === called.observationId ? { ...s, result: called } : s))
                : [
                      ...exchange.steps,
                      {
                          observationId: called.observationId,
                          origin: called.origin,
                          tool: called.tool,
                          arguments: (called.arguments ?? {}) as Record<string, unknown>,
                          reason: called.reason,
                          result: called,
                      },
                  ],
        };
    }

    return progress.asking === null ? {} : { asking: progress.asking, sent: exchange.steps.length };
}
