// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using Microsoft.Diagnostics.Runtime;

namespace DumpMiner.Analysis;

/// <summary>What a delegate calls: one method, or the invocation list of a multicast delegate.</summary>
/// <param name="InvocationCount">Number of methods the delegate calls; 1 when it is not multicast.</param>
/// <param name="Truncated">Whether the invocation list goes on past <see cref="Invocations"/>.</param>
/// <param name="Invocations">The methods it calls, in the order it calls them, from the requested position.</param>
public sealed record DelegateCalls(long InvocationCount, bool Truncated, IReadOnlyList<DelegateInvocation> Invocations);

/// <summary>One method a delegate calls.</summary>
/// <param name="Index">Position in the invocation list, from 0.</param>
/// <param name="Delegate">
/// Address of the delegate that holds the method: the delegate itself when it is not multicast, else the entry of its
/// invocation list.
/// </param>
/// <param name="Method">The method; null when the runtime cannot name the code the delegate points at.</param>
/// <param name="Target">
/// The object the method is called on, or the first argument a static method is bound to; null for a static method
/// that is not.
/// </param>
public sealed record DelegateInvocation(int Index, string Delegate, MethodRef? Method, ObjectRef? Target);

internal static class DelegateCallReader
{
    public static DelegateCalls? Read(ClrObject obj, ClrType type, ObjectOptions options)
    {
        if (ClrDelegates.Layout(type) is not { } layout)
        {
            return null;
        }

        long count = ClrDelegates.InvocationCount(obj, layout);
        IEnumerable<(int Index, ClrObject Delegate)> entries = ClrDelegates.Entries(obj, layout, options.ElementOffset);
        DelegateInvocation[] invocations = [.. (options.MaxElements == 0 ? entries : entries.Take(options.MaxElements)).Select(e => Invocation(e.Index, e.Delegate))];
        return new DelegateCalls(count, options.ElementOffset + invocations.Length < count, invocations);
    }

    private static DelegateInvocation Invocation(int index, ClrObject entry)
    {
        if (!entry.IsValid)
        {
            return new DelegateInvocation(index, Hex.Address(entry.Address), Method: null, Target: null);
        }

        ClrMethod? method = entry.AsDelegate().GetDelegateTarget()?.Method;
        ObjectRef? target = ClrDelegates.Target(entry) is { } held ? ClrMapping.Reference(held) : null;
        return new DelegateInvocation(index, Hex.Address(entry.Address), method is null ? null : ClrMapping.Method(method), target);
    }
}
