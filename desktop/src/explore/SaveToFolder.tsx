import { open as chooseFolder } from '@tauri-apps/plugin-dialog';
import { useState, type ReactNode } from 'react';
import { Button, FieldError, Form, Input, Label, TextField } from 'react-aria-components';
import { HostError } from '../host/client';
import { isFullPath } from '../host/paths';
import { inTauri } from '../host/tauri-transport';

/** Where a save stands: not asked, writing, written with what the host returned, or failed. */
export type Saving<T> =
    | { readonly status: 'idle' }
    | { readonly status: 'saving' }
    | { readonly status: 'saved'; readonly result: T }
    | { readonly status: 'failed'; readonly message: string; readonly hint: string | null };

/** A save into a folder the user chooses, and where it stands. Each save writes new files, so nothing is kept. */
export function useSave<T>(write: (folder: string) => Promise<T>): [Saving<T>, (folder: string) => void] {
    const [saving, setSaving] = useState<Saving<T>>({ status: 'idle' });
    const save = (folder: string) => {
        setSaving({ status: 'saving' });
        write(folder).then(
            (result) => setSaving({ status: 'saved', result }),
            (error: unknown) =>
                setSaving({
                    status: 'failed',
                    message: error instanceof Error ? error.message : String(error),
                    hint: error instanceof HostError ? (error.detail?.hint ?? null) : null,
                }),
        );
    };
    return [saving, save];
}

/**
 * Asks for the folder to save in: the system's folder dialog in the app; in a browser, which has none, its typed
 * path. `action` names what the button does, such as "Save the object"; a `quiet` button leaves the fill to the page's
 * first action.
 */
export function FolderChoice({
    action,
    title,
    isDisabled,
    onFolder,
    quiet = false,
}: {
    action: string;
    /** The title of the folder dialog. */
    title: string;
    isDisabled: boolean;
    onFolder: (folder: string) => void;
    quiet?: boolean;
}) {
    const className = quiet ? 'react-aria-Button quiet' : 'react-aria-Button';
    const [folder, setFolder] = useState('');
    if (inTauri()) {
        const choose = async () => {
            const chosen = await chooseFolder({ multiple: false, directory: true, title });
            if (typeof chosen === 'string') {
                onFolder(chosen);
            }
        };
        return (
            <Button className={className} isDisabled={isDisabled} onPress={() => void choose()}>
                {action}…
            </Button>
        );
    }

    return (
        <Form
            className="path"
            onSubmit={(event) => {
                event.preventDefault();
                onFolder(folder.trim());
            }}
        >
            <TextField
                name="folder"
                value={folder}
                onChange={setFolder}
                isRequired
                validate={(value) => (value.trim() === '' || isFullPath(value.trim()) ? null : 'Type the full path, such as C:\\saved or /home/me/saved.')}
            >
                <Label>Full path of a folder on this machine</Label>
                <div className="row">
                    <Input spellCheck={false} autoComplete="off" placeholder="/home/me/saved" />
                    <Button className={className} type="submit" isDisabled={isDisabled}>
                        {action}
                    </Button>
                </div>
                <FieldError />
            </TextField>
        </Form>
    );
}

/** What a save came to: still writing, why it failed, or what it wrote. */
export function SaveOutcome<T>({ saving, children }: { saving: Saving<T>; children: (result: T) => ReactNode }) {
    switch (saving.status) {
        case 'idle':
            return null;
        case 'saving':
            return (
                <p className="status" role="status">
                    Writing…
                </p>
            );
        case 'failed':
            return (
                <div className="banner error" role="alert">
                    <p>{saving.message}</p>
                    {saving.hint !== null && <p className="small">{saving.hint}</p>}
                </div>
            );
        case 'saved':
            return <div role="status">{children(saving.result)}</div>;
    }
}
