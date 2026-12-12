/** Carries the host protocol's lines between the page and the host: the shell in the app, a relay in development. */
export interface Transport {
    /**
     * Starts a host for this page, after stopping the one this page had. Each line the host writes goes to onLine, in
     * order; onClose gets why the host is gone, after which no line arrives.
     */
    start(onLine: (line: string) => void, onClose: (reason: string) => void): Promise<void>;

    /** Sends one line, without its line break, to the host. */
    send(line: string): Promise<void>;

    /** Stops the host, which cancels what runs and ends its engines. */
    stop(): Promise<void>;

    /**
     * Has the shell give the host the OpenAI key saved in the app, which the page never sees; once a host has it, it
     * does nothing. Only the app has one: elsewhere the host reads its environment.
     */
    loadOpenAIKey?(): Promise<void>;
}
