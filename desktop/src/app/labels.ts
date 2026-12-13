import type { Finding, RuleRun, Verdict } from '../host/protocol';

// Words the page shows for the report's codes. Codes a later version adds fall back to the code itself.

const KIND: Record<string, string> = {
    diagnosed: 'Diagnosed',
    inconclusive: 'Inconclusive',
    'no-findings': 'No known problem found',
    'not-analyzed': 'Not analysed',
};

const OUTCOME: Record<string, string> = {
    found: 'Found',
    'ruled-out': 'Ruled out',
    'not-applicable': 'Does not apply',
    skipped: 'Skipped',
    inconclusive: 'Could not decide',
    failed: 'Failed',
    cancelled: 'Stopped',
};

const ROLE: Record<string, string> = {
    cause: 'Root cause',
    mechanism: 'How it spreads',
    symptom: 'What you see',
    contributing: 'Makes it worse',
    separate: 'Separate problem',
    info: 'Context',
};

export const kindLabel = (kind: Verdict['kind']): string => KIND[kind] ?? kind;

/**
 * The verdict in the few words of a status line. An inconclusive verdict says which kind it is: a likely cause or another
 * lead that is not proven, as the verdict's text calls it, or no problem found while some checks could not decide.
 */
export function verdictStatus(verdict: Verdict, findings: readonly Finding[]): string {
    if (verdict.kind === 'inconclusive') {
        if (verdict.findingIds.length === 0) {
            return 'No known problem found, but some checks could not decide';
        }

        const lead = findings.find((f) => f.id === verdict.findingIds[0]);
        return lead?.role === 'cause' ? 'Likely cause found, not proven' : 'Best lead found, not proven';
    }

    return kindLabel(verdict.kind);
}

/** A check's outcome; a check that found only what it is not sure of says that it is not proven. */
export function checkLabel(outcome: RuleRun['outcome'], findings: readonly Finding[]): string {
    return outcome === 'found' && findings.length > 0 && findings.every((f) => f.confidence !== 'high') ? 'Found, not proven' : outcomeLabel(outcome);
}
export const outcomeLabel = (outcome: RuleRun['outcome']): string => OUTCOME[outcome] ?? outcome;
export const roleLabel = (role: Finding['role']): string => ROLE[role] ?? role;

/**
 * Whether the verdict's sentence opens with its kind, so that a label above it would say the same thing twice. Every
 * kind does but a diagnosis, whose sentence is the cause itself; an inconclusive one that names a lead opens with
 * "Likely cause, not proven" or "Best lead, not proven".
 */
export const sentenceSaysKind = (kind: Verdict['kind']): boolean => kind === 'no-findings' || kind === 'inconclusive' || kind === 'not-analyzed';

/** The last part of a path, on any operating system's separators. */
export const fileName = (path: string): string => path.split(/[\\/]/).filter(Boolean).at(-1) ?? path;
