// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.CommandLine;
using System.Globalization;
using DumpMiner.Analysis;
using DumpMiner.Dumps;
using DumpMiner.Reporting;

namespace DumpMiner.Cli;

/// <summary>
/// The <c>strings</c>, <c>sync-blocks</c>, <c>verify-heap</c> and <c>out-of-memory</c> commands: duplicate strings, the
/// sync block table, corruption of the heap and the out-of-memory failures the garbage collector recorded.
/// </summary>
internal sealed partial class CliApp
{
    private FormattedCommand CreateStrings(Argument<FileInfo> dump, Option[] dumpOptions, Func<ParseResult, DumpOpenOptions> openOptions)
    {
        var (format, json, output) = ReportOptions("string-report");
        var liveness = LivenessOption("count");
        liveness.Description = liveness.Description!.Replace("objects", "strings", StringComparison.Ordinal);
        var minCount = new Option<int>("--min-count")
        {
            Description = "List only values kept at least this many times; 1 lists every value.",
            DefaultValueFactory = _ => StringOptions.DefaultMinCount,
        };
        minCount.Validators.Add(result =>
        {
            if (result.GetValue(minCount) < 1)
            {
                result.AddError("--min-count must be 1 or more.");
            }
        });
        var maxLength = new Option<int>("--max-length")
        {
            Description = string.Create(CultureInfo.InvariantCulture, $"Give at most this many characters of each value, from 0 (only its length and hash) to {StringOptions.MaxMaxLength}."),
            DefaultValueFactory = _ => StringOptions.DefaultMaxLength,
        };
        maxLength.Validators.Add(result =>
        {
            if (result.GetValue(maxLength) is < 0 or > StringOptions.MaxMaxLength)
            {
                result.AddError(string.Create(CultureInfo.InvariantCulture, $"--max-length must be from 0 to {StringOptions.MaxMaxLength}."));
            }
        });
        var top = NonNegative("--top", "List at most this many values; 0 lists all.", StringOptions.DefaultTop);
        var skip = NonNegative("--skip", "Leave out this many values first.", 0);
        var command = new Command(
            "strings",
            "Show the strings of a dump's heap by value, the values whose copies waste the most bytes first, as SOS dumpheap -strings counts them.")
        {
            dump, format, json, output, liveness, minCount, maxLength, top, skip,
        };
        AddAll(command, dumpOptions);
        command.SetAction(parse =>
        {
            var options = new StringOptions
            {
                Liveness = LivenessValues[parse.GetRequiredValue(liveness)],
                MinCount = parse.GetValue(minCount),
                MaxLength = parse.GetValue(maxLength),
                Top = parse.GetValue(top),
                Skip = parse.GetValue(skip),
            };
            return ReadDump(
                parse.GetRequiredValue(dump), IsJson(parse, json, format), parse.GetValue(output), openOptions(parse),
                session => StringReport.Read(session, options, _cancellationToken),
                Json.StringReport, MarkdownStringWriter.Write, report => report.Status);
        });
        return new FormattedCommand(command, json, format);
    }

    private FormattedCommand CreateSyncBlocks(Argument<FileInfo> dump, Option[] dumpOptions, Func<ParseResult, DumpOpenOptions> openOptions)
    {
        var (format, json, output) = ReportOptions("sync-block-report");
        var heldOnly = new Option<bool>("--held-only")
        {
            Description = "List only the entries whose monitor a thread holds, as SOS syncblk without -all.",
        };
        var top = NonNegative("--top", "List at most this many entries; 0 lists all.", SyncBlockOptions.DefaultTop);
        var skip = NonNegative("--skip", "Leave out this many entries first.", 0);
        var command = new Command(
            "sync-blocks",
            "Show every entry of the runtime's sync block table, as SOS syncblk -all: its object, the thread that holds its monitor with MonitorHeld and recursion, its waiters and its interop data.")
        {
            dump, format, json, output, heldOnly, top, skip,
        };
        AddAll(command, dumpOptions);
        command.SetAction(parse =>
        {
            var options = new SyncBlockOptions { HeldOnly = parse.GetValue(heldOnly), Top = parse.GetValue(top), Skip = parse.GetValue(skip) };
            return ReadDump(
                parse.GetRequiredValue(dump), IsJson(parse, json, format), parse.GetValue(output), openOptions(parse),
                session => SyncBlockReport.Read(session, options),
                Json.SyncBlockReport, MarkdownSyncBlockWriter.Write, report => report.Status, "the sync block table was being read");
        });
        return new FormattedCommand(command, json, format);
    }

    private FormattedCommand CreateVerifyHeap(Argument<FileInfo> dump, Option[] dumpOptions, Func<ParseResult, DumpOpenOptions> openOptions)
    {
        var (format, json, output) = ReportOptions("heap-verification-report");
        var top = NonNegative("--top", "List at most this many corruptions; 0 lists all.", HeapVerificationOptions.DefaultTop);
        var skip = NonNegative("--skip", "Leave out this many corruptions first.", 0);
        var command = new Command(
            "verify-heap",
            "Check a dump's heap for corruption, as SOS verifyheap: every object's method table, size, header and references, and the sync block table against the headers.")
        {
            dump, format, json, output, top, skip,
        };
        AddAll(command, dumpOptions);
        command.SetAction(parse =>
        {
            var options = new HeapVerificationOptions { Top = parse.GetValue(top), Skip = parse.GetValue(skip) };
            return ReadDump(
                parse.GetRequiredValue(dump), IsJson(parse, json, format), parse.GetValue(output), openOptions(parse),
                session => HeapVerificationReport.Read(session, options, _cancellationToken),
                Json.HeapVerificationReport, MarkdownHeapVerificationWriter.Write, report => report.Status, "the heap was being checked");
        });
        return new FormattedCommand(command, json, format);
    }

    private FormattedCommand CreateOutOfMemory(Argument<FileInfo> dump, Option[] dumpOptions, Func<ParseResult, DumpOpenOptions> openOptions)
    {
        var (format, json, output) = ReportOptions("out-of-memory-report");
        var command = new Command(
            "out-of-memory",
            "Show the last allocation each GC heap could not satisfy and why, as SOS analyzeoom: the reason, what the garbage collector failed to get, and the size asked for.")
        {
            dump, format, json, output,
        };
        AddAll(command, dumpOptions);
        command.SetAction(parse => ReadDump(
            parse.GetRequiredValue(dump), IsJson(parse, json, format), parse.GetValue(output), openOptions(parse),
            OutOfMemoryReport.Read, Json.OutOfMemoryReport, MarkdownOutOfMemoryWriter.Write, report => report.Status, "the heaps were being read"));
        return new FormattedCommand(command, json, format);
    }
}
