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
    private readonly Dictionary<FaultingValue, MissingOrigin> _origins = new(ReferenceEqualityComparer.Instance);
    private readonly Dictionary<string, string> _missingFiles = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string> _errors = new(StringComparer.Ordinal);

    /// <summary>The value that was missing where an exception was thrown; null when the exception tells of none, or the dump does not show which.</summary>
    /// <param name="exception">The exception.</param>
    /// <param name="thread">The thread that is throwing it, whose registers and variables help; null when none is.</param>
    public FaultingValue? Of(ClrException exception, ClrThread? thread)
    {
        try
        {
            FaultingValueFinder? finder = FaultingValueFinder.Search(session, runtime, _code, exception, thread);
            if (finder?.Describe(sources) is not (var value, var place, var origin))
            {
                if (finder?.MissingFile is { } file)
                {
                    _missingFiles.TryAdd(Hex.Address(exception.Address), file);
                }

                return null;
            }

            if (place is not null)
            {
                _places.Add(value, place);
            }

            if (origin is not null)
            {
                _origins.Add(value, origin);
            }

            return value;
        }
        catch (Exception ex) when (ex is BadImageFormatException or InvalidOperationException or IOException or SearchTooLongException)
        {
            // Damaged metadata or code, a value that ClrMD refuses because the dump lacks its type, or code with too many ways
            // through it: the exception itself is still worth showing.
            return null;
        }
        catch (Exception ex) when (ex is not OperationCanceledException && OutOfResources.What(ex) is null)
        {
            // A mistake in the search itself must not cost what the dump tells of this exception, and of all others.
            Console.Error.WriteLine("RULEEX " + ex.ToString().ReplaceLineEndings(" | "));
            _errors.TryAdd(Hex.Address(exception.Address), ex.GetType().Name);
            return null;
        }
    }

    /// <summary>Where on the heap a value that <see cref="Of"/> gave came from; null when it is no field of an object and no element, or the dump does not show which.</summary>
    public MissingPlace? PlaceOf(FaultingValue value) => _places.GetValueOrDefault(value);

    /// <summary>The field that a value that <see cref="Of"/> gave came from, or the method that returned it; null for any other place.</summary>
    public MissingOrigin? OriginOf(FaultingValue value) => _origins.GetValueOrDefault(value);

    /// <summary>The file with the code that would show the value of an exception, by its address, for which <see cref="Of"/> gave none; null when no code was missing.</summary>
    public string? MissingFileOf(string exception) => _missingFiles.GetValueOrDefault(exception);

    /// <summary>The type of the error in DumpMiner that ended the search for the value of an exception, by its address; null when none did.</summary>
    public string? ErrorOf(string exception) => _errors.GetValueOrDefault(exception);

    /// <summary>What the code of the dump does with a member; null when that cannot be read.</summary>
    /// <param name="member">The member, as <see cref="OriginOf"/> gave it.</param>
    /// <param name="top">The most places listed of each kind.</param>
    /// <param name="except">The code that failed already, whose uses are not told again.</param>
    /// <param name="cancellationToken">Cancels the search.</param>
    public MemberUsage? UsagesOf(CodeMember member, int top, IReadOnlyList<CodePart> except, CancellationToken cancellationToken)
    {
        try
        {
            return new UsageDescriber(MemberUsages.Find(session, runtime, _code, MemberTarget.Of(_code, member), cancellationToken), sources).Describe(skip: 0, top, except);
        }
        catch (Exception ex) when (ex is BadImageFormatException or InvalidOperationException or IOException)
        {
            return null;
        }
    }
}

/// <summary>A search for what was missing gave up, so nothing that it found until then counts.</summary>
internal sealed class SearchTooLongException() : Exception("The code has too many ways through it to search them all.");
