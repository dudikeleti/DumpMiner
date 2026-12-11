import { open as chooseFile } from '@tauri-apps/plugin-dialog';
import { getCurrentWebview } from '@tauri-apps/api/webview';
import { useEffect, useRef, useState } from 'react';
import { Button, FieldError, Form, Input, Label, TextField } from 'react-aria-components';
import { launchTestDump, markOpenScreenShown, reportToLaunchTest } from '../host/launch-test';
import { inTauri } from '../host/tauri-transport';

/** A full path on Windows (C:\ or C:/) or elsewhere (/). The host checks again and refuses network paths. */
const isFullPath = (path: string): boolean => /^[A-Za-z]:[\\/]/.test(path) || path.startsWith('/');

export function OpenScreen({ onOpen }: { onOpen: (path: string) => void }) {
    const [path, setPath] = useState('');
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
                        onChange={setPath}
                        isRequired
                        validate={(value) =>
                            value.trim() === '' || isFullPath(value.trim()) ? null : 'Type the full path, such as C:\\dumps\\app.dmp or /dumps/app.dmp.'
                        }
                    >
                        <Label>Full path of a dump on this machine</Label>
                        <div className="row">
                            <Input spellCheck={false} autoComplete="off" placeholder="/dumps/app.dmp" />
                            <Button type="submit">Open</Button>
                        </div>
                        <FieldError />
                    </TextField>
                </Form>
            </div>
            <div className="cols">
                <section className="box" aria-labelledby="which">
                    <h2 id="which">Which dump to take</h2>
                    <ul className="plain small">
                        <li>
                            <b>Full dump</b>: everything DumpMiner can check. <code>dotnet-dump collect --type Full -p &lt;pid&gt;</code>,{' '}
                            <code>procdump -ma &lt;pid&gt;</code>, or Task Manager, Create dump file.
                        </li>
                        <li>
                            <b>Minidump or triage dump</b>: threads and the exception, not the heap. Hangs and crashes can be diagnosed; memory problems cannot
                            be ruled out.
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
