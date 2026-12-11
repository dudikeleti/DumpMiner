import { Autocomplete, Dialog, Input, Menu, MenuItem, Modal, ModalOverlay, SearchField, useFilter } from 'react-aria-components';

/** Something the palette can go to or do. */
export interface PaletteItem {
    readonly id: string;
    readonly label: string;
    /** What kind of thing it is, such as View or Evidence; shown after the label and searched with it. */
    readonly group: string;
    readonly run: () => void;
}

/**
 * Ctrl K (⌘ K on a Mac): type a few letters of a view, a finding or a piece of evidence, and go there with Enter. Every
 * item is also reachable from the page itself; this is the faster way.
 */
export function Palette({ isOpen, onOpenChange, items }: { isOpen: boolean; onOpenChange: (isOpen: boolean) => void; items: readonly PaletteItem[] }) {
    const { contains } = useFilter({ sensitivity: 'base' });
    return (
        <ModalOverlay className="palette-overlay" isDismissable isOpen={isOpen} onOpenChange={onOpenChange}>
            <Modal className="palette">
                <Dialog aria-label="Go to">
                    <Autocomplete filter={contains}>
                        <SearchField aria-label="Go to a view, a finding or evidence" autoFocus>
                            <Input placeholder="Go to a view, a finding or evidence…" />
                        </SearchField>
                        <Menu
                            className="palette-items"
                            items={items}
                            renderEmptyState={() => <p className="small mute">Nothing here matches.</p>}
                            onAction={(id) => {
                                onOpenChange(false);
                                items.find((item) => item.id === id)?.run();
                            }}
                        >
                            {(item) => (
                                <MenuItem id={item.id} textValue={`${item.label} ${item.group}`}>
                                    {item.label} <span className="small mute">{item.group}</span>
                                </MenuItem>
                            )}
                        </Menu>
                    </Autocomplete>
                </Dialog>
            </Modal>
        </ModalOverlay>
    );
}
