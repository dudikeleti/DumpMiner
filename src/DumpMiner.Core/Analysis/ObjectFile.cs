// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Collections.Frozen;
using System.Text;
using System.Text.Json.Serialization;
using DumpMiner.Serialization;
using Microsoft.Diagnostics.Runtime;
using Microsoft.Diagnostics.Runtime.DataReaders.Implementation;

namespace DumpMiner.Analysis;

/// <summary>Where to save an object and how.</summary>
public sealed record ObjectSave
{
    /// <summary>The file to write. It must not exist: a file is never replaced.</summary>
    public required string Path { get; init; }

    /// <summary>
    /// Whether to write the object's memory as the heap stores it, also for a string or an array, instead of a string's
    /// text or an array's elements.
    /// </summary>
    public bool Raw { get; init; }
}

/// <summary>What a saved file holds. New kinds may be added; treat an unknown kind as opaque.</summary>
[JsonConverter(typeof(KebabCaseEnumConverter<SavedContent>))]
public enum SavedContent
{
    /// <summary>A value this version does not know, read from a document of a later version. Never written.</summary>
    Unknown = -1,

    /// <summary>A string's text, as UTF-8 without a byte order mark; half of a surrogate pair becomes U+FFFD.</summary>
    Text,

    /// <summary>The elements of an array of numbers, characters or Booleans, as the process stored them (little-endian on every platform .NET runs on).</summary>
    Elements,

    /// <summary>
    /// The object as the heap stores it: its header word, its method table pointer and the rest of it, as many bytes
    /// as its size.
    /// </summary>
    Memory,
}

/// <summary>A file an object was saved to.</summary>
/// <param name="Path">The file written.</param>
/// <param name="Content">What the file holds.</param>
/// <param name="Bytes">The file's size in bytes.</param>
public sealed record SavedObject(string Path, SavedContent Content, long Bytes);

/// <summary>Writes heap objects to files.</summary>
public static class ObjectFile
{
    private const int ChunkBytes = 1 << 20;

    /// <summary>
    /// The element types, as dumps name them, of the arrays saved as their elements: those of numbers, characters and
    /// Booleans, whose elements are data rather than references or structs.
    /// </summary>
    public static FrozenSet<string> PrimitiveElementTypes { get; } = FrozenSet.Create(StringComparer.Ordinal,
        "System.Boolean", "System.Char", "System.SByte", "System.Byte", "System.Int16", "System.UInt16", "System.Int32", "System.UInt32",
        "System.Int64", "System.UInt64", "System.Single", "System.Double", "System.IntPtr", "System.UIntPtr");

    /// <summary>
    /// Whether an object of <paramref name="type"/> holds the process's data as such: a string, or an array of numbers,
    /// characters or Booleans, which can hold text, keys and buffers.
    /// </summary>
    /// <param name="type">Full name of the object's type, as the dump names it.</param>
    /// <param name="elementType">Its element type, for an array.</param>
    public static bool HoldsContents(string type, string? elementType) =>
        type == "System.String" || (elementType is not null && PrimitiveElementTypes.Contains(elementType));

    /// <summary>What saving an object of <paramref name="type"/> writes.</summary>
    /// <param name="type">Full name of the object's type, as the dump names it.</param>
    /// <param name="elementType">Its element type, for an array.</param>
    /// <param name="raw">Whether the object's memory is asked for.</param>
    public static SavedContent ContentOf(string type, string? elementType, bool raw) =>
        raw || !HoldsContents(type, elementType) ? SavedContent.Memory
            : type == "System.String" ? SavedContent.Text
            : SavedContent.Elements;

    /// <summary>
    /// A new file's path in <paramref name="folder"/> for an object: <c>&lt;address&gt;-&lt;type&gt;.txt</c> for text,
    /// <c>.bin</c> otherwise, with <c>-2</c>, <c>-3</c> and so on when that name is taken. The type is its simple name,
    /// without namespace, generic arguments or array brackets.
    /// </summary>
    public static string NewPath(string folder, string address, string type, SavedContent content)
    {
        ArgumentException.ThrowIfNullOrEmpty(folder);
        ArgumentException.ThrowIfNullOrEmpty(address);
        ArgumentNullException.ThrowIfNull(type);
        string simple = type.AsSpan()[..(type.IndexOfAny(['<', '[', '`']) is >= 0 and var end ? end : type.Length)].ToString();
        simple = simple[(simple.LastIndexOfAny(['.', '+']) + 1)..];
        string stem = PortableFileName.MakeValid($"{address}-{(simple.Length > 0 ? simple : "object")}", address);
        string extension = content == SavedContent.Text ? ".txt" : ".bin";
        string path = System.IO.Path.Combine(folder, stem + extension);
        for (int n = 2; File.Exists(path) || Directory.Exists(path); n++)
        {
            path = System.IO.Path.Combine(folder, $"{stem}-{n.ToString(System.Globalization.CultureInfo.InvariantCulture)}{extension}");
        }

        return path;
    }

    /// <summary>Writes the object to <see cref="ObjectSave.Path"/>; a file that could not be written whole is removed.</summary>
    /// <exception cref="ObjectSaveException">The file exists or cannot be written.</exception>
    /// <exception cref="InvalidDataException">The dump lacks part of the object.</exception>
    internal static SavedObject Save(IDataReader memory, ClrObject obj, ClrType type, ObjectSave save, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(save);
        ArgumentException.ThrowIfNullOrEmpty(save.Path);
        SavedContent content = ContentOf(type.Name ?? string.Empty, type.IsArray ? type.ComponentType?.Name : null, save.Raw);
        (ulong start, ulong length) = content switch
        {
            SavedContent.Text => Text(memory, obj),
            SavedContent.Elements => Elements(obj, type),
            _ => ((ulong)(obj.Address - (ulong)memory.PointerSize), obj.Size),
        };

        string path = System.IO.Path.GetFullPath(save.Path);
        FileStream file;
        try
        {
            file = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new ObjectSaveException(File.Exists(path) ? $"Refusing to replace {path}: a saved object never replaces a file." : $"Cannot write {path}: {ex.Message}", ex);
        }

        long written;
        using (file)
        {
            try
            {
                written = content == SavedContent.Text ? CopyText(memory, start, length, file, cancellationToken) : Copy(memory, start, length, file, cancellationToken);
            }
            catch (Exception ex)
            {
                file.Dispose();
                File.Delete(path);
                if (ex is IOException or UnauthorizedAccessException)
                {
                    throw new ObjectSaveException($"Cannot write {path}: {ex.Message}", ex);
                }

                throw;
            }
        }

        return new SavedObject(path, content, written);
    }

    // A string is its method table, its length as an int, then its characters.
    private static (ulong Start, ulong Length) Text(IDataReader memory, ClrObject obj) =>
        memory.Read(obj.Address + (ulong)memory.PointerSize, out int length) && length >= 0
            ? (obj.Address + (ulong)memory.PointerSize + sizeof(int), (ulong)length * sizeof(char))
            : throw new InvalidDataException("The dump lacks the string's length.");

    private static (ulong Start, ulong Length) Elements(ClrObject obj, ClrType type)
    {
        ClrArray array = obj.AsArray();
        ulong length = (ulong)type.ComponentSize * (ulong)array.Length;
        if (length == 0)
        {
            return (0, 0);
        }

        // As ObjectReader does: the first element's address, checked to lie inside the array.
        ulong start = type.GetArrayElementAddress(obj.Address, 0);
        return start > obj.Address && start - obj.Address + length <= obj.Size
            ? (start, length)
            : throw new InvalidDataException("The runtime does not say where the array's elements start.");
    }

    private static long Copy(IDataReader memory, ulong start, ulong length, Stream file, CancellationToken cancellationToken)
    {
        byte[] buffer = new byte[(int)Math.Min(length, ChunkBytes)];
        for (ulong done = 0; done < length;)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Span<byte> chunk = buffer.AsSpan(0, (int)Math.Min(length - done, (ulong)buffer.Length));
            Read(memory, start + done, chunk, length);
            file.Write(chunk);
            done += (ulong)chunk.Length;
        }

        return checked((long)length);
    }

    private static long CopyText(IDataReader memory, ulong start, ulong length, Stream file, CancellationToken cancellationToken)
    {
        // Chunks end on a character, and the decoder keeps half of a surrogate pair split between chunks for the next.
        Decoder decoder = Encoding.Unicode.GetDecoder();
        Encoder encoder = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false).GetEncoder();
        byte[] buffer = new byte[(int)Math.Min(length, ChunkBytes)];
        char[] characters = new char[buffer.Length / sizeof(char) + 1];
        byte[] utf8 = new byte[Encoding.UTF8.GetMaxByteCount(characters.Length)];
        long written = 0;
        for (ulong done = 0; done < length || length == 0;)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Span<byte> chunk = buffer.AsSpan(0, (int)Math.Min(length - done, (ulong)buffer.Length));
            Read(memory, start + done, chunk, length);
            done += (ulong)chunk.Length;
            bool last = done == length;
            int count = decoder.GetChars(chunk, characters, flush: last);
            int bytes = encoder.GetBytes(characters.AsSpan(0, count), utf8, flush: last);
            file.Write(utf8, 0, bytes);
            written += bytes;
            if (last)
            {
                break;
            }
        }

        return written;
    }

    private static void Read(IDataReader memory, ulong address, Span<byte> chunk, ulong total)
    {
        if (memory.Read(address, chunk) != chunk.Length)
        {
            throw new InvalidDataException($"The dump lacks part of the object's {total:N0} bytes, from {Hex.Address(address)} on.");
        }
    }
}

/// <summary>The file an object was to be saved to exists, or cannot be written.</summary>
public sealed class ObjectSaveException : Exception
{
    /// <inheritdoc/>
    public ObjectSaveException()
    {
    }

    /// <inheritdoc/>
    public ObjectSaveException(string message)
        : base(message)
    {
    }

    /// <inheritdoc/>
    public ObjectSaveException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}
