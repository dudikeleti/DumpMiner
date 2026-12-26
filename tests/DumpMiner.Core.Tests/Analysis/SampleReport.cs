// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using DumpMiner.Analysis;
using DumpMiner.Dumps;

namespace DumpMiner.Tests.Analysis;

/// <summary>A report that uses every part of the contract, for serialization and writer tests.</summary>
internal static class SampleReport
{
    /// <summary>The message given to <c>Environment.FailFast</c> in <see cref="WithFailFast"/>.</summary>
    public const string FailFastMessage = "Ledger out of balance after batch B-7.";

    private static readonly ThreadRef Worker = new() { ManagedThreadId = 4, OSThreadId = 1234 };
    private static readonly ThreadRef Other = new() { ManagedThreadId = 5, OSThreadId = 1235 };

    /// <summary>The stack of a static constructor's exception, as .NET keeps it.</summary>
    public static KeptStackText KeptStack { get; } = new()
    {
        Lines =
        [
            "at System.GC.AllocateUninitializedArray[T](Int32 length, Boolean pinned)",
            @"at Shop.Quotas.Read(String path) in C:\src\Shop\Quotas.cs:line 12",
            "at Shop.Quotas..cctor()",
        ],
        LineCount = 3,
        LineCountIsLowerBound = false,
        ThrownIn = "Shop.Quotas.Read",
    };

    private static readonly Frame[] Stack =
    [
        new() { Kind = FrameKind.Runtime, Name = "HelperMethodFrame", InstructionPointer = "0x0" },
        new() { Kind = FrameKind.Managed, Name = "System.Threading.Monitor.Enter", Module = "System.Private.CoreLib.dll", InstructionPointer = "0x7f00001000" },
        new() { Kind = FrameKind.Managed, Name = "Shop.Ledger.Transfer", Module = "Shop.dll", InstructionPointer = "0x7f00002000" },
    ];

    public static AnalysisReport Create() => new()
    {
        SchemaVersion = AnalysisReport.CurrentSchemaVersion,
        Tool = new ToolInfo { Name = "DumpMiner", Version = "2.0.0-test" },
        Dump = new DumpSummary(
            "/dumps/shop.dmp",
            DumpOS.Linux,
            "X64",
            [new RuntimeSummary(RuntimeKind.Core, "11.0.0", "11.0.26.53018", "/usr/share/dotnet/shared/Microsoft.NETCore.App/11.0.0/libcoreclr.so", new DacCandidate("/usr/share/dotnet/shared/Microsoft.NETCore.App/11.0.0/libmscordaccore.so", DacSource.RuntimeDirectory, DacVerification.BuildIdentity), [], 12, 1_048_576, 1, true, false, null, null)])
        {
            EntryAssembly = "Shop",
            ProgramFiles = new ProgramFiles("/srv/shop", Modules: 3, Readable: 1,
            [
                new("Shop.Ledger.dll", OtherBuildInFolder: true) { LoadedFromMemory = false, Count = 1 },
                new("Shop.Mail.dll", OtherBuildInFolder: false) { LoadedFromMemory = false, Count = 1 },
            ]),
        },
        Status = AnalysisStatus.Partial,
        Verdict = new Verdict { Kind = VerdictKind.Diagnosed, Text = "Threads 4 and 5 are deadlocked on two Shop.Account locks.", FindingIds = ["F1"] },
        Findings =
        [
            new Finding
            {
                Id = "F1",
                RuleId = "DM9001",
                Problem = "deadlock",
                Role = FindingRole.Cause,
                Severity = Severity.Critical,
                Confidence = Confidence.High,
                Message = new FindingMessage
                {
                    Text = "Threads 4 and 5 are deadlocked on two Shop.Account locks.",
                    Template = "Threads {0} are deadlocked on two {1} locks.",
                    Arguments = [new() { Text = "4 and 5", EvidenceId = "E1" }, new() { Text = "Shop.Account", EvidenceId = "E2" }],
                },
                Subjects = [Subject.Thread(4), Subject.Thread(5), Subject.Type("Shop.Account"), Subject.HeapObject(0x7f1000), Subject.Method("Shop.Ledger.Transfer"), Subject.Trace("4bf92f3577b34da6a3ce929d0e0e4736")],
                EvidenceIds = ["E1", "E2", "E7", "E8"],
                NotChecked = [],
            },
            new Finding
            {
                Id = "F2",
                RuleId = "DM9002",
                Problem = "memory-growth",
                Role = FindingRole.Contributing,
                Severity = Severity.Medium,
                Confidence = Confidence.Low,
                Doubt = "One dump cannot show whether the cache is meant to keep everything.",
                Message = new FindingMessage { Text = "Shop.Cache holds 64 MB.", Template = "{0} holds 64 MB.", Arguments = [new() { Text = "Shop.Cache" }] },
                Subjects = [Subject.Field("Shop.Cache.Items"), Subject.Module("Shop.dll")],
                EvidenceIds = ["E3", "E4", "E5", "E6"],
                NotChecked = [new NotCheckedProblem { Problem = "memory-leak", ReasonCode = NotCheckedReason.SearchLimit }],
            },
        ],
        Links = [new CausalLink { From = "F2", To = "F1", Relation = CausalRelation.ContributesTo }],
        Evidence = new OrderedDictionary<string, Evidence>
        {
            ["E1"] = new ThreadGroupEvidence { Title = "2 threads blocked in Monitor.Enter", StackSignature = "0123456789abcdef", Threads = [Worker, Other], Frames = Stack, FrameCount = 4096, FrameCountIsLowerBound = true },
            ["E2"] = new LockTableEvidence
            {
                Title = "2 locks held",
                Locks =
                [
                    new LockEntry { LockObject = new ObjectRef { Address = "0x7f1000", Type = "Shop.Account" }, Kind = LockKind.SyncBlock, Owner = Worker, Waiters = [Other] },
                    new LockEntry { LockObject = new ObjectRef { Address = "0x7f2000", Type = "Shop.Account" }, Kind = LockKind.ThreadingLock, Waiters = [] },
                ],
            },
            ["E3"] = new ObjectPathEvidence
            {
                Title = "Shop.Cache.Items keeps 64 arrays alive",
                Root = new PathRoot { Kind = RootKind.StaticField, Name = "Shop.Cache.Items" },
                Steps = [new PathStep { Address = "0x7f3000", Type = "System.Collections.Generic.List<byte[]>" }, new PathStep { Address = "0x7f4000", Type = "System.Byte[]", Field = "_items" }],
                Signature = "fedcba9876543210",
            },
            ["E4"] = new CounterEvidence { Title = "64 MB in Shop.Cache", Name = "retained-bytes", Value = 67_108_864, Unit = CounterUnit.Bytes },
            ["E5"] = new GcStateEvidence
            {
                Title = "Workstation GC, LOH 64 MB",
                IsServerGC = false,
                HeapCount = 1,
                Generations = [new GenerationSize { Generation = GcGeneration.Gen0, SizeBytes = 1024 }, new GenerationSize { Generation = GcGeneration.LargeObjectHeap, SizeBytes = 67_108_864 }],
            },
            ["E6"] = new ExceptionEvidence
            {
                Title = "System.InvalidOperationException on thread 4",
                Thread = Worker,
                Exception = new ExceptionDetail
                {
                    Address = "0x7f5000",
                    Type = "System.InvalidOperationException",
                    Message = "Cache is full.",
                    HResult = unchecked((int)0x80131509),
                    Frames = Stack,
                    FrameCount = Stack.Length,
                    FrameCountIsLowerBound = false,
                    FaultingValue = new FaultingValue
                    {
                        Missing = MissingValue.Null,
                        Expression = "quotas[\"images\"].Limit",
                        Method = "Shop.Cache.Add",
                        Source = new SourceLocation("/src/Shop/Cache.cs", 42, 21),
                        Sources =
                        [
                            new ValueSource { Kind = ValueSourceKind.Local, Name = "limit", Method = "Shop.Cache.Add" },
                            new ValueSource { Kind = ValueSourceKind.Field, Name = "Shop.Quota._limit", Property = "Limit", Holder = new ObjectRef { Address = "0x7f7000", Type = "Shop.Quota" } },
                        ],
                        From = null,
                        Basis = [FaultingValueBasis.Read, FaultingValueBasis.Instruction],
                        SetSince = false,
                    },
                    InnerException = new ExceptionDetail { Address = "0x7f6000", Type = "System.OutOfMemoryException", HResult = unchecked((int)0x8007000E), Frames = [], FrameCount = 0, FrameCountIsLowerBound = false, KeptStack = KeptStack },
                    InnerExceptionCount = 3,
                },
            },
            ["E7"] = new ActivityEvidence
            {
                Title = "Trace 4bf92f3577b34da6a3ce929d0e0e4736: the activity current on thread 4",
                TraceId = "4bf92f3577b34da6a3ce929d0e0e4736",
                SpanId = "00f067aa0ba902b7",
                ParentSpanId = "a3ce929d0e0e4736",
                OperationName = "Microsoft.AspNetCore.Hosting.HttpRequestIn",
                StartTime = new DateTimeOffset(2026, 12, 7, 5, 16, 51, TimeSpan.Zero).AddTicks(1_079_672),
                Thread = Worker,
            },
            ["E8"] = new AsyncCallsEvidence
            {
                Title = "2 calls of Shop.Checkout.PayAsync that wait forever for the task of a TaskCompletionSource that nothing but hung calls can reach",
                Method = "Shop.Checkout.PayAsync",
                Count = 2,
                Calls =
                [
                    new AsyncCall
                    {
                        Call = new ObjectRef { Address = "0x7f7000", Type = "System.Runtime.CompilerServices.AsyncTaskMethodBuilder<System.Int32>+AsyncStateMachineBox<Shop.Checkout+<PayAsync>d__4>" },
                        Awaits = new ObjectRef { Address = "0x7f8000", Type = "System.Threading.Tasks.Task<System.Int32>" },
                        WaitsAt = new AwaitPoint { State = 0, IlOffset = 0x2a, Source = new SourceLocation("/src/Shop/Checkout.cs", 41, 13), SourceNote = null },
                    },
                    new AsyncCall
                    {
                        Call = new ObjectRef { Address = "0x7f9000", Type = "System.Runtime.CompilerServices.AsyncTaskMethodBuilder<System.Int32>+AsyncStateMachineBox<Shop.Checkout+<PayAsync>d__4>" },
                        Awaits = new ObjectRef { Address = "0x7f8000", Type = "System.Threading.Tasks.Task<System.Int32>" },
                        WaitsAt = null,
                    },
                ],
            },
        },
        Rules =
        [
            Run("DM9001", "deadlock", RuleCost.Stacks, RuleOutcome.Found, findingIds: ["F1"]),
            Run("DM9002", "memory-growth", RuleCost.Heap, RuleOutcome.Found, findingIds: ["F2"]),
            Run("DM9003", "blocked-finalizer", RuleCost.Stacks, RuleOutcome.RuledOut, "The finalizer thread is idle.", evidenceIds: ["E1"], subjects: [Subject.Thread(2)]),
            Run("DM9004", "large-object-cache", RuleCost.Heap, RuleOutcome.NotApplicable, "The process has no cache type."),
            Run("DM9005", "sync-over-async", RuleCost.Stacks, RuleOutcome.Failed, "InvalidOperationException: the stack could not be read."),
            Run("DM9006", "event-handler-leak", RuleCost.Heap, RuleOutcome.Skipped, "Excluded by the cost limit.", reason: OutcomeReason.CostLimit),
            Run("DM9007", "lock-contention", RuleCost.Heap, RuleOutcome.Cancelled, "The analysis was cancelled."),
            Run("DM9008", "duplicate-strings", RuleCost.Heap, RuleOutcome.Inconclusive, "The dump lacks the contents of some objects.", reason: OutcomeReason.HeapContentsPartial),
        ],
        Timing = new AnalysisTiming { OpenMs = 120.5, FirstFindingMs = 130.25, FirstVerdictMs = 131, TotalMs = 480.125, RuleMs = new Dictionary<string, double> { ["DM9001"] = 9.5, ["DM9002"] = 210.25, ["DM9003"] = 0.5, ["DM9004"] = 0.125, ["DM9005"] = 3 } },
    };

    /// <summary>
    /// The sample with a fatal error whose finding and verdict quote the message given to <c>Environment.FailFast</c>,
    /// <see cref="FailFastMessage"/>: finding F3 of rule DM9009, which cites evidence E9.
    /// </summary>
    public static AnalysisReport WithFailFast()
    {
        AnalysisReport sample = Create();
        const string template = "Thread {0} ended the process: {1} called Environment.FailFast with the message \"{2}\".";
        string text = $"Thread 4 ended the process: Shop.Ledger.Post called Environment.FailFast with the message \"{FailFastMessage}\".";
        var finding = new Finding
        {
            Id = "F3",
            RuleId = "DM9009",
            Problem = "fatal-error",
            Role = FindingRole.Cause,
            Severity = Severity.Critical,
            Confidence = Confidence.High,
            Message = new FindingMessage
            {
                Text = text,
                Template = template,
                Arguments = [new() { Text = "4", EvidenceId = "E9" }, new() { Text = "Shop.Ledger.Post", EvidenceId = "E9" }, new() { Text = FailFastMessage, EvidenceId = "E9" }],
            },
            Subjects = [Subject.Thread(4), Subject.Method("Shop.Ledger.Post")],
            EvidenceIds = ["E9"],
            NotChecked = [],
        };
        return sample with
        {
            Verdict = new Verdict { Kind = VerdictKind.Diagnosed, Text = text, FindingIds = ["F3"] },
            Findings = [.. sample.Findings, finding],
            Evidence = new OrderedDictionary<string, Evidence>(sample.Evidence)
            {
                ["E9"] = new FatalErrorEvidence
                {
                    Title = "Environment.FailFast on thread 4",
                    Error = FatalErrorKind.FailFast,
                    Thread = Worker,
                    OSThreadId = Worker.OSThreadId,
                    Recursion = [],
                    Message = FailFastMessage,
                    Caller = new MethodRef { Name = "Shop.Ledger.Post", Module = "Shop.dll" },
                },
            },
            Rules = [.. sample.Rules, Run("DM9009", "fatal-error", RuleCost.Stacks, RuleOutcome.Found, findingIds: ["F3"])],
        };
    }

    /// <summary>The report with a finding and a verdict that name what was null in the exception of <c>E6</c>, whose expression holds a string literal.</summary>
    public static AnalysisReport WithMissingValue()
    {
        AnalysisReport sample = Create();
        string expression = ((ExceptionEvidence)sample.Evidence["E6"]).Exception.FaultingValue!.Expression;
        string text = $"Thread 4 was throwing System.InvalidOperationException: {expression} was null.";
        var finding = new Finding
        {
            Id = "F3",
            RuleId = "DM9010",
            Problem = "exception-in-flight",
            Role = FindingRole.Cause,
            Severity = Severity.High,
            Confidence = Confidence.Medium,
            Message = new FindingMessage
            {
                Text = text,
                Template = "Thread {0} was throwing {1}: {2} was null.",
                Arguments = [new() { Text = "4", EvidenceId = "E6" }, new() { Text = "System.InvalidOperationException", EvidenceId = "E6" }, new() { Text = expression, EvidenceId = "E6" }],
            },
            Subjects = [Subject.Thread(4)],
            EvidenceIds = ["E6"],
            NotChecked = [],
        };
        return sample with { Verdict = new Verdict { Kind = VerdictKind.Diagnosed, Text = text, FindingIds = ["F3"] }, Findings = [.. sample.Findings, finding] };
    }

    /// <summary>
    /// The report with a finding that says how the object without a value in the exception of <c>E6</c> compares with the
    /// others of its type: F3 of rule DM9011, which cites evidence E9. The objects share <see cref="SharedText"/>.
    /// </summary>
    public static AnalysisReport WithComparison()
    {
        AnalysisReport sample = Create();
        const string text = "Of the 420 live Shop.Account objects, 3 have null in Owner, and Source is the same in all 3 of them, and in 5 of the others.";
        var finding = new Finding
        {
            Id = "F3",
            RuleId = "DM9011",
            Problem = "missing-value",
            Role = FindingRole.Info,
            Severity = Severity.Info,
            Confidence = Confidence.High,
            Message = new FindingMessage
            {
                Text = text,
                Template = "Of the {0} live {1} objects, {2} have null in {3}, and {5} is the same in {4} of them, and in {6} of the others.",
                Arguments = [.. ((string[])["420", "Shop.Account", "3", "Owner", "all 3", "Source", "5"]).Select(static a => new MessageArgument { Text = a, EvidenceId = "E9" })],
            },
            Subjects = [Subject.Field("Shop.Account.Owner"), Subject.Type("Shop.Account")],
            EvidenceIds = ["E9", "E6"],
            NotChecked = [],
        };
        return sample with
        {
            Findings = [.. sample.Findings, finding],
            Evidence = new OrderedDictionary<string, Evidence>(sample.Evidence) { ["E9"] = Comparison },
            Rules = [.. sample.Rules, Run("DM9011", "missing-value", RuleCost.Heap, RuleOutcome.Found, findingIds: ["F3"])],
        };
    }

    /// <summary>
    /// The report with a finding that lists the code that sets and uses the field that had no value in the exception of
    /// <c>E6</c>: F3 of rule DM9012, which cites evidence E9. An expression of the code quotes <see cref="QuotedText"/>.
    /// </summary>
    public static AnalysisReport WithUsage()
    {
        AnalysisReport sample = Create();
        var finding = new Finding
        {
            Id = "F3",
            RuleId = "DM9012",
            Problem = "missing-value",
            Role = FindingRole.Info,
            Severity = Severity.Info,
            Confidence = Confidence.High,
            Message = new FindingMessage
            {
                Text = "Shop.Account.Owner is set to null in Shop.Ledger.Release. It is also used in 14 other places without a check for null there.",
                Template = "{0} is set to null in {1}. It is also used in {2} without a check for null there.",
                Arguments = [.. ((string[])["Shop.Account.Owner", "Shop.Ledger.Release", "14 other places"]).Select(static a => new MessageArgument { Text = a, EvidenceId = "E9" })],
            },
            Subjects = [Subject.Field("Shop.Account.Owner")],
            EvidenceIds = ["E9", "E6"],
            NotChecked = [],
        };
        return sample with
        {
            Findings = [.. sample.Findings, finding],
            Evidence = new OrderedDictionary<string, Evidence>(sample.Evidence) { ["E9"] = new MemberUsageEvidence { Title = "Code that sets and uses Shop.Account.Owner", Usage = Usage } },
            Rules = [.. sample.Rules, Run("DM9012", "missing-value", RuleCost.Stacks, RuleOutcome.Found, findingIds: ["F3"])],
        };
    }

    /// <summary>A text in the code of <see cref="Usage"/>.</summary>
    public const string QuotedText = "acting owner";

    /// <summary>A place of each kind in the code, of which the last expression quotes a text.</summary>
    public static MemberUsage Usage { get; } = new()
    {
        Member = "Shop.Account.Owner",
        Kind = MemberKind.Field,
        Parameters = null,
        Module = "Shop.dll",
        MetadataToken = "0x04000012",
        Type = "Shop.Customer",
        Missing = MissingValue.Null,
        Sets = new MemberSets(
            Total: 2,
            CountClearing: 1,
            Skip: 0,
            Truncated: false,
            [
                new MemberSet { Method = "Shop.Ledger.Release", Module = "Shop.dll", MetadataToken = "0x06000021", ILOffset = 9, Source = new SourceLocation("/src/Shop/Ledger.cs", 88, 13), Expression = "null", Clears = true, InConstructor = false, Parameter = null },
                new MemberSet { Method = "Shop.Account.Account", Module = "Shop.dll", MetadataToken = "0x06000007", ILOffset = 8, Source = new SourceLocation("/src/Shop/Account.cs", 14, 9), Expression = "owner", Clears = false, InConstructor = true, Parameter = "owner" },
            ]),
        Creations = new MemberCreations(
            Total: 1,
            Skip: 0,
            Truncated: false,
            [new MemberCreation { Method = "Shop.Import.Read", Module = "Shop.Import.dll", MetadataToken = "0x06000003", ILOffset = 26, Source = null, Type = "Shop.Account", Sometimes = true }]),
        Uses = new MemberUses(
            Total: 14,
            Skip: 0,
            Truncated: true,
            [
                new MemberUse { Method = "Shop.Mail.Greet", Module = "Shop.dll", MetadataToken = "0x06000031", ILOffset = 6, Source = new SourceLocation("/src/Shop/Mail.cs", 23, 27), Expression = "account.Owner", Kind = MemberUseKind.Dereferenced, Target = "Shop.Customer.Name" },
                new MemberUse { Method = "Shop.Mail.Remind", Module = "Shop.dll", MetadataToken = "0x06000032", ILOffset = 17, Source = new SourceLocation("/src/Shop/Mail.cs", 31, 9), Expression = $"accounts[\"{QuotedText}\"].Owner", Kind = MemberUseKind.Passed, Target = "Shop.Mail.Send" },
            ]),
        CountReaders = 17,
        NotFollowed = ["Shop.Rules.Evaluate"],
        CountModules = 6,
        ModulesNotRead = ["Shop.Plugins.dll"],
    };

    /// <summary>The text that the objects of <see cref="Comparison"/> share.</summary>
    public const string SharedText = "import of 14 March";

    /// <summary>A comparison with a trait of each kind of value that is withheld, or is not.</summary>
    public static ValueComparisonEvidence Comparison { get; } = new()
    {
        Title = "3 of 420 live Shop.Account objects have null in Owner",
        Missing = MissingValue.Null,
        Field = "Shop.Account.Owner",
        Type = "Shop.Account",
        Compared = ComparedGroup.Type,
        Count = 420,
        CountMissing = 3,
        CountNotRead = 0,
        Used = [new ObjectRef { Address = "0x7f1000", Type = "Shop.Account" }],
        Traits =
        [
            new SharedTrait { Kind = TraitKind.Value, Field = "Source", Value = new HeapQueryValue { Kind = QueryValueKind.Text, Text = SharedText }, Count = 3, CountOfOthers = 5, Used = true },
            new SharedTrait { Kind = TraitKind.Value, Field = "State", Value = new HeapQueryValue { Kind = QueryValueKind.Integer, Text = "4", Member = "Frozen" }, Count = 3, CountOfOthers = 12, Used = true },
            new SharedTrait { Kind = TraitKind.Empty, Field = "Entries", Value = null, Count = 3, CountOfOthers = 31, Used = false },
        ],
        NoTraits = null,
        Query = new HeapQuery
        {
            From = new HeapQuerySource { Type = "Shop.Account" },
            Where = [new HeapQueryCondition { Field = "Owner", Op = QueryOperator.Eq, Value = QueryLiteral.Null }],
            Show = ["Source", "State", "Entries"],
        },
    };

    private static RuleRun Run(
        string id,
        string problem,
        RuleCost cost,
        RuleOutcome outcome,
        string? message = null,
        string[]? findingIds = null,
        string[]? evidenceIds = null,
        Subject[]? subjects = null,
        OutcomeReason? reason = null) => new()
        {
            RuleId = id,
            Title = $"Rule {id}",
            Problem = problem,
            Cost = cost,
            HelpUri = new Uri($"https://example.com/rules/{id}"),
            Outcome = outcome,
            Message = message,
            ReasonCode = reason,
            FindingIds = findingIds ?? [],
            EvidenceIds = evidenceIds ?? [],
            Subjects = subjects ?? [],
        };

    /// <summary>
    /// A report of <paramref name="findings"/> findings, each of <paramref name="threadsEach"/> threads that threw an exception,
    /// with an exception as the evidence for each thread.
    /// </summary>
    public static AnalysisReport WithManyThrown(int findings, int threadsEach)
    {
        AnalysisReport sample = Create();
        Evidence thrown = sample.Evidence["E6"];
        Finding[] all =
        [
            .. Enumerable.Range(0, findings).Select(i => sample.Findings[0] with
            {
                Id = $"F{i + 1}",
                Message = new FindingMessage { Text = $"Threads were throwing in place {i}.", Template = $"Threads were throwing in place {i}.", Arguments = [] },
                Subjects = [.. Enumerable.Range(0, threadsEach).Select(t => Subject.Thread((i * threadsEach) + t + 1))],
                EvidenceIds = [.. Enumerable.Range(0, threadsEach).Select(t => $"E{(i * threadsEach) + t + 1}")],
            }),
        ];
        return sample with
        {
            Findings = all,
            Links = [],
            Evidence = all.SelectMany(static f => f.EvidenceIds).ToDictionary(static id => id, _ => thrown),
            Rules = [sample.Rules[0] with { FindingIds = [.. all.Select(static f => f.Id)], EvidenceIds = [] }],
        };
    }
}
