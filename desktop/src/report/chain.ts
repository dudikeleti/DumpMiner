import type { AnalysisReport, Finding } from '../host/protocol';

export type Relation = AnalysisReport['links'][number]['relation'];

/** One finding on the path from cause to effect, with the findings that report the same subjects. */
export interface Station {
    readonly finding: Finding;
    /** How the previous station leads to this one; null for a first station. */
    readonly via: Relation | null;
    /** Findings of other rules about the same subjects, such as one exception seen by two rules. */
    readonly twins: readonly Finding[];
}

export interface CausalChain {
    readonly stations: readonly Station[];
    /** Findings on no path, which the report shows as separate problems. */
    readonly rest: readonly Finding[];
}

const subjectKey = (finding: Finding): string =>
    finding.subjects
        .map((subject) => `${subject.kind}:${subject.id}`)
        .sort()
        .join('|');

/**
 * The report's findings in cause-to-effect order along its links, starting at the findings nothing leads to. A finding
 * that a link leads to is always a station of its own. Any other finding about the same subjects as a station joins
 * that station instead of becoming one of its own.
 */
export function causalChain(report: AnalysisReport): CausalChain {
    const byId = new Map(report.findings.map((finding) => [finding.id, finding]));
    const into = new Set(report.links.map((link) => link.to));
    const outOf = new Map<string, AnalysisReport['links']>();
    for (const link of report.links) {
        outOf.set(link.from, [...(outOf.get(link.from) ?? []), link]);
    }

    const lead = report.verdict.findingIds[0];
    const seen = new Set<string>();
    const stations: { finding: Finding; via: Relation | null; twins: Finding[] }[] = [];

    const twinOf = (finding: Finding) => (finding.subjects.length > 0 ? stations.find((s) => subjectKey(s.finding) === subjectKey(finding)) : undefined);
    const visit = (finding: Finding, via: Relation | null): void => {
        if (seen.has(finding.id)) {
            return;
        }

        seen.add(finding.id);
        const twin = via === null ? twinOf(finding) : undefined;
        if (twin === undefined) {
            stations.push({ finding, via, twins: [] });
        } else {
            twin.twins.push(finding);
        }

        for (const link of outOf.get(finding.id) ?? []) {
            const next = byId.get(link.to);
            if (next !== undefined) {
                visit(next, link.relation);
            }
        }
    };

    for (const finding of report.findings) {
        if (!into.has(finding.id) && (outOf.has(finding.id) || finding.id === lead)) {
            visit(finding, null);
        }
    }

    // A finding related to a station only through a shared subject joins that station.
    for (const finding of report.findings) {
        const twin = seen.has(finding.id) ? undefined : twinOf(finding);
        if (twin !== undefined) {
            seen.add(finding.id);
            twin.twins.push(finding);
        }
    }

    return { stations, rest: report.findings.filter((finding) => !seen.has(finding.id)) };
}
