// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Text.Json.Nodes;
using DumpMiner.Analysis;
using DumpMiner.Diff;
using DumpMiner.Dumps;
using DumpMiner.Modules;
using DumpMiner.Privacy;

namespace DumpMiner.Mcp;

/// <summary>
/// Applies the server's privacy settings to what a tool returns, and counts what it left out. Each tool result gets
/// its own instance.
/// </summary>
internal sealed class McpRedactor(bool includePaths, bool includeExceptionMessages, bool includeObjectContents = false)
{
    private readonly HashSet<string> _known = new(StringComparer.Ordinal);
    private int _exceptionMessages;
    private int _frames;
    private int _objectContents;

    /// <summary>What this instance left out so far.</summary>
    public Redactions Redactions => new() { Paths = !includePaths, ExceptionMessages = _exceptionMessages, Frames = _frames, ObjectContents = _objectContents };

    /// <summary>
    /// A string's text withheld, unless object contents are included. The length stays, so the caller knows what was
    /// left out.
    /// </summary>
    public StringText? Text(StringText? text)
    {
        if (text is null || includeObjectContents || text.Value is not { Length: > 0 })
        {
            return text;
        }

        _objectContents++;
        return text with { Value = null, Truncated = false };
    }

    /// <summary>
    /// A thread's name withheld, unless object contents are included: the program can name a thread after the data it
    /// works on. Its roles stay.
    /// </summary>
    public ThreadDetails? Thread(ThreadDetails? thread)
    {
        if (thread is not { Name.Length: > 0 } || includeObjectContents)
        {
            return thread;
        }

        _objectContents++;
        return thread with { Name = null };
    }

    /// <summary>
    /// The elements of an array of numbers, characters or Booleans withheld, unless object contents are included: such
    /// arrays hold text, keys, big integers and buffers. The length stays. Arrays of references, enums and structs are
    /// sent.
    /// </summary>
    public ArrayElements? Elements(ArrayElements? elements)
    {
        if (elements is null || includeObjectContents || elements.Items.Count == 0 || !ObjectFile.PrimitiveElementTypes.Contains(elements.ElementType ?? string.Empty))
        {
            return elements;
        }

        _objectContents++;
        return elements with { Items = [], Truncated = false };
    }

    /// <summary>
    /// An object's bytes withheld from its layout, unless object contents are included: they are its fields' values, a
    /// string's text and an array's elements. Where each part lies stays.
    /// </summary>
    public ObjectLayout? Layout(ObjectLayout? layout)
    {
        if (layout?.Bytes is null || includeObjectContents)
        {
            return layout;
        }

        _objectContents++;
        return layout with { Bytes = null };
    }

    /// <summary>
    /// The values of differing elements of two arrays of numbers, characters or Booleans withheld, unless object contents
    /// are included; the indexes and whether each pair is equal stay.
    /// </summary>
    public ElementComparison? Elements(ElementComparison? elements, string arrayType)
    {
        if (elements is null || includeObjectContents || elements.Items.Count == 0 || !ObjectFile.PrimitiveElementTypes.Contains(ElementTypeOf(arrayType)))
        {
            return elements;
        }

        _objectContents++;
        return elements with { Items = [.. elements.Items.Select(i => i with { Left = Withheld(i.Left), Right = Withheld(i.Right) })] };

        static ArrayElement? Withheld(ArrayElement? element) => element is null ? null : element with { Value = null };

        // System.Byte[] and System.Int32[,] hold System.Byte and System.Int32.
        static string ElementTypeOf(string arrayType) => arrayType.LastIndexOf('[') is > 0 and var bracket ? arrayType[..bracket] : arrayType;
    }

    /// <summary>
    /// The text of string literals that metadata tokens name withheld, unless object contents are included, as the string
    /// literals of IL instructions are. The token and the length in the description stay.
    /// </summary>
    public IReadOnlyList<WhatIsMeaning> Meanings(IReadOnlyList<WhatIsMeaning> meanings)
    {
        if (includeObjectContents)
        {
            return meanings;
        }

        return [.. meanings.Select(m =>
        {
            if (m.Text is not { Length: > 0 })
            {
                return m;
            }

            _objectContents++;
            return m with { Text = null };
        })];
    }

    /// <summary>
    /// The string literals of IL instructions withheld, unless object contents are included: a program's own strings can
    /// hold connection strings and keys. The token stays.
    /// </summary>
    public IReadOnlyList<ILInstruction> Instructions(IReadOnlyList<ILInstruction> instructions)
    {
        if (includeObjectContents)
        {
            return instructions;
        }

        return [.. instructions.Select(i =>
        {
            if (i.OpCode != "ldstr" || i.Operand is null)
            {
                return i;
            }

            _objectContents++;
            return i with { Operand = null };
        })];
    }

    /// <summary>
    /// The text of string values withheld, unless object contents are included; each value's length, hash, count and
    /// bytes stay, so values can still be told apart and matched across dumps.
    /// </summary>
    public IReadOnlyList<StringValue> Values(IReadOnlyList<StringValue> values)
    {
        if (includeObjectContents)
        {
            return values;
        }

        return [.. values.Select(v =>
        {
            if (v.Value is not { Length: > 0 })
            {
                return v;
            }

            _objectContents++;
            return v with { Value = null };
        })];
    }

    /// <summary>Counts string literals that the engine replaced in decompiled code, as it does when object contents are not included.</summary>
    public void WithheldStrings(int count) => _objectContents += count;

    /// <summary>Counts texts among the values of a query that the engine gave only the length of, as it does when object contents are not included.</summary>
    public void WithheldValues(IEnumerable<HeapQueryValue> values) => _objectContents += values.Count(v => !includeObjectContents && v is { Kind: QueryValueKind.Text, Length: > 0 });

    /// <summary>The dump with its own, the runtime's and the DAC's paths reduced to file names, unless paths are included.</summary>
    public DumpSummary Dump(DumpSummary dump) => includePaths ? dump : dump with
    {
        Path = Redaction.FileNameOf(dump.Path),
        Runtimes = [.. dump.Runtimes.Select(r => r with
        {
            RuntimeModulePath = Redaction.FileNameOf(r.RuntimeModulePath),
            Dac = r.Dac is { } dac ? dac with { Path = Redaction.FileNameOf(dac.Path) } : null,
        })],
        ProgramFiles = dump.ProgramFiles is { Folder: { } folder } files ? files with { Folder = Redaction.FileNameOf(folder) } : dump.ProgramFiles,
    };

    /// <summary>
    /// The module with its path replaced, unless paths are included. The pattern that removes paths from text stops at
    /// characters a path cannot hold, which a damaged dump can put in one; a field known to be a path goes whole.
    /// </summary>
    public DumpModule Module(DumpModule module) =>
        includePaths || module.Path is null ? module : module with { Path = Redaction.PathPlaceholder };

    /// <summary>The native library with its path replaced, unless paths are included.</summary>
    public NativeLibrary Library(NativeLibrary library) =>
        includePaths || library.Path is null ? library : library with { Path = Redaction.PathPlaceholder };

    /// <summary>The image with the file read and the PDB paths its debug directory names reduced to their file names, unless paths are included.</summary>
    public ModuleImageInfo Image(ModuleImageInfo image) => includePaths ? image : image with
    {
        SourcePath = image.SourcePath is { } path ? Redaction.FileNameOf(path) : null,
        Debug = [.. image.Debug.Select(d => d.Pdb is { } pdb ? d with { Pdb = pdb with { Path = Redaction.FileNameOf(pdb.Path) } } : d)],
    };

    /// <summary>The extraction with its module's path replaced and the file written reduced to its name, unless paths are included.</summary>
    public ModuleExtraction Extraction(ModuleExtraction extraction) => includePaths ? extraction : extraction with
    {
        Module = Module(extraction.Module),
        OutputPath = extraction.OutputPath is { } path ? Redaction.FileNameOf(path) : null,
    };

    /// <summary>A frame with its source file reduced to its name, unless paths are included.</summary>
    public ThreadFrame Frame(ThreadFrame frame) => includePaths || frame.Source is not { } source
        ? frame
        : frame with { Source = source with { File = Redaction.FileNameOf(source.File) } };

    /// <summary>The saved file reduced to its name, unless paths are included.</summary>
    public SavedObject Saved(SavedObject saved) => includePaths ? saved : saved with { Path = Redaction.FileNameOf(saved.Path) };

    /// <summary>The saved range with its path reduced to the file name, unless paths are included.</summary>
    public SavedMemory Saved(SavedMemory saved) => includePaths ? saved : saved with { Path = Redaction.FileNameOf(saved.Path) };

    /// <summary>
    /// The values and text of rows of memory withheld, unless object contents are included: any range can hold strings,
    /// keys and buffers. A pointer that something of the dump is at stays, as references do elsewhere; a value the dump
    /// does not hold stays null.
    /// </summary>
    public IReadOnlyList<MemoryRow> Rows(IReadOnlyList<MemoryRow> rows, IReadOnlyCollection<string> pointers)
    {
        if (includeObjectContents)
        {
            return rows;
        }

        return [.. rows.Select(row =>
        {
            string?[] values = [.. row.Values.Select(v => v is null || pointers.Contains(v) ? v : DecompileReport.WithheldString)];
            if (row.Text is null && values.SequenceEqual(row.Values))
            {
                return row;
            }

            _objectContents++;
            return row with { Values = values, Text = null };
        })];
    }

    /// <summary>A folder DumpMiner created, reduced to its name unless paths are included.</summary>
    public string Folder(string path) => includePaths ? path : Redaction.FileNameOf(path);

    /// <summary>
    /// The rule's outcome with a failed rule's exception message withheld, as the AI explanation does: the message is
    /// "&lt;exception type&gt;: &lt;exception message&gt;", and the exception message can quote the dump.
    /// </summary>
    public RuleRun Rule(RuleRun run)
    {
        // The message of a rule that failed because the engine crashed or ran out of memory is DumpMiner's own text.
        if (run.Outcome != RuleOutcome.Failed || run.ReasonCode is OutcomeReason.EngineCrashed or OutcomeReason.ResourceLimit || includeExceptionMessages || run.Message is not { } message)
        {
            return run;
        }

        _exceptionMessages++;
        return run with { Message = Redaction.WithoutExceptionMessage(message) };
    }

    /// <summary>
    /// The note of a dump that a diff did not compare, with the exception message withheld when its heap walk failed,
    /// unless exception messages are included: the note then ends with "&lt;exception type&gt;: &lt;exception message&gt;"
    /// after its first ": ", and the exception message can quote the dump.
    /// </summary>
    public string? DiffNote(NotComparedReason? reason, string? note)
    {
        if (reason != NotComparedReason.HeapWalkFailed || includeExceptionMessages || note?.IndexOf(": ", StringComparison.Ordinal) is not (>= 0 and var end))
        {
            return note;
        }

        _exceptionMessages++;
        return $"{note[..(end + 2)]}{Redaction.WithoutExceptionMessage(note[(end + 2)..])}";
    }

    /// <summary>The exception with its message withheld, unless exception messages are included.</summary>
    public ExceptionEntry Exception(ExceptionEntry exception)
    {
        if (exception.Message is null || includeExceptionMessages)
        {
            return exception;
        }

        _exceptionMessages++;
        return exception with { Message = null };
    }

    /// <summary>The exception with its message withheld, unless exception messages are included.</summary>
    public ExceptionInfo? Exception(ExceptionInfo? exception)
    {
        if (exception?.Message is null || includeExceptionMessages)
        {
            return exception;
        }

        _exceptionMessages++;
        return exception with { Message = null };
    }

    /// <summary>
    /// The frame with the messages of the exceptions its reruns threw, and the program's text at the end of its
    /// reasons, withheld, unless exception messages are included.
    /// </summary>
    public ReproducedFrame Reproduced(ReproducedFrame frame) => includeExceptionMessages ? frame : frame with
    {
        Reason = frame.Reason is { } reason ? ProgramText(reason) : null,
        Thrown = Thrown(frame.Thrown),
        Fixed = frame.Fixed is { } fixedRun
            ? fixedRun with { Reason = fixedRun.Reason is { } why ? ProgramText(why) : null, Thrown = Thrown(fixedRun.Thrown) }
            : null,
    };

    /// <summary>
    /// A reason or note of a reproduce report with the program's text it ends with withheld, such as an exception's
    /// message, unless exception messages are included.
    /// </summary>
    public string ProgramText(string text)
    {
        if (includeExceptionMessages)
        {
            return text;
        }

        string kept = Reproduce.ProgramText.Withhold(text, out bool withheld);
        _exceptionMessages += withheld ? 1 : 0;
        return kept;
    }

    /// <summary>The assembly with its path reduced to the file name, unless paths are included.</summary>
    public ProgramAssembly Assembly(ProgramAssembly assembly) =>
        includePaths || assembly.Path is not { } path ? assembly : assembly with { Path = Redaction.FileNameOf(path) };

    /// <summary>The assembly read on this machine with its path reduced to the file name, unless paths are included.</summary>
    public LocalAssembly Assembly(LocalAssembly assembly) =>
        includePaths ? assembly : assembly with { Path = Redaction.FileNameOf(assembly.Path) };

    private RerunThrow? Thrown(RerunThrow? thrown)
    {
        if (thrown?.Message is null)
        {
            return thrown;
        }

        _exceptionMessages++;
        return thrown with { Message = null };
    }

    /// <summary>
    /// The evidence with exception messages, the message given to <c>Environment.FailFast</c> and the message the C
    /// library recorded before it aborted withheld, each stack cut to <paramref name="maxFrames"/> innermost frames, and
    /// the source file of an await, of a catch block, of what was null or of code that uses it reduced to its name unless
    /// paths are included. Of a text that objects share only the length is given unless object contents are included.
    /// </summary>
    public Evidence Evidence(Evidence evidence, int maxFrames) => evidence switch
    {
        ThreadGroupEvidence group => group with { Frames = Frames(group.Frames, maxFrames) },
        ExceptionEvidence exception => exception with
        {
            Exception = Exception(exception.Exception, maxFrames),
            CaughtBy = exception.CaughtBy is { Source: { } source } caught && !includePaths ? caught with { Source = source with { File = Redaction.FileNameOf(source.File) } } : exception.CaughtBy,
            RunsFinally = exception.RunsFinally is { Source: { } line } run && !includePaths ? run with { Source = line with { File = Redaction.FileNameOf(line.File) } } : exception.RunsFinally,
        },
        FatalErrorEvidence fatal when !includeExceptionMessages && (fatal.Message is not null || fatal.AbortMessage is not null || fatal.Fault?.CxxException?.Message is not null) => Withheld(fatal),
        AsyncCallsEvidence calls when !includePaths => calls with { Calls = [.. calls.Calls.Select(Await)] },
        ValueComparisonEvidence comparison when !includeObjectContents => Comparison(comparison),
        MemberUsageEvidence usage => usage with { Usage = Usage(usage.Usage) },
        _ => evidence,
    };

    /// <summary>
    /// What the code does with a member, with the source files reduced to their names unless paths are included, and
    /// without the text of string literals unless object contents are.
    /// </summary>
    public MemberUsage Usage(MemberUsage usage)
    {
        if (!includeObjectContents)
        {
            usage = Redaction.WithoutStringLiterals(usage, out int withheld);
            _objectContents += withheld;
        }

        return includePaths ? usage : Redaction.WithoutFolders(usage);
    }

    private ValueComparisonEvidence Comparison(ValueComparisonEvidence comparison)
    {
        ValueComparisonEvidence kept = Redaction.WithoutTexts(comparison, out int withheld);
        _objectContents += withheld;
        return kept;
    }

    /// <summary>A hung call with the source file of its await reduced to its name, as a frame's is.</summary>
    private static AsyncCall Await(AsyncCall call) => call.WaitsAt is { Source: { } source } at
        ? call with { WaitsAt = at with { Source = source with { File = Redaction.FileNameOf(source.File) } } }
        : call;

    /// <summary>
    /// The finding with the message it quotes from the dumped program withheld, such as the message given to
    /// <c>Environment.FailFast</c>, unless exception messages are included, and the string literals of the expression it
    /// quotes, unless object contents are.
    /// </summary>
    public Finding Finding(Finding finding, AnalysisReport report)
    {
        if (!includeExceptionMessages)
        {
            finding = Redaction.WithoutProgramText(finding, report.Evidence, out int withheld);
            _exceptionMessages += withheld;
        }

        if (!includeObjectContents)
        {
            finding = Redaction.WithoutStringLiterals(finding, report.Evidence, out int withheld);
            _objectContents += withheld;
        }

        return finding;
    }

    /// <summary>The verdict with what <see cref="Finding"/> withholds from the findings it quotes.</summary>
    public Verdict Verdict(AnalysisReport report)
    {
        Verdict verdict = report.Verdict;
        if (!includeExceptionMessages)
        {
            verdict = Redaction.WithoutProgramText(verdict, report.Findings, report.Evidence, out bool withheld);
            _exceptionMessages += withheld ? 1 : 0;
        }

        if (!includeObjectContents)
        {
            verdict = Redaction.WithoutStringLiterals(verdict, report.Findings, report.Evidence, out bool withheld);
            _objectContents += withheld ? 1 : 0;
        }

        return verdict;
    }

    private FatalErrorEvidence Withheld(FatalErrorEvidence fatal)
    {
        _exceptionMessages += (fatal.Message is null ? 0 : 1) + (fatal.AbortMessage is null ? 0 : 1) + (fatal.Fault?.CxxException?.Message is null ? 0 : 1);
        return fatal with
        {
            Message = null,
            AbortMessage = null,
            Fault = fatal.Fault is { CxxException: { Message: not null } thrown } fault ? fault with { CxxException = thrown with { Message = null } } : fatal.Fault,
        };
    }

    /// <summary>
    /// Keeps the texts a query compares with as the caller wrote them, also where one looks like a path: the calls the
    /// result offers would ask for something else without them.
    /// </summary>
    public void Asked(HeapQuery query, IEnumerable<string> arguments)
    {
        _known.UnionWith(arguments);
        foreach (HeapQueryCondition condition in query.Where ?? [])
        {
            _known.Add(condition.Write());
            _known.Add(condition.Value.Text);
        }
    }

    /// <summary>
    /// Keeps the URL paths and the routes among the values that a query of web requests answers with: <c>/orders/7</c>
    /// names no file, though it is written as one. With object contents withheld there is no text to keep.
    /// </summary>
    public void Answered(HeapQuery query, IEnumerable<IReadOnlyList<HeapQueryValue>> rows)
    {
        if (query.From?.Type != "Microsoft.AspNetCore.Http.DefaultHttpContext")
        {
            return;
        }

        IReadOnlyList<string> fields = (query.IsGrouped ? query.GroupBy : query.Show) ?? [];
        _known.UnionWith(rows
            .SelectMany(row => fields.Zip(row))
            .Where(static v => v.First is "_features.Collection.Path" or "_features.Collection.PathBase" or "_features.Collection._endpoint.DisplayName")
            .Select(static v => v.Second.Text)
            .OfType<string>());
    }

    /// <summary>Removes paths from every string in <paramref name="node"/>, unless paths are included.</summary>
    public JsonNode Finish(JsonNode node)
    {
        if (!includePaths)
        {
            Redaction.RemovePaths(node, _known);
        }

        return node;
    }

    /// <summary>
    /// The exception with its messages withheld, unless exception messages are included, each stack cut to
    /// <paramref name="maxFrames"/> innermost frames, and what was null or zero without string literals and paths, unless
    /// those are included.
    /// </summary>
    public ExceptionDetail Exception(ExceptionDetail exception, int maxFrames)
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
            FaultingValue = exception.FaultingValue is { } value ? Value(value) : null,
            KeptStack = exception.KeptStack is { } kept ? Kept(kept, maxFrames) : null,
            InnerException = exception.InnerException is { } inner ? Exception(inner, maxFrames) : null,
        };
    }

    private KeptStackText Kept(KeptStackText stack, int maxFrames)
    {
        KeptStackText kept = includeExceptionMessages ? stack : Redaction.FramesOnly(stack);
        _exceptionMessages += ReferenceEquals(kept, stack) ? 0 : 1;
        kept = includePaths ? kept : Redaction.WithFileNames(kept);
        return kept.Lines.Count > maxFrames ? kept with { Lines = [.. kept.Lines.Take(maxFrames)] } : kept;
    }

    private FaultingValue Value(FaultingValue value)
    {
        FaultingValue kept = includeObjectContents ? value : Redaction.WithoutStringLiterals(value);
        _objectContents += ReferenceEquals(kept, value) ? 0 : 1;
        return includePaths || kept.Source is not { } source ? kept : kept with { Source = source with { File = Redaction.FileNameOf(source.File) } };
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
