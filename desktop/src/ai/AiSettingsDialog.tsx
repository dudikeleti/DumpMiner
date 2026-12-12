import {
    Button,
    Dialog,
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
import { DEFAULT_OLLAMA_MODEL, setAiSettings, settingsProblem, showAiSettings, useAiSettings, useAiSettingsOpen, type ModelPlace } from './settings';

/** The AI notes settings: off or on, and which model. No API key is typed here: the host reads it from its environment. */
// What to type as the model's name. OpenAI gets no default: it retires its models within a year or two, so a default
// built into a release would stop working; the example only shows what a model ID looks like.
const MODEL_HINTS: Record<ModelPlace, string> = {
    ollama: `Empty for ${DEFAULT_OLLAMA_MODEL}.`,
    local: 'The name the server lists the model under.',
    openai: "A model ID from OpenAI's list of models, such as gpt-6.1-terra.",
};

export function AiSettingsDialog() {
    const isOpen = useAiSettingsOpen();
    const settings = useAiSettings();
    const problem = settings.on ? settingsProblem(settings) : null;
    return (
        <ModalOverlay className="drawer-overlay" isDismissable isOpen={isOpen} onOpenChange={showAiSettings}>
            <Modal className="drawer">
                <Dialog className="drawer-dialog">
                    <div className="drawer-head">
                        <Heading slot="title">AI notes</Heading>
                        <Button slot="close" className="react-aria-Button quiet">
                            Done
                        </Button>
                    </div>
                    <p>
                        A language model explains a finding or the verdict in plain words: what the evidence shows, what the model concludes from it, and what
                        to check next. Turn it on below, then press Explain this finding or Explain this verdict in a report.
                    </p>
                    <p>
                        The model reads the report, not the dump, so it finds nothing the checks did not, and the verdict and the findings do not change. Each
                        of its statements must cite the evidence it rests on: one that cites nothing, or names an address, a thread or a link the evidence does
                        not hold, is marked as rejected. Before anything is sent, you see exactly what, and nothing is sent unless you press Send.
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
                            Explain with a language model
                        </SwitchButton>
                    </SwitchField>
                    <RadioGroup
                        className="places"
                        value={settings.place}
                        isDisabled={!settings.on}
                        onChange={(place) => {
                            setAiSettings({ place: place as ModelPlace });
                        }}
                    >
                        <Label>Which model</Label>
                        <RadioField value="ollama" className="place">
                            <RadioButton>
                                <span className="mark" aria-hidden="true" />
                                Ollama on this machine
                            </RadioButton>
                            <Text slot="description" className="small mute">
                                Free, and nothing leaves this machine. Install Ollama, then download a model once:{' '}
                                <code>ollama pull {DEFAULT_OLLAMA_MODEL}</code>.
                            </Text>
                        </RadioField>
                        <RadioField value="local" className="place">
                            <RadioButton>
                                <span className="mark" aria-hidden="true" />
                                Another server on this machine
                            </RadioButton>
                            <Text slot="description" className="small mute">
                                LM Studio, llama.cpp or vLLM, through their OpenAI-compatible API.
                            </Text>
                        </RadioField>
                        <RadioField value="openai" className="place">
                            <RadioButton>
                                <span className="mark" aria-hidden="true" />
                                OpenAI
                            </RadioButton>
                            <Text slot="description" className="small mute">
                                A summary of the report goes to api.openai.com. DumpMiner reads the API key from OPENAI_API_KEY in the environment it started
                                with, so start it again after you set the variable. It never stores the key, and this window never sees it.
                            </Text>
                        </RadioField>
                    </RadioGroup>
                    <TextField
                        className="field"
                        value={settings.model}
                        isDisabled={!settings.on}
                        onChange={(model) => {
                            setAiSettings({ model });
                        }}
                    >
                        <Label>Model name</Label>
                        <Input spellCheck={false} autoComplete="off" placeholder={settings.place === 'ollama' ? DEFAULT_OLLAMA_MODEL : ''} />
                        <Text slot="description" className="small mute">
                            {MODEL_HINTS[settings.place]}
                        </Text>
                    </TextField>
                    {settings.place === 'local' && (
                        <TextField
                            className="field"
                            value={settings.endpoint}
                            isDisabled={!settings.on}
                            onChange={(endpoint) => {
                                setAiSettings({ endpoint });
                            }}
                        >
                            <Label>Server address</Label>
                            <Input spellCheck={false} autoComplete="off" placeholder="http://127.0.0.1:1234/v1" />
                        </TextField>
                    )}
                    {problem !== null && (
                        <p className="field-error" role="alert">
                            {problem}
                        </p>
                    )}
                    <p className="small mute">
                        The app sends only to a model on this machine or to OpenAI. For other services, use <code>dumpminer explain</code>.
                    </p>
                </Dialog>
            </Modal>
        </ModalOverlay>
    );
}
