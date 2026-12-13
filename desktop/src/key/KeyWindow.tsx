import { useEffect, useState } from 'react';
import { Button, FieldError, Form, Heading, Input, Label, Text, TextField } from 'react-aria-components';
import type { KeyShell, KeyState } from './shell';

/**
 * Where the person types the OpenAI API key. This window shows nothing from a dump, and only it may save the key: the
 * main window's page never has it. The key goes to the system's credential store, and from there to the host.
 */
export function KeyWindow({ shell }: { shell: KeyShell }) {
    const [state, setState] = useState<KeyState | null>(null);
    const [key, setKey] = useState('');
    const [error, setError] = useState<string | null>(null);
    const [busy, setBusy] = useState(false);
    const [reads, setReads] = useState(0);

    useEffect(() => {
        let current = true;
        shell
            .state()
            .then((read) => {
                if (current) {
                    setState(read);
                }
            })
            .catch((failure: unknown) => {
                if (current) {
                    setError(message(failure));
                }
            });
        return () => {
            current = false;
        };
    }, [shell, reads]);

    useEffect(() => {
        const onKey = (event: KeyboardEvent) => {
            if (event.key === 'Escape') {
                void shell.close();
            }
        };
        window.addEventListener('keydown', onKey);
        return () => {
            window.removeEventListener('keydown', onKey);
        };
    }, [shell]);

    const run = (work: () => Promise<void>) => {
        setBusy(true);
        setError(null);
        work()
            .catch((failure: unknown) => {
                setError(message(failure));
            })
            .finally(() => {
                setBusy(false);
            });
    };
    const save = () => {
        run(async () => {
            await shell.save(key);
            await shell.close();
        });
    };
    const remove = () => {
        run(async () => {
            await shell.remove();
            setReads((n) => n + 1);
        });
    };

    const saved = state?.savedEnding ?? null;
    return (
        <main className="key-window">
            <Heading level={1}>OpenAI API key</Heading>
            <p>
                Create a key at platform.openai.com, under API keys, and paste it here. DumpMiner keeps it in {state?.store ?? 'this system’s credential store'}
                , which only your user account can read, and sends it only to api.openai.com, with a report summary you chose to send.
            </p>
            <p className={state?.error != null ? 'field-error' : saved !== null ? 'setup-ok' : undefined} role="status">
                {status(state)}
            </p>
            <Form
                onSubmit={(event) => {
                    event.preventDefault();
                    save();
                }}
                validationBehavior="aria"
                validationErrors={error === null ? {} : { key: error }}
            >
                <TextField className="field" name="key" type="password" value={key} onChange={setKey} isDisabled={busy || state === null} autoFocus>
                    <Label>{saved === null ? 'Key' : 'New key'}</Label>
                    <Input spellCheck={false} autoComplete="off" placeholder="sk-…" />
                    <Text slot="description" className="small mute">
                        {saved === null ? 'It starts with sk-.' : 'It replaces the saved key.'}
                    </Text>
                    <FieldError className="field-error" />
                </TextField>
                <div className="setup-actions">
                    <Button type="submit" className="react-aria-Button" isDisabled={busy || state === null || key.trim() === ''}>
                        Save
                    </Button>
                    <Button
                        className="react-aria-Button quiet"
                        onPress={() => {
                            void shell.close();
                        }}
                    >
                        Cancel
                    </Button>
                    {saved !== null && (
                        <Button className="react-aria-Button quiet" isDisabled={busy} onPress={remove}>
                            Remove the saved key
                        </Button>
                    )}
                </div>
            </Form>
            {[error, state?.error].some(isStoreFailure) && (
                <p className="small mute">If the store stays out of reach, set OPENAI_API_KEY in DumpMiner’s environment instead: the AI settings say how.</p>
            )}
        </main>
    );
}

function status(state: KeyState | null): string {
    if (state === null) {
        return 'Checking for a saved key…';
    }

    if (state.error !== null) {
        return state.error;
    }

    const environment = 'OPENAI_API_KEY is set in DumpMiner’s environment';
    if (state.savedEnding !== null) {
        return state.environmentKey
            ? `A key ending in ${state.savedEnding} is saved, and DumpMiner uses it. ${environment} too, but the saved key comes first.`
            : `A key ending in ${state.savedEnding} is saved, and DumpMiner uses it.`;
    }

    return state.environmentKey ? `No key is saved here. ${environment}, and DumpMiner uses that key until you save one here.` : 'No key is saved yet.';
}

/** Whether the shell could not reach the store, rather than refused what was typed (src-tauri/src/keys.rs). */
function isStoreFailure(text: string | null | undefined): boolean {
    return text?.startsWith('DumpMiner could not') ?? false;
}

function message(failure: unknown): string {
    return failure instanceof Error ? failure.message : String(failure);
}
