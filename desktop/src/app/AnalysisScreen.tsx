import { Fragment, useEffect, useEffectEvent, useMemo, useRef, useState, useSyncExternalStore } from 'react';
import { Button, Tab, TabList, TabPanel, Tabs, ToggleButton, Tooltip, TooltipTrigger, type Key } from 'react-aria-components';
import { useAiState } from '../ai/model-check';
import { settingsProblem, showAiSettings, useAiSettings } from '../ai/settings';
import type { Finding, InvestigationPlace, RuleCatalog, Verdict } from '../host/protocol';
import { askWith, AskPanel } from '../ask/AskPanel';
import { AskContext, type AskAbout } from '../ask/context';
import { EXPLAIN_VERDICT } from '../ask/AskButton';
import { placeWords, askPlace } from '../ask/ask-places';
import { CompareView } from '../compare/CompareView';
import type { CompareSession } from '../compare/compare-session';
import { MemoryView } from '../memory/MemoryView';
import { ExploreContext, PlaceContext, type Explorer } from '../explore/context';
import { HeapView } from '../explore/HeapView';
import { ModulesView } from '../explore/ModulesView';
import { CodeView } from '../explore/CodeView';
import { describePlace, isTab, Navigation, type Place } from '../explore/places';
import { exploreItems, lookUpQuery, queryItems } from '../explore/palette';
import { UsagesView } from '../explore/UsagesView';
import { ThreadsView } from '../explore/ThreadsView';
import { ThreadsLists, ThreadsNav } from '../explore/AsyncViews';
import '../explore/explore.css';
import { evidenceTitle, hasBody, type OpenEvidence } from '../report/Evidence';
import type { MemorySession } from '../memory/memory-session';
import { Breakable } from '../report/Breakable';
import { findingText, Report, runText } from '../report/Report';
import { useNames } from '../report/names';
import { choiceName, setThemeChoice, THEME_CHOICES, useThemeChoice } from '../themes/theme';
import { noteProgressCommitted, reportToLaunchTest } from '../host/launch-test';
import type { AnalysisSession, AnalysisState } from './analysis-session';
import { setExpert, useCheckIds, useExpert } from './expert';
import { showSettings } from './SettingsDialog';
import { Palette, type PaletteItem } from './Palette';
import { CHECK_WORDS, checkLabel, checkSentences, checkTone, fileName, kindLabel, reportStatus, sentenceSaysKind, verdictStatus } from './labels';
import type { AnalysisOptions } from './analysis-options';
import { elapsed, plural } from '../report/format';

const MAC = /Mac|iPhone|iPad/.test(globalThis.navigator.userAgent);

/** The views that read the dump through its .NET runtime: every one but the report. */
const VIEWS_OF_THE_RUNTIME = ['memory', 'compare', 'threads', 'heap', 'modules', 'code'];

export function AnalysisScreen({
    session,
    catalog,
    onDone,
    onAgain,
}: {
    session: AnalysisSession;
    catalog: RuleCatalog;
    onDone: () => void;
    /** Opens the same dump again and analyses it with the options given. */
    onAgain?: (options: AnalysisOptions) => void;
}) {
    const state = useSyncExternalStore(session.subscribe, session.getSnapshot);
    const heading = useRef<HTMLHeadingElement>(null);
    const running = state.phase === 'opening' || state.phase === 'analyzing';
    // Every view of the dump is a place that back and forward return to.
    const navigation = useMemo(() => new Navigation(), []);
    const moved = useSyncExternalStore(navigation.subscribe, navigation.getSnapshot);
    const { current: place, back, forward } = moved;
    // Measured on the first visit to the memory view: it walks the heap, which a large dump makes slow.
    const [memory, setMemory] = useState<MemorySession | null>(null);
    const [compare, setCompare] = useState<CompareSession | null>(null);
    // A dump whose .NET runtime could not be read leaves the views nothing to read: only the report is offered.
    const notRead = state.report?.verdict.kind === 'not-analyzed';
    const explore = useMemo(() => (state.report === null || notRead ? null : session.explore()), [session, state.report, notRead]);
    // Starts what a view measures before the view shows, so that it never shows without it.
    const prepare = (to: Place) => {
        if (to.tab === 'memory') {
            setMemory(session.memory());
        } else if (to.tab === 'compare') {
            setCompare(session.compare());
        }
    };
    // A link, the palette, back and forward take focus to the view they went to; a tab, or a form that stays, keeps it.
    const go = (to: Place, focus = true) => {
        prepare(to);
        setEvidence(null);
        navigation.go(to, focus);
    };
    const show = (key: Key) => {
        if (isTab(key)) {
            const to = navigation.placeInTab(key);
            prepare(to);
            navigation.go(to, false);
        }
    };
    const move = (backward: boolean) => {
        const to = backward ? navigation.getSnapshot().back : navigation.getSnapshot().forward;
        if (to !== null) {
            prepare(to);
            setEvidence(null);
            if (backward) {
                navigation.back();
            } else {
                navigation.forward();
            }
        }
    };

    useEffect(() => {
        heading.current?.focus();
    }, []);

    const expert = useExpert();
    const names = useNames();
    const theme = useThemeChoice();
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

    const onMove = useEffectEvent(move);
    useEffect(() => {
        const onKey = (event: globalThis.KeyboardEvent) => {
            if ((event.ctrlKey || event.metaKey) && !event.altKey && event.key.toLowerCase() === 'k') {
                event.preventDefault();
                setPalette(true);
            } else if (
                MAC
                    ? event.metaKey && !event.altKey && (event.key === '[' || event.key === ']')
                    : event.altKey && !event.ctrlKey && (event.key === 'ArrowLeft' || event.key === 'ArrowRight')
            ) {
                event.preventDefault();
                onMove(event.key === '[' || event.key === 'ArrowLeft');
            }
        };
        // The back and forward buttons of a mouse.
        const onMouse = (event: MouseEvent) => {
            if (event.button === 3 || event.button === 4) {
                event.preventDefault();
                onMove(event.button === 3);
            }
        };
        document.addEventListener('keydown', onKey);
        document.addEventListener('mouseup', onMouse);
        return () => {
            document.removeEventListener('keydown', onKey);
            document.removeEventListener('mouseup', onMouse);
        };
    }, []);

    useEffect(() => {
        const { current: place, focus } = moved;
        // A thread or a module that was gone to takes focus itself.
        if (
            !focus ||
            (place.tab === 'threads' && place.thread !== null) ||
            (place.tab === 'modules' && place.module !== null && place.metadata === undefined)
        ) {
            return;
        }

        const target =
            place.tab === 'threads' || place.tab === 'heap' || place.tab === 'modules' || place.tab === 'code'
                ? document.querySelector<HTMLElement>('.react-aria-TabPanel h2[tabindex]')
                : document.querySelector<HTMLElement>('.views [role="tab"][aria-selected="true"]');
        target?.focus();
    }, [moved]);

    const explorer = useMemo<Explorer>(
        () => ({ go, replace: (to: Place) => navigation.replace(to), session: explore, dumpPath: state.path }),
        // go reads only state that its calls change, through setters and the navigation.
        // eslint-disable-next-line react-hooks/exhaustive-deps
        [navigation, explore, state.path],
    );
    const report = state.report;
    const ai = useAiSettings();
    const aiNow = useAiState(ai);
    // Ask AI: questions about the dump or what the views show, once the analysis has ended.
    const ask = useMemo(() => (report === null ? null : session.ask()), [session, report]);
    const [askOpen, setAskOpen] = useState(false);
    const askHeading = useRef<HTMLHeadingElement>(null);
    const askToggle = useRef<HTMLButtonElement>(null);
    const openAsk = (open: boolean) => {
        setAskOpen(open);
        // Focus goes to the panel that opened, and back to its button when it closes.
        setTimeout(() => (open ? askHeading.current : askToggle.current)?.focus(), 0);
    };
    // The report's Explain buttons ask in the panel, about the finding or the verdict's lead.
    const askAbout = (place: InvestigationPlace | null, question: string) => {
        if (ask === null || settingsProblem(ai) !== null) {
            showAiSettings(true);
            return;
        }

        openAsk(true);
        askWith(ask, ai, question, place);
    };
    const askContext = useMemo<AskAbout>(
        () => ({ about: askAbout }),
        // askAbout reads the settings and the session, which the memo's keys cover.
        // eslint-disable-next-line react-hooks/exhaustive-deps
        [ask, ai],
    );
    const items: PaletteItem[] = [
        ...(report === null
            ? []
            : [
                  { id: 'view-report', label: 'Report', group: 'View', run: () => go({ tab: 'report' }) },
                  ...(notRead
                      ? []
                      : [
                            { id: 'view-memory', label: 'Memory: where it goes and what keeps it', group: 'View', run: () => go({ tab: 'memory' }) },
                            { id: 'view-compare', label: 'Compare with other dumps of this process', group: 'View', run: () => go({ tab: 'compare' }) },
                        ]),
                  ...exploreItems(explore, go),
                  // A count whose title says it all is a line of its finding's evidence, not a place to go.
                  ...Object.entries(report.evidence).flatMap(([evidenceId, item]) => {
                      if (!hasBody(item)) {
                          return [];
                      }

                      const finding = report.findings.find((f) => f.evidenceIds.includes(evidenceId));
                      return {
                          id: `evidence-${evidenceId}`,
                          label: evidenceTitle(item, names, expert),
                          group:
                              finding === undefined
                                  ? 'Evidence'
                                  : `Evidence for ${report.rules.find((r) => r.ruleId === finding.ruleId)?.title ?? finding.ruleId}`,
                          run: () => {
                              navigation.go({ tab: 'report' });
                              fromPalette.current = true;
                              setEvidence({ evidenceId, findingId: finding?.id ?? null });
                          },
                      };
                  }),
              ]),
        ...(report !== null && ai.on && report.verdict.kind !== 'not-analyzed'
            ? [
                  {
                      id: 'explain-verdict',
                      label: 'Explain the verdict with AI',
                      group: 'AI',
                      run: () => {
                          const lead = report.verdict.findingIds[0];
                          askAbout(lead === undefined ? null : { kind: 'finding', value: lead }, EXPLAIN_VERDICT);
                      },
                  },
              ]
            : []),
        ...(report === null
            ? []
            : [
                  {
                      id: 'ask',
                      label: `Ask AI about ${placeWords(askPlace(place), names)}${ai.on ? '' : ' (AI help is off)'}`,
                      group: 'AI',
                      run: () => openAsk(true),
                  },
              ]),
        { id: 'expert', label: expert ? 'Turn the expert view off' : 'Turn the expert view on', group: 'Setting', run: () => setExpert(!expert) },
        { id: 'settings', label: 'Settings', group: 'Setting', run: () => showSettings(true) },
        ...THEME_CHOICES.map((choice) => ({
            id: `theme-${choice}`,
            label: `Theme: ${choiceName(choice)}${choice === theme ? ' (current)' : ''}`,
            group: 'Setting',
            run: () => setThemeChoice(choice),
        })),
        { id: 'ai-settings', label: `AI help settings (${aiNow.label})`, group: 'Setting', run: () => showAiSettings(true) },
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
        <main className={askOpen && state.report !== null ? 'screen analysis with-ask' : 'screen analysis'}>
            <header className="title">
                <div className="title-name">
                    <h1 ref={heading} tabIndex={-1}>
                        {fileName(state.path)}
                    </h1>
                    <p className="mute small path-text">
                        <Breakable text={state.path} />
                    </p>
                </div>
                <div className="title-actions">
                    {state.report !== null && (
                        <>
                            <Move
                                label="Back"
                                to={back}
                                keys={MAC ? '⌘ [' : 'Alt ←'}
                                shortcut={MAC ? 'Meta+BracketLeft' : 'Alt+ArrowLeft'}
                                onPress={() => move(true)}
                            />
                            <Move
                                label="Forward"
                                to={forward}
                                keys={MAC ? '⌘ ]' : 'Alt →'}
                                shortcut={MAC ? 'Meta+BracketRight' : 'Alt+ArrowRight'}
                                onPress={() => move(false)}
                            />
                        </>
                    )}
                    {state.report !== null && (
                        <ToggleButton ref={askToggle} className="react-aria-ToggleButton ask-toggle" isSelected={askOpen} onChange={openAsk}>
                            {/* Ask AI needs AI help, so the button says when it is off; the panel then says how to turn it on. */}
                            {ai.on ? 'Ask AI' : 'Ask AI (off)'}
                        </ToggleButton>
                    )}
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
                {statusText(state, catalog)}
            </p>
            {running && <Elapsed state={state} catalog={catalog} />}
            {state.error !== null && (
                <div className="banner error" role="alert">
                    <p>{state.error.message}</p>
                    {state.error.hint !== null && <p className="small">{state.error.hint}</p>}
                </div>
            )}
            {state.report !== null ? (
                <ExploreContext value={explorer}>
                    <PlaceContext value={place}>
                        <div className={askOpen ? 'with-panel' : undefined}>
                            <Tabs selectedKey={place.tab} onSelectionChange={show} disabledKeys={notRead ? VIEWS_OF_THE_RUNTIME : []}>
                                {/* The tab list drops aria-describedby, so a group around it carries why its tabs are disabled. */}
                                <div {...(notRead ? { role: 'group', 'aria-describedby': 'views-not-read' } : {})}>
                                    <TabList aria-label="Views of this dump" className="views">
                                        <Tab id="report">Report</Tab>
                                        <Tab id="memory">Memory</Tab>
                                        <Tab id="compare">Compare</Tab>
                                        <Tab id="threads">Threads</Tab>
                                        <Tab id="heap">Heap</Tab>
                                        <Tab id="modules">Modules</Tab>
                                        <Tab id="code">Code</Tab>
                                    </TabList>
                                    {notRead && (
                                        <p id="views-not-read" className="small mute">
                                            Memory, Compare, Threads, Heap, Modules and Code read the dump through its .NET runtime, which DumpMiner could not
                                            read, so they have nothing to show. The report says why, and what can help.
                                        </p>
                                    )}
                                </div>
                                <TabPanel id="report">
                                    <AskContext value={askContext}>
                                        <Report
                                            report={state.report}
                                            catalog={catalog}
                                            open={evidence}
                                            onOpenChange={closeEvidence}
                                            options={state.options}
                                            onAgain={onAgain}
                                        />
                                    </AskContext>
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
                                <TabPanel id="threads">
                                    {place.tab === 'threads' && <ThreadsNav current={place.view ?? null} />}
                                    {place.tab === 'threads' &&
                                        (place.view === undefined ? (
                                            <ThreadsView thread={place.thread} locksTable={place.locks === 'table'} />
                                        ) : (
                                            <ThreadsLists view={place.view} skip={place.skip ?? 0} />
                                        ))}
                                </TabPanel>
                                <TabPanel id="heap">{place.tab === 'heap' && <HeapView place={place.heap} />}</TabPanel>
                                <TabPanel id="modules">
                                    {place.tab === 'modules' && (
                                        <ModulesView
                                            module={place.module}
                                            metadata={place.metadata ?? null}
                                            runtime={place.runtime ?? null}
                                            token={place.token ?? null}
                                        />
                                    )}
                                </TabPanel>
                                <TabPanel id="code">
                                    {place.tab === 'code' &&
                                        (place.usages === true ? (
                                            <UsagesView target={place.target} skip={place.skip ?? 0} />
                                        ) : (
                                            <CodeView target={place.target} at={place.at ?? null} />
                                        ))}
                                </TabPanel>
                            </Tabs>
                            {askOpen && (
                                <AskPanel
                                    session={ask}
                                    report={state.report}
                                    heading={askHeading}
                                    onClose={() => openAsk(false)}
                                    onEvidence={(evidenceId) => {
                                        const finding = state.report?.findings.find((f) => f.evidenceIds.includes(evidenceId));
                                        navigation.go({ tab: 'report' });
                                        setEvidence({ evidenceId, findingId: finding?.id ?? null });
                                    }}
                                />
                            )}
                        </div>
                    </PlaceContext>
                </ExploreContext>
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
            <Palette
                isOpen={palette}
                onOpenChange={setPalette}
                items={items}
                fromQuery={(query) => queryItems(explore, query, go, names)}
                onQuerySettled={(query) => lookUpQuery(explore, query)}
                subscribe={explore?.subscribe}
            />
        </main>
    );
}

/** Back or forward, which names where it goes when pointed at or focused. */
function Move({ label, to, keys, shortcut, onPress }: { label: string; to: Place | null; keys: string; shortcut: string; onPress: () => void }) {
    const names = useNames();
    return (
        <TooltipTrigger delay={300} closeDelay={0}>
            <Button className="react-aria-Button quiet" isDisabled={to === null} aria-keyshortcuts={shortcut} onPress={onPress}>
                {label === 'Back' ? '← ' : ''}
                {label}
                {label === 'Forward' ? ' →' : ''}
            </Button>
            <Tooltip className="tip" placement="bottom">
                {label} to {to === null ? '' : describePlace(to, names)} <kbd>{keys}</kbd>
            </Tooltip>
        </TooltipTrigger>
    );
}

function statusText(state: AnalysisState, catalog: RuleCatalog): string {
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
            return state.report === null
                ? ''
                : reportStatus(
                      state.report,
                      state.options.leftOut.map((id) => catalog.rules.find((rule) => rule.id === id)?.title ?? id),
                  );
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

/**
 * The check that runs now: the engine runs the checks one at a time, those that read the stacks before those that walk
 * the heap and each group in the order of their IDs, so it is the first of them without a result. Null when none runs.
 */
export function runningCheck(state: AnalysisState, catalog: RuleCatalog): RuleCatalog['rules'][number] | null {
    if (state.phase !== 'analyzing' || state.stopping) {
        return null;
    }

    const order = (cost: string) => (cost === 'stacks' ? 0 : 1);
    const ordered = [...catalog.rules].sort((a, b) => order(a.cost) - order(b.cost) || (a.id < b.id ? -1 : a.id > b.id ? 1 : 0));
    return ordered.find((rule) => !state.runs.has(rule.id)) ?? null;
}

/** Now, again every second while on. */
function useNow(on: boolean): number {
    const [now, setNow] = useState(() => Date.now());
    useEffect(() => {
        if (!on) {
            return;
        }

        const timer = setInterval(() => setNow(Date.now()), 1000);
        return () => clearInterval(timer);
    }, [on]);
    return now;
}

/**
 * How long the dump has been opening or checked, and for how long the check that runs now has run, so that slow reads
 * apart from stuck. Not a live region: the status above it announces the changes that matter, once each.
 */
export function Elapsed({ state, catalog }: { state: AnalysisState; catalog: RuleCatalog }) {
    const now = useNow(true);
    const check = runningCheck(state, catalog);
    return (
        <p className="small mute elapsed">
            {state.phase === 'opening' ? 'Opening' : 'Running'} for {elapsed(now - state.started)}.
            {check !== null && state.checkStarted !== null && (
                <>
                    {' '}
                    Now: {check.title}, for {elapsed(now - state.checkStarted)}.
                </>
            )}
        </p>
    );
}

export function Checks({ state, catalog }: { state: AnalysisState; catalog: RuleCatalog }) {
    const titleOf = (ruleId: string) => catalog.rules.find((rule) => rule.id === ruleId)?.title;
    const checkIds = useCheckIds();
    const expert = useExpert();
    const running = runningCheck(state, catalog);
    const allFindings = state.report?.findings ?? state.findings;
    const groups = [
        { cost: 'stacks', title: 'Thread checks', note: 'run first, so a first verdict comes early' },
        { cost: 'heap', title: 'Heap checks', note: 'walk every object' },
    ] as const;
    const checks = catalog.rules.map((rule) => {
        const run = state.report?.rules.find((r) => r.ruleId === rule.id) ?? state.runs.get(rule.id);
        const findings = allFindings.filter((f) => run?.findingIds.includes(f.id) === true);
        const word =
            run !== undefined
                ? checkLabel(run.outcome, findings, allFindings, run.reasonCode)
                : rule.id === running?.id
                  ? 'Running'
                  : state.phase === 'analyzing'
                    ? 'Waiting'
                    : 'Not run';
        const tone = run !== undefined ? checkTone(run.outcome, findings) : rule.id === running?.id ? 'pending running' : 'pending';
        return { rule, run, findings, word, tone };
    });
    const lists = groups.map(({ cost, title, note }) => (
        <div key={cost}>
            <h3>
                {title} <span className="mute small">{note}</span>
            </h3>
            <ul className="plain checks">
                {checks
                    .filter(({ rule }) => rule.cost === cost)
                    .map(({ rule, run, findings, word, tone }) => (
                        <li key={rule.id} className={tone} data-rule={rule.id}>
                            <span className="out">{word}</span>
                            <span>
                                {rule.title}
                                {checkIds && <span className="mute small mono"> {rule.id}</span>}
                                {run !== undefined &&
                                    checkSentences(run, findings, titleOf, (f) => findingText(state.report, f, expert), runText(run, expert)).map(
                                        (sentence) => (
                                            <span key={sentence} className="small mute found-text">
                                                {sentence}
                                            </span>
                                        ),
                                    )}
                            </span>
                        </li>
                    ))}
            </ul>
        </div>
    ));
    // When none ran, the report says why once; a list of checks that all say Skipped would only repeat it.
    return (
        <section aria-labelledby="checks">
            <h2 id="checks">Checks</h2>
            {state.report?.verdict.kind === 'not-analyzed' ? (
                <details className="others">
                    <summary>The {plural(catalog.rules.length, 'check')}, none of which ran</summary>
                    {lists}
                </details>
            ) : (
                <>
                    <CheckWords words={checks.map((c) => c.word)} verdict={state.report?.verdict ?? state.firstVerdict} findings={allFindings} />
                    {lists}
                </>
            )}
        </section>
    );
}

/**
 * The key to the words the list shows, each once, in the order the list first shows them. The verdict's "not proven"
 * is about the cause, not about what a check found, so where the verdict says it the key says how the two differ.
 */
function CheckWords({ words, verdict, findings }: { words: readonly string[]; verdict: Verdict | null; findings: readonly Finding[] }) {
    const shown = [...new Set(words)].filter((word) => CHECK_WORDS[word] !== undefined);
    const lead = verdict?.kind === 'inconclusive' ? findings.find((f) => f.id === verdict.findingIds[0]) : undefined;
    if (shown.length === 0) {
        return null;
    }

    return (
        <details className="others check-words">
            <summary>What these words mean</summary>
            <dl className="facts small">
                {shown.map((word) => (
                    <Fragment key={word}>
                        <dt>{word}</dt>
                        <dd>{CHECK_WORDS[word]}</dd>
                    </Fragment>
                ))}
            </dl>
            {lead !== undefined && lead.role !== 'info' && (
                <p className="small">
                    The verdict says “not proven” when no check proved what caused the trouble, even where a check is sure of what it found.
                </p>
            )}
        </details>
    );
}
