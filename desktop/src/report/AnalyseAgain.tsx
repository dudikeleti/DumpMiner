import { useState } from 'react';
import { Button, Label, ListBox, ListBoxItem, Popover, Select, SelectValue } from 'react-aria-components';
import { cutOf } from '../app/labels';
import { longerThan, TIME_LIMITS, type AnalysisOptions } from '../app/analysis-options';
import type { AnalysisReport, RuleCatalog } from '../host/protocol';
import './again.css';

/**
 * How to check what an analysis that was cut short did not: the whole analysis again, with a time limit picked from a
 * list when the time limit or the user cut it, or without the check that stopped the analysis engine when the engine
 * stopped. Nothing when the analysis was not cut short.
 */
export function AnalyseAgain({
    report,
    catalog,
    options,
    onAgain,
}: {
    report: AnalysisReport;
    catalog: RuleCatalog;
    options: AnalysisOptions;
    onAgain: (options: AnalysisOptions) => void;
}) {
    const cut = cutOf(report.rules);
    // A cut by the time limit offers the next longer one first; a stop, the one it had.
    const [limit, setLimit] = useState(() => (cut === 'time-limit' ? longerThan(options.timeLimitSeconds) : options.timeLimitSeconds));
    if (cut === null) {
        return null;
    }

    if (cut === 'engine-crashed') {
        const without = withoutCulprit(report, catalog, options);
        return (
            <div className="again">
                {without === null ? (
                    <Button onPress={() => onAgain(options)}>Analyse again</Button>
                ) : (
                    <Button onPress={() => onAgain(without.options)}>Analyse again without “{without.title}”</Button>
                )}
            </div>
        );
    }

    return (
        <div className="again">
            <Select
                className="field"
                value={limit}
                onChange={(key) => {
                    if (typeof key === 'number') {
                        setLimit(key);
                    }
                }}
            >
                <Label>Time limit</Label>
                <Button className="react-aria-Button select-button">
                    <SelectValue />
                    <span aria-hidden="true">▾</span>
                </Button>
                <Popover className="select-popover">
                    <ListBox items={TIME_LIMITS.map((choice) => ({ id: choice.seconds, label: choice.label }))}>
                        {(choice) => (
                            <ListBoxItem id={choice.id} textValue={choice.label} className="react-aria-ListBoxItem again-choice">
                                {choice.label}
                            </ListBoxItem>
                        )}
                    </ListBox>
                </Popover>
            </Select>
            <Button onPress={() => onAgain({ ...options, timeLimitSeconds: limit })}>Analyse again</Button>
        </div>
    );
}

/**
 * The options that analyse a dump again without the check that was running when the analysis engine stopped, and
 * without those left out before, with that check's title; null when no check was running, as when the engine stopped
 * before the first one.
 */
export function withoutCulprit(report: AnalysisReport, catalog: RuleCatalog, options: AnalysisOptions): { title: string; options: AnalysisOptions } | null {
    // The rule that was running fails; the ones after it were never started.
    const culprit = report.rules.find((run) => run.outcome === 'failed' && run.reasonCode === 'engine-crashed');
    if (culprit === undefined) {
        return null;
    }

    const leftOut = [...options.leftOut, culprit.ruleId];
    return { title: culprit.title, options: { ...options, leftOut, rules: catalog.rules.map((rule) => rule.id).filter((id) => !leftOut.includes(id)) } };
}

/** What an analysis left out, and why: each check left out stopped the analysis engine the time before. */
export function LeftOut({ report, catalog, options }: { report: AnalysisReport; catalog: RuleCatalog; options: AnalysisOptions }) {
    if (options.leftOut.length === 0 || report.verdict.kind === 'not-analyzed') {
        return null;
    }

    const titles = options.leftOut.map((id) => `“${catalog.rules.find((rule) => rule.id === id)?.title ?? id}”`);
    const named = titles.length === 1 ? `the check ${titles[0] ?? ''}` : `the checks ${titles.slice(0, -1).join(', ')} and ${titles.at(-1) ?? ''}`;
    return (
        <div className="banner" role="note">
            <p>
                <b>Left out</b>: {named}, because the analysis engine stopped while {titles.length === 1 ? 'it' : 'each'} ran when this dump was analysed
                before. {titles.length === 1 ? 'Its problem is' : 'Their problems are'} not ruled out.
            </p>
        </div>
    );
}
