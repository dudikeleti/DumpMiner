// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Buffers.Binary;
using System.Text;
using Microsoft.Diagnostics.Runtime;

namespace DumpMiner.Native;

/// <summary>
/// A C++ exception that Microsoft's C++ runtime raised as the Windows exception 0xe06d7363: the types its catch clauses
/// can catch it as, read from the throw information the compiler wrote into the throwing module, and the message of a
/// <c>std::exception</c>.
/// </summary>
/// <param name="Module">The module that threw it, as its parameters name it by its base.</param>
/// <param name="Types">
/// The types it can be caught as, most derived first, such as <c>OrderError</c>, <c>std::runtime_error</c>,
/// <c>std::exception</c>; a type that is not a class, struct or built-in type keeps its decorated name. Empty when the
/// throw information could not be read.
/// </param>
/// <param name="Message">The text <c>what()</c> returns, for a <c>std::exception</c>; null when it is not one, or the dump does not hold the object.</param>
/// <param name="ObjectAddress">The thrown object.</param>
internal sealed record CxxException(NativeModule? Module, IReadOnlyList<string> Types, string? Message, ulong ObjectAddress)
{
    /// <summary>The exception code of a C++ exception: 'msc' with the high bits set.</summary>
    public const uint Code = 0xe06d7363;

    // The magic numbers of the compilers' exception information; 0x01994000 marks a pure managed throw, which has none.
    private static readonly HashSet<ulong> Magics = [0x19930520, 0x19930521, 0x19930522];

    private const int MaxTypes = 32;
    private const int MaxNameLength = 1024;
    private const int MaxMessageLength = 1024;

    /// <summary>
    /// Whether the parameters of an exception record are those of a 64-bit C++ throw: the magic number, the object,
    /// the throw information, and the base of a loaded module that holds that information.
    /// </summary>
    public static bool IsThrow(uint code, IReadOnlyList<ulong> parameters, NativeModuleSet modules) =>
        code == Code && parameters is [var magic, _, var throwInfo, var imageBase] && Magics.Contains(magic)
        && modules.Find(throwInfo) is { } module && module.Base == imageBase;

    /// <summary>Decodes the throw that the record's parameters describe; null when they are not of one.</summary>
    public static CxxException? Read(uint code, IReadOnlyList<ulong> parameters, NativeModuleSet modules, IDataReader memory)
    {
        if (!IsThrow(code, parameters, modules))
        {
            return null;
        }

        ulong objectAddress = parameters[1];
        NativeModule module = modules.Find(parameters[2])!;
        List<string> types = ReadTypes(module, parameters[2]);
        string? message = types.Contains("std::exception") ? ReadMessage(memory, modules, objectAddress) : null;
        return new CxxException(module, types, message, objectAddress);
    }

    // ThrowInfo (x64, image-relative): attributes, pmfnUnwind, pForwardCompat, pCatchableTypeArray. The array holds a
    // count and that many CatchableType RVAs; each CatchableType holds properties, then the TypeDescriptor's RVA. A
    // TypeDescriptor holds a vtable pointer, a spare pointer, then the decorated name.
    private static List<string> ReadTypes(NativeModule module, ulong throwInfo)
    {
        List<string> types = [];
        if (!module.TryReadUInt32(throwInfo + 12, out uint arrayRva) || arrayRva == 0
            || !module.TryReadUInt32(module.Base + arrayRva, out uint count) || count is 0 or > MaxTypes)
        {
            return types;
        }

        for (uint i = 0; i < count; i++)
        {
            if (!module.TryReadUInt32(module.Base + arrayRva + 4 + (4 * i), out uint catchableRva)
                || !module.TryReadUInt32(module.Base + catchableRva + 4, out uint descriptorRva)
                || Name(module, module.Base + descriptorRva + 16) is not { } decorated)
            {
                return [];
            }

            types.Add(CxxNames.Undecorate(decorated));
        }

        return types;
    }

    private static string? Name(NativeModule module, ulong address)
    {
        byte[] bytes = new byte[MaxNameLength];
        int length = 0;
        Span<byte> chunk = stackalloc byte[64];
        while (length < MaxNameLength)
        {
            int size = Math.Min(chunk.Length, MaxNameLength - length);
            if (!module.TryRead(address + (ulong)length, chunk[..size]))
            {
                return null;
            }

            int end = chunk[..size].IndexOf((byte)0);
            chunk[..(end < 0 ? size : end)].CopyTo(bytes.AsSpan(length));
            if (end >= 0)
            {
                length += end;
                return length > 0 && bytes[0] == '.' ? Encoding.ASCII.GetString(bytes, 0, length) : null;
            }

            length += size;
        }

        return null;
    }

    // Microsoft's std::exception holds its vtable pointer, then __std_exception_data: the message pointer and whether
    // to free it.
    private static string? ReadMessage(IDataReader memory, NativeModuleSet modules, ulong objectAddress)
    {
        Span<byte> header = stackalloc byte[16];
        if (memory.Read(objectAddress, header) != header.Length)
        {
            return null;
        }

        ulong vtable = BinaryPrimitives.ReadUInt64LittleEndian(header);
        ulong text = BinaryPrimitives.ReadUInt64LittleEndian(header[8..]);
        if (modules.Find(vtable) is null || text == 0)
        {
            return null;
        }

        byte[] bytes = new byte[MaxMessageLength];
        int read = memory.Read(text, bytes);
        int end = bytes.AsSpan(0, Math.Max(read, 0)).IndexOf((byte)0);
        if (end < 0)
        {
            return null;
        }

        string message;
        try
        {
            message = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true).GetString(bytes, 0, end);
        }
        catch (DecoderFallbackException)
        {
            return null;
        }

        // Stack memory the dump caught after the throw may hold other data: only text is taken for a message.
        return message.Any(c => char.IsControl(c) && c is not ('\t' or '\n' or '\r')) ? null : message;
    }
}
