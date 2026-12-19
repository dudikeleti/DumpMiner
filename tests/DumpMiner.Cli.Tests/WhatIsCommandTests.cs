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
    public void Every_token_of_a_methods_IL_names_what_the_IL_shows()
    {
        string dump = CorpusDump(Case);
        Frame frame = Read(AnalysisJsonContext.Default.ThreadReport, "threads", dump).Groups.SelectMany(g => g.Frames).First(f => f.Name.EndsWith(".Ledger.Transfer", StringComparison.Ordinal));
        MethodIL il = Read(AnalysisJsonContext.Default.MethodReport, "method", dump, frame.InstructionPointer).IL!;

        // The local signature, with the locals the method's body declares and their bytes.
        WhatIsMeaning locals = First(dump, $"DumpMiner.Corpus.dll!{il.LocalSignature}");
        Assert.Equal((WhatIsMember.StandaloneSignature, il.LocalSignatureBytes), (locals.Member, locals.Blob));
        Assert.Equal(il.Locals, locals.Locals);
        Assert.StartsWith(".locals (", locals.Signature, StringComparison.Ordinal);

        // Each operand token names what IL assembly writes for the operand; a reference leads to its definition.
        List<WhatIsLink> definitions = [];
        foreach (ILInstruction instruction in il.Instructions.Where(static i => i.Token is not null && i.OpCode != "ldstr").DistinctBy(static i => i.Token))
        {
            WhatIsMeaning meaning = First(dump, $"DumpMiner.Corpus.dll!{instruction.Token}");
            Assert.Equal((WhatIsKind.MetadataToken, instruction.Token), (meaning.Kind, meaning.Token));
            Assert.Equal(instruction.Operand, meaning.Signature ?? meaning.Name);
            definitions.AddRange(meaning.Links!.Where(static l => l.Role == WhatIsLinkRole.Definition));
        }

        // A method of the runtime's library, which the program names through System.Runtime, which forwards its type.
        WhatIsLink library = Assert.Single(definitions.Where(static l => l.Value.StartsWith("System.Private.CoreLib.dll!0x06", StringComparison.Ordinal)).Take(1));
        WhatIsMeaning method = First(dump, library.Value);
        Assert.Equal((WhatIsMember.Method, library.Name), (method.Member, method.Name));
    }

    [Fact]
    public void A_string_literal_and_a_reference_through_a_forwarder_are_named()
    {
        string dump = CorpusDump(Case);
        WhatIsMeaning text = First(dump, "DumpMiner.Corpus.dll!0x70000001");
        Assert.Equal((WhatIsMember.UserString, false), (text.Member, string.IsNullOrEmpty(text.Text)));

        // A string token whose number is inside another string names nothing.
        WhatIsReport inside = Read(AnalysisJsonContext.Default.WhatIsReport, "whatis", dump, "DumpMiner.Corpus.dll!0x70000002");
        Assert.Empty(inside.Meanings);
        Assert.Contains(inside.Notes, n => n.StartsWith("DumpMiner.Corpus.dll has no 0x70000002", StringComparison.Ordinal));

        WhatIsMeaning reference = First(dump, "DumpMiner.Corpus.dll!0x23000001");
        Assert.Equal(WhatIsMember.AssemblyReference, reference.Member);
        Assert.StartsWith("System.Runtime, Version=", reference.Name, StringComparison.Ordinal);
        Assert.Contains("the process loaded System.Runtime.dll", reference.Description, StringComparison.Ordinal);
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
    public void The_header_word_in_front_of_an_object_is_the_objects_not_the_one_before()
    {
        string dump = CorpusDump(Case);
        ObjectListReport objects = Read(AnalysisJsonContext.Default.ObjectListReport, "objects", dump, "--type", "System.Threading.Lock");
        string address = objects.Objects!.Items[0].Address;
        ObjectReport report = Read(AnalysisJsonContext.Default.ObjectReport, "object", dump, address, "--offline");
        Assert.Equal(Hex(Address(address) - 8), report.Header!.Address);

        foreach (ulong before in (ulong[])[8, 4, 1])
        {
            WhatIsMeaning header = First(dump, Hex(Address(address) - before));
            Assert.Equal((WhatIsKind.InsideObject, address, -(long)before, null), (header.Kind, header.ObjectAddress, header.Offset, header.Field));
            Assert.StartsWith($"In the header word of the System.Threading.Lock at {address}", header.Description, StringComparison.Ordinal);
        }

        Assert.NotEqual(address, First(dump, Hex(Address(address) - 9)).ObjectAddress);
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

    [Fact]
    public void A_collectible_types_method_table_is_found_where_its_assembly_keeps_it()
    {
        // A collectible assembly has its own loader allocator, whose heaps hold its types' method tables apart from the
        // domain's: runtime finds the type, and whatis its method table in one of them.
        string dump = CorpusDump("type-layouts.net11.0");
        RuntimeType type = Read(AnalysisJsonContext.Default.RuntimeReport, "runtime", dump, "--type", "DumpMiner.Corpus.Scenarios.Layouts.CollectibleThing").Type!;
        Assert.True(type.Collectible);
        MethodTablePart flags = Assert.Single(type.Layout!.Parts, p => p.Kind == MethodTablePartKind.Flags);
        Assert.Equal(1, Assert.Single(flags.Bits!, b => b.Meaning == MethodTableBit.Collectible).Value);

        WhatIsReport report = Read(AnalysisJsonContext.Default.WhatIsReport, "whatis", dump, type.MethodTable);
        Assert.Equal((WhatIsKind.MethodTable, type.Name), (report.Meanings[0].Kind, report.Meanings[0].Type));
        WhatIsMeaning heap = Assert.Single(report.Meanings, m => m.Kind == WhatIsKind.LoaderHeap);
        Assert.Contains($"of collectible module {type.Module!.Address}", heap.Description, StringComparison.Ordinal);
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
