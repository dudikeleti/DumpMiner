// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using DumpMiner.Analysis;
using DumpMiner.Dumps;
using DumpMiner.Serialization;

namespace DumpMiner.Tests.Analysis;

public sealed class TolerantReadingTests
{
    private const string Later = "added-in-a-later-version";

    // Reviewed list: an enum is open when a later minor version may add values to it (docs/analysis-report.md#versioning).
    private static readonly string[] Open =
    [
        nameof(AsyncFrameKind), nameof(AsyncTaskStatus), nameof(AsyncWaitKind), nameof(AsyncWaitVerdict), nameof(CausalRelation), nameof(CodeItemKind), nameof(CodeLinkKind), nameof(CodeRegionKind), nameof(CodeSource), nameof(CodeTier), nameof(ComparedContent), nameof(ComparedGroup), nameof(CounterUnit), nameof(CrashRecordSource),
        nameof(DacSource), nameof(DacVerification), nameof(DelegateMethodNote), nameof(DowngradeCode), nameof(DumpOS), nameof(ErrorCode), nameof(ExceptionClauseKind), nameof(ExplanationStatus), nameof(FatalErrorKind), nameof(FaultAccess), nameof(FaultAddressKind), nameof(FaultAddressSource), nameof(FaultingValueBasis), nameof(FinalizationQueuePart), nameof(FrameKind), nameof(FrameRootsNote), nameof(FrameVariablesNote),
        nameof(GCHandleKind), nameof(HeaderContent), nameof(HeaderWordLayout), nameof(HeapCorruptionKind), nameof(ILProblemEffect), nameof(ILToNativeKind), nameof(IlOffsetNote), nameof(DumpMiner.Modules.ImagePart), nameof(InvestigationStatus), nameof(LayoutPartKind), nameof(LoaderHeapKind), nameof(LocalAssemblyFolder), nameof(LockKind), nameof(LockStorage),
        nameof(MemberKind), nameof(MemberUseKind), nameof(DumpMiner.Memory.MemoryCategory), nameof(MemoryGapReason), nameof(DumpMiner.Memory.MemoryMapKind), nameof(MemoryUnit), nameof(MetadataChange), nameof(MetadataTypeKind), nameof(MethodBodyFormat), nameof(MethodCompilation), nameof(MethodFoundBy), nameof(MethodILOrigin), nameof(MethodTableBit), nameof(MethodTableCategory), nameof(MethodTableFormat), nameof(MethodTablePartKind), nameof(MissingValue), nameof(ModelProvider),
        nameof(DumpMiner.Modules.ModuleFileSource), nameof(NativeCodeMaker), nameof(NativeFrameSource), nameof(NativeFramesNote), nameof(DumpMiner.Modules.NativeLibraryFormat), nameof(NativeSymbolSource), nameof(NoTraitsReason), nameof(NotCheckedReason), nameof(DumpMiner.Diff.NotComparedReason), nameof(ObjectGeneration), nameof(ObjectValueKind), nameof(OomFailure), nameof(OomReason), nameof(OperandAccess), nameof(OutcomeReason),
        nameof(PlaceKind), nameof(ProgramAssemblySource), nameof(QueryOperator), nameof(QueryParameterKind), nameof(QueryValueKind), nameof(RecursionSource), nameof(ReferenceKind), nameof(RejectionCode), nameof(RerunOutcome), nameof(RootKind), nameof(RuntimeDomainKind), nameof(RuntimeKind), nameof(RuntimeOpenError),
        nameof(SandboxKind), nameof(SavedContent), nameof(SavedContextSource), nameof(SegmentKind), nameof(SlotCode), nameof(SourceNote), nameof(StackRootsNote), nameof(StackThreadNote), nameof(StringCharsState), nameof(StructNote), nameof(StructSizeNote), nameof(StructSizeSource), nameof(SubjectKind), nameof(SyncBlockSource), nameof(TaskStateBit), nameof(ThreadApartment), nameof(ThreadGcMode), nameof(ThreadPoolKind), nameof(ThreadPoolThreadRole), nameof(ThreadRole), nameof(ThreadStateBit), nameof(TimerKind), nameof(TimerListKind), nameof(TraitKind), nameof(DumpMiner.Diff.Trend), nameof(UnwindNote), nameof(ValueSourceKind), nameof(WhatIsKind), nameof(WhatIsLinkRole), nameof(WhatIsMember), nameof(WorkItemKind), nameof(WorkQueueKind),
    ];

    private static IEnumerable<Type> ContractEnums => typeof(AnalysisReport).Assembly.GetTypes()
        .Where(t => t.IsEnum && t.GetCustomAttributes(typeof(JsonConverterAttribute), false).Length > 0);

    public static TheoryData<string> OpenEnumNames => [.. Open];

    [Fact]
    public void Open_enums_are_the_reviewed_list_and_closed_ones_have_no_unknown_member()
    {
        Assert.Equal(Open, ContractEnums.Where(OpenEnums.IsOpen).Select(t => t.Name).Order(StringComparer.Ordinal));
        Assert.All(ContractEnums.Where(t => !OpenEnums.IsOpen(t)), t => Assert.DoesNotContain(OpenEnums.UnknownMember, Enum.GetNames(t)));
    }

    [Theory]
    [MemberData(nameof(OpenEnumNames))]
    public void An_open_enum_reads_known_values_as_published_and_any_other_string_as_unknown(string name)
    {
        Type type = ContractEnums.Single(t => t.Name == name);
        object unknown = Enum.Parse(type, OpenEnums.UnknownMember);

        foreach (object value in Enum.GetValues(type).Cast<object>().Where(v => !v.Equals(unknown)))
        {
            string json = JsonSerializer.Serialize(value, type, AnalysisJsonContext.Default.Options);
            Assert.Equal(value, JsonSerializer.Deserialize(json, type, AnalysisJsonContext.Tolerant));
            Assert.Equal(json, JsonSerializer.Serialize(value, type, AnalysisJsonContext.Checked));
        }

        Assert.Equal(unknown, JsonSerializer.Deserialize($"\"{Later}\"", type, AnalysisJsonContext.Tolerant));
        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize($"\"{Later}\"", type, AnalysisJsonContext.Default.Options));
        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize("1", type, AnalysisJsonContext.Tolerant));
        Assert.Throws<JsonException>(() => JsonSerializer.Serialize(unknown, type, AnalysisJsonContext.Checked));
    }

    [Fact]
    public void A_report_of_a_later_version_reads_with_unknown_values_and_keeps_everything_else()
    {
        AnalysisReport original = SampleReport.Create();
        JsonNode json = JsonNode.Parse(JsonSerializer.Serialize(original, AnalysisJsonContext.Default.AnalysisReport))!;
        json["laterProperty"] = new JsonObject { ["anything"] = 1 };
        json["dump"]!["os"] = Later;
        json["findings"]![0]!["subjects"]![0]!["kind"] = Later;
        json["findings"]![1]!["notChecked"]![0]!["reasonCode"] = Later;
        json["links"]![0]!["relation"] = Later;
        json["rules"]![7]!["reasonCode"] = Later;
        json["evidence"]!["E2"]!["locks"]![0]!["kind"] = Later;
        json["evidence"]!["E3"]!["laterProperty"] = "ignored";
        json["evidence"]!["E4"] = new JsonObject { ["title"] = "A later kind of evidence", ["kind"] = Later, ["data"] = new JsonArray(1, 2) };

        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize(json.ToJsonString(), AnalysisJsonContext.Default.AnalysisReport));
        var report = JsonSerializer.Deserialize<AnalysisReport>(json.ToJsonString(), AnalysisJsonContext.Tolerant)!;

        Assert.Equal(DumpOS.Unknown, report.Dump.OS);
        Assert.Equal(SubjectKind.Unknown, report.Findings[0].Subjects[0].Kind);
        Assert.Equal(original.Findings[0].Subjects[0].Id, report.Findings[0].Subjects[0].Id);
        Assert.Equal(NotCheckedReason.Unknown, report.Findings[1].NotChecked[0].ReasonCode);
        Assert.Equal(CausalRelation.Unknown, report.Links[0].Relation);
        Assert.Equal(OutcomeReason.Unknown, report.Rules[7].ReasonCode);
        Assert.Equal(LockKind.Unknown, Assert.IsType<LockTableEvidence>(report.Evidence["E2"]).Locks[0].Kind);
        Assert.Equal(new UnknownEvidence { Kind = Later, Title = "A later kind of evidence" }, report.Evidence["E4"]);
        Assert.Equal(original.Evidence.Keys, report.Evidence.Keys);
        foreach (string id in (string[])["E1", "E3", "E5", "E6"])
        {
            Assert.Equal(Write(original.Evidence[id]), Write(report.Evidence[id]));
        }

        Assert.Equal(Write(original.Findings[1] with { NotChecked = [] }), Write(report.Findings[1] with { NotChecked = [] }));
    }

    [Theory]
    [InlineData("""{"title":"no kind"}""")]
    [InlineData("""{"kind":"counter"}""")]
    [InlineData("""{"kind":"added-in-a-later-version"}""")]
    [InlineData("""{"kind":7,"title":"numeric kind"}""")]
    [InlineData("""[]""")]
    public void Evidence_still_needs_its_kind_and_title(string evidence)
    {
        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize<Evidence>(evidence, AnalysisJsonContext.Tolerant));
    }

    [Fact]
    public void Values_that_only_reading_produces_are_never_written()
    {
        var unknownEvidence = new UnknownEvidence { Kind = Later, Title = "t" };

        Assert.Throws<NotSupportedException>(() => JsonSerializer.Serialize<Evidence>(unknownEvidence, AnalysisJsonContext.Default.Evidence));
        Assert.Throws<NotSupportedException>(() => JsonSerializer.Serialize(SampleReport.Create(), AnalysisJsonContext.Tolerant));
        Assert.Throws<JsonException>(() => JsonSerializer.Serialize(Subject.Thread(4) with { Kind = SubjectKind.Unknown }, AnalysisJsonContext.Checked));
    }

    private static string Write<T>(T value) => JsonSerializer.Serialize(value, AnalysisJsonContext.Default.Options);
}
