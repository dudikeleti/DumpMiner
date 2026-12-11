import { createContext, useContext } from 'react';
import type { AiNotes } from './notes';
import type { AiSettings } from './settings';

/** The AI notes of the report on screen; null where there are none, such as with AI notes off. */
export interface AiNotesContext {
    readonly notes: AiNotes;
    readonly settings: AiSettings;
}

export const AiContext = createContext<AiNotesContext | null>(null);

export const useAi = (): AiNotesContext | null => useContext(AiContext);

/** Evidence that a note's citation points at, which the report marks while the citation has the pointer or focus. */
export interface Highlight {
    readonly cited: ReadonlySet<string>;
    readonly setCited: (evidenceIds: ReadonlySet<string>) => void;
}

export const HighlightContext = createContext<Highlight>({ cited: new Set(), setCited: () => undefined });

export const useHighlight = (): Highlight => useContext(HighlightContext);
