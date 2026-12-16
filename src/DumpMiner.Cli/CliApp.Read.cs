// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.CommandLine;
using System.Globalization;
using DumpMiner.Analysis;
using DumpMiner.Dumps;
using DumpMiner.Reporting;

namespace DumpMiner.Cli;

/// <summary>The <c>read</c> command: a range of the process's memory, as a debugger's db, dw, dd, dq and dps print it.</summary>
internal sealed partial class CliApp
{
    // The --unit values, as the reports spell the units.
    private static Dictionary<string, MemoryUnit> MemoryUnits { get; } = Enum.GetValues<MemoryUnit>()
        .Where(static u => u != MemoryUnit.Unknown)
        .ToDictionary(static u => AnalysisJsonContext.Wire(u), StringComparer.Ordinal);

    private FormattedCommand CreateRead(Argument<FileInfo> dump, Option[] dumpOptions, Func<ParseResult, DumpOpenOptions> openOptions)
    {
        var (format, json, output) = ReportOptions("memory-read-report");
        Argument<ulong> address = AddressArgument("address", "The first address to read");
        var length = new Option<int>("--length")
        {
            Description = string.Create(CultureInfo.InvariantCulture, $"Bytes to read, from 1 to {MemoryReadReport.MaxLength:N0} (64 KiB), rounded up to whole values of --unit. Default: {MemoryReadReport.DefaultLength}."),
            DefaultValueFactory = _ => MemoryReadReport.DefaultLength,
            CustomParser = result =>
            {
                string text = result.Tokens is [var token] ? token.Value : "";
                if (int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out int value) && value is >= 1 and <= MemoryReadReport.MaxLength)
                {
                    return value;
                }

                result.AddError(string.Create(CultureInfo.InvariantCulture, $"--length must be a whole number from 1 to {MemoryReadReport.MaxLength}, not '{text}'."));
                return MemoryReadReport.DefaultLength;
            },
        };
        var unit = new Option<string>("--unit")
        {
            Description = "Show the bytes as bytes (db, with ASCII), words (dw), dwords (dd), qwords (dq), or pointers, one a row with what each points to (dps). Default: bytes.",
            DefaultValueFactory = _ => AnalysisJsonContext.Wire(MemoryUnit.Bytes),
        };
        unit.AcceptOnlyFromAmong([.. MemoryUnits.Keys]);
        var save = new Option<FileInfo?>("--save")
        {
            Description = "Also write the bytes read to this new file, exactly as the process held them. A range the dump does not hold whole is not saved unless --fill-unreadable is given. A file is never replaced.",
        };
        var fill = new Option<bool>("--fill-unreadable") { Description = "With --save, write zeros for the bytes the dump does not hold, and say how many." };
        var command = new Command(
            "read",
            "Show a range of the process's memory as a debugger's db, dw, dd, dq and dps print it: rows of values with the bytes as ASCII, or pointers with what each one points to (an object or a field inside one, a method table or descriptor, a method's native code, a module's image, a thread's stack, a GC handle, a loader heap), what the range is, and which bytes the dump does not hold and why.")
        {
            dump, address, length, unit, save, fill, format, json, output,
        };
        AddAll(command, dumpOptions);
        command.SetAction(parse =>
        {
            bool asJson = IsJson(parse, json, format);
            FileInfo? saveTo = parse.GetValue(save);
            if (saveTo is null && parse.GetValue(fill))
            {
                return Fail(ErrorCode.InvalidArguments, "--fill-unreadable needs --save.", "Name the file to write with --save.", asJson);
            }

            if (saveTo is not null && parse.GetValue(output) is { } report && string.Equals(report.FullName, saveTo.FullName, PathComparison))
            {
                return Fail(ErrorCode.InvalidArguments, "--save and --output name the same file.", "Write the report and the bytes to different files.", asJson);
            }

            if (saveTo is { Exists: true })
            {
                return Fail(ErrorCode.OutputNotWritable, $"Refusing to replace {saveTo.FullName}: a saved range never replaces a file.", "Choose a new file for --save.", asJson);
            }

            var options = new MemoryReadOptions
            {
                Length = parse.GetValue(length),
                Unit = MemoryUnits[parse.GetRequiredValue(unit)],
                Save = saveTo is null ? null : new MemorySave { Path = saveTo.FullName, FillUnreadable = parse.GetValue(fill) },
            };
            ulong start = parse.GetValue(address);
            return ReadDump(
                parse.GetRequiredValue(dump), asJson, parse.GetValue(output), openOptions(parse),
                session => MemoryReadReport.Read(session, start, options, _cancellationToken),
                Json.MemoryReadReport, MarkdownMemoryReadWriter.Write, report => report.Status, "the memory was being read");
        });
        return new FormattedCommand(command, json, format);
    }
}
