// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Buffers;
using System.Security.Cryptography;
using System.Text;
using DumpMiner.Dumps;
using Microsoft.Diagnostics.Runtime;

namespace DumpMiner.Analysis;

/// <summary>Converts ClrMD objects to report types, so every rule names threads, frames and exceptions the same way.</summary>
internal static class ClrMapping
{
    /// <summary>Most frames kept per stack; the innermost ones explain what the thread was doing.</summary>
    public const int MaxFrames = 256;

    /// <summary>Most frames read per stack. Runaway recursion or a corrupt stack would otherwise be walked without end.</summary>
    public const int MaxStackDepth = 4096;

    /// <summary>Most inner exceptions read per exception, because a corrupt dump can make the chain a cycle.</summary>
    public const int MaxInnerExceptionDepth = 8;

    // What ClrMD gives as the name of a method whose signature it cannot take apart.
    private const string NoName = "{error}";

    public static ThreadRef Thread(ClrThread thread) => new() { ManagedThreadId = thread.ManagedThreadId, OSThreadId = thread.OSThreadId };

    /// <summary>
    /// Whether the dump gives the method's name. Where it lacks the metadata of the method's module, the runtime's library
    /// answers with the module's name alone, for which ClrMD has a name of its own.
    /// </summary>
    public static bool IsNamed(ClrMethod method) => method.Name != NoName;

    /// <summary>A method's name without its type and without the types that a generic one is made with; null when neither the dump nor a file has it.</summary>
    public static string? OwnName(ClrMethod method) => !IsNamed(method) ? MetadataNames.Of(method) : method.Name is { } name ? RuntimeAsyncCalls.WithoutInstantiation(name) : null;

    /// <summary>
    /// A method's type and name, or, where the dump lacks its name, what tells it from every other method: <c>Shop.dll!0x060004a2</c>.
    /// A minidump of Windows without the metadata of a module still has the whole name of each method on its stacks.
    /// </summary>
    public static string MethodName(ClrMethod method) => IsNamed(method) && method.Type.Name is null && method.Signature is { } signature ? RuntimeNames.Method(signature) :
        (IsNamed(method) ? method.Name ?? "?" : MetadataNames.Of(method)) is { } name
            ? $"{method.Type.DisplayName ?? "?"}.{name}"
            : $"{FileName(method.Type.Module.Name) ?? "?"}!0x{method.MetadataToken:x8}";

    /// <summary>
    /// The name of the type that declares a method, as <see cref="MethodName"/> starts with it: where the dump names the method
    /// alone, that is part of the method's name. Null for a type without a name.
    /// </summary>
    public static string? DeclaringType(ClrMethod method) =>
        method.Type.Name is null && method.Name is { } name && MethodName(method) is var whole && whole.EndsWith($".{name}", StringComparison.Ordinal)
            ? whole[..^(name.Length + 1)]
            : method.Type.DisplayName;

    /// <summary>Whether what <see cref="MethodName"/> gave a method is its token, since the dump lacks its name.</summary>
    public static bool IsToken(string methodName) => methodName.LastIndexOf("!0x06", StringComparison.Ordinal) is > 0 and var at && at == methodName.Length - "!0x06000000".Length;

    /// <summary>The object, when it is one; null for a stale address, such as a handle's object once it was collected.</summary>
    public static ObjectRef? Reference(ClrObject obj) =>
        obj is { IsValid: true, IsFree: false } ? new ObjectRef { Address = Hex.Address(obj.Address), Type = obj.Type?.DisplayName ?? HeapGraph.UnknownType } : null;

    public static MethodRef Method(ClrMethod method) => new()
    {
        Name = MethodName(method),
        Signature = IsNamed(method) ? method.Signature : null,
        Module = FileName(method.Type.Module.Name),
        // A method the runtime made, such as an IL stub for a call between managed and native code, has a token with no
        // row in its module's metadata.
        MetadataToken = (method.MetadataToken & 0xFFFFFF) == 0 ? null : $"0x{method.MetadataToken:x8}",
        MethodDesc = method.MethodDesc == 0 ? null : Hex.Address(method.MethodDesc),
    };

    public static Frame? Frame(ClrStackFrame frame) => frame switch
    {
        { Kind: ClrStackFrameKind.ManagedMethod, Method: { } method } => new Frame
        {
            Kind = FrameKind.Managed,
            Name = MethodName(method),
            Module = FileName(method.Type.Module.Name),
            InstructionPointer = Hex.Address(frame.InstructionPointer),
            IsMadeByCompiler = ClrClosures.IsMadeForUnnamed(method),
        },
        { Kind: ClrStackFrameKind.Runtime } => new Frame
        {
            Kind = FrameKind.Runtime,
            Name = frame.FrameName ?? "runtime frame",
            InstructionPointer = Hex.Address(frame.InstructionPointer),
        },
        _ => null,
    };

    /// <summary>
    /// An exception and the stack it was thrown through; <paramref name="dac"/> names the methods of that stack that ClrMD
    /// does not read.
    /// </summary>
    /// <param name="exception">The exception.</param>
    /// <param name="dac">The runtime's data access library; null when it is not open.</param>
    /// <param name="valueOf">Finds what was null or zero for it and for its inner exceptions; null leaves that out.</param>
    public static ExceptionDetail Exception(ClrException exception, DacProcess? dac, Func<ClrException, FaultingValue?>? valueOf = null) => Exception(exception, dac, valueOf, depth: 0);

    private static ExceptionDetail Exception(ClrException exception, DacProcess? dac, Func<ClrException, FaultingValue?>? valueOf, int depth)
    {
        Stack stack = ReadStack(ExceptionStack.Read(exception, dac).Select(static f => f.Mapped), signature: null);
        return new ExceptionDetail
        {
            Address = Hex.Address(exception.Address),
            Type = exception.Type.DisplayName ?? "?",
            Message = exception.Message,
            HResult = exception.HResult,
            Frames = stack.Frames,
            FrameCount = stack.FrameCount,
            FrameCountIsLowerBound = stack.FrameCountIsLowerBound,
            FaultingValue = valueOf?.Invoke(exception),
            KeptStack = KeptStacks.Read(exception),
            InnerExceptionCount = KeptStacks.InnerExceptions(exception) is > 1 and var count ? count : null,
            InnerException = exception.Inner is { } inner && depth < MaxInnerExceptionDepth ? Exception(inner, dac, valueOf, depth + 1) : null,
        };
    }

    /// <summary>Maps the frames of a stack; <paramref name="signature"/>, when given, receives every frame name read.</summary>
    public static Stack ReadStack(IEnumerable<ClrStackFrame> frames, IncrementalHash? signature) => ReadStack(frames, signature, dac: null);

    /// <summary>
    /// Maps the frames of a stack as <see cref="StackReport.MappedFrame"/> does, naming the dynamic methods that
    /// <paramref name="dac"/> finds; <paramref name="signature"/>, when given, receives every frame name read.
    /// </summary>
    public static Stack ReadStack(IEnumerable<ClrStackFrame> frames, IncrementalHash? signature, DacProcess? dac) =>
        ReadStack(frames.Select(frame => StackReport.MappedFrame(dac, frame)), signature);

    // Null stands for what was read and is no frame.
    private static Stack ReadStack(IEnumerable<Frame?> frames, IncrementalHash? signature)
    {
        List<Frame> kept = [];
        int read = 0;
        int count = 0;
        foreach (Frame? frame in frames)
        {
            if (++read > MaxStackDepth)
            {
                return new Stack(kept, count, FrameCountIsLowerBound: true);
            }

            if (frame is null)
            {
                continue;
            }

            count++;
            if (signature is not null)
            {
                AppendLine(signature, frame.Name);
            }

            if (kept.Count < MaxFrames)
            {
                kept.Add(frame);
            }
        }

        return new Stack(kept, count, FrameCountIsLowerBound: false);
    }

    private static void AppendLine(IncrementalHash hash, string text)
    {
        const int StackLimit = 512;
        int maxBytes = Encoding.UTF8.GetMaxByteCount(text.Length);
        byte[]? rented = maxBytes > StackLimit ? ArrayPool<byte>.Shared.Rent(maxBytes) : null;
        try
        {
            Span<byte> buffer = rented ?? stackalloc byte[StackLimit];
            hash.AppendData(buffer[..Encoding.UTF8.GetBytes(text, buffer)]);
            hash.AppendData("\n"u8);
        }
        finally
        {
            if (rented is not null)
            {
                ArrayPool<byte>.Shared.Return(rented);
            }
        }
    }

    /// <summary>The file name of a module path. Paths come from the dump's OS, so both separators are possible whatever the host is.</summary>
    public static string? FileName(string? path) => path is null ? null : path[(path.LastIndexOfAny(['/', '\\']) + 1)..];

    /// <summary>Whether a module file is the core library: System.Private.CoreLib on .NET, mscorlib on .NET Framework.</summary>
    public static bool IsCoreLibrary(string? fileName) =>
        string.Equals(fileName, "System.Private.CoreLib.dll", StringComparison.OrdinalIgnoreCase) || string.Equals(fileName, "mscorlib.dll", StringComparison.OrdinalIgnoreCase);

    /// <summary>Whether a method is defined in the core library.</summary>
    public static bool IsCoreLibrary(ClrMethod method) => IsCoreLibrary(FileName(method.Type.Module.Name));

    /// <summary>Whether <paramref name="type"/> is the type named <paramref name="name"/>, or derives from it.</summary>
    public static bool IsOrDerivesFrom(ClrType type, string name) => type.DisplayName == name || DerivesFrom(type, name);

    /// <summary>Whether <paramref name="type"/> derives from the type named <paramref name="baseType"/>, not counting itself.</summary>
    public static bool DerivesFrom(ClrType type, string baseType)
    {
        for (ClrType? current = type.BaseType; current is not null; current = current.BaseType)
        {
            if (current.DisplayName == baseType)
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// Reads a reference field, also one whose declared type the process never loaded, such as
    /// <c>X509CertificateCollection</c> in a process that never used a certificate: ClrMD cannot type such a field, so it
    /// does not read it as a reference, and its pointer is read instead. False when the object has no such field, or the
    /// field holds what is not an object.
    /// </summary>
    public static bool TryReadReference(ClrObject obj, string name, out ClrObject value)
    {
        if (obj.TryReadObjectField(name, out value))
        {
            return true;
        }

        if (obj.Type?.GetFieldByName(name) is not { } field || !ObjectReader.IsReference(field) ||
            !obj.Type.Heap.Runtime.DataTarget.DataReader.ReadPointer(field.GetAddress(obj.Address), out ulong pointer))
        {
            return false;
        }

        value = obj.Type.Heap.GetObject(pointer);
        return pointer == 0 || value.IsValid;
    }

    /// <summary>The innermost frames of a stack, and how deep it is.</summary>
    public readonly record struct Stack(IReadOnlyList<Frame> Frames, int FrameCount, bool FrameCountIsLowerBound);
}
