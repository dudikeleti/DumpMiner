// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using DumpMiner.Analysis;
using static DumpMiner.Reporting.Markdown;

namespace DumpMiner.Reporting;

/// <summary>Writes a whatis report as Markdown, for people: each thing the value is in the dump, the most specific first.</summary>
public static class MarkdownWhatIsWriter
{
    /// <summary>Writes <paramref name="report"/> to <paramref name="writer"/>.</summary>
    public static void Write(WhatIsReport report, TextWriter writer)
    {
        ArgumentNullException.ThrowIfNull(report);
        ArgumentNullException.ThrowIfNull(writer);

        writer.WriteLine($"# What {Escape(report.Value)} is in {Escape(Path.GetFileName(report.Dump.Path))}");
        writer.WriteLine();
        writer.WriteLine($"- Dump: {Escape(report.Dump.Path)} ({report.Dump.OS}, {report.Dump.Architecture})");
        writer.WriteLine($"- Status: {Words(report.Status)}{(report.ReasonCode is { } code ? $", {Words(code)}" : string.Empty)}");
        if (report.ReasonCode is null)
        {
            writer.WriteLine();
            if (report.Meanings.Count == 0)
            {
                writer.WriteLine("Nothing of the dump is at it: no object, method table, method, code, module, stack, GC handle or loader heap of the runtime, and no module defines it as a metadata token.");
            }

            foreach (WhatIsMeaning meaning in report.Meanings)
            {
                writer.WriteLine($"- {Escape(meaning.Description)}{Ids(meaning)}");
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

    // What the views of the other commands take: the object, the method table, the method descriptor, the thread.
    private static string Ids(WhatIsMeaning meaning)
    {
        List<string> ids = [];
        if (meaning.ObjectAddress is { } address && meaning.Kind != WhatIsKind.ObjectStart)
        {
            ids.Add($"object {address}");
        }

        if (meaning.MethodTable is { } table && meaning.Kind != WhatIsKind.MethodTable)
        {
            ids.Add($"method table {table}");
        }

        if (meaning.Method?.MethodDesc is { } methodDesc && meaning.Kind != WhatIsKind.MethodDesc)
        {
            ids.Add($"method descriptor {methodDesc}");
        }

        if (meaning.Kind == WhatIsKind.MetadataToken && meaning.Module is { } module && meaning.Token is { } token)
        {
            ids.Add($"{Escape(module)}!{token}");
        }

        return ids.Count == 0 ? string.Empty : $" ({string.Join(", ", ids)})";
    }
}
