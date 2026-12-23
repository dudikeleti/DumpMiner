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

    /// <summary>The frames, innermost first.</summary>
    public static IEnumerable<ExceptionFrame> Read(ClrException exception, DacProcess? dac)
    {
        ClrRuntime runtime = exception.Type.Heap.Runtime;
        ulong[]? recorded = null;
        foreach (ClrStackFrame frame in exception.EnumerateExceptionStackTrace())
        {
            yield return frame is { Kind: ClrStackFrameKind.ManagedMethod, Method: null }
                ? Named(frame, runtime, dac, recorded ??= Recorded(exception))
                : new ExceptionFrame(frame, null, null);
        }
    }

    private static ExceptionFrame Named(ClrStackFrame frame, ClrRuntime runtime, DacProcess? dac, ulong[] recorded)
    {
        // By its code, the library finds a dynamic method, which no module defines.
        (ulong MethodDesc, string? Name)? byCode = StackReport.DynamicMethodAt(dac, frame);
        if (StackReport.IsDynamicMethod(byCode?.Name))
        {
            return new ExceptionFrame(frame, StackReport.FrameName(dac, frame), null);
        }

        ulong methodDesc = MethodDescOf(recorded, frame.InstructionPointer, frame.StackPointer) is not 0 and var found ? found : byCode?.MethodDesc ?? 0;
        (string name, string? module) = methodDesc == 0 ? (ExceptionFrame.Unnamed, null) : Described(runtime, dac, methodDesc);
        return new ExceptionFrame(frame, name, module ?? (name == StackReport.UnnamedDynamicMethod ? null : ImageAt(runtime, frame.InstructionPointer)));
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

    // The array the runtime keeps the frames in, pointer by pointer: the exception's own, or since .NET 9 the first of an
    // array that also holds what keeps the frames' dynamic methods alive.
    internal static ulong[] Recorded(ClrException exception)
    {
        ClrHeap heap = exception.Type.Heap;
        if (!heap.GetObject(exception.Address).TryReadObjectField("_stackTrace", out ClrObject trace) || trace.IsNull || !trace.IsArray)
        {
            return [];
        }

        ClrArray array = trace.AsArray();
        if (trace.Type?.ComponentType is { IsObjectReference: true })
        {
            if (array.Length == 0 || array.GetObjectValue(0) is not { IsNull: false, IsArray: true } frames)
            {
                return [];
            }

            array = frames.AsArray();
        }

        return array is { Length: > 0, Type: { } type } && heap.Runtime.DataTarget.DataReader is var memory
            ? Pointers(memory, type.GetArrayElementAddress(array.Address, 0), Math.Min(array.Length, MaxRecordedBytes))
            : [];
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
