// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Text.Json.Serialization;
using DumpMiner.Serialization;

namespace DumpMiner.Analysis;

/// <summary>Why a command could not run, written instead of its JSON output.</summary>
public sealed record ErrorReport
{
    /// <summary>Version of the JSON format, shared by every JSON document DumpMiner writes.</summary>
    public required string SchemaVersion { get; init; }

    /// <summary>The error.</summary>
    public required ErrorDetail Error { get; init; }

    /// <summary>Creates an error report of the current version.</summary>
    public static ErrorReport Create(ErrorCode code, string message, string? hint = null) => new()
    {
        SchemaVersion = AnalysisReport.CurrentSchemaVersion,
        Error = new ErrorDetail { Code = code, Message = message, Hint = hint },
    };
}

/// <summary>An error, for programs and for people.</summary>
public sealed record ErrorDetail
{
    /// <summary>What went wrong, for programs to act on.</summary>
    public required ErrorCode Code { get; init; }

    /// <summary>What went wrong, as a sentence.</summary>
    public required string Message { get; init; }

    /// <summary>What to do about it; null when there is no advice.</summary>
    public string? Hint { get; init; }
}

/// <summary>Kinds of error. New codes may be added; treat an unknown code as a generic failure.</summary>
[JsonConverter(typeof(KebabCaseEnumConverter<ErrorCode>))]
public enum ErrorCode
{
    /// <summary>A value this version does not know, read from a document of a later version. Never written.</summary>
    Unknown = -1,

    /// <summary>The command line is not valid: an unknown option, a missing argument or a malformed value.</summary>
    InvalidArguments,

    /// <summary>The dump file does not exist.</summary>
    DumpNotFound,

    /// <summary>The dump file could not be read: it is not a dump, or it is damaged or inaccessible.</summary>
    DumpUnreadable,

    /// <summary>The DAC file given on the command line does not exist.</summary>
    DacNotFound,

    /// <summary>A rule ID given on the command line is not a rule of this version.</summary>
    UnknownRule,

    /// <summary>An output file or folder could not be written, an output file is an input of the command, or the folder to extract modules into is not empty.</summary>
    OutputNotWritable,

    /// <summary>The command was cancelled before it had a result.</summary>
    Cancelled,

    /// <summary>DumpMiner failed unexpectedly. This is a bug; the message says where.</summary>
    InternalError,

    /// <summary>The file given as a report is not an analysis report of this version.</summary>
    ReportUnreadable,

    /// <summary>The model to use is not set, or its API key is missing.</summary>
    AINotConfigured,

    /// <summary>The model's endpoint could not be reached, or the model did not answer in time.</summary>
    AIUnavailable,

    /// <summary>The endpoint does not have the requested model.</summary>
    AIModelNotFound,

    /// <summary>The endpoint refused or failed the request, for example because the API key was rejected.</summary>
    AIRequestFailed,

    /// <summary>The model's answer could not be used: it was cut off, has no statements, or is not the JSON that was asked for.</summary>
    AIAnswerUnusable,

    /// <summary>The corpus folder does not exist.</summary>
    CorpusNotFound,

    /// <summary>The corpus folder has no cases, or a labels file in it cannot be read.</summary>
    CorpusInvalid,

    /// <summary>The dump handle was not issued by this server, or its dump was closed; open the dump again.</summary>
    UnknownHandle,

    /// <summary>The finding, evidence or other item named in the request is not in the result it refers to.</summary>
    UnknownItem,

    /// <summary>
    /// The analysis engine process for the dump stopped while it worked on the request, for example because the
    /// runtime's DAC crashed on this dump. Other requests on the same dump may still succeed.
    /// </summary>
    EngineCrashed,

    /// <summary>
    /// The dump is beyond what this version can measure, such as more references than an index can number, the
    /// temporary folder has no room for the reference graph, or DumpMiner ran out of memory or of stack space. This is a
    /// limit, not a bug: the hint says what can help.
    /// </summary>
    ResourceLimit,

    /// <summary>
    /// The command or request ran out of the time it was allowed before it had a result, for example while the dump was
    /// opened. A larger limit may help; a dump that runs past a generous limit may be damaged.
    /// </summary>
    TimeLimit,

    /// <summary>
    /// No object of the dump's managed heap starts at the address given: it is inside an object, in free space, or
    /// outside the heap.
    /// </summary>
    UnknownObject,

    /// <summary>
    /// The address given is neither a method descriptor nor in a method's native code: no method of the dump's runtime
    /// was found there.
    /// </summary>
    UnknownMethod,

    /// <summary>No module of the dump defines a type of the name given, or the dump has no module of that name.</summary>
    UnknownType,

    /// <summary>The dump's runtime has no thread with the managed ID given.</summary>
    UnknownThread,

    /// <summary>
    /// The dump file is incomplete: shorter than its own headers describe, as when a copy or download stopped early, and
    /// what it holds cannot be read or holds no .NET runtime. Copying it again, or taking a new dump, helps.
    /// </summary>
    DumpTruncated,
}
