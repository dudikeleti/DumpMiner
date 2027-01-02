// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Runtime.InteropServices;
using System.Text;
using DumpMiner.Analysis;
using DumpMiner.Dumps;
using Microsoft.Diagnostics.Runtime;

namespace DumpMiner.Tests.Corpus;

/// <summary>Saves objects of corpus dumps to files and checks the files against what ClrMD reads.</summary>
public sealed class ObjectFileTests : IDisposable
{
    private readonly DirectoryInfo _folder = Directory.CreateTempSubdirectory("dumpminer-saved-");

    public static TheoryData<string> Cases => CorpusCase.Ids();

    public void Dispose() => _folder.Delete(recursive: true);

    [Theory]
    [MemberData(nameof(Cases))]
    public void A_saved_string_array_or_object_holds_what_the_heap_holds(string id)
    {
        var corpusCase = CorpusCase.Load(id);
        using var session = DumpSession.Open(corpusCase.DumpPath, corpusCase.OpenOptions, TestContext.Current.CancellationToken);
        ClrHeap heap = session.Runtime!.Heap;
        int pointerSize = session.Runtime.DataTarget.DataReader.PointerSize;
        ClrObject[] objects = [.. heap.EnumerateObjects().Where(o => o is { IsValid: true, IsFree: false, Type: not null })];

        // The longest string, the largest array of bytes or characters, and an object with fields. An array that the dump
        // lacks part of is not saved: macOS leaves memory out that the process never wrote, as in a web server's new buffer.
        ClrObject text = objects.Where(o => o.Type!.IsString).MaxBy(o => o.Size);
        ClrObject[] buffers = [.. objects.Where(o => o.Type!.DisplayName is "System.Byte[]" or "System.Char[]" && o.AsArray().Length > 0).OrderByDescending(o => o.Size)];
        ClrObject buffer = buffers.First(o => Elements(o) is not null);
        ClrObject plain = objects.First(o => !o.Type!.IsString && !o.Type.IsArray && o.Type.Fields.Length > 1);

        SavedObject savedText = Save(session, text, raw: false);
        string expectedText = text.AsString(int.MaxValue)!;
        Assert.Equal((SavedContent.Text, ".txt"), (savedText.Content, Path.GetExtension(savedText.Path)));
        Assert.Equal(Encoding.UTF8.GetBytes(expectedText), File.ReadAllBytes(savedText.Path));
        Assert.Equal(new FileInfo(savedText.Path).Length, savedText.Bytes);

        SavedObject savedBuffer = Save(session, buffer, raw: false);
        Assert.Equal(SavedContent.Elements, savedBuffer.Content);
        Assert.Equal(Elements(buffer), File.ReadAllBytes(savedBuffer.Path));
        if (buffers[0] != buffer)
        {
            string[] saved = Directory.GetFiles(_folder.FullName);
            Assert.Throws<InvalidDataException>(() => Save(session, buffers[0], raw: false));
            Assert.Equal(saved, Directory.GetFiles(_folder.FullName));
        }

        // The memory of an object, and of the string with raw: the header word, the method table, then the rest.
        foreach ((ClrObject obj, bool raw) in new[] { (plain, false), (text, true) })
        {
            SavedObject saved = Save(session, obj, raw);
            byte[] bytes = File.ReadAllBytes(saved.Path);
            Assert.Equal((SavedContent.Memory, (long)obj.Size), (saved.Content, bytes.LongLength));
            Assert.True(session.Runtime.DataTarget.DataReader.Read(obj.Address - 4, out uint header));
            Assert.Equal(header, BitConverter.ToUInt32(bytes, pointerSize - 4));
            Assert.Equal(obj.Type!.MethodTable, pointerSize == 8 ? BitConverter.ToUInt64(bytes, pointerSize) : BitConverter.ToUInt32(bytes, pointerSize));
        }

        // A file is never replaced, and a refused save writes nothing.
        byte[] before = File.ReadAllBytes(savedText.Path);
        Assert.Throws<ObjectSaveException>(() => ObjectReport.Read(session, plain.Address, new ObjectOptions { Save = new ObjectSave { Path = savedText.Path } }, TestContext.Current.CancellationToken));
        Assert.Equal(before, File.ReadAllBytes(savedText.Path));
    }

    // The bytes of an array's elements; null when the dump lacks part of them.
    private static byte[]? Elements(ClrObject obj)
    {
        ClrArray array = obj.AsArray();
        return obj.Type!.DisplayName == "System.Byte[]"
            ? array.ReadValues<byte>(0, array.Length)
            : array.ReadValues<char>(0, array.Length) is { } characters ? MemoryMarshal.AsBytes(characters.AsSpan()).ToArray() : null;
    }

    private SavedObject Save(DumpSession session, ClrObject obj, bool raw)
    {
        ClrType type = obj.Type!;
        string path = ObjectFile.NewPath(_folder.FullName, $"0x{obj.Address:x}", type.DisplayName!, ObjectFile.ContentOf(type.DisplayName!, type.ComponentType?.DisplayName, raw));
        ObjectReport report = ObjectReport.Read(session, obj.Address, new ObjectOptions { Save = new ObjectSave { Path = path, Raw = raw } }, TestContext.Current.CancellationToken);
        Assert.Equal(path, report.Saved!.Path);
        return report.Saved;
    }
}
