// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Buffers.Binary;
using DumpMiner.Dumps;
using Microsoft.Diagnostics.Runtime;

namespace DumpMiner.Analysis;

/// <summary>
/// The stack an exception was thrown through, as the exception object records it: every frame of it, also those whose
/// method ClrMD does not read. ClrMD reads no dynamic method, and no method whose description needs memory the dump lacks:
/// a precompiled method's unwind information is in its module's file, and a heap dump of Linux keeps only some of the
/// file's pages. The runtime recorded each frame's method descriptor, and its library names a method by that alone.
/// </summary>
internal static class ExceptionStack
{
    // The flags of a method descriptor, at offset 6, start with its kind; 7 is a dynamic method in every runtime.
    private const int DescriptorBytes = 8;
    private const int DescriptorKindMask = 7;
    private const int DynamicMethodKind = 7;

    // ClrMD reads no longer stack; an array longer than its frames take is not read whole.
    private const int MaxRecordedBytes = ClrMapping.MaxStackDepth * 64;

    // One object for each frame at most, in an array that the runtime makes twice as long when it is full.
    private const int MaxKept = 2 * ClrMapping.MaxStackDepth;

    // A recorded frame: its instruction, its stack pointer, its method's descriptor and flags.
    private const int PointersOfFrame = 4;

    /// <summary>
    /// The frames that an exception was thrown through, innermost first, as ClrMD reads them. Since .NET 9, the array of an
    /// exception that went through a method which can be collected, such as a compiled expression, is inside another one that
    /// keeps those methods alive, and ClrMD then finds no frames. It fails on an array that a damaged dump lost.
    /// </summary>
    public static IEnumerable<ClrStackFrame> Frames(ClrException exception) => Trace(exception, out _) switch
    {
        null => [],
        (_, true) => Frames(exception, Recorded(exception)),
        _ => exception.EnumerateExceptionStackTrace(),
    };

    /// <summary>Whether a damaged dump lost the array of the frames, or what leads to it. An exception that no code threw has none.</summary>
    public static bool IsLost(ClrException exception)
    {
        Trace(exception, out bool lost);
        return lost;
    }

    /// <summary>The frames in the array of an exception of .NET 9 or later.</summary>
    /// <param name="exception">The exception.</param>
    /// <param name="recorded">The array, pointer by pointer: how many frames, and how many of them are kept alive, then the thread, then the frames.</param>
    internal static IEnumerable<ClrStackFrame> Frames(ClrException exception, ulong[] recorded)
    {
        ClrRuntime runtime = exception.Type.Heap.Runtime;
        int first = (2 * sizeof(uint) / runtime.DataTarget.DataReader.PointerSize) + 1;
        uint count = recorded is [var counts, ..] ? (uint)counts : 0;
        for (int at = first; count > 0 && at + PointersOfFrame <= recorded.Length; at += PointersOfFrame, count--)
        {
            yield return new ClrStackFrame(exception.Thread, null, recorded[at], recorded[at + 1], ClrStackFrameKind.ManagedMethod, runtime.GetMethodByHandle(recorded[at + 2]), frameName: null);
        }
    }

    /// <summary>The frames, innermost first.</summary>
    public static IEnumerable<ExceptionFrame> Read(ClrException exception, DacProcess? dac)
    {
        ClrRuntime runtime = exception.Type.Heap.Runtime;
        ulong[]? recorded = null;
        foreach (ClrStackFrame frame in Frames(exception))
        {
            yield return frame is { Kind: ClrStackFrameKind.ManagedMethod, Method: null }
                ? Named(exception, frame, runtime, dac, recorded ??= Recorded(exception))
                : new ExceptionFrame(frame, null, null);
        }
    }

    private static ExceptionFrame Named(ClrException exception, ClrStackFrame frame, ClrRuntime runtime, DacProcess? dac, ulong[] recorded)
    {
        // By its code, the library finds a dynamic method, which no module defines.
        (ulong MethodDesc, string? Name)? byCode = StackReport.DynamicMethodAt(dac, frame);
        if (StackReport.IsDynamicMethod(byCode?.Name))
        {
            return new ExceptionFrame(frame, StackReport.FrameName(dac, frame), null);
        }

        ulong methodDesc = MethodDescOf(recorded, frame.InstructionPointer, frame.StackPointer) is not 0 and var found ? found : byCode?.MethodDesc ?? 0;
        if (methodDesc != 0 && KeptMethod(exception, methodDesc) is { } kept)
        {
            return new ExceptionFrame(frame, StackReport.DynamicClass + kept, null);
        }

        (string name, string? module) = methodDesc == 0 ? (ExceptionFrame.Unnamed, null) : Described(runtime, dac, methodDesc);
        return new ExceptionFrame(frame, name, module ?? (name == StackReport.UnnamedDynamicMethod ? null : ImageAt(runtime, frame.InstructionPointer)));
    }

    /// <summary>
    /// The name of the dynamic method at a descriptor that the runtime recorded, as the program gave it; null when the exception
    /// keeps none for that descriptor. A heap dump that .NET writes on Windows can lack what the runtime knows of such a method,
    /// but it has the objects that the exception keeps alive so that its stack can be printed: the resolvers of the
    /// <c>DynamicMethod</c>s that it went through, which are in an array of their own up to .NET 8 and behind the frames since .NET 9.
    /// </summary>
    internal static string? KeptMethod(ClrException exception, ulong methodDesc)
    {
        ClrObject thrown = exception.Type.Heap.GetObject(exception.Address);
        if ((!thrown.TryReadObjectField("_dynamicMethods", out ClrObject keeper) && !thrown.TryReadObjectField("_stackTrace", out keeper))
            || keeper is not { IsValid: true, Type: { IsArray: true, ComponentType.IsObjectReference: true } })
        {
            return null;
        }

        IDataReader memory = exception.Type.Heap.Runtime.DataTarget.DataReader;
        ClrArray kept = keeper.AsArray();
        for (int i = 0; i < Math.Min(kept.Length, MaxKept); i++)
        {
            if (kept.GetObjectValue(i) is { IsNull: false } resolver && resolver.TryReadObjectField("m_method", out ClrObject method)
                && method.TryReadObjectField("_methodHandle", out ClrObject handle) && handle.Type?.GetFieldByName("m_value") is { } value
                && memory.ReadPointer(value.GetAddress(handle.Address), out ulong described) && described == methodDesc)
            {
                return ClrDelegates.DynamicMethodName(method);
            }
        }

        return null;
    }

    /// <summary>
    /// The name of the method at a descriptor that the runtime recorded, as <see cref="ClrMapping.MethodName"/> gives it,
    /// and the file name of the module that defines it, null when the descriptor does not lead to it.
    /// </summary>
    internal static (string Name, string? Module) Described(ClrRuntime runtime, DacProcess? dac, ulong methodDesc)
    {
        Span<byte> descriptor = stackalloc byte[DescriptorBytes];
        if (runtime.DataTarget.DataReader.Read(methodDesc, descriptor) != descriptor.Length)
        {
            return (ExceptionFrame.Unnamed, null);
        }

        // The library crashes on the descriptor of a dynamic method that was collected, so it is not asked for one.
        if ((BinaryPrimitives.ReadUInt16LittleEndian(descriptor[6..]) & DescriptorKindMask) == DynamicMethodKind)
        {
            return (StackReport.UnnamedDynamicMethod, null);
        }

        string? module = ClrCode.MethodTableOf(runtime, methodDesc) is { } table && runtime.GetTypeByMethodTable(table) is { } type && type.MethodTable == table
            ? ClrMapping.FileName(type.Module.Name)
            : null;
        return (dac?.MethodName(methodDesc) is { } signature ? RuntimeNames.Method(signature) : ExceptionFrame.Unnamed, module);
    }

    /// <summary>
    /// The method descriptor that a recorded stack holds for the frame at <paramref name="ip"/> and <paramref name="sp"/>;
    /// 0 when it holds none. Every runtime records a frame as its instruction, stack pointer and method descriptor in a
    /// row; what comes before the first and between them differs.
    /// </summary>
    internal static ulong MethodDescOf(ReadOnlySpan<ulong> recorded, ulong ip, ulong sp)
    {
        for (int i = 0; i + 2 < recorded.Length; i++)
        {
            // ClrMD can move the return address of a call back into the call.
            if (recorded[i + 1] == sp && (recorded[i] == ip || recorded[i] == ip + 1))
            {
                return recorded[i + 2];
            }
        }

        return 0;
    }

    // The array the runtime keeps the frames in, pointer by pointer.
    internal static ulong[] Recorded(ClrException exception) =>
        Trace(exception, out _) is ({ Length: > 0, Type: { } type } array, _) && exception.Type.Heap.Runtime.DataTarget.DataReader is var memory
            ? Pointers(memory, array.Address + type.ElementsOffset, Math.Min(array.Length, MaxRecordedBytes))
            : [];

    // The array of the frames: the exception's own, or since .NET 9 the first of an array that also holds what keeps the
    // frames' dynamic methods alive, and whether it is that one.
    private static (ClrArray Frames, bool IsKept)? Trace(ClrException exception, out bool lost)
    {
        ClrObject thrown = exception.Type.Heap.GetObject(exception.Address);
        if (ArrayAt(thrown.TryReadObjectField("_stackTrace", out ClrObject trace) ? trace : default, out lost) is not { } array)
        {
            // A damaged dump can lack the runtime's record of the exception's fields.
            lost |= thrown.Type?.GetFieldByName("_stackTrace") is null;
            return null;
        }

        return trace.Type?.ComponentType is not { IsObjectReference: true } ? (array, false)
            : array.Length > 0 && ArrayAt(array.GetObjectValue(0), out lost) is { } frames ? (frames, true)
            : null;

        static ClrArray? ArrayAt(ClrObject of, out bool lost)
        {
            bool isArray = of is { IsValid: true, IsArray: true };
            lost = !of.IsNull && !isArray;
            return isArray ? of.AsArray() : null;
        }
    }

    private static ulong[] Pointers(IDataReader memory, ulong address, int bytes)
    {
        byte[] data = new byte[bytes];
        int read = memory.Read(address, data);
        ulong[] pointers = new ulong[read / memory.PointerSize];
        for (int i = 0; i < pointers.Length; i++)
        {
            ReadOnlySpan<byte> pointer = data.AsSpan(i * memory.PointerSize);
            pointers[i] = memory.PointerSize == sizeof(ulong) ? BinaryPrimitives.ReadUInt64LittleEndian(pointer) : BinaryPrimitives.ReadUInt32LittleEndian(pointer);
        }

        return pointers;
    }

    // The module whose image holds precompiled code; a composite image holds that of several, and names none of them.
    private static string? ImageAt(ClrRuntime runtime, ulong ip) =>
        runtime.EnumerateModules().FirstOrDefault(m => m.ImageBase != 0 && ip - m.ImageBase < m.Size) is { } module ? ClrMapping.FileName(module.Name) : null;
}

/// <summary>A frame of the stack an exception was thrown through.</summary>
/// <param name="Frame">The frame as ClrMD reads it.</param>
/// <param name="Name">The name of its method, when ClrMD does not read the method.</param>
/// <param name="Module">The file name of the module that defines a method that ClrMD does not read; null when that is not known.</param>
internal readonly record struct ExceptionFrame(ClrStackFrame Frame, string? Name, string? Module)
{
    /// <summary>A method the dump cannot name, as <see cref="ClrMapping.MethodName"/> names one.</summary>
    public const string Unnamed = "?.?";

    /// <summary>Whether the frame's method is defined in the core library.</summary>
    public bool InCoreLibrary => Frame.Method is { } method ? ClrMapping.IsCoreLibrary(method) : ClrMapping.IsCoreLibrary(Module);

    /// <summary>The frame as reports list it; null for what is no frame.</summary>
    public Frame? Mapped => Name is null
        ? ClrMapping.Frame(Frame)
        : new Frame { Kind = FrameKind.Managed, Name = Name, Module = Module, InstructionPointer = Hex.Address(Frame.InstructionPointer) };
}
