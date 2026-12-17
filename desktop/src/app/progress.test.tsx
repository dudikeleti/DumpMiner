import { renderToStaticMarkup } from 'react-dom/server';
import { afterEach, describe, expect, it, vi } from 'vitest';
import type { RuleCatalog, RuleRun } from '../host/protocol';
import goldenCatalog from '../../../tests/golden/1.0/rule-catalog.json';
import type { AnalysisState } from './analysis-session';
import { DEFAULT_OPTIONS } from './analysis-options';
import { Checks, Elapsed, runningCheck } from './AnalysisScreen';
import { elapsed } from '../report/format';
import { textOf } from '../testing/text';

const catalog = goldenCatalog as unknown as RuleCatalog;
const done = (ruleId: string) => ({ ruleId, outcome: 'ruled-out', findingIds: [], evidenceIds: [], message: null }) as unknown as RuleRun;

const state = (change: Partial<AnalysisState>): AnalysisState => ({
    path: '/dumps/app.dmp',
    phase: 'analyzing',
    info: null,
    runs: new Map(),
    findings: [],
    firstVerdict: null,
    report: null,
    error: null,
    stopping: false,
    options: DEFAULT_OPTIONS,
    started: 0,
    checkStarted: 0,
    ...change,
});

describe('progress', () => {
    afterEach(() => vi.useRealTimers());

    it('says the check that runs now: the first without a result, the stack checks before the heap checks, in the order of their IDs', () => {
        const stacks = catalog.rules.filter((r) => r.cost === 'stacks');
        const heap = catalog.rules.filter((r) => r.cost === 'heap');
        expect(stacks.length).toBeGreaterThan(1);
        expect(heap.length).toBeGreaterThan(0);
        expect(runningCheck(state({}), catalog)?.id).toBe(stacks[0]?.id);
        const allStacks = new Map(stacks.map((r) => [r.id, done(r.id)]));
        expect(runningCheck(state({ runs: allStacks }), catalog)?.id).toBe(heap[0]?.id);
        // A catalog in another order names the same check.
        expect(runningCheck(state({ runs: allStacks }), { ...catalog, rules: [...catalog.rules].reverse() })?.id).toBe(heap[0]?.id);
        expect(runningCheck(state({ stopping: true }), catalog)).toBeNull();
        expect(runningCheck(state({ phase: 'done' }), catalog)).toBeNull();
    });

    it('marks the check that runs now apart from those that wait', () => {
        const first = catalog.rules[0];
        const markup = renderToStaticMarkup(<Checks state={state({ runs: new Map([[first?.id ?? '', done(first?.id ?? '')]]) })} catalog={catalog} />);
        expect(markup.match(/class="pending running"/g)).toHaveLength(1);
        expect(markup).toContain(`<li class="pending running" data-rule="${catalog.rules[1]?.id ?? ''}"><span class="out">Running</span>`);
        expect(markup.match(/<span class="out">Waiting<\/span>/g)).toHaveLength(catalog.rules.length - 2);
    });

    it('says how long the dump has been checked, and the check that runs now for how long', () => {
        vi.useFakeTimers({ toFake: ['Date'] });
        vi.setSystemTime(100_000);
        const text = textOf(renderToStaticMarkup(<Elapsed state={state({ started: 28_000, checkStarted: 55_000 })} catalog={catalog} />));
        expect(text).toBe(`Running for 1\u00a0min 12\u00a0s. Now: ${catalog.rules[0]?.title ?? ''}, for 45\u00a0s.`);
        expect(textOf(renderToStaticMarkup(<Elapsed state={state({ phase: 'opening', started: 97_500, checkStarted: null })} catalog={catalog} />))).toBe(
            'Opening for 2\u00a0s.',
        );
    });

    it('counts seconds, then minutes, then hours', () => {
        expect([elapsed(0), elapsed(59_999), elapsed(60_000), elapsed(3_599_000), elapsed(3_600_000), elapsed(7_500_000)]).toEqual([
            '0\u00a0s',
            '59\u00a0s',
            '1\u00a0min 0\u00a0s',
            '59\u00a0min 59\u00a0s',
            '1\u00a0h 0\u00a0min',
            '2\u00a0h 5\u00a0min',
        ]);
    });
});
