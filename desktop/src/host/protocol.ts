// The desktop host protocol (docs/desktop.md), as the page speaks it. The documents in results are typed from the
// published schemas; the protocol's own messages, which have no schema because the page and the host ship together,
// are typed here.
import type { AnalysisReport } from '../generated/analysis-report';
import type { DumpInfo } from '../generated/dump-info';

/** The host protocol version this page was built for; the page refuses a host of another version. */
export const PROTOCOL_VERSION = '1';

export type { AnalysisReport, DumpInfo };
export type { RuleCatalog } from '../generated/rule-catalog';
export type Finding = AnalysisReport['findings'][number];
export type RuleRun = AnalysisReport['rules'][number];
export type Verdict = AnalysisReport['verdict'];
export type RuleCost = RuleRun['cost'];

/** Result of `initialize`. */
export interface HostInfo {
    hostVersion: string;
    protocolVersion: string;
    schemaVersion: string;
    methods: string[];
}

/** Result of `open`. */
export interface OpenResult {
    handle: string;
    info: DumpInfo;
}

/** Parameters of `analyze`. */
export interface AnalyzeParams {
    handle: string;
    rules?: string[];
    maxCost?: RuleCost;
    timeLimitSeconds?: number;
}

/** Parameters of the `analyze/progress` notification: a rule that completed, or a stage that completed. */
export interface AnalysisProgress {
    requestId: number | string;
    handle: string;
    run: RuleRun | null;
    findings: Finding[];
    stageCost: RuleCost | null;
    verdict: Verdict | null;
}

/** The `data` of a host error: the error detail of the command-line tool's error report. */
export interface ErrorDetail {
    code: string;
    message: string;
    hint: string | null;
}

export const Methods = {
    initialize: 'initialize',
    rules: 'rules',
    open: 'open',
    analyze: 'analyze',
    close: 'close',
    cancelRequest: '$/cancelRequest',
    analyzeProgress: 'analyze/progress',
} as const;
