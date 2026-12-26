// The desktop host protocol (docs/desktop.md), as the page speaks it. The documents in results are typed from the
// published schemas; the protocol's own messages, which have no schema because the page and the host ship together,
// are typed here.
import type { AnalysisReport } from '../generated/analysis-report';
import type { DecompileReport } from '../generated/decompile-report';
import type { DiffReport } from '../generated/diff-report';
import type { DumpInfo } from '../generated/dump-info';
import type { ExceptionListReport } from '../generated/exception-list-report';
import type { Explanation } from '../generated/explanation';
import type { FieldListReport } from '../generated/field-list-report';
import type { FinalizerQueueReport } from '../generated/finalizer-queue-report';
import type { HandleReport } from '../generated/handle-report';
import type { HeapQueryReport } from '../generated/heap-query-report';
import type { HeapVerificationReport } from '../generated/heap-verification-report';
import type { Investigation } from '../generated/investigation';
import type { LockReport } from '../generated/lock-report';
import type { MemberUsageReport } from '../generated/member-usage-report';
import type { MemoryReadReport } from '../generated/memory-read-report';
import type { MemoryReport } from '../generated/memory-report';
import type { MetadataReport } from '../generated/metadata-report';
import type { MethodReport } from '../generated/method-report';
import type { ModuleReport } from '../generated/module-report';
import type { ObjectComparison } from '../generated/object-comparison';
import type { ObjectListReport } from '../generated/object-list-report';
import type { ObjectReport } from '../generated/object-report';
import type { OutOfMemoryReport } from '../generated/out-of-memory-report';
import type { QueryCatalog } from '../generated/query-catalog';
import type { ReferrerReport } from '../generated/referrer-report';
import type { RetainedReport } from '../generated/retained-report';
import type { RootPathReport } from '../generated/root-path-report';
import type { RuntimeReport } from '../generated/runtime-report';
import type { SegmentReport } from '../generated/segment-report';
import type { ReproduceReport } from '../generated/reproduce-report';
import type { StackReport } from '../generated/stack-report';
import type { StringReport } from '../generated/string-report';
import type { SyncBlockReport } from '../generated/sync-block-report';
import type { ThreadReport } from '../generated/thread-report';
import type { TypeReport } from '../generated/type-report';
import type { WhatIfReport } from '../generated/whatif-report';
import type { WhatIsReport } from '../generated/whatis-report';
import type { ThreadPoolReport } from '../generated/threadpool-report';
import type { TimerReport } from '../generated/timer-report';
import type { AsyncReport } from '../generated/async-report';

/** The host protocol version this page was built for; the page refuses a host of another version. */
export const PROTOCOL_VERSION = '24';

export type { AnalysisReport, DiffReport, DumpInfo, Explanation, Investigation, MemoryReport, RetainedReport };
export type InvestigationStep = Investigation['steps'][number];
export type InvestigationPlace = NonNullable<Investigation['request']['place']>;
export type { LockReport, ModuleReport, ObjectListReport, ObjectReport, ReferrerReport, RootPathReport, ThreadReport, TypeReport, WhatIfReport };
export type {
    DecompileReport,
    ExceptionListReport,
    FinalizerQueueReport,
    HandleReport,
    MethodReport,
    ObjectComparison,
    RuntimeReport,
    SegmentReport,
    StackReport,
};
export type { MemberUsageReport, MemoryReadReport, MetadataReport, ReproduceReport, WhatIsReport };
export type MemberUsage = NonNullable<MemberUsageReport['members']>[number];
export type MemoryUnit = MemoryReadReport['unit'];
export type { AsyncReport, ThreadPoolReport, TimerReport };
export type QueuedWorkItem = NonNullable<ThreadPoolReport['workItems']>['items'][number];
export type QueuedTimer = NonNullable<TimerReport['timers']>['items'][number];
export type AsyncChain = NonNullable<AsyncReport['chains']>['items'][number];
export type AsyncFrame = AsyncChain['frames'][number];
export type { FieldListReport, HeapQueryReport, QueryCatalog };
export type ReadyQuery = QueryCatalog['queries'][number];
export type QueryParameter = ReadyQuery['parameters'][number];
export type QueryOperator = QueryCatalog['operators'][number];
export type ComputedValue = QueryCatalog['computedValues'][number];
export type QueryField = NonNullable<FieldListReport['fields']>[number];
export type HeapQuery = HeapQueryReport['query'];
export type HeapQueryResult = NonNullable<HeapQueryReport['result']>;
export type HeapQueryGroup = NonNullable<HeapQueryResult['groups']>['items'][number];
export type HeapQueryObject = NonNullable<HeapQueryResult['objects']>['items'][number];
export type HeapQueryValue = HeapQueryObject['values'][number];
export type { HeapVerificationReport, OutOfMemoryReport, StringReport, SyncBlockReport };
export type Liveness = TypeReport['thresholds']['liveness'];
export type Generation = NonNullable<TypeReport['thresholds']['generation']>;
export type HeapTally = NonNullable<TypeReport['allObjects']>;
export type DuplicateString = NonNullable<StringReport['values']>['items'][number];
export type SyncBlockEntry = NonNullable<SyncBlockReport['entries']>['items'][number];
export type HeapCorruption = NonNullable<HeapVerificationReport['corruptions']>['items'][number];
export type OutOfMemoryRecord = OutOfMemoryReport['records'][number];
export type ReproducedFrame = ReproduceReport['frames'][number];
export type MetadataTypeEntry = NonNullable<MetadataReport['types']>['items'][number];
export type MetadataType = NonNullable<MetadataReport['type']>;
export type AttributeUse = MetadataType['attributes'][number];
export type MethodRef = NonNullable<MethodReport['method']>;
export type ILInstruction = NonNullable<MethodReport['il']>['instructions'][number];
export type ExceptionClause = NonNullable<MethodReport['il']>['exceptionClauses'][number];
export type MethodBodyHeader = NonNullable<MethodReport['il']>['header'];
export type LocalVariable = NonNullable<MethodReport['il']>['locals'][number];
export type NativeExceptionClause = NonNullable<MethodReport['nativeExceptionClauses']>[number];
export type ILCheck = NonNullable<MethodReport['ilCheck']>;
export type ILProblem = ILCheck['problems'][number];
export type ILToNative = MethodReport['ilToNative'][number];
export type NativeInstruction = NonNullable<MethodReport['disassembly']>['instructions'][number];
export type ObjectHeader = NonNullable<ObjectReport['header']>;
export type ObjectLayout = NonNullable<ObjectReport['layout']>;
export type LayoutPart = ObjectLayout['parts'][number];
export type HeapException = NonNullable<ExceptionListReport['exceptions']>['items'][number];
export type GCHandle = NonNullable<HandleReport['handles']>['items'][number];
export type Finalizable = NonNullable<FinalizerQueueReport['objects']>['items'][number];
export type HeapSegment = SegmentReport['segments']['items'][number];
export type ThreadGroup = ThreadReport['groups'][number];
export type ThreadDetails = ThreadReport['threadList'][number];
export type ThreadRole = ThreadDetails['roles'][number];
export type ThreadFrame = ThreadGroup['frames'][number];
export type StackFrame = NonNullable<StackReport['frames']>['items'][number];
export type StackRoot = NonNullable<StackFrame['roots']>[number];
export type FrameVariable = NonNullable<StackFrame['arguments']>[number];
export type DelegateInvocation = NonNullable<ObjectReport['delegate']>['invocations']['items'][number];
export type HeldLock = LockReport['locks']['items'][number];
export type ObjectField = NonNullable<ObjectReport['fields']>[number];
export type InlineStruct = NonNullable<ObjectReport['structs']>[number];
export type ArrayElement = NonNullable<ObjectReport['elements']>['items'][number];
export type RootPath = NonNullable<RootPathReport['roots']>['items'][number];
export type StackRootSlot = NonNullable<RootPath['stackSlots']>[number];
export type LoadedModule = ModuleReport['modules'][number];
export type NativeLibrary = ModuleReport['nativeLibraries'][number];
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
    /** Why `diff` would leave the dump out of a comparison, known as it opens; null when it would compare it. */
    notCompared: CompareShortfall | null;
}

/** Why `diff` leaves a dump out, as its census says it before the heap is walked. */
export interface CompareShortfall {
    reason: NonNullable<DiffReport['dumps'][number]['reasonCode']>;
    /** A clause that fits after "because". */
    because: string;
    /** How to get a dump that can be compared, as a sentence; null when another dump would not help. */
    remedy: string | null;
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

/** Parameters of a request on an open dump that the page reads whole, such as the engine's `threads` and `locks`. */
export interface HandleParams {
    handle: string;
}

/** Parameters of the engine's `modules` method on an open dump. */
export interface ModulesParams {
    handle: string;
    /** Parts of file names to list; all modules when left out. */
    names?: string[];
    /** The modules loaded at these addresses, each module's `imageBase`; not with `names`. */
    imageBases?: string[];
    /** Whether to read what each listed module's file says about itself into the report's `images`. */
    image?: boolean;
}

/** Parameters of the engine's `types` method on an open dump. */
export interface TypesParams {
    handle: string;
    /** How many types to list, most bytes first; 0 for all. */
    top?: number;
    minBytes?: number;
    /** Text the type's full name contains, ignoring case. */
    nameContains?: string;
    /** Which objects to count: the live ones when left out. */
    liveness?: Liveness;
    /** Only the objects of this part of the heap; the whole heap when left out. */
    generation?: Generation;
    /** One row per method table, with its module, rather than one per type name. */
    byMethodTable?: boolean;
}

/** Parameters of the engine's `objects` method on an open dump. */
export interface ObjectsParams {
    handle: string;
    /** The type's full name, as the type report names it; or `methodTable` instead. */
    type?: string;
    /** The method table of the objects, as the type report lists it by method table. */
    methodTable?: string;
    /** Which objects to list: the live ones when left out. */
    liveness?: Liveness;
    /** Only the objects of this part of the heap; the whole heap when left out. */
    generation?: Generation;
    skip?: number;
    /** How many objects to list after `skip`; 0 for all. */
    top?: number;
}

/** Parameters of the engine's `strings` method on an open dump: the strings by value, the most bytes wasted first. */
export interface StringsParams {
    handle: string;
    /** Which strings to count: the live ones when left out. */
    liveness?: Liveness;
    /** Only values kept at least this many times; 2 when left out. */
    minCount?: number;
    /** The most characters of each value read, from 0 to 4,096; 100 when left out. */
    maxLength?: number;
    skip?: number;
    /** How many values to list after `skip`; 0 for all. */
    top?: number;
}

/** Parameters of the engine's `sync-blocks` method on an open dump. */
export interface SyncBlocksParams {
    handle: string;
    /** Only the entries whose monitor a thread holds. */
    heldOnly?: boolean;
    skip?: number;
    /** How many entries to list after `skip`; 0 for all. */
    top?: number;
}

/** Parameters of the engine's `verify-heap` method on an open dump. */
export interface VerifyHeapParams {
    handle: string;
    skip?: number;
    /** How many corruptions to list after `skip`; 0 for all. */
    top?: number;
}

/** Parameters of the host's `readyQuery` method on an open dump: one of the queries of the catalog that `queries` returns. */
export interface ReadyQueryParams {
    handle: string;
    /** The query's name. */
    ready: string;
    /** Its parameters as text, `items=5000`, which the host reads, so that a number keeps every digit. */
    set?: string[];
    /** A group of the query's answer, as the answer lists it, whose objects to list. */
    group?: HeapQueryGroup;
    skip?: number;
    /** How many objects or groups to list after `skip`; 0 for all. */
    top?: number;
}

/** Parameters of the engine's `fields` method on an open dump: what a query can read of the objects of a type. */
export interface FieldsParams {
    handle: string;
    /** The type's full name, as the type report names it. */
    type: string;
    /** Whether to list the fields of the types that derive from it too; true when left out. */
    derived?: boolean;
    /** A field whose object's fields to list, as `Customer`. */
    path?: string;
}

/** Parameters of the engine's `object` method on an open dump. */
export interface ObjectParams {
    handle: string;
    /** Where the object starts: 0x and hexadecimal digits. */
    address: string;
    /** The first array element to read. */
    elementOffset?: number;
    /** How many array elements to read; 0 for all. */
    maxElements?: number;
    /** How many characters of a string to read; 0 for all. */
    maxTextLength?: number;
}

/** Parameters of the engine's `object` method that also measure what the object keeps alive. */
export interface ObjectRetainedParams extends ObjectParams {
    /** Also measure the bytes and objects the object alone keeps alive, and what keeps it alive. Walks the heap once. */
    retained?: boolean;
}

/** Parameters of the engine's `method` method on an open dump. */
export interface MethodParams {
    handle: string;
    /** A method descriptor, or any address in the method's native code such as a frame's instruction pointer. */
    address: string;
}

/** Parameters of the engine's `stack` method on an open dump. */
export interface StackParams {
    handle: string;
    /** The thread's managed ID; give it or `osThread`. */
    thread?: number;
    /** Instead of `thread`, the thread's operating system ID. */
    osThread?: number;
    skip?: number;
    /** How many frames to list after `skip`; 0 for all. */
    top?: number;
}

/** Parameters of the engine's `decompile` method on an open dump. */
export interface DecompileParams {
    handle: string;
    /** 0x and a method descriptor or an address in a method's native code, or a type's full name. */
    target: string;
}

/** Parameters of the engine's `metadata` method on an open dump. */
export interface MetadataParams {
    handle: string;
    /** A module's file name such as `App.dll`, or a type: its full name or its token (`0x02…`), optionally after `Module.dll!`. */
    target: string;
    /** Only a module's types whose full name contains this text, ignoring case. */
    name?: string;
    /** Matching types of a module to leave out before the first one listed. */
    skip?: number;
    /** Most types of a module listed; 0 for all. */
    top?: number;
}

/** Parameters of the engine's `usages` method on an open dump. */
export interface UsagesParams {
    handle: string;
    /**
     * A field, a property or a method: `Namespace.Type.Member` or its token (`0x04…`, `0x06…`), optionally after
     * `Module.dll!`, or a method by its descriptor or an address in its native code.
     */
    target: string;
    /** Places of each kind to leave out before the first one listed. */
    skip?: number;
    /** Most places of each kind listed; 0 for all. */
    top?: number;
}

/** Parameters of the engine's `runtime` method on an open dump. */
export interface RuntimeParams {
    handle: string;
    /** A type's method table (`0x…`), or a loaded type's full name; left out for the domains and their loader heaps. */
    type?: string;
}

/** Parameters of the engine's `whatis` method on an open dump. */
export interface WhatIsParams {
    handle: string;
    /** An address or a metadata token (`0x…`), or a module's file name, `!` and a token. */
    value: string;
}

/** Parameters of the engine's `read-memory` method on an open dump. */
export interface ReadMemoryParams {
    handle: string;
    /** The first address to read (`0x…`). */
    address: string;
    /** Bytes to read, 1 to 65536; 128 when left out. Rounded up to whole values of `unit`. */
    length?: number;
    /** How to show the bytes; `bytes` when left out. */
    unit?: MemoryUnit;
}

/** Parameters of the engine's `handles` method on an open dump. */
export interface HandlesParams {
    handle: string;
    skip?: number;
    /** How many handles to list after `skip`; 0 for all. */
    top?: number;
}

/** Parameters of the engine's `finalizer` method on an open dump. */
export interface FinalizerParams {
    handle: string;
    skip?: number;
    /** How many objects to list after `skip`; 0 for all. */
    top?: number;
}

/** Parameters of the engine's `compare-objects` method on an open dump. */
export interface CompareObjectsParams {
    handle: string;
    left: string;
    right: string;
    /** The first index of two arrays from which their differing elements are listed. */
    elementOffset?: number;
    /** How many differing elements to list; 0 for all. Every element is compared. */
    maxElements?: number;
}

/** Parameters of the engine's `exceptions` method on an open dump. */
export interface ExceptionsParams {
    handle: string;
    skip?: number;
    /** How many exceptions to list after `skip`; 0 for all. */
    top?: number;
}

/** Parameters of the engine's `threadpool` method on an open dump. */
export interface ThreadPoolParams {
    handle: string;
    skip?: number;
    /** How many queued work items to list after `skip`; 0 for all. */
    top?: number;
}

/** Parameters of the engine's `timers` method on an open dump. */
export interface TimersParams {
    handle: string;
    skip?: number;
    /** How many timers to list after `skip`; 0 for all. */
    top?: number;
}

/** Parameters of the engine's `async` method on an open dump. */
export interface AsyncParams {
    handle: string;
    /** Also chains with no async method, as SOS's `dumpasync --tasks` lists them. */
    includeTaskOnlyChains?: boolean;
    skip?: number;
    /** How many chains to list after `skip`; 0 for all. */
    top?: number;
    /** How many frames of each chain to list; 0 for all. */
    maxFrames?: number;
}

/** Parameters of the host's `saveModules` method. */
export interface SaveModulesParams {
    handle: string;
    /** The full path of the folder the user chose; the modules go into a new folder inside it. */
    folder: string;
    /** Parts of file names to write; all modules when left out. */
    names?: string[];
    /** Only the modules loaded at these addresses, each module's `imageBase`; not with `names`. */
    imageBases?: string[];
}

/** Parameters of the host's `saveObject` method. */
export interface SaveObjectParams {
    handle: string;
    address: string;
    /** The full path of the folder the user chose; the file goes into a folder for the dump inside it. */
    folder: string;
    /** Write the object as the heap stores it, also a string or an array. */
    raw?: boolean;
}

/** Parameters of the host's `saveMemory` method. */
export interface SaveMemoryParams {
    handle: string;
    address: string;
    /** Bytes to save, 1 to 65536. */
    length: number;
    /** The full path of the folder the user chose; the file goes into the dump's folder of saved objects inside it. */
    folder: string;
    /** Write zeros for the bytes the dump does not hold, which the result counts; else such a range is refused. */
    fillUnreadable?: boolean;
}

/** Parameters of the host's `reproduce` method. */
export interface ReproduceParams {
    handle: string;
    /** The managed ID of the thread whose exception to run again; left out for the crash's thread, else the first with an exception. */
    thread?: number;
    /** Seconds each rerun may take, 1 to 300; 20 when left out. */
    timeLimitSeconds?: number;
}

/** A dump file, as the host's `dumpsBeside` and `dumpsIn` list it. */
export interface DumpFile {
    path: string;
    bytes: number;
    /** When the file was last written, as the file system records it; copying a file can change it. */
    modifiedAt: string;
}

/** The other dumps in the folder of an open dump: the host's `dumpsBeside` result. */
export interface DumpFolder {
    folder: string;
    /** The dump itself. */
    dump: DumpFile;
    /** The one written longest ago first. */
    dumps: DumpFile[];
    /** Whether the folder may hold more dumps than are listed. */
    truncated: boolean;
}

/** Parameters of the engine's `roots` method on an open dump. */
export interface RootsParams {
    handle: string;
    address: string;
    /** How many roots to list; 0 for all. */
    maxPaths?: number;
    /** How many objects of each chain to list; 0 for all. */
    maxSteps?: number;
}

/** Parameters of the engine's `referrers` method on an open dump. */
export interface ReferrersParams {
    handle: string;
    address: string;
    /** Only referrers of this type, by full name. */
    type?: string;
    /** How many referrers to pass over. */
    skip?: number;
    /** How many referrers to list after `skip`; 0 for all. */
    top?: number;
}

/** Parameters of the engine's `whatif` method on an open dump. */
export interface WhatIfParams {
    handle: string;
    /** The references to remove, as root:, field: or owner: text. */
    cuts: string[];
    /** How many freed types, and as many owners, to list; 0 for all. */
    top?: number;
    minBytes?: number;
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

/** The dumps in a folder: the host's `dumpsIn` result. */
export interface DumpList {
    folder: string;
    /** The one written last first. */
    dumps: DumpFile[];
    /** Whether the folder may hold more dumps than are listed. */
    truncated: boolean;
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
    saveModules: 'saveModules',
    saveObject: 'saveObject',
    saveMemory: 'saveMemory',
    dumpsBeside: 'dumpsBeside',
    dumpsIn: 'dumpsIn',
    reproduce: 'reproduce',
    models: 'models',
    pullModel: 'pullModel',
    close: 'close',
    retained: 'retained',
    memory: 'memory',
    modules: 'modules',
    threads: 'threads',
    locks: 'locks',
    types: 'types',
    objects: 'objects',
    handles: 'handles',
    finalizer: 'finalizer',
    segments: 'segments',
    strings: 'strings',
    syncBlocks: 'sync-blocks',
    verifyHeap: 'verify-heap',
    outOfMemory: 'out-of-memory',
    queries: 'queries',
    readyQuery: 'readyQuery',
    fields: 'fields',
    exceptions: 'exceptions',
    threadPool: 'threadpool',
    timers: 'timers',
    async: 'async',
    object: 'object',
    compareObjects: 'compare-objects',
    stack: 'stack',
    method: 'method',
    decompile: 'decompile',
    metadata: 'metadata',
    usages: 'usages',
    runtime: 'runtime',
    whatis: 'whatis',
    readMemory: 'read-memory',
    roots: 'roots',
    referrers: 'referrers',
    whatif: 'whatif',
    cancelRequest: '$/cancelRequest',
    analyzeProgress: 'analyze/progress',
    pullModelProgress: 'pullModel/progress',
    askProgress: 'ask/progress',
} as const;
