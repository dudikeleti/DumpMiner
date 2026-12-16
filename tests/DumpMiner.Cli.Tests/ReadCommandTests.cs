// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Buffers.Binary;
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization.Metadata;
using DumpMiner.Analysis;
using DumpMiner.Cli;
using DumpMiner.Modules;
using static DumpMiner.Tests.Cli.CliRunner;

namespace DumpMiner.Tests.Cli;

/// <summary>Runs <c>read</c> on ranges the other commands give for a real dump of the corpus; skipped when there is none.</summary>
public sealed class ReadCommandTests : IDisposable
{
    private const string Case = "deadlock.net11.0";

    private readonly DirectoryInfo _folder = Directory.CreateTempSubdirectory("dumpminer-read-");

    public void Dispose() => _folder.Delete(recursive: true);

    [Fact]
    public void An_objects_bytes_are_those_of_every_unit_and_its_method_table_is_named()
    {
        string dump = CorpusDump(Case);
        string address = Read(AnalysisJsonContext.Default.ObjectListReport, "objects", dump, "--type", "System.Threading.Lock").Objects!.Items[0].Address;
        WhatIsReport lockObject = Read(AnalysisJsonContext.Default.WhatIsReport, "whatis", dump, address);

        MemoryReadReport bytes = Read(AnalysisJsonContext.Default.MemoryReadReport, "read", dump, address, "--length", "32");
        Assert.Equal((AnalysisStatus.Complete, 32, 32, 1, 2), (bytes.Status, bytes.Length, bytes.HeldBytes, bytes.UnitSize, bytes.Rows.Count));
        Assert.Equal((WhatIsKind.ObjectStart, address), (bytes.Meanings[0].Kind, bytes.Meanings[0].ObjectAddress));
        Assert.Null(bytes.Symbols);
        Assert.Empty(bytes.Unreadable);
        Assert.All(bytes.Rows, r => Assert.Equal((16, 16), (r.Values.Count, r.Text!.Length)));
        Assert.Equal([address, Hex(Address(address) + 16)], bytes.Rows.Select(r => r.Address));
        byte[] memory = [.. bytes.Rows.SelectMany(r => r.Values).Select(v => byte.Parse(v!, NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture))];

        // Each unit writes the same bytes, little-endian, in rows of 16 bytes.
        foreach ((string unit, int size) in (ReadOnlySpan<(string, int)>)[("words", 2), ("dwords", 4), ("qwords", 8)])
        {
            MemoryReadReport values = Read(AnalysisJsonContext.Default.MemoryReadReport, "read", dump, address, "--length", "32", "--unit", unit);
            Assert.Equal((size, 2), (values.UnitSize, values.Rows.Count));
            Assert.Equal(
                Enumerable.Range(0, 32 / size).Select(i => Little(memory.AsSpan(i * size, size)).ToString($"x{size * 2}", CultureInfo.InvariantCulture)),
                values.Rows.SelectMany(r => r.Values));
        }

        // As pointers, one a row: the object's first pointer is its method table.
        MemoryReadReport pointers = Read(AnalysisJsonContext.Default.MemoryReadReport, "read", dump, address, "--length", "32", "--unit", "pointers");
        Assert.Equal(4, pointers.Rows.Count);
        MemorySymbol table = Assert.Single(pointers.Symbols!, s => s.Value == lockObject.Meanings[0].MethodTable);
        Assert.Equal((WhatIsKind.MethodTable, "System.Threading.Lock", "method table of System.Threading.Lock"), (table.Meanings[0].Kind, table.Meanings[0].Type, table.Label));
        Assert.Equal(Address(table.Value), Address(pointers.Rows[0].Values[0]!));
    }

    [Fact]
    public void A_frames_stack_names_its_slots_the_code_it_returns_to_and_the_modules_it_calls()
    {
        string dump = CorpusDump(Case);
        // The main thread, which on Windows need not have managed ID 1.
        int main = Read(AnalysisJsonContext.Default.ThreadReport, "threads", dump).ThreadList.First(t => t.Roles.Contains(ThreadRole.Main)).ManagedThreadId!.Value;
        StackReport stack = Read(AnalysisJsonContext.Default.StackReport, "stack", dump, "--thread", main.ToString(CultureInfo.InvariantCulture));
        ThreadFrame[] frames = [.. stack.Frames!.Items.Where(f => f.Kind == FrameKind.Managed && Address(f.StackPointer) != 0)];
        string top = frames[0].StackPointer;
        // From the innermost managed frame to past the outermost, whose caller is the runtime's native code: the range
        // holds a return address into the runtime's module, whatever else the thread left on its stack.
        int length = checked((int)(Address(frames[^1].StackPointer) - Address(top))) + 512;

        MemoryReadReport report = Read(AnalysisJsonContext.Default.MemoryReadReport, "read", dump, top, "--length", length.ToString(CultureInfo.InvariantCulture), "--unit", "pointers");
        Assert.Equal((report.Length, WhatIsKind.Stack, main), (report.HeldBytes, report.Meanings[0].Kind, report.Meanings[0].Thread));

        // The return address of each caller frame within the range names the method the stack shows for it, as method
        // names the instruction.
        Dictionary<ulong, MemorySymbol> symbols = report.Symbols!.ToDictionary(s => Address(s.Value));
        ulong end = Address(top) + (ulong)length;
        ThreadFrame[] callers = [.. frames.Skip(1).Where(f => Address(f.StackPointer) < end && symbols.ContainsKey(Address(f.InstructionPointer)))];
        Assert.NotEmpty(callers);
        foreach (ThreadFrame caller in callers.Take(3))
        {
            WhatIsMeaning code = symbols[Address(caller.InstructionPointer)].Meanings[0];
            MethodReport method = Read(AnalysisJsonContext.Default.MethodReport, "method", dump, caller.InstructionPointer);
            Assert.Equal((WhatIsKind.NativeCode, method.Method!.MethodDesc), (code.Kind, code.Method?.MethodDesc));
            Assert.Equal(Address(caller.InstructionPointer) - Address(code.Start!), (ulong)code.Offset!.Value);
            Assert.EndsWith($"+0x{code.Offset:x}", symbols[Address(caller.InstructionPointer)].Label, StringComparison.Ordinal);
        }

        // A saved frame pointer is a slot of the thread's stack, after the stack pointer of its innermost frame.
        MemorySymbol slot = report.Symbols!.First(s => s.Meanings[0].Kind == WhatIsKind.Stack);
        Assert.Equal(main, slot.Meanings[0].Thread);
        Assert.StartsWith($"stack of thread {main}", slot.Label, StringComparison.Ordinal);

        // A return address into a native module, such as the runtime's, is an offset into its image, also on macOS, where
        // ClrMD measures an image by its header alone; one into the ahead-of-time compiled code of a .NET module is that
        // too, as modules lists the module.
        MemorySymbol native = report.Symbols!.First(s => s.Meanings[0] is { Kind: WhatIsKind.ModuleImage, Module: { } name } && name.Contains("coreclr", StringComparison.OrdinalIgnoreCase));
        Assert.Equal($"{native.Meanings[0].Module}+0x{native.Meanings[0].Offset:x}", native.Label);
        Assert.Equal(Address(native.Value) - Address(native.Meanings[0].Start!), (ulong)native.Meanings[0].Offset!.Value);
        DumpModule[] modules = [.. Read(AnalysisJsonContext.Default.ModuleReport, "modules", dump).Modules];
        WhatIsMeaning image = report.Symbols!.SelectMany(s => s.Meanings).First(m => m.Kind == WhatIsKind.ModuleImage && modules.Any(d => d.Name == m.Module));
        DumpModule module = modules.First(d => d.Name == image.Module);
        Assert.Equal(Address(module.ImageBase), Address(image.Start!));
        Assert.InRange(image.Offset!.Value, 0, module.SizeBytes - 1);
    }

    [Fact]
    public void Bytes_the_dump_does_not_hold_are_marked_never_zeros_and_saved_only_when_told_to_fill_them()
    {
        string dump = CorpusDump(Case);
        MemoryReadReport report = Read(AnalysisJsonContext.Default.MemoryReadReport, "read", dump, "0x1000", "--length", "20", "--unit", "dwords");

        Assert.Equal((20, 0), (report.Length, report.HeldBytes));
        Assert.All(report.Rows.SelectMany(r => r.Values), Assert.Null);
        Assert.Equal(["????????????????", "????"], report.Rows.Select(r => r.Text));
        MemoryGap gap = Assert.Single(report.Unreadable);
        Assert.Equal(("0x1000", 20), (gap.Start, gap.Length));
        Assert.Contains(gap.Reason, (MemoryGapReason[])[MemoryGapReason.NotMapped, MemoryGapReason.NotDescribed]);

        string file = Path.Combine(_folder.FullName, "range.bin");
        var (exitCode, json, _) = Run("read", dump, "0x1000", "--length", "20", "--save", file, "--json");
        Assert.Equal(CliApp.UsageError, exitCode);
        Assert.Equal(ErrorCode.InvalidArguments, JsonSerializer.Deserialize(json, AnalysisJsonContext.Default.ErrorReport)!.Error.Code);
        Assert.False(File.Exists(file));

        MemoryReadReport filled = Read(AnalysisJsonContext.Default.MemoryReadReport, "read", dump, "0x1000", "--length", "20", "--save", file, "--fill-unreadable");
        Assert.Equal((file, 20L, 20L), (filled.Saved!.Path, filled.Saved.Bytes, filled.Saved.FilledBytes));
        Assert.Equal(new byte[20], File.ReadAllBytes(file));
    }

    [Fact]
    public void A_saved_range_holds_exactly_the_bytes_read_and_never_replaces_a_file()
    {
        string dump = CorpusDump(Case);
        string address = Read(AnalysisJsonContext.Default.ObjectListReport, "objects", dump, "--type", "System.String").Objects!.Items[0].Address;
        string file = Path.Combine(_folder.FullName, "text.bin");

        MemoryReadReport report = Read(AnalysisJsonContext.Default.MemoryReadReport, "read", dump, address, "--length", "40", "--save", file);

        Assert.Equal((file, 40L, 0L), (report.Saved!.Path, report.Saved.Bytes, report.Saved.FilledBytes));
        Assert.Equal(report.Rows.SelectMany(r => r.Values).Select(v => byte.Parse(v!, NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture)), File.ReadAllBytes(file));
        var (exitCode, _, _) = Run("read", dump, address, "--length", "40", "--save", file, "--json");
        Assert.NotEqual(CliApp.Success, exitCode);
        Assert.Equal(40, new FileInfo(file).Length);
    }

    [Fact]
    public void A_length_is_rounded_up_to_whole_values_and_bounded()
    {
        string dump = CorpusDump(Case);
        string address = Read(AnalysisJsonContext.Default.ObjectListReport, "objects", dump, "--type", "System.String").Objects!.Items[0].Address;

        MemoryReadReport report = Read(AnalysisJsonContext.Default.MemoryReadReport, "read", dump, address, "--length", "5", "--unit", "dwords");
        Assert.Equal((8, 2), (report.Length, report.Rows.Single().Values.Count));
        Assert.Contains(report.Notes, n => n.StartsWith("The length was rounded up from 5 to 8 bytes", StringComparison.Ordinal));
        Assert.Equal(128, Read(AnalysisJsonContext.Default.MemoryReadReport, "read", dump, address).Length);
        Assert.Equal(MemoryReadReport.MaxLength, Read(AnalysisJsonContext.Default.MemoryReadReport, "read", dump, address, "--length", "65536", "--unit", "qwords").Length);

        foreach (string length in (string[])["0", "65537", "-1", "many"])
        {
            Assert.Equal(CliApp.UsageError, Run("read", dump, address, "--length", length, "--json").ExitCode);
        }
    }

    private static T Read<T>(JsonTypeInfo<T> type, params string[] args)
    {
        var (exitCode, json, error) = Run([.. args, "--json"]);
        Assert.True(exitCode == CliApp.Success, error);
        return JsonSerializer.Deserialize(json, type)!;
    }

    private static ulong Little(ReadOnlySpan<byte> bytes) => bytes.Length switch
    {
        2 => BinaryPrimitives.ReadUInt16LittleEndian(bytes),
        4 => BinaryPrimitives.ReadUInt32LittleEndian(bytes),
        _ => BinaryPrimitives.ReadUInt64LittleEndian(bytes),
    };

    private static ulong Address(string text) => Convert.ToUInt64(text, 16);

    private static string Hex(ulong value) => string.Create(CultureInfo.InvariantCulture, $"0x{value:x}");
}
