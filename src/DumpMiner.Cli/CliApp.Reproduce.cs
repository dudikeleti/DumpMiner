// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.CommandLine;
using DumpMiner.Analysis;
using DumpMiner.Dumps;
using DumpMiner.Engine;
using DumpMiner.Reporting;
using DumpMiner.Reproduce;

namespace DumpMiner.Cli;

/// <summary>
/// The <c>reproduce</c> command: runs the program's own frames of a dump's exception again in a sandbox, with the
/// arguments and state the dump holds; and the <c>rerun</c> command, hidden, that runs one frame in the sandbox.
/// </summary>
internal sealed partial class CliApp
{
    private const string RerunCommand = "rerun";

    private FormattedCommand CreateReproduce(Argument<FileInfo> dump, Option[] dumpOptions, Func<ParseResult, DumpOpenOptions> openOptions)
    {
        (Option<string> format, Option<bool> json, Option<FileInfo?> output) = ReportOptions("reproduce-report");
        var thread = new Option<int?>("--thread") { Description = "Managed ID of the thread whose exception to run again; by default the crash's thread, else the first thread with an exception." };
        var program = new Option<DirectoryInfo?>("--program") { Description = "Folder with the program's files, also read for the code the dump leaves to them; its build is the one that runs, by default the dump's own, from files of the same build on this machine or images in the dump." };
        var fixedBuild = new Option<DirectoryInfo?>("--fixed") { Description = "Folder of a fixed build: each frame that throws the dump's exception again is run with it too." };
        var frame = new Option<int?>("--frame") { Description = "Run only this frame, by its position in the exception's stack trace (0 is the innermost)." };
        var timeLimit = NonNegative("--time-limit", "Seconds each rerun may take.", (int)ReproduceOptions.DefaultTimeLimit.TotalSeconds);

        var command = new Command("reproduce", "Run the program's own frames of a dump's exception again, in a sandbox, with the arguments and state the dump holds, and tell whether they throw it again.")
        {
            dump,
            thread,
            program,
            fixedBuild,
            frame,
            timeLimit,
            format,
            json,
            output,
        };
        AddAll(command, dumpOptions);
        command.SetAction(parse =>
        {
            bool isJson = IsJson(parse, json, format);
            string? programFolder = parse.GetValue(program)?.FullName;
            string? fixedFolder = parse.GetValue(fixedBuild)?.FullName;
            if (programFolder is not null && ProgramFiles.Unusable(programFolder) is { } unusable)
            {
                return Fail(ErrorCode.InvalidArguments, $"--program: {unusable}", null, isJson);
            }

            if (((string?[])[programFolder, fixedFolder]).OfType<string>().Select(ReproduceOptions.Unreadable).FirstOrDefault(m => m is not null) is { } unreadable)
            {
                return Fail(ErrorCode.InvalidArguments, unreadable, "Give the folder of the program's build itself.", isJson);
            }

            return ReadDump(
                parse.GetRequiredValue(dump),
                isJson,
                parse.GetValue(output),
                openOptions(parse) with { ProgramFolder = programFolder },
                session => ReproduceReport.Read(
                    session,
                    new ReproduceOptions
                    {
                        Worker = Self(RerunCommand),
                        ThreadId = parse.GetValue(thread),
                        ProgramFolder = programFolder,
                        FixedFolder = fixedFolder,
                        Frame = parse.GetValue(frame),
                        TimeLimit = TimeSpan.FromSeconds(Math.Max(1, parse.GetValue(timeLimit))),
                    },
                    _cancellationToken),
                Json.ReproduceReport,
                MarkdownReproduceWriter.Write,
                report => report.Status,
                "the frames were being run again");
        });
        return new FormattedCommand(command, json, format);
    }

    private static Command CreateRerun()
    {
        var state = new Argument<FileInfo>("state");
        var frame = new Argument<int>("frame");
        var result = new Argument<FileInfo>("result");
        var program = new Option<DirectoryInfo?>("--program");
        var timeLimit = new Option<int>("--time-limit") { DefaultValueFactory = _ => (int)ReproduceOptions.DefaultTimeLimit.TotalSeconds };
        var choose = new Option<int[]?>("--choose") { AllowMultipleArgumentsPerToken = true };
        var command = new Command(RerunCommand, "Run one frame of a dump's exception again; started by the reproduce command in its sandbox.")
        {
            state,
            frame,
            result,
            program,
            timeLimit,
            choose,
        };
        command.Hidden = true;
        command.SetAction(parse =>
        {
            RerunProcess.Run(
                parse.GetRequiredValue(state).FullName,
                parse.GetValue(frame),
                parse.GetRequiredValue(result).FullName,
                parse.GetValue(program)?.FullName,
                TimeSpan.FromSeconds(Math.Max(1, parse.GetValue(timeLimit))),
                parse.GetValue(choose));

            // The program's code may have left threads running; the result is written.
            Environment.Exit(Success);
            return Success;
        });
        return command;
    }
}
