// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Text.Json.Serialization;
using DumpMiner.Dumps;
using DumpMiner.Rules;
using DumpMiner.Serialization;

namespace DumpMiner.Analysis;

/// <summary>What a rule must read from the managed heap before it can rule its problem out.</summary>
[JsonConverter(typeof(KebabCaseEnumConverter<HeapAccess>))]
public enum HeapAccess
{
    /// <summary>
    /// Nothing beyond runtime state, thread stacks and the exception each thread is throwing, which the runtime writes
    /// even into mini and triage dumps.
    /// </summary>
    None,

    /// <summary>
    /// Which objects exist, their types and sizes, the references between them, and the fields of objects that hold
    /// references. Counts and sizes built from these are exact when the heap is walkable.
    /// </summary>
    Objects,

    /// <summary>Also the text of strings or the elements of arrays of values, which only a dump of the whole heap holds.</summary>
    Contents,
}

/// <summary>How much of the managed heap a dump holds, which decides what a rule that reads the heap can conclude.</summary>
/// <param name="Coverage">Share of the heap's object bytes in the dump, from 0 to 1; null when unknown.</param>
/// <param name="Walkable">Whether a heap walk sees every object and every reference; null when unknown.</param>
public sealed record HeapState(double? Coverage, bool? Walkable)
{
    /// <summary>
    /// How to take a dump that holds the whole heap, as a clause that fits after "To check them," or "To measure it,".
    /// Every surface gives this one instruction, word for word, the desktop app's open screen too.
    /// </summary>
    public const string FullDumpInstruction = "take a full dump: dotnet-dump collect --type Full -p <pid>, or on Windows procdump -ma <pid> or Task Manager's Create dump file";

    /// <summary>What is lost of a heap that the dump lists in full, and of the stacks that hold its objects; null when nothing is, or when the heap was not walked.</summary>
    internal HeapDamage? Damage { get; init; }

    /// <summary>The heap state of <paramref name="runtime"/>.</summary>
    public static HeapState Of(RuntimeSummary runtime)
    {
        ArgumentNullException.ThrowIfNull(runtime);
        return new(runtime.ManagedHeapCoverage, runtime.ManagedHeapWalkable);
    }

    /// <summary>The heap state of the runtime the rules analyse: the first one in the dump that opened.</summary>
    internal static HeapState Of(DumpSummary dump) =>
        dump.Runtimes.FirstOrDefault(r => r.Error is null) is { } runtime ? Of(runtime) : new(null, null);

    /// <summary>Whether the dump holds what a rule that needs <paramref name="access"/> reads. An unknown state holds nothing.</summary>
    public bool Holds(HeapAccess access) => access switch
    {
        HeapAccess.None => true,
        HeapAccess.Objects => Walkable == true && Damage is null,
        HeapAccess.Contents => Holds(HeapAccess.Objects) && Coverage == 1,
        _ => throw new ArgumentOutOfRangeException(nameof(access), access, null),
    };

    /// <summary>Why a rule that needs <paramref name="access"/> cannot rule its problem out; null when the dump holds what it reads.</summary>
    internal OutcomeReason? Shortfall(HeapAccess access) =>
        Holds(access) ? null
            : Walkable != true ? OutcomeReason.HeapNotInDump
            : Holds(HeapAccess.Objects) ? OutcomeReason.HeapContentsPartial : OutcomeReason.DumpDamaged;

    /// <summary>What is missing, for the heap, the process's memory or the code a check reads, as a clause that fits after "because".</summary>
    internal string Explain(OutcomeReason shortfall) => shortfall switch
    {
        OutcomeReason.HeapNotInDump when Coverage == 1 => "the dump was written during a garbage collection, so a heap walk can miss objects",
        OutcomeReason.HeapNotInDump => "the dump does not hold the whole managed heap, so a heap walk can miss objects",
        OutcomeReason.HeapContentsPartial => "the dump lacks the contents of some objects, such as parts of large arrays that were never written",
        OutcomeReason.DumpDamaged => Damage?.ToString() ?? "part of the dump is damaged",
        OutcomeReason.MemoryMapNotInDump => "the dump does not describe the process's address space, only the memory it saved",
        OutcomeReason.MemoryNotInDump => "the dump leaves out the process's private memory",
        OutcomeReason.ImageNotFound => "neither the dump nor a file of the same build on this machine holds the code a check reads",
        _ => throw new ArgumentOutOfRangeException(nameof(shortfall), shortfall, null),
    };

    /// <summary>
    /// How to get a dump that can decide, as a sentence that starts with <paramref name="lead"/>, such as "To compare it";
    /// null when capturing again would not help. A dump written during a garbage collection is worth capturing again only
    /// when <paramref name="crashed"/> is false: a crash cannot be dumped again, and a crash during a collection is itself
    /// the finding.
    /// </summary>
    internal string? Remedy(OutcomeReason shortfall, string lead, bool crashed = false) => shortfall switch
    {
        OutcomeReason.HeapNotInDump when Coverage == 1 => crashed ? null : $"{lead}, capture the dump again.",
        OutcomeReason.HeapNotInDump or OutcomeReason.MemoryNotInDump or OutcomeReason.MemoryMapNotInDump => $"{lead}, {FullDumpInstruction}.",
        OutcomeReason.DumpDamaged => $"{lead}, copy the dump file again from where it was written{(crashed ? string.Empty : ", or capture the dump again")}.",
        OutcomeReason.ImageNotFound =>
            $"{lead}, analyse the dump where the program's files of the same build are, or capture a full dump, which holds the modules.",
        _ => null,
    };

    /// <summary>How much of the heap is in the dump, for people. A share below 1 is rounded down, so it never reads as 100%.</summary>
    public override string ToString() => (Coverage, Walkable) switch
    {
        (1, true) => "all of it in the dump",
        (1, false) => "all of it in the dump, written during a garbage collection, so a heap walk can miss objects",
        ({ } share, true) => $"{HeapFindings.Share(share, 1, decimals: 1)} of it in the dump, with every object and reference",
        ({ } share, _) => $"{HeapFindings.Share(share, 1, decimals: 1)} of it in the dump, so a heap walk can miss objects",
        _ => "not measured",
    };
}
