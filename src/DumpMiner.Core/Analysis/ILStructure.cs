// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Buffers.Binary;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;

namespace DumpMiner.Analysis;

/// <summary>
/// The checks of a method body that ILVerify does not make, as the runtime makes them before or while it compiles the
/// method: the header, the signature of the local variables, the range of every token, and how the exception handling
/// clauses lie and nest (ECMA-335 I.12.4.2.7 and II.19), as the JIT compiler rejects what breaks them.
/// </summary>
internal static class ILStructure
{
    private const string InvalidProgram = "System.InvalidProgramException";
    private const string BadImageFormat = "System.BadImageFormatException";
    private const byte LocalSignature = 0x07;
    private const int FatHeaderWords = 3;

    /// <summary>
    /// The problems of the body's header, read from <paramref name="body"/> as stored: the format the first bits say and
    /// the size of a fat header. The runtime rejects such a body before the JIT compiler sees it.
    /// </summary>
    public static IEnumerable<ILProblem> Header(ReadOnlySpan<byte> body)
    {
        if (body.IsEmpty)
        {
            return [Problem(null, "BodyHeader", "The method body is empty: it has no header.", BadImageFormat)];
        }

        int format = body[0] & 0x3;
        if (format == 0x2)
        {
            return [];
        }

        if (format != 0x3)
        {
            return [Problem(null, "BodyHeader", $"The header's first two bits are {format}: neither a tiny header (2) nor a fat one (3).", BadImageFormat)];
        }

        if (body.Length < 12)
        {
            return [Problem(null, "BodyHeader", $"The fat header needs 12 bytes, but the body has {body.Length}.", BadImageFormat)];
        }

        int words = BinaryPrimitives.ReadUInt16LittleEndian(body) >> 12;
        long code = BinaryPrimitives.ReadUInt32LittleEndian(body[4..]);
        return words < FatHeaderWords
            ? [Problem(null, "BodyHeader", $"The fat header says it is {words * 4} bytes long; a fat header is at least 12.", BadImageFormat)]
            : words * 4 + code > body.Length
                ? [Problem(null, "BodyHeader", $"The header says the code is {code:N0} bytes, but the body holds {Math.Max(body.Length - words * 4, 0):N0} after the header.", BadImageFormat)]
                : [];
    }

    /// <summary>
    /// The problems of the signature of the local variables: a token of another table or past its end, or a blob that is
    /// no local signature. The runtime rejects such a method with <c>BadImageFormatException</c>, "Bad IL format.".
    /// Without <paramref name="rowsWhenRead"/>, a token past the end of its table goes to <paramref name="unread"/>, as in
    /// <see cref="Tokens"/>.
    /// </summary>
    public static IEnumerable<ILProblem> Locals(MethodIL il, MetadataReader metadata, bool rowsWhenRead, Action<string> unread)
    {
        if (il.LocalSignature is not { } text)
        {
            yield break;
        }

        int token = Convert.ToInt32(text, 16);
        string? problem = null;
        if (token >> 24 != 0x11)
        {
            problem = $"The local variables' signature token {text} is not of the StandAloneSig table (0x11).";
        }
        else if ((token & 0xFFFFFF) is var row && (row == 0 || row > metadata.GetTableRowCount(TableIndex.StandAloneSig)))
        {
            if (row != 0 && !rowsWhenRead)
            {
                unread(text);
                yield break;
            }

            problem = $"The local variables' signature token {text} is past the end of the StandAloneSig table, which has {metadata.GetTableRowCount(TableIndex.StandAloneSig)} rows.";
        }
        else
        {
            BlobReader blob = metadata.GetBlobReader(metadata.GetStandaloneSignature(MetadataTokens.StandaloneSignatureHandle(token & 0xFFFFFF)).Signature);
            if (blob.Length == 0 || blob.ReadByte() != LocalSignature)
            {
                problem = $"The signature {text} names is not a local variables' signature: it does not start with 0x07.";
            }
            else if (blob.TryReadCompressedInteger(out int count) && count == 0 && blob.RemainingBytes == 0)
            {
                // ECMA-335 asks for at least one local, but the runtime compiles a signature of none, as Reflection.Emit
                // writes for a method without locals.
            }
            else
            {
                try
                {
                    blob.Reset();
                    _ = new SignatureDecoder<int, object?>(CountingProvider.Instance, metadata, null).DecodeLocalSignature(ref blob);
                }
                catch (BadImageFormatException ex)
                {
                    problem = $"The local variables' signature {text} does not decode: {ex.Message}";
                }
            }
        }

        if (problem is not null)
        {
            yield return Problem(null, "LocalSignature", problem, BadImageFormat) with { Token = text };
        }
    }

    /// <summary>
    /// The tokens of the instructions that are past the end of their table, which the runtime rejects as bad tokens.
    /// Without <paramref name="rowsWhenRead"/>, the metadata read is the module's file, which lacks what a profiler added
    /// while the program ran, so such tokens, and those of the types the clauses catch, go to <paramref name="unread"/>
    /// rather than being reported.
    /// </summary>
    public static IEnumerable<ILProblem> Tokens(MethodIL il, MetadataReader metadata, bool rowsWhenRead, Action<string> unread)
    {
        foreach (ILInstruction instruction in il.Instructions)
        {
            if (instruction.Token is not { } text)
            {
                continue;
            }

            int token = Convert.ToInt32(text, 16);
            int row = token & 0xFFFFFF;
            bool userString = token >> 24 == 0x70;
            int rows = userString ? metadata.GetHeapSize(HeapIndex.UserString) : TableOf(token) is { } table ? metadata.GetTableRowCount(table) : -1;
            if (rows < 0)
            {
                yield return Problem(instruction.Offset, "TokenTable", $"The token {text} of {instruction.OpCode} is of no metadata table.", BadImageFormat) with { Token = text };
            }
            else if (userString ? row >= rows : row == 0 || row > rows)
            {
                if (!rowsWhenRead)
                {
                    unread(text);
                }
                else
                {
                    string message = userString
                        ? $"The string token {text} of {instruction.OpCode} is past the end of the user strings, {rows:N0} bytes."
                        : $"The token {text} of {instruction.OpCode} is past the end of its table, which has {rows:N0} rows.";
                    yield return Problem(instruction.Offset, "TokenRange", message, BadImageFormat) with { Token = text };
                }
            }
        }

        if (rowsWhenRead)
        {
            // ILVerify reports a catch of a type that no row defines.
            yield break;
        }

        foreach (ExceptionClause clause in il.ExceptionClauses)
        {
            if (clause.ClassToken is { } text && Convert.ToInt32(text, 16) is var token
                && (token >> 24) is 0x01 or 0x02 or 0x1B
                && (token & 0xFFFFFF) > metadata.GetTableRowCount((TableIndex)(token >> 24)))
            {
                unread(text);
            }
        }
    }

    /// <summary>
    /// The problems of how the exception handling clauses lie: a kind the runtime does not know, a catch of no type, an
    /// empty block or one that cuts an instruction, blocks that overlap without one holding the other, a clause whose
    /// parts are not in the same block, an inner clause listed after the clause it is nested in, and a filter that does
    /// not end with its only <c>endfilter</c>. Adapted from ILVerify's checks of exception regions (dotnet/runtime, MIT),
    /// which its released versions lack.
    /// </summary>
    public static IEnumerable<ILProblem> Clauses(MethodIL il)
    {
        var problems = new List<ILProblem>();
        if (il.ExceptionClauses.Count > 0)
        {
            new ClauseCheck(il, problems).Run();
        }

        return problems;
    }

    private static ILProblem Problem(int? offset, string code, string message, string exception) =>
        new(offset, ILProblemEffect.Rejected, code, message, Found: null, Expected: null, Token: null, exception);

    // The tables an instruction's token can be of: TypeRef, TypeDef, Field, MethodDef, MemberRef, StandAloneSig (calli),
    // TypeSpec and MethodSpec.
    private static TableIndex? TableOf(int token) => (token >> 24) is 0x01 or 0x02 or 0x04 or 0x06 or 0x0A or 0x11 or 0x1B or 0x2B
        ? (TableIndex)(token >> 24)
        : null;

    private enum RegionKind
    {
        Try,
        Handler,
        Filter,
    }

    private struct Region(int start, int end, RegionKind kind, int clause)
    {
        public readonly int Start = start;
        public readonly int End = end;
        public readonly RegionKind Kind = kind;
        public readonly int Clause = clause;
        public int Parent = -1;
        public int EnclosingTry = int.MaxValue;

        public readonly bool IsEmpty => Start >= End;

        public readonly bool Overlaps(Region other) => !IsEmpty && !other.IsEmpty && Start < other.End && other.Start < End;

        public readonly bool SameBounds(Region other) => Start == other.Start && End == other.End;
    }

    private struct ClauseLayout(ExceptionClauseKind kind)
    {
        public readonly ExceptionClauseKind Kind = kind;
        public int Try = -1;
        public int Handler = -1;
        public int Filter = -1;
        public bool Overlap;

        public readonly bool HasFilter => Kind == ExceptionClauseKind.Filter;

        public readonly bool CanShareTry => Kind is ExceptionClauseKind.Catch or ExceptionClauseKind.Filter;
    }

    private sealed class ClauseCheck(MethodIL il, List<ILProblem> problems)
    {
        private readonly HashSet<int> _starts = [.. il.Instructions.Select(static i => i.Offset)];
        private readonly int[] _endfilters = [.. il.Instructions.Where(static i => i.OpCode == "endfilter").Select(static i => i.Offset)];

        public void Run()
        {
            var clauses = new ClauseLayout[il.ExceptionClauses.Count];
            var regions = new List<Region>(clauses.Length * 2);
            for (int i = 0; i < clauses.Length; i++)
            {
                ExceptionClause clause = il.ExceptionClauses[i];
                clauses[i] = new ClauseLayout(clause.Kind);
                if (clause.Kind == ExceptionClauseKind.Unknown)
                {
                    Report(clause.TryOffset, "EHClauseKind", $"Clause {i + 1}'s flags are 0x{clause.Flags:x}: neither a catch (0), a filter (1), a finally (2) nor a fault (4).");
                    continue;
                }

                if (clause.Kind == ExceptionClauseKind.Catch && clause.ClassToken is null or "0x00000000")
                {
                    Report(clause.HandlerOffset, "EHClauseCatchType", $"Clause {i + 1} is a catch of no type: its type token is 0.");
                }

                var tryRegion = new Region(clause.TryOffset, clause.TryOffset + clause.TryLength, RegionKind.Try, i);
                var handler = new Region(clause.HandlerOffset, clause.HandlerOffset + clause.HandlerLength, RegionKind.Handler, i);
                Region filter = clause.FilterOffset is { } filterAt ? new Region(filterAt, clause.HandlerOffset, RegionKind.Filter, i) : default;
                bool inRange = InRange(tryRegion) & InRange(handler) & (!clauses[i].HasFilter || InRange(filter));
                if (!inRange)
                {
                    // ILVerify reports a block past the end of the code (EHClauseOutOfRange).
                    continue;
                }

                Bounds(tryRegion);
                Bounds(handler);
                if (clauses[i].HasFilter)
                {
                    Bounds(filter);
                    FilterEnd(filter);
                }

                if (tryRegion.IsEmpty || handler.IsEmpty)
                {
                    continue;
                }

                if (tryRegion.Overlaps(handler) || (clauses[i].HasFilter && tryRegion.Overlaps(filter)))
                {
                    Report(tryRegion.Start, "EHClauseOverlap", $"Clause {i + 1}'s protected block overlaps its own {(tryRegion.Overlaps(handler) ? "handler" : "filter")}.");
                    continue;
                }

                regions.Add(tryRegion);
                regions.Add(handler);
                if (clauses[i].HasFilter)
                {
                    regions.Add(filter);
                }
            }

            FindParents(clauses, regions);
            Relations(clauses, regions);
        }

        private bool InRange(Region region) => region.Start >= 0 && region.End <= il.SizeBytes && region.Start <= region.End;

        private void Bounds(Region region)
        {
            if (region.IsEmpty)
            {
                Report(region.Start, "EHClauseEmpty", $"Clause {region.Clause + 1}'s {Name(region.Kind)} is empty.");
            }
            else if (!_starts.Contains(region.Start) || (region.End != il.SizeBytes && !_starts.Contains(region.End)))
            {
                Report(region.Start, "EHClauseBoundary", $"Clause {region.Clause + 1}'s {Name(region.Kind)} {(_starts.Contains(region.Start) ? "ends" : "starts")} inside an instruction.");
            }
        }

        private void FilterEnd(Region filter)
        {
            // I.12.4.2.7 and III.3.34: exactly one endfilter, lexically last.
            int last = filter.End - 2;
            int first = Array.BinarySearch(_endfilters, filter.Start);
            first = first < 0 ? ~first : first;
            if (filter.IsEmpty || !_starts.Contains(last) || Array.IndexOf(_endfilters, last) < 0 || first >= _endfilters.Length || _endfilters[first] != last)
            {
                Report(filter.Start, "EHClauseFilterEnd", $"Clause {filter.Clause + 1}'s filter does not end with its one endfilter.");
            }
        }

        private void FindParents(ClauseLayout[] clauses, List<Region> regions)
        {
            regions.Sort(static (a, b) =>
            {
                int result = a.Start.CompareTo(b.Start);
                if (result == 0)
                {
                    result = b.End.CompareTo(a.End);
                }

                if (result == 0)
                {
                    result = ((int)a.Kind).CompareTo((int)b.Kind);
                }

                return result == 0 ? a.Clause.CompareTo(b.Clause) : result;
            });

            var stack = new Stack<int>();
            int previousEntry = -1;
            for (int i = 0; i < regions.Count; i++)
            {
                Region region = regions[i];
                switch (region.Kind)
                {
                    case RegionKind.Try:
                        clauses[region.Clause].Try = i;
                        break;
                    case RegionKind.Handler:
                        clauses[region.Clause].Handler = i;
                        break;
                    default:
                        clauses[region.Clause].Filter = i;
                        break;
                }

                // II.19: no two filters or handlers start at one offset, even when a try between them keeps them apart.
                if (region.Kind != RegionKind.Try)
                {
                    if (previousEntry >= 0 && regions[previousEntry].Start == region.Start)
                    {
                        Overlap(clauses, region, regions[previousEntry]);
                    }

                    previousEntry = i;
                }

                while (stack.Count != 0 && region.Start >= regions[stack.Peek()].End)
                {
                    stack.Pop();
                }

                while (stack.Count != 0 && region.End > regions[stack.Peek()].End)
                {
                    Overlap(clauses, region, regions[stack.Pop()]);
                }

                if (stack.Count != 0)
                {
                    int parentIndex = stack.Peek();
                    Region parent = regions[parentIndex];
                    if (region.SameBounds(parent))
                    {
                        if (region.Kind == RegionKind.Try && parent.Kind == RegionKind.Try)
                        {
                            if (!clauses[region.Clause].CanShareTry || !clauses[parent.Clause].CanShareTry)
                            {
                                Overlap(clauses, region, parent);
                            }

                            clauses[region.Clause].Try = parentIndex;
                        }
                        else
                        {
                            Overlap(clauses, region, parent);
                        }

                        continue;
                    }

                    region.Parent = parentIndex;
                    region.EnclosingTry = parent.Kind == RegionKind.Try ? Math.Min(parent.EnclosingTry, parent.Clause) : parent.EnclosingTry;
                }

                regions[i] = region;
                stack.Push(i);
            }
        }

        private void Overlap(ClauseLayout[] clauses, Region region, Region other)
        {
            if (!clauses[region.Clause].Overlap)
            {
                Report(region.Start, "EHClauseOverlap", region.Clause == other.Clause
                    ? $"Clause {region.Clause + 1}'s {Name(region.Kind)} overlaps its own {Name(other.Kind)}."
                    : $"Clause {region.Clause + 1}'s {Name(region.Kind)} overlaps clause {other.Clause + 1}'s {Name(other.Kind)} without one holding the other{(region.SameBounds(other) ? ", or shares it where only catches and filters may share a protected block" : string.Empty)}.");
            }

            clauses[region.Clause].Overlap = true;
            clauses[other.Clause].Overlap = true;
        }

        private void Relations(ClauseLayout[] clauses, List<Region> regions)
        {
            for (int i = 0; i < clauses.Length; i++)
            {
                ClauseLayout clause = clauses[i];
                if (clause.Try < 0 || clause.Overlap)
                {
                    continue;
                }

                int at = regions[clause.Try].Start;
                int parent = regions[clause.Try].Parent;
                int handlerParent = regions[clause.Handler].Parent;
                int filterParent = clause.HasFilter ? regions[clause.Filter].Parent : -1;

                // I.12.4.2.7: every part of a clause is in the same block.
                if (parent != handlerParent || (clause.HasFilter && parent != filterParent))
                {
                    bool sharedTry =
                        (handlerParent >= 0 && clauses[regions[handlerParent].Clause].Try == clause.Try) ||
                        (filterParent >= 0 && clauses[regions[filterParent].Clause].Try == clause.Try);
                    Report(at, sharedTry ? "EHClauseOverlap" : "EHClauseNesting", sharedTry
                        ? $"Clause {i + 1}'s handler is inside the protected block it shares with another clause."
                        : $"The parts of clause {i + 1} are not in the same block: its protected block, handler or filter crosses into another clause's block.");
                    continue;
                }

                if (parent >= 0 && regions[parent].Kind == RegionKind.Filter)
                {
                    Report(at, "EHClauseNesting", $"Clause {i + 1} is inside a filter, where no protected block may be.");
                    continue;
                }

                if (i >= regions[clause.Try].EnclosingTry)
                {
                    Report(at, "EHClauseOrder", $"Clause {i + 1} is nested in the protected block of clause {regions[clause.Try].EnclosingTry + 1}, so it must come before it in the table.");
                }
            }
        }

        private void Report(int offset, string code, string message) =>
            problems.Add(Problem(offset, code, message, InvalidProgram));

        private static string Name(RegionKind kind) => kind switch
        {
            RegionKind.Try => "protected block",
            RegionKind.Handler => "handler",
            _ => "filter",
        };
    }

    // Decodes a signature for its shape only: whether it is well formed.
    private sealed class CountingProvider : ISignatureTypeProvider<int, object?>
    {
        public static readonly CountingProvider Instance = new();

        public int GetArrayType(int elementType, ArrayShape shape) => 0;

        public int GetByReferenceType(int elementType) => 0;

        public int GetFunctionPointerType(MethodSignature<int> signature) => 0;

        public int GetGenericInstantiation(int genericType, System.Collections.Immutable.ImmutableArray<int> typeArguments) => 0;

        public int GetGenericMethodParameter(object? genericContext, int index) => 0;

        public int GetGenericTypeParameter(object? genericContext, int index) => 0;

        public int GetModifiedType(int modifier, int unmodifiedType, bool isRequired) => 0;

        public int GetPinnedType(int elementType) => 0;

        public int GetPointerType(int elementType) => 0;

        public int GetPrimitiveType(PrimitiveTypeCode typeCode) => 0;

        public int GetSZArrayType(int elementType) => 0;

        public int GetTypeFromDefinition(MetadataReader reader, TypeDefinitionHandle handle, byte rawTypeKind) => 0;

        public int GetTypeFromReference(MetadataReader reader, TypeReferenceHandle handle, byte rawTypeKind) => 0;

        public int GetTypeFromSpecification(MetadataReader reader, object? genericContext, TypeSpecificationHandle handle, byte rawTypeKind) => 0;
    }
}
