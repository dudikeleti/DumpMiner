import { renderToStaticMarkup } from 'react-dom/server';
import { afterEach, describe, expect, it } from 'vitest';
import { textOf, wordsOf } from '../testing/text';
import { byStrength, Experimental, likely, MEASURED, measuredOn, measurementOf, ScoreTable, type Measurement } from './measured';
import { DEFAULT_SETTINGS, setAiSettings } from './settings';

const QWEN: Measurement = {
    model: 'qwen3.5:9b',
    place: 'ollama',
    date: '2026-12-13',
    withChecks: { count: 24, of: 25 },
    onItsOwn: { count: 8, of: 25 },
    wrongProblem: { count: 6, of: 25 },
    falseAlarms: { count: 6, of: 17 },
};
const HOSTED: Measurement = {
    model: 'big-model',
    place: 'openai',
    date: '2026-12-17',
    withChecks: { count: 25, of: 25 },
    onItsOwn: { count: 15, of: 25 },
    wrongProblem: { count: 0, of: 25 },
    falseAlarms: { count: 2, of: 17 },
};
const SMALL: Measurement = { ...HOSTED, model: 'small-model', withChecks: null, onItsOwn: { count: 5, of: 25 } };

const shown = (measured?: readonly Measurement[]) =>
    textOf(renderToStaticMarkup(measured === undefined ? <Experimental /> : <Experimental measured={measured} />));

describe('how often a model is right', () => {
    afterEach(() => {
        setAiSettings(DEFAULT_SETTINGS);
    });

    it('says, in three lines with the model and the day, how often the measured model was right and wrong', () => {
        const text = shown([QWEN]);
        expect(text).toContain("How often qwen3.5:9b was right on DumpMiner's own test dumps, measured on 13 December 2026:");
        expect(text).toContain("With the results of DumpMiner's checks, the rules behind the verdict: it found the problem in 24 of 25 dumps.");
        expect(text).toContain('On its own, with the checks for that problem left out: it found it in 8 of 25, and named a wrong problem in 6.');
        expect(text).toContain('On its own, on 17 dumps with no problem or built to mislead: it named a problem that is not there in 6.');
        expect(text).toContain('The verdict and the findings always come from the checks, never from the model.');
        // One model has nothing to be compared with.
        expect(text).not.toContain('Compare');
    });

    it('shows the numbers of the model the settings use, and says when that model was not measured', () => {
        setAiSettings({ on: true, place: 'openai', model: 'big-model' });
        expect(shown([QWEN, HOSTED])).toContain('How often big-model was right');
        setAiSettings({ on: true, place: 'openai', model: 'other-model' });
        const text = shown([QWEN, HOSTED]);
        expect(text).toContain('How often qwen3.5:9b was right');
        expect(text).toContain('The model you chose has not been measured: these are the numbers of qwen3.5:9b.');
        expect(text).toContain('Compare the 2 measured models');
    });

    it('finds the measurement of the settings, the default Ollama model included, and none for a server of their own', () => {
        expect(measurementOf({ ...DEFAULT_SETTINGS, place: 'ollama', model: '' }, [QWEN, HOSTED])).toBe(QWEN);
        expect(measurementOf({ ...DEFAULT_SETTINGS, place: 'openai', model: ' big-model ' }, [QWEN, HOSTED])).toBe(HOSTED);
        expect(measurementOf({ ...DEFAULT_SETTINGS, place: 'ollama', model: 'big-model' }, [QWEN, HOSTED])).toBeNull();
        expect(measurementOf({ ...DEFAULT_SETTINGS, place: 'local', model: 'qwen3.5:9b' }, [QWEN, HOSTED])).toBeNull();
    });

    it('orders the models by what they found on their own, then by fewer wrong problems, then by fewer false alarms', () => {
        expect(byStrength([SMALL, QWEN, HOSTED]).map((m) => m.model)).toEqual(['big-model', 'qwen3.5:9b', 'small-model']);
        expect(byStrength([{ ...HOSTED, model: 'a', falseAlarms: { count: 9, of: 17 } }, HOSTED]).map((m) => m.model)).toEqual(['big-model', 'a']);
        expect(
            byStrength([{ ...HOSTED, model: 'a', wrongProblem: { count: 1, of: 25 }, falseAlarms: { count: 0, of: 17 } }, HOSTED]).map((m) => m.model),
        ).toEqual(['big-model', 'a']);
    });

    it('compares the models in a table, the strongest first, marks the one chosen and says what each column counts', () => {
        const markup = renderToStaticMarkup(<ScoreTable measured={[SMALL, QWEN, HOSTED]} yours={QWEN} choice="chosen" />);
        const text = wordsOf(markup);
        expect(text).toContain('25 dumps with a known problem and 17 with none or built to mislead');
        const rows = [...markup.matchAll(/<tr[^>]*>.*?<\/tr>/g)].map((m) => wordsOf(m[0]));
        expect(rows[0]).toContain('Model With the checks On its own Wrong problem False alarms');
        expect(rows[1]).toContain(
            'big-model OpenAI, a service on the internet, measured on 17 December 2026 25 of 25 (100%) likely 87–100% 15 of 25 (60%) likely 41–77% 0 of 25 (0%) likely 0–13% 2 of 17 (12%) likely 3–34%',
        );
        expect(rows[2]).toContain(
            'qwen3.5:9b your choice Ollama, on this machine, measured on 13 December 2026 24 of 25 (96%) likely 80–99% 8 of 25 (32%) likely 17–52% 6 of 25 (24%) likely 12–43%',
        );
        expect(rows[3]).toContain('small-model OpenAI, a service on the internet, measured on 17 December 2026 not measured 5 of 25 (20%) likely 9–39%');
        expect(markup).toContain('class="yours"');
        // On a narrow window each score is named by its column (styles.css), and the roles keep the table a table.
        expect([...markup.matchAll(/data-label="([^"]+)"/g)].slice(0, 4).map((m) => m[1])).toEqual([
            'With the checks',
            'On its own',
            'Wrong problem',
            'False alarms',
        ]);
        expect(markup).toContain('<table class="scores" role="table">');
        expect(text).toContain("Wrong problem The same dumps, on its own: where it named a problem that is not the dump's.");
        expect(text).toContain('False alarms Dumps with no problem, or built to be mistaken for one, where on its own it named a problem that is not there.');
    });

    it("calls the model the settings use the default, not the user's choice, when they chose none", () => {
        const markup = renderToStaticMarkup(<ScoreTable measured={[QWEN, HOSTED]} yours={QWEN} choice="default" />);
        expect(wordsOf(markup)).toContain('qwen3.5:9b the default Ollama');
        expect(wordsOf(markup)).not.toContain('your choice');
        // AI help off, nothing chosen: the default's row, as the default.
        setAiSettings({ ...DEFAULT_SETTINGS, on: false });
        expect(shown([QWEN, HOSTED])).toContain('How often qwen3.5:9b was right');
    });

    it('gives the range that likely holds the true rate, as the accuracy workflow reports it', () => {
        const percent = (count: number, of: number) => likely({ count, of }).map((x) => Math.round(x * 100));
        expect(percent(15, 25)).toEqual([41, 77]);
        expect(percent(5, 25)).toEqual([9, 39]);
        expect(percent(0, 12)).toEqual([0, 24]);
        expect(percent(2, 12)).toEqual([5, 45]);
        expect(percent(6, 25)).toEqual([12, 43]);
        expect(percent(0, 0)).toEqual([0, 100]);
    });

    it('measured every model on the same dumps, so that the table compares like with like', () => {
        const sets = new Set(MEASURED.map((m) => `${String(m.onItsOwn.of)} ${String(m.falseAlarms.of)} ${String(m.withChecks?.of ?? m.onItsOwn.of)}`));
        expect([...sets]).toHaveLength(1);
    });

    it('keeps the measured numbers of the latest run of each model', () => {
        expect(MEASURED.length).toBeGreaterThan(0);
        for (const m of MEASURED) {
            expect(measuredOn(m.date)).toMatch(/^\d{1,2} [A-Z][a-z]+ \d{4}$/);
            expect(m.withChecks === null || m.withChecks.count <= m.withChecks.of).toBe(true);
            expect(m.onItsOwn.count).toBeLessThanOrEqual(m.onItsOwn.of);
            expect(m.onItsOwn.count + m.wrongProblem.count).toBeLessThanOrEqual(m.onItsOwn.of);
            expect(m.wrongProblem.of).toBe(m.onItsOwn.of);
            expect(m.falseAlarms.count).toBeLessThanOrEqual(m.falseAlarms.of);
        }
    });
});
