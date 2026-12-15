import { useState } from 'react';
import { Button, FieldError, Form, Input, Label, RadioButton, RadioField, RadioGroup, Text, TextField } from 'react-aria-components';
import {
    hostSymbols,
    sameSymbols,
    serverProblem,
    setSymbolSettings,
    SYMBOL_SOURCES,
    symbolsWords,
    useAppliedSymbols,
    useSymbolSettings,
    type HostSymbols,
    type SymbolSource,
} from './symbols';

const NAMES: Record<SymbolSource, string> = {
    microsoft: "Microsoft's public symbol server",
    'own-then-microsoft': "My organization's server, then Microsoft's",
    own: "Only my organization's server",
    offline: 'Nothing from the network (offline)',
};

const DESCRIPTIONS: Record<SymbolSource, string> = {
    microsoft: 'The default. Microsoft publishes the debugging files of every .NET build it ships there.',
    'own-then-microsoft': "For a server with builds Microsoft's doesn't publish, such as your own builds of .NET. What it lacks comes from Microsoft's.",
    own: "For a network that reaches only your organization's server, such as one that mirrors Microsoft's.",
    offline:
        'Only the .NET installed on this machine and the files DumpMiner downloaded before. On a dump from any other .NET build, the checks that read .NET then cannot run.',
};

const needsServer = (source: SymbolSource): boolean => source === 'own' || source === 'own-then-microsoft';

/** Which symbol options run now and when the ones chosen take over; the host starts again for other ones. */
export function symbolsStatus(applied: HostSymbols | null, chosen: HostSymbols | null): string {
    if (applied === null) {
        return 'Applies when DumpMiner starts.';
    }

    const now = `In use now: ${symbolsWords(applied)}.`;
    if (chosen === null) {
        return `${now} Your choice needs the server's address first.`;
    }

    return sameSymbols(chosen, applied)
        ? now
        : `${now} Your choice takes over once no dump is open: DumpMiner starts again for it, and a dump open now keeps what it opened with.`;
}

/** Where the host downloads what a dump needs and this machine lacks, as a closed list. */
export function SymbolSettings() {
    const settings = useSymbolSettings();
    const applied = useAppliedSymbols();
    const [draft, setDraft] = useState(settings.server);
    return (
        <>
            <RadioGroup
                className="places"
                value={settings.source}
                onChange={(value) => setSymbolSettings({ ...settings, source: SYMBOL_SOURCES.find((source) => source === value) ?? 'microsoft' })}
            >
                <Label>Symbol server</Label>
                <Text slot="description" className="small mute">
                    To read a dump, DumpMiner needs the debugging files of the .NET build that wrote it. It takes them from this machine when they match, and
                    else downloads them, by file name and build. Your application&apos;s own files are never asked for.
                </Text>
                {SYMBOL_SOURCES.map((source) => (
                    <RadioField key={source} value={source} className="place">
                        <RadioButton>
                            <span className="mark" aria-hidden="true" />
                            {NAMES[source]}
                        </RadioButton>
                        <Text slot="description" className="small mute">
                            {DESCRIPTIONS[source]}
                        </Text>
                    </RadioField>
                ))}
            </RadioGroup>
            {needsServer(settings.source) && (
                <Form
                    onSubmit={(event) => {
                        event.preventDefault();
                        setSymbolSettings({ ...settings, server: draft.trim() });
                    }}
                >
                    <TextField className="field" name="server" value={draft} onChange={setDraft} validate={serverProblem}>
                        {({ isInvalid }) => (
                            <>
                                <Label>Your organization&apos;s symbol server</Label>
                                <div className="row">
                                    <Input spellCheck={false} autoComplete="off" placeholder="https://symbols.example.com/" />
                                    <Button type="submit">Use this server</Button>
                                </div>
                                {/* The error says what the address lacks; the rule above it would say it twice. */}
                                {!isInvalid && (
                                    <Text slot="description" className="small mute">
                                        An https:// address; plain http:// only for a server on this machine.
                                    </Text>
                                )}
                                <FieldError className="field-error" />
                            </>
                        )}
                    </TextField>
                </Form>
            )}
            <p className="small" role="status">
                {symbolsStatus(applied, hostSymbols(settings))}
            </p>
        </>
    );
}
