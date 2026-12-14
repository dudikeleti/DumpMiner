import { useState } from 'react';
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
 * item is also reachable from the page itself; this is the faster way. `fromQuery` adds items made from what was typed,
 * such as an object's address.
 */
export function Palette({
    isOpen,
    onOpenChange,
    items,
    fromQuery,
}: {
    isOpen: boolean;
    onOpenChange: (isOpen: boolean) => void;
    items: readonly PaletteItem[];
    fromQuery?: (query: string) => readonly PaletteItem[];
}) {
    const { contains } = useFilter({ sensitivity: 'base' });
    const [query, setQuery] = useState('');
    const shown = fromQuery === undefined ? items : [...fromQuery(query), ...items];
    // Each time it opens, it starts empty.
    const openChange = (open: boolean) => {
        if (!open) {
            setQuery('');
        }

        onOpenChange(open);
    };
    return (
        <ModalOverlay className="palette-overlay" isDismissable isOpen={isOpen} onOpenChange={openChange}>
            <Modal className="palette">
                <Dialog aria-label="Go to">
                    <Autocomplete filter={contains} inputValue={query} onInputChange={setQuery}>
                        <SearchField aria-label="Go to a view, evidence, a thread, a type or an address" autoFocus>
                            <Input placeholder="Go to a view, evidence, a thread, a type or an address…" />
                        </SearchField>
                        {/* The list scrolls when it is long: Tab reaches it, so the keyboard can scroll it as well as move through it from the field. */}
                        <div className="palette-items" tabIndex={0} role="group" aria-label="Places and actions">
                            <Menu
                                items={shown}
                                renderEmptyState={() => <p className="small mute">Nothing here matches.</p>}
                                onAction={(id) => {
                                    openChange(false);
                                    shown.find((item) => item.id === id)?.run();
                                }}
                            >
                                {(item) => (
                                    <MenuItem id={item.id} textValue={`${item.label} ${item.group}`}>
                                        {item.label} <span className="small mute">{item.group}</span>
                                    </MenuItem>
                                )}
                            </Menu>
                        </div>
                    </Autocomplete>
                </Dialog>
            </Modal>
        </ModalOverlay>
    );
}
