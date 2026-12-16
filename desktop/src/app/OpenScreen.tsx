import { open as chooseFile } from '@tauri-apps/plugin-dialog';
import { getCurrentWebview } from '@tauri-apps/api/webview';
import { useEffect, useRef, useState } from 'react';
import { Button, FieldError, Form, Input, Label, TextField } from 'react-aria-components';
import { launchTestDump, markOpenScreenShown, reportToLaunchTest } from '../host/launch-test';
import { isFullPath } from '../host/paths';
import type { DumpList } from '../host/protocol';
import { inTauri } from '../host/tauri-transport';
import { bytes, when } from '../report/format';
import { FULL_DUMP_COMMAND, WINDOWS_FULL_DUMP_COMMAND } from '../report/reasons';
import { fileName } from './labels';

/** Why the dump at a path could not be opened, as the host said, and the dumps in it when the path is a folder. */
export interface OpenFailure {
    readonly path: string;
    readonly message: string;
    readonly hint: string | null;
    readonly folder: DumpList | null;
}

/**
 * Where a dump is chosen. It stays while the dump opens, so that a path that is no dump, such as a folder or a file of
 * another kind, is refused under the path, which stays as it was typed.
 */
export function OpenScreen({
    path,
    onPathChange,
    onOpen,
    opening,
    onStopOpening,
    failure,
}: {
    path: string;
    onPathChange: (path: string) => void;
    onOpen: (path: string) => void;
    /** Whether a dump is being opened. */
    opening: boolean;
    onStopOpening: () => void;
    failure: OpenFailure | null;
}) {
    const [dragging, setDragging] = useState(false);
    const heading = useRef<HTMLHeadingElement>(null);
    const app = inTauri();

    useEffect(() => {
        heading.current?.focus();
    }, []);

    useEffect(() => {
        if (!app) {
            return;
        }

        // The window, not the page, receives dropped files: only the shell learns their paths.
        let stop: (() => void) | undefined;
        let ended = false;
        void getCurrentWebview()
            .onDragDropEvent(({ payload }) => {
                if (payload.type === 'enter' || payload.type === 'over') {
                    setDragging(true);
                } else {
                    setDragging(false);
                    if (payload.type === 'drop' && payload.paths[0] !== undefined) {
                        onOpen(payload.paths[0]);
                    }
                }
            })
            .then((unlisten) => {
                if (ended) {
                    unlisten();
                } else {
                    stop = unlisten;
                    const dump = launchTestDump();
                    void markOpenScreenShown().then(() => {
                        if (ended) {
                            return;
                        }

                        if (dump === null) {
                            reportToLaunchTest(() => ({ screen: 'open' }));
                        } else {
                            onOpen(dump);
                        }
                    });
                }
            });
        return () => {
            ended = true;
            stop?.();
        };
    }, [app, onOpen]);

    const choose = async () => {
        const chosen = await chooseFile({ multiple: false, directory: false, title: 'Open a memory dump' });
        if (typeof chosen === 'string') {
            onOpen(chosen);
        }
    };

    return (
        <main className="screen open">
            <h1 ref={heading} tabIndex={-1}>
                Open a memory dump
            </h1>
            <div className={dragging ? 'drop dragging' : 'drop'}>
                {app ? (
                    <>
                        <p className="big">Drop a dump on this window</p>
                        <p className="mute">
                            or <Button onPress={() => void choose()}>choose a file</Button>: .dmp files, core files, and dumps from dotnet-dump, procdump,
                            createdump or Task Manager
                        </p>
                    </>
                ) : (
                    <p className="mute">The page runs in a browser here, so it cannot show a file dialog: type the dump's path below.</p>
                )}
                <Form
                    className="path"
                    onSubmit={(event) => {
                        event.preventDefault();
                        onOpen(path.trim());
                    }}
                >
                    <TextField
                        name="path"
                        value={path}
                        onChange={onPathChange}
                        isRequired
                        validate={(value) =>
                            value.trim() === '' || isFullPath(value.trim()) ? null : 'Type the full path, such as C:\\dumps\\app.dmp or /dumps/app.dmp.'
                        }
                    >
                        <Label>Full path of a dump on this machine</Label>
                        <div className="row">
                            <Input
                                spellCheck={false}
                                autoComplete="off"
                                placeholder="/dumps/app.dmp"
                                aria-describedby={failure === null ? undefined : 'open-failure'}
                            />
                            <Button type="submit">Open</Button>
                        </div>
                        <FieldError />
                    </TextField>
                </Form>
                {opening && (
                    <div className="row">
                        <p role="status">Opening the dump and its runtime&apos;s debugging component…</p>
                        <Button className="react-aria-Button quiet" onPress={onStopOpening}>
                            Stop
                        </Button>
                    </div>
                )}
                {failure !== null && <Failure failure={failure} onOpen={onOpen} />}
            </div>
            <div className="cols">
                <section className="box" aria-labelledby="which">
                    <h2 id="which">Which dump to take</h2>
                    <ul className="plain small">
                        <li>
                            <b>Full dump</b>: everything DumpMiner can check. Take a full dump: <code>{FULL_DUMP_COMMAND}</code>, or on Windows{' '}
                            <code>{WINDOWS_FULL_DUMP_COMMAND}</code> or Task Manager&apos;s Create dump file.
                        </li>
                        <li>
                            <b>Minidump or triage dump</b>: threads and the exception, not the heap. A crash can be diagnosed from one; hangs and memory
                            problems need a full dump.
                        </li>
                        <li>
                            <b>Several dumps of one process</b>, minutes apart: needed to tell a leak from a cache warming up.
                        </li>
                    </ul>
                </section>
                <section className="box alt" aria-labelledby="leaves">
                    <h2 id="leaves">What leaves this machine</h2>
                    <p className="small">
                        Nothing from the dump. To read a .NET dump, DumpMiner needs the runtime&apos;s debugging component (DAC). When no matching one is
                        installed here, it downloads it from Microsoft&apos;s symbol server, which learns only which runtime build the dump used.
                    </p>
                </section>
            </div>
        </main>
    );
}

/** The host's reason, under the path; for a folder, its dumps, each opened with a press. */
function Failure({ failure, onOpen }: { failure: OpenFailure; onOpen: (path: string) => void }) {
    const { folder } = failure;
    return (
        <div id="open-failure" className="open-failure">
            <p className="field-error" role="alert">
                {failure.message}
                {failure.hint !== null && ` ${failure.hint}`}
            </p>
            {folder !== null &&
                (folder.dumps.length === 0 ? (
                    <p className="small">
                        No dump is in this folder. DumpMiner knows a dump by its first bytes, whatever its name, and looks at the files in the folder only, not
                        in the folders inside it.
                    </p>
                ) : (
                    <>
                        <p className="small" id="in-folder">
                            {folder.truncated
                                ? `The ${String(folder.dumps.length)} dumps written last in this folder, which holds more:`
                                : folder.dumps.length === 1
                                  ? 'The dump in this folder:'
                                  : 'The dumps in this folder, the one written last first:'}
                        </p>
                        <ul className="plain small" aria-labelledby="in-folder">
                            {folder.dumps.map((dump) => (
                                <li key={dump.path}>
                                    <Button className="react-aria-Button link" onPress={() => onOpen(dump.path)}>
                                        {fileName(dump.path)}
                                    </Button>{' '}
                                    <span className="mute">
                                        {bytes(dump.bytes)} · written {when(dump.modifiedAt)}
                                    </span>
                                </li>
                            ))}
                        </ul>
                    </>
                ))}
        </div>
    );
}
