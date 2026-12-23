// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

namespace DumpMiner.Dumps;

/// <summary>
/// Which code a method descriptor of .NET 11 runs. Since runtime async, a method that returns a task can have two, with one
/// metadata token: the one its callers know, which returns the task, and its async form, which runtime async suspends.
/// </summary>
/// <remarks>
/// An async method's own IL is compiled for its async form, and the descriptor that returns the task runs a wrapper the
/// runtime writes, which starts the async form. For a method that is not async, the method's IL is compiled for both.
/// The descriptor's flags say that a slot after it, past those that other flags add, starts with the flags read here.
/// The runtime's data descriptor has the sizes; the meaning of the flags is that of its RuntimeTypeSystem contract.
/// </remarks>
internal sealed class RuntimeAsyncMethods
{
    // MethodDesc.Flags: the class of the descriptor, and which optional slots follow it, in this order.
    private const uint ClassMask = 0x7;
    private const uint HasNonVtableSlot = 0x8;
    private const uint HasMethodImpl = 0x10;
    private const uint HasNativeCodeSlot = 0x20;
    private const uint HasAsyncMethodData = 0x40;

    // AsyncMethodData.Flags: a method that others call as async code does, an async form, and the one of a method's two that its author did not write.
    private const uint AsyncCall = 0x1;
    private const uint AsyncForm = 0x4;
    private const uint MadeByRuntime = 0x10;

    // The descriptor types by class, as the runtime numbers them.
    private static readonly string[] Classes =
    [
        "MethodDesc", "FCallMethodDesc", "PInvokeMethodDesc", "EEImplMethodDesc", "ArrayMethodDesc", "InstantiatedMethodDesc", "CLRToCOMCallMethodDesc", "DynamicMethodDesc",
    ];

    private readonly ReadMemory _read;
    private readonly int[] _sizes;
    private readonly int _flags;
    private readonly int _methodImplSize;
    private readonly int _asyncFlags;

    private RuntimeAsyncMethods(ReadMemory read, int[] sizes, int flags, int methodImplSize, int asyncFlags) =>
        (_read, _sizes, _flags, _methodImplSize, _asyncFlags) = (read, sizes, flags, methodImplSize, asyncFlags);

    /// <summary>The reader for the runtime that <paramref name="descriptor"/> describes, with 8-byte pointers; null when it has no async forms of methods.</summary>
    public static RuntimeAsyncMethods? TryCreate(RuntimeDataDescriptor descriptor, ReadMemory read) =>
        descriptor.TryGetOffset("MethodDesc", "Flags", out int flags)
        && descriptor.TryGetSize("MethodImpl", out int methodImplSize)
        && descriptor.TryGetOffset("AsyncMethodData", "Flags", out int asyncFlags)
            ? new RuntimeAsyncMethods(read, [.. Classes.Select(name => descriptor.TryGetSize(name, out int size) ? size : 0)], flags, methodImplSize, asyncFlags)
            : null;

    /// <summary>
    /// Whether the code of <paramref name="methodDesc"/> is the wrapper the runtime writes for an async method: its IL, which
    /// nothing keeps, is not the method's, nor are its locals.
    /// </summary>
    public bool IsWrapper(ulong methodDesc) => AsyncFlags(methodDesc) is { } flags && (flags & (MadeByRuntime | AsyncForm)) == MadeByRuntime;

    /// <summary>
    /// Whether <paramref name="methodDesc"/> is the async form of a method that is not async, as one that returns the task
    /// of another call. Its code is compiled from the method's own IL.
    /// </summary>
    public bool IsFormOfOtherMethod(ulong methodDesc) => AsyncFlags(methodDesc) is { } flags && (flags & (MadeByRuntime | AsyncForm)) == (MadeByRuntime | AsyncForm);

    /// <summary>
    /// Whether the code of <paramref name="methodDesc"/> is given the continuation it goes on from: an argument of the
    /// runtime's own, after <c>this</c> and what tells the type parameters. Such code returns the result, not the task.
    /// Null when the dump does not show it.
    /// </summary>
    public bool? TakesContinuation(ulong methodDesc) => AsyncFlags(methodDesc) is { } flags ? (flags & AsyncCall) != 0 : null;

    // The flags of the slot, none for a method without it; null when they are not in the dump.
    private uint? AsyncFlags(ulong methodDesc)
    {
        // The descriptor's flags are 2 bytes, inside its 16.
        if (methodDesc == 0 || _read.UInt32(methodDesc + (uint)_flags) is not { } flags)
        {
            return null;
        }

        if ((flags & HasAsyncMethodData) == 0)
        {
            return 0;
        }

        if (_sizes[flags & ClassMask] is not (> 0 and var size))
        {
            return null;
        }

        size += ((flags & HasNonVtableSlot) != 0 ? sizeof(ulong) : 0)
            + ((flags & HasMethodImpl) != 0 ? _methodImplSize : 0)
            + ((flags & HasNativeCodeSlot) != 0 ? sizeof(ulong) : 0);
        return _read.UInt32(methodDesc + (uint)size + (uint)_asyncFlags);
    }
}
