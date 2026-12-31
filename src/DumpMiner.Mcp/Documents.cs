// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using DumpMiner.Analysis;
using DumpMiner.Diff;
using DumpMiner.Dumps;
using DumpMiner.Memory;
using DumpMiner.Modules;

namespace DumpMiner.Mcp;

/// <summary>Result of <c>open_dump</c>: the handle that the other tools take, and what the dump contains.</summary>
public sealed record OpenedDump
{
    /// <summary>Version of the JSON format, shared by every JSON document DumpMiner writes.</summary>
    public required string SchemaVersion { get; init; }

    /// <summary>Handle of the open dump, valid until it is closed or the server stops.</summary>
    public required string Handle { get; init; }

    /// <summary>
    /// The dump, the runtimes in it and whether they could be opened. Paths are reduced to file names unless the
    /// server runs with <c>--include-paths</c>.
    /// </summary>
    public required DumpSummary Dump { get; init; }

    /// <summary>What was left out of this result to protect personal data.</summary>
    public required Redactions Redactions { get; init; }

    /// <summary>Calls that usually come next.</summary>
    public required IReadOnlyList<NextCall> Next { get; init; }
}

/// <summary>Result of <c>close_dump</c>.</summary>
public sealed record ClosedDump
{
    /// <summary>Version of the JSON format, shared by every JSON document DumpMiner writes.</summary>
    public required string SchemaVersion { get; init; }

    /// <summary>The handle, which is no longer valid.</summary>
    public required string Handle { get; init; }
}

/// <summary>
/// Result of <c>analyze_dump</c>: the analysis report without the evidence's content. Verdict, findings, links and
/// rules are those of <c>dumpminer analyze --json</c> after the server's privacy settings are applied;
/// <c>get_finding</c> and <c>get_evidence</c> return the evidence.
/// </summary>
public sealed record AnalysisOverview
{
    /// <summary>Version of the JSON format, shared by every JSON document DumpMiner writes.</summary>
    public required string SchemaVersion { get; init; }

    /// <summary>Handle of the analysed dump.</summary>
    public required string Handle { get; init; }

    /// <summary>Whether every selected rule ran to a conclusion.</summary>
    public required AnalysisStatus Status { get; init; }

    /// <summary>One-sentence conclusion built from the findings by fixed templates, never by a model.</summary>
    public required Verdict Verdict { get; init; }

    /// <summary>
    /// Problems and facts the rules found, in the order the rules ran; with <see cref="FindingsLeftOut"/>, the most
    /// important ones, the most important first.
    /// </summary>
    public required IReadOnlyList<Finding> Findings { get; init; }

    /// <summary>
    /// Findings that <c>findings</c> leaves out because there are more than a model reads at once. The
    /// <c>findingIds</c> of the rules have the IDs of all, which <c>get_finding</c> takes.
    /// </summary>
    public int FindingsLeftOut { get; init; }

    /// <summary>Cause-and-effect links between findings.</summary>
    public required IReadOnlyList<CausalLink> Links { get; init; }

    /// <summary>One entry per selected rule, including rules that ruled their problem out.</summary>
    public required IReadOnlyList<RuleRun> Rules { get; init; }

    /// <summary>The evidence that findings and rules cite, by ID, without its content.</summary>
    public required IReadOnlyDictionary<string, EvidenceSummary> Evidence { get; init; }

    /// <summary>
    /// Evidence that <c>evidence</c> leaves out of a report that is longer than a model reads at once: that of the
    /// findings left out, and all but the first few of a kind that one finding cites. <c>get_evidence</c> takes its IDs.
    /// </summary>
    public int EvidenceLeftOut { get; init; }

    /// <summary>What was left out of this result to protect personal data.</summary>
    public required Redactions Redactions { get; init; }

    /// <summary>Calls that usually come next.</summary>
    public required IReadOnlyList<NextCall> Next { get; init; }
}

/// <summary>What an evidence item is, without its content.</summary>
public sealed record EvidenceSummary
{
    /// <summary>The evidence kind, as in the analysis report, such as <c>thread-group</c>.</summary>
    public required string Kind { get; init; }

    /// <summary>One-line description of the evidence.</summary>
    public required string Title { get; init; }
}

/// <summary>Result of <c>get_finding</c>: a finding with the rule that reported it and all the evidence it cites.</summary>
public sealed record FindingDetail
{
    /// <summary>Version of the JSON format, shared by every JSON document DumpMiner writes.</summary>
    public required string SchemaVersion { get; init; }

    /// <summary>Handle of the analysed dump.</summary>
    public required string Handle { get; init; }

    /// <summary>The finding.</summary>
    public required Finding Finding { get; init; }

    /// <summary>The outcome of the rule that reported the finding.</summary>
    public required RuleRun Rule { get; init; }

    /// <summary>The evidence the finding and its message cite, by ID.</summary>
    public required IReadOnlyDictionary<string, Evidence> Evidence { get; init; }

    /// <summary>
    /// Evidence that <c>evidence</c> leaves out because the finding cites more than a model reads at once: the first of
    /// each kind are given. The finding's <c>evidenceIds</c> have the IDs of all, which <c>get_evidence</c> takes.
    /// </summary>
    public int EvidenceLeftOut { get; init; }

    /// <summary>Cause-and-effect links from or to the finding.</summary>
    public required IReadOnlyList<CausalLink> Links { get; init; }

    /// <summary>What was left out of this result to protect personal data or to keep it short.</summary>
    public required Redactions Redactions { get; init; }

    /// <summary>Calls that usually come next.</summary>
    public required IReadOnlyList<NextCall> Next { get; init; }
}

/// <summary>Result of <c>get_evidence</c>.</summary>
public sealed record EvidenceList
{
    /// <summary>Version of the JSON format, shared by every JSON document DumpMiner writes.</summary>
    public required string SchemaVersion { get; init; }

    /// <summary>Handle of the analysed dump.</summary>
    public required string Handle { get; init; }

    /// <summary>The requested evidence, by ID.</summary>
    public required IReadOnlyDictionary<string, Evidence> Evidence { get; init; }

    /// <summary>What was left out of this result to protect personal data or to keep it short.</summary>
    public required Redactions Redactions { get; init; }

    /// <summary>Calls that usually come next.</summary>
    public required IReadOnlyList<NextCall> Next { get; init; }
}

/// <summary>
/// Result of <c>list_modules</c>: one page of the dump's modules, the PE modules by address and then the native
/// libraries that are not PE files, by address.
/// </summary>
public sealed record ModuleList
{
    /// <summary>Version of the JSON format, shared by every JSON document DumpMiner writes.</summary>
    public required string SchemaVersion { get; init; }

    /// <summary>Handle of the dump.</summary>
    public required string Handle { get; init; }

    /// <summary>Where this page is in the whole list.</summary>
    public required Page Page { get; init; }

    /// <summary>The modules on this page.</summary>
    public required IReadOnlyList<DumpModule> Modules { get; init; }

    /// <summary>Names of modules the runtime lists without a PE image in memory, such as those emitted at run time.</summary>
    public required IReadOnlyList<string> ModulesWithoutImage { get; init; }

    /// <summary>What the files of the modules on this page say about themselves; empty unless asked for with <c>image</c>.</summary>
    public IReadOnlyList<ModuleImageInfo> Images { get; init; } = [];

    /// <summary>
    /// The native libraries on this page that are not PE files: Linux's ELF files and macOS's Mach-O images. They
    /// follow the PE modules, so the page counts both; <c>image</c> and <c>extract_modules</c> do not read them.
    /// </summary>
    public IReadOnlyList<NativeLibrary> NativeLibraries { get; init; } = [];

    /// <summary>What was left out of this result to protect personal data.</summary>
    public required Redactions Redactions { get; init; }

    /// <summary>Calls that usually come next.</summary>
    public required IReadOnlyList<NextCall> Next { get; init; }
}

/// <summary>Result of <c>extract_modules</c>: the modules of the dump written as files into a new folder.</summary>
public sealed record ExtractedModules
{
    /// <summary>Version of the JSON format, shared by every JSON document DumpMiner writes.</summary>
    public required string SchemaVersion { get; init; }

    /// <summary>Handle of the dump.</summary>
    public required string Handle { get; init; }

    /// <summary>
    /// The new folder the files were written into, inside the folder the user gave the server with
    /// <c>--write-files-to</c>. Only its name unless the server runs with <c>--include-paths</c>.
    /// </summary>
    public required string Folder { get; init; }

    /// <summary>
    /// One result per module, by address: the file written, which is only a file name unless the server runs with
    /// <c>--include-paths</c>, where its bytes came from, and how many of its pages the dump lacked.
    /// </summary>
    public required IReadOnlyList<ModuleExtraction> Extractions { get; init; }

    /// <summary>
    /// Names of modules that match but that the runtime lists without a PE image in memory, such as those emitted at
    /// run time. They cannot be extracted.
    /// </summary>
    public required IReadOnlyList<string> ModulesWithoutImage { get; init; }

    /// <summary>What was left out of this result to protect personal data.</summary>
    public required Redactions Redactions { get; init; }

    /// <summary>Calls that usually come next.</summary>
    public required IReadOnlyList<NextCall> Next { get; init; }
}

/// <summary>Result of <c>save_object</c>: the object and the file it was saved to.</summary>
public sealed record SavedObjectView
{
    /// <summary>Version of the JSON format, shared by every JSON document DumpMiner writes.</summary>
    public required string SchemaVersion { get; init; }

    /// <summary>Handle of the dump.</summary>
    public required string Handle { get; init; }

    /// <summary>Whether the object could be read; <c>failed</c> with a reason code when the dump does not hold the heap.</summary>
    public required AnalysisStatus Status { get; init; }

    /// <summary>Why the status is not <c>completed</c>; null when it is.</summary>
    public required OutcomeReason? ReasonCode { get; init; }

    /// <summary>The object: its address, type, size and generation; null when the status is <c>failed</c>.</summary>
    public required HeapObject? Target { get; init; }

    /// <summary>
    /// The file written, inside a folder for this dump in the folder the user gave the server with
    /// <c>--write-files-to</c>; its path is only the file name unless the server runs with <c>--include-paths</c>.
    /// Null when the status is <c>failed</c>.
    /// </summary>
    public required SavedObject? Saved { get; init; }

    /// <summary>What was left out of this result to protect personal data.</summary>
    public required Redactions Redactions { get; init; }

    /// <summary>Calls that usually come next.</summary>
    public required IReadOnlyList<NextCall> Next { get; init; }
}

/// <summary>Result of <c>list_threads</c>: one page of the dump's live managed threads, grouped by identical stack.</summary>
public sealed record ThreadList
{
    /// <summary>Version of the JSON format, shared by every JSON document DumpMiner writes.</summary>
    public required string SchemaVersion { get; init; }

    /// <summary>Handle of the dump.</summary>
    public required string Handle { get; init; }

    /// <summary>Complete, partial when another runtime in the dump could not be opened, or failed when none could.</summary>
    public required AnalysisStatus Status { get; init; }

    /// <summary>Why the threads were not read: <c>no-runtime</c>; null when they were.</summary>
    public required OutcomeReason? ReasonCode { get; init; }

    /// <summary>Number of live managed threads in all groups.</summary>
    public required int Threads { get; init; }

    /// <summary>What this result lists: <c>groups</c> or <c>table</c>, as asked.</summary>
    public required string View { get; init; }

    /// <summary>Where this page is in the whole list of groups, or of the table's rows.</summary>
    public required Page Page { get; init; }

    /// <summary>
    /// The groups on this page, most threads first; empty in the table view. A group's stack signature is also in the
    /// evidence of <c>analyze_dump</c>.
    /// </summary>
    public required IReadOnlyList<ThreadGroupEvidence> Groups { get; init; }

    /// <summary>
    /// The rows of the thread table on this page, as SOS's <c>clrthreads</c> lists threads: those the runtime knows,
    /// running or ended, then the OS threads it does not; null in the groups view. A thread's name is withheld unless
    /// the user started the server with --include-object-contents.
    /// </summary>
    [JsonPropertyName("threadList")]
    public required IReadOnlyList<ThreadDetails>? Rows { get; init; }

    /// <summary>What was left out of this result to protect personal data or to keep it short.</summary>
    public required Redactions Redactions { get; init; }

    /// <summary>Calls that usually come next.</summary>
    public required IReadOnlyList<NextCall> Next { get; init; }
}

/// <summary>Result of <c>list_locks</c>: one page of the locks that the dump's threads wait for, with who holds each.</summary>
public sealed record LockList
{
    /// <summary>Version of the JSON format, shared by every JSON document DumpMiner writes.</summary>
    public required string SchemaVersion { get; init; }

    /// <summary>Handle of the dump.</summary>
    public required string Handle { get; init; }

    /// <summary>
    /// Complete; partial when another runtime in the dump could not be opened, or a damaged dump lost what some threads run or
    /// wait for; or failed when the locks could not be read.
    /// </summary>
    public required AnalysisStatus Status { get; init; }

    /// <summary>
    /// Why the locks were not read: <c>no-runtime</c> or <c>heap-not-in-dump</c>; or <c>dump-damaged</c> when a waiting thread can
    /// be missing; null when they were read.
    /// </summary>
    public required OutcomeReason? ReasonCode { get; init; }

    /// <summary>Number of live managed threads blocked acquiring a lock, on every page; 0 when the locks were not read.</summary>
    public required int Waiting { get; init; }

    /// <summary>Where this page is in the whole list of locks.</summary>
    public required Page Page { get; init; }

    /// <summary>The locks on this page, by the lowest waiting managed thread ID, each with its owner and the threads that wait for it.</summary>
    public required IReadOnlyList<LockEntry> Locks { get; init; }

    /// <summary>Threads blocked acquiring a lock that could not be identified from their stack.</summary>
    public required IReadOnlyList<ThreadRef> UnknownWaiters { get; init; }

    /// <summary>What was left out of this result to protect personal data or to keep it short.</summary>
    public required Redactions Redactions { get; init; }

    /// <summary>Calls that usually come next.</summary>
    public required IReadOnlyList<NextCall> Next { get; init; }
}

/// <summary>Result of <c>list_types</c>: one page of the types of the dump's live objects, most bytes first.</summary>
public sealed record TypeList
{
    /// <summary>Version of the JSON format, shared by every JSON document DumpMiner writes.</summary>
    public required string SchemaVersion { get; init; }

    /// <summary>Handle of the dump.</summary>
    public required string Handle { get; init; }

    /// <summary>Complete, partial when another runtime in the dump could not be opened or a damaged dump lost part of the heap, or failed when the heap was not measured.</summary>
    public required AnalysisStatus Status { get; init; }

    /// <summary>Why the heap was not measured, such as <c>heap-not-in-dump</c>, or <c>dump-damaged</c> when a damaged dump lost part of it; null when all of it was.</summary>
    public required OutcomeReason? ReasonCode { get; init; }

    /// <summary>The whole live heap; null when it was not measured.</summary>
    public required LiveHeapTotals? Heap { get; init; }

    /// <summary>Where this page is in the list of the types that pass the filters.</summary>
    public required Page Page { get; init; }

    /// <summary>The types on this page.</summary>
    public required IReadOnlyList<LiveType> Types { get; init; }

    /// <summary>
    /// Every object of the heap, or of the part listed, by liveness, and the free space between them, as SOS's
    /// <c>dumpheap -stat</c> totals them; null when live objects of the whole heap were listed by type name.
    /// </summary>
    public HeapTally? AllObjects { get; init; }

    /// <summary>What was left out of this result to protect personal data or to keep it short.</summary>
    public required Redactions Redactions { get; init; }

    /// <summary>Calls that usually come next.</summary>
    public required IReadOnlyList<NextCall> Next { get; init; }
}

/// <summary>Result of <c>list_objects</c>: one page of the live objects of one type, or of every type from a size on, largest first.</summary>
public sealed record ObjectListView
{
    /// <summary>Version of the JSON format, shared by every JSON document DumpMiner writes.</summary>
    public required string SchemaVersion { get; init; }

    /// <summary>Handle of the dump.</summary>
    public required string Handle { get; init; }

    /// <summary>Complete, partial when another runtime in the dump could not be opened or a damaged dump lost part of the heap, or failed when the heap was not measured.</summary>
    public required AnalysisStatus Status { get; init; }

    /// <summary>Why the heap was not measured, such as <c>heap-not-in-dump</c>, or <c>dump-damaged</c> when a damaged dump lost part of it; null when all of it was.</summary>
    public required OutcomeReason? ReasonCode { get; init; }

    /// <summary>The type listed; null when objects of every type were listed.</summary>
    public required string? Type { get; init; }

    /// <summary>The size from which objects were listed, in bytes; 0 when every size was.</summary>
    public required long MinBytes { get; init; }

    /// <summary>The method table whose objects were listed; null when a type name or every type was.</summary>
    public string? MethodTable { get; init; }

    /// <summary>The size up to which objects were listed, in bytes; null when there was no limit.</summary>
    public long? MaxBytes { get; init; }

    /// <summary>Which objects were listed: the live ones, the dead ones or all.</summary>
    public Liveness Liveness { get; init; }

    /// <summary>The part of the heap whose objects were listed; null when the whole heap was.</summary>
    public ObjectGeneration? Generation { get; init; }

    /// <summary>The whole live heap; null when it was not measured.</summary>
    public required LiveHeapTotals? Heap { get; init; }

    /// <summary>
    /// Bytes of all the objects listed, as <c>list_types</c> gives them for a type listed whole; null when the heap was
    /// not measured.
    /// </summary>
    public required long? Bytes { get; init; }

    /// <summary>Where this page is in the list of the objects; its total is their count.</summary>
    public required Page Page { get; init; }

    /// <summary>The objects on this page, each by the address that <c>get_object</c> and <c>find_roots</c> take.</summary>
    public required IReadOnlyList<HeapObject> Objects { get; init; }

    /// <summary>What was left out of this result to protect personal data or to keep it short.</summary>
    public required Redactions Redactions { get; init; }

    /// <summary>Calls that usually come next.</summary>
    public required IReadOnlyList<NextCall> Next { get; init; }
}

/// <summary>Result of <c>list_strings</c>: the strings of the dump by value, and one page of the values kept most often.</summary>
public sealed record StringListView
{
    /// <summary>Version of the JSON format, shared by every JSON document DumpMiner writes.</summary>
    public required string SchemaVersion { get; init; }

    /// <summary>Handle of the dump.</summary>
    public required string Handle { get; init; }

    /// <summary>Complete, partial when another runtime in the dump could not be opened or a damaged dump lost part of the heap, or failed when the heap was not measured.</summary>
    public required AnalysisStatus Status { get; init; }

    /// <summary>Why the heap was not measured, such as <c>heap-not-in-dump</c>, or <c>dump-damaged</c> when a damaged dump lost part of it; null when all of it was.</summary>
    public required OutcomeReason? ReasonCode { get; init; }

    /// <summary>Which strings were counted and which values listed.</summary>
    public required StringThresholds Thresholds { get; init; }

    /// <summary>The whole live heap; null when it was not measured.</summary>
    public required LiveHeapTotals? Heap { get; init; }

    /// <summary>Every string counted, of every value; null when the heap was not measured.</summary>
    public required StringTotals? Strings { get; init; }

    /// <summary>Where this page is in the list of values kept at least <c>minCount</c> times, most wasted bytes first.</summary>
    public required Page Page { get; init; }

    /// <summary>
    /// The values on this page. The text is withheld (null) unless the user started the server with
    /// --include-object-contents; the length and hash stay.
    /// </summary>
    public required IReadOnlyList<StringValue> Values { get; init; }

    /// <summary>What was left out of this result to protect personal data or to keep it short.</summary>
    public required Redactions Redactions { get; init; }

    /// <summary>Calls that usually come next.</summary>
    public required IReadOnlyList<NextCall> Next { get; init; }
}

/// <summary>Result of <c>list_fields</c>: one page of what <c>query_heap</c> can read of the objects of a type.</summary>
public sealed record FieldListView
{
    /// <summary>Version of the JSON format, shared by every JSON document DumpMiner writes.</summary>
    public required string SchemaVersion { get; init; }

    /// <summary>Handle of the dump.</summary>
    public required string Handle { get; init; }

    /// <summary>Complete, partial when another runtime in the dump could not be opened, or failed when the heap was not measured.</summary>
    public required AnalysisStatus Status { get; init; }

    /// <summary>Why the heap was not measured, such as <c>heap-not-in-dump</c>; null when it was.</summary>
    public required OutcomeReason? ReasonCode { get; init; }

    /// <summary>The full name of the type asked about.</summary>
    public required string Type { get; init; }

    /// <summary>Whether the fields of the types that derive from it are listed too.</summary>
    public required bool Derived { get; init; }

    /// <summary>The field whose object's fields are listed; null for the fields of the type itself.</summary>
    public required string? Path { get; init; }

    /// <summary>The types whose fields are listed, by name: empty when no live object is of the type; null when the heap was not measured.</summary>
    public required IReadOnlyList<string>? Types { get; init; }

    /// <summary>When the dump has no such type: types whose names resemble the one asked for, closest first. Null when there are none.</summary>
    public required IReadOnlyList<string>? SimilarTypes { get; init; }

    /// <summary>Where this page is in the list of the fields that pass the filter.</summary>
    public required Page Page { get; init; }

    /// <summary>The fields on this page, each by the name <c>query_heap</c> takes.</summary>
    public required IReadOnlyList<QueryField> Fields { get; init; }

    /// <summary>The computed values that apply to an object of these types, such as <c>count()</c>; <c>list_queries</c> says what each is. Null when the heap was not measured.</summary>
    public required IReadOnlyList<string>? ComputedValues { get; init; }

    /// <summary>What was left out of this result to protect personal data or to keep it short.</summary>
    public required Redactions Redactions { get; init; }

    /// <summary>Calls that usually come next.</summary>
    public required IReadOnlyList<NextCall> Next { get; init; }
}

/// <summary>
/// Result of <c>query_heap</c>: one page of the objects whose fields have the values asked for, or of how many objects
/// share each value. It states what is on the heap and judges nothing.
/// </summary>
public sealed record HeapQueryView
{
    /// <summary>Version of the JSON format, shared by every JSON document DumpMiner writes.</summary>
    public required string SchemaVersion { get; init; }

    /// <summary>Handle of the dump.</summary>
    public required string Handle { get; init; }

    /// <summary>Complete, partial when another runtime in the dump could not be opened or a damaged dump lost part of the heap, or failed when the heap was not measured.</summary>
    public required AnalysisStatus Status { get; init; }

    /// <summary>Why the heap was not measured, such as <c>heap-not-in-dump</c>, or <c>dump-damaged</c> when a damaged dump lost part of it; null when all of it was.</summary>
    public required OutcomeReason? ReasonCode { get; init; }

    /// <summary>The query that was asked, in the format that <c>dumpminer query --file</c> reads.</summary>
    public required HeapQuery Query { get; init; }

    /// <summary>The whole live heap; null when it was not measured.</summary>
    public required LiveHeapTotals? Heap { get; init; }

    /// <summary>Number of objects looked at: those of the query's type, liveness and part of the heap. Null when the heap was not measured.</summary>
    public required long? Examined { get; init; }

    /// <summary>Number of live objects of types that derive from the query's type, which were not looked at because the query asks for the type alone; null when it does not.</summary>
    public required long? DerivedNotExamined { get; init; }

    /// <summary>When no object looked at is of the query's type: types whose names resemble it, closest first. Null when there are none.</summary>
    public required IReadOnlyList<string>? SimilarTypes { get; init; }

    /// <summary>Number of the objects looked at that may match or not, as the dump lacks the memory of a value a condition compares. Null when the heap was not measured.</summary>
    public required long? NotRead { get; init; }

    /// <summary>The objects that match, on every page; null when the heap was not measured.</summary>
    public required HeapQueryTotal? Matched { get; init; }

    /// <summary>The types of the objects that match, most objects first; null when the heap was not measured.</summary>
    public required HeapQueryTypes? Types { get; init; }

    /// <summary>Number of different values, or combinations of them, however many objects have each; null when the query does not group.</summary>
    public required int? Distinct { get; init; }

    /// <summary>Where this page is in the list of the objects that match, or of the groups of at least <c>minCount</c> objects.</summary>
    public required Page Page { get; init; }

    /// <summary>
    /// The objects on this page, each by the address that <c>get_object</c> and <c>find_roots</c> take; null when the query
    /// groups them. A text gives only its length unless the user started the server with --include-object-contents.
    /// </summary>
    public required IReadOnlyList<HeapQueryObject>? Objects { get; init; }

    /// <summary>The groups on this page; null when the query does not group.</summary>
    public required IReadOnlyList<HeapQueryGroup>? Groups { get; init; }

    /// <summary>What holds the objects that match, those of every page; null when the query does not ask.</summary>
    public required HeapQueryHolders? Holders { get; init; }

    /// <summary>What was left out of this result to protect personal data or to keep it short.</summary>
    public required Redactions Redactions { get; init; }

    /// <summary>Calls that usually come next.</summary>
    public required IReadOnlyList<NextCall> Next { get; init; }
}

/// <summary>Result of <c>list_sync_blocks</c>: the runtime's sync block table, one page of entries.</summary>
public sealed record SyncBlockListView
{
    /// <summary>Version of the JSON format, shared by every JSON document DumpMiner writes.</summary>
    public required string SchemaVersion { get; init; }

    /// <summary>Handle of the dump.</summary>
    public required string Handle { get; init; }

    /// <summary>Complete, partial when another runtime in the dump could not be opened, or failed when the table was not read.</summary>
    public required AnalysisStatus Status { get; init; }

    /// <summary>Why the table was not read: <c>no-runtime</c> or <c>heap-not-in-dump</c>; null when it was.</summary>
    public required OutcomeReason? ReasonCode { get; init; }

    /// <summary>What the table was read through; null when it was not read.</summary>
    public required SyncBlockSource? Source { get; init; }

    /// <summary>Number of entries in the table, free ones included, as SOS's <c>syncblk</c> counts them in <c>Total</c>.</summary>
    public required int Total { get; init; }

    /// <summary>Entries whose object was collected and that wait to be reused.</summary>
    public required int Free { get; init; }

    /// <summary>Entries whose monitor a thread holds.</summary>
    public required int Held { get; init; }

    /// <summary>Whether only entries whose monitor a thread holds are listed.</summary>
    public required bool HeldOnly { get; init; }

    /// <summary>Where this page is in the list of entries; its total is their count.</summary>
    public required Page Page { get; init; }

    /// <summary>The entries on this page, by index.</summary>
    public required IReadOnlyList<SyncBlockEntry> Entries { get; init; }

    /// <summary>What was left out of this result to protect personal data or to keep it short.</summary>
    public required Redactions Redactions { get; init; }

    /// <summary>Calls that usually come next.</summary>
    public required IReadOnlyList<NextCall> Next { get; init; }
}

/// <summary>Result of <c>verify_heap</c>: the heap checked for corruption, and one page of the corruptions found.</summary>
public sealed record HeapVerificationView
{
    /// <summary>Version of the JSON format, shared by every JSON document DumpMiner writes.</summary>
    public required string SchemaVersion { get; init; }

    /// <summary>Handle of the dump.</summary>
    public required string Handle { get; init; }

    /// <summary>Complete, partial when another runtime in the dump could not be opened, or failed when the heap was not checked.</summary>
    public required AnalysisStatus Status { get; init; }

    /// <summary>Why the heap was not checked: <c>no-runtime</c> or <c>heap-not-in-dump</c>; null when it was.</summary>
    public required OutcomeReason? ReasonCode { get; init; }

    /// <summary>Number of objects checked, free space between objects included, as SOS counts them in <c>objects verified</c>.</summary>
    public required long Objects { get; init; }

    /// <summary>Number of segments or regions walked.</summary>
    public required int Segments { get; init; }

    /// <summary>Number of entries of the sync block table checked against the headers of their objects.</summary>
    public required int SyncBlocks { get; init; }

    /// <summary>What the sync block table was read through; null when the heap was not checked.</summary>
    public required SyncBlockSource? SyncBlockSource { get; init; }

    /// <summary>Where this page is in the list of corruptions; a total of 0 means no corruption was found.</summary>
    public required Page Page { get; init; }

    /// <summary>The corruptions on this page, in heap order and then by sync block index.</summary>
    public required IReadOnlyList<HeapCorruption> Corruptions { get; init; }

    /// <summary>What was left out of this result to protect personal data or to keep it short.</summary>
    public required Redactions Redactions { get; init; }

    /// <summary>Calls that usually come next.</summary>
    public required IReadOnlyList<NextCall> Next { get; init; }
}

/// <summary>Result of <c>get_out_of_memory</c>: the last allocation each GC heap could not satisfy, and why.</summary>
public sealed record OutOfMemoryView
{
    /// <summary>Version of the JSON format, shared by every JSON document DumpMiner writes.</summary>
    public required string SchemaVersion { get; init; }

    /// <summary>Handle of the dump.</summary>
    public required string Handle { get; init; }

    /// <summary>Complete, partial when another runtime in the dump could not be opened, or failed when no runtime could be.</summary>
    public required AnalysisStatus Status { get; init; }

    /// <summary>Why the heaps were not read, <c>no-runtime</c>; null when they were.</summary>
    public required OutcomeReason? ReasonCode { get; init; }

    /// <summary>Number of GC heaps read: 1 for the workstation garbage collector; 0 when not read.</summary>
    public required int Heaps { get; init; }

    /// <summary>The failures recorded, by heap; empty when no heap recorded one or the heaps were not read.</summary>
    public required IReadOnlyList<OutOfMemoryRecord> Records { get; init; }

    /// <summary>What was left out of this result to protect personal data or to keep it short.</summary>
    public required Redactions Redactions { get; init; }

    /// <summary>Calls that usually come next.</summary>
    public required IReadOnlyList<NextCall> Next { get; init; }
}

/// <summary>Result of <c>list_handles</c>: the dump's GC handles counted by kind, and one page of them.</summary>
public sealed record HandleListView
{
    /// <summary>Version of the JSON format, shared by every JSON document DumpMiner writes.</summary>
    public required string SchemaVersion { get; init; }

    /// <summary>Handle of the dump.</summary>
    public required string Handle { get; init; }

    /// <summary>Complete, partial when another runtime in the dump could not be opened, or failed when the handles were not read.</summary>
    public required AnalysisStatus Status { get; init; }

    /// <summary>Why the handles were not read, such as <c>heap-not-in-dump</c>; null when they were.</summary>
    public required OutcomeReason? ReasonCode { get; init; }

    /// <summary>Every handle of the dump counted by kind, filters left out, most first.</summary>
    public required IReadOnlyList<HandleKindCount> Kinds { get; init; }

    /// <summary>Where this page is in the list of the handles that pass the filters; its total is their count.</summary>
    public required Page Page { get; init; }

    /// <summary>The handles on this page, in the order of the runtime's handle table.</summary>
    public required IReadOnlyList<GCHandleEntry> Handles { get; init; }

    /// <summary>What was left out of this result to protect personal data or to keep it short.</summary>
    public required Redactions Redactions { get; init; }

    /// <summary>Calls that usually come next.</summary>
    public required IReadOnlyList<NextCall> Next { get; init; }
}

/// <summary>
/// Result of <c>get_finalizer_queue</c>: the objects whose finalizers are still to run, counted, and one page of their
/// types or of the objects themselves.
/// </summary>
public sealed record FinalizerQueueView
{
    /// <summary>Version of the JSON format, shared by every JSON document DumpMiner writes.</summary>
    public required string SchemaVersion { get; init; }

    /// <summary>Handle of the dump.</summary>
    public required string Handle { get; init; }

    /// <summary>Complete, partial when another runtime in the dump could not be opened, or failed when the queues were not read.</summary>
    public required AnalysisStatus Status { get; init; }

    /// <summary>Why the queues were not read, such as <c>heap-not-in-dump</c>; null when they were.</summary>
    public required OutcomeReason? ReasonCode { get; init; }

    /// <summary>The thread that runs finalizers; null when the runtime names none.</summary>
    public required ThreadRef? FinalizerThread { get; init; }

    /// <summary>Number of objects queued for the finalizer thread: garbage that stays in memory until its finalizer runs.</summary>
    public required long Ready { get; init; }

    /// <summary>Number of objects registered for finalization and not queued: in use, or garbage not found yet.</summary>
    public required long Registered { get; init; }

    /// <summary>Where this page is in the list that was asked for.</summary>
    public required Page Page { get; init; }

    /// <summary>The types on this page, most objects first; null when objects were asked for.</summary>
    public required IReadOnlyList<FinalizableType>? Types { get; init; }

    /// <summary>
    /// The objects on this page, those queued first, in the order the runtime's queue stores them (the finalizer thread
    /// takes the last one first, and those with a critical finalizer after all others); null when types were asked for.
    /// </summary>
    public required IReadOnlyList<FinalizableObject>? Objects { get; init; }

    /// <summary>What was left out of this result to protect personal data or to keep it short.</summary>
    public required Redactions Redactions { get; init; }

    /// <summary>Calls that usually come next.</summary>
    public required IReadOnlyList<NextCall> Next { get; init; }
}

/// <summary>Result of <c>list_segments</c>: the managed heap's garbage collector, its segments by kind, and one page of them.</summary>
public sealed record SegmentListView
{
    /// <summary>Version of the JSON format, shared by every JSON document DumpMiner writes.</summary>
    public required string SchemaVersion { get; init; }

    /// <summary>Handle of the dump.</summary>
    public required string Handle { get; init; }

    /// <summary>Complete, partial when another runtime in the dump could not be opened, or failed when no runtime could be.</summary>
    public required AnalysisStatus Status { get; init; }

    /// <summary>Why the segments were not read, <c>no-runtime</c>; null when they were.</summary>
    public required OutcomeReason? ReasonCode { get; init; }

    /// <summary>Whether the process ran the server garbage collector, with a heap per processor; null when not read.</summary>
    public required bool? Server { get; init; }

    /// <summary>Whether the heap is made of regions (.NET 7 and later) rather than of a few large segments; null when not read.</summary>
    public required bool? Regions { get; init; }

    /// <summary>Number of heaps: 1 for the workstation garbage collector; 0 when not read.</summary>
    public required int Heaps { get; init; }

    /// <summary>Every segment added up by kind.</summary>
    public required IReadOnlyList<SegmentKindTotal> Kinds { get; init; }

    /// <summary>Where this page is in the list of segments; its total is their count.</summary>
    public required Page Page { get; init; }

    /// <summary>The segments on this page, by heap, then in the runtime's order.</summary>
    public required IReadOnlyList<HeapSegment> Segments { get; init; }

    /// <summary>What was left out of this result to protect personal data or to keep it short.</summary>
    public required Redactions Redactions { get; init; }

    /// <summary>Calls that usually come next.</summary>
    public required IReadOnlyList<NextCall> Next { get; init; }
}

/// <summary>
/// Result of <c>get_runtime</c>: the runtime's application domains with their loader heaps and the JIT compiler's code
/// heaps, or what the runtime keeps of one type, with one page of its method table's slots.
/// </summary>
public sealed record RuntimeView
{
    /// <summary>Version of the JSON format, shared by every JSON document DumpMiner writes.</summary>
    public required string SchemaVersion { get; init; }

    /// <summary>Handle of the dump.</summary>
    public required string Handle { get; init; }

    /// <summary>Complete, partial when another runtime in the dump could not be opened, or failed when no runtime could be.</summary>
    public required AnalysisStatus Status { get; init; }

    /// <summary>Why nothing was read, <c>no-runtime</c>; null when it was.</summary>
    public required OutcomeReason? ReasonCode { get; init; }

    /// <summary>The application domains with their loader heaps; null when a type was asked for.</summary>
    public required IReadOnlyList<RuntimeDomain>? Domains { get; init; }

    /// <summary>The JIT compiler's code managers with their heaps of code; null when a type was asked for.</summary>
    public required IReadOnlyList<CodeManager>? CodeManagers { get; init; }

    /// <summary>The type asked for, with this page of its slots; null when the domains were asked for.</summary>
    public required RuntimeType? Type { get; init; }

    /// <summary>Where this page is in the type's slots; null when the domains were asked for or the slots were not read.</summary>
    public required Page? Page { get; init; }

    /// <summary>What the result lacks and why.</summary>
    public required IReadOnlyList<string> Notes { get; init; }

    /// <summary>What was left out of this result to protect personal data or to keep it short.</summary>
    public required Redactions Redactions { get; init; }

    /// <summary>Calls that usually come next.</summary>
    public required IReadOnlyList<NextCall> Next { get; init; }
}

/// <summary>Result of <c>what_is</c>: what an address or a metadata token is in the dump.</summary>
public sealed record WhatIsView
{
    /// <summary>Version of the JSON format, shared by every JSON document DumpMiner writes.</summary>
    public required string SchemaVersion { get; init; }

    /// <summary>Handle of the dump.</summary>
    public required string Handle { get; init; }

    /// <summary>Complete, partial when another runtime in the dump could not be opened, or failed when no runtime could be.</summary>
    public required AnalysisStatus Status { get; init; }

    /// <summary>Why nothing was looked up, <c>no-runtime</c>; null when it was.</summary>
    public required OutcomeReason? ReasonCode { get; init; }

    /// <summary>The value asked about, as given.</summary>
    public required string Value { get; init; }

    /// <summary>What the value is in the dump, the most specific first; empty when nothing of the dump is at it.</summary>
    public required IReadOnlyList<WhatIsMeaning> Meanings { get; init; }

    /// <summary>What the lookup did not cover and why.</summary>
    public required IReadOnlyList<string> Notes { get; init; }

    /// <summary>What was left out of this result to protect personal data or to keep it short.</summary>
    public required Redactions Redactions { get; init; }

    /// <summary>Calls that usually come next.</summary>
    public required IReadOnlyList<NextCall> Next { get; init; }
}

/// <summary>
/// Result of <c>read_memory</c>: a range of the dump's memory as a debugger's db, dw, dd, dq and dps print it, with one
/// page of its rows.
/// </summary>
public sealed record MemoryReadView
{
    /// <summary>Version of the JSON format, shared by every JSON document DumpMiner writes.</summary>
    public required string SchemaVersion { get; init; }

    /// <summary>Handle of the dump.</summary>
    public required string Handle { get; init; }

    /// <summary>Complete, or partial when a runtime could not be opened; the bytes are read either way.</summary>
    public required AnalysisStatus Status { get; init; }

    /// <summary><c>no-runtime</c> when no runtime could be opened, so nothing was named; null otherwise.</summary>
    public required OutcomeReason? ReasonCode { get; init; }

    /// <summary>The first address of the range.</summary>
    public required string Address { get; init; }

    /// <summary>The bytes of the whole range: the length asked for, rounded up to whole values of <see cref="Unit"/>.</summary>
    public required int Length { get; init; }

    /// <summary>How the bytes are shown.</summary>
    public required MemoryUnit Unit { get; init; }

    /// <summary>Bytes of each value.</summary>
    public required int UnitSize { get; init; }

    /// <summary>How many bytes of the whole range the dump holds.</summary>
    public required int HeldBytes { get; init; }

    /// <summary>What the first address of the range is, the most specific first, as <c>what_is</c> says.</summary>
    public required IReadOnlyList<WhatIsMeaning> Meanings { get; init; }

    /// <summary>Where this page is in the range's rows.</summary>
    public required Page Page { get; init; }

    /// <summary>
    /// This page of rows. Unless the server runs with <c>--include-object-contents</c>, each value is
    /// <c>&lt;withheld&gt;</c> and each row's text null, but for a pointer that something of the dump is at; a value the
    /// dump does not hold is null either way.
    /// </summary>
    public required IReadOnlyList<MemoryRow> Rows { get; init; }

    /// <summary>The parts of the whole range the dump does not hold, with why.</summary>
    public required IReadOnlyList<MemoryGap> Unreadable { get; init; }

    /// <summary>For pointers, what each value of this page's rows that something of the dump is at points to; null for the other units.</summary>
    public required IReadOnlyList<MemorySymbol>? Symbols { get; init; }

    /// <summary>What the result lacks and why.</summary>
    public required IReadOnlyList<string> Notes { get; init; }

    /// <summary>What was left out of this result to protect personal data or to keep it short.</summary>
    public required Redactions Redactions { get; init; }

    /// <summary>Calls that usually come next.</summary>
    public required IReadOnlyList<NextCall> Next { get; init; }
}

/// <summary>Result of <c>save_memory</c>: the file a range of the dump's memory was written to.</summary>
public sealed record SavedMemoryView
{
    /// <summary>Version of the JSON format, shared by every JSON document DumpMiner writes.</summary>
    public required string SchemaVersion { get; init; }

    /// <summary>Handle of the dump.</summary>
    public required string Handle { get; init; }

    /// <summary>The first address saved.</summary>
    public required string Address { get; init; }

    /// <summary>The bytes saved.</summary>
    public required int Length { get; init; }

    /// <summary>The parts of the range the dump does not hold, written as zeros, with why.</summary>
    public required IReadOnlyList<MemoryGap> Unreadable { get; init; }

    /// <summary>
    /// The file written, inside a folder for this dump in the folder the user gave the server with
    /// <c>--write-files-to</c>; its path is only the file name unless the server runs with <c>--include-paths</c>.
    /// </summary>
    public required SavedMemory Saved { get; init; }

    /// <summary>What was left out of this result to protect personal data.</summary>
    public required Redactions Redactions { get; init; }

    /// <summary>Calls that usually come next.</summary>
    public required IReadOnlyList<NextCall> Next { get; init; }
}

/// <summary>Result of <c>list_exceptions</c>: the exception objects on the heap counted by type, and one page of them.</summary>
public sealed record ExceptionListView
{
    /// <summary>Version of the JSON format, shared by every JSON document DumpMiner writes.</summary>
    public required string SchemaVersion { get; init; }

    /// <summary>Handle of the dump.</summary>
    public required string Handle { get; init; }

    /// <summary>Complete, partial when another runtime in the dump could not be opened or a damaged dump lost part of the heap, or failed when the heap was not walked.</summary>
    public required AnalysisStatus Status { get; init; }

    /// <summary>Why the heap was not walked, such as <c>heap-not-in-dump</c>, or <c>dump-damaged</c> when a damaged dump lost part of it; null when all of it was.</summary>
    public required OutcomeReason? ReasonCode { get; init; }

    /// <summary>Every exception object counted by type, filters left out, most first.</summary>
    public required IReadOnlyList<ExceptionTypeCount> Types { get; init; }

    /// <summary>Where this page is in the list of the exceptions that pass the filters; its total is their count.</summary>
    public required Page Page { get; init; }

    /// <summary>
    /// The exceptions on this page: those threads are throwing first, then live ones, then garbage. Messages are withheld
    /// unless the server runs with --include-exception-messages.
    /// </summary>
    public required IReadOnlyList<ExceptionEntry> Exceptions { get; init; }

    /// <summary>What was left out of this result to protect personal data or to keep it short.</summary>
    public required Redactions Redactions { get; init; }

    /// <summary>Calls that usually come next.</summary>
    public required IReadOnlyList<NextCall> Next { get; init; }
}

/// <summary>
/// Result of <c>get_threadpool</c>: the thread pool's counters and threads, its queues, what the queued work items run,
/// and one page of them.
/// </summary>
public sealed record ThreadPoolView
{
    /// <summary>Version of the JSON format, shared by every JSON document DumpMiner writes.</summary>
    public required string SchemaVersion { get; init; }

    /// <summary>Handle of the dump.</summary>
    public required string Handle { get; init; }

    /// <summary>Complete; partial when the queues were not read, a damaged dump lost a part of them, or another runtime in the dump could not be opened; failed when no runtime could be opened.</summary>
    public required AnalysisStatus Status { get; init; }

    /// <summary>Why nothing, no queue or not all of them were read, such as <c>heap-not-in-dump</c> or <c>dump-damaged</c>; null when all was read.</summary>
    public required OutcomeReason? ReasonCode { get; init; }

    /// <summary>The runtime's counters of the pool's workers, as SOS's <c>threadpool</c> prints them; null when the runtime shows none.</summary>
    public required ThreadPoolCountersView? Counters { get; init; }

    /// <summary>The pool's threads that are alive.</summary>
    public required IReadOnlyList<ThreadPoolThreadView> Threads { get; init; }

    /// <summary>The pool's queues, the global ones first, then each worker's local queue; null when they were not read.</summary>
    public required IReadOnlyList<WorkQueueView>? Queues { get; init; }

    /// <summary>The work items in all queues; null when the queues were not read.</summary>
    public required long? QueuedWorkItems { get; init; }

    /// <summary>All queued work items grouped by what they will run, most first.</summary>
    public required IReadOnlyList<WorkItemGroup> Callbacks { get; init; }

    /// <summary>Where this page is in the list of the work items that pass the filters; its total is their count.</summary>
    public required Page Page { get; init; }

    /// <summary>The work items on this page, in queue order.</summary>
    public required IReadOnlyList<QueuedWorkItemView> WorkItems { get; init; }

    /// <summary>What the result lacks and why.</summary>
    public required IReadOnlyList<string> Notes { get; init; }

    /// <summary>What was left out of this result to protect personal data or to keep it short.</summary>
    public required Redactions Redactions { get; init; }

    /// <summary>Calls that usually come next.</summary>
    public required IReadOnlyList<NextCall> Next { get; init; }
}

/// <summary>Result of <c>list_timers</c>: the timers in the runtime's timer queues, grouped by what they call, and one page of them.</summary>
public sealed record TimerListView
{
    /// <summary>Version of the JSON format, shared by every JSON document DumpMiner writes.</summary>
    public required string SchemaVersion { get; init; }

    /// <summary>Handle of the dump.</summary>
    public required string Handle { get; init; }

    /// <summary>Complete; partial when a list of timers was damaged or another runtime could not be opened; failed when the queues were not read.</summary>
    public required AnalysisStatus Status { get; init; }

    /// <summary>Why the queues were not read, such as <c>heap-not-in-dump</c>; null when they were.</summary>
    public required OutcomeReason? ReasonCode { get; init; }

    /// <summary>The timers that have not been disposed.</summary>
    public required int Count { get; init; }

    /// <summary>Those of them that fire again after they fire.</summary>
    public required int Periodic { get; init; }

    /// <summary>The timer queues that hold timers, with how many timers each list holds.</summary>
    public required IReadOnlyList<TimerQueueView> Queues { get; init; }

    /// <summary>All timers grouped by what they are and what they call, most first.</summary>
    public required IReadOnlyList<TimerGroup> Callbacks { get; init; }

    /// <summary>Where this page is in the list of the timers that pass the filters; its total is their count.</summary>
    public required Page Page { get; init; }

    /// <summary>The timers on this page, as SOS's <c>timerinfo</c> lists them.</summary>
    public required IReadOnlyList<TimerView> Timers { get; init; }

    /// <summary>What the result lacks and why.</summary>
    public required IReadOnlyList<string> Notes { get; init; }

    /// <summary>What was left out of this result to protect personal data or to keep it short.</summary>
    public required Redactions Redactions { get; init; }

    /// <summary>Calls that usually come next.</summary>
    public required IReadOnlyList<NextCall> Next { get; init; }
}

/// <summary>
/// Result of <c>list_async</c>: the async methods with calls in progress, and one page of the chains of async calls, as
/// SOS's <c>dumpasync</c> prints them.
/// </summary>
public sealed record AsyncListView
{
    /// <summary>Version of the JSON format, shared by every JSON document DumpMiner writes.</summary>
    public required string SchemaVersion { get; init; }

    /// <summary>Handle of the dump.</summary>
    public required string Handle { get; init; }

    /// <summary>Complete, partial when another runtime in the dump could not be opened or a damaged dump lost part of the heap, or failed when the heap was not read.</summary>
    public required AnalysisStatus Status { get; init; }

    /// <summary>Why the heap was not read, such as <c>heap-not-in-dump</c>, or <c>dump-damaged</c> when a damaged dump lost part of it; null when all of it was.</summary>
    public required OutcomeReason? ReasonCode { get; init; }

    /// <summary>The tasks on the heap that have not completed, by kind.</summary>
    public required AsyncCounts Counts { get; init; }

    /// <summary>The async methods with calls that have not completed, most calls first.</summary>
    public required IReadOnlyList<AsyncMethodGroup> Methods { get; init; }

    /// <summary>Where this page is in the list of the chains that pass the filters, the longest first; its total is their count.</summary>
    public required Page Page { get; init; }

    /// <summary>The chains on this page, each with its first maxFrames frames.</summary>
    public required IReadOnlyList<AsyncChain> Chains { get; init; }

    /// <summary>What the result lacks and why.</summary>
    public required IReadOnlyList<string> Notes { get; init; }

    /// <summary>What was left out of this result to protect personal data or to keep it short.</summary>
    public required Redactions Redactions { get; init; }

    /// <summary>Calls that usually come next.</summary>
    public required IReadOnlyList<NextCall> Next { get; init; }
}

/// <summary>
/// Result of <c>get_method</c>: one method of the dump, with how it was compiled, where its native code is, which native
/// code each IL offset became, and one page of either its IL, with its exception clauses and locals, or its native
/// instructions.
/// </summary>
public sealed record MethodView
{
    /// <summary>Version of the JSON format, shared by every JSON document DumpMiner writes.</summary>
    public required string SchemaVersion { get; init; }

    /// <summary>Handle of the dump.</summary>
    public required string Handle { get; init; }

    /// <summary>Complete, partial when another runtime in the dump could not be opened, or failed when none could.</summary>
    public required AnalysisStatus Status { get; init; }

    /// <summary>Why the method was not read, such as <c>no-runtime</c>; null when it was.</summary>
    public required OutcomeReason? ReasonCode { get; init; }

    /// <summary>The address asked for.</summary>
    public required string Address { get; init; }

    /// <summary>What the address was found to be; null when the method was not read.</summary>
    public required MethodFoundBy? FoundBy { get; init; }

    /// <summary>The method; null when it was not read.</summary>
    public required MethodRef? Method { get; init; }

    /// <summary>How the code that runs was made; null when the method was not read.</summary>
    public required MethodCompilation? Compilation { get; init; }

    /// <summary>Where the method's native code is: the hot part, then a cold part when the code was split.</summary>
    public required IReadOnlyList<CodeRegion> Code { get; init; }

    /// <summary>Why <see cref="Code"/> is empty, or why it does not hold the address asked for; null otherwise.</summary>
    public required string? CodeNote { get; init; }

    /// <summary>Where this page is in the instructions the call asked for; null when they were not read.</summary>
    public required Page? Page { get; init; }

    /// <summary>
    /// The IL the runtime compiles the method from, with the instructions of this page; null when the call asked for other
    /// instructions, or the IL was not read, with <see cref="ILNote"/> saying which.
    /// </summary>
    public required MethodIL? IL { get; init; }

    /// <summary>Why <see cref="IL"/> is null; null when it is not.</summary>
    public required string? ILNote { get; init; }

    /// <summary>
    /// The IL the method's module defines, with the instructions of this page, when a profiler gave the method other IL and
    /// the call asked for it; null otherwise, with <see cref="ModuleILNote"/> saying how to ask when there is one.
    /// </summary>
    public required MethodIL? ModuleIL { get; init; }

    /// <summary>Why <see cref="ModuleIL"/> is null although the module's IL differs, or why there is none to list; null otherwise.</summary>
    public required string? ModuleILNote { get; init; }

    /// <summary>What a check of the IL the runtime compiles the method from found; null, with <see cref="ILCheckNote"/> saying why, when it was not checked.</summary>
    public required ILCheck? ILCheck { get; init; }

    /// <summary>Why <see cref="ILCheck"/> is null; null when it is not.</summary>
    public required string? ILCheckNote { get; init; }

    /// <summary>Which native code each IL offset became, from the runtime's debug information.</summary>
    public required IReadOnlyList<ILToNative> ILToNative { get; init; }

    /// <summary>Why <see cref="ILToNative"/> is empty although <see cref="Code"/> is not; null otherwise.</summary>
    public required string? ILToNativeNote { get; init; }

    /// <summary>
    /// The method's native code with the instructions of this page; null when the call asked for the IL, or the code was
    /// not decoded, with <see cref="DisassemblyNote"/> saying which.
    /// </summary>
    public required MethodDisassembly? Disassembly { get; init; }

    /// <summary>Why <see cref="Disassembly"/> is null; null when it is not.</summary>
    public required string? DisassemblyNote { get; init; }

    /// <summary>The header the runtime keeps of the native code: what made it, its tier and where its GC information is.</summary>
    public required NativeCodeHeader? CodeHeader { get; init; }

    /// <summary>Why <see cref="CodeHeader"/> is null; null when it is not.</summary>
    public required string? CodeHeaderNote { get; init; }

    /// <summary>Every version of native code the runtime keeps of the method, as tiered compilation made them.</summary>
    public required IReadOnlyList<CodeVersion>? CodeVersions { get; init; }

    /// <summary>Why <see cref="CodeVersions"/> is null; null when it is not.</summary>
    public required string? CodeVersionsNote { get; init; }

    /// <summary>The exception handling clauses of the native code, as the JIT compiler laid them out.</summary>
    public required IReadOnlyList<NativeExceptionClause>? NativeExceptionClauses { get; init; }

    /// <summary>Why <see cref="NativeExceptionClauses"/> is null, or which clauses it leaves out; null otherwise.</summary>
    public required string? NativeExceptionClausesNote { get; init; }

    /// <summary>What was left out of this result to protect personal data or to keep it short.</summary>
    public required Redactions Redactions { get; init; }

    /// <summary>Calls that usually come next.</summary>
    public required IReadOnlyList<NextCall> Next { get; init; }
}

/// <summary>Result of <c>decompile</c>: one page of the C# of a method or type of the dump.</summary>
public sealed record DecompileView
{
    /// <summary>Version of the JSON format, shared by every JSON document DumpMiner writes.</summary>
    public required string SchemaVersion { get; init; }

    /// <summary>Handle of the dump.</summary>
    public required string Handle { get; init; }

    /// <summary>Complete, partial when another runtime in the dump could not be opened, or failed when none could.</summary>
    public required AnalysisStatus Status { get; init; }

    /// <summary>Why nothing was decompiled, such as <c>image-not-found</c>; null when the code was.</summary>
    public required OutcomeReason? ReasonCode { get; init; }

    /// <summary>The target asked for.</summary>
    public required string Target { get; init; }

    /// <summary>What the target was found to be; null when the dump's runtime could not be read.</summary>
    public required CodeItem? Item { get; init; }

    /// <summary>Where the module's image came from; null when it was not found.</summary>
    public required ModuleFileSource? Source { get; init; }

    /// <summary>The decompiler and its version.</summary>
    public required DecompilerInfo Decompiler { get; init; }

    /// <summary>Where this page is in the lines of the code; null when nothing was decompiled.</summary>
    public required Page? Page { get; init; }

    /// <summary>The lines of this page, joined by <c>\n</c>; null when nothing was decompiled.</summary>
    public required string? Code { get; init; }

    /// <summary>
    /// For a method, the lines of this page that each range of its IL became, in the order of the IL, with line 1 the
    /// first line of this page: a frame's <c>ilOffset</c> from <c>get_stack</c> finds the line its thread is on. The body
    /// of an async method or an iterator is the IL of its state machine's MoveNext, which <c>method</c> names by token.
    /// </summary>
    public required IReadOnlyList<CodeSequencePoint> SequencePoints { get; init; }

    /// <summary>What the code may lack and why, such as referenced assemblies that neither the dump nor this machine holds.</summary>
    public required IReadOnlyList<string> Notes { get; init; }

    /// <summary>
    /// Assemblies the decompiler needed that the process had not loaded, read on this machine: each one's version, file,
    /// why the module needs it, and the types it forwards to other assemblies.
    /// </summary>
    public required IReadOnlyList<LocalAssembly> ReadOnThisMachine { get; init; }

    /// <summary>What was left out of this result to protect personal data or to keep it short.</summary>
    public required Redactions Redactions { get; init; }

    /// <summary>Calls that usually come next.</summary>
    public required IReadOnlyList<NextCall> Next { get; init; }
}

/// <summary>
/// Result of <c>get_metadata</c>: a module of the dump with its references and one page of its types, or a type with
/// one page of its members.
/// </summary>
public sealed record MetadataView
{
    /// <summary>Version of the JSON format, shared by every JSON document DumpMiner writes.</summary>
    public required string SchemaVersion { get; init; }

    /// <summary>Handle of the dump.</summary>
    public required string Handle { get; init; }

    /// <summary>Complete, partial when another runtime in the dump could not be opened, or failed when none could.</summary>
    public required AnalysisStatus Status { get; init; }

    /// <summary>Why the metadata was not read, such as <c>image-not-found</c>; null when it was.</summary>
    public required OutcomeReason? ReasonCode { get; init; }

    /// <summary>The target asked for.</summary>
    public required string Target { get; init; }

    /// <summary>What the target was found to be, a module or a type; null when the dump's runtime could not be read.</summary>
    public required CodeItem? Item { get; init; }

    /// <summary>Where the module's image came from; null when it was not found.</summary>
    public required ModuleFileSource? Source { get; init; }

    /// <summary>The module; null when its image was not found.</summary>
    public required ModuleMetadata? Module { get; init; }

    /// <summary>The assemblies the module references; null for a type.</summary>
    public required IReadOnlyList<MetadataAssemblyReference>? References { get; init; }

    /// <summary>Where this page is in the module's types, or in the type's members (fields, methods, properties, events, then nested types).</summary>
    public required Page? Page { get; init; }

    /// <summary>The module's types on this page, in metadata order; null for a type.</summary>
    public required IReadOnlyList<MetadataTypeEntry>? Types { get; init; }

    /// <summary>The type with the members on this page; null for a module.</summary>
    public required MetadataType? Type { get; init; }

    /// <summary>What the metadata may lack and why.</summary>
    public required IReadOnlyList<string> Notes { get; init; }

    /// <summary>What was left out of this result to protect personal data or to keep it short.</summary>
    public required Redactions Redactions { get; init; }

    /// <summary>Calls that usually come next.</summary>
    public required IReadOnlyList<NextCall> Next { get; init; }
}

/// <summary>
/// Result of <c>find_usages</c>: the code of the dump that sets a field, leaves it without a value, and uses it, or what a
/// method returns, without a check for null or zero in the same method, one page of each kind of place.
/// </summary>
public sealed record UsageView
{
    /// <summary>Version of the JSON format, shared by every JSON document DumpMiner writes.</summary>
    public required string SchemaVersion { get; init; }

    /// <summary>Handle of the dump.</summary>
    public required string Handle { get; init; }

    /// <summary>Complete, partial when another runtime in the dump could not be opened, or failed when none could.</summary>
    public required AnalysisStatus Status { get; init; }

    /// <summary>Why the code was not searched; null when it was.</summary>
    public required OutcomeReason? ReasonCode { get; init; }

    /// <summary>The target asked for.</summary>
    public required string Target { get; init; }

    /// <summary>Where this page is in the longest list of places; the lists are paged together. Null when the code was not searched.</summary>
    public required Page? Page { get; init; }

    /// <summary>The places on this page by member: one member, or each of the methods that share the name; null when the code was not searched.</summary>
    public required IReadOnlyList<MemberUsage>? Members { get; init; }

    /// <summary>What was left out of this result to protect personal data or to keep it short.</summary>
    public required Redactions Redactions { get; init; }

    /// <summary>Calls that usually come next.</summary>
    public required IReadOnlyList<NextCall> Next { get; init; }
}

/// <summary>
/// Result of <c>get_object</c>: one object of the dump's heap, with its fields, one page of an array's elements, or a
/// string's text.
/// </summary>
public sealed record ObjectView
{
    /// <summary>Version of the JSON format, shared by every JSON document DumpMiner writes.</summary>
    public required string SchemaVersion { get; init; }

    /// <summary>Handle of the dump.</summary>
    public required string Handle { get; init; }

    /// <summary>Complete, partial when another runtime in the dump could not be opened or a damaged dump lost part of the heap that what the object retains is measured on, or failed when the dump lacks the heap.</summary>
    public required AnalysisStatus Status { get; init; }

    /// <summary>Why the object was not read, such as <c>heap-not-in-dump</c>, or <c>dump-damaged</c> when what it retains is too low; null otherwise.</summary>
    public required OutcomeReason? ReasonCode { get; init; }

    /// <summary>The object; null when it was not read.</summary>
    public required HeapObject? Target { get; init; }

    /// <summary>The address of the type's method table; null when the object was not read.</summary>
    public required string? MethodTable { get; init; }

    /// <summary>File name of the module that defines the type, as <c>list_modules</c> names it; null when not known.</summary>
    public required string? TypeModule { get; init; }

    /// <summary>The type's metadata token in its module (<c>0x02...</c>); null for a type without one, such as an array.</summary>
    public required string? TypeToken { get; init; }

    /// <summary>The object's header word, decoded: hash code, sync block, suppressed finalizer, held monitor; null when not read.</summary>
    public required ObjectHeader? Header { get; init; }

    /// <summary>The exception, when the object is one: its message withheld unless the server includes exception messages, its stack cut to maxFrames.</summary>
    public required ExceptionDetail? Exception { get; init; }

    /// <summary>The methods a delegate calls on this page, and the objects it calls them on; null for any other object.</summary>
    public required DelegateCalls? Delegate { get; init; }

    /// <summary>What the object keeps alive and what keeps it alive; null unless retained was asked for, and when no root reaches it in what is left of a damaged dump.</summary>
    public required ObjectRetained? Retained { get; init; }

    /// <summary>The fields of an object that is neither an array nor a string; null otherwise.</summary>
    public required IReadOnlyList<ObjectField>? Fields { get; init; }

    /// <summary>Where this page is in an array's elements or a delegate's methods; null for any other object.</summary>
    public required Page? Page { get; init; }

    /// <summary>The elements of an array on this page; null for any other object.</summary>
    public required ArrayElements? Elements { get; init; }

    /// <summary>The text of a string; null for any other object.</summary>
    public required StringText? Text { get; init; }

    /// <summary>
    /// Where each part of the object lies in memory, from the header slot in front of it, as <c>dumpminer object --json</c>
    /// gives it; its bytes withheld unless the server includes object contents. Null when the object was not read.
    /// </summary>
    public required ObjectLayout? Layout { get; init; }

    /// <summary>What was left out of this result to protect personal data or to keep it short.</summary>
    public required Redactions Redactions { get; init; }

    /// <summary>Calls that usually come next.</summary>
    public required IReadOnlyList<NextCall> Next { get; init; }
}

/// <summary>Result of <c>get_stack</c>: one thread and one page of its frames.</summary>
public sealed record StackView
{
    /// <summary>Version of the JSON format.</summary>
    public required string SchemaVersion { get; init; }

    /// <summary>The dump's handle.</summary>
    public required string Handle { get; init; }

    /// <summary>Complete, partial or failed, as the stack report says.</summary>
    public required AnalysisStatus Status { get; init; }

    /// <summary>Why the stack was not read; null when it was.</summary>
    public required OutcomeReason? ReasonCode { get; init; }

    /// <summary>The thread; null when the stack was not read, and for an OS thread the runtime has no record of (<c>threadNote</c>).</summary>
    public required StackThread? Thread { get; init; }

    /// <summary>
    /// The thread's row of the thread table, as <c>list_threads</c> with view table gives it; null when the stack was not
    /// read. Its name is withheld unless the user started the server with --include-object-contents.
    /// </summary>
    public required ThreadDetails? ThreadDetails { get; init; }

    /// <summary>Why a thread was found but no frames are listed: <c>no-runtime-thread</c>, an OS thread the runtime has no record of; null otherwise.</summary>
    public required StackThreadNote? ThreadNote { get; init; }

    /// <summary>Where this page is in the thread's frames; null when the stack was not read.</summary>
    public required Page? Page { get; init; }

    /// <summary>
    /// True when the runtime's walk of the stack stopped at 4096 frames, as in runaway recursion or a corrupt stack: the
    /// thread has more frames than the page's total, and the outermost ones are not listed; null when the stack was not read.
    /// </summary>
    public required bool? TotalIsLowerBound { get; init; }

    /// <summary>The frames on this page, innermost first, with source files reduced to their names unless the server includes paths.</summary>
    public required IReadOnlyList<ThreadFrame>? Frames { get; init; }

    /// <summary>Why the frames' roots were not read, and each frame's <c>roots</c> is null; null when they were read.</summary>
    public required StackRootsNote? RootsNote { get; init; }

    /// <summary>
    /// Why no frame's arguments and local variables were read, and each frame's <c>arguments</c> and <c>locals</c> are
    /// null; null when they were read, and when the stack was not read.
    /// </summary>
    public required string? VariablesNote { get; init; }

    /// <summary>Why the frames include no native frames; null when they do, and when the stack was not read.</summary>
    public required NativeFramesNote? NativeFramesNote { get; init; }

    /// <summary>What was left out of this result to protect personal data or to keep it short.</summary>
    public required Redactions Redactions { get; init; }

    /// <summary>Calls that go further.</summary>
    public required IReadOnlyList<NextCall> Next { get; init; }
}

/// <summary>
/// Result of <c>compare_objects</c>: two objects of the dump's heap compared, their fields by name, two arrays' differing
/// elements one page at a time, or two strings' lengths and first difference.
/// </summary>
public sealed record ObjectComparisonView
{
    /// <summary>Version of the JSON format, shared by every JSON document DumpMiner writes.</summary>
    public required string SchemaVersion { get; init; }

    /// <summary>Handle of the dump.</summary>
    public required string Handle { get; init; }

    /// <summary>Complete, partial when another runtime in the dump could not be opened, or failed when the dump lacks the heap.</summary>
    public required AnalysisStatus Status { get; init; }

    /// <summary>Why the objects were not compared, such as <c>heap-not-in-dump</c>; null when they were.</summary>
    public required OutcomeReason? ReasonCode { get; init; }

    /// <summary>The first object, with its method table; null when not read.</summary>
    public required ComparedObject? Left { get; init; }

    /// <summary>The second object, with its method table; null when not read.</summary>
    public required ComparedObject? Right { get; init; }

    /// <summary>Whether both have the same type (method table); null when not read.</summary>
    public required bool? SameType { get; init; }

    /// <summary>What was compared: fields, elements, text, or none when the objects are of kinds that do not compare; null when not read.</summary>
    public required ComparedContent? Compared { get; init; }

    /// <summary>True when nothing differs and everything was compared, false when something differs or nothing compares, null when some of it could not be compared.</summary>
    public required bool? Equal { get; init; }

    /// <summary>Fields, elements or characters that differ, over the whole objects; null when nothing was compared.</summary>
    public required long? Differences { get; init; }

    /// <summary>Fields, elements or characters the dump lacks the memory of, or structs whose fields are not listed; null when nothing was compared.</summary>
    public required long? NotCompared { get; init; }

    /// <summary>Every field of either object, side by side, with whether it holds the same bytes; null unless fields were compared.</summary>
    public required IReadOnlyList<FieldComparison>? Fields { get; init; }

    /// <summary>Where this page is among the differing elements of two arrays; null for any other comparison.</summary>
    public required Page? Page { get; init; }

    /// <summary>The arrays' lengths and the differing elements on this page; null unless elements were compared.</summary>
    public required ElementComparison? Elements { get; init; }

    /// <summary>The strings' lengths and the index where they first differ, never their text; null unless text was compared.</summary>
    public required TextComparison? Text { get; init; }

    /// <summary>What was left out of this result to protect personal data or to keep it short.</summary>
    public required Redactions Redactions { get; init; }

    /// <summary>Calls that usually come next.</summary>
    public required IReadOnlyList<NextCall> Next { get; init; }
}

/// <summary>The result of <c>find_referrers</c>: the roots that reference an object directly, and one page of the live objects that reference it.</summary>
public sealed record ReferrerView
{
    /// <summary>Version of the JSON format, shared by every JSON document DumpMiner writes.</summary>
    public required string SchemaVersion { get; init; }

    /// <summary>Handle of the dump.</summary>
    public required string Handle { get; init; }

    /// <summary>Complete, partial when another runtime in the dump could not be opened or a damaged dump lost part of the heap, or failed when the dump lacks the heap.</summary>
    public required AnalysisStatus Status { get; init; }

    /// <summary>Why the references were not searched, such as <c>heap-not-in-dump</c>, or <c>dump-damaged</c> when a damaged dump lost some of them; null when all were.</summary>
    public required OutcomeReason? ReasonCode { get; init; }

    /// <summary>The object; null when the references were not searched.</summary>
    public required HeapObject? Target { get; init; }

    /// <summary>Whether a root reaches the object. Only references between live objects are indexed, so a garbage object has no referrers listed. Null when the references were not searched, and when no root reaches it in what is left of a damaged dump.</summary>
    public required bool? Live { get; init; }

    /// <summary>Threads whose stacks could not be read, so an object only their locals hold reads as not live; null when the references were not searched.</summary>
    public required int? UnscannedThreadStacks { get; init; }

    /// <summary>The roots that reference the object directly; null when the references were not searched or the object is not live.</summary>
    public required IReadOnlyList<PathRoot>? Roots { get; init; }

    /// <summary>Number of distinct live objects that reference the object; null when the references were not searched or the object is not live.</summary>
    public required int? Total { get; init; }

    /// <summary>How many referrers are of each type, most first; null when the references were not searched or the object is not live.</summary>
    public required IReadOnlyList<ReferrerTypeCount>? ByType { get; init; }

    /// <summary>The type the referrers on this page are limited to; null for every type.</summary>
    public required string? Type { get; init; }

    /// <summary>Where this page is in the matching referrers; null when the references were not searched or the object is not live.</summary>
    public required Page? Page { get; init; }

    /// <summary>The referrers on this page, in the order of <see cref="ByType"/>, then by address, each with how it holds the object.</summary>
    public required IReadOnlyList<Referrer> Referrers { get; init; }

    /// <summary>What was left out of this result to protect personal data or to keep it short.</summary>
    public required Redactions Redactions { get; init; }

    /// <summary>Calls that usually come next.</summary>
    public required IReadOnlyList<NextCall> Next { get; init; }
}

/// <summary>The result of <c>find_roots</c>: one page of the roots that keep an object alive, each with a shortest chain.</summary>
public sealed record RootPathView
{
    /// <summary>Version of the JSON format, shared by every JSON document DumpMiner writes.</summary>
    public required string SchemaVersion { get; init; }

    /// <summary>Handle of the dump.</summary>
    public required string Handle { get; init; }

    /// <summary>Complete, partial when another runtime in the dump could not be opened or a damaged dump lost part of the heap, or failed when the dump lacks the heap.</summary>
    public required AnalysisStatus Status { get; init; }

    /// <summary>Why the roots were not searched, such as <c>heap-not-in-dump</c>, or <c>dump-damaged</c> when a damaged dump lost some of them; null when all were.</summary>
    public required OutcomeReason? ReasonCode { get; init; }

    /// <summary>The object; null when the roots were not searched.</summary>
    public required HeapObject? Target { get; init; }

    /// <summary>Whether a root reaches the object; one that none reaches is garbage. Null when the roots were not searched, and when none reaches it in what is left of a damaged dump.</summary>
    public required bool? Live { get; init; }

    /// <summary>Threads whose stacks could not be read, so an object only their locals hold reads as not live; null when the roots were not searched.</summary>
    public required int? UnscannedThreadStacks { get; init; }

    /// <summary>Where this page is in the roots that reach the object; null when the roots were not searched.</summary>
    public required Page? Page { get; init; }

    /// <summary>The roots on this page, nearest first, each with a shortest chain from it to the object.</summary>
    public required IReadOnlyList<RootPath> Roots { get; init; }

    /// <summary>What was left out of this result to protect personal data or to keep it short.</summary>
    public required Redactions Redactions { get; init; }

    /// <summary>Calls that usually come next.</summary>
    public required IReadOnlyList<NextCall> Next { get; init; }
}

/// <summary>
/// Result of <c>reproduce_exception</c>: the program's own frames of an exception of the dump, each run again in a
/// sandbox with the arguments and state the dump holds, and whether it threw the exception again.
/// </summary>
public sealed record ReproductionView
{
    /// <summary>Version of the JSON format, shared by every JSON document DumpMiner writes.</summary>
    public required string SchemaVersion { get; init; }

    /// <summary>Handle of the dump.</summary>
    public required string Handle { get; init; }

    /// <summary>
    /// Complete; partial when another runtime in the dump could not be opened; failed when nothing was run, which
    /// <c>reasonCode</c> says why.
    /// </summary>
    public required AnalysisStatus Status { get; init; }

    /// <summary>
    /// Why nothing was run: <c>no-exception</c> (no thread has one), <c>sandbox-unavailable</c>, <c>no-runtime</c> or
    /// <c>heap-not-in-dump</c>; null when frames were run.
    /// </summary>
    public required OutcomeReason? ReasonCode { get; init; }

    /// <summary>Whether a frame's rerun threw the dump's exception again.</summary>
    public required bool Reproduced { get; init; }

    /// <summary>
    /// With a fixed build: whether the outermost frame that threw the exception again no longer throws it with the fixed
    /// build; null without one, or when no frame threw it again.
    /// </summary>
    public required bool? FixConfirmed { get; init; }

    /// <summary>The thread whose exception was run again; null when there is none.</summary>
    public required ThreadRef? Thread { get; init; }

    /// <summary>The exception; its message is withheld unless the user started the server with --include-exception-messages.</summary>
    public required ExceptionInfo? Exception { get; init; }

    /// <summary>The program's own frames of the exception's stack trace, innermost first, each with what its rerun did.</summary>
    public required IReadOnlyList<ReproducedFrame> Frames { get; init; }

    /// <summary>The program's assemblies the reruns loaded, and where each came from.</summary>
    public required IReadOnlyList<ProgramAssembly> Program { get; init; }

    /// <summary>The runtime versions of the dumped process and of the reruns.</summary>
    public required RerunRuntimes Runtimes { get; init; }

    /// <summary>What the sandbox allowed the reruns, or why there was none.</summary>
    public required SandboxInfo Sandbox { get; init; }

    /// <summary>What was rebuilt otherwise than the dump holds it, and other remarks.</summary>
    public required IReadOnlyList<string> Notes { get; init; }

    /// <summary>What was left out of this result to protect personal data or to keep it short.</summary>
    public required Redactions Redactions { get; init; }

    /// <summary>Calls that usually come next.</summary>
    public required IReadOnlyList<NextCall> Next { get; init; }
}

/// <summary>
/// The result of <c>get_memory</c>: where the memory of an open dump's process goes, as <c>dumpminer memory</c> measures it.
/// </summary>
public sealed record MemoryView
{
    /// <summary>Version of the JSON format, shared by every JSON document DumpMiner writes.</summary>
    public required string SchemaVersion { get; init; }

    /// <summary>Handle of the dump.</summary>
    public required string Handle { get; init; }

    /// <summary>
    /// Complete when every category was measured; partial when the dump lacks something, which <c>reasonCode</c>
    /// names. A partial result has no total and leaves unknown categories null.
    /// </summary>
    public required AnalysisStatus Status { get; init; }

    /// <summary>
    /// What the dump lacks, or null when the result is complete: <c>memory-map-not-in-dump</c> (no description of the
    /// address space), <c>memory-not-in-dump</c> (the private memory was left out) or <c>no-runtime</c>.
    /// </summary>
    public required OutcomeReason? ReasonCode { get; init; }

    /// <summary>What is missing and how to capture a dump that has it; null when the result is complete.</summary>
    public required string? Note { get; init; }

    /// <summary>Which part of the dump describes the address space.</summary>
    public required MemoryMapKind Source { get; init; }

    /// <summary>Totals over the memory the dump describes.</summary>
    public required MemoryTotals Totals { get; init; }

    /// <summary>The process's own memory counters as the dump recorded them; null when it has none (only Windows dumps do).</summary>
    public required ProcessMemoryCounters? ProcessCounters { get; init; }

    /// <summary>
    /// The committed memory by category, largest first. The top-level categories add up to the committed total, and
    /// every category's children add up to it, when the result is complete.
    /// </summary>
    public required IReadOnlyList<MemoryCategoryNode> Categories { get; init; }

    /// <summary>
    /// The native memory that nothing accounts for as a share of the process's private memory, as DM0200 measures both;
    /// null when the result is partial. It differs from the share <c>native-unclaimed</c> takes of the committed total.
    /// </summary>
    public required NativeShare? NativeShare { get; init; }

    /// <summary>What was left out of this result to protect personal data or to keep it short.</summary>
    public required Redactions Redactions { get; init; }

    /// <summary>Calls that usually come next.</summary>
    public required IReadOnlyList<NextCall> Next { get; init; }
}

/// <summary>
/// The result of <c>get_retained</c>: the whole live heap and one page of either the owners or the roots that retain
/// the most bytes, as <c>dumpminer retained</c> lists them.
/// </summary>
public sealed record RetainedView
{
    /// <summary>Version of the JSON format, shared by every JSON document DumpMiner writes.</summary>
    public required string SchemaVersion { get; init; }

    /// <summary>Handle of the dump.</summary>
    public required string Handle { get; init; }

    /// <summary>Complete, partial when another runtime in the dump could not be opened or a damaged dump lost part of the heap, or failed when the heap was not measured.</summary>
    public required AnalysisStatus Status { get; init; }

    /// <summary>Why the heap was not measured, such as <c>heap-not-in-dump</c>, or <c>dump-damaged</c> when a damaged dump lost part of it; null when all of it was.</summary>
    public required OutcomeReason? ReasonCode { get; init; }

    /// <summary>The live heap; null when it was not measured.</summary>
    public required RetainedHeap? Heap { get; init; }

    /// <summary>How the owners' signatures were computed; null when the heap was not measured or roots were asked for.</summary>
    public required string? SignatureVersion { get; init; }

    /// <summary>Where this page is in the list that was asked for; null when the heap was not measured.</summary>
    public required Page? Page { get; init; }

    /// <summary>
    /// The owners on this page, largest first: a root and a chain of types by which it keeps objects alive. Owners nest,
    /// so an owner's bytes include those of the owners below it. Null when roots were asked for or the heap was not
    /// measured.
    /// </summary>
    public required IReadOnlyList<RetainedOwner>? Owners { get; init; }

    /// <summary>The roots on this page, largest first; null when owners were asked for or the heap was not measured.</summary>
    public required IReadOnlyList<RetainedRoot>? Roots { get; init; }

    /// <summary>What was left out of this result to protect personal data or to keep it short.</summary>
    public required Redactions Redactions { get; init; }

    /// <summary>Calls that usually come next.</summary>
    public required IReadOnlyList<NextCall> Next { get; init; }
}

/// <summary>
/// The result of <c>diff_dumps</c>: how the live objects of dumps of one process changed from each dump to the next, and
/// what keeps the growth alive, as <c>dumpminer diff</c> compares them, with one page of the types or the owners.
/// </summary>
public sealed record DiffView
{
    /// <summary>Version of the JSON format, shared by every JSON document DumpMiner writes.</summary>
    public required string SchemaVersion { get; init; }

    /// <summary>Complete, or partial when a dump could not be compared: its <c>reasonCode</c> says why.</summary>
    public required DiffStatus Status { get; init; }

    /// <summary>Whether something grows, in one sentence that names the growth and what keeps it alive.</summary>
    public required DiffVerdict Verdict { get; init; }

    /// <summary>Whether every dump is of the same process; null when a dump does not record its process ID.</summary>
    public required bool? SameProcess { get; init; }

    /// <summary>What counts as growth.</summary>
    public required DiffThresholds Thresholds { get; init; }

    /// <summary>The dumps, in the order they were given.</summary>
    public required IReadOnlyList<DiffDumpView> Dumps { get; init; }

    /// <summary>How the owners' signatures were computed; null when owners were not compared or types were asked for.</summary>
    public required string? SignatureVersion { get; init; }

    /// <summary>Where this page is in the list that was asked for; null when owners were asked for and not compared.</summary>
    public required Page? Page { get; init; }

    /// <summary>
    /// The types on this page whose live objects changed, growing ones first, then by the size of the change, each with
    /// its count and bytes in every dump. Null when owners were asked for.
    /// </summary>
    public required IReadOnlyList<TypeChange>? Types { get; init; }

    /// <summary>
    /// The owners on this page whose objects changed, growing ones first. Owners nest, so an owner's bytes include those
    /// of the owners below it. Null when types were asked for or owners were not compared.
    /// </summary>
    public required IReadOnlyList<OwnerChange>? Owners { get; init; }

    /// <summary>What was left out of this result to protect personal data or to keep it short.</summary>
    public required Redactions Redactions { get; init; }

    /// <summary>Calls that usually come next.</summary>
    public required IReadOnlyList<NextCall> Next { get; init; }
}

/// <summary>One dump of a <c>diff_dumps</c> result.</summary>
public sealed record DiffDumpView
{
    /// <summary>Handle of the dump.</summary>
    public required string Handle { get; init; }

    /// <summary>The ID of the dumped process; null when the dump does not record it.</summary>
    public required int? ProcessId { get; init; }

    /// <summary>Whether its live objects were counted and compared.</summary>
    public required bool Compared { get; init; }

    /// <summary>Number of live objects; null when the dump was not compared.</summary>
    public required long? LiveObjects { get; init; }

    /// <summary>Bytes of the live objects; null when the dump was not compared.</summary>
    public required long? LiveBytes { get; init; }

    /// <summary>Threads whose stacks are not in the dump, so objects only they hold were not counted; null when not compared.</summary>
    public required int? UnscannedStacks { get; init; }

    /// <summary>Why the dump was not compared, such as <c>heap-not-in-dump</c>; null when it was.</summary>
    public required NotComparedReason? ReasonCode { get; init; }

    /// <summary>Why it was not compared, or what its count misses, as sentences; null when there is nothing to say.</summary>
    public required string? Note { get; init; }
}

/// <summary>
/// The result of <c>what_if</c>: what the garbage collector would free if some references were gone, and who would keep
/// the rest alive, as <c>dumpminer whatif</c> measures it.
/// </summary>
public sealed record WhatIfView
{
    /// <summary>Version of the JSON format, shared by every JSON document DumpMiner writes.</summary>
    public required string SchemaVersion { get; init; }

    /// <summary>Handle of the dump.</summary>
    public required string Handle { get; init; }

    /// <summary>Complete, partial when another runtime in the dump could not be opened or a damaged dump lost part of the heap, or failed when the heap was not measured.</summary>
    public required AnalysisStatus Status { get; init; }

    /// <summary>Why the heap was not measured, such as <c>heap-not-in-dump</c>, or <c>dump-damaged</c> when a damaged dump lost part of it; null when all of it was.</summary>
    public required OutcomeReason? ReasonCode { get; init; }

    /// <summary>The cuts, in the order given, with the number of references each matched.</summary>
    public required IReadOnlyList<WhatIfCut> Cuts { get; init; }

    /// <summary>The live heap as the dump has it; null when the heap was not measured.</summary>
    public required HeapTotals? Before { get; init; }

    /// <summary>The live heap without the cut references; null when the heap was not measured.</summary>
    public required HeapTotals? After { get; init; }

    /// <summary>The objects that only the cut references kept alive, with the types that free the most bytes; null when the heap was not measured.</summary>
    public required FreedObjects? Freed { get; init; }

    /// <summary>The owners of the live heap without the cut references, largest first; null when the heap was not measured.</summary>
    public required RetainedOwners? Owners { get; init; }

    /// <summary>What was left out of this result to protect personal data or to keep it short.</summary>
    public required Redactions Redactions { get; init; }

    /// <summary>Calls that usually come next.</summary>
    public required IReadOnlyList<NextCall> Next { get; init; }
}

/// <summary>Where a page of results is in the whole list.</summary>
public sealed record Page
{
    /// <summary>Number of items in the whole list.</summary>
    public required int Total { get; init; }

    /// <summary>Whether items follow this page.</summary>
    public required bool Truncated { get; init; }

    /// <summary>Pass as <c>cursor</c> to get the next page; null on the last page.</summary>
    public string? NextCursor { get; init; }
}

/// <summary>What a result leaves out, so the caller knows it is not the whole picture.</summary>
public sealed record Redactions
{
    /// <summary>
    /// Whether file paths were removed: paths of the dump, runtime and DAC are reduced to file names, any other path
    /// becomes <c>&lt;path&gt;</c>. The user can start the server with <c>--include-paths</c> to keep them.
    /// </summary>
    public required bool Paths { get; init; }

    /// <summary>
    /// Number of exception messages, including those of failed rules, that were left out. They are text from the
    /// process's memory; the user can start the server with <c>--include-exception-messages</c> to include them.
    /// </summary>
    public required int ExceptionMessages { get; init; }

    /// <summary>Number of stack frames left out by the frame limit of the request.</summary>
    public required int Frames { get; init; }

    /// <summary>
    /// Number of objects whose contents were left out: the text of a string, the elements of an array of numbers,
    /// characters or Booleans, or a string literal of a method's IL. They can hold passwords, keys and personal data;
    /// the user can start the server with <c>--include-object-contents</c> to include them. Null in results of versions
    /// before <c>get_object</c>.
    /// </summary>
    public int? ObjectContents { get; init; }
}

/// <summary>A tool call that usually comes next, with its arguments filled in.</summary>
public sealed record NextCall
{
    /// <summary>The tool to call.</summary>
    public required string Tool { get; init; }

    /// <summary>Its arguments.</summary>
    public required JsonObject Arguments { get; init; }

    /// <summary>Why it is worth calling.</summary>
    public required string Reason { get; init; }
}
