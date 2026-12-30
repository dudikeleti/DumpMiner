// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Collections.Immutable;
using System.Globalization;
using System.Text.Json.Serialization;
using DumpMiner.Dumps;
using DumpMiner.Modules;
using DumpMiner.Serialization;
using Microsoft.Diagnostics.Runtime;

namespace DumpMiner.Analysis;

/// <summary>
/// One managed method of a dump: how it was compiled, where its native code is, its IL with exception clauses and
/// local variables, and which native code each IL offset became, as <c>dumpminer method --json</c> writes it.
/// </summary>
public sealed record MethodReport
{
    /// <summary>Version of the JSON format, shared by every JSON document DumpMiner writes.</summary>
    public required string SchemaVersion { get; init; }

    /// <summary>The tool that wrote the report.</summary>
    public required ToolInfo Tool { get; init; }

    /// <summary>The dump.</summary>
    public required DumpSummary Dump { get; init; }

    /// <summary>
    /// Complete when the method was read and every runtime in the dump was opened; partial when the method was read but
    /// another runtime could not be opened; failed when no runtime could be opened, with <see cref="ReasonCode"/> saying
    /// why.
    /// </summary>
    public required AnalysisStatus Status { get; init; }

    /// <summary>Why the method was not read; null when it was.</summary>
    public required OutcomeReason? ReasonCode { get; init; }

    /// <summary>The address asked for.</summary>
    public required string Address { get; init; }

    /// <summary>What the address was found to be; null when the method was not read.</summary>
    public required MethodFoundBy? FoundBy { get; init; }

    /// <summary>The method; null when it was not read.</summary>
    public required MethodRef? Method { get; init; }

    /// <summary>How the code that runs was made; null when the method was not read.</summary>
    public required MethodCompilation? Compilation { get; init; }

    /// <summary>
    /// Where the method's native code is: the hot part, then a cold part when the code was split. Empty, with
    /// <see cref="CodeNote"/> saying why, when the method has none or the dump does not say where it is.
    /// </summary>
    public required IReadOnlyList<CodeRegion> Code { get; init; }

    /// <summary>
    /// Why <see cref="Code"/> is empty, or why it does not hold the address the method was found by: that address is in
    /// another version of the method's code. Null otherwise.
    /// </summary>
    public required string? CodeNote { get; init; }

    /// <summary>The method's IL; null when it was not read, with <see cref="ILNote"/> saying why.</summary>
    public required MethodIL? IL { get; init; }

    /// <summary>Why <see cref="IL"/> is null; null when it is not.</summary>
    public required string? ILNote { get; init; }

    /// <summary>
    /// The IL the method's module defines, when the runtime compiles the method from other IL a profiler gave it, so the
    /// two can be compared; null when <see cref="IL"/> is the module's, or the module's could not be read.
    /// </summary>
    public required MethodIL? ModuleIL { get; init; }

    /// <summary>
    /// What a check of <see cref="IL"/> found, as the runtime would meet it; null, with <see cref="ILCheckNote"/> saying
    /// why, when it was not checked.
    /// </summary>
    public required ILCheck? ILCheck { get; init; }

    /// <summary>Why <see cref="ILCheck"/> is null; null when it is not.</summary>
    public required string? ILCheckNote { get; init; }

    /// <summary>
    /// Which native code each IL offset became, in the order the runtime lists it, from the runtime's debug information.
    /// Empty when <see cref="Code"/> is, and, with <see cref="ILToNativeNote"/> saying why, when the runtime kept no map
    /// of that code.
    /// </summary>
    public required IReadOnlyList<ILToNative> ILToNative { get; init; }

    /// <summary>Why <see cref="ILToNative"/> is empty although <see cref="Code"/> is not; null otherwise.</summary>
    public required string? ILToNativeNote { get; init; }

    /// <summary>The method's native code as instructions, in address order: the hot part, then the cold part; null, with <see cref="DisassemblyNote"/> saying why, when it was not decoded.</summary>
    public required MethodDisassembly? Disassembly { get; init; }

    /// <summary>Why <see cref="Disassembly"/> is null; null when it is not.</summary>
    public required string? DisassemblyNote { get; init; }

    /// <summary>
    /// The header the runtime keeps of the native code <see cref="Code"/> describes: what made it and where its GC
    /// information is, as SOS's <c>codeheader</c> prints it; null, with <see cref="CodeHeaderNote"/> saying why, when it
    /// was not read. The code's tier is that of its version in <see cref="CodeVersions"/>.
    /// </summary>
    public required NativeCodeHeader? CodeHeader { get; init; }

    /// <summary>Why <see cref="CodeHeader"/> is null; null when it is not.</summary>
    public required string? CodeHeaderNote { get; init; }

    /// <summary>
    /// Every version of native code the runtime keeps of the method, as tiered compilation and on-stack replacement made
    /// them, oldest first: the code the method started with, precompiled or quickly compiled, then those made after it.
    /// SOS's <c>dumpmd</c> prints the same version history, with the code the method started with last; null, with
    /// <see cref="CodeVersionsNote"/> saying why, when they were not read.
    /// </summary>
    public required IReadOnlyList<CodeVersion>? CodeVersions { get; init; }

    /// <summary>Why <see cref="CodeVersions"/> is null; null when it is not.</summary>
    public required string? CodeVersionsNote { get; init; }

    /// <summary>
    /// The exception handling clauses of the native code <see cref="Code"/> describes, as the JIT compiler laid them
    /// out, in the order the runtime keeps them, as SOS's <c>ehinfo</c> prints them: those of the IL it kept, and those of
    /// methods it inlined, which the method's own IL lacks; empty when the code has none; null, with
    /// <see cref="NativeExceptionClausesNote"/> saying why, when they were not read.
    /// </summary>
    public required IReadOnlyList<NativeExceptionClause>? NativeExceptionClauses { get; init; }

    /// <summary>Why <see cref="NativeExceptionClauses"/> is null, or which clauses it leaves out; null otherwise.</summary>
    public required string? NativeExceptionClausesNote { get; init; }

    /// <summary>Reads the method that <paramref name="address"/> names in an open dump.</summary>
    /// <param name="session">The open dump; it stays open.</param>
    /// <param name="address">
    /// The method's descriptor (<see cref="MethodRef.MethodDesc"/>), or an address in its native code, such as a frame's
    /// instruction pointer.
    /// </param>
    /// <exception cref="UnknownMethodException"><paramref name="address"/> is neither a method descriptor nor in a method's native code.</exception>
    public static MethodReport Read(DumpSession session, ulong address)
    {
        ArgumentNullException.ThrowIfNull(session);
        DumpSummary dump = session.Summary with { SymbolNotes = session.SymbolNotes };
        if (session.Runtime is not { } runtime)
        {
            return new MethodReport
            {
                SchemaVersion = AnalysisReport.CurrentSchemaVersion,
                Tool = ToolInfo.Current,
                Dump = dump,
                Status = AnalysisStatus.Failed,
                ReasonCode = OutcomeReason.NoRuntime,
                Address = Hex.Address(address),
                FoundBy = null,
                Method = null,
                Compilation = null,
                Code = [],
                CodeNote = null,
                IL = null,
                ILNote = null,
                ModuleIL = null,
                ILCheck = null,
                ILCheckNote = null,
                ILToNative = [],
                ILToNativeNote = null,
                Disassembly = null,
                DisassemblyNote = null,
                CodeHeader = null,
                CodeHeaderNote = null,
                CodeVersions = null,
                CodeVersionsNote = null,
                NativeExceptionClauses = null,
                NativeExceptionClausesNote = null,
            };
        }

        (ClrMethod method, MethodFoundBy foundBy) = ClrCode.MethodDescribedAt(runtime, address) is { } byHandle ? (byHandle, MethodFoundBy.MethodDesc)
            : ClrCode.MethodAt(runtime, address) is { } byCode ? (byCode, MethodFoundBy.InstructionPointer)
            : throw UnknownMethodException.At(session, address);
        (MethodIL? il, string? ilNote, byte[]? body) = MethodBodyReader.ReadWithBody(session, method);
        MethodIL? moduleIL = null;
        if (il?.Origin is MethodILOrigin.Profiler or MethodILOrigin.Rejit)
        {
            (MethodIL? own, string? ownNote, _) = MethodBodyReader.ReadModule(session, method);
            if (own is null)
            {
                // The IL of a ReJIT version a profiler gave none of its own is the module's, read the same way: this IL is the profiler's.
                string why = $"The IL the module defines is not shown beside it: {MethodBodyReader.Sentence(ownNote ?? "it could not be read.")}";
                il = il with { OriginNote = il.Origin == MethodILOrigin.Rejit ? $"A profiler gave this ReJIT version its IL. {why}" : why };
            }
            else if (own.Address != il.Address)
            {
                moduleIL = own;
            }
        }
        (ILCheck? check, string? checkNote) = ILVerification.Check(session, method, il, body);
        HotColdRegions regions = method.HotColdInfo;
        (ulong Start, ulong Size)[] code = [
            .. regions.HotSize > 0 ? [(regions.HotStart, (ulong)regions.HotSize)] : Array.Empty<(ulong, ulong)>(),
            .. regions.ColdSize > 0 ? [(regions.ColdStart, (ulong)regions.ColdSize)] : Array.Empty<(ulong, ulong)>(),
        ];
        // After tiered compilation the runtime can keep the map of another version of the code than the one it records
        // as current; such a map would point at no instruction of this code. An entry can also start where the code ends
        // (.NET Framework keeps one that runs past it), which is no instruction of this code either.
        // The wrapper of an async method, when precompiled, has a map to the IL the runtime wrote for it, not to the method's,
        // and so has the stub that calls a native method, which has no IL at all.
        bool wrapper = session.AsyncMethods?.IsWrapper(method.MethodDesc) == true;
        bool native = FatalErrors.IsPInvoke(method);
        ImmutableArray<ILToNativeMap> kept = wrapper || native ? [] : ClrCode.ILMapOf(method);
        ILToNativeMap[] map = [.. kept.Where(e => code.Any(r => e.StartAddress >= r.Start && e.StartAddress - r.Start < r.Size))];
        string? mapNote = code.Length == 0 || map.Length > 0 ? null
            : wrapper ? "This code is the wrapper that the runtime writes around an async method, for callers that want its task. It is not compiled from the method's IL: the method has another descriptor, whose code is."
            : native ? "This code is the stub that the runtime writes to call the native method. It is not compiled from IL of the module."
            : kept.Length > 0 ? "The runtime's IL-to-native map is of another version of the method's native code than the one given here, so it is left out."
            : "The runtime kept no IL-to-native map of this code.";
        (MethodDisassembly? disassembly, string? disassemblyNote) = NativeDisassembler.Disassemble(session, runtime, method, code);
        JitRecords jit = JitRecords.Read(session, runtime, method, regions, foundBy == MethodFoundBy.InstructionPointer ? address : null);
        return new MethodReport
        {
            SchemaVersion = AnalysisReport.CurrentSchemaVersion,
            Tool = ToolInfo.Current,
            Dump = dump,
            Status = RetainedAnalysis.StatusOf(dump, measured: true),
            ReasonCode = null,
            Address = Hex.Address(address),
            FoundBy = foundBy,
            Method = ClrMapping.Method(method),
            Compilation = method.CompilationType switch
            {
                MethodCompilationType.Jit => MethodCompilation.Jit,
                MethodCompilationType.Ngen => MethodCompilation.AheadOfTime,
                _ => MethodCompilation.NotCompiled,
            },
            Code = [.. code.Select((r, i) => new CodeRegion(i == 0 && regions.HotSize > 0 ? CodeRegionKind.Hot : CodeRegionKind.Cold, Hex.Address(r.Start), r.Size))],
            CodeNote = CodeNoteFor(method, code, foundBy == MethodFoundBy.InstructionPointer ? address : null),
            IL = il,
            ILNote = ilNote,
            ModuleIL = moduleIL,
            ILCheck = check,
            ILCheckNote = checkNote,
            ILToNative = [.. map.Select(static e => new ILToNative(
                e.ILOffset >= 0 ? e.ILOffset : null,
                e.ILOffset switch
                {
                    >= 0 => ILToNativeKind.IL,
                    PrologOffset => ILToNativeKind.Prolog,
                    EpilogOffset => ILToNativeKind.Epilog,
                    _ => ILToNativeKind.NoMapping,
                },
                Hex.Address(e.StartAddress),
                Hex.Address(e.EndAddress)))],
            ILToNativeNote = mapNote,
            Disassembly = disassembly,
            DisassemblyNote = disassemblyNote,
            CodeHeader = jit.Header,
            CodeHeaderNote = jit.HeaderNote,
            CodeVersions = jit.Versions,
            CodeVersionsNote = jit.VersionsNote,
            NativeExceptionClauses = WithILClauses(jit.Clauses, il, map),
            NativeExceptionClausesNote = jit.ClausesNote,
        };
    }

    // Each native clause with the IL clause it was compiled from, when the IL-to-native map leads back to one.
    private static NativeExceptionClause[]? WithILClauses(IReadOnlyList<NativeExceptionClause>? clauses, MethodIL? il, ILToNativeMap[] map) =>
        clauses is null ? null
        : il is not { ExceptionClauses.Count: > 0 } || map.Length == 0 ? [.. clauses]
        : [.. clauses.Select(c => c with { ILClause = ILClauseOf(c, il.ExceptionClauses, map) })];

    // The IL clause of the native clause's kind whose blocks hold the IL offsets the native blocks start at, the innermost
    // when several do; null when neither start maps to IL, or when two clauses of one protected block both fit, as
    // catches of different types do when the handler's start does not map. A finally the JIT compiler copied has an
    // empty protected block, so only its handler is matched. A fault can be an IL finally: once the compiler copied the
    // finally into every way out of the protected block, it keeps the clause as a fault, for an exception only.
    private static int? ILClauseOf(NativeExceptionClause clause, IReadOnlyList<ExceptionClause> il, ILToNativeMap[] map)
    {
        int? handlerAt = ILOffsetAt(map, clause.HandlerStart);
        // A protected block that starts inside the code of a map entry starts at an IL offset that the map does not have:
        // a foreach enters its block with a jump, to which the compiler gives no entry. Its handler alone is matched then.
        bool startMapped = map.Any(e => Hex.Address(e.StartAddress) == clause.TryStart);
        int? tryAt = clause.TryStart == clause.TryEnd || (!startMapped && handlerAt is not null) ? null : ILOffsetAt(map, clause.TryStart);
        if (tryAt is null && handlerAt is null)
        {
            return null;
        }

        int? found = null;
        bool tied = false;
        for (int i = 0; i < il.Count; i++)
        {
            ExceptionClause candidate = il[i];
            bool tries = tryAt is not { } t || (t >= candidate.TryOffset && t < candidate.TryOffset + candidate.TryLength);
            bool handles = handlerAt is not { } h || (h >= (candidate.FilterOffset ?? candidate.HandlerOffset) && h < candidate.HandlerOffset + candidate.HandlerLength);
            bool kind = candidate.Kind == clause.Kind || (clause.Kind == ExceptionClauseKind.Fault && candidate.Kind == ExceptionClauseKind.Finally);
            if (!(kind && tries && handles))
            {
                continue;
            }

            if (found is not { } best || (tryAt is null ? candidate.HandlerLength < il[best].HandlerLength : candidate.TryLength < il[best].TryLength))
            {
                (found, tied) = (i, false);
            }
            else if (candidate.TryOffset == il[best].TryOffset && candidate.TryLength == il[best].TryLength)
            {
                tied = true;
            }
        }

        return tied ? null : found;
    }

    // The IL offset whose native code holds the address; for a handler compiled apart, whose code starts with a prolog
    // of its own, the IL offset of the code right after that prolog. The runtime's map can list an entry twice.
    private static int? ILOffsetAt(ILToNativeMap[] map, string address)
    {
        ulong at = ulong.Parse(address.AsSpan(2), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture);
        ILToNativeMap[] ordered = [.. map.Distinct().OrderBy(static e => e.StartAddress)];
        for (int i = 0; i < ordered.Length; i++)
        {
            ILToNativeMap entry = ordered[i];
            if (at < entry.StartAddress || at >= entry.EndAddress)
            {
                continue;
            }

            if (entry.ILOffset >= 0)
            {
                return entry.ILOffset;
            }

            return entry.ILOffset == PrologOffset && i + 1 < ordered.Length && ordered[i + 1].ILOffset >= 0 ? ordered[i + 1].ILOffset : null;
        }

        return null;
    }

    private static string? CodeNoteFor(ClrMethod method, (ulong Start, ulong Size)[] code, ulong? address)
    {
        if (code.Length == 0)
        {
            return method.CompilationType == MethodCompilationType.None
                ? "The method has no native code of its own: it had not been compiled when the dump was written, or the JIT compiler only inlined it into its callers."
                : "The runtime records the method as compiled, but the dump lacks the header of its native code, so where the code is and how long it is are unknown.";
        }

        // Tiered compilation and on-stack replacement compile a method more than once; the runtime records only the
        // current version, and a frame can still run an earlier one.
        return address is { } ip && !code.Any(r => ip >= r.Start && ip - r.Start < r.Size)
            ? $"{Hex.Address(ip)} is in another version of the method's native code than the current one given here: tiered compilation or on-stack replacement compiled the method more than once, and the runtime records one version."
            : null;
    }

    // ICorDebugInfo::MappingTypes: NO_MAPPING = -1, PROLOG = -2, EPILOG = -3.
    private const int PrologOffset = -2;
    private const int EpilogOffset = -3;

    /// <summary>Where to find a method's address, for messages.</summary>
    public const string AddressHint =
        "Give a method descriptor (methodDesc of a method reference) or an address in the method's native code, such as a frame's instruction pointer.";
}

/// <summary>What the address given to <see cref="MethodReport.Read"/> was. New kinds may be added; treat an unknown one as opaque.</summary>
[JsonConverter(typeof(KebabCaseEnumConverter<MethodFoundBy>))]
public enum MethodFoundBy
{
    /// <summary>A value this version does not know, read from a document of a later version. Never written.</summary>
    Unknown = -1,

    /// <summary>The method's descriptor.</summary>
    MethodDesc,

    /// <summary>An address in the method's native code.</summary>
    InstructionPointer,
}

/// <summary>How the code of a method that runs was made. New kinds may be added; treat an unknown one as opaque.</summary>
[JsonConverter(typeof(KebabCaseEnumConverter<MethodCompilation>))]
public enum MethodCompilation
{
    /// <summary>A value this version does not know, read from a document of a later version. Never written.</summary>
    Unknown = -1,

    /// <summary>Compiled by the JIT compiler while the process ran.</summary>
    Jit,

    /// <summary>Compiled before the process ran: ReadyToRun code on .NET, an NGen image on .NET Framework.</summary>
    AheadOfTime,

    /// <summary>Not compiled: the method had not run, or its code is not in the dump.</summary>
    NotCompiled,
}

/// <summary>A range of a method's native code.</summary>
/// <param name="Kind">Which part of the code it is.</param>
/// <param name="Start">Its first byte.</param>
/// <param name="SizeBytes">Its size in bytes.</param>
public sealed record CodeRegion(CodeRegionKind Kind, string Start, ulong SizeBytes);

/// <summary>The parts native code can be split into. New kinds may be added; treat an unknown one as opaque.</summary>
[JsonConverter(typeof(KebabCaseEnumConverter<CodeRegionKind>))]
public enum CodeRegionKind
{
    /// <summary>A value this version does not know, read from a document of a later version. Never written.</summary>
    Unknown = -1,

    /// <summary>The code that runs usually; all of it when the code is not split.</summary>
    Hot,

    /// <summary>Code the compiler moved away because it rarely runs, such as exception handlers.</summary>
    Cold,
}

/// <summary>A method's IL: the IL the runtime compiles for it, which is its module's unless a profiler replaced it.</summary>
public sealed record MethodIL
{
    /// <summary>
    /// Where the IL was read: the dump, or, when the dump lacks that memory, the same build of the module found
    /// elsewhere. IL a profiler gave the method is only in the dump.
    /// </summary>
    public required ModuleFileSource Source { get; init; }

    /// <summary>
    /// Whose IL this is: the module's own, or a body a profiler gave the method while the program ran; null, with
    /// <see cref="OriginNote"/> saying why, when the dump does not tell, and the IL is the module's.
    /// </summary>
    public required MethodILOrigin? Origin { get; init; }

    /// <summary>
    /// What <see cref="Origin"/> leaves open: why it is null; that the IL of a module emitted while the program ran is
    /// kept where a profiler's body would be; that a ReJIT version compiles the module's IL, as the profiler gave it none
    /// of its own; or why the IL the module defines is not given beside a profiler's. Null when nothing is open.
    /// </summary>
    public required string? OriginNote { get; init; }

    /// <summary>The ReJIT version the IL belongs to, when <see cref="Origin"/> is <see cref="MethodILOrigin.Rejit"/>; null otherwise.</summary>
    public required int? RejitId { get; init; }

    /// <summary>
    /// Whether the module's metadata changed while the program ran, as profilers do to add the references and strings
    /// their IL uses, and whether the names here come from the changed metadata; null when the dump does not tell.
    /// </summary>
    public required MetadataChange? MetadataChange { get; init; }

    /// <summary>
    /// Why the names come from the module's own metadata although the runtime's copy may differ: why that copy could not
    /// be read, or why whether it changed is not known; null otherwise.
    /// </summary>
    public required string? MetadataNote { get; init; }

    /// <summary>Where the IL code starts in the process, after its header.</summary>
    public required string Address { get; init; }

    /// <summary>The size of the IL code in bytes.</summary>
    public required int SizeBytes { get; init; }

    /// <summary>The most values the method keeps on the evaluation stack.</summary>
    public required int MaxStack { get; init; }

    /// <summary>Whether the method's local variables start zeroed (<c>localsinit</c>).</summary>
    public required bool InitLocals { get; init; }

    /// <summary>The metadata token of the signature of the local variables (<c>0x11xxxxxx</c>); null when the method has none.</summary>
    public required string? LocalSignature { get; init; }

    /// <summary>
    /// The bytes of the signature of the local variables as the metadata stores them, in hexadecimal; null when the
    /// method has none or the metadata could not be read.
    /// </summary>
    public required string? LocalSignatureBytes { get; init; }

    /// <summary>The method body's header as the module stores it: tiny or fat, and its bytes.</summary>
    public required MethodBodyHeader Header { get; init; }

    /// <summary>Where the names in operands, clauses and locals came from; null when the module's metadata could not be read, and they are tokens.</summary>
    public required ModuleFileSource? MetadataSource { get; init; }

    /// <summary>The instructions, in order.</summary>
    public required IReadOnlyList<ILInstruction> Instructions { get; init; }

    /// <summary>The exception handling clauses, innermost first, as the method lists them.</summary>
    public required IReadOnlyList<ExceptionClause> ExceptionClauses { get; init; }

    /// <summary>The local variables, by index; empty when the method has none or their signature could not be read.</summary>
    public required IReadOnlyList<LocalVariable> Locals { get; init; }
}

/// <summary>Whose IL a method runs.</summary>
[JsonConverter(typeof(KebabCaseEnumConverter<MethodILOrigin>))]
public enum MethodILOrigin
{
    /// <summary>A value this version does not know, read from a document of a later version. Never written.</summary>
    Unknown = -1,

    /// <summary>The module's own IL, at the method's RVA.</summary>
    Module,

    /// <summary>A body a profiler gave the method with <c>ICorProfilerInfo::SetILFunctionBody</c> before it was compiled.</summary>
    Profiler,

    /// <summary>A body a profiler gave a new version of the method with ReJIT, after it had been compiled.</summary>
    Rejit,
}

/// <summary>Whether a module's metadata changed while the program ran.</summary>
[JsonConverter(typeof(KebabCaseEnumConverter<MetadataChange>))]
public enum MetadataChange
{
    /// <summary>A value this version does not know, read from a document of a later version. Never written.</summary>
    Unknown = -1,

    /// <summary>The runtime still uses the metadata of the module's file.</summary>
    Unchanged,

    /// <summary>The metadata changed and was read from the dump, so tokens added at run time have names.</summary>
    Read,

    /// <summary>
    /// The metadata changed but could not be read from the dump, so names come from the module's file and tokens
    /// added at run time stay tokens.
    /// </summary>
    Unread,
}

/// <summary>One IL instruction.</summary>
/// <param name="Offset">Its offset in the method's IL.</param>
/// <param name="OpCode">Its opcode as IL assembly writes it, such as <c>call</c> or <c>ldloc.0</c>.</param>
/// <param name="Operand">
/// Its operand as IL assembly writes it: a branch target (<c>IL_001a</c>), a number, a quoted string, or the member,
/// type or signature a token names; the token itself when the metadata could not be read. Null when it has none.
/// </param>
/// <param name="Token">The metadata token of the operand (<c>0x0Axxxxxx</c>); null when the operand is not a token.</param>
/// <param name="Bytes">Its bytes in hexadecimal, opcode then operand, as the method body stores them.</param>
public sealed record ILInstruction(int Offset, string OpCode, string? Operand, string? Token, string Bytes);

/// <summary>The header of a method body, as ECMA-335 II.25.4 lays it out.</summary>
/// <param name="Format">Tiny, one byte, or fat, twelve.</param>
/// <param name="Bytes">The header's bytes in hexadecimal, as the module stores them.</param>
/// <param name="Flags">
/// The fat header's flags, its first 12 bits: the format (0x3), whether exception sections follow the code
/// (<c>MoreSects</c>, 0x8) and whether local variables start zeroed (<c>InitLocals</c>, 0x10); null for a tiny header.
/// </param>
public sealed record MethodBodyHeader(MethodBodyFormat Format, string Bytes, int? Flags);

/// <summary>The formats of a method body's header.</summary>
[JsonConverter(typeof(KebabCaseEnumConverter<MethodBodyFormat>))]
public enum MethodBodyFormat
{
    /// <summary>A value this version does not know, read from a document of a later version. Never written.</summary>
    Unknown = -1,

    /// <summary>One byte: code of at most 63 bytes, at most 8 stack values, no local variables, no exception clauses.</summary>
    Tiny,

    /// <summary>Twelve bytes: flags, the most stack values, the code's size and the local variables' signature.</summary>
    Fat,
}

/// <summary>An exception handling clause of a method's IL.</summary>
/// <param name="Kind">What the handler does.</param>
/// <param name="TryOffset">Where the protected block starts.</param>
/// <param name="TryLength">The protected block's length in bytes.</param>
/// <param name="HandlerOffset">Where the handler starts.</param>
/// <param name="HandlerLength">The handler's length in bytes.</param>
/// <param name="CatchType">The exception type a catch clause handles; null for other clauses.</param>
/// <param name="FilterOffset">Where a filter clause's filter starts; null for other clauses.</param>
/// <param name="Flags">
/// The clause's flags as stored: 0 for a catch, 1 for a filter (<c>COR_ILEXCEPTION_CLAUSE_FILTER</c>), 2 for a
/// finally, 4 for a fault.
/// </param>
/// <param name="ClassToken">The metadata token of the type a catch clause handles, as stored; null for other clauses.</param>
/// <param name="Fat">Whether the clause is stored in the fat form, 24 bytes, rather than the small one, 12.</param>
/// <param name="Bytes">The clause's bytes in hexadecimal, as the method body stores them.</param>
public sealed record ExceptionClause(
    ExceptionClauseKind Kind, int TryOffset, int TryLength, int HandlerOffset, int HandlerLength, string? CatchType, int? FilterOffset, int Flags, string? ClassToken, bool Fat, string Bytes);

/// <summary>Kinds of exception handling clause. New kinds may be added; treat an unknown one as opaque.</summary>
[JsonConverter(typeof(KebabCaseEnumConverter<ExceptionClauseKind>))]
public enum ExceptionClauseKind
{
    /// <summary>A value this version does not know, read from a document of a later version. Never written.</summary>
    Unknown = -1,

    /// <summary>Handles exceptions of one type.</summary>
    Catch,

    /// <summary>Handles the exceptions its filter accepts.</summary>
    Filter,

    /// <summary>Runs whenever the protected block is left.</summary>
    Finally,

    /// <summary>Runs when the protected block is left by an exception.</summary>
    Fault,
}

/// <summary>A local variable of a method.</summary>
/// <param name="Index">Its index, as <c>ldloc</c> takes it.</param>
/// <param name="Type">Its type, as IL assembly writes it; the signature's bytes in hexadecimal when it could not be read.</param>
/// <param name="Pinned">Whether it pins what it references.</param>
/// <param name="ByRef">Whether it is a managed reference (<c>ref</c>).</param>
/// <param name="Bytes">Its part of the local variables' signature, in hexadecimal, as the metadata stores it.</param>
public sealed record LocalVariable(int Index, string Type, bool Pinned, bool ByRef, string Bytes);

/// <summary>The header the runtime keeps of a method's native code.</summary>
/// <param name="Start">Where the code starts.</param>
/// <param name="SizeBytes">Its size in bytes, the rarely run part included.</param>
/// <param name="MadeBy">What made the code; null when the runtime did not say, or names a maker this version does not know.</param>
/// <param name="GCInfo">Where the information is that tells the garbage collector which slots and registers hold references at each instruction.</param>
/// <param name="StopPoints">
/// Where that information lets the runtime stop the code for a garbage collection; null when it was not read, and
/// <paramref name="StopPointsNote"/> says why.
/// </param>
/// <param name="StopPointsNote">Why <paramref name="StopPoints"/> was not read; null when it was.</param>
public sealed record NativeCodeHeader(string Start, ulong SizeBytes, NativeCodeMaker? MadeBy, string GCInfo, GCStopPoints? StopPoints, string? StopPointsNote);

/// <summary>
/// Where the runtime can stop a method's native code for a garbage collection, as the code's GC information records it,
/// which SOS's <c>gcinfo</c> prints as safe points and interruptible ranges. Only there does the runtime report exactly
/// what a frame that runs the code holds; it never stops the code elsewhere, as in the prolog and the epilogs.
/// </summary>
/// <param name="SafePoints">
/// The return addresses of the calls the code can be stopped at while the call runs, in order: a method without
/// interruptible ranges is stopped only at these. The compiler lists only the calls across which a register or a slot
/// it tracks holds a reference; at its other calls the runtime reports the slots it does not track.
/// </param>
/// <param name="InterruptibleRanges">The ranges of code compiled to be interruptible, which can be stopped at any of their instructions, in order.</param>
public sealed record GCStopPoints(IReadOnlyList<string> SafePoints, IReadOnlyList<CodeRange> InterruptibleRanges);

/// <summary>A range of native code.</summary>
/// <param name="Start">Its first byte.</param>
/// <param name="End">The byte after its last.</param>
public sealed record CodeRange(string Start, string End);

/// <summary>What made a method's native code. New kinds may be added; treat an unknown one as opaque.</summary>
[JsonConverter(typeof(KebabCaseEnumConverter<NativeCodeMaker>))]
public enum NativeCodeMaker
{
    /// <summary>A value this version does not know, read from a document of a later version. Never written.</summary>
    Unknown = -1,

    /// <summary>The JIT compiler, while the process ran.</summary>
    Jit,

    /// <summary>A compiler before the process ran: ReadyToRun code on .NET, an NGen image on .NET Framework.</summary>
    Precompiled,

    /// <summary>The runtime's interpreter.</summary>
    Interpreter,
}

/// <summary>A version of a method's native code that the runtime keeps.</summary>
/// <param name="Start">Where the code starts.</param>
/// <param name="SizeBytes">Its size in bytes; null when the dump lacks the code's header.</param>
/// <param name="Tier">The tier it was compiled at; null when the runtime names a tier this version does not know.</param>
/// <param name="Current">Whether it is the code the runtime calls now, the code the report's <c>code</c> describes.</param>
/// <param name="HoldsAddress">Whether the address the method was found by is in it.</param>
public sealed record CodeVersion(string Start, ulong? SizeBytes, CodeTier? Tier, bool Current, bool HoldsAddress);

/// <summary>
/// An exception handling clause of a method's native code, as the JIT compiler laid it out: the native code that the
/// clause protects and its handler. Each end is exclusive. A handler is often compiled apart from the method's body, as
/// a funclet after it.
/// </summary>
/// <param name="Kind">What the handler is.</param>
/// <param name="TryStart">Where the protected code starts.</param>
/// <param name="TryEnd">Where it ends.</param>
/// <param name="HandlerStart">Where the handler starts.</param>
/// <param name="HandlerEnd">Where it ends.</param>
/// <param name="FilterStart">Where a filter starts; null for other kinds.</param>
/// <param name="CatchType">The type a catch handler catches, or its metadata token when the runtime cannot name it; null for other kinds.</param>
/// <param name="CatchesAll">Whether a catch handler catches every exception, as <c>catch (object)</c> does.</param>
/// <param name="Duplicate">
/// Whether the runtime lists the clause again for code compiled apart: for a handler that is a funclet, as runtimes
/// before .NET 9 do, or for a <c>finally</c> the JIT compiler also copied into the protected code, whose own protected
/// code is then empty and starts where its handler does.
/// </param>
/// <param name="ILClause">
/// The IL clause it was compiled from, by its index in <see cref="MethodIL.ExceptionClauses"/>: the clause of that kind
/// whose blocks hold the IL offsets the native blocks start at, the innermost when several do. A fault can come from a
/// finally, which the JIT compiler copied into every way out of the protected block and kept for an exception only.
/// Null when the IL was not read, the runtime kept no map from IL to native code, or no clause matches, as for a clause
/// of an inlined method.
/// </param>
public sealed record NativeExceptionClause(
    ExceptionClauseKind Kind, string TryStart, string TryEnd, string HandlerStart, string HandlerEnd, string? FilterStart, string? CatchType, bool CatchesAll, bool Duplicate, int? ILClause = null);

/// <summary>The native code one IL offset, or a part of the method without one, became.</summary>
/// <param name="ILOffset">The IL offset; null for the other kinds.</param>
/// <param name="Kind">What the code is.</param>
/// <param name="Start">The code's first byte.</param>
/// <param name="End">The address just past the code's last byte; equal to <paramref name="Start"/> when the IL became no code of its own.</param>
public sealed record ILToNative(int? ILOffset, ILToNativeKind Kind, string Start, string End);

/// <summary>What a range of native code is. New kinds may be added; treat an unknown one as opaque.</summary>
[JsonConverter(typeof(KebabCaseEnumConverter<ILToNativeKind>))]
public enum ILToNativeKind
{
    /// <summary>A value this version does not know, read from a document of a later version. Never written.</summary>
    Unknown = -1,

    /// <summary>Code for the IL at an offset.</summary>
    IL,

    /// <summary>The prolog, which sets up the frame before the first IL instruction runs.</summary>
    Prolog,

    /// <summary>An epilog, which tears the frame down before the method returns.</summary>
    Epilog,

    /// <summary>Code the compiler made for no IL offset, such as a call to a helper.</summary>
    NoMapping,
}

/// <summary>A method's native code, decoded.</summary>
public sealed record MethodDisassembly
{
    /// <summary>The processor the code is for: <c>x64</c> or <c>x86</c>.</summary>
    public required string Architecture { get; init; }

    /// <summary>
    /// Where the code was read: the dump, or, for code compiled ahead of time that the dump lacks, the same build of its
    /// module found elsewhere.
    /// </summary>
    public required ModuleFileSource Source { get; init; }

    /// <summary>The instructions, in address order.</summary>
    public required IReadOnlyList<NativeInstruction> Instructions { get; init; }
}

/// <summary>One instruction of native code.</summary>
/// <param name="Address">Where it is.</param>
/// <param name="Bytes">Its bytes in hexadecimal.</param>
/// <param name="Text">The instruction in MASM syntax, with addresses in hexadecimal; <c>(bad)</c> when the bytes are no instruction.</param>
/// <param name="Target">What a call, or a jump out of the method, reaches; null for other instructions and for a call through a register.</param>
public sealed record NativeInstruction(string Address, string Bytes, string Text, CallTarget? Target);

/// <summary>What a call, or a jump out of a method, reaches.</summary>
public sealed record CallTarget
{
    /// <summary>The address the instruction transfers to; null when it goes through a cell the dump lacks.</summary>
    public required string? Address { get; init; }

    /// <summary>The indirection cell the instruction reads the address from; null when it names the address itself.</summary>
    public required string? Cell { get; init; }

    /// <summary>The method reached; null when the address is a JIT helper or was not recognized.</summary>
    public required MethodRef? Method { get; init; }

    /// <summary>The name of the JIT helper reached, such as <c>CORINFO_HELP_NEWSFAST</c>; null otherwise.</summary>
    public required string? Helper { get; init; }

    /// <summary>
    /// Whether the address is a precode stub that leads to <see cref="Method"/>: the method had not been compiled when the
    /// caller was, or the call goes through the stub to allow a later version of its code.
    /// </summary>
    public required bool ThroughStub { get; init; }
}

/// <summary>An address is neither a method descriptor nor in a method's native code.</summary>
public sealed class UnknownMethodException : Exception
{
    /// <summary>Creates the exception for <paramref name="address"/>.</summary>
    public UnknownMethodException(ulong address)
        : base($"{Hex.Address(address)} is neither a method descriptor nor an address in a method's native code.") => Address = address;

    /// <inheritdoc/>
    public UnknownMethodException()
    {
    }

    // ClrMD names no dynamic method, such as the code of a compiled regular expression; the runtime's library does.
    internal static UnknownMethodException At(DumpSession session, ulong address) =>
        session.Dac?.MethodAt(address) is { Name: { } name }
            ? new UnknownMethodException(
                address,
                $"{Hex.Address(address)} is in the native code of {name[..(name.IndexOf('(') is >= 0 and var open ? open : name.Length)]}, a dynamic method the program made while it ran, such as a compiled regular expression's. No module defines it, so DumpMiner reads no metadata, IL or code of it.")
            : new UnknownMethodException(address);

    private UnknownMethodException(ulong address, string message)
        : base(message) => (Address, InDynamicMethod) = (address, true);

    /// <inheritdoc/>
    public UnknownMethodException(string message)
        : base(message)
    {
    }

    /// <inheritdoc/>
    public UnknownMethodException(string message, Exception innerException)
        : base(message, innerException)
    {
    }

    /// <summary>The address asked for.</summary>
    public ulong Address { get; }

    /// <summary>Whether the address is in the native code of a dynamic method, whose code DumpMiner does not read; another address will not help.</summary>
    public bool InDynamicMethod { get; }
}
