// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Text.Json.Nodes;
using DumpMiner.Analysis;
using DumpMiner.Dumps;
using DumpMiner.Modules;
using DumpMiner.Privacy;

namespace DumpMiner.Mcp;

/// <summary>
/// Applies the server's privacy settings to what a tool returns, and counts what it left out. Each tool result gets
/// its own instance.
/// </summary>
internal sealed class McpRedactor(bool includePaths, bool includeExceptionMessages)
{
    private int _exceptionMessages;
    private int _frames;

    /// <summary>What this instance left out so far.</summary>
    public Redactions Redactions => new() { Paths = !includePaths, ExceptionMessages = _exceptionMessages, Frames = _frames };

    /// <summary>The dump with its own, the runtime's and the DAC's paths reduced to file names, unless paths are included.</summary>
    public DumpSummary Dump(DumpSummary dump) => includePaths ? dump : dump with
    {
        Path = Redaction.FileNameOf(dump.Path),
        Runtimes = [.. dump.Runtimes.Select(r => r with
        {
            RuntimeModulePath = Redaction.FileNameOf(r.RuntimeModulePath),
            Dac = r.Dac is { } dac ? dac with { Path = Redaction.FileNameOf(dac.Path) } : null,
        })],
    };

    /// <summary>
    /// The module with its path replaced, unless paths are included. The pattern that removes paths from text stops at
    /// characters a path cannot hold, which a damaged dump can put in one; a field known to be a path goes whole.
    /// </summary>
    public DumpModule Module(DumpModule module) =>
        includePaths || module.Path is null ? module : module with { Path = Redaction.PathPlaceholder };

    /// <summary>
    /// The rule's outcome with a failed rule's exception message withheld, as the AI explanation does: the message is
    /// "&lt;exception type&gt;: &lt;exception message&gt;", and the exception message can quote the dump.
    /// </summary>
    public RuleRun Rule(RuleRun run)
    {
        // The message of a rule that failed because the engine crashed is DumpMiner's own text.
        if (run.Outcome != RuleOutcome.Failed || run.ReasonCode is OutcomeReason.EngineCrashed || includeExceptionMessages || run.Message is not { } message)
        {
            return run;
        }

        _exceptionMessages++;
        return run with { Message = Redaction.WithoutExceptionMessage(message) };
    }

    /// <summary>The evidence with exception messages withheld and each stack cut to <paramref name="maxFrames"/> innermost frames.</summary>
    public Evidence Evidence(Evidence evidence, int maxFrames) => evidence switch
    {
        ThreadGroupEvidence group => group with { Frames = Frames(group.Frames, maxFrames) },
        ExceptionEvidence exception => exception with { Exception = Exception(exception.Exception, maxFrames) },
        _ => evidence,
    };

    /// <summary>Removes paths from every string in <paramref name="node"/>, unless paths are included.</summary>
    public JsonNode Finish(JsonNode node)
    {
        if (!includePaths)
        {
            Redaction.RemovePaths(node);
        }

        return node;
    }

    private ExceptionDetail Exception(ExceptionDetail exception, int maxFrames)
    {
        string? message = exception.Message;
        if (message is not null && !includeExceptionMessages)
        {
            _exceptionMessages++;
            message = null;
        }

        return exception with
        {
            Message = message,
            Frames = Frames(exception.Frames, maxFrames),
            InnerException = exception.InnerException is { } inner ? Exception(inner, maxFrames) : null,
        };
    }

    private IReadOnlyList<Frame> Frames(IReadOnlyList<Frame> frames, int maxFrames)
    {
        if (frames.Count <= maxFrames)
        {
            return frames;
        }

        _frames += frames.Count - maxFrames;
        return [.. frames.Take(maxFrames)];
    }
}
