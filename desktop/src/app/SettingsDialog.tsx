import { useSyncExternalStore } from 'react';
import {
    Button,
    Dialog,
    Heading,
    Label,
    Modal,
    ModalOverlay,
    RadioButton,
    RadioField,
    RadioGroup,
    SwitchButton,
    SwitchField,
    Text,
} from 'react-aria-components';
import { choiceName, FOLLOW_DESCRIPTION, parseThemeChoice, setThemeChoice, THEME_CHOICES, useThemeChoice } from '../themes/theme';
import { setShowCheckIds, useShowCheckIds } from './expert';
import { SymbolSettings } from './SymbolSettings';

const listeners = new Set<() => void>();
let open = false;

/** Opens or closes the settings. */
export function showSettings(value: boolean): void {
    open = value;
    for (const listener of listeners) {
        listener();
    }
}

const subscribe = (listener: () => void): (() => void) => {
    listeners.add(listener);
    return () => {
        listeners.delete(listener);
    };
};

const useSettingsOpen = (): boolean =>
    useSyncExternalStore(
        subscribe,
        () => open,
        () => open,
    );

/** How the screens look and where dumps get what this machine lacks; the expert view and AI help have settings of their own. */
export function SettingsDialog() {
    const isOpen = useSettingsOpen();
    const checkIds = useShowCheckIds();
    const theme = useThemeChoice();
    return (
        <ModalOverlay className="drawer-overlay" isDismissable isOpen={isOpen} onOpenChange={showSettings}>
            <Modal className="drawer">
                <Dialog className="drawer-dialog">
                    <div className="drawer-head">
                        <Heading slot="title">Settings</Heading>
                        <Button slot="close" className="react-aria-Button quiet">
                            Done
                        </Button>
                    </div>
                    <RadioGroup className="places" value={theme} onChange={(value) => setThemeChoice(parseThemeChoice(value))}>
                        <Label>Theme</Label>
                        {THEME_CHOICES.map((choice) => (
                            <RadioField key={choice} value={choice} className="place">
                                <RadioButton>
                                    <span className="mark" aria-hidden="true" />
                                    {choiceName(choice)}
                                </RadioButton>
                                {choice === 'system' && (
                                    <Text slot="description" className="small mute">
                                        {FOLLOW_DESCRIPTION}
                                    </Text>
                                )}
                            </RadioField>
                        ))}
                    </RadioGroup>
                    <SwitchField className="switch" isSelected={checkIds} onChange={setShowCheckIds}>
                        <SwitchButton>
                            <span className="track" aria-hidden="true" />
                            Show check IDs
                        </SwitchButton>
                        <Text slot="description" className="small">
                            Each check has an ID that never changes, such as DM0003 for Deadlock. You need it only outside this app: on the command line,{' '}
                            <span className="mono">dumpminer analyze --rule DM0003</span> runs that check alone; SARIF reports, which code scanning in CI reads,
                            name each result by it; and DumpMiner&apos;s documentation has a page for each check under its ID. Turned on, each check&apos;s ID
                            follows its name in the report and in the list of checks. The expert view shows them either way.
                        </Text>
                    </SwitchField>
                    <SymbolSettings />
                </Dialog>
            </Modal>
        </ModalOverlay>
    );
}
