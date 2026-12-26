// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using Microsoft.Diagnostics.Runtime;

namespace DumpMiner.Analysis;

/// <summary>
/// Reads <c>System.Threading.SemaphoreSlim</c> objects: how many more callers can enter now, and who waits to. The
/// fields it reads are those of .NET Framework 4.5 and of every .NET: <c>m_currentCount</c>; <c>m_waitCount</c>, the
/// threads that wait in <c>Wait</c> on the semaphore's own lock; and the list of <c>TaskNode</c> waits from
/// <c>m_asyncHead</c> through <c>Next</c>. The list holds each <c>WaitAsync</c> that waits, and on .NET also each
/// <c>Wait</c> made while the list was not empty, which then blocks its thread on its node.
/// </summary>
internal static class SemaphoreWaiters
{
    public const string SemaphoreType = "System.Threading.SemaphoreSlim";

    public const string WaitType = "System.Threading.SemaphoreSlim+TaskNode";

    private const string Release = "System.Threading.SemaphoreSlim::Release(";

    /// <summary>How many more callers can enter without waiting; null when it cannot be read.</summary>
    public static int? CurrentCount(ClrObject semaphore) => semaphore.TryReadField("m_currentCount", out int count) ? count : null;

    /// <summary>The highest count that it was made with; null when it cannot be read.</summary>
    public static int? MaxCount(ClrObject semaphore) => semaphore.TryReadField("m_maxCount", out int count) ? count : null;

    /// <summary>How many threads wait in <c>Wait</c> on the semaphore's own lock, rather than on a node of its list; null when it cannot be read.</summary>
    public static int? ThreadsWaiting(ClrObject semaphore) => semaphore.TryReadField("m_waitCount", out int count) ? count : null;

    /// <summary>The waits in the semaphore's list, first in line first, up to <paramref name="max"/>.</summary>
    public static IEnumerable<ClrObject> Waits(ClrObject semaphore, int max)
    {
        // A field is read into a variable of its own: ClrMD clears the result before it reads the object.
        HashSet<ulong> seen = [];
        ClrObject node = semaphore.TryReadObjectField("m_asyncHead", out ClrObject head) ? head : default;
        while (node.IsValid && seen.Count < max && seen.Add(node.Address))
        {
            yield return node;
            node = node.TryReadObjectField("Next", out ClrObject next) ? next : default;
        }
    }

    /// <summary>
    /// Whether <paramref name="il"/> releases the semaphore that the instance field <paramref name="field"/> of
    /// <paramref name="declaringType"/> holds: it loads the field and calls <c>Release</c> on it right away, as
    /// <c>_gate.Release()</c> and <c>_gate.Release(2)</c> compile. The declaring type is named as ClrMD names it, nested
    /// types after a <c>+</c>; generic arguments are ignored.
    /// </summary>
    internal static bool ReleasesField(IReadOnlyList<ILInstruction> il, string declaringType, string field)
    {
        string type = WithoutGenerics(declaringType);
        for (int i = 0; i < il.Count; i++)
        {
            if (il[i] is not { OpCode: "callvirt" or "call", Operand: { } target } || target.IndexOf(Release, StringComparison.Ordinal) is not (var at and >= 0)
                || at > 0 && target[at - 1] is not (']' or ' '))
            {
                continue;
            }

            // Release() takes the semaphore alone; Release(int32) takes the count after it.
            int load = target.EndsWith("()", StringComparison.Ordinal) ? i - 1 : i - 2;
            if (load >= 0 && il[load] is { OpCode: "ldfld", Operand: { } loaded } && LoadsField(loaded, type, field))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// Whether an <c>ldfld</c> operand, <c>FieldType DeclaringType::name</c>, names the field: the declaring type is the
    /// last word before <c>::</c> outside generic arguments, with nested types after a <c>/</c>, and a generic one with
    /// its arity and parameters.
    /// </summary>
    private static bool LoadsField(string operand, string declaringType, string field)
    {
        int separator = operand.LastIndexOf("::", StringComparison.Ordinal);
        if (separator < 0 || !operand.AsSpan(separator + 2).SequenceEqual(field))
        {
            return false;
        }

        int start = separator;
        for (int depth = 0; start > 0 && (operand[start - 1] != ' ' || depth > 0); start--)
        {
            depth += operand[start - 1] switch
            {
                '>' => 1,
                '<' => -1,
                _ => 0,
            };
        }

        return WithoutGenerics(operand[start..separator].Replace('/', '+')) == declaringType;
    }

    /// <summary>A type name without generic arguments or arity: <c>Shop.Cache`1&lt;!0&gt;+Entry</c> and <c>Shop.Cache&lt;System.Int32&gt;+Entry</c> are both <c>Shop.Cache+Entry</c>.</summary>
    private static string WithoutGenerics(string type)
    {
        string stripped = ThreadActivity.StripGenericArguments(type);
        return stripped.Contains('`', StringComparison.Ordinal)
            ? string.Join('+', stripped.Split('+').Select(static part => part.IndexOf('`') is >= 0 and var tick ? part[..tick] : part))
            : stripped;
    }
}
