// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Buffers;
using System.Security.Cryptography;
using System.Text;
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

    public static ThreadRef Thread(ClrThread thread) => new() { ManagedThreadId = thread.ManagedThreadId, OSThreadId = thread.OSThreadId };

    public static string MethodName(ClrMethod method) => $"{method.Type.Name ?? "?"}.{method.Name ?? "?"}";

    public static Frame? Frame(ClrStackFrame frame) => frame switch
    {
        { Kind: ClrStackFrameKind.ManagedMethod, Method: { } method } => new Frame
        {
            Kind = FrameKind.Managed,
            Name = MethodName(method),
            Module = FileName(method.Type.Module.Name),
            InstructionPointer = Hex.Address(frame.InstructionPointer),
        },
        { Kind: ClrStackFrameKind.Runtime } => new Frame
        {
            Kind = FrameKind.Runtime,
            Name = frame.FrameName ?? "runtime frame",
            InstructionPointer = Hex.Address(frame.InstructionPointer),
        },
        _ => null,
    };

    /// <summary>Reads a thread's stack; <paramref name="signature"/>, when given, receives every frame name read.</summary>
    public static Stack ReadStack(ClrThread thread, IncrementalHash? signature = null) =>
        ReadStack(thread.EnumerateStackTrace(includeContext: false, maxFrames: MaxStackDepth + 1), signature);

    public static ExceptionDetail Exception(ClrException exception) => Exception(exception, depth: 0);

    private static ExceptionDetail Exception(ClrException exception, int depth)
    {
        Stack stack = ReadStack(exception.EnumerateExceptionStackTrace(), signature: null);
        return new ExceptionDetail
        {
            Address = Hex.Address(exception.Address),
            Type = exception.Type.Name ?? "?",
            Message = exception.Message,
            HResult = exception.HResult,
            Frames = stack.Frames,
            FrameCount = stack.FrameCount,
            FrameCountIsLowerBound = stack.FrameCountIsLowerBound,
            InnerException = exception.Inner is { } inner && depth < MaxInnerExceptionDepth ? Exception(inner, depth + 1) : null,
        };
    }

    internal static Stack ReadStack(IEnumerable<ClrStackFrame> frames, IncrementalHash? signature)
    {
        List<Frame> kept = [];
        int read = 0;
        int count = 0;
        foreach (ClrStackFrame frame in frames)
        {
            if (++read > MaxStackDepth)
            {
                return new Stack(kept, count, FrameCountIsLowerBound: true);
            }

            if (Frame(frame) is not { } mapped)
            {
                continue;
            }

            count++;
            if (signature is not null)
            {
                AppendLine(signature, mapped.Name);
            }

            if (kept.Count < MaxFrames)
            {
                kept.Add(mapped);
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

    // Module paths come from the dump's OS, so both separators are possible whatever the host is.
    private static string? FileName(string? path) => path is null ? null : path[(path.LastIndexOfAny(['/', '\\']) + 1)..];

    /// <summary>The innermost frames of a stack, and how deep it is.</summary>
    public readonly record struct Stack(IReadOnlyList<Frame> Frames, int FrameCount, bool FrameCountIsLowerBound);
}
