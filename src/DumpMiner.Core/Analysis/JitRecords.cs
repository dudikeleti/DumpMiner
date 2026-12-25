// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Runtime.InteropServices;
using DumpMiner.Dumps;
using Microsoft.Diagnostics.Runtime;

namespace DumpMiner.Analysis;

/// <summary>
/// What the runtime records of a method's native code beyond the code itself, read through its data access library as
/// SOS reads it: the code's header, the versions tiered compilation made, and the exception handling clauses.
/// </summary>
internal sealed record JitRecords(
    NativeCodeHeader? Header,
    string? HeaderNote,
    IReadOnlyList<CodeVersion>? Versions,
    string? VersionsNote,
    IReadOnlyList<NativeExceptionClause>? Clauses,
    string? ClausesNote)
{
    private const string NoCode = "The method has no native code of its own.";

    /// <summary>Reads the records of <paramref name="method"/>'s current native code, laid out in <paramref name="regions"/>.</summary>
    /// <param name="session">The open dump.</param>
    /// <param name="runtime">The runtime the method belongs to.</param>
    /// <param name="method">The method.</param>
    /// <param name="regions">Where its current native code is.</param>
    /// <param name="address">The address in native code the method was found by, if it was found by one.</param>
    public static JitRecords Read(DumpSession session, ClrRuntime runtime, ClrMethod method, HotColdRegions regions, ulong? address)
    {
        if (session.Dac is not { } dac)
        {
            string note = $"DumpMiner reads these records through the runtime's data access library, which it does not use for this dump. {session.DacFailure}";
            return new JitRecords(null, note, null, note, null, note);
        }

        ulong start = regions.HotSize > 0 ? regions.HotStart : regions.ColdStart;
        // The current code can be split in two parts; any other version is one range.
        bool Holds(DacCodeVersion version) => address is { } ip && (version.Start == start
            ? (ip >= regions.HotStart && ip - regions.HotStart < regions.HotSize) || (ip >= regions.ColdStart && ip - regions.ColdStart < regions.ColdSize)
            : version.Size is { } size && ip >= version.Start && ip - version.Start < size);
        IReadOnlyList<CodeVersion>? versions = dac.CodeVersions(method.MethodDesc) is { } found
            ? [.. found.Select(v => new CodeVersion(Hex.Address(v.Start), v.Size, v.Tier.Reported(), Current: v.Start == start && start != 0, HoldsAddress: Holds(v)))]
            : null;
        string? versionsNote = versions is null ? "The runtime's data access library keeps no record of the method's versions of native code: a runtime before .NET Core 3.0 has none." : null;
        if (start == 0)
        {
            return new JitRecords(null, NoCode, versions, versionsNote, null, NoCode);
        }

        DacCodeHeader? header = dac.CodeHeaderAt(start);
        NativeCodeHeader? reported = header is null ? null : new NativeCodeHeader(
            Hex.Address(header.Start),
            header.Size,
            header.Kind switch
            {
                DacJitKind.Jit => NativeCodeMaker.Jit,
                DacJitKind.Precompiled => NativeCodeMaker.Precompiled,
                DacJitKind.Interpreter => NativeCodeMaker.Interpreter,
                _ => null,
            },
            Hex.Address(header.GCInfo),
            StopPoints(session, dac, runtime, header, out string? stopPointsNote),
            stopPointsNote);
        const string HeaderMissing = "The dump lacks the header the runtime keeps of the method's native code.";
        if (dac.ExceptionClauses(start) is not { } clauses)
        {
            return new JitRecords(reported, reported is null ? HeaderMissing : null, versions, versionsNote, null, "The dump lacks the exception handling clauses the runtime keeps of the method's native code.");
        }

        // Offsets count through the code as if its rarely run part followed the rest at once.
        uint hotSize = header?.HotSize ?? regions.HotSize;
        ulong coldStart = header is { ColdSize: > 0 } ? header.ColdStart : regions.ColdStart;
        string At(ulong offset) => Hex.Address(offset < hotSize || coldStart == 0 ? start + offset : coldStart + (offset - hotSize));
        Dictionary<ulong, Dictionary<int, ulong>> tokens = [];
        NativeExceptionClause[] known = [.. clauses.Where(static c => c.Kind is not DacClauseKind.Unknown).Select(c => new NativeExceptionClause(
            c.Kind switch
            {
                DacClauseKind.Typed => ExceptionClauseKind.Catch,
                DacClauseKind.Filter => ExceptionClauseKind.Filter,
                DacClauseKind.Finally => ExceptionClauseKind.Finally,
                _ => ExceptionClauseKind.Fault,
            },
            At(c.TryStart),
            At(c.TryEnd),
            At(c.HandlerStart),
            At(c.HandlerEnd),
            c.FilterStart is { } filter ? At(filter) : null,
            c.Kind == DacClauseKind.Typed ? CatchType(runtime, c, tokens, precompiled: header?.Kind == DacJitKind.Precompiled) : null,
            c.Kind == DacClauseKind.Typed && c.CatchAll,
            c.Duplicate))];
        int unknown = clauses.Count - known.Length;
        return new JitRecords(
            reported,
            reported is null ? HeaderMissing : null,
            versions,
            versionsNote,
            known,
            unknown == 0 ? null : $"The runtime lists {unknown} more clauses of a kind it does not name; they are left out.");
    }

    // The runtime names the caught type by its method table once it cached it, else by the token of the method's module,
    // which the module's maps of loaded types resolve.
    private static string CatchType(ClrRuntime runtime, DacExceptionClause clause, Dictionary<ulong, Dictionary<int, ulong>> tokens, bool precompiled)
    {
        if (clause.CatchMethodTable != 0)
        {
            return runtime.Heap.GetTypeByMethodTable(clause.CatchMethodTable)?.DisplayName ?? Hex.Address(clause.CatchMethodTable);
        }

        // The wrapper of an async method catches System.Exception, which its module may have no token for. A precompiled one
        // says so with a flag that the library does not pass on (COR_ILEXCEPTION_CLAUSE_R2R_SYSTEM_EXCEPTION, .NET 11).
        if (precompiled && clause.CatchToken == 0)
        {
            return "System.Exception";
        }

        if (!tokens.TryGetValue(clause.Module, out Dictionary<int, ulong>? loaded))
        {
            loaded = [];
            if (runtime.EnumerateModules().FirstOrDefault(m => m.Address == clause.Module) is { } module)
            {
                foreach ((ulong methodTable, int token) in module.EnumerateTypeDefToMethodTableMap().Concat(module.EnumerateTypeRefToMethodTableMap()))
                {
                    loaded.TryAdd(token, methodTable);
                }
            }

            tokens.Add(clause.Module, loaded);
        }

        return loaded.TryGetValue(clause.CatchToken, out ulong found) && runtime.Heap.GetTypeByMethodTable(found)?.DisplayName is { } name ? name : ILNames.Token(clause.CatchToken);
    }

    // Where the code's GC information lets the runtime stop it, at addresses of the code: offsets count through it as if
    // its rarely run part followed the rest at once, so a range across the end of the hot part is split in two.
    private static GCStopPoints? StopPoints(DumpSession session, DacProcess dac, ClrRuntime runtime, DacCodeHeader header, out string? note)
    {
        Architecture architecture = runtime.DataTarget.DataReader.Architecture;
        if (architecture is not (Architecture.X64 or Architecture.Arm64))
        {
            note = $"DumpMiner reads the GC information of x64 and Arm64 code, and this is {architecture} code.";
            return null;
        }

        if (GcInfoHeader.VersionOf(session, runtime) is not { } version)
        {
            note = "The runtime's version, which sets the format of its GC information, is not known.";
            return null;
        }

        GcInfoReading reading = GcInfoHeader.Read(dac.Read, header.GCInfo, architecture, version);
        if (reading.Header is not { } gc)
        {
            note = reading.Missing
                ? "Neither the dump nor the module's file holds the GC information."
                : "The GC information does not read as GC information of this runtime's format.";
            return null;
        }

        uint hotSize = header.HotSize > 0 ? header.HotSize : header.Size;
        bool split = header.ColdSize > 0 && header.ColdStart != 0;
        string At(uint offset) => Hex.Address(offset < hotSize || !split ? header.Start + offset : header.ColdStart + (offset - hotSize));
        string End(uint offset) => Hex.Address(offset <= hotSize || !split ? header.Start + offset : header.ColdStart + (offset - hotSize));
        note = null;
        return new GCStopPoints(
            [.. gc.SafePoints.Select(At)],
            [.. gc.InterruptibleRanges.SelectMany(r => split && r.Start < hotSize && r.End > hotSize
                ? (CodeRange[])[new CodeRange(At(r.Start), End(hotSize)), new CodeRange(Hex.Address(header.ColdStart), End(r.End))]
                : [new CodeRange(At(r.Start), End(r.End))])]);
    }
}
