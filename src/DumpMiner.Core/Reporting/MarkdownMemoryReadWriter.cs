// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Globalization;
using System.Text;
using DumpMiner.Analysis;
using static DumpMiner.Reporting.Markdown;

namespace DumpMiner.Reporting;

/// <summary>
/// Writes a memory read as Markdown, for people: what the range is, then its rows as WinDbg prints them (<c>db</c>,
/// <c>dw</c>, <c>dd</c>, <c>dq</c> with the bytes as ASCII, <c>dps</c> with what each pointer points to), with <c>??</c> for
/// each byte the dump does not hold, and why it does not.
/// </summary>
public static class MarkdownMemoryReadWriter
{
    /// <summary>Writes <paramref name="report"/> to <paramref name="writer"/>.</summary>
    public static void Write(MemoryReadReport report, TextWriter writer)
    {
        ArgumentNullException.ThrowIfNull(report);
        ArgumentNullException.ThrowIfNull(writer);

        writer.WriteLine($"# Memory at {report.Address} in {Escape(Path.GetFileName(report.Dump.Path))}");
        writer.WriteLine();
        writer.WriteLine($"- Dump: {Escape(report.Dump.Path)} ({report.Dump.OS}, {report.Dump.Architecture})");
        writer.WriteLine($"- Status: {Words(report.Status)}{(report.ReasonCode is { } code ? $", {Words(code)}" : string.Empty)}");
        writer.WriteLine(string.Create(
            CultureInfo.InvariantCulture,
            $"- Range: {report.Length:N0} bytes as {Words(report.Unit)} of {report.UnitSize} {(report.UnitSize == 1 ? "byte" : "bytes")}; the dump holds {report.HeldBytes:N0} of them"));
        if (report.Meanings is [var first, ..])
        {
            writer.WriteLine($"- At {report.Address}: {Escape(first.Description)}");
        }

        if (report.Saved is { } saved)
        {
            writer.WriteLine(string.Create(
                CultureInfo.InvariantCulture,
                $"- Saved to {Escape(saved.Path)}: {saved.Bytes:N0} bytes{(saved.FilledBytes > 0 ? $", {saved.FilledBytes:N0} of them zeros for bytes the dump does not hold" : string.Empty)}"));
        }

        Dictionary<string, MemorySymbol> symbols = (report.Symbols ?? []).ToDictionary(static s => s.Value, StringComparer.Ordinal);
        int digits = Math.Max(16, report.Rows.Select(static r => r.Address.Length - 2).DefaultIfEmpty(0).Max());
        var rows = new StringBuilder();
        foreach (MemoryRow row in report.Rows)
        {
            rows.Append(ulong.Parse(row.Address.AsSpan(2), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture).ToString($"x{digits}", CultureInfo.InvariantCulture)).Append("  ");
            rows.AppendJoin(' ', row.Values.Select(v => v ?? new string('?', report.UnitSize * 2)));
            if (report.Unit == MemoryUnit.Pointers)
            {
                if (row.Values is [{ } value] && symbols.GetValueOrDefault(Address(value)) is { } symbol)
                {
                    rows.Append("  ").Append(Visible(symbol.Label));
                }
            }
            else if (row.Text is { } text)
            {
                int width = 16 / report.UnitSize * ((report.UnitSize * 2) + 1);
                int written = row.Values.Count * ((report.UnitSize * 2) + 1);
                rows.Append(' ', width - written + 1).Append(text);
            }

            rows.AppendLine();
        }

        if (report.Rows.Count > 0)
        {
            string text = rows.ToString();
            string fence = Fence(text);
            writer.WriteLine();
            writer.WriteLine($"{fence}text");
            writer.Write(text);
            writer.WriteLine(fence);
        }

        if (report.Unreadable.Count > 0)
        {
            writer.WriteLine();
            writer.WriteLine("## Not in the dump");
            writer.WriteLine();
            foreach (MemoryGap gap in report.Unreadable)
            {
                writer.WriteLine(string.Create(CultureInfo.InvariantCulture, $"- {gap.Start}, {gap.Length:N0} bytes, {Words(gap.Reason)}: {Escape(gap.Description)}"));
            }
        }

        if (report.Notes.Count > 0)
        {
            writer.WriteLine();
            foreach (string note in report.Notes)
            {
                writer.WriteLine($"- {Escape(note)}");
            }
        }
    }

    // A row's value, hexadecimal digits, as a symbol names it: 0x and no leading zeros.
    private static string Address(string value) =>
        string.Create(CultureInfo.InvariantCulture, $"0x{ulong.Parse(value, NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture):x}");
}
