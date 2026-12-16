import { useEffect, useEffectEvent, useReducer, useState } from 'react';
import { Autocomplete, Dialog, Input, Menu, MenuItem, Modal, ModalOverlay, SearchField, useFilter } from 'react-aria-components';

/** Something the palette can go to or do. */
export interface PaletteItem {
    readonly id: string;
    readonly label: string;
    /** What kind of thing it is, such as View or Evidence; shown after the label and searched with it. */
    readonly group: string;
    readonly run: () => void;
    /** Shown whatever was typed, as an item made from the typed text is, such as what an address is. */
    readonly made?: boolean;
}

/**
 * The items in the palette's order: those made from the text first, then those whose label starts with it, then the
 * rest, each as they came, so that "memory" goes to the Memory view before "Out of memory".
 */
export function inOrder(items: readonly PaletteItem[], text: string, startsWith: (label: string, text: string) => boolean): PaletteItem[] {
    const rank = (item: PaletteItem): number => (item.made === true ? 0 : text !== '' && startsWith(item.label, text) ? 1 : 2);
    return items
        .map((item, at) => ({ item, at, rank: rank(item) }))
        .sort((a, b) => a.rank - b.rank || a.at - b.at)
        .map(({ item }) => item);
}

/** How long the typed text has to stay the same before the palette looks it up. */
const SETTLE_MS = 250;

/**
 * Ctrl K (⌘ K on a Mac): type a few letters of a view, a finding or a piece of evidence, and go there with Enter. Every
 * item is also reachable from the page itself; this is the faster way. `fromQuery` adds items for what was typed; those
 * `made` from the text, such as what an address is, are shown as they are, and the others when their text has it.
 * `onQuerySettled` gets the text once the user stops typing, to look it up, and `subscribe` tells when an answer
 * came, so that `fromQuery` is asked again.
 */
export function Palette({
    isOpen,
    onOpenChange,
    items,
    fromQuery,
    onQuerySettled,
    subscribe,
}: {
    isOpen: boolean;
    onOpenChange: (isOpen: boolean) => void;
    items: readonly PaletteItem[];
    fromQuery?: (query: string) => readonly PaletteItem[];
    onQuerySettled?: (query: string) => void;
    subscribe?: ((listener: () => void) => () => void) | undefined;
}) {
    const { contains, startsWith } = useFilter({ sensitivity: 'base' });
    const [query, setQuery] = useState('');
    const [, answered] = useReducer((count: number) => count + 1, 0);
    useEffect(() => (isOpen ? subscribe?.(answered) : undefined), [isOpen, subscribe]);
    const settle = useEffectEvent((text: string) => onQuerySettled?.(text));
    useEffect(() => {
        const timer = setTimeout(() => settle(query), SETTLE_MS);
        return () => clearTimeout(timer);
    }, [query]);
    const text = query.trim();
    const shown = inOrder(
        [...(fromQuery?.(query) ?? []), ...items].filter((item) => item.made === true || text === '' || contains(`${item.label} ${item.group}`, text)),
        text,
        startsWith,
    );
    // The items made from the text change when the host answers, not only as the user types, and the item in focus may
    // go with them. As the user types, the menu itself moves the focus to the first item, or to none when nothing
    // matches. An answer for the same text starts the list again, its first item in focus, so that the field never
    // names an item that has gone (aria-activedescendant) and Enter runs one that is shown. Starting it again as the
    // user types would leave the old list the menu's move, and the field naming one of its items once nothing matches.
    const made = shown
        .filter((item) => item.made === true)
        .map((item) => item.id)
        .join('\n');
    const [answer, setAnswer] = useState({ query, made, list: 0 });
    if (answer.query !== query || answer.made !== made) {
        setAnswer({ query, made, list: answer.query === query ? answer.list + 1 : answer.list });
    }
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
                    <Autocomplete inputValue={query} onInputChange={setQuery}>
                        <SearchField aria-label="Go to a view, evidence, a thread, a type or an address" autoFocus>
                            <Input placeholder="Go to a view, thread, type or address…" />
                        </SearchField>
                        {/* The list scrolls when it is long: Tab reaches it, so the keyboard can scroll it as well as move through it from the field. */}
                        <div className="palette-items" tabIndex={0} role="group" aria-label="Places and actions">
                            <Menu
                                key={answer.list}
                                autoFocus="first"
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
