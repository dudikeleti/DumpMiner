import { useEffect, useState } from 'react';
import { Button, Label, ListBox, ListBoxItem, Popover, ProgressBar, Select, SelectValue } from 'react-aria-components';
import type { HostClient } from '../host/client';
import type { ListedModel, ModelList } from '../host/protocol';
import { bytes } from '../report/format';
import { startDownload, stopDownload, useDownload } from './download';
import { useKeyChanges } from './key-window';
import { DEFAULT_OLLAMA_MODEL, DEFAULT_OLLAMA_MODEL_SIZE, isLocalUrl, modelChoice, setAiSettings, type AiSettings } from './settings';

/** What the host found for the chosen model place; null before it is asked. */
export type Check =
    { readonly phase: 'checking' } | { readonly phase: 'listed'; readonly list: ModelList } | { readonly phase: 'failed'; readonly message: string };

/**
 * Asks the host what the chosen place has: whether it answers, whether the key it needs is set, and its models. Asks
 * again when the place or the address changes, or `attempt` does.
 */
export function useModelCheck(client: HostClient | null, settings: AiSettings, attempt: number): Check | null {
    const { provider, endpoint } = modelChoice(settings);
    const askable = client !== null && settings.on && (settings.place !== 'local' || isLocalUrl(settings.endpoint.trim()));
    const key = askable ? JSON.stringify([settings.place, endpoint ?? null, attempt]) : null;
    const [result, setResult] = useState<{ key: string; check: Check } | null>(null);
    useEffect(() => {
        if (key === null || client === null) {
            return;
        }

        const controller = new AbortController();
        // An address is asked once the user stops typing it.
        const timer = setTimeout(
            () => {
                client
                    .models(
                        { ...(provider !== undefined && { provider }), ...(settings.place === 'local' && endpoint !== undefined && { endpoint }) },
                        controller.signal,
                    )
                    .then((list) => {
                        setResult({ key, check: { phase: 'listed', list } });
                    })
                    .catch((error: unknown) => {
                        if (!controller.signal.aborted) {
                            setResult({ key, check: { phase: 'failed', message: error instanceof Error ? error.message : String(error) } });
                        }
                    });
            },
            settings.place === 'local' ? 500 : 0,
        );
        return () => {
            clearTimeout(timer);
            controller.abort();
        };
    }, [client, key, provider, endpoint, settings.place]);
    if (key === null) {
        return null;
    }

    return result?.key === key ? result.check : { phase: 'checking' };
}

/** The state of the chosen place, its models to choose from, and what to do when something is missing. */
export function ModelSetup({ client, settings, onSetKey }: { client: HostClient | null; settings: AiSettings; onSetKey: (() => void) | null }) {
    const [attempt, setAttempt] = useState(0);
    // A key saved or removed in the key window is checked at once.
    const keyChanges = useKeyChanges();
    const check = useModelCheck(client, settings, attempt + keyChanges);
    const again = () => {
        setAttempt((n) => n + 1);
    };

    // With nothing chosen yet, the recommended model is, or else the first.
    useEffect(() => {
        const listed = check?.phase === 'listed' ? check.list.models : [];
        const first = listed.find((m) => m.recommended) ?? listed.at(0);
        if (settings.on && settings.model === '' && first !== undefined) {
            setAiSettings({ model: first.name });
        }
    }, [settings.on, settings.model, check]);

    if (!settings.on || client === null || check === null) {
        return null;
    }

    const checkAgain = (
        <Button className="react-aria-Button" onPress={again}>
            Check again
        </Button>
    );
    if (check.phase === 'checking') {
        return (
            <p className="setup status" role="status">
                Checking {where(settings)}…
            </p>
        );
    }

    if (check.phase === 'failed') {
        return (
            <div className="setup">
                <p className="field-error">{check.message}</p>
                {checkAgain}
            </div>
        );
    }

    const { list } = check;
    if (list.error !== null) {
        if (settings.place === 'openai' && !list.apiKeyFound) {
            return <KeyMissing message={list.error.message} variable={list.apiKeyVariable ?? 'OPENAI_API_KEY'} onSetKey={onSetKey} onCheck={again} />;
        }

        return (
            <div className="setup" role="status">
                <p className="field-error">{list.error.message}</p>
                {list.error.hint !== null && <p>{list.error.hint}</p>}
                {list.apiKeySource !== null && <p className="small mute">{`Sent with ${list.apiKeySource}.`}</p>}
                <div className="setup-actions">
                    {checkAgain}
                    {settings.place === 'openai' && onSetKey !== null && list.apiKeyFound && (
                        <Button className="react-aria-Button" onPress={onSetKey}>
                            Change the OpenAI key…
                        </Button>
                    )}
                </div>
            </div>
        );
    }

    const hasDefault = list.models.some((m) => m.name === DEFAULT_OLLAMA_MODEL);
    const chosenListed = list.models.some((m) => m.name === settings.model);
    return (
        <div className="setup">
            <p className="setup-ok" role="status">
                {answered(settings, list)}
            </p>
            {list.models.length === 0 ? (
                <>
                    <p>{noModels(settings)}</p>
                    {settings.place !== 'ollama' && checkAgain}
                </>
            ) : (
                <Select
                    className="field model-select"
                    value={chosenListed ? settings.model : null}
                    onChange={(key) => {
                        if (key !== null) {
                            setAiSettings({ model: String(key) });
                        }
                    }}
                    placeholder="Choose a model"
                >
                    <Label>Model</Label>
                    <Button className="react-aria-Button select-button">
                        <SelectValue />
                        <span aria-hidden="true">▾</span>
                    </Button>
                    <Popover className="select-popover">
                        <ListBox items={list.models}>{(model: ListedModel) => <ModelItem model={model} />}</ListBox>
                    </Popover>
                </Select>
            )}
            {settings.model !== '' && !chosenListed && list.models.length > 0 && (
                <p className="field-error">{`${settings.model}, chosen before, is not among these models any more: choose one of them.`}</p>
            )}
            {settings.place === 'ollama' && !hasDefault && <OllamaDownload client={client} onDone={again} />}
            {settings.place === 'openai' && onSetKey !== null && (
                <Button className="react-aria-Button quiet" onPress={onSetKey}>
                    Change the OpenAI key…
                </Button>
            )}
        </div>
    );
}

function ModelItem({ model }: { model: ListedModel }) {
    const detail = [model.recommended ? 'recommended' : null, model.sizeBytes !== null ? bytes(model.sizeBytes) : null].filter((d) => d !== null).join(', ');
    return (
        <ListBoxItem id={model.name} textValue={model.name} className="react-aria-ListBoxItem model-item">
            {model.name}
            {detail !== '' && <span className="mute"> ({detail})</span>}
        </ListBoxItem>
    );
}

/** Downloads the default model into Ollama, with its progress; it goes on while the dialog is closed. */
function OllamaDownload({ client, onDone }: { client: HostClient; onDone: () => void }) {
    const download = useDownload();
    if (download.phase === 'downloading') {
        const known = download.totalBytes > 0;
        return (
            <div className="download">
                <ProgressBar
                    className="react-aria-ProgressBar download-bar"
                    value={known ? download.completedBytes : 0}
                    maxValue={known ? download.totalBytes : 1}
                    isIndeterminate={!known}
                    valueLabel={known ? `${bytes(download.completedBytes)} of ${bytes(download.totalBytes)} so far` : download.status}
                >
                    {({ valueText }) => (
                        <>
                            <span className="small">
                                Downloading {download.model}: {valueText}
                            </span>
                            <span className="track">
                                <span
                                    className="fill"
                                    style={{ inlineSize: known ? `${String((100 * download.completedBytes) / download.totalBytes)}%` : '100%' }}
                                />
                            </span>
                        </>
                    )}
                </ProgressBar>
                <Button className="react-aria-Button quiet" onPress={stopDownload}>
                    Stop
                </Button>
            </div>
        );
    }

    return (
        <div className="download">
            <p>
                DumpMiner was tested with {DEFAULT_OLLAMA_MODEL}, which is small enough for a laptop. It takes about {DEFAULT_OLLAMA_MODEL_SIZE} of disk, and
                Ollama keeps it for every later note.
            </p>
            {download.phase === 'failed' && <p className="field-error">{`The download stopped: ${download.message}`}</p>}
            <Button
                className="react-aria-Button"
                onPress={() => {
                    void startDownload(client, DEFAULT_OLLAMA_MODEL).then((done) => {
                        // A finished download is chosen, and listed once Ollama is asked again.
                        if (done) {
                            setAiSettings({ model: DEFAULT_OLLAMA_MODEL });
                            onDone();
                        }
                    });
                }}
            >
                {download.phase === 'failed' ? `Download ${DEFAULT_OLLAMA_MODEL} again` : `Download ${DEFAULT_OLLAMA_MODEL}`}
            </Button>
        </div>
    );
}

/** No key: how to give one, in the app where it can, and through the environment everywhere. */
function KeyMissing({ message, variable, onSetKey, onCheck }: { message: string; variable: string; onSetKey: (() => void) | null; onCheck: () => void }) {
    return (
        <div className="setup" role="status">
            <p className="field-error">{message}</p>
            <p>
                Create one at platform.openai.com, under API keys.{' '}
                {onSetKey !== null ? 'Then give it to DumpMiner, which keeps it in this system’s credential store.' : `Then set ${variable} to it.`}
            </p>
            {onSetKey === null && <EnvironmentSteps variable={variable} />}
            <div className="setup-actions">
                {onSetKey !== null && (
                    <Button className="react-aria-Button" onPress={onSetKey}>
                        Set the OpenAI key…
                    </Button>
                )}
                <Button className="react-aria-Button quiet" onPress={onCheck}>
                    Check again
                </Button>
            </div>
            {onSetKey !== null && (
                <details className="small">
                    <summary>Or set {variable} in the environment</summary>
                    <EnvironmentSteps variable={variable} />
                </details>
            )}
        </div>
    );
}

/** How to set an environment variable that an app started from the desktop sees, on this system. */
function EnvironmentSteps({ variable }: { variable: string }) {
    switch (system()) {
        case 'windows':
            return (
                <p>
                    In PowerShell: <code>{`[Environment]::SetEnvironmentVariable('${variable}', 'your key', 'User')`}</code>. Then close DumpMiner and start it
                    again. Windows keeps the key in your user profile as plain text.
                </p>
            );
        case 'mac':
            return (
                <p>
                    In Terminal: <code>{`launchctl setenv ${variable} 'your key'`}</code>. Then quit DumpMiner and start it again. An app started from the Dock
                    does not see what a shell profile sets, and this lasts until the Mac restarts.
                </p>
            );
        default:
            return (
                <p>
                    Add the line <code>{`${variable}=your key`}</code> to <code>~/.config/environment.d/openai.conf</code>, then log out and in, and start
                    DumpMiner again.
                </p>
            );
    }
}

function system(): 'windows' | 'mac' | 'linux' {
    const agent = globalThis.navigator.userAgent;
    return agent.includes('Windows') ? 'windows' : agent.includes('Macintosh') || agent.includes('Mac OS') ? 'mac' : 'linux';
}

function where(settings: AiSettings): string {
    switch (settings.place) {
        case 'ollama':
            return 'Ollama on this machine';
        case 'local':
            return `the server at ${settings.endpoint.trim()}`;
        case 'openai':
            return 'OpenAI';
    }
}

function answered(settings: AiSettings, list: ModelList): string {
    switch (settings.place) {
        case 'ollama':
            return `Ollama runs on this machine, at ${list.endpoint}.`;
        case 'local':
            return `The server at ${list.endpoint} answers.`;
        case 'openai':
            return `OpenAI accepted ${list.apiKeySource ?? 'the key'}.`;
    }
}

function noModels(settings: AiSettings): string {
    switch (settings.place) {
        case 'ollama':
            return 'Ollama has no model that can answer yet.';
        case 'local':
            return 'The server lists no model that can answer. Load one in it, then check again.';
        case 'openai':
            return 'OpenAI lists no chat model for this key. Check the key’s project and its model access at platform.openai.com.';
    }
}
