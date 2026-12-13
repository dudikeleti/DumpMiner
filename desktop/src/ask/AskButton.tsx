import { Button } from 'react-aria-components';
import { useAiSettings } from '../ai/settings';
import type { InvestigationPlace } from '../host/protocol';
import { useAsk } from './context';

/** The question the report's buttons ask about a finding or the verdict. */
export const EXPLAIN_FINDING = 'Explain this finding: what it rests on, whether it holds, and what to do about it.';
export const EXPLAIN_VERDICT = 'Explain this verdict: what it rests on, whether it holds, and what to do about it.';

/** A button that asks Ask AI about a part of the report; shown only with AI help on. */
export function AskButton({ place, question, children }: { place: InvestigationPlace | null; question: string; children: string }) {
    const ask = useAsk();
    const settings = useAiSettings();
    if (ask === null || !settings.on) {
        return null;
    }

    return (
        <Button className="react-aria-Button quiet ask" onPress={() => ask.about(place, question)}>
            {children}
        </Button>
    );
}
