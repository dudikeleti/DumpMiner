// The desktop host protocol (docs/desktop.md), as the page speaks it. The documents in results are typed from the
// published schemas; the protocol's own messages, which have no schema because the page and the host ship together,
// are typed here.
import type { AnalysisReport } from '../generated/analysis-report';
import type { DiffReport } from '../generated/diff-report';
import type { DumpInfo } from '../generated/dump-info';
import type { Explanation } from '../generated/explanation';
import type { Investigation } from '../generated/investigation';
import type { MemoryReport } from '../generated/memory-report';
import type { RetainedReport } from '../generated/retained-report';

/** The host protocol version this page was built for; the page refuses a host of another version. */
export const PROTOCOL_VERSION = '5';

export type { AnalysisReport, DiffReport, DumpInfo, Explanation, Investigation, MemoryReport, RetainedReport };
export type InvestigationStep = Investigation['steps'][number];
export type InvestigationPlace = NonNullable<Investigation['request']['place']>;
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

/**
 * Parameters of the host's `ask` method: a question about an open dump, which a model answers with DumpMiner's tools on
 * the dump's own engine. API keys never pass through the page.
 */
export interface AskParams extends ModelChoice {
    handle: string;
    /** At most 2,000 characters. */
    question: string;
    /** What the question is about; left out for the whole dump. */
    place?: InvestigationPlace;
    /** Whether the question follows the dump's conversation, with the model and privacy settings it started with. */
    continue?: boolean;
    /** The most tool calls the model may choose, from 0 to 24; 8 when left out. */
    maxToolCalls?: number;
    includePaths?: boolean;
    includeExceptionMessages?: boolean;
    includeObjectContents?: boolean;
    /** Whether to ask the model; false prepares the first request of a new conversation and sends nothing. */
    send?: boolean;
}

/** A tool call that starts, from the `ask/progress` notification. */
export interface InvestigationCall {
    observationId: string;
    origin: InvestigationStep['origin'];
    tool: string;
    arguments: Record<string, unknown>;
    /** Why the model asked for it; null for a call DumpMiner chose. */
    reason: string | null;
}

/** Parameters of the `ask/progress` notification: exactly one of `calling`, `called` and `asking` is set. */
export interface AskProgress {
    requestId: number | string;
    handle: string;
    calling: InvestigationCall | null;
    called: InvestigationStep | null;
    /** The number, from 1, of the request to the model being sent for this question. */
    asking: number | null;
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

/** Parameters of the host's `models` method: the provider to ask, as for `explain`. */
export interface ModelsParams {
    provider?: 'ollama' | 'openai';
    /** Only a server on this machine; left out for the provider's own. */
    endpoint?: string;
}

/** A model a provider has. */
export interface ListedModel {
    name: string;
    /** Its size on disk, for a model on this machine; null when the provider does not say. */
    sizeBytes: number | null;
    /** Whether DumpMiner was tested with it, or uses it by default. */
    recommended: boolean;
}

/** Result of the host's `models` method. The API key itself never reaches the page. */
export interface ModelList {
    provider: 'ollama' | 'openai';
    endpoint: string;
    isLocal: boolean;
    /** The environment variable the host reads the API key from; null when the provider gets no key. */
    apiKeyVariable: string | null;
    apiKeyFound: boolean;
    /** Where the key was found, as messages name it, such as "the key saved in DumpMiner"; null without one. */
    apiKeySource: string | null;
    /** Recommended ones first; empty when the provider could not be asked. */
    models: ListedModel[];
    /** Why the provider could not be asked; null when it answered. */
    error: ErrorDetail | null;
}

/** A step of a model download, from the `pullModel/progress` notification. */
export interface PullProgress {
    /** What Ollama is doing, such as "pulling manifest". */
    status: string;
    /** The part being downloaded; null when the step is not a download. The whole download is the sum of its parts. */
    part: string | null;
    /** Bytes of the current part so far; null when the step is not a download. */
    completedBytes: number | null;
    totalBytes: number | null;
}

/** Parameters of the `pullModel/progress` notification. */
export interface PullModelProgress {
    requestId: number | string;
    step: PullProgress;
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
    ask: 'ask',
    models: 'models',
    pullModel: 'pullModel',
    close: 'close',
    retained: 'retained',
    memory: 'memory',
    cancelRequest: '$/cancelRequest',
    analyzeProgress: 'analyze/progress',
    pullModelProgress: 'pullModel/progress',
    askProgress: 'ask/progress',
} as const;
