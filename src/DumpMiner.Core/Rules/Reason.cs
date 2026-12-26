// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Globalization;
using DumpMiner.Analysis;

namespace DumpMiner.Rules;

/// <summary>
/// What an exception comes down to. An exception that holds another one says little by itself: the
/// <c>TypeInitializationException</c> of a static constructor that failed, the <c>AggregateException</c> of a wait for a
/// task, or one that a <c>catch</c> block threw with the first as its cause.
/// </summary>
/// <param name="Cause">The innermost exception that it holds, with the method that threw it when known, and how many there are when it holds several; null when it holds none.</param>
/// <param name="Value">What was null or zero for that exception; null when it is not about one, or the dump does not say.</param>
/// <param name="Subjects">The type and the method of <paramref name="Cause"/>.</param>
internal sealed record Reason(string? Cause, FaultingValue? Value, IReadOnlyList<Subject> Subjects)
{
    /// <summary>What <paramref name="exception"/> comes down to.</summary>
    public static Reason Of(ExceptionDetail exception)
    {
        ExceptionDetail cause = exception.Chain().Last();
        if (cause == exception)
        {
            return new Reason(null, exception.FaultingValue, []);
        }

        // An AggregateException can hold several, and only the first of them is read.
        string held = exception.Chain().Select(static e => e.InnerExceptionCount).FirstOrDefault(static c => c is not null) is { } count
            ? string.Create(CultureInfo.InvariantCulture, $"{count:N0} exceptions, the first ")
            : string.Empty;
        var type = Subject.Type(cause.Type);
        return (cause.KeptStack?.ThrownIn ?? RuleSupport.ThrowingFrame(cause)?.Name) is { } thrower && Subject.Method(thrower) is var method
            ? new Reason($"{held}{cause.Type} thrown in {method.Id}", cause.FaultingValue, [type, method])
            : new Reason(held + cause.Type, cause.FaultingValue, [type]);
    }
}
