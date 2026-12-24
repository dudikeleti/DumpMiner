import { Fragment, useState, type KeyboardEvent } from 'react';
import { Button } from 'react-aria-components';
import { AskButton, EXPLAIN_FINDING, EXPLAIN_VERDICT } from '../ask/AskButton';
import type { AnalysisReport, Finding, RuleCatalog, RuleRun } from '../host/protocol';
import { useCheckIds, useExpert } from '../app/expert';
import { REPORT_WORDS, byLeadOrder, confidenceWords, findingLabel, findingTone, helpOf, kindLabel, sentenceSaysKind } from '../app/labels';
import { causalChain, type Station } from './chain';
import { BrokenIL, EvidenceDrawer, evidenceTitle, hasBody, YourCode, YourLine, type OpenEvidence } from './Evidence';
import { useNames } from './names';
import { CompareLead, ExploreLeads } from '../explore/Leads';
import { Help, plainHelp } from './Help';
import { bytes, count, duration, exactBytes, firstSentence, plural, ruleGloss, when } from './format';
import { messageSegments, type Segment } from './message';
import { reasonAdvice, reasonText, VERDICT_ADVISES } from './reasons';
import { Breakable, NameBreaks } from './Breakable';
import { AnalyseAgain, LeftOut } from './AnalyseAgain';
import { ProgramFiles } from './ProgramFiles';
import { DEFAULT_OPTIONS, type AnalysisOptions } from '../app/analysis-options';
import { copyText, shellArgument } from './clipboard';
import { showSettings } from '../app/SettingsDialog';

type Open = (open: OpenEvidence) => void;

const UNDECIDED: readonly RuleRun['outcome'][] = ['inconclusive', 'skipped', 'failed', 'cancelled'];

/** The finished report: the verdict and the path from cause to effect, what was ruled out and what could not be. */
/** The report; the evidence open in the drawer is the caller's when it passes `open`, so that it can open evidence too. */
export function Report({
    report,
    catalog,
    open: shown,
    onOpenChange,
    options = DEFAULT_OPTIONS,
    onAgain,
}: {
    report: AnalysisReport;
    catalog: RuleCatalog;
    open?: OpenEvidence | null;
    onOpenChange?: (open: OpenEvidence | null) => void;
    /** How the analysis of this report ran. */
    options?: AnalysisOptions;
    /** Opens the same dump again and analyses it with the options given, for an analysis that could not finish. */
    onAgain?: ((options: AnalysisOptions) => void) | undefined;
}) {
    const [own, setOwn] = useState<OpenEvidence | null>(null);
    const open = shown === undefined ? own : shown;
    const setOpen = (next: OpenEvidence | null) => {
        setOwn(next);
        onOpenChange?.(next);
    };
    const lead = report.findings.find((f) => f.id === report.verdict.findingIds[0]);
    const { stations, rest } = causalChain(report);
    // In the order the verdict picks its lead, so that the first is the one to look at first.
    const separate = rest.filter((f) => f.id !== lead?.id).toSorted(byLeadOrder);
    return (
        <>
            <Summary report={report} />
            <section className="verdict" aria-labelledby="verdict" data-kind={report.verdict.kind}>
                <h2 id="verdict">Verdict</h2>
                {!sentenceSaysKind(report.verdict.kind) && <p className={`kind ${report.verdict.kind}`}>{verdictKind(report, options)}</p>}
                <Headline report={report} lead={lead} onOpen={setOpen} />
                <LeadLine report={report} lead={lead} />
                {lead?.message.arguments.some((a) => a.evidenceId !== null && opens(report, a.evidenceId)) === true && (
                    <p className="small mute">Underlined words open the evidence from the dump.</p>
                )}
                <CompareLead ruleId={lead?.ruleId} />
                <LeftOut report={report} catalog={catalog} options={options} />
                {report.verdict.kind !== 'not-analyzed' && <PartialBanner report={report} />}
                {report.verdict.kind !== 'not-analyzed' && onAgain !== undefined && (
                    <AnalyseAgain report={report} catalog={catalog} options={options} onAgain={onAgain} />
                )}
                <ProgramFiles report={report} options={options} onAgain={onAgain} />
                {report.verdict.kind !== 'not-analyzed' && (
                    <AskButton place={lead === undefined ? null : { kind: 'finding', value: lead.id }} question={EXPLAIN_VERDICT}>
                        Explain this verdict
                    </AskButton>
                )}
            </section>
            {report.verdict.kind === 'not-analyzed' && <NotAnalyzed report={report} onAgain={onAgain === undefined ? undefined : () => onAgain(options)} />}
            {stations.length > 0 && <Chain report={report} catalog={catalog} stations={stations} onOpen={setOpen} />}
            {separate.length > 0 && (
                <section aria-labelledby="others">
                    <h2 id="others">Other findings</h2>
                    <ul className="plain">
                        {separate.map((finding) => (
                            <li key={finding.id}>
                                <span className={`role ${findingTone(finding, false)}`}>
                                    {findingLabel(finding, false)} · {confidenceWords(finding)}
                                </span>{' '}
                                <Message report={report} finding={finding} onOpen={setOpen} />{' '}
                                <AskButton place={{ kind: 'finding', value: finding.id }} question={EXPLAIN_FINDING}>
                                    Explain this finding
                                </AskButton>
                            </li>
                        ))}
                    </ul>
                </section>
            )}
            <ReportWords
                words={[
                    // A verdict whose sentence says its kind shows the word only when the sentence starts with it, as one with no lead does.
                    ...(sentenceSaysKind(report.verdict.kind)
                        ? report.verdict.text.startsWith(`${kindLabel(report.verdict.kind)}.`)
                            ? [kindLabel(report.verdict.kind)]
                            : []
                        : [verdictKind(report, options)]),
                    ...stations.flatMap(({ finding, via }) => [
                        findingLabel(finding, finding.id === lead?.id, via !== null),
                        `${finding.confidence} confidence`,
                    ]),
                    ...separate.flatMap((finding) => [findingLabel(finding, false), `${finding.confidence} confidence`]),
                ]}
            />
            {(report.verdict.kind === 'no-findings' || report.verdict.kind === 'inconclusive') && <ExploreLeads />}
            {report.verdict.kind !== 'not-analyzed' && (
                <div className="cols">
                    <Undecided report={report} />
                    <RuledOut report={report} catalog={catalog} />
                </div>
            )}
            {report.verdict.kind !== 'not-analyzed' && <HandOn report={report} />}
            <EvidenceDrawer report={report} open={open} onClose={() => setOpen(null)} />
        </>
    );
}

/** The key to the words the verdict and the findings' labels show, each once, in the order the page first shows them. */
function ReportWords({ words }: { words: readonly string[] }) {
    const shown = [...new Set(words)].filter((word) => REPORT_WORDS[word] !== undefined);
    if (shown.length === 0) {
        return null;
    }

    return (
        <details className="others check-words">
            <summary>What the verdict&apos;s words mean</summary>
            <dl className="facts small">
                {shown.map((word) => (
                    <Fragment key={word}>
                        <dt>{word}</dt>
                        <dd>{REPORT_WORDS[word]}</dd>
                    </Fragment>
                ))}
            </dl>
        </details>
    );
}

/**
 * The way to the same report outside the app: the command that writes it as JSON, the MCP tools an AI agent reads it
 * with, and the report itself, copied as JSON, for whoever goes on from here with a tool, a script or a colleague.
 */
function HandOn({ report }: { report: AnalysisReport }) {
    const [copied, setCopied] = useState<string | null>(null);
    const folder = report.dump.programFiles?.folder ?? null;
    const command = `dumpminer analyze ${shellArgument(report.dump.path)}${folder === null ? '' : ` --program ${shellArgument(folder)}`} --json`;
    const copy = (what: string, text: string) => {
        void copyText(text).then((done) =>
            setCopied(done ? `Copied ${what}.` : `Could not copy ${what}: this window has no clipboard. Select it and copy it by hand.`),
        );
    };
    return (
        <section className="box alt hand-on" aria-labelledby="hand-on">
            <h2 id="hand-on">Use the report elsewhere</h2>
            <p className="small">
                The command-line tool writes the same report as JSON, with the same IDs:{' '}
                <code className="command">
                    <Breakable text={command} />
                </code>
                . An AI agent reads it through DumpMiner&apos;s MCP server: <span className="mono">open_dump</span>
                {folder !== null && (
                    <>
                        {' '}
                        with <span className="mono">programFolder</span> <Breakable text={folder} />
                    </>
                )}
                , then <span className="mono">analyze_dump</span>, and <span className="mono">get_finding</span> for each finding.
            </p>
            <div className="setup-actions">
                <Button className="react-aria-Button quiet" onPress={() => copy('the command', command)}>
                    Copy the command
                </Button>
                <Button className="react-aria-Button quiet" onPress={() => copy('the report as JSON', JSON.stringify(report, null, 2))}>
                    Copy the report as JSON
                </Button>
            </div>
            <p className="small mute" role="status">
                {copied}
            </p>
        </section>
    );
}

/**
 * Where in the program's code the lead finding is: the source line of its first group of threads, or else the methods
 * and fields of the program it names.
 */
function LeadLine({ report, lead }: { report: AnalysisReport; lead: Finding | undefined }) {
    const group = lead?.evidenceIds.map((id) => report.evidence[id]).find((e) => e?.kind === 'thread-group');
    if (group?.kind === 'thread-group') {
        return <YourLine evidence={group} lead />;
    }

    return lead === undefined ? null : <YourCode report={report} finding={lead} />;
}

/**
 * The verdict's kind; a diagnosis next to checks that could not decide, or that were left out, says so, since the
 * problems those checks look for may still be there.
 */
function verdictKind(report: AnalysisReport, options: AnalysisOptions): string {
    const undecided = report.rules.some((r) => UNDECIDED.includes(r.outcome)) || options.leftOut.length > 0;
    return report.verdict.kind === 'diagnosed' && undecided ? 'Diagnosed, partly checked' : kindLabel(report.verdict.kind);
}

/**
 * What was opened: the app and when the dump was written, where the dump records them, the system, the runtime, how much
 * of the heap the dump holds, and how long the checks took.
 */
function Summary({ report }: { report: AnalysisReport }) {
    const { dump } = report;
    const runtime = dump.runtimes[0];
    const parts = [
        ...(dump.entryAssembly === null ? [] : [`app ${dump.entryAssembly}`]),
        ...(dump.capturedAt === null ? [] : [`written ${when(dump.capturedAt)}`]),
        `${dump.os} ${dump.architecture}`,
    ];
    if (runtime !== undefined) {
        parts.push(`${runtime.kind === 'framework' ? '.NET Framework' : '.NET'} ${runtime.version ?? runtime.fileVersion ?? '(version not recorded)'}`);
        if (runtime.managedHeapCoverage !== null) {
            // The allocated part of the heap's segments, as SOS's eeheap counts it: live and dead objects, free space and the
            // unused room of allocation contexts. More than the live objects the Heap tab counts and less than the memory the
            // GC holds, which the Memory tab counts, so the size says what it counts.
            const whole = runtime.managedHeapCoverage >= 1 && runtime.managedHeapWalkable === true;
            const size = runtime.managedHeapBytes === null ? '' : `${bytes(runtime.managedHeapBytes)} of allocated heap space`;
            parts.push(
                whole
                    ? `whole heap read${size === '' ? '' : `: ${size}`}`
                    : `${(runtime.managedHeapCoverage * 100).toFixed(1)}% of the heap read${size === '' ? '' : `, of ${size}`}`,
            );
        }

        if (runtime.threads !== null) {
            parts.push(plural(runtime.threads, '.NET thread'));
        }
    }

    parts.push(`checked in ${duration(report.timing.totalMs)}`);
    return <p className="summary small mute">{parts.join(' · ')}</p>;
}

/**
 * The verdict sentence, with the lead finding's words that open evidence. The text is the report's, unchanged. A
 * verdict can run to several sentences, such as what one dump cannot show or why the dump was not analysed: the
 * sentence that holds the lead's words, or else the first one, is the headline, and the rest follows below it in
 * smaller type, never inside the headline's line.
 */
function Headline({ report, lead, onOpen }: { report: AnalysisReport; lead: Finding | undefined; onOpen: Open }) {
    const text = report.verdict.text;
    const at = lead === undefined ? -1 : text.indexOf(lead.message.text);
    if (lead === undefined || at < 0) {
        const [head, rest] = firstSentence(text);
        return (
            <>
                <p className="sentence">
                    <NameBreaks text={head} />
                </p>
                {rest !== '' && (
                    <p className="detail">
                        <NameBreaks text={rest} />
                    </p>
                )}
            </>
        );
    }

    // What follows the lead's words: the end of their sentence, if they do not end it, then the sentences after it.
    const after = text.slice(at + lead.message.text.length);
    const [end, rest] = /^\s/.test(after) ? ['', after.trim()] : firstSentence(after);
    return (
        <>
            <p className="sentence">
                <NameBreaks text={text.slice(0, at)} />
                <Message report={report} finding={lead} onOpen={onOpen} />
                <NameBreaks text={end} />
            </p>
            {rest !== '' && (
                <p className="detail">
                    <NameBreaks text={rest} />
                </p>
            )}
        </>
    );
}

/**
 * A finding's sentence, in which each argument that cites evidence with more to show opens it. Its names break at their
 * dots, never inside a word.
 */
export function Message({ report, finding, onOpen }: { report: AnalysisReport; finding: Finding; onOpen: Open }) {
    const expert = useExpert();
    return messageSegments(finding).map((segment, i) => {
        const evidenceId = segment.argument?.evidenceId;
        const text = expert ? exactText(report, segment) : segment.text;
        return evidenceId == null || !opens(report, evidenceId) ? (
            <NameBreaks key={i} text={text} />
        ) : (
            <Claim key={i} text={text} onPress={() => onOpen({ evidenceId, findingId: finding.id })} />
        );
    });
}

/**
 * A finding's sentence as the view shows it: in the expert view with each size it cites to the byte, as Message shows
 * it, so that the same finding reads the same wherever the view repeats it.
 */
export const findingText = (report: AnalysisReport | null, finding: Finding, expert: boolean): string =>
    expert && report !== null
        ? messageSegments(finding)
              .map((segment) => exactText(report, segment))
              .join('')
        : finding.message.text;

/** A check's own sentence, a ruled-out reason or a note, as the view shows it: in the expert view with each size to the byte. */
export const runText = (run: RuleRun, expert: boolean): string | null => (expert ? (run.exactMessage ?? run.message) : run.message);

/**
 * A part of the sentence as the expert view shows it: with each size to the byte, as SOS prints sizes. The engine
 * writes that text beside the rounded one; a report that lacks it still shows a size exactly when the evidence the
 * part cites counts bytes and the part is that count rounded. Any other text stays as the report wrote it.
 */
function exactText(report: AnalysisReport, segment: Segment): string {
    const { argument, text } = segment;
    if (argument?.exactText != null) {
        return argument.exactText;
    }

    const evidenceId = argument?.evidenceId;
    const evidence = evidenceId == null ? undefined : report.evidence[evidenceId];
    return evidence?.kind === 'counter' && evidence.unit === 'bytes' && text.replace(/\s/g, ' ') === bytes(evidence.value).replace(/\s/g, ' ')
        ? exactBytes(evidence.value)
        : text;
}

/** Whether a claim's evidence has more to show than the claim: a count that the sentence already states has not. */
const opens = (report: AnalysisReport, evidenceId: string): boolean => {
    const evidence = report.evidence[evidenceId];
    return evidence !== undefined && hasBody(evidence);
};

/**
 * A claim that opens its evidence. A span rather than a button, so that a long claim wraps with the sentence instead
 * of moving to a line of its own.
 */
function Claim({ text, onPress }: { text: string; onPress: () => void }) {
    const onKeyDown = (event: KeyboardEvent) => {
        if (event.key === 'Enter' || event.key === ' ') {
            event.preventDefault();
            onPress();
        }
    };
    return (
        // The name is the claim's own words: the break points inside its names must not read as spaces.
        <span className="claim" role="button" aria-label={text} tabIndex={0} onClick={onPress} onKeyDown={onKeyDown}>
            <NameBreaks text={text} />
        </span>
    );
}

function PartialBanner({ report }: { report: AnalysisReport }) {
    if (report.status === 'complete') {
        return null;
    }

    const undecided = report.rules.filter((r) => UNDECIDED.includes(r.outcome));
    // A runtime that could not be read makes a report partial even when every check decided; the verdict names it.
    const unread = report.dump.runtimes.filter((runtime) => runtime.error !== null).length;
    // The verdict already counts the checks that did not finish or decide: said again, the count reads as a second fact.
    const counted = new RegExp(`\\b${count(undecided.length)} of ${count(report.rules.length)} checks\\b`).test(report.verdict.text);
    return (
        <div className="banner" role="note">
            <p>
                <b>{report.status === 'partial' ? 'Partial' : 'Failed'}</b>:{' '}
                {(undecided.length > 0 || unread === 0) &&
                    (counted ? (
                        <>we do not know whether the problems of those checks are there. </>
                    ) : (
                        <>
                            {count(undecided.length)} of the {plural(report.rules.length, 'check')} could not finish or decide. We do not know whether their
                            problems are there.{' '}
                        </>
                    ))}
                {unread > 0 && (
                    <>
                        the checks cover only one of the {count(report.dump.runtimes.length)} .NET runtimes in the process: DumpMiner could not read{' '}
                        {unread === 1 ? 'another one' : count(unread)}, as the verdict says.
                    </>
                )}
            </p>
            <p className="small">
                {report.findings.length > 0 ? 'What was found is real; what was not found is not ruled out.' : 'What was not found is not ruled out.'}
            </p>
        </div>
    );
}

/**
 * Why no check ran: what each runtime that could not be opened reported, and every step DumpMiner took to find the
 * file it reads the runtime with.
 */
function NotAnalyzed({ report, onAgain }: { report: AnalysisReport; onAgain?: (() => void) | undefined }) {
    const expert = useExpert();
    const failed = report.dump.runtimes.filter((runtime) => runtime.error !== null || runtime.dacNotes.length > 0);
    const reasons = [...new Set(report.rules.map((run) => run.reasonCode).filter((code) => code !== null))];
    const steps = failed.flatMap((runtime, i) => runtime.dacNotes.map((note, j) => <li key={`${String(i)}-${String(j)}`}>{note}</li>));
    // Another attempt can succeed when what was missing can still come: a download, a file, the network. The button
    // says what has to change first, or it reads as a fix by itself.
    const codes = new Set(failed.map((runtime) => runtime.errorCode));
    const retry = codes.has('dac-fetch-failed')
        ? 'Analysing again helps once this machine can reach the symbol server, or once the files are where the steps below say.'
        : codes.has('dac-unavailable-offline')
          ? 'Analysing again helps once Settings let DumpMiner download from a symbol server, or once the files are where the steps below say.'
          : codes.has('dac-not-found')
            ? 'Analysing again helps once Settings name a symbol server that has this runtime build, or once the files are where the steps below say.'
            : null;
    return (
        <div className="cols">
            <section className="box" aria-labelledby="what-happened">
                <h2 id="what-happened">What happened</h2>
                {failed.map((runtime, i) => runtime.error !== null && <p key={i}>{runtime.error}</p>)}
                <p className="small">
                    None of the {plural(report.rules.length, 'check')} ran{reasons.length === 1 ? `: ${reasonText(reasons[0] ?? '')}` : ''}.
                </p>
                {retry !== null && onAgain !== undefined && (
                    <>
                        <p className="small">{retry}</p>
                        <div className="setup-actions">
                            <Button className="react-aria-Button" onPress={onAgain}>
                                Analyse again
                            </Button>
                            <Button className="react-aria-Button quiet" onPress={() => showSettings(true)}>
                                Choose the symbol server
                            </Button>
                        </div>
                    </>
                )}
            </section>
            {steps.length > 0 && (
                <section className="box alt" aria-labelledby="tried">
                    <h2 id="tried">What DumpMiner tried</h2>
                    {/* Build IDs and cache paths, for whoever fetches the file by hand: folded unless asked for. */}
                    <details open={expert}>
                        <summary className="small">The {plural(steps.length, 'step')}, with the names of the files it looked for</summary>
                        <ol className="small steps">{steps}</ol>
                    </details>
                </section>
            )}
        </div>
    );
}

/** The findings from cause to effect, each with the plain meaning of its check and a way into its evidence. */
function Chain({ report, catalog, stations, onOpen }: { report: AnalysisReport; catalog: RuleCatalog; stations: readonly Station[]; onOpen: Open }) {
    const checkIds = useCheckIds();
    const expert = useExpert();
    const names = useNames();
    const lead = report.verdict.findingIds[0];
    const title = (finding: Finding) => report.rules.find((r) => r.ruleId === finding.ruleId)?.title ?? finding.ruleId;
    const titleOf = (ruleId: string) => catalog.rules.find((r) => r.id === ruleId)?.title;
    return (
        <section aria-labelledby="chain">
            <h2 id="chain">{stations.length > 1 ? 'How it happens' : 'The finding'}</h2>
            <ol className="plain chain">
                {stations.map(({ finding, via, twins }, station) => {
                    // An unproven lead or cause must not look like a proven cause.
                    const isLead = finding.id === lead;
                    // The first piece with more to show than its title, else the first.
                    const first = finding.evidenceIds.find((id) => opens(report, id)) ?? finding.evidenceIds.find((id) => id in report.evidence);
                    const evidence = first === undefined ? undefined : report.evidence[first];
                    const rule = catalog.rules.find((r) => r.id === finding.ruleId);
                    const help = rule === undefined ? undefined : helpOf(rule, finding);
                    const gloss = help === undefined ? null : ruleGloss(help.description);
                    return (
                        <li key={finding.id} className={`station ${findingTone(finding, isLead)}`}>
                            {via !== null && <p className="small mute via">{via === 'causes' ? 'which causes' : 'which contributes to'}</p>}
                            <p className="small label">{findingLabel(finding, isLead, via !== null)}</p>
                            <h3>{title(finding)}</h3>
                            {gloss !== null && <p className="small mute">{gloss}</p>}
                            {twins.length > 0 && <p className="small mute">Also reported as {twins.map(title).join(', ')}.</p>}
                            <p className="small mute">
                                {confidenceWords(finding)}
                                {checkIds && (
                                    <>
                                        {' · '}
                                        <span className="mono">{finding.ruleId}</span>
                                    </>
                                )}
                                {expert && (
                                    <>
                                        {' · finding '}
                                        <span className="mono">{finding.id}</span>
                                    </>
                                )}
                            </p>
                            {!isLead && <BrokenIL report={report} finding={finding} />}
                            {/* What one dump can't show; the verdict already says it for its lead. */}
                            {finding.doubt != null && !report.verdict.text.includes(finding.doubt) && <p className="small mute">{finding.doubt}</p>}
                            {help?.whatToDo != null && (
                                // The first station's advice is the one to act on, unless it is about a fact worth knowing; the others' stay folded.
                                <details className="help what-to-do" open={station === 0 && finding.role !== 'info'}>
                                    <summary>What to do</summary>
                                    <Help markdown={checkIds ? help.whatToDo : plainHelp(help.whatToDo, titleOf)} />
                                </details>
                            )}
                            {help?.whenItCanBeWrong != null && (
                                <details className="help">
                                    <summary>When this can be wrong</summary>
                                    <Help markdown={checkIds ? help.whenItCanBeWrong : plainHelp(help.whenItCanBeWrong, titleOf)} />
                                </details>
                            )}
                            {first !== undefined && evidence !== undefined && (
                                <Button className="react-aria-Button quiet" onPress={() => onOpen({ evidenceId: first, findingId: finding.id })}>
                                    Show the evidence: <Breakable text={evidenceTitle(evidence, names, expert)} />
                                </Button>
                            )}{' '}
                            <AskButton place={{ kind: 'finding', value: finding.id }} question={EXPLAIN_FINDING}>
                                Explain this finding
                            </AskButton>
                            {expert && <Stored report={report} finding={finding} />}
                        </li>
                    );
                })}
            </ol>
        </section>
    );
}

/**
 * The finding and its evidence as the report stores them, for whoever reads the JSON of the command-line tool or the MCP
 * server beside the app: the same IDs, names and numbers.
 */
function Stored({ report, finding }: { report: AnalysisReport; finding: Finding }) {
    const evidence = Object.fromEntries(finding.evidenceIds.flatMap((id) => (id in report.evidence ? [[id, report.evidence[id]]] : [])));
    return (
        <details className="stored">
            <summary className="small">The finding as the report stores it</summary>
            <pre className="stored-json small" tabIndex={0} aria-label={`Finding ${finding.id} and its evidence, as JSON`}>
                {JSON.stringify({ finding, evidence }, null, 2)}
            </pre>
        </details>
    );
}

/** Checks that could not decide, by reason, and problems a finding did not check: none of these is ruled out. */
function Undecided({ report }: { report: AnalysisReport }) {
    const checkIds = useCheckIds();
    const expert = useExpert();
    const open = report.rules.filter((r) => UNDECIDED.includes(r.outcome));
    const notChecked = report.findings.flatMap((finding) => finding.notChecked.map((n) => ({ finding, n })));
    if (open.length === 0 && notChecked.length === 0) {
        return null;
    }

    const byReason = new Map<string, RuleRun[]>();
    for (const run of open) {
        const key = run.reasonCode ?? run.outcome;
        byReason.set(key, [...(byReason.get(key) ?? []), run]);
    }

    return (
        <section className="box" aria-labelledby="undecided">
            <h2 id="undecided">Not ruled out</h2>
            {[...byReason].map(([reason, runs]) => (
                <div key={reason}>
                    <p className="small">
                        <b>{plural(runs.length, 'check')}</b> could not decide:{' '}
                        {reason === 'cancelled' ? 'stopped before it finished' : reason === 'failed' ? 'it failed' : reasonText(reason)}.
                        {!VERDICT_ADVISES.has(reason) && reasonAdvice(reason) !== null && ` ${reasonAdvice(reason) ?? ''}`}
                    </p>
                    <ul className="small">
                        {runs.map((run) => (
                            <li key={run.ruleId}>
                                {run.title}
                                {checkIds && <span className="mute mono"> {run.ruleId}</span>}
                            </li>
                        ))}
                    </ul>
                </div>
            ))}
            {notChecked.map(({ finding, n }) => (
                <p key={`${finding.id}-${n.problem}`} className="small">
                    The check that found “{findingText(report, finding, expert)}” did not check for <b>{n.problem}</b>: {reasonText(n.reasonCode)}.
                </p>
            ))}
        </section>
    );
}

/** What a check looks for, in a few plain words, so that a check ruled out by a name the reader does not know still says something. */
function RuleGloss({ rule }: { rule: RuleCatalog['rules'][number] | undefined }) {
    return rule === undefined ? null : <span className="small">: {ruleGloss(rule.description)}</span>;
}

function RuledOut({ report, catalog }: { report: AnalysisReport; catalog: RuleCatalog }) {
    const checkIds = useCheckIds();
    const expert = useExpert();
    const [all, setAll] = useState(false);
    const out = report.rules.filter((r) => r.outcome === 'ruled-out');
    if (out.length === 0) {
        return null;
    }

    const shown = all ? out : out.slice(0, 5);
    return (
        <section className="box alt" aria-labelledby="ruled-out">
            <h2 id="ruled-out">
                Ruled out <span className="small mute">{`${count(out.length)} of ${plural(report.rules.length, 'check')}`}</span>
            </h2>
            <ul className="plain">
                {shown.map((run) => (
                    <li key={run.ruleId}>
                        <b>{run.title}</b>
                        {checkIds && <span className="small mute mono"> {run.ruleId}</span>}
                        <RuleGloss rule={catalog.rules.find((r) => r.id === run.ruleId)} />
                        {run.message !== null && <p className="small mute">{runText(run, expert)}</p>}
                    </li>
                ))}
            </ul>
            {out.length > 5 && (
                <Button className="react-aria-Button link" onPress={() => setAll((a) => !a)}>
                    {all ? 'Show fewer' : `Show ${count(out.length - 5)} more`}
                </Button>
            )}
        </section>
    );
}
