// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Buffers.Binary;
using System.Globalization;
using System.Text.Json;
using Microsoft.Diagnostics.Runtime;

namespace DumpMiner.Dumps;

/// <summary>
/// The data descriptor that .NET 10 and later runtimes publish for diagnostic tools (the cDAC contract descriptor):
/// the field offsets of runtime types and the addresses of runtime globals, so a reader does not hard-code layouts that
/// change between runtime builds. Format: docs/design/datacontracts/contract-descriptor.md in dotnet/runtime.
/// </summary>
internal sealed class RuntimeDataDescriptor
{
    private const ulong Magic = 0x0043414443434e44; // "DNCCDAC\0", little-endian
    private const uint MaxJsonBytes = 4 << 20;
    private const uint MaxPointers = 1 << 16;

    private readonly Dictionary<string, Dictionary<string, int>> _types;
    private readonly Dictionary<string, ulong> _globals;

    private RuntimeDataDescriptor(Dictionary<string, Dictionary<string, int>> types, Dictionary<string, ulong> globals)
    {
        _types = types;
        _globals = globals;
    }

    /// <summary>Reads the descriptor at <paramref name="address"/>; null when the dump does not hold it or it is not valid.</summary>
    public static RuntimeDataDescriptor? TryRead(IMemoryReader memory, ulong address) => TryRead(memory.Read, address);

    /// <summary>Reads the descriptor at <paramref name="address"/> with <paramref name="read"/>; null when the memory does not hold it or it is not valid.</summary>
    internal static RuntimeDataDescriptor? TryRead(ReadMemory read, ulong address)
    {
        if (address == 0 || ReadUInt64(read, address) != Magic ||
            ReadUInt32(read, address + 8) is not { } flags || ReadUInt32(read, address + 12) is not { } jsonSize || jsonSize is 0 or > MaxJsonBytes)
        {
            return null;
        }

        // Bit 1 of the flags marks a target with 32-bit pointers; the fields after it move accordingly.
        uint pointerSize = (flags & 2) != 0 ? 4u : 8u;
        ulong jsonAddress = ReadPointer(read, address + 16, pointerSize);
        ulong countAddress = address + 16 + pointerSize;
        if (jsonAddress == 0 || ReadUInt32(read, countAddress) is not { } pointerCount || pointerCount > MaxPointers)
        {
            return null;
        }

        ulong pointerData = ReadPointer(read, countAddress + 8, pointerSize);
        byte[] json = new byte[jsonSize];
        if (read(jsonAddress, json) != json.Length)
        {
            return null;
        }

        var pointers = new ulong[pointerCount];
        for (uint i = 0; i < pointerCount; i++)
        {
            pointers[i] = ReadPointer(read, pointerData + (i * pointerSize), pointerSize);
        }

        try
        {
            return Parse(json, pointers);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>
    /// Parses the descriptor's JSON; indirect global values index <paramref name="pointers"/>. Entries of a shape this
    /// reader does not know are skipped, so a newer runtime's additions do not hide the entries it needs.
    /// </summary>
    internal static RuntimeDataDescriptor Parse(ReadOnlyMemory<byte> json, IReadOnlyList<ulong> pointers)
    {
        using JsonDocument document = JsonDocument.Parse(json);
        JsonElement root = document.RootElement;

        var types = new Dictionary<string, Dictionary<string, int>>(StringComparer.Ordinal);
        if (root.TryGetProperty("types", out JsonElement typesElement) && typesElement.ValueKind == JsonValueKind.Object)
        {
            foreach (JsonProperty type in typesElement.EnumerateObject())
            {
                if (type.Value.ValueKind != JsonValueKind.Object)
                {
                    continue;
                }

                var fields = new Dictionary<string, int>(StringComparer.Ordinal);
                foreach (JsonProperty field in type.Value.EnumerateObject())
                {
                    // A field is an offset, or [offset, "type name"]; "!" is the size of the type.
                    if (TryNumber(Untyped(field.Value), out ulong offset) && offset <= int.MaxValue)
                    {
                        fields[field.Name] = (int)offset;
                    }
                }

                types[type.Name] = fields;
            }
        }

        var globals = new Dictionary<string, ulong>(StringComparer.Ordinal);
        if (root.TryGetProperty("globals", out JsonElement globalsElement) && globalsElement.ValueKind == JsonValueKind.Object)
        {
            foreach (JsonProperty global in globalsElement.EnumerateObject())
            {
                // A global is a value, or [value, "type name"]; a value is a number, or [index] into the pointer data.
                // Globals that are not numbers, such as the name of the target OS, are not needed here.
                JsonElement value = Untyped(global.Value);
                if (value is { ValueKind: JsonValueKind.Array } indirect)
                {
                    if (indirect.GetArrayLength() == 1 && TryNumber(indirect[0], out ulong index) && index < (ulong)pointers.Count)
                    {
                        globals[global.Name] = pointers[(int)index];
                    }
                }
                else if (TryNumber(value, out ulong number))
                {
                    globals[global.Name] = number;
                }
            }
        }

        return new RuntimeDataDescriptor(types, globals);
    }

    /// <summary>The offset of a field from the start of its type.</summary>
    public bool TryGetOffset(string type, string field, out int offset)
    {
        offset = 0;
        return _types.TryGetValue(type, out var fields) && field != "!" && fields.TryGetValue(field, out offset);
    }

    /// <summary>The size of a type in bytes, when the runtime publishes it.</summary>
    public bool TryGetSize(string type, out int size)
    {
        size = 0;
        return _types.TryGetValue(type, out var fields) && fields.TryGetValue("!", out size);
    }

    /// <summary>The value of a global; for a pointer global, the address of the runtime variable.</summary>
    public bool TryGetGlobal(string name, out ulong value) => _globals.TryGetValue(name, out value);

    /// <summary>The value of a <c>[value, "type name"]</c> pair; any other element as it is.</summary>
    private static JsonElement Untyped(JsonElement element) =>
        element is { ValueKind: JsonValueKind.Array } pair && pair.GetArrayLength() == 2 && pair[1].ValueKind == JsonValueKind.String ? pair[0] : element;

    /// <summary>Reads a number written as a JSON number, a decimal string or a "0x" hex string.</summary>
    private static bool TryNumber(JsonElement value, out ulong number)
    {
        number = 0;
        return value.ValueKind switch
        {
            JsonValueKind.Number => value.TryGetUInt64(out number),
            JsonValueKind.String when value.GetString() is { } text && text.StartsWith("0x", StringComparison.OrdinalIgnoreCase) =>
                ulong.TryParse(text.AsSpan(2), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out number),
            JsonValueKind.String => ulong.TryParse(value.GetString(), NumberStyles.None, CultureInfo.InvariantCulture, out number),
            _ => false,
        };
    }

    private static ulong ReadPointer(ReadMemory read, ulong address, uint pointerSize) =>
        (pointerSize == 4 ? ReadUInt32(read, address) : ReadUInt64(read, address)) ?? 0;

    private static uint? ReadUInt32(ReadMemory read, ulong address)
    {
        Span<byte> bytes = stackalloc byte[4];
        return read(address, bytes) == bytes.Length ? BinaryPrimitives.ReadUInt32LittleEndian(bytes) : null;
    }

    private static ulong? ReadUInt64(ReadMemory read, ulong address)
    {
        Span<byte> bytes = stackalloc byte[8];
        return read(address, bytes) == bytes.Length ? BinaryPrimitives.ReadUInt64LittleEndian(bytes) : null;
    }
}
