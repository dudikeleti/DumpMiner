// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Buffers.Binary;
using System.Collections.Frozen;
using System.Text.Json;

namespace DumpMiner.Dumps;

/// <summary>
/// The layout of the runtime's own data structures, as the runtime describes them for diagnostic tools in its contract
/// descriptor (<c>DotNetRuntimeContractDescriptor</c>, .NET 9 and later): the offset of each field and the size of each
/// type the descriptor lists. A tool that reads these offsets keeps working when a runtime build moves a field.
/// </summary>
/// <remarks>
/// The format is dotnet/runtime's docs/design/datacontracts/contract-descriptor.md and data_descriptor.md, version 2.
/// Only the in-memory descriptor is read: a runtime whose descriptor names a baseline other than "empty" leaves fields
/// out of it, and is not read.
/// </remarks>
internal sealed class RuntimeDescriptor
{
    private const ulong Magic = 0x0043414443434e44; // "DNCCDAC\0", little-endian.
    private const int MaxDescriptorBytes = 1 << 22;

    private readonly FrozenDictionary<string, FrozenDictionary<string, int>> _fields;
    private readonly FrozenDictionary<string, int> _sizes;
    private readonly FrozenDictionary<string, string> _contracts;

    private RuntimeDescriptor(
        FrozenDictionary<string, FrozenDictionary<string, int>> fields, FrozenDictionary<string, int> sizes, FrozenDictionary<string, string> contracts)
    {
        _fields = fields;
        _sizes = sizes;
        _contracts = contracts;
    }

    /// <summary>
    /// Reads the descriptor at <paramref name="address"/>; null, with <paramref name="failure"/> saying why, when there is
    /// none or it cannot be read.
    /// </summary>
    /// <param name="read">Reads the dumped process's memory, returning the bytes read.</param>
    /// <param name="address">Where the runtime's <c>DotNetRuntimeContractDescriptor</c> is; 0 when it exports none.</param>
    /// <param name="failure">Why no descriptor was read; null when one was.</param>
    public static RuntimeDescriptor? Read(ReadMemory read, ulong address, out string? failure)
    {
        if (address == 0)
        {
            failure = "The runtime describes none of its data structures: only .NET 9 and later do.";
            return null;
        }

        // magic (8), flags (4), descriptor_size (4), descriptor (8), pointer_data_count (4), pad (4), pointer_data (8).
        Span<byte> header = stackalloc byte[24];
        if (read(address, header) != header.Length || BinaryPrimitives.ReadUInt64LittleEndian(header) != Magic || (BinaryPrimitives.ReadUInt32LittleEndian(header[8..]) & 0x2) != 0)
        {
            failure = "The dump lacks the runtime's description of its data structures, or it is not one of a 64-bit runtime.";
            return null;
        }

        uint size = BinaryPrimitives.ReadUInt32LittleEndian(header[12..]);
        ulong text = BinaryPrimitives.ReadUInt64LittleEndian(header[16..]);
        byte[] json = new byte[Math.Min(size, MaxDescriptorBytes)];
        if (size is 0 or > MaxDescriptorBytes || read(text, json) != json.Length)
        {
            failure = "The dump lacks the text of the runtime's description of its data structures.";
            return null;
        }

        try
        {
            RuntimeDescriptor? descriptor = Parse(json, out failure);
            return descriptor;
        }
        catch (Exception ex) when (ex is JsonException or FormatException or OverflowException or InvalidOperationException or KeyNotFoundException)
        {
            failure = $"The runtime's description of its data structures could not be read: {ex.Message}";
            return null;
        }
    }

    /// <summary>Reads a descriptor's JSON text; null, with <paramref name="failure"/> saying why, when it is not one this reader understands.</summary>
    internal static RuntimeDescriptor? Parse(ReadOnlySpan<byte> json, out string? failure)
    {
        var reader = new Utf8JsonReader(json, new JsonReaderOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true });
        using JsonDocument document = JsonDocument.ParseValue(ref reader);
        JsonElement root = document.RootElement;
        if (!root.TryGetProperty("version", out JsonElement version) || version.ValueKind != JsonValueKind.Number || version.GetInt32() != 2)
        {
            failure = "The runtime describes its data structures in a format this version of DumpMiner does not read.";
            return null;
        }

        if (root.TryGetProperty("baseline", out JsonElement baseline) && baseline.GetString() is { } name && name != "empty")
        {
            failure = $"The runtime describes its data structures as changes to a baseline ({name}) that DumpMiner does not have.";
            return null;
        }

        Dictionary<string, FrozenDictionary<string, int>> fields = [];
        Dictionary<string, int> sizes = [];
        if (root.TryGetProperty("types", out JsonElement types) && types.ValueKind == JsonValueKind.Object)
        {
            foreach (JsonProperty type in types.EnumerateObject())
            {
                Dictionary<string, int> offsets = [];
                foreach (JsonProperty field in type.Value.EnumerateObject())
                {
                    // Compact format: "!" is the type's size; a field is an offset, or [offset, "type"].
                    JsonElement value = field.Value.ValueKind == JsonValueKind.Array ? field.Value[0] : field.Value;
                    if (value.ValueKind != JsonValueKind.Number)
                    {
                        continue;
                    }

                    if (field.Name == "!")
                    {
                        sizes[type.Name] = value.GetInt32();
                    }
                    else
                    {
                        offsets[field.Name] = value.GetInt32();
                    }
                }

                fields[type.Name] = offsets.ToFrozenDictionary();
            }
        }

        Dictionary<string, string> contracts = [];
        if (root.TryGetProperty("contracts", out JsonElement listed) && listed.ValueKind == JsonValueKind.Object)
        {
            foreach (JsonProperty contract in listed.EnumerateObject())
            {
                contracts[contract.Name] = contract.Value.ValueKind == JsonValueKind.String ? contract.Value.GetString()! : contract.Value.GetRawText();
            }
        }

        failure = null;
        return new RuntimeDescriptor(fields.ToFrozenDictionary(), sizes.ToFrozenDictionary(), contracts.ToFrozenDictionary());
    }

    /// <summary>The version of the contract named <paramref name="contract"/> the runtime keeps, such as <c>c1</c>; null when it keeps none.</summary>
    public string? Contract(string contract) => _contracts.GetValueOrDefault(contract);

    /// <summary>The offset of <paramref name="field"/> in <paramref name="type"/>; null when the descriptor does not list it.</summary>
    public int? Offset(string type, string field) =>
        _fields.TryGetValue(type, out FrozenDictionary<string, int>? offsets) && offsets.TryGetValue(field, out int offset) ? offset : null;

    /// <summary>The size of <paramref name="type"/> in bytes; null when the descriptor does not give it.</summary>
    public int? Size(string type) => _sizes.TryGetValue(type, out int size) ? size : null;
}
