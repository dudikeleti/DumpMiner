import { describe, expect, it } from 'vitest';
import type { Finding, RuleRun, Verdict } from '../host/protocol';
import { checkLabel, checkSentences, verdictStatus } from './labels';

const verdict = (kind: Verdict['kind'], findingIds: string[] = []): Verdict => ({ kind, text: '', findingIds });
const finding = (confidence: Finding['confidence']): Finding => ({ confidence }) as Finding;
const lead = (role: Finding['role']): Finding[] => [{ id: 'F1', role, confidence: 'medium' } as Finding];

describe('Labels', () => {
    it('says which kind of inconclusive verdict the status line reports', () => {
        expect(verdictStatus(verdict('diagnosed', ['F1']), lead('cause'))).toBe('Diagnosed');
        expect(verdictStatus(verdict('inconclusive', ['F1']), lead('cause'))).toBe('Likely cause found, not proven');
        expect(verdictStatus(verdict('inconclusive', ['F1']), lead('symptom'))).toBe('Best lead found, not proven');
        expect(verdictStatus(verdict('inconclusive', ['F1']), [])).toBe('Best lead found, not proven');
        expect(verdictStatus(verdict('inconclusive'), [])).toBe('No known problem found, but some checks could not decide');
        expect(verdictStatus(verdict('no-findings'), [])).toBe('No known problem found');
    });

    it('says that a check found only what it is not sure of is not proven', () => {
        expect(checkLabel('found', [finding('high')])).toBe('Found');
        expect(checkLabel('found', [finding('medium'), finding('low')])).toBe('Found, not proven');
        expect(checkLabel('found', [finding('medium'), finding('high')])).toBe('Found');
        expect(checkLabel('ruled-out', [])).toBe('Ruled out');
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
});
