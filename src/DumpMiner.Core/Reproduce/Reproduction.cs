// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Globalization;
using System.Text.Json;
using DumpMiner.Analysis;
using DumpMiner.Dumps;
using DumpMiner.Engine;
using Microsoft.Diagnostics.Runtime;

namespace DumpMiner.Reproduce;

/// <summary>Reads a dump's failing frames and runs each again in the sandbox, innermost first.</summary>
internal static class Reproduction
{
    /// <summary>The command of the DumpMiner command-line tool that runs one frame again; not for people.</summary>
    public const string WorkerCommand = "rerun";

    private const int MaxNotes = 100;

    // At most this many choices of candidate objects are run for one frame, and none after this many ran out of time.
    private const int MaxChoices = 32;
    private const int MaxTimeouts = 2;

    public static ReproduceReport Run(DumpSession session, ReproduceOptions options, CancellationToken cancellationToken)
    {
        DumpSummary dump = session.Summary with { SymbolNotes = session.SymbolNotes };
        var runtimes = new RerunRuntimes
        {
            Dump = session.Runtime is { } opened ? dump.Runtimes.FirstOrDefault(r => r.RuntimeModulePath == opened.ClrInfo.ModuleInfo.FileName)?.Version : null,
            Rerun = Environment.Version.ToString(),
        };
        Sandbox sandbox = Sandbox.Instance;
        ReproduceReport Failed(OutcomeReason reason, ClrThread? thread = null, ClrException? exception = null) => new()
        {
            SchemaVersion = AnalysisReport.CurrentSchemaVersion,
            Tool = ToolInfo.Current,
            Dump = dump,
            Status = AnalysisStatus.Failed,
            ReasonCode = reason,
            Reproduced = false,
            Thread = thread is null ? null : ClrMapping.Thread(thread),
            Exception = exception is null ? null : Describe(exception),
            Frames = [],
            Program = [],
            Runtimes = runtimes,
            Sandbox = sandbox.Describe(options.TimeLimit),
            Notes = [],
        };

        if (RetainedAnalysis.Shortfall(session) is { } shortfall || session.Runtime is not { } runtime)
        {
            return Failed(RetainedAnalysis.Shortfall(session) ?? OutcomeReason.NoRuntime);
        }

        IReadOnlyList<ClrThread> candidates = FrameStateReader.ThreadsWithException(session, runtime);
        ClrThread? thread = options.ThreadId is { } id ? candidates.FirstOrDefault(t => t.ManagedThreadId == id) : candidates.Count > 0 ? candidates[0] : null;
        if (thread?.CurrentException is not { } exception)
        {
            return Failed(OutcomeReason.NoException);
        }

        string work = Directory.CreateTempSubdirectory("dumpminer-reproduce-").FullName;
        try
        {
            FrameStateReader.Result read = FrameStateReader.Read(session, thread, options.ProgramFolder, Path.Combine(work, "program"), cancellationToken);
            string statePath = Path.Combine(work, "state.json");
            File.WriteAllBytes(statePath, JsonSerializer.SerializeToUtf8Bytes(read.State, ReproduceJsonContext.Default.FrameState));

            // Where the rerun's runtime is another version than the dump's, its own libraries may differ, so only the
            // program's frames are compared.
            bool sameRuntime = Version.TryParse(runtimes.Dump?.Split('-', 2)[0], out Version? dumped) && dumped.Major == Environment.Version.Major;
            List<string> notes = [.. read.Notes];
            SortedSet<string> addressTypes = new(StringComparer.Ordinal);
            if (!sameRuntime)
            {
                notes.Add($"The dumped process ran .NET {runtimes.Dump ?? "of an unknown version"} and the reruns ran on .NET {runtimes.Rerun}: only the program's own frames of a rerun's exception are compared with the dump's.");
            }

            List<ReproducedFrame> frames = [];
            bool reproduced = false;
            int run = 0;
            foreach (FrameStateReader.ReadFrame frame in read.Frames)
            {
                cancellationToken.ThrowIfCancellationRequested();
                ReproducedFrame described = new()
                {
                    Index = frame.Index,
                    Method = frame.Method,
                    IlOffset = frame.IlOffset,
                    Tier = frame.Tier,
                    Optimized = frame.Optimized,
                    Arguments = frame.Arguments,
                    Outcome = RerunOutcome.NotRun,
                };
                if (options.Frame is { } only && only != frame.Index)
                {
                    continue;
                }

                if (frame.Arguments is null)
                {
                    frames.Add(frame.Walked
                        ? described with { Outcome = RerunOutcome.NotOnStack, Reason = "The frame is not on the thread's stack any more, so its arguments are gone." }
                        : described with { Outcome = RerunOutcome.ArgumentsUnavailable, Reason = "The runtime's data access library could not walk the thread's stack, so no arguments were read; they are read from x64 dumps only." });
                    continue;
                }

                if (frame.Arguments.FirstOrDefault(a => !a.Available && a.Candidates is not > 0) is { } missing)
                {
                    string why = frame.Optimized == true
                        ? "the frame runs optimized code, which keeps an argument only while the method still needs it"
                        : "the runtime did not record where it lives at the frame's instruction";
                    string search = missing.Candidates is 0 ? ", and no object of its class was found near the frame or among few on the heap" : string.Empty;
                    frames.Add(described with { Outcome = RerunOutcome.ArgumentsUnavailable, Reason = $"The dump does not hold argument {(missing.Name.Length == 0 ? "(unnamed)" : missing.Name)}: {why}{search}." });
                    continue;
                }

                if (options.ProgramFolder is null && frame.Module is { } module && read.State.Missing.Contains(module, StringComparer.OrdinalIgnoreCase))
                {
                    frames.Add(described with { Outcome = RerunOutcome.SetupFailed, Reason = $"The dump's build of {module} was not found on this machine, and the dump lacks part of its image; give the folder of that build to run the frame." });
                    continue;
                }

                if (sandbox.Unavailable is not null)
                {
                    frames.Add(described with { Reason = "No sandbox could be made on this machine, so code from the dump was not run." });
                    continue;
                }

                if (reproduced && options.FixedFolder is null)
                {
                    frames.Add(described with { Reason = "An inner frame already threw the dump's exception again." });
                    continue;
                }

                if (run++ >= options.MaxFrames)
                {
                    frames.Add(described with { Reason = $"At most {options.MaxFrames} frames are run." });
                    continue;
                }

                (described, int[]? chosen) = Guess(described, read.State, frame, statePath, work, options, sameRuntime, notes, addressTypes, cancellationToken);
                if (described.Outcome == RerunOutcome.Reproduced)
                {
                    reproduced = true;
                    if (options.FixedFolder is { } fixedFolder)
                    {
                        (RerunOutcome fixedOutcome, string? fixedReason, RerunThrow? fixedThrown, _) = Attempt(read.State, frame.Index, statePath, work, fixedFolder, chosen, options, sameRuntime, cancellationToken);
                        described = described with { Fixed = new FixedRerun { Outcome = fixedOutcome, Thrown = fixedThrown, Reason = fixedReason } };
                    }
                }

                frames.Add(described);
            }

            // The outermost frame that threw the dump's exception again holds the most of the state that led to it.
            bool? fixConfirmed = options.FixedFolder is null || frames.LastOrDefault(f => f.Fixed is not null) is not { Fixed: { } outermost }
                ? null
                : outermost.Outcome != RerunOutcome.Reproduced;
            if (addressTypes.Count > 0)
            {
                notes.Add(AddressesNote(addressTypes));
            }

            bool sandboxed = sandbox.Unavailable is null;
            return new ReproduceReport
            {
                SchemaVersion = AnalysisReport.CurrentSchemaVersion,
                Tool = ToolInfo.Current,
                Dump = dump,
                Status = !sandboxed ? AnalysisStatus.Failed : RetainedAnalysis.StatusOf(dump, measured: true),
                ReasonCode = sandboxed ? null : OutcomeReason.SandboxUnavailable,
                Reproduced = reproduced,
                FixConfirmed = fixConfirmed,
                Thread = ClrMapping.Thread(thread),
                Exception = Describe(exception),
                Frames = frames,
                Program = read.Program,
                Runtimes = runtimes,
                Sandbox = sandbox.Describe(options.TimeLimit),
                Notes = [.. notes.Distinct(StringComparer.Ordinal).Take(MaxNotes)],
            };
        }
        finally
        {
            try
            {
                Directory.Delete(work, recursive: true);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // Left for the system to clear with the rest of its temporary folder.
            }
        }
    }

    /// <summary>
    /// The values a rerun set to zero because they held an address in the dumped process, said once for every frame
    /// and every type: native integers and pointers, such as handles, mean nothing in the rerun's process.
    /// </summary>
    internal static string AddressesNote(IReadOnlyCollection<string> types)
    {
        string listed = types.Count == 1 ? types.First() : $"{string.Join(", ", types.SkipLast(1))} and {types.Last()}";
        return $"Values of {(types.Count == 1 ? "type" : "types")} {listed} are set to zero: they hold addresses in the dumped process, such as native handles and pointers, which mean nothing in the rerun's process. Code that uses one of them can fail in the rerun where the process did not.";
    }

    private static ExceptionInfo Describe(ClrException exception) => new() { Type = exception.Type?.DisplayName ?? "?", Message = exception.Message };

    // Runs the frame; where the dump does not hold some arguments, runs it with choices of their candidate objects, the
    // nearest to the frame first, until one throws the dump's exception again.
    private static (ReproducedFrame Frame, int[]? Chosen) Guess(
        ReproducedFrame described, FrameState state, FrameStateReader.ReadFrame frame, string statePath, string work, ReproduceOptions options, bool sameRuntime, List<string> notes, SortedSet<string> addressTypes, CancellationToken cancellationToken)
    {
        int[] counts = [.. frame.Arguments!.Where(a => !a.Available).Select(a => a.Candidates ?? 0)];
        if (counts.Length == 0)
        {
            (RerunOutcome outcome, string? reason, RerunThrow? thrown, RerunAttempt? attempt) = Attempt(state, frame.Index, statePath, work, options.ProgramFolder, choice: null, options, sameRuntime, cancellationToken);
            notes.AddRange(attempt?.Notes ?? []);
            addressTypes.UnionWith(attempt?.AddressTypes ?? []);
            return (described with { Outcome = outcome, Reason = reason, Thrown = thrown }, null);
        }

        (RerunOutcome Outcome, string? Reason, RerunThrow? Thrown)? nearest = null;
        int tried = 0;
        int timedOut = 0;
        foreach (int[] choice in Choices(counts, MaxChoices))
        {
            cancellationToken.ThrowIfCancellationRequested();
            (RerunOutcome outcome, string? reason, RerunThrow? thrown, RerunAttempt? attempt) = Attempt(state, frame.Index, statePath, work, options.ProgramFolder, choice, options, sameRuntime, cancellationToken);
            tried++;
            notes.AddRange(attempt?.Notes ?? []);
            addressTypes.UnionWith(attempt?.AddressTypes ?? []);
            nearest ??= (outcome, reason, thrown);
            if (outcome == RerunOutcome.Reproduced)
            {
                IReadOnlyList<StateArgument> held = state.Frames[frame.Index].Arguments!;
                int k = 0;
                List<ReproducedArgument> arguments = [.. described.Arguments!.Select((a, i) => a.Available ? a : a with { Guessed = held[i].Candidates![choice[k++]] })];
                return (described with { Outcome = outcome, Thrown = thrown, Arguments = arguments, Tried = tried }, choice);
            }

            // A wrong object can make the method loop; more such runs would only use up the time.
            if (outcome == RerunOutcome.TimedOut && ++timedOut >= MaxTimeouts)
            {
                break;
            }
        }

        (RerunOutcome first, string? why, RerunThrow? firstThrown) = nearest!.Value;
        string tries = tried == 1 ? "The one choice" : $"None of the {tried} choices";
        return (described with { Outcome = first, Reason = $"{tries} of candidate objects for the arguments the dump does not hold threw the dump's exception again; with the nearest: {why}", Thrown = firstThrown, Tried = tried }, null);
    }

    // Choices of one candidate per argument, by the sum of their positions: the nearest objects first.
    internal static IEnumerable<int[]> Choices(int[] counts, int max)
    {
        int produced = 0;
        int highest = counts.Sum(c => c - 1);
        for (int sum = 0; sum <= highest; sum++)
        {
            foreach (int[] choice in WithSum(counts, 0, sum))
            {
                yield return choice;
                if (++produced >= max)
                {
                    yield break;
                }
            }
        }

        static IEnumerable<int[]> WithSum(int[] counts, int position, int sum)
        {
            if (position == counts.Length - 1)
            {
                if (sum < counts[position])
                {
                    yield return [sum];
                }

                yield break;
            }

            for (int i = 0; i <= Math.Min(sum, counts[position] - 1); i++)
            {
                foreach (int[] rest in WithSum(counts, position + 1, sum - i))
                {
                    yield return [i, .. rest];
                }
            }
        }
    }

    private static (RerunOutcome Outcome, string? Reason, RerunThrow? Thrown, RerunAttempt? Attempt) Attempt(
        FrameState state, int frameIndex, string statePath, string work, string? programFolder, int[]? choice, ReproduceOptions options, bool sameRuntime, CancellationToken cancellationToken)
    {
        string runFolder = Directory.CreateDirectory(Path.Combine(work, $"run-{Guid.NewGuid():N}")).FullName;
        string resultPath = Path.Combine(runFolder, "result.json");
        List<string> arguments = [statePath, frameIndex.ToString(CultureInfo.InvariantCulture), resultPath, "--time-limit", ((int)options.TimeLimit.TotalSeconds).ToString(CultureInfo.InvariantCulture)];
        if (programFolder is not null)
        {
            arguments.AddRange(["--program", Path.GetFullPath(programFolder)]);
        }

        if (choice is not null)
        {
            arguments.Add("--choose");
            arguments.AddRange(choice.Select(c => c.ToString(CultureInfo.InvariantCulture)));
        }

        // The process starts, loads the program and rebuilds its state before the time limit of the call starts.
        // It reads the state and the images taken from the dump in the work folder, and the program's build.
        string?[] read = [work, programFolder, .. state.Assemblies.Select(a => a.Path)];
        (int exitCode, string output) = Sandbox.Instance.Run(options.Worker, arguments, runFolder, read.OfType<string>(), options.TimeLimit + TimeSpan.FromSeconds(60), cancellationToken);
        RerunAttempt? attempt = null;
        try
        {
            attempt = File.Exists(resultPath) ? JsonSerializer.Deserialize(File.ReadAllBytes(resultPath), ReproduceJsonContext.Default.RerunAttempt) : null;
        }
        catch (JsonException)
        {
            // Written by code from the dump, which may write over it: treated as no result.
        }

        if (attempt is null)
        {
            string tail = output.Trim() is { Length: > 0 } text ? ProgramText.Output(text[^Math.Min(text.Length, 500)..]) : string.Empty;
            return exitCode == -1
                ? (RerunOutcome.TimedOut, "The rerun process ran past the time limit and was ended.", null, null)
                : (RerunOutcome.Crashed, $"The rerun process ended with exit code {exitCode} and no result.{tail}", null, null);
        }

        (RerunOutcome outcome, string? reason) = RerunMatch.Compare(state, frameIndex, attempt, sameRuntime);
        RerunThrow? thrown = attempt.ExceptionType is { } type
            ? new RerunThrow
            {
                Type = type,
                Message = attempt.ExceptionMessage,
                Frames = [.. attempt.Frames?.Select(f => $"{f.Type}.{f.Method}") ?? []],
                IlOffset = attempt.Frames is [.., { IlOffset: >= 0 and var il }] ? il : null,
            }
            : null;
        return (outcome, reason, thrown, attempt);
    }
}

/// <summary>Whether a rerun threw the dump's exception again.</summary>
internal static class RerunMatch
{
    /// <summary>
    /// The dump's exception again: the same class and stored message, thrown from the dump's frames down to the rerun
    /// one, in order, at the same IL offset there where the frame's code is unoptimized. Optimized code inlines callees,
    /// so the dump's frames need only appear among the rerun's.
    /// </summary>
    public static (RerunOutcome Outcome, string? Reason) Compare(FrameState state, int frameIndex, RerunAttempt attempt, bool includeFramework)
    {
        switch (attempt.Outcome)
        {
            case AttemptOutcome.Returned:
                return (RerunOutcome.Returned, "The rerun returned without throwing.");
            case AttemptOutcome.TimedOut:
                return (RerunOutcome.TimedOut, attempt.Reason);
            case AttemptOutcome.ArgumentsUnavailable:
                return (RerunOutcome.ArgumentsUnavailable, attempt.Reason);
            case AttemptOutcome.SetupFailed:
                return (RerunOutcome.SetupFailed, attempt.Reason);
        }

        if (!string.Equals(Plain(attempt.ExceptionType), Plain(state.ExceptionType), StringComparison.Ordinal))
        {
            return (RerunOutcome.OtherException, $"The rerun threw {attempt.ExceptionType}, not {state.ExceptionType}.");
        }

        if (!string.Equals(attempt.ExceptionMessage, state.ExceptionMessage, StringComparison.Ordinal))
        {
            return (RerunOutcome.OtherException, "The rerun threw the same class of exception with another message.");
        }

        List<(string Type, string Method)> wanted = [.. state.Frames.Take(frameIndex + 1)
            .Where((f, i) => includeFramework || f.IsProgram || i == frameIndex)
            .Select(f => (Plain(f.Type), Bare(f.Method)))];
        List<(string Type, string Method)> got = [.. (attempt.Frames ?? []).Select(f => (Plain(f.Type), Bare(f.Method)))];
        int at = 0;
        foreach ((string Type, string Method) frame in got)
        {
            if (at < wanted.Count && frame == wanted[at])
            {
                at++;
            }
        }

        if (at != wanted.Count || got.Count == 0 || got[^1] != wanted[^1])
        {
            return (RerunOutcome.OtherException, $"The rerun threw the same exception from other frames: {string.Join(" < ", got.Select(f => $"{f.Type}.{f.Method}"))}.");
        }

        // Optimized code maps its instructions to IL offsets only roughly, so only unoptimized frames compare them.
        if (state.Frames[frameIndex] is { Unoptimized: true, IlOffset: >= 0 and var dumped } && attempt.Frames![^1].IlOffset is var rerun && rerun != dumped)
        {
            return (RerunOutcome.OtherException, string.Create(CultureInfo.InvariantCulture, $"The rerun threw the same exception at IL offset {rerun} of the frame, not {dumped}."));
        }

        return (RerunOutcome.Reproduced, null);
    }

    private static string Plain(string? type) => (type ?? string.Empty).Split('`', '<', '[')[0];

    // Generic methods' names carry their arguments in the dump, such as Find[[System.String, System.Private.CoreLib]].
    private static string Bare(string method) => method.Split("[[", 2)[0];
}
