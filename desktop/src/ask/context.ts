import { createContext, useContext } from 'react';
import type { InvestigationPlace } from '../host/protocol';

/** Asks Ask AI a question from elsewhere on the screen, such as a finding of the report: the panel opens and shows the answer. */
export interface AskAbout {
    readonly about: (place: InvestigationPlace | null, question: string) => void;
}

export const AskContext = createContext<AskAbout | null>(null);

/** Null outside the screen of a dump whose analysis ended, as in a report rendered on its own. */
export const useAsk = (): AskAbout | null => useContext(AskContext);
