// The desktop host protocol (docs/desktop.md), as the page speaks it. The documents in results are typed from the
// published schemas; the protocol's own messages, which have no schema because the page and the host ship together,
// are typed here.
import type { AnalysisReport } from '../generated/analysis-report';
import type { DiffReport } from '../generated/diff-report';
import type { DumpInfo } from '../generated/dump-info';
import type { Explanation } from '../generated/explanation';
import type { MemoryReport } from '../generated/memory-report';
import type { RetainedReport } from '../generated/retained-report';

/** The host protocol version this page was built for; the page refuses a host of another version. */
export const PROTOCOL_VERSION = '3';

export type { AnalysisReport, DiffReport, DumpInfo, Explanation, MemoryReport, RetainedReport };
export type Statement = Explanation['statements'][number];
export type TypeChange = DiffReport['types']['items'][number];
export type OwnerChange = NonNullable<DiffReport['owners']>['items'][number];
export type DiffDump = DiffReport['dumps'][number];
export type DumpSummary = DumpInfo['dump'];
export type MemoryCategory = MemoryReport['categories'][number];
export type Owner = NonNullable<RetainedReport['owners']>['items'][number];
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

/** Parameters of the engine's `retained` method on an open dump. */
export interface RetainedParams {
    handle: string;
    /** How many owners to list; 0 for all. */
    top?: number;
    /** The smallest retained size an owner must have to be listed. */
    minBytes?: number;
}

/** Parameters of the engine's `memory` method on an open dump. */
export interface MemoryParams {
    handle: string;
    /** Whether to walk the heap for the free space between objects. */
    measureFreeSpace?: boolean;
}

/** Parameters of the host's `diff` method; left out, each has the default of `dumpminer diff`. */
export interface DiffParams {
    /** Open dumps of one process, oldest first, each once. */
    handles: string[];
    /** Whether to compare what keeps the objects alive as well as their types. */
    owners?: boolean;
    minBytes?: number;
    minCount?: number;
    /** How many changed types, and as many owners, to list; 0 for all. */
    top?: number;
}

/** The model to ask; left out, each is the host environment's choice, as for `dumpminer explain`. */
export interface ModelChoice {
    provider?: 'ollama' | 'openai';
    model?: string;
    endpoint?: string;
}

/** Parameters of the host's `explain` method. API keys never pass through the page: the host reads them itself. */
export interface ExplainParams extends ModelChoice {
    handle: string;
    /** The user's question; left out to explain the verdict and the findings. At most 2,000 characters. */
    question?: string;
    /** Findings to explain; left out or empty for all. */
    findingIds?: string[];
    includeExceptionMessages?: boolean;
    includePaths?: boolean;
    /** Whether to ask the model; false prepares what would be sent and sends nothing. */
    send?: boolean;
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
    diff: 'diff',
    explain: 'explain',
    close: 'close',
    retained: 'retained',
    memory: 'memory',
    cancelRequest: '$/cancelRequest',
    analyzeProgress: 'analyze/progress',
} as const;
