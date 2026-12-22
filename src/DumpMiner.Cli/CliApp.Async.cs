// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.CommandLine;
using System.Text.Json;
using DumpMiner.Analysis;
using DumpMiner.Dumps;
using DumpMiner.Reporting;

namespace DumpMiner.Cli;

/// <summary>The commands that show work waiting to run: <c>threadpool</c>, <c>timers</c> and <c>async</c>.</summary>
internal sealed partial class CliApp
{
    private FormattedCommand CreateThreadPool(Argument<FileInfo> dump, Option[] dumpOptions, Func<ParseResult, DumpOpenOptions> openOptions)
    {
        var (format, json, output) = ReportOptions("threadpool-report");
        var queue = new Option<string>("--queue") { Description = $"List only the work items of this queue: {string.Join(", ", Kebab<WorkQueueKind>().Keys)}." };
        queue.AcceptOnlyFromAmong([.. Kebab<WorkQueueKind>().Keys]);
        var callback = new Option<string>("--callback") { Description = "List only the work items that will run this method, as Namespace.Type.Method, as the report names it." };
        var top = NonNegative("--top", "List at most this many work items; 0 lists all.", ThreadPoolOptions.DefaultTop);
        var skip = NonNegative("--skip", "Leave out this many work items first.", 0);
        var command = new Command(
            "threadpool",
            "Show the thread pool of a dump, as SOS's threadpool -wi prints it: its workers and limits, its threads, and the work items waiting in its queues with what each will run.")
        {
            dump, queue, callback, format, json, output, top, skip,
        };
        AddAll(command, dumpOptions);
        command.SetAction(parse =>
        {
            var options = new ThreadPoolOptions
            {
                Queue = parse.GetValue(queue) is { } name ? Kebab<WorkQueueKind>()[name] : null,
                Callback = parse.GetValue(callback),
                Top = parse.GetValue(top),
                Skip = parse.GetValue(skip),
            };
            return ReadDump(
                parse.GetRequiredValue(dump), IsJson(parse, json, format), parse.GetValue(output), openOptions(parse),
                session => ThreadPoolReport.Read(session, options, _cancellationToken),
                Json.ThreadPoolReport, MarkdownThreadPoolWriter.Write, report => report.Status, "the thread pool was being read");
        });
        return new FormattedCommand(command, json, format);
    }

    private FormattedCommand CreateTimers(Argument<FileInfo> dump, Option[] dumpOptions, Func<ParseResult, DumpOpenOptions> openOptions)
    {
        var (format, json, output) = ReportOptions("timer-report");
        var kind = new Option<string>("--kind") { Description = $"List only timers of this kind: {string.Join(", ", Kebab<TimerKind>().Keys)}." };
        kind.AcceptOnlyFromAmong([.. Kebab<TimerKind>().Keys]);
        var callback = new Option<string>("--callback") { Description = "List only the timers that call this method, as Namespace.Type.Method, as the report names it." };
        var top = NonNegative("--top", "List at most this many timers; 0 lists all.", TimerOptions.DefaultTop);
        var skip = NonNegative("--skip", "Leave out this many timers first.", 0);
        var command = new Command(
            "timers",
            "Show the timers of a dump, as SOS's timerinfo prints them: every timer not yet disposed, when it fires, how often, and what it calls.")
        {
            dump, kind, callback, format, json, output, top, skip,
        };
        AddAll(command, dumpOptions);
        command.SetAction(parse =>
        {
            var options = new TimerOptions
            {
                Kind = parse.GetValue(kind) is { } name ? Kebab<TimerKind>()[name] : null,
                Callback = parse.GetValue(callback),
                Top = parse.GetValue(top),
                Skip = parse.GetValue(skip),
            };
            return ReadDump(
                parse.GetRequiredValue(dump), IsJson(parse, json, format), parse.GetValue(output), openOptions(parse),
                session => TimerReport.Read(session, options, _cancellationToken),
                Json.TimerReport, MarkdownTimerWriter.Write, report => report.Status, "the timers were being read");
        });
        return new FormattedCommand(command, json, format);
    }

    private FormattedCommand CreateAsync(Argument<FileInfo> dump, Option[] dumpOptions, Func<ParseResult, DumpOpenOptions> openOptions)
    {
        var (format, json, output) = ReportOptions("async-report");
        var method = new Option<string>("--method") { Description = "List only chains with a call of this async method, as Namespace.Type.Method, as the report names it." };
        var address = new Option<string>("--address") { Description = "List only the chain with the task, state machine box or suspended runtime-async method at this address, such as 0x7f3a2c01d2e8." };
        address.Validators.Add(result =>
        {
            if (result.GetValueOrDefault<string>() is { } value && !ObjectReport.TryParseAddress(value, out _))
            {
                result.AddError($"The address must be {ObjectReport.AddressFormat}, not '{value}'.");
            }
        });
        var tasks = new Option<bool>("--tasks") { Description = "Also list chains of tasks with no async method call, as SOS's dumpasync --tasks does." };
        var garbage = new Option<bool>("--garbage") { Description = "List only chains that no root reaches, which nothing can resume." };
        var wait = new Option<string>("--wait") { Description = $"List only chains with a call whose wait has this verdict: {string.Join(", ", Kebab<AsyncWaitVerdict>().Keys)}." };
        wait.AcceptOnlyFromAmong([.. Kebab<AsyncWaitVerdict>().Keys]);
        var top = NonNegative("--top", "List at most this many chains; 0 lists all.", AsyncOptions.DefaultTop);
        var skip = NonNegative("--skip", "Leave out this many chains first.", 0);
        var frames = NonNegative("--frames", "List at most this many frames of each chain; 0 lists all.", AsyncOptions.DefaultMaxFrames);
        var command = new Command(
            "async",
            "Show the async calls of a dump, as SOS's dumpasync prints them: every task not completed, joined into chains from what each waits for to the calls that await it, with each call's method and state and whether it can still go on.")
        {
            dump, method, address, tasks, garbage, wait, format, json, output, top, skip, frames,
        };
        AddAll(command, dumpOptions);
        command.SetAction(parse =>
        {
            var options = new AsyncOptions
            {
                Method = parse.GetValue(method),
                Address = parse.GetValue(address),
                IncludeTaskOnlyChains = parse.GetValue(tasks),
                GarbageOnly = parse.GetValue(garbage),
                Wait = parse.GetValue(wait) is { } verdict ? Kebab<AsyncWaitVerdict>()[verdict] : null,
                Top = parse.GetValue(top),
                Skip = parse.GetValue(skip),
                MaxFrames = parse.GetValue(frames),
            };
            return ReadDump(
                parse.GetRequiredValue(dump), IsJson(parse, json, format), parse.GetValue(output), openOptions(parse),
                session => AsyncReport.Read(session, options, _cancellationToken),
                Json.AsyncReport, MarkdownAsyncWriter.Write, report => report.Status, "the async calls were being read");
        });
        return new FormattedCommand(command, json, format);
    }

    // An option's values, as the reports spell the enum's values.
    private static Dictionary<string, T> Kebab<T>()
        where T : struct, Enum =>
        Enum.GetValues<T>().Where(v => Convert.ToInt32(v, System.Globalization.CultureInfo.InvariantCulture) >= 0)
            .ToDictionary(v => JsonNamingPolicy.KebabCaseLower.ConvertName(v.ToString()), StringComparer.Ordinal);
}
