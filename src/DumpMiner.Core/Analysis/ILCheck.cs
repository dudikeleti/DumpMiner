// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Text.Json.Serialization;
using DumpMiner.Serialization;

namespace DumpMiner.Analysis;

/// <summary>
/// What a check of a method's IL found, as the runtime would meet it: problems that make the JIT compiler reject the
/// method or that make it run wrong, and IL that is only unverifiable, as compilers emit for unsafe code. It checks the
/// body's header and exception sections, the signature of the local variables, how the exception handling clauses nest,
/// and, with ILVerify, the evaluation stack and the types on it at every instruction, and every token.
/// </summary>
public sealed record ILCheck
{
    /// <summary>The problems found, by offset, those of the whole body first; empty when none were.</summary>
    public required IReadOnlyList<ILProblem> Problems { get; init; }

    /// <summary>
    /// What the check could not cover, such as the types of an assembly that was not found, tokens a profiler added
    /// that could not be read, or the code after a problem ILVerify stops at; null when it covered the whole method.
    /// </summary>
    public required string? Limits { get; init; }
}

/// <summary>One problem in a method's IL.</summary>
/// <param name="Offset">The offset of the instruction or clause it is at; null when it is about the whole body, such as its header.</param>
/// <param name="Effect">What the runtime does with it.</param>
/// <param name="Code">
/// What is wrong, by name: one of ILVerify's errors, such as <c>StackUnderflow</c> or <c>StackUnexpected</c>; for a
/// token ILVerify cannot resolve, the kind of its failure, such as <c>MissingMethod</c> or <c>ClassLoadGeneral</c>; or
/// one of DumpMiner's own checks of what ILVerify does not check: <c>BodyHeader</c>, <c>LocalSignature</c>,
/// <c>TokenTable</c>, <c>TokenRange</c>, <c>EHClauseKind</c>, <c>EHClauseCatchType</c>, <c>EHClauseEmpty</c>,
/// <c>EHClauseBoundary</c>, <c>EHClauseOverlap</c>, <c>EHClauseNesting</c>, <c>EHClauseOrder</c> and
/// <c>EHClauseFilterEnd</c>.
/// </param>
/// <param name="Message">What is wrong, in a sentence.</param>
/// <param name="Found">The type found on the evaluation stack, as ILVerify names it; null when the problem is not about one.</param>
/// <param name="Expected">The type the instruction needs there, as ILVerify names it; null when the problem is not about one.</param>
/// <param name="Token">The metadata token the problem is about (<c>0x0Axxxxxx</c>); null when it is about none.</param>
/// <param name="Exception">
/// The exception the runtime throws for it, such as <c>System.InvalidProgramException</c> when the JIT compiler rejects
/// the method; null when the runtime throws none, as for IL that only runs wrong or is only unverifiable.
/// </param>
public sealed record ILProblem(int? Offset, ILProblemEffect Effect, string Code, string Message, string? Found, string? Expected, string? Token, string? Exception);

/// <summary>What the runtime does with a problem in a method's IL. New effects may be added; treat an unknown one as opaque.</summary>
[JsonConverter(typeof(KebabCaseEnumConverter<ILProblemEffect>))]
public enum ILProblemEffect
{
    /// <summary>A value this version does not know, read from a document of a later version. Never written.</summary>
    Unknown = -1,

    /// <summary>
    /// The runtime refuses to compile the method, so every call to it throws: <c>InvalidProgramException</c> for broken
    /// code or exception clauses, <c>BadImageFormatException</c> for a broken body or local signature.
    /// </summary>
    Rejected,

    /// <summary>
    /// A token names nothing the loaded modules define, so compiling the method throws <c>TypeLoadException</c>,
    /// <c>MissingMethodException</c>, <c>MissingFieldException</c> or, for an assembly not found,
    /// <c>FileNotFoundException</c>.
    /// </summary>
    Unresolved,

    /// <summary>
    /// The method compiles, but the instruction throws when it runs, such as <c>MethodAccessException</c> for a call to
    /// a method the method may not call.
    /// </summary>
    Throws,

    /// <summary>
    /// The JIT compiler accepts it, but a value of the wrong type reaches the instruction, so the method reads or writes
    /// memory as a type it is not: it can return garbage, crash, or corrupt the heap. The JIT compiler rejects a few such
    /// mismatches, such as a struct where a number is expected.
    /// </summary>
    TypeUnsafe,

    /// <summary>
    /// Not provably type-safe, but legal and run as written, as compilers emit for unsafe code, pointers and
    /// <c>Unsafe</c>, and as runtime libraries do.
    /// </summary>
    Unverifiable,
}
