// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Reflection;
using DumpMiner.Dumps;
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
    /// <summary>Where a delegate keeps the address that code calls.</summary>
    public const int MethodOffset = 24;

    private const string WrapperArray = "System.Delegate+Wrapper[]";

    // .NET 11 put the object right before the address that code calls.
    private const int FirstVersionWithTargetNextToMethod = 11;

    /// <summary>
    /// Where a delegate keeps the object that its method is called on, as code reads it; also when the dump does not hold the
    /// type of a delegate.
    /// </summary>
    public static int TargetOffset(ClrRuntime runtime) => runtime.ClrInfo is { Flavor: ClrFlavor.Core } clr
        && ObjectHeaders.MajorVersion(DumpSession.ProductVersion(clr.ModuleInfo.FileName), clr.Version) >= FirstVersionWithTargetNextToMethod ? 16 : 8;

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

    /// <summary>The address of the array that holds a multicast delegate's invocation list; null when it is not multicast.</summary>
    public static ulong? InvocationList(ClrObject @delegate, DelegateLayout layout) => List(@delegate, layout)?.Array.Address;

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
        bool wrapped = list.Array.Type?.DisplayName == WrapperArray;
        for (int i = offset; i < list.Count; i++)
        {
            yield return (i, wrapped ? array.ObjectIn(i, "Value") : array.GetObjectValue(i));
        }
    }

    /// <summary>
    /// The method a delegate that is not multicast calls; null when the runtime names none. An
    /// instance delegate keeps its method's code in <c>_methodPtr</c>; a static one keeps a thunk there, and the method's
    /// code in <c>_methodPtrAux</c>.
    /// </summary>
    public static ClrMethod? Method(ClrObject @delegate)
    {
        if (@delegate.Type is not { } type || Environment.GetEnvironmentVariable("DMDBG19") is not null)
        {
            return null;
        }

        ClrRuntime runtime = type.Heap.Runtime;
        return ClrCode.MethodAt(runtime, Pointer("_methodPtrAux")) ?? ClrCode.MethodAt(runtime, Pointer("_methodPtr"));

        // A native integer: its size is the dump's pointer size, not this process's.
        ulong Pointer(string field) =>
            type.GetFieldByName(field) is { } f ? runtime.DataTarget.DataReader.ReadPointer(f.GetAddress(@delegate.Address)) : 0;
    }

    /// <summary>
    /// The type of the object that a delegate calls a method of, when a damaged dump lost the runtime's record of that method: the
    /// delegate goes through the stub that calls to a method start with, but no method is found from there. Null for any other.
    /// </summary>
    public static ClrType? TypeOfLostMethod(ClrObject @delegate) =>
        Method(@delegate) is null && DynamicMethodOf(@delegate).Method is null && Target(@delegate) is { Type: { } type }
            && CodeAddresses(@delegate).Any(a => ClrCode.InPrecodeHeap(type.Heap.Runtime, a)) ? type : null;

    /// <summary>The code addresses a delegate that is not multicast holds: <c>_methodPtrAux</c>, then <c>_methodPtr</c>, each when set.</summary>
    public static IEnumerable<ulong> CodeAddresses(ClrObject @delegate)
    {
        if (ReadPointer(@delegate, "_methodPtrAux") is { } aux)
        {
            yield return aux;
        }

        if (ReadPointer(@delegate, "_methodPtr") is { } code)
        {
            yield return code;
        }
    }

    /// <summary>
    /// The object the delegate holds in <c>_target</c>: the object an instance method is called on, or the first argument
    /// a static method is bound to; null when it holds none, or itself, as an open delegate does.
    /// </summary>
    public static ClrObject? Target(ClrObject @delegate) =>
        @delegate.TryReadObjectField("_target", out ClrObject target) && target.IsValid && target.Address != @delegate.Address ? target : null;

    /// <summary>
    /// The address of the native function a delegate made for a function pointer calls, which <c>_methodPtrAux</c> holds;
    /// null for any other delegate. The runtime marks such a delegate with -1 where a multicast delegate keeps its count.
    /// </summary>
    public static ulong? NativeFunction(ClrObject @delegate, DelegateLayout layout) =>
        List(@delegate, layout) is null && Count(@delegate, layout) == NativeMarker(layout) && ReadPointer(@delegate, "_methodPtrAux") is { } function
            ? function
            : null;

    /// <summary>
    /// The method whose descriptor the delegate records where a multicast delegate keeps its count, as an open virtual
    /// delegate does, and on .NET 11 any delegate whose method the runtime looked up; null when it records none or the
    /// runtime names none there.
    /// </summary>
    public static ClrMethod? RecordedMethod(ClrObject @delegate, DelegateLayout layout) =>
        List(@delegate, layout) is null && Count(@delegate, layout) is var recorded && recorded != 0 && recorded != NativeMarker(layout)
            ? layout.Count.ContainingType.Heap.Runtime.GetMethodByHandle(recorded)
            : null;

    /// <summary>
    /// The <c>System.Reflection.Emit.DynamicMethod</c> the delegate records, which it calls; its name, at most
    /// <see cref="MaxDynamicMethodName"/> characters; and whether it is static, as its attributes say. Nulls for a
    /// delegate that records none. The field that records it is <c>_methodBase</c> up to .NET 10, and
    /// <c>_helperObject</c> from .NET 11.
    /// </summary>
    public static (ClrObject? Method, string? Name, bool? IsStatic) DynamicMethodOf(ClrObject @delegate)
    {
        if ((@delegate.TryReadObjectField("_methodBase", out ClrObject recorded) || @delegate.TryReadObjectField("_helperObject", out recorded))
            && recorded is { IsValid: true, Type.DisplayName: DynamicMethodType })
        {
            bool? isStatic = recorded.TryReadField("_attributes", out int attributes) ? ((MethodAttributes)attributes & MethodAttributes.Static) != 0 : null;
            return (recorded, DynamicMethodName(recorded), isStatic);
        }

        return (null, null, null);
    }

    /// <summary>The name that a <c>System.Reflection.Emit.DynamicMethod</c> keeps, at most <see cref="MaxDynamicMethodName"/> characters; null when it is not read.</summary>
    // Read as an object: ClrMD can describe the field without its type, as from a Windows dump of .NET 10, and ReadStringField then refuses it.
    internal static string? DynamicMethodName(ClrObject method) =>
        method.TryReadObjectField("_name", out ClrObject text) && text.Type?.IsString == true ? text.AsString(MaxDynamicMethodName) : null;

    private const int MaxDynamicMethodName = 256;
    private const string DynamicMethodType = "System.Reflection.Emit.DynamicMethod";

    private static (ClrObject Array, int Count)? List(ClrObject @delegate, DelegateLayout layout)
    {
        if (layout.List.ReadObject(@delegate.Address, interior: false) is not { IsValid: true, IsArray: true } list
            || list.Type?.DisplayName is not ("System.Object[]" or WrapperArray))
        {
            return null;
        }

        long count = (long)Count(@delegate, layout);
        int length = list.AsArray().Length;
        return count > 0 && count <= length ? (list, (int)count) : null;
    }

    // The count is a native integer: its size is the dump's pointer size, not this process's.
    private static ulong Count(ClrObject @delegate, DelegateLayout layout) =>
        layout.Count.ContainingType.Heap.Runtime.DataTarget.DataReader.ReadPointer(layout.Count.GetAddress(@delegate.Address));

    // -1 as a native integer of the dump.
    private static ulong NativeMarker(DelegateLayout layout) =>
        layout.Count.ContainingType.Heap.Runtime.DataTarget.DataReader.PointerSize == sizeof(uint) ? uint.MaxValue : ulong.MaxValue;

    private static ulong? ReadPointer(ClrObject @delegate, string field) =>
        @delegate.Type is { } type && type.GetFieldByName(field) is { } pointer
        && type.Heap.Runtime.DataTarget.DataReader.ReadPointer(pointer.GetAddress(@delegate.Address)) is var value and not 0
            ? value
            : null;
}

/// <summary>The fields of a delegate type that hold its invocation list and the list's length.</summary>
internal sealed record DelegateLayout(ClrInstanceField List, ClrInstanceField Count);
