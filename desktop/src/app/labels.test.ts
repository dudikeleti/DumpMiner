import { describe, expect, it } from 'vitest';
import type { AnalysisReport, Finding, RuleCatalog, RuleRun, Verdict } from '../host/protocol';
import { byLeadOrder, checkLabel, checkSentences, checkTone, confidenceWords, findingLabel, findingTone, helpOf, reportStatus, verdictStatus } from './labels';

const verdict = (kind: Verdict['kind'], findingIds: string[] = []): Verdict => ({ kind, text: '', findingIds });
const finding = (confidence: Finding['confidence']): Finding => ({ confidence }) as Finding;
const lead = (role: Finding['role']): Finding[] => [{ id: 'F1', role, confidence: 'medium' } as Finding];

describe('Labels', () => {
    it('says which kind of inconclusive verdict the status line reports', () => {
        expect(verdictStatus(verdict('diagnosed', ['F1']), lead('cause'))).toBe('Diagnosed');
        expect(verdictStatus(verdict('inconclusive', ['F1']), lead('cause'))).toBe('Likely cause found, not proven');
        expect(verdictStatus(verdict('inconclusive', ['F1']), lead('symptom'))).toBe('Best lead found, not proven');
        expect(verdictStatus(verdict('inconclusive', ['F1']), lead('info'))).toBe('One fact worth knowing, to check');
        expect(verdictStatus(verdict('inconclusive', ['F1']), [])).toBe('Best lead found, not proven');
        expect(verdictStatus(verdict('inconclusive'), [])).toBe('No known problem found, but some checks could not decide');
        expect(verdictStatus(verdict('no-findings'), [])).toBe('No known problem found');
    });

    it('says that a check found only what it is not sure of is not proven', () => {
        expect(checkLabel('found', [finding('high')])).toBe('Found');
        expect(checkLabel('found', [finding('medium'), finding('low')])).toBe('Found, not proven');
        expect(checkLabel('found', [finding('medium'), finding('high')])).toBe('Found');
        expect(checkLabel('ruled-out', [])).toBe('Ruled out');
        // The time limit cut it off, which the user did not ask for.
        expect(checkLabel('cancelled', [], [], 'time-limit')).toBe('Cut off');
        expect(checkLabel('cancelled', [], [], 'engine-crashed')).toBe('Engine stopped');
        expect(checkLabel('cancelled', [])).toBe('Stopped');
    });

    it('says that a check that found only facts worth knowing found a fact, not a problem', () => {
        const fact = { role: 'info', confidence: 'high' } as Finding;
        const cause = { role: 'cause', confidence: 'medium' } as Finding;
        expect(checkLabel('found', [fact])).toBe('Fact');
        expect(checkTone('found', [fact, fact])).toBe('fact');
        // One problem among the facts makes it a check that found a problem.
        expect(checkLabel('found', [fact, cause])).toBe('Found, not proven');
        expect(checkTone('found', [fact, cause])).toBe('found');
        expect(checkTone('ruled-out', [])).toBe('ruled-out');
    });

    it("gives a fact worth knowing the rule's texts about facts, and every other finding the rule's own", () => {
        const rule = {
            description: 'Reports exceptions that threads were throwing.',
            whatToDo: 'Catch it at the boundary.',
            whenItCanBeWrong: 'It may be caught a moment later.',
            fact: { description: 'Threads that caught the exception they had thrown.', whatToDo: 'Nothing, if the program means to.', whenItCanBeWrong: null },
        } as RuleCatalog['rules'][number];
        const caught = { role: 'info' } as Finding;
        const thrown = { role: 'cause' } as Finding;
        expect(helpOf(rule, caught)).toEqual(rule.fact);
        expect(helpOf(rule, thrown)).toBe(rule);
        expect(helpOf({ ...rule, fact: null }, caught).whatToDo).toBe('Catch it at the boundary.');
    });

    it('calls a finding proven when another check is sure of the same thing', () => {
        const about = (confidence: Finding['confidence']) =>
            ({
                role: 'cause',
                confidence,
                subjects: [
                    { kind: 'thread', id: '5' },
                    { kind: 'type', id: 'System.OutOfMemoryException' },
                ],
            }) as Finding;
        expect(checkLabel('found', [about('medium')], [about('medium'), about('high')])).toBe('Found');
        expect(checkLabel('found', [about('medium')], [about('medium'), { ...about('high'), subjects: [{ kind: 'thread', id: '6' }] }])).toBe(
            'Found, not proven',
        );
    });

    it('lets a check that cites the finding of another check say its own sentence, naming that check instead of an id', () => {
        const leak = { id: 'F1', ruleId: 'DM0100', message: { text: '20,000 PriceWidget objects are referenced only by the event.' } } as Finding;
        const root = { id: 'F2', ruleId: 'DM0102', message: { text: 'Cache.Items keeps 40 MiB alive by itself.' } } as Finding;
        const titleOf = (id: string) => ({ DM0100: 'Event subscribers kept alive only by the event' })[id];
        const run = (ruleId: string, message: string | null, findingIds: string[]) => ({ ruleId, outcome: 'found', message, findingIds }) as RuleRun;

        expect(checkSentences(run('DM0100', null, ['F1']), [leak], titleOf)).toEqual([leak.message.text]);
        expect(
            checkSentences(run('DM0102', 'PriceFeed.PriceChanged keeps 80.7 MiB alive by itself, which F1 already reports.', ['F1']), [leak], titleOf),
        ).toEqual(['PriceFeed.PriceChanged keeps 80.7 MiB alive by itself, which the check “Event subscribers kept alive only by the event” already reports.']);
        expect(
            checkSentences(
                run('DM0102', 'F1.Items keeps 9 MiB alive by itself through Shop.F1, which F1 already reports.', ['F2', 'F1']),
                [root, leak],
                titleOf,
            ),
        ).toEqual([
            root.message.text,
            'F1.Items keeps 9 MiB alive by itself through Shop.F1, which the check “Event subscribers kept alive only by the event” already reports.',
        ]);
    });

    it('labels the lead and every other finding by one rule: a cause is a root cause only when its check is sure of it', () => {
        const of = (role: Finding['role'], confidence: Finding['confidence']) => ({ role, confidence }) as Finding;
        expect(findingLabel(of('cause', 'high'), false)).toBe('Root cause');
        expect(findingLabel(of('cause', 'medium'), false)).toBe('Likely cause, not proven');
        // A chain has one root: a cause another finding leads to is its result.
        expect(findingLabel(of('cause', 'high'), false, true)).toBe('Result, proven');
        expect(findingLabel(of('cause', 'medium'), false, true)).toBe('Likely result, not proven');
        expect(findingLabel(of('cause', 'low'), true)).toBe('Likely cause, not proven');
        expect(findingLabel(of('symptom', 'high'), true)).toBe('Best lead, not proven');
        expect(findingLabel(of('symptom', 'high'), false)).toBe('What you see');
        // A fact worth knowing is never a lead to a problem, nor is its confidence about one.
        expect(findingLabel(of('info', 'high'), true)).toBe('Fact worth knowing');
        expect(confidenceWords(of('info', 'high'))).toBe('high confidence in the measurement');
        expect(confidenceWords(of('cause', 'low'))).toBe('low confidence');
        // Only a proven cause takes the cause's color; an unproven one looks like a lead.
        expect([findingTone(of('cause', 'high'), false), findingTone(of('cause', 'low'), false), findingTone(of('symptom', 'low'), true)]).toEqual([
            'cause',
            'lead',
            'lead',
        ]);
        expect(findingTone(of('info', 'high'), true)).toBe('info');
    });

    it('orders findings as the verdict picks its lead: role, then confidence, then severity', () => {
        const of = (id: string, role: Finding['role'], confidence: Finding['confidence'], severity: Finding['severity']) =>
            ({ id, role, confidence, severity }) as Finding;
        const findings = [
            of('a', 'contributing', 'high', 'critical'),
            of('b', 'cause', 'low', 'critical'),
            of('c', 'cause', 'high', 'medium'),
            of('d', 'cause', 'high', 'high'),
            of('e', 'info', 'high', 'info'),
        ];
        expect(findings.toSorted(byLeadOrder).map((f) => f.id)).toEqual(['d', 'c', 'b', 'a', 'e']);
    });
});

/** A report of `total` rules: the runs given, and the rest ruled out. */
function report(kind: Verdict['kind'], runs: Partial<RuleRun>[], findings: Partial<Finding>[] = [], coverage = 1): AnalysisReport {
    const rules = [...runs, ...Array.from({ length: 18 - runs.length }, () => ({ outcome: 'ruled-out', reasonCode: null }))].map(
        (run, i) => ({ ruleId: `DM${String(i)}`, reasonCode: null, ...run }) as RuleRun,
    );
    return {
        verdict: { kind, text: '', findingIds: findings.map((f) => f.id ?? '') },
        rules,
        findings: findings as Finding[],
        dump: { runtimes: [{ managedHeapCoverage: coverage }] },
    } as unknown as AnalysisReport;
}

const times = <T>(n: number, value: T): T[] => Array.from({ length: n }, () => value);

describe('The status line of a finished analysis', () => {
    const cause = { id: 'F1', role: 'cause', confidence: 'high' } as const;

    it('says Done only of an analysis that ran every check to its end', () => {
        expect(reportStatus(report('diagnosed', [{ outcome: 'found' }], [cause]))).toBe('Done. Diagnosed.');
        expect(reportStatus(report('no-findings', []))).toBe('Done. No known problem found.');
    });

    it('says how an analysis cut short ended, what it found, and how many checks did not finish', () => {
        const stopped = [...times(7, { outcome: 'cancelled' as const }), { outcome: 'cancelled' as const }];
        expect(reportStatus(report('diagnosed', [{ outcome: 'found' }, ...stopped], [cause]))).toBe(
            'Stopped by you: diagnosed, 8 of 18 checks did not finish.',
        );
        const timedOut = times(8, { outcome: 'cancelled' as const, reasonCode: 'time-limit' as const });
        expect(reportStatus(report('diagnosed', [{ outcome: 'found' }, ...timedOut], [cause]))).toBe(
            'Cut off by the time limit: diagnosed, 8 of 18 checks did not finish.',
        );
        const crashed = [
            { outcome: 'failed' as const, reasonCode: 'engine-crashed' as const },
            ...times(7, { outcome: 'cancelled' as const, reasonCode: 'engine-crashed' as const }),
        ];
        expect(reportStatus(report('diagnosed', [{ outcome: 'found' }, ...crashed], [cause]))).toBe(
            'The analysis engine stopped: diagnosed, 8 of 18 checks did not finish.',
        );
        expect(reportStatus(report('inconclusive', crashed))).toBe(
            'The analysis engine stopped: no known problem found so far, 8 of 18 checks did not finish.',
        );
    });

    it('says a dump that was not read could not be analysed', () => {
        expect(reportStatus(report('not-analyzed', times(18, { outcome: 'skipped' as const, reasonCode: 'no-runtime' as const })))).toBe(
            'Could not analyse this dump.',
        );
    });

    it('says a dump without the heap gave not enough data, never that no problem was found', () => {
        const minidump = report(
            'inconclusive',
            [
                ...times(13, { outcome: 'inconclusive' as const, reasonCode: 'heap-not-in-dump' as const }),
                { outcome: 'inconclusive', reasonCode: 'memory-not-in-dump' as const },
            ],
            [],
            0.066,
        );
        const status = reportStatus(minidump);
        expect(status).toBe('Not enough data: 14 of 18 checks need a full dump to decide.');
        expect(status).not.toContain('Done');
        expect(status).not.toContain('No known problem');
        // A whole heap written during a garbage collection is taken again, not taken in full.
        expect(reportStatus(report('inconclusive', [{ outcome: 'inconclusive', reasonCode: 'heap-not-in-dump' as const }]))).toBe(
            'Not enough data: 1 of 18 checks could not decide.',
        );
        expect(
            reportStatus(report('diagnosed', [{ outcome: 'found' }, { outcome: 'inconclusive', reasonCode: 'heap-not-in-dump' as const }], [cause], 0.5)),
        ).toBe('Diagnosed, but 1 of 18 checks need a full dump to decide.');
    });

    it('follows the verdict of a fact worth knowing, and says which checks were left out', () => {
        const fact = { id: 'F1', role: 'info', confidence: 'high' } as const;
        expect(reportStatus(report('inconclusive', [{ outcome: 'found' }], [fact]))).toBe('Done. One fact worth knowing, to check.');
        const rerun = report('diagnosed', [{ outcome: 'found' }], [cause]);
        rerun.rules.pop();
        expect(reportStatus(rerun, ['Native memory outside the runtime'])).toBe('Diagnosed. The check “Native memory outside the runtime” was left out.');
        expect(reportStatus(report('diagnosed', [{ outcome: 'found' }, { outcome: 'failed' }], [cause]))).toBe('Diagnosed, but 1 of 18 checks failed.');
    });
});
