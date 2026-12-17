import type { AnalysisReport, Finding, RuleCatalog, RuleRun, Verdict } from '../host/protocol';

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
    info: 'Fact worth knowing',
};

// The order in which the report picks its lead: role first, then how sure, then how bad.
const ROLES: readonly Finding['role'][] = ['cause', 'mechanism', 'symptom', 'contributing', 'separate', 'info'];
const CONFIDENCES: readonly Finding['confidence'][] = ['high', 'medium', 'low'];
const SEVERITIES: readonly Finding['severity'][] = ['critical', 'high', 'medium', 'low', 'info'];

export const kindLabel = (kind: Verdict['kind']): string => KIND[kind] ?? kind;

/**
 * The verdict in the few words of a status line. An inconclusive verdict says which kind it is: a likely cause or another
 * lead that is not proven, as the verdict's text calls it, a fact worth knowing to check, or no problem found while
 * some checks could not decide.
 */
export function verdictStatus(verdict: Verdict, findings: readonly Finding[]): string {
    if (verdict.kind === 'inconclusive') {
        if (verdict.findingIds.length === 0) {
            return 'No known problem found, but some checks could not decide';
        }

        const lead = findings.find((f) => f.id === verdict.findingIds[0]);
        return lead?.role === 'cause'
            ? 'Likely cause found, not proven'
            : lead?.role === 'info'
              ? 'One fact worth knowing, to check'
              : 'Best lead found, not proven';
    }

    return kindLabel(verdict.kind);
}

/** Why the checks of a report that did not run stopped, from the strongest reason: the engine, the time limit, the user. */
export type Cut = 'engine-crashed' | 'time-limit' | 'stopped';

const CUT_WORDS: Record<Cut, string> = {
    'engine-crashed': 'The analysis engine stopped',
    'time-limit': 'Cut off by the time limit',
    stopped: 'Stopped by you',
};

/** Reasons a dump that includes the heap decides; a full dump written during a garbage collection is taken again instead. */
const FULL_DUMP_DECIDES = new Set(['memory-not-in-dump', 'memory-map-not-in-dump']);

/**
 * The status line of a finished analysis. It never says "Done" of a report that is not whole: it says how the analysis
 * ended (the engine stopped, the time limit, the user), then the verdict, then how many checks did not finish or could not
 * decide, so that it never reads as more than the verdict says. `leftOut` names the checks this analysis was asked to
 * leave out.
 */
export function reportStatus(report: AnalysisReport, leftOut: readonly string[] = []): string {
    if (report.verdict.kind === 'not-analyzed') {
        return 'Could not analyse this dump.';
    }

    // Counted as the verdict counts them: of the checks this analysis ran, which leaves out those it was asked to leave out.
    const of = (n: number) => `${String(n)} of ${String(report.rules.length)} checks`;
    const words = verdictStatus(report.verdict, report.findings);
    const left =
        leftOut.length === 0
            ? ''
            : leftOut.length === 1
              ? ` The check “${leftOut[0] ?? ''}” was left out.`
              : ` ${String(leftOut.length)} checks were left out.`;
    const cut = cutOf(report.rules);
    if (cut !== null) {
        const notRun = report.rules.filter((r) => r.outcome === 'cancelled' || (r.outcome === 'failed' && r.reasonCode !== null)).length;
        // The checks that did not run are why nothing may have been found, so it is said of the checks that did.
        const found = report.findings.length === 0 ? 'no known problem found so far' : lower(words);
        return `${CUT_WORDS[cut]}: ${found}, ${of(notRun)} did not finish.${left}`;
    }

    const failed = report.rules.filter((r) => r.outcome === 'failed').length;
    if (failed > 0) {
        return `${words}, but ${of(failed)} failed.${left}`;
    }

    const undecided = report.rules.filter((r) => r.outcome === 'inconclusive' || r.outcome === 'skipped');
    if (undecided.length > 0) {
        const coverage = report.dump.runtimes[0]?.managedHeapCoverage ?? null;
        const fullDump = undecided.every(
            (r) => r.reasonCode !== null && (FULL_DUMP_DECIDES.has(r.reasonCode) || (r.reasonCode === 'heap-not-in-dump' && coverage !== 1)),
        );
        const need = fullDump ? `${of(undecided.length)} need a full dump to decide` : `${of(undecided.length)} could not decide`;
        // With no finding, "no known problem found" reads as a clean bill of health: what is missing comes first.
        return report.findings.length === 0 ? `Not enough data: ${need}.${left}` : `${words}, but ${need}.${left}`;
    }

    return leftOut.length === 0 ? `Done. ${words}.` : `${words}.${left}`;
}

export function cutOf(rules: readonly RuleRun[]): Cut | null {
    if (rules.some((r) => r.reasonCode === 'engine-crashed')) {
        return 'engine-crashed';
    }

    if (rules.some((r) => r.reasonCode === 'time-limit')) {
        return 'time-limit';
    }

    return rules.some((r) => r.outcome === 'cancelled' && r.reasonCode === null) ? 'stopped' : null;
}

const lower = (text: string): string => text.charAt(0).toLowerCase() + text.slice(1);

/**
 * What a finding is to the report, the same for the lead and every other finding: a root cause only when its check is
 * sure of it and no other finding leads to it, a likely cause otherwise, and for the verdict's lead, which the verdict
 * could not call a cause, a lead that is not proven, unless it is only a fact worth knowing. A cause that another finding
 * leads to is its result: a chain has one root.
 */
export function findingLabel(finding: Finding, isLead: boolean, ledTo = false): string {
    if (finding.role === 'cause') {
        return finding.confidence === 'high' ? (ledTo ? 'Result, proven' : 'Root cause') : ledTo ? 'Likely result, not proven' : 'Likely cause, not proven';
    }

    return isLead && finding.role !== 'info' ? 'Best lead, not proven' : roleLabel(finding.role);
}

/** How a finding's label looks: a proven cause in the cause's color, an unproven lead or cause as a lead, others by role. */
export function findingTone(finding: Finding, isLead: boolean): string {
    if (finding.role === 'cause') {
        return finding.confidence === 'high' ? 'cause' : 'lead';
    }

    return isLead && finding.role !== 'info' ? 'lead' : finding.role;
}

/** How sure the check is. A fact worth knowing is no problem, so its confidence is in what was measured. */
export const confidenceWords = (finding: Finding): string =>
    finding.role === 'info' ? `${finding.confidence} confidence in the measurement` : `${finding.confidence} confidence`;

/** Orders findings as the report picks its lead: by role, then the surest, then the most severe. */
export function byLeadOrder(a: Finding, b: Finding): number {
    const rank = <T>(order: readonly T[], value: T) => {
        const at = order.indexOf(value);
        return at < 0 ? order.length : at;
    };
    return (
        rank(ROLES, a.role) - rank(ROLES, b.role) ||
        rank(CONFIDENCES, a.confidence) - rank(CONFIDENCES, b.confidence) ||
        rank(SEVERITIES, a.severity) - rank(SEVERITIES, b.severity)
    );
}

// A check the time limit or the engine's end cut off is not one the user stopped.
const CUT_OFF: Readonly<Record<string, string>> = { 'time-limit': 'Cut off', 'engine-crashed': 'Engine stopped' };

/** Whether a check found only facts worth knowing, which are no problem and must not read as one. */
const onlyFacts = (outcome: RuleRun['outcome'], findings: readonly Finding[]): boolean =>
    outcome === 'found' && findings.length > 0 && findings.every((f) => f.role === 'info');

/**
 * A check's outcome; a check that found only facts worth knowing says Fact, and one that found only problems it is not
 * sure of says that it is not proven, unless another check is sure of the same thing: a finding among `proof` of the same
 * role about the same subjects, such as the unhandled exception that an exception in flight is.
 */
export function checkLabel(
    outcome: RuleRun['outcome'],
    findings: readonly Finding[],
    proof: readonly Finding[] = [],
    reasonCode: string | null = null,
): string {
    if (outcome === 'cancelled' && reasonCode !== null && CUT_OFF[reasonCode] !== undefined) {
        return CUT_OFF[reasonCode];
    }

    const key = (finding: Finding) =>
        finding.subjects
            .map((s) => `${s.kind}:${s.id}`)
            .sort()
            .join('|');
    const proven = (finding: Finding) =>
        finding.confidence === 'high' ||
        (proof.length > 0 && finding.subjects.length > 0 && proof.some((p) => p.confidence === 'high' && p.role === finding.role && key(p) === key(finding)));
    if (onlyFacts(outcome, findings)) {
        return 'Fact';
    }

    // A fact the check is sure of proves none of its problems.
    const problems = findings.filter((f) => f.role !== 'info');
    return outcome === 'found' && problems.length > 0 && !problems.some(proven) ? 'Found, not proven' : outcomeLabel(outcome);
}

/** How a check's outcome looks: a check that found only facts worth knowing in its own tone, not a problem's. */
export const checkTone = (outcome: RuleRun['outcome'], findings: readonly Finding[]): string => (onlyFacts(outcome, findings) ? 'fact' : outcome);

/** What each word the Checks list shows for a check says, for the key beside the list. */
export const CHECK_WORDS: Readonly<Record<string, string>> = {
    Found: 'The check found its problem and is sure of it.',
    'Found, not proven': 'The check found signs of its problem, but they do not prove it.',
    Fact: 'The check found something worth knowing, which is not a problem by itself.',
    'Ruled out': 'The check looked, and its problem is not present.',
    'Does not apply': 'Its problem cannot occur in this process, for example because a feature it needs is not in use.',
    'Could not decide': 'The check found nothing, but the dump lacks data it reads, or it does not read this .NET runtime, so its problem may be present.',
    Failed: 'The check hit an error, ran out of memory or lost the process that ran it, so its problem may be present.',
    Skipped: 'The check was not run: its cost is above the limit set, or no .NET runtime could be opened.',
    Stopped: 'The analysis was stopped before the check finished.',
    'Cut off': 'The analysis ran past its time limit before the check finished.',
    'Engine stopped': 'The process that ran the checks ended before this check finished.',
    Running: 'The check is running now.',
    Waiting: 'The check has not started yet.',
    'Not run': 'The analysis ended before the check ran.',
};

/**
 * What the words of the verdict and of the findings' labels mean, as a key: the verdict's kind, what each finding is to
 * the report, and how sure its check is.
 */
export const REPORT_WORDS: Readonly<Record<string, string>> = {
    Diagnosed: 'A check proved what caused the trouble: its finding is a root cause, and the check is sure of it.',
    'Diagnosed, partly checked':
        'A check proved what caused the trouble, but some checks could not decide or were left out, so their problems may be present too.',
    Inconclusive: 'No check proved what caused the trouble. The verdict names the finding to look at first, or says which checks could not decide.',
    'Root cause': 'Where the trouble starts, and its check is sure of it.',
    'Likely cause, not proven': 'Where the trouble likely starts: its check found signs of it, but they do not prove it.',
    'Result, proven': 'Something the check is sure causes trouble, but another finding leads to it, so it is not where the trouble starts.',
    'Likely result, not proven': 'Something that likely causes trouble, but another finding leads to it, and its check could not prove it.',
    'Best lead, not proven': 'The finding to look at first, though no check proved it caused the trouble.',
    'How it spreads': 'How the trouble passes on from where it starts to what you see.',
    'What you see': 'The trouble as the process shows it, such as threads that wait or memory that grows.',
    'Makes it worse': 'Makes a failure worse or more likely, but does not cause it.',
    'Separate problem': 'A problem of its own, apart from the trouble the verdict is about.',
    'Fact worth knowing': 'Not a problem by itself, but worth knowing to judge the rest.',
    'high confidence': 'The dump proves it, as threads that wait for each other’s locks prove a deadlock.',
    'medium confidence': 'Strong signs, but at least one other explanation is not ruled out.',
    'low confidence': 'Signs that match the problem, which another reason can also give.',
};

/** The texts a finding's card shows about its check:a fact worth knowing gets the rule's texts about facts, where it has them, not those about the problem it looks for. */
export function helpOf(
    rule: RuleCatalog['rules'][number],
    finding: Finding,
): Pick<RuleCatalog['rules'][number], 'description' | 'whatToDo' | 'whenItCanBeWrong'> {
    return finding.role === 'info' && rule.fact !== null ? rule.fact : rule;
}

/**
 * The sentences a check shows under its title: the sentence of each finding it reports, and, when it only cites what
 * another check already reports, its own note. The page shows no finding ids, so the note names each cited finding by
 * the title of the check that reports it (an id inside a dotted name is a name), and the cited finding's sentence is
 * not repeated. `text` and `message` give the finding sentences and the note in the form the view shows.
 */
export function checkSentences(
    run: RuleRun,
    findings: readonly Finding[],
    titleOf: (ruleId: string) => string | undefined,
    text: (finding: Finding) => string = (f) => f.message.text,
    message: string | null = run.message,
): string[] {
    const cited = findings.filter((f) => f.ruleId !== run.ruleId);
    if (cited.length === 0 || !message) {
        return findings.map(text);
    }

    const titles = new Map(cited.map((f) => [f.id, titleOf(f.ruleId)]));
    const note = message.replace(/(?<![\w.])F\d+(?![\w.])/g, (id) => {
        const title = titles.get(id);
        return title === undefined ? id : `the check “${title}”`;
    });
    return [...findings.filter((f) => f.ruleId === run.ruleId).map(text), note];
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
