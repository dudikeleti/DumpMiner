// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Globalization;
using DumpMiner.Analysis;
using static DumpMiner.Reporting.Markdown;

namespace DumpMiner.Reporting;

/// <summary>Writes a reproduce report as Markdown, for people: each program frame of the exception and what its rerun did.</summary>
public static class MarkdownReproduceWriter
{
    /// <summary>Writes <paramref name="report"/> to <paramref name="writer"/>.</summary>
    public static void Write(ReproduceReport report, TextWriter writer)
    {
        ArgumentNullException.ThrowIfNull(report);
        ArgumentNullException.ThrowIfNull(writer);

        writer.WriteLine($"# Rerun of the exception of {Escape(Path.GetFileName(report.Dump.Path))}");
        writer.WriteLine();
        writer.WriteLine($"- Dump: {Escape(report.Dump.Path)} ({report.Dump.OS}, {report.Dump.Architecture})");
        writer.WriteLine($"- Status: {Words(report.Status)}{(report.ReasonCode is { } reason ? $", {Words(reason)}" : string.Empty)}");
        if (report.Thread is { } thread && report.Exception is { } exception)
        {
            writer.WriteLine($"- Exception: {Escape(exception.Type)} on {MarkdownReportWriter.Thread(thread)}{(exception.Message is { } message ? $": {Escape(message)}" : string.Empty)}");
        }

        writer.WriteLine($"- Reproduced: {(report.Reproduced ? "yes" : "no")}{report.FixConfirmed switch { true => "; the fixed build no longer throws it", false => "; the fixed build still throws it", null => string.Empty }}");
        writer.WriteLine($"- Runtimes: dump .NET {Escape(report.Runtimes.Dump ?? "unknown")}, reruns .NET {Escape(report.Runtimes.Rerun)}");
        SandboxInfo sandbox = report.Sandbox;
        writer.WriteLine(sandbox.Kind is { } kind
            ? string.Create(CultureInfo.InvariantCulture, $"- Sandbox: {Words(kind)}: no network, no files but the system's, the runtime's and the program's, no file writes outside an empty temporary folder, no other processes, real clock, {sandbox.TimeLimitSeconds} s and {sandbox.HeapLimitBytes >> 20} MiB of heap per rerun")
            : $"- Sandbox: none, so nothing was run: {Escape(sandbox.Unavailable ?? string.Empty)}");

        if (report.Frames.Count > 0)
        {
            writer.WriteLine();
            writer.WriteLine("| # | Method | IL | Tier | Arguments | Rerun |");
            writer.WriteLine("|---|---|---|---|---|---|");
            foreach (ReproducedFrame frame in report.Frames)
            {
                string il = frame.IlOffset is { } offset ? string.Create(CultureInfo.InvariantCulture, $"0x{offset:X}") : "?";
                string tier = frame.Tier is { } t ? $"{Words(t)}{frame.Optimized switch { true => " (optimized)", false => " (unoptimized)", null => string.Empty }}" : "?";
                string arguments = frame.Arguments is null ? "gone" : frame.Arguments.Count == 0 ? "none" : string.Join(", ", frame.Arguments.Select(Argument));
                string outcome = Words(frame.Outcome);
                if (frame.Tried is { } tried && frame.Outcome == RerunOutcome.Reproduced)
                {
                    outcome += string.Create(CultureInfo.InvariantCulture, $" with guessed arguments ({tried} {(tried == 1 ? "choice" : "choices")} run)");
                }

                if (frame.Fixed is { } fixedRun)
                {
                    outcome += fixedRun.Outcome == RerunOutcome.Reproduced ? "; fixed build: still throws" : $"; fixed build: {Words(fixedRun.Outcome)}";
                }

                writer.WriteLine(string.Create(CultureInfo.InvariantCulture, $"| {frame.Index} | {Escape(frame.Method.Name)} | {il} | {tier} | {arguments} | {outcome} |"));
            }

            foreach (ReproducedFrame frame in report.Frames.Where(f => f.Reason is not null))
            {
                writer.WriteLine();
                writer.WriteLine(string.Create(CultureInfo.InvariantCulture, $"Frame {frame.Index}: {Escape(frame.Reason!)}"));
            }
        }

        if (report.Frames.Any(f => f.Arguments?.Any(a => a.Guessed is not null) == true))
        {
            writer.WriteLine();
            writer.WriteLine("A guessed argument is an object of the parameter's class that the dump holds near the frame, or one of the few on the heap; another object may have thrown the same.");
        }

        if (report.Program.Count > 0)
        {
            writer.WriteLine();
            writer.WriteLine($"Program assemblies: {string.Join(", ", report.Program.Select(a => $"{Escape(a.Name)} ({Words(a.Source)})"))}.");
        }

        if (report.Notes.Count > 0)
        {
            writer.WriteLine();
            writer.WriteLine("Notes:");
            foreach (string note in report.Notes)
            {
                writer.WriteLine($"- {Escape(note)}");
            }
        }
    }

    private static string Argument(ReproducedArgument argument) => argument switch
    {
        { Available: true } => Escape(argument.Name),
        { Guessed: { } address } => string.Create(CultureInfo.InvariantCulture, $"{Escape(argument.Name)} (guessed: {address}, one of {argument.Candidates} candidates)"),
        { Candidates: > 0 and var count } => string.Create(CultureInfo.InvariantCulture, $"{Escape(argument.Name)} (not held; {count} {(count == 1 ? "candidate" : "candidates")})"),
        _ => $"{Escape(argument.Name)} (not held)",
    };
}
