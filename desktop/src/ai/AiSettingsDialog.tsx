import {
    Button,
    Dialog,
    Disclosure,
    DisclosurePanel,
    Heading,
    Input,
    Label,
    Modal,
    ModalOverlay,
    RadioButton,
    RadioField,
    RadioGroup,
    SwitchButton,
    SwitchField,
    Text,
    TextField,
} from 'react-aria-components';
import type { HostClient } from '../host/client';
import { ModelSetup } from './ModelSetup';
import { isLocalUrl, setAiSettings, settingsProblem, showAiSettings, useAiSettings, useAiSettingsOpen, type ModelPlace } from './settings';

/**
 * The AI help settings: off or on, and which model, chosen from what the place really has. No API key is typed here:
 * the host reads it from the system's credential store, where the key window puts it, or from its environment.
 */
export function AiSettingsDialog({ client, onSetKey }: { client: HostClient | null; onSetKey: (() => void) | null }) {
    const isOpen = useAiSettingsOpen();
    const settings = useAiSettings();
    const problem = settings.on ? settingsProblem(settings) : null;
    return (
        <ModalOverlay className="drawer-overlay" isDismissable isOpen={isOpen} onOpenChange={showAiSettings}>
            <Modal className="drawer">
                <Dialog className="drawer-dialog">
                    <div className="drawer-head">
                        <Heading slot="title">AI help</Heading>
                        <Button slot="close" className="react-aria-Button quiet">
                            Done
                        </Button>
                    </div>
                    <p>
                        A language model helps in two places. <b>Ask AI</b>, on a dump&apos;s screen, answers your questions about the dump or about what a view
                        shows: an object, a type&apos;s objects, a thread or a module. It reads the dump with DumpMiner&apos;s own tools, as you would.{' '}
                        <b>Explain this finding</b> and <b>Explain this verdict</b>, in a report, say what the checks found in plain words; they read the report
                        only.
                    </p>
                    <p>
                        The verdict and the findings come from the checks and never change. Each statement of the model must cite the results it rests on: one
                        that cites nothing, or names an address, a thread or a name they do not hold, is marked as rejected. Before anything first goes to a
                        service on the internet, you see exactly what goes, and nothing is sent unless you press Send.
                    </p>
                    <SwitchField
                        className="switch"
                        isSelected={settings.on}
                        onChange={(on) => {
                            setAiSettings({ on });
                        }}
                    >
                        <SwitchButton>
                            <span className="track" aria-hidden="true" />
                            Use a language model
                        </SwitchButton>
                    </SwitchField>
                    <RadioGroup
                        className="places"
                        value={settings.place}
                        isDisabled={!settings.on}
                        onChange={(place) => {
                            // Each place has models of its own, chosen from its list.
                            setAiSettings({ place: place as ModelPlace, model: '' });
                        }}
                    >
                        <Label>Which model</Label>
                        <RadioField value="ollama" className="place">
                            <RadioButton>
                                <span className="mark" aria-hidden="true" />
                                Ollama on this machine
                            </RadioButton>
                            <Text slot="description" className="small mute">
                                Free, and nothing leaves this machine. Ollama runs models on your computer; get it from ollama.com.
                            </Text>
                        </RadioField>
                        <RadioField value="openai" className="place">
                            <RadioButton>
                                <span className="mark" aria-hidden="true" />
                                OpenAI
                            </RadioButton>
                            <Text slot="description" className="small mute">
                                Fast on any computer, but what the model reads of the report and the dump goes to api.openai.com, and OpenAI charges your
                                account for it.
                            </Text>
                        </RadioField>
                        <Disclosure className="advanced" defaultExpanded={settings.place === 'local'}>
                            <Button slot="trigger" className="react-aria-Button link">
                                Advanced
                            </Button>
                            <DisclosurePanel>
                                <RadioField value="local" className="place">
                                    <RadioButton>
                                        <span className="mark" aria-hidden="true" />
                                        Another server on this machine
                                    </RadioButton>
                                    <Text slot="description" className="small mute">
                                        For a model you already run in LM Studio, llama.cpp or vLLM, through their OpenAI-compatible API. Nothing leaves this
                                        machine.
                                    </Text>
                                </RadioField>
                            </DisclosurePanel>
                        </Disclosure>
                    </RadioGroup>
                    {settings.place === 'local' && (
                        <TextField
                            className="field"
                            value={settings.endpoint}
                            isDisabled={!settings.on}
                            onChange={(endpoint) => {
                                setAiSettings({ endpoint, model: '' });
                            }}
                        >
                            <Label>Server address</Label>
                            <Input spellCheck={false} autoComplete="off" placeholder="http://127.0.0.1:1234/v1" />
                            <Text slot="description" className="small mute">
                                As the server shows it, such as http://127.0.0.1:1234/v1 for LM Studio.
                            </Text>
                        </TextField>
                    )}
                    {problem !== null && settings.place === 'local' && !isLocalUrl(settings.endpoint.trim()) ? (
                        <p className="field-error" role="alert">
                            {problem}
                        </p>
                    ) : (
                        <ModelSetup client={client} settings={settings} onSetKey={onSetKey} />
                    )}
                    <p className="small mute">
                        The app sends only to a model on this machine or to OpenAI. For other services, use <code>dumpminer explain</code> and{' '}
                        <code>dumpminer investigate</code>.
                    </p>
                </Dialog>
            </Modal>
        </ModalOverlay>
    );
}
