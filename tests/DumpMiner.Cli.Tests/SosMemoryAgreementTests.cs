// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Globalization;
using System.Text.RegularExpressions;
using DumpMiner.Analysis;
using DumpMiner.Modules;

namespace DumpMiner.Tests.Cli;

/// <summary>
/// The values <c>read</c> prints are those SOS's <c>db</c>, <c>dw</c>, <c>dd</c>, <c>dq</c> and <c>dp</c> print for
/// each corpus dump of .NET, and the native code and module images it names its pointers after are those
/// <c>ip2md</c> and <c>lm</c> print.
/// </summary>
public sealed partial class SosAgreementTests
{
    // How SOS prints each unit, and how many bytes it reads of each value.
    private static readonly (MemoryUnit Unit, string Command, int Size)[] SosUnits =
    [
        (MemoryUnit.Bytes, "db", 1),
        (MemoryUnit.Words, "dw", 2),
        (MemoryUnit.Dwords, "dd", 4),
        (MemoryUnit.Qwords, "dq", 8),
        (MemoryUnit.Pointers, "dp", 8),
    ];

    [Theory]
    [MemberData(nameof(Cases))]
    public void Memory_is_read_as_sos_reads_it(string id)
    {
        (string sos, string dump, _, string runtimeDirectory) = SosCase(id);

        // A string from its header on, the main thread's stack from its innermost .NET method, and the start of a .NET module.
        // Frames before that can be on another stack, where the thread handles its crash. Where no .NET method is found on the
        // main thread, as can be with damaged-reference, another stands in for it.
        string text = Read(AnalysisJsonContext.Default.ObjectListReport, "objects", dump, "--offline", "--type", "System.String").Objects!.Items[0].Address;
        (string stackPointer, string? stackBase) = Read(AnalysisJsonContext.Default.ThreadReport, "threads", dump, "--offline").ThreadList
            .Where(t => t.ManagedThreadId is not null)
            .OrderByDescending(t => t.Roles.Contains(ThreadRole.Main))
            .Select(t => (Frames: Read(AnalysisJsonContext.Default.StackReport, "stack", dump, "--offline", "--thread", t.ManagedThreadId!.Value.ToString(CultureInfo.InvariantCulture)).Frames!.Items, t.StackBase))
            .Where(t => t.Frames.Any(f => f.Kind == FrameKind.Managed))
            .Select(t => (t.Frames.First(f => f.Kind == FrameKind.Managed).StackPointer, t.StackBase))
            .First();
        DumpModule[] modules = [.. Read(AnalysisJsonContext.Default.ModuleReport, "modules", dump, "--offline").Modules];
        string module = modules.First(m => m.Name == "System.Private.CoreLib.dll").ImageBase;
        (string Address, int Length)[] ranges = [(Hex(Address(text) - 8), 72), (stackPointer, 4096), (module, 64)];

        // The stack ends at its base where the dump records it (Windows), which can be closer to the innermost frame
        // than the length read; the dump holds the stack up to there.
        int[] held = [72, stackBase is null ? 4096 : (int)Math.Min(4096UL, Address(stackBase) - Address(stackPointer)), 64];

        MemoryReadReport[][] reports = [.. ranges.Select(r => SosUnits.Select(u => Read(AnalysisJsonContext.Default.MemoryReadReport, "read", dump, "--offline", r.Address, "--length", r.Length.ToString(CultureInfo.InvariantCulture), "--unit", AnalysisJsonContext.Wire(u.Unit))).ToArray())];
        MemorySymbol[] symbols = reports[1][^1].Symbols!.ToArray();
        MemorySymbol[] code = [.. symbols.Where(s => s.Meanings[0] is { Kind: WhatIsKind.NativeCode, Offset: not null }).Take(3)];
        WhatIsMeaning[] images = [.. symbols.SelectMany(s => s.Meanings.Where(m => m.Kind == WhatIsKind.ModuleImage).Take(1)).DistinctBy(m => m.Module).Take(3)];
        string[] outputs = Sos(sos, dump, runtimeDirectory, [
            .. ranges.SelectMany(r => SosUnits.Select(u => $"{u.Command} -c {r.Length / u.Size} {r.Address}")),
            .. code.Select(s => $"ip2md {s.Value}"),
            "lm",
        ]);

        for (int r = 0; r < ranges.Length; r++)
        {
            for (int u = 0; u < SosUnits.Length; u++)
            {
                MemoryReadReport report = reports[r][u];
                (ulong Address, string Value)[] printed = [.. SosValues(outputs[(r * SosUnits.Length) + u], SosUnits[u].Size)];
                (ulong Address, string? Value)[] read = [.. report.Rows.SelectMany(row => row.Values.Select((v, i) => (Address(row.Address) + (ulong)(i * report.UnitSize), v)))];
                Assert.Equal(printed.Select(p => p.Address), read.Select(v => v.Address));

                // Bytes SOS cannot read either are never values; SOS reads the module files for the pages of their
                // images a heap dump leaves out, where read says the dump does not hold them.
                Assert.Equal(printed.Where((_, i) => read[i].Value is not null), read.Where(v => v.Value is not null).Select(v => (v.Address, v.Value!)));
                Assert.All(printed.Select((p, i) => (p.Value, Read: read[i].Value)).Where(p => p.Value.Contains('?', StringComparison.Ordinal)), p => Assert.Null(p.Read));
                Assert.True(r == 2 || report.HeldBytes == held[r], $"The dump holds {report.HeldBytes} of {report.Length} bytes at {ranges[r].Address}, not {held[r]}.");
            }
        }

        // A return address names the method and descriptor ip2md names, and an address in a module's image an offset
        // into the image lm lists there: the module's file as the process mapped it, or for a .NET module the image the
        // runtime laid out to run, which modules lists.
        Assert.NotEmpty(code);
        for (int i = 0; i < code.Length; i++)
        {
            string output = outputs[(ranges.Length * SosUnits.Length) + i];
            Assert.Equal(Address(SosField(output, "MethodDesc")), Address(code[i].Meanings[0].Method!.MethodDesc!));
        }

        (ulong Base, ulong Size, string Name)[] listed = [.. SosModuleRow().Matches(outputs[^1]).Select(m => (Address(m.Groups["base"].Value), Address(m.Groups["size"].Value), Path.GetFileName(m.Groups["path"].Value.Trim())))];
        Assert.NotEmpty(images);
        Assert.All(images, image =>
        {
            (ulong Base, ulong Size, string Name)[] bases = [
                .. listed.Where(l => l.Base == Address(image.Start!)),
                .. modules.Where(m => Address(m.ImageBase) == Address(image.Start!)).Select(m => (Address(m.ImageBase), (ulong)m.SizeBytes, m.Name)),
            ];
            Assert.Contains(bases, b => b.Name == image.Module && (ulong)image.Offset!.Value < b.Size);
        });
    }

    // db, dw, dd, dq and dp: rows of an address, a colon and values, which db follows with the bytes as ASCII; a value
    // the dump does not hold is all question marks.
    private static IEnumerable<(ulong Address, string Value)> SosValues(string output, int size)
    {
        foreach (Match row in SosMemoryRow().Matches(output))
        {
            ulong start = Address(row.Groups["address"].Value);
            string values = row.Groups["values"].Value;
            string[] tokens = (size == 1 ? values[..Math.Min(values.Length, 47)] : values).Split(' ', StringSplitOptions.RemoveEmptyEntries);
            for (int i = 0; i < tokens.Length && tokens[i].Length == size * 2; i++)
            {
                yield return (start + (ulong)(i * size), tokens[i].ToLowerInvariant());
            }
        }
    }

    private static string Hex(ulong value) => string.Create(CultureInfo.InvariantCulture, $"0x{value:x}");

    [GeneratedRegex(@"^(?<address>[0-9a-fA-F]{16}): (?<values>.*)$", RegexOptions.Multiline)]
    private static partial Regex SosMemoryRow();

    [GeneratedRegex(@"^(?<base>[0-9A-F]{16}) (?<size>[0-9A-F]{8}) (?<path>.+)$", RegexOptions.Multiline)]
    private static partial Regex SosModuleRow();
}
