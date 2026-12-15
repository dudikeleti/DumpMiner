// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using Microsoft.Diagnostics.Runtime;

namespace DumpMiner.Analysis;

/// <summary>
/// Reads the methods a delegate calls. ClrMD 4.2 reads a .NET 11 multicast delegate as a single call to itself, so
/// both layouts are read here: up to .NET 10 the invocation list is an <c>object[]</c> in <c>_invocationList</c> with
/// its length in <c>_invocationCount</c>; from .NET 11 it is a <c>Delegate+Wrapper[]</c> in <c>_helperObject</c>
/// with its length in <c>_extraData</c>.
/// </summary>
internal static class ClrDelegates
{
    private const string WrapperArray = "System.Delegate+Wrapper[]";

    /// <summary>The fields that hold a delegate type's invocation list; null when the type is not a delegate.</summary>
    public static DelegateLayout? Layout(ClrType type)
    {
        if (!IsDelegate(type))
        {
            return null;
        }

        return Fields("_invocationList", "_invocationCount") ?? Fields("_helperObject", "_extraData");

        DelegateLayout? Fields(string list, string count) =>
            (type.GetFieldByName(list), type.GetFieldByName(count)) is ({ } listField, { } countField) ? new DelegateLayout(listField, countField) : null;
    }

    public static bool IsDelegate(ClrType type) => ClrMapping.DerivesFrom(type, "System.MulticastDelegate");

    /// <summary>How many methods the delegate calls; 1 for a delegate that is not multicast.</summary>
    public static long InvocationCount(ClrObject @delegate, DelegateLayout layout) => List(@delegate, layout) is { } list ? list.Count : 1;

    /// <summary>The delegates a multicast delegate calls, in order; the delegate itself when it is not multicast.</summary>
    public static IEnumerable<ClrObject> Invocations(ClrObject @delegate, DelegateLayout layout) =>
        Entries(@delegate, layout, offset: 0).Select(e => e.Delegate).Where(d => d.IsValid);

    /// <summary>
    /// The entries of a multicast delegate's invocation list from <paramref name="offset"/>, with their positions, valid
    /// or not; the delegate itself, at position 0, when it is not multicast.
    /// </summary>
    public static IEnumerable<(int Index, ClrObject Delegate)> Entries(ClrObject @delegate, DelegateLayout layout, int offset)
    {
        if (List(@delegate, layout) is not { } list)
        {
            if (offset == 0)
            {
                yield return (0, @delegate);
            }

            yield break;
        }

        ClrArray array = list.Array.AsArray();
        bool wrapped = list.Array.Type?.Name == WrapperArray;
        for (int i = offset; i < list.Count; i++)
        {
            yield return (i, wrapped ? array.GetStructValue(i).ReadObjectField("Value") : array.GetObjectValue(i));
        }
    }

    /// <summary>
    /// The method a delegate that is not multicast calls; null when the runtime names none, as for a dynamic method. An
    /// instance delegate keeps its method's code in <c>_methodPtr</c>; a static one keeps a thunk there, and the method's
    /// code in <c>_methodPtrAux</c>.
    /// </summary>
    public static ClrMethod? Method(ClrObject @delegate)
    {
        if (@delegate.Type is not { } type)
        {
            return null;
        }

        ClrRuntime runtime = type.Heap.Runtime;
        return ClrCode.MethodAt(runtime, Pointer("_methodPtrAux")) ?? ClrCode.MethodAt(runtime, Pointer("_methodPtr"));

        // A native integer: its size is the dump's pointer size, not this process's.
        ulong Pointer(string field) =>
            type.GetFieldByName(field) is { } f ? runtime.DataTarget.DataReader.ReadPointer(f.GetAddress(@delegate.Address)) : 0;
    }

    /// <summary>The object an instance method delegate calls its method on; null for a static method.</summary>
    public static ClrObject? Target(ClrObject @delegate) =>
        @delegate.TryReadObjectField("_target", out ClrObject target) && target.IsValid && target.Address != @delegate.Address ? target : null;

    private static (ClrObject Array, int Count)? List(ClrObject @delegate, DelegateLayout layout)
    {
        if (layout.List.ReadObject(@delegate.Address, interior: false) is not { IsValid: true, IsArray: true } list
            || list.Type?.Name is not ("System.Object[]" or WrapperArray))
        {
            return null;
        }

        // The count is a native integer: its size is the dump's pointer size, not this process's.
        long count = (long)layout.Count.ContainingType.Heap.Runtime.DataTarget.DataReader.ReadPointer(layout.Count.GetAddress(@delegate.Address));
        int length = list.AsArray().Length;
        return count > 0 && count <= length ? (list, (int)count) : null;
    }
}

/// <summary>The fields of a delegate type that hold its invocation list and the list's length.</summary>
internal sealed record DelegateLayout(ClrInstanceField List, ClrInstanceField Count);
