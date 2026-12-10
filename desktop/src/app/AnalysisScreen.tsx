import { useEffect, useRef, useSyncExternalStore } from 'react';
import { Button } from 'react-aria-components';
import type { Finding, RuleCatalog, Verdict } from '../host/protocol';
import { reportToLaunchTest } from '../host/launch-test';
import type { AnalysisSession, AnalysisState } from './analysis-session';
import { fileName, kindLabel, outcomeLabel, roleLabel } from './labels';

export function AnalysisScreen({ session, catalog, onDone }: { session: AnalysisSession; catalog: RuleCatalog; onDone: () => void }) {
    const state = useSyncExternalStore(session.subscribe, session.getSnapshot);
    const heading = useRef<HTMLHeadingElement>(null);
    const running = state.phase === 'opening' || state.phase === 'analyzing';

    useEffect(() => {
        heading.current?.focus();
    }, []);

    useEffect(() => {
        if (!running) {
            // What the window shows, read after it rendered, so CI's launch test checks the page in each system's web view.
            reportToLaunchTest(() => ({
                screen: 'analysis',
                phase: state.phase,
                status: state.report?.status ?? null,
                verdict: state.report?.verdict.kind ?? null,
                sentence: document.querySelector('.verdict .sentence')?.textContent ?? null,
                checks: document.querySelectorAll('.checks li').length,
            }));
        }
    }, [running, state]);

    return (
        <main className="screen analysis">
            <header className="title">
                <div>
                    <h1 ref={heading} tabIndex={-1}>
                        {fileName(state.path)}
                    </h1>
                    <p className="mute small path-text">{state.path}</p>
                </div>
                {/* One button that changes, so keyboard focus stays on it from Stop to the end of the analysis. */}
                <Button className={running ? 'react-aria-Button quiet' : 'react-aria-Button'} onPress={running ? () => session.stop() : onDone}>
                    {running ? (state.stopping ? 'Stopping…' : 'Stop') : 'Open another dump'}
                </Button>
            </header>
            <p className="status" role="status">
                {statusText(state)}
            </p>
            {state.error !== null && (
                <div className="banner error" role="alert">
                    <p>{state.error.message}</p>
                    {state.error.hint !== null && <p className="small">{state.error.hint}</p>}
                </div>
            )}
            {state.report !== null ? (
                <Report state={state} />
            ) : (
                state.firstVerdict !== null && (
                    <section className="verdict provisional" aria-labelledby="first-verdict">
                        <h2 id="first-verdict">First verdict</h2>
                        <VerdictText verdict={state.firstVerdict} />
                        {running && !state.stopping && <p className="small mute">The heap checks are still running, so this can change.</p>}
                    </section>
                )
            )}
            <Checks state={state} catalog={catalog} />
        </main>
    );
}

function statusText(state: AnalysisState): string {
    switch (state.phase) {
        case 'opening':
            return state.stopping ? 'Stopping once the dump is open…' : "Opening the dump and its runtime's debugging component…";
        case 'analyzing':
            // Announced on changes only: once when the checks start, once with the first verdict, once when stopping.
            if (state.stopping) {
                return 'Stopping: the checks that finished are kept.';
            }

            return state.firstVerdict === null ? 'Checking the threads…' : `First verdict: ${kindLabel(state.firstVerdict.kind)}. Checking the heap…`;
        case 'done':
            return state.report === null ? '' : `Done. ${kindLabel(state.report.verdict.kind)}.`;
        case 'stopped':
            return 'Stopped before the checks started.';
        case 'failed':
            return 'The dump could not be analysed.';
    }
}

function VerdictText({ verdict }: { verdict: Verdict }) {
    return (
        <>
            <p className={`kind ${verdict.kind}`}>{kindLabel(verdict.kind)}</p>
            <p className="sentence">{verdict.text}</p>
        </>
    );
}

function Report({ state }: { state: AnalysisState }) {
    const report = state.report;
    if (report === null) {
        return null;
    }

    const lead = report.verdict.findingIds.map((id) => report.findings.find((f) => f.id === id)).filter((f): f is Finding => f !== undefined);
    const rest = report.findings.filter((f) => !report.verdict.findingIds.includes(f.id));
    return (
        <>
            <section className="verdict" aria-labelledby="verdict">
                <h2 id="verdict">Verdict</h2>
                <VerdictText verdict={report.verdict} />
                {report.status !== 'complete' && (
                    <p className="banner">
                        <b>{report.status === 'partial' ? 'Partial' : 'Failed'}</b>: some checks did not finish or could not decide. What was found is real;
                        what was not found is not ruled out.
                    </p>
                )}
            </section>
            {report.findings.length > 0 && (
                <section aria-labelledby="findings">
                    <h2 id="findings">Findings</h2>
                    <ul className="plain findings">
                        {[...lead, ...rest].map((finding) => (
                            <li key={finding.id}>
                                <span className={`role ${finding.role}`}>{roleLabel(finding.role)}</span>
                                <span>{finding.message.text}</span>
                            </li>
                        ))}
                    </ul>
                </section>
            )}
        </>
    );
}

function Checks({ state, catalog }: { state: AnalysisState; catalog: RuleCatalog }) {
    const groups = [
        { cost: 'stacks', title: 'Thread checks', note: 'run first, so a first verdict comes early' },
        { cost: 'heap', title: 'Heap checks', note: 'walk every object' },
    ] as const;
    return (
        <section aria-labelledby="checks">
            <h2 id="checks">Checks</h2>
            {groups.map(({ cost, title, note }) => (
                <div key={cost}>
                    <h3>
                        {title} <span className="mute small">{note}</span>
                    </h3>
                    <ul className="plain checks">
                        {catalog.rules
                            .filter((rule) => rule.cost === cost)
                            .map((rule) => {
                                const run = state.report?.rules.find((r) => r.ruleId === rule.id) ?? state.runs.get(rule.id);
                                return (
                                    <li key={rule.id} className={run === undefined ? 'pending' : run.outcome}>
                                        <span className="out">
                                            {run === undefined ? (state.phase === 'analyzing' ? 'Waiting' : 'Not run') : outcomeLabel(run.outcome)}
                                        </span>
                                        <span>
                                            {rule.title} <span className="mute small mono">{rule.id}</span>
                                        </span>
                                    </li>
                                );
                            })}
                    </ul>
                </div>
            ))}
        </section>
    );
}
