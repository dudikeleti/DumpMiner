import { useEffect, useState, useSyncExternalStore } from 'react';
import { Button, CheckboxButton, CheckboxField, Dialog, Heading, Label, Modal, ModalOverlay, Text, TextArea, TextField } from 'react-aria-components';
import { destination, SentText } from './MarginNote';
import type { AiNotes, Note } from './notes';
import { showAiSettings } from './settings';

const MAX_QUESTION = 2000;

/**
 * The privacy preview: before anything leaves DumpMiner, the user sees where it goes and exactly what it is, chooses
 * whether exception messages and file paths go too, and sends it or not. Nothing is sent from anywhere else.
 */
export function PrivacyPreview({ notes }: { notes: AiNotes }) {
    const { draft } = useSyncExternalStore(notes.subscribe, notes.getSnapshot, notes.getSnapshot);
    return (
        <ModalOverlay
            className="drawer-overlay"
            isDismissable
            isOpen={draft !== null}
            onOpenChange={(isOpen) => {
                if (!isOpen) {
                    notes.discardDraft();
                }
            }}
        >
            <Modal className="drawer">
                <Dialog className="drawer-dialog preview">
                    {draft !== null && (
                        <PreviewBody
                            key={draft.state.target.kind === 'verdict' ? 'verdict' : draft.state.target.findingId}
                            note={draft}
                            onSend={() => {
                                notes.send();
                            }}
                        />
                    )}
                </Dialog>
            </Modal>
        </ModalOverlay>
    );
}

function PreviewBody({ note, onSend }: { note: Note; onSend: () => void }) {
    const state = useSyncExternalStore(note.subscribe, note.getSnapshot, note.getSnapshot);
    const [question, setQuestion] = useState(state.options.question);
    const pending = question !== state.options.question;

    // The question is part of what is sent, so the preview is prepared again once typing pauses.
    useEffect(() => {
        if (!pending) {
            return;
        }

        const timer = setTimeout(() => {
            note.setOptions({ question });
        }, 400);
        return () => {
            clearTimeout(timer);
        };
    }, [note, question, pending]);

    const preview = state.preview;
    const ready = state.phase === 'preview' && !pending && preview !== null;
    return (
        <>
            <div className="drawer-head">
                <Heading slot="title">Before anything is sent</Heading>
                <Button slot="close" className="react-aria-Button quiet">
                    Cancel
                </Button>
            </div>
            <p className="small mute">
                A language model will explain {state.target.kind === 'verdict' ? 'the verdict and the findings' : 'this finding'} in plain words. It only
                explains: the verdict and the findings come from the checks and stay as they are.
            </p>
            {preview !== null && (
                <div className={preview.model.isLocal ? 'box' : 'banner'} role="note">
                    <p>
                        To <b>{preview.model.name}</b>, {destination(preview.model)}.
                    </p>
                    <p className="small">
                        {preview.model.isLocal
                            ? 'Nothing leaves this machine.'
                            : 'The text below leaves this machine. Type and method names, thread IDs and addresses are in it: they are what the explanation is about.'}
                    </p>
                </div>
            )}
            {state.phase === 'failed' && state.error !== null && (
                <div className="banner error" role="alert">
                    <p>{state.error.message}</p>
                    {state.error.hint !== null && <p className="small">{state.error.hint}</p>}
                    <Button className="react-aria-Button link" onPress={() => showAiSettings(true)}>
                        Change the AI settings
                    </Button>
                </div>
            )}
            <TextField className="field" value={question} onChange={setQuestion} maxLength={MAX_QUESTION}>
                <Label>Your question (optional)</Label>
                <TextArea rows={2} placeholder="Leave empty to explain it as a whole." />
            </TextField>
            <div className="choices">
                <CheckboxField
                    className="check"
                    isSelected={state.options.includeExceptionMessages}
                    onChange={(includeExceptionMessages) => {
                        note.setOptions({ includeExceptionMessages });
                    }}
                >
                    <CheckboxButton>
                        <span className="mark" aria-hidden="true" />
                        Also send exception messages
                    </CheckboxButton>
                    <Text slot="description" className="small mute">
                        Text from the process&apos;s memory: it can hold personal data or secrets.
                    </Text>
                </CheckboxField>
                <CheckboxField
                    className="check"
                    isSelected={state.options.includePaths}
                    onChange={(includePaths) => {
                        note.setOptions({ includePaths });
                    }}
                >
                    <CheckboxButton>
                        <span className="mark" aria-hidden="true" />
                        Also send file paths
                    </CheckboxButton>
                    <Text slot="description" className="small mute">
                        They can hold user and machine names. Send them when a path is the point, such as a file that was not found.
                    </Text>
                </CheckboxField>
            </div>
            <div className="preview-actions">
                <Button isDisabled={!ready} onPress={onSend}>
                    Send
                </Button>
                <span className="small mute" role="status">
                    {state.phase === 'preparing' || pending ? 'Preparing what would be sent…' : ''}
                </span>
            </div>
            {preview !== null && (
                <section aria-labelledby="what-is-sent" className={ready ? undefined : 'stale'}>
                    <h3 id="what-is-sent">Exactly what will be sent</h3>
                    <SentText explanation={preview} />
                </section>
            )}
        </>
    );
}
