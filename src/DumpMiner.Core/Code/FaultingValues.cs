// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using DumpMiner.Analysis;
using DumpMiner.Dumps;
using Microsoft.Diagnostics.Runtime;

namespace DumpMiner.Code;

/// <summary>Finds what was null or zero for the exceptions of an open dump. It keeps the code it read for the next one.</summary>
/// <param name="session">The open dump.</param>
/// <param name="runtime">Its runtime.</param>
/// <param name="sources">The debug information of the dump's modules.</param>
internal sealed class FaultingValues(DumpSession session, ClrRuntime runtime, SourceLines sources)
{
    private readonly CodeReader _code = new(session, runtime);
    private readonly Dictionary<FaultingValue, MissingPlace> _places = new(ReferenceEqualityComparer.Instance);

    /// <summary>The value that was missing where an exception was thrown; null when the exception tells of none, or the dump does not show which.</summary>
    /// <param name="exception">The exception.</param>
    /// <param name="thread">The thread that is throwing it, whose registers and variables help; null when none is.</param>
    public FaultingValue? Of(ClrException exception, ClrThread? thread)
    {
        try
        {
            if (FaultingValueFinder.Search(session, runtime, _code, exception, thread)?.Describe(sources) is not (var value, var place))
            {
                return null;
            }

            if (place is not null)
            {
                _places.Add(value, place);
            }

            return value;
        }
        catch (Exception ex) when (ex is BadImageFormatException or InvalidOperationException or IOException or SearchTooLongException)
        {
            // Damaged metadata or code, a value that ClrMD refuses because the dump lacks its type, or code with too many ways
            // through it: the exception itself is still worth showing.
            return null;
        }
    }

    /// <summary>Where on the heap a value that <see cref="Of"/> gave came from; null when it is no field of an object and no element, or the dump does not show which.</summary>
    public MissingPlace? PlaceOf(FaultingValue value) => _places.GetValueOrDefault(value);
}

/// <summary>A search for what was missing gave up, so nothing that it found until then counts.</summary>
internal sealed class SearchTooLongException() : Exception("The code has too many ways through it to search them all.");
