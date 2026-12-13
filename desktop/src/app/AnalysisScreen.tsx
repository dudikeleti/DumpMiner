import { useEffect, useMemo, useRef, useState, useSyncExternalStore } from 'react';
import { Button, Tab, TabList, TabPanel, Tabs, type Key } from 'react-aria-components';
import { AiContext } from '../ai/context';
import { PrivacyPreview } from '../ai/PrivacyPreview';
import { modelChoice, settingsProblem, showAiSettings, useAiSettings } from '../ai/settings';
import type { RuleCatalog, Verdict } from '../host/protocol';
import { CompareView } from '../compare/CompareView';
import type { CompareSession } from '../compare/compare-session';
import { MemoryView } from '../memory/MemoryView';
import { evidenceTitle, type OpenEvidence } from '../report/Evidence';
import type { MemorySession } from '../memory/memory-session';
import { Report } from '../report/Report';
import { noteProgressCommitted, reportToLaunchTest } from '../host/launch-test';
import type { AnalysisSession, AnalysisState } from './analysis-session';
import { setExpert, useExpert } from './expert';
import { Palette, type PaletteItem } from './Palette';
import { checkLabel, checkSentences, fileName, kindLabel, sentenceSaysKind, verdictStatus } from './labels';

const MAC = /Mac|iPhone|iPad/.test(globalThis.navigator.userAgent);

export function AnalysisScreen({
    session,
    catalog,
    onDone,
    onAgain,
}: {
    session: AnalysisSession;
    catalog: RuleCatalog;
    onDone: () => void;
    /** Opens the same dump again. */
    onAgain?: () => void;
}) {
    const state = useSyncExternalStore(session.subscribe, session.getSnapshot);
    const heading = useRef<HTMLHeadingElement>(null);
    const running = state.phase === 'opening' || state.phase === 'analyzing';
    const [view, setView] = useState<Key>('report');
    // Measured on the first visit to the memory view: it walks the heap, which a large dump makes slow.
    const [memory, setMemory] = useState<MemorySession | null>(null);
    const [compare, setCompare] = useState<CompareSession | null>(null);
    const show = (key: Key) => {
        if (key === 'memory') {
            setMemory(session.memory());
        } else if (key === 'compare') {
            setCompare(session.compare());
        }

        setView(key);
    };

    useEffect(() => {
        heading.current?.focus();
    }, []);

    const expert = useExpert();
    const [evidence, setEvidence] = useState<OpenEvidence | null>(null);
    const [palette, setPalette] = useState(false);
    // Evidence opened from the palette has no claim to give focus back to: the dump's heading takes it.
    const fromPalette = useRef(false);
    const closeEvidence = (next: OpenEvidence | null) => {
        setEvidence(next);
        if (next === null && fromPalette.current) {
            fromPalette.current = false;
            setTimeout(() => heading.current?.focus(), 0);
        }
    };

    useEffect(() => {
        const onKey = (event: globalThis.KeyboardEvent) => {
            if ((event.ctrlKey || event.metaKey) && !event.altKey && event.key.toLowerCase() === 'k') {
                event.preventDefault();
                setPalette(true);
            }
        };
        document.addEventListener('keydown', onKey);
        return () => document.removeEventListener('keydown', onKey);
    }, []);

    const report = state.report;
    const ai = useAiSettings();
    // Once the analysis has ended; the host explains the report it returned.
    const notes = useMemo(() => (report === null ? null : session.notes()), [session, report]);
    const aiContext = useMemo(() => (notes === null ? null : { notes, settings: ai }), [notes, ai]);
    const items: PaletteItem[] = [
        ...(report === null
            ? []
            : [
                  { id: 'view-report', label: 'Report', group: 'View', run: () => show('report') },
                  { id: 'view-memory', label: 'Memory: where it goes and what keeps it', group: 'View', run: () => show('memory') },
                  { id: 'view-compare', label: 'Compare with other dumps of this process', group: 'View', run: () => show('compare') },
                  ...Object.entries(report.evidence).map(([evidenceId, item]) => {
                      const finding = report.findings.find((f) => f.evidenceIds.includes(evidenceId));
                      return {
                          id: `evidence-${evidenceId}`,
                          label: evidenceTitle(item),
                          group:
                              finding === undefined
                                  ? 'Evidence'
                                  : `Evidence for ${report.rules.find((r) => r.ruleId === finding.ruleId)?.title ?? finding.ruleId}`,
                          run: () => {
                              show('report');
                              fromPalette.current = true;
                              setEvidence({ evidenceId, findingId: finding?.id ?? null });
                          },
                      };
                  }),
              ]),
        ...(notes !== null && ai.on
            ? [
                  {
                      id: 'explain-verdict',
                      label: 'Explain the verdict with AI',
                      group: 'AI note',
                      run: () => {
                          show('report');
                          if (settingsProblem(ai) === null) {
                              notes.ask({ kind: 'verdict' }, modelChoice(ai));
                          } else {
                              showAiSettings(true);
                          }
                      },
                  },
              ]
            : []),
        { id: 'expert', label: expert ? 'Turn the expert view off' : 'Turn the expert view on', group: 'Setting', run: () => setExpert(!expert) },
        { id: 'ai-settings', label: `AI notes settings (${ai.on ? 'on' : 'off'})`, group: 'Setting', run: () => showAiSettings(true) },
        ...(running ? [] : [{ id: 'open', label: 'Open another dump', group: 'Dump', run: onDone }]),
    ];

    // CI's launch test times each rule's progress from its arrival to the screen.
    useEffect(noteProgressCommitted, [state.runs]);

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
                <div className="title-actions">
                    <Button className="react-aria-Button quiet" onPress={() => setPalette(true)} aria-keyshortcuts="Control+K Meta+K">
                        Go to… <kbd>{MAC ? '⌘ K' : 'Ctrl K'}</kbd>
                    </Button>
                    {/* One button that changes, so keyboard focus stays on it from Stop to the end of the analysis. */}
                    <Button className={running ? 'react-aria-Button quiet' : 'react-aria-Button'} onPress={running ? () => session.stop() : onDone}>
                        {running ? (state.stopping ? 'Stopping…' : 'Stop') : 'Open another dump'}
                    </Button>
                </div>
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
                <Tabs selectedKey={view} onSelectionChange={show}>
                    <TabList aria-label="Views of this dump" className="views">
                        <Tab id="report">Report</Tab>
                        <Tab id="memory">Memory</Tab>
                        <Tab id="compare">Compare</Tab>
                    </TabList>
                    <TabPanel id="report">
                        <AiContext value={aiContext}>
                            <Report report={state.report} catalog={catalog} open={evidence} onOpenChange={closeEvidence} onAgain={onAgain} />
                        </AiContext>
                        <Checks state={state} catalog={catalog} />
                    </TabPanel>
                    <TabPanel id="memory">
                        {memory === null ? (
                            <p className="mute">The host stopped, so the memory cannot be measured. Open the dump again.</p>
                        ) : (
                            <MemoryView session={memory} />
                        )}
                    </TabPanel>
                    <TabPanel id="compare">
                        {compare === null ? (
                            <p className="mute">The host stopped, so no dump can be compared. Open the dump again.</p>
                        ) : (
                            <CompareView session={compare} />
                        )}
                    </TabPanel>
                </Tabs>
            ) : (
                <>
                    {state.firstVerdict !== null && (
                        <section className="verdict provisional" aria-labelledby="first-verdict">
                            <h2 id="first-verdict">First verdict</h2>
                            <VerdictText verdict={state.firstVerdict} />
                            {running && !state.stopping && <p className="small mute">The heap checks are still running, so this can change.</p>}
                        </section>
                    )}
                    <Checks state={state} catalog={catalog} />
                </>
            )}
            <Palette isOpen={palette} onOpenChange={setPalette} items={items} />
            {notes !== null && <PrivacyPreview notes={notes} />}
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

            return state.firstVerdict === null
                ? 'Checking the threads…'
                : `First verdict: ${verdictStatus(state.firstVerdict, state.findings)}. Checking the heap…`;
        case 'done':
            return state.report === null ? '' : `Done. ${verdictStatus(state.report.verdict, state.report.findings)}.`;
        case 'stopped':
            return 'Stopped before the checks started.';
        case 'failed':
            return 'The dump could not be analysed.';
    }
}

function VerdictText({ verdict }: { verdict: Verdict }) {
    return (
        <>
            {!sentenceSaysKind(verdict.kind) && <p className={`kind ${verdict.kind}`}>{kindLabel(verdict.kind)}</p>}
            <p className="sentence">{verdict.text}</p>
        </>
    );
}

function Checks({ state, catalog }: { state: AnalysisState; catalog: RuleCatalog }) {
    const titleOf = (ruleId: string) => catalog.rules.find((rule) => rule.id === ruleId)?.title;
    const expert = useExpert();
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
                                const findings = (state.report?.findings ?? state.findings).filter((f) => run?.findingIds.includes(f.id) === true);
                                return (
                                    <li key={rule.id} className={run === undefined ? 'pending' : run.outcome} data-rule={rule.id}>
                                        <span className="out">
                                            {run === undefined ? (state.phase === 'analyzing' ? 'Waiting' : 'Not run') : checkLabel(run.outcome, findings)}
                                        </span>
                                        <span>
                                            {rule.title}
                                            {expert && <span className="mute small mono"> {rule.id}</span>}
                                            {run !== undefined &&
                                                checkSentences(run, findings, titleOf).map((sentence) => (
                                                    <span key={sentence} className="small mute found-text">
                                                        {sentence}
                                                    </span>
                                                ))}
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
