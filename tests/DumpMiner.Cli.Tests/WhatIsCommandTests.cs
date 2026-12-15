// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization.Metadata;
using DumpMiner.Analysis;
using DumpMiner.Cli;
using DumpMiner.Modules;
using static DumpMiner.Tests.Cli.CliRunner;

namespace DumpMiner.Tests.Cli;

/// <summary>Runs <c>whatis</c> on values the other commands give for a real dump of the corpus; skipped when there is none.</summary>
public sealed class WhatIsCommandTests
{
    private const string Case = "deadlock.net11.0";
    private const string Transfer = "DumpMiner.Corpus.Scenarios.Banking.Ledger.Transfer";

    [Fact]
    public void A_frames_code_address_and_its_method_descriptor_name_the_method()
    {
        string dump = CorpusDump(Case);
        Frame frame = Read(AnalysisJsonContext.Default.ThreadReport, "threads", dump).Groups.SelectMany(g => g.Frames).First(f => f.Name.EndsWith(".Ledger.Transfer", StringComparison.Ordinal));
        MethodReport method = Read(AnalysisJsonContext.Default.MethodReport, "method", dump, frame.InstructionPointer);

        WhatIsMeaning code = First(dump, frame.InstructionPointer);
        Assert.Equal((WhatIsKind.NativeCode, Transfer, method.Method!.MethodDesc), (code.Kind, code.Method?.Name, code.Method?.MethodDesc));
        Assert.Equal(Address(frame.InstructionPointer) - Address(code.Start!), (ulong)code.Offset!.Value);

        WhatIsMeaning described = First(dump, method.Method.MethodDesc!);
        Assert.Equal((WhatIsKind.MethodDesc, Transfer, "DumpMiner.Corpus.dll"), (described.Kind, described.Method?.Name, described.Module));

        // Its token, in its module or in every module that has one: the program's own module first.
        WhatIsMeaning token = First(dump, $"DumpMiner.Corpus.dll!{method.Method.MetadataToken}");
        Assert.Equal((WhatIsKind.MetadataToken, WhatIsMember.Method, Transfer, method.Method.MethodDesc), (token.Kind, token.Member, token.Name, token.Method?.MethodDesc));
        WhatIsReport everywhere = Read(AnalysisJsonContext.Default.WhatIsReport, "whatis", dump, method.Method.MetadataToken!);
        Assert.Equal("DumpMiner.Corpus.dll", everywhere.Meanings.First(m => m.Kind == WhatIsKind.MetadataToken).Module);
        Assert.All(everywhere.Meanings.Where(m => m.Kind == WhatIsKind.MetadataToken), m => Assert.Equal(method.Method.MetadataToken, m.Token));
    }

    [Fact]
    public void An_object_and_a_field_inside_it_name_the_object()
    {
        string dump = CorpusDump(Case);
        ObjectListReport objects = Read(AnalysisJsonContext.Default.ObjectListReport, "objects", dump, "--type", "System.Threading.Lock");
        string address = objects.Objects!.Items[0].Address;

        WhatIsMeaning start = First(dump, address);
        Assert.Equal((WhatIsKind.ObjectStart, "System.Threading.Lock", address), (start.Kind, start.Type, start.ObjectAddress));
        WhatIsMeaning inside = First(dump, Hex(Address(address) + 8));
        Assert.Equal((WhatIsKind.InsideObject, address, 8L), (inside.Kind, inside.ObjectAddress, inside.Offset));
        Assert.NotNull(inside.Field);

        WhatIsMeaning table = First(dump, start.MethodTable!);
        Assert.Equal((WhatIsKind.MethodTable, "System.Threading.Lock"), (table.Kind, table.Type));
    }

    [Fact]
    public void A_module_base_and_a_threads_record_are_found()
    {
        string dump = CorpusDump(Case);
        ModuleReport modules = Read(AnalysisJsonContext.Default.ModuleReport, "modules", dump);
        string imageBase = modules.Modules.First(m => m.Name == "DumpMiner.Corpus.dll").ImageBase;
        WhatIsMeaning image = Assert.Single(Read(AnalysisJsonContext.Default.WhatIsReport, "whatis", dump, imageBase).Meanings, m => m.Kind == WhatIsKind.ModuleImage);
        Assert.Equal(("DumpMiner.Corpus.dll", 0L), (image.Module, image.Offset));

        StackReport stack = Read(AnalysisJsonContext.Default.StackReport, "stack", dump, "--thread", "1");
        WhatIsMeaning thread = First(dump, stack.Thread!.Address!);
        Assert.Equal((WhatIsKind.Thread, 1), (thread.Kind, thread.Thread));
        // whatis places an address on a stack of Linux by the frames .NET walks, which native frames are not among.
        if (stack.Frames!.Items.FirstOrDefault(f => f.Kind != FrameKind.Native && Address(f.StackPointer) != 0)?.StackPointer is { } pointer)
        {
            Assert.Contains(Read(AnalysisJsonContext.Default.WhatIsReport, "whatis", dump, pointer).Meanings, m => m.Kind == WhatIsKind.Stack && m.Thread == 1);
        }
    }

    [Theory]
    [InlineData("App")]
    [InlineData("0xZZ")]
    [InlineData("NoSuchModule.dll!0x06000001")]
    [InlineData("DumpMiner.Corpus.dll!0x7f00")]
    public void A_value_that_is_no_address_or_token_is_refused(string value)
    {
        var (exitCode, json, _) = Run("whatis", CorpusDump(Case), value, "--json");

        Assert.Equal(CliApp.UsageError, exitCode);
        Assert.Equal(ErrorCode.InvalidArguments, JsonSerializer.Deserialize(json, AnalysisJsonContext.Default.ErrorReport)!.Error.Code);
    }

    private static WhatIsMeaning First(string dump, string value)
    {
        WhatIsReport report = Read(AnalysisJsonContext.Default.WhatIsReport, "whatis", dump, value);
        Assert.Equal((AnalysisStatus.Complete, null), (report.Status, report.ReasonCode));
        Assert.NotEmpty(report.Meanings);
        return report.Meanings[0];
    }

    private static T Read<T>(JsonTypeInfo<T> type, params string[] args)
    {
        var (exitCode, json, error) = Run([.. args, "--json"]);
        Assert.True(exitCode == CliApp.Success, error);
        return JsonSerializer.Deserialize(json, type)!;
    }

    private static ulong Address(string text) => Convert.ToUInt64(text, 16);

    private static string Hex(ulong value) => string.Create(CultureInfo.InvariantCulture, $"0x{value:x}");
}
