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

type Host = { kind: 'connecting' } | { kind: 'ready'; client: HostClient; catalog: RuleCatalog } | { kind: 'unavailable'; message: string };

// One host at a time for the page: React may run effects twice in development, and a second host would be wasted.
let connecting: Promise<{ client: HostClient; catalog: RuleCatalog }> | undefined;
const connect = () =>
    (connecting ??= HostClient.connect(inTauri() ? tauriTransport() : relayTransport()).then(async (client) => ({ client, catalog: await client.rules() })));

export function App() {
    const [host, setHost] = useState<Host>({ kind: 'connecting' });
    const expert = useExpert();
    const ai = useAiSettings();
    const aiNow = useAiState(ai, host.kind === 'ready' ? host.client : null);
    const [session, setSession] = useState<AnalysisSession | null>(null);
    const [attempt, setAttempt] = useState(0);
    // The session on screen, also for callbacks that outlive a render, such as a dump the system asks to open.
    const shown = useRef<AnalysisSession | null>(null);

    useEffect(() => {
        let current = true;
        let stopListening: () => void = () => undefined;
        connect().then(
            ({ client, catalog }) => {
                if (!current) {
                    return;
                }

                setHost({ kind: 'ready', client, catalog });
                // A host that ends later takes every open dump with it: the page says so instead of failing each request.
                stopListening = client.onClose((error) => {
                    connecting = undefined;
                    shown.current = null;
                    setSession(null);
                    setHost({ kind: 'unavailable', message: error.message });
                });
            },
            (error: unknown) => {
                connecting = undefined;
                if (current) {
                    setHost({ kind: 'unavailable', message: error instanceof Error ? error.message : String(error) });
                }
            },
        );
        return () => {
            current = false;
            stopListening();
        };
    }, [attempt]);

    const show = useCallback((next: AnalysisSession | null) => {
        shown.current = next;
        setSession(next);
    }, []);

    const open = useCallback(
        (path: string) => {
            if (host.kind !== 'ready') {
                return;
            }

            // The page shows one dump. The previous one is closed first: opening the same dump again returns the same
            // handle, which a later close would take from the new session.
            const previous = shown.current;
            show(null);
            void (previous?.close() ?? Promise.resolve()).then(() => show(AnalysisSession.start(host.client, path)));
        },
        [host, show],
    );

    const done = useCallback(() => {
        void shown.current?.close();
        show(null);
    }, [show]);

    // A dump opened with the app, as from "Open with", replaces the one on screen.
    useEffect(() => {
        if (host.kind !== 'ready') {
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
    }, [host, open]);

    return (
        <div className="app">
            <header className="bar">
                <span className="brand">DumpMiner</span>
                {host.kind === 'ready' && <span className="mute small">{host.client.info.hostVersion.split('+')[0]}</span>}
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
            <AiSettingsDialog client={host.kind === 'ready' ? host.client : null} onSetKey={keyWindow()} />
            <SettingsDialog />
            {host.kind === 'connecting' && (
                <main className="screen">
                    <p role="status">Starting DumpMiner…</p>
                </main>
            )}
            {host.kind === 'unavailable' && (
                <Unavailable
                    message={host.message}
                    onRetry={() => {
                        setHost({ kind: 'connecting' });
                        setAttempt((n) => n + 1);
                    }}
                />
            )}
            {host.kind === 'ready' &&
                (session === null ? (
                    <OpenScreen onOpen={open} />
                ) : (
                    <AnalysisScreen key={session.id} session={session} catalog={host.catalog} onDone={done} onAgain={() => open(session.state.path)} />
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
