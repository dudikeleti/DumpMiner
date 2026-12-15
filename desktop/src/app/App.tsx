import { useCallback, useEffect, useRef, useState } from 'react';
import { Button, ToggleButton, Tooltip, TooltipTrigger } from 'react-aria-components';
import { AiSettingsDialog } from '../ai/AiSettingsDialog';
import { keyWindow } from '../ai/key-window';
import { useAiState } from '../ai/model-check';
import { showAiSettings, useAiSettings } from '../ai/settings';
import { setExpert, useExpert } from './expert';
import { SettingsDialog, showSettings } from './SettingsDialog';
import { HostClient } from '../host/client';
import type { RuleCatalog } from '../host/protocol';
import { watchOpenedPaths } from '../host/opened';
import { relayTransport } from '../host/relay-transport';
import { inTauri, tauriTransport } from '../host/tauri-transport';
import { AnalysisSession } from './analysis-session';
import { AnalysisScreen } from './AnalysisScreen';
import { OpenScreen } from './OpenScreen';
import { UpdateControl } from './UpdateControl';
import { canUpdate } from '../host/updates';
import { hostSymbols, sameSymbols, setAppliedSymbols, useSymbolSettings, type HostSymbols } from './symbols';

type Host =
    { kind: 'connecting' } | { kind: 'ready'; client: HostClient; catalog: RuleCatalog; symbols: HostSymbols } | { kind: 'unavailable'; message: string };

interface Connection {
    client: HostClient;
    catalog: RuleCatalog;
    symbols: HostSymbols;
}

// One host at a time for the page: React may run effects twice in development, and a second host would be wasted.
// A host asked for with other symbol options replaces the one before, which stops first: the shell runs one host, and
// a stop that came later would end the new one.
let connecting: { symbols: HostSymbols; promise: Promise<Connection> } | undefined;
const connect = (symbols: HostSymbols): Promise<Connection> => {
    if (connecting !== undefined && sameSymbols(connecting.symbols, symbols)) {
        return connecting.promise;
    }

    const previous = connecting?.promise.then(
        ({ client }) => client.stop(),
        () => undefined,
    );
    const promise = (previous ?? Promise.resolve())
        .then(() => HostClient.connect(inTauri() ? tauriTransport(symbols) : relayTransport(symbols)))
        .then(async (client) => ({ client, catalog: await client.rules(), symbols }));
    connecting = { symbols, promise };
    return promise;
};

/** Lets the next connect start a host again, unless a newer one is already starting. */
const forget = (promise: Promise<Connection>): void => {
    if (connecting?.promise === promise) {
        connecting = undefined;
    }
};

/** What a host starts with while the settings name a server whose address is not valid and no host runs. */
const DEFAULT_HOST_SYMBOLS: HostSymbols = { offline: false, servers: [] };

export function App() {
    const [host, setHost] = useState<Host>({ kind: 'connecting' });
    const [session, setSession] = useState<AnalysisSession | null>(null);
    // The session on screen, also for callbacks that outlive a render, such as a dump the system asks to open.
    const shown = useRef<AnalysisSession | null>(null);
    const stopListening = useRef<() => void>(() => undefined);
    // A dump asked for while the host had to start again with other symbol options, opened once it has.
    const pending = useRef<string | null>(null);

    // Symbol options apply to every dump a host opens, so other ones take a new host: at once while no dump is open,
    // else once the dump on screen closes or another one opens. Settings that are not valid yet keep the host that runs.
    const chosen = hostSymbols(useSymbolSettings());
    const running = host.kind === 'ready' ? host.symbols : null;
    const desired = (session === null || running === null) && chosen !== null ? chosen : (running ?? DEFAULT_HOST_SYMBOLS);
    const desiredKey = JSON.stringify(desired);
    const stopped = host.kind === 'unavailable';
    // A host that runs with options other than the ones asked for is on its way out.
    const shownHost: Host = host.kind === 'ready' && !sameSymbols(host.symbols, desired) ? { kind: 'connecting' } : host;
    const client = shownHost.kind === 'ready' ? shownHost.client : null;
    const expert = useExpert();
    const ai = useAiSettings();
    const aiNow = useAiState(ai, client);

    useEffect(() => {
        // After a failure the page waits for "Start again", which leaves this state.
        if (stopped) {
            return;
        }

        let current = true;
        const connection = connect(JSON.parse(desiredKey) as HostSymbols);
        connection.then(
            ({ client, catalog, symbols }) => {
                if (!current) {
                    return;
                }

                setHost({ kind: 'ready', client, catalog, symbols });
                setAppliedSymbols(symbols);
                // A host that ends later takes every open dump with it: the page says so instead of failing each request.
                stopListening.current = client.onClose((error) => {
                    forget(connection);
                    shown.current = null;
                    setSession(null);
                    setAppliedSymbols(null);
                    setHost({ kind: 'unavailable', message: error.message });
                });
            },
            (error: unknown) => {
                forget(connection);
                if (current) {
                    setAppliedSymbols(null);
                    setHost({ kind: 'unavailable', message: error instanceof Error ? error.message : String(error) });
                }
            },
        );
        return () => {
            current = false;
            stopListening.current();
            stopListening.current = () => undefined;
        };
    }, [desiredKey, stopped]);

    const show = useCallback((next: AnalysisSession | null) => {
        shown.current = next;
        setSession(next);
    }, []);

    const restart = running !== null && chosen !== null && !sameSymbols(chosen, running);
    const open = useCallback(
        (path: string) => {
            if (client === null) {
                return;
            }

            // The page shows one dump. The previous one is closed first: opening the same dump again returns the same
            // handle, which a later close would take from the new session.
            const previous = shown.current;
            show(null);
            if (restart) {
                // With no dump open, the host starts again with the options chosen; the dump opens then.
                pending.current = path;
                void previous?.close();
                return;
            }

            void (previous?.close() ?? Promise.resolve()).then(() => show(AnalysisSession.start(client, path)));
        },
        [client, show, restart],
    );

    useEffect(() => {
        const path = pending.current;
        if (path !== null && client !== null && !restart) {
            pending.current = null;
            open(path);
        }
    }, [client, restart, open]);

    const done = useCallback(() => {
        void shown.current?.close();
        show(null);
    }, [show]);

    // A dump opened with the app, as from "Open with", replaces the one on screen.
    useEffect(() => {
        if (client === null) {
            return;
        }

        let current = true;
        let stopWatching: () => void = () => undefined;
        watchOpenedPaths(([first]) => {
            if (first !== undefined) {
                open(first);
            }
        }).then(
            (stop) => {
                if (current) {
                    stopWatching = stop;
                } else {
                    stop();
                }
            },
            () => undefined,
        );
        return () => {
            current = false;
            stopWatching();
        };
    }, [client, open]);

    return (
        <div className="app">
            <header className="bar">
                <span className="brand">DumpMiner</span>
                {client !== null && <span className="mute small">{client.info.hostVersion.split('+')[0]}</span>}
                <span className="bar-actions">
                    {canUpdate() && <UpdateControl />}
                    <Button className="react-aria-Button header-button" onPress={() => showSettings(true)}>
                        Settings
                    </Button>
                    <Button
                        className={`react-aria-Button header-button ai-${aiNow.ready ? 'ready' : ai.on ? 'unready' : 'off'}`}
                        onPress={() => showAiSettings(true)}
                    >
                        AI help: {aiNow.label}
                    </Button>
                    <TooltipTrigger delay={400} closeDelay={0}>
                        <ToggleButton className="react-aria-ToggleButton expert-toggle" isSelected={expert} onChange={setExpert}>
                            Expert view
                        </ToggleButton>
                        <Tooltip className="tip" placement="bottom end" offset={6}>
                            Adds what you need to check the evidence yourself in a debugger: object addresses, OS thread IDs, stack signatures, every frame, the
                            SOS command that shows each piece of evidence, each finding and check ID, and the data as DumpMiner stores it.
                        </Tooltip>
                    </TooltipTrigger>
                </span>
            </header>
            <AiSettingsDialog client={client} onSetKey={keyWindow()} />
            <SettingsDialog />
            {shownHost.kind === 'connecting' && (
                <main className="screen">
                    <p role="status">Starting DumpMiner…</p>
                </main>
            )}
            {shownHost.kind === 'unavailable' && <Unavailable message={shownHost.message} onRetry={() => setHost({ kind: 'connecting' })} />}
            {shownHost.kind === 'ready' &&
                (session === null ? (
                    <OpenScreen onOpen={open} />
                ) : (
                    <AnalysisScreen key={session.id} session={session} catalog={shownHost.catalog} onDone={done} onAgain={() => open(session.state.path)} />
                ))}
        </div>
    );
}

function Unavailable({ message, onRetry }: { message: string; onRetry: () => void }) {
    const heading = useRef<HTMLHeadingElement>(null);
    useEffect(() => {
        heading.current?.focus();
    }, []);

    return (
        <main className="screen">
            <h1 ref={heading} tabIndex={-1}>
                DumpMiner stopped working
            </h1>
            <p role="alert">{message}</p>
            <p className="small mute">Dumps that were open are closed. Starting again opens nothing by itself.</p>
            <Button onPress={onRetry}>Start again</Button>
        </main>
    );
}
