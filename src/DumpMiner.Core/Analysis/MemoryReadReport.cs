// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Buffers.Binary;
using System.Globalization;
using System.Text;
using System.Text.Json.Serialization;
using DumpMiner.Dumps;
using DumpMiner.Memory;
using DumpMiner.Modules;
using DumpMiner.Serialization;
using Microsoft.Diagnostics.Runtime;
using Microsoft.Diagnostics.Runtime.DataReaders.Implementation;

namespace DumpMiner.Analysis;

/// <summary>
/// A range of the dumped process's memory, as <c>dumpminer read --json</c> writes it and as WinDbg's <c>db</c>, <c>dw</c>,
/// <c>dd</c>, <c>dq</c> and <c>dps</c> print it: rows of values with the bytes as ASCII, each pointer named as
/// <c>whatis</c> names it, and the bytes the dump does not hold listed with why.
/// </summary>
public sealed record MemoryReadReport
{
    /// <summary>Version of the JSON format, shared by every JSON document DumpMiner writes.</summary>
    public required string SchemaVersion { get; init; }

    /// <summary>The tool that wrote the report.</summary>
    public required ToolInfo Tool { get; init; }

    /// <summary>The dump.</summary>
    public required DumpSummary Dump { get; init; }

    /// <summary>
    /// Complete when the range was read and every runtime in the dump was opened; partial when a runtime could not be
    /// opened. The bytes are read either way: only naming what the values and the range are needs a runtime.
    /// </summary>
    public required AnalysisStatus Status { get; init; }

    /// <summary><c>no-runtime</c> when no runtime could be opened, so nothing was named; null otherwise.</summary>
    public required OutcomeReason? ReasonCode { get; init; }

    /// <summary>The first address read, as <c>0x…</c>.</summary>
    public required string Address { get; init; }

    /// <summary>The number of bytes read: the length asked for, rounded up to whole values of <see cref="Unit"/>.</summary>
    public required int Length { get; init; }

    /// <summary>How the bytes are shown: one value of <see cref="UnitSize"/> bytes each.</summary>
    public required MemoryUnit Unit { get; init; }

    /// <summary>Bytes of each value: 1, 2, 4, 8, or the process's pointer size for pointers.</summary>
    public required int UnitSize { get; init; }

    /// <summary>How many of the <see cref="Length"/> bytes the dump holds; the others are in <see cref="Unreadable"/>.</summary>
    public required int HeldBytes { get; init; }

    /// <summary>What the first address is in the dump, the most specific first, as <c>whatis</c> says; empty when nothing is at it.</summary>
    public required IReadOnlyList<WhatIsMeaning> Meanings { get; init; }

    /// <summary>
    /// The values, from <see cref="Address"/> on: 16 bytes, 8 words, 4 double words or 2 quad words a row, or one pointer
    /// a row, as <c>dps</c> prints them. The last row can be shorter.
    /// </summary>
    public required IReadOnlyList<MemoryRow> Rows { get; init; }

    /// <summary>The parts of the range the dump does not hold, in order, with why; their values are null and their ASCII <c>?</c>.</summary>
    public required IReadOnlyList<MemoryGap> Unreadable { get; init; }

    /// <summary>
    /// For <see cref="MemoryUnit.Pointers"/>, every value of the rows that something of the dump is at, once, by value:
    /// what it points to. Null for the other units.
    /// </summary>
    public required IReadOnlyList<MemorySymbol>? Symbols { get; init; }

    /// <summary>The file the range was saved to; null when it was not saved.</summary>
    public required SavedMemory? Saved { get; init; }

    /// <summary>What the report lacks and why, and how the length was rounded.</summary>
    public required IReadOnlyList<string> Notes { get; init; }

    /// <summary>The bytes read when no length is given.</summary>
    public const int DefaultLength = 128;

    /// <summary>The most bytes one read takes: 64 KiB.</summary>
    public const int MaxLength = 65_536;

    /// <summary>Where to find an address to read, for messages.</summary>
    public const string AddressHint =
        "Give an address as 0x and up to 16 hexadecimal digits, such as an object's address, a frame's stack pointer or instruction pointer, or any value whatis names.";

    // What is shown for a byte the dump does not hold, in the ASCII column.
    private const char UnreadableCharacter = '?';

    /// <summary>Reads a range of an open dump's memory.</summary>
    /// <param name="session">The open dump; it stays open.</param>
    /// <param name="address">The first address to read.</param>
    /// <param name="options">How many bytes, how to show them, and where to save them.</param>
    /// <param name="cancellationToken">Stops the naming of the values.</param>
    /// <exception cref="ArgumentException">The length is out of range, or the range runs past the end of the address space.</exception>
    /// <exception cref="UnreadableMemoryException">The range is to be saved, but the dump does not hold all of it and filling was not asked for.</exception>
    /// <exception cref="ObjectSaveException">The file to save to exists or cannot be written.</exception>
    public static MemoryReadReport Read(DumpSession session, ulong address, MemoryReadOptions? options = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(session);
        options ??= new MemoryReadOptions();
        IDataReader memory = session.Target.DataReader;
        int unitSize = UnitSizeOf(options.Unit, memory.PointerSize);
        if (options.Length is < 1 or > MaxLength)
        {
            throw new ArgumentException(string.Create(CultureInfo.InvariantCulture, $"The length must be from 1 to {MaxLength:N0} bytes, not {options.Length:N0}."), nameof(options));
        }

        int length = (options.Length + unitSize - 1) / unitSize * unitSize;
        if (address > ulong.MaxValue - (ulong)length)
        {
            throw new ArgumentException($"{Hex.Address(address)} and {length:N0} bytes after it run past the end of the address space.", nameof(options));
        }

        byte[] data = new byte[length];
        List<AddressRange> gaps = ReadHeld(memory, address, data, session.MemoryMap);
        List<string> notes = [];
        if (length != options.Length)
        {
            notes.Add(string.Create(CultureInfo.InvariantCulture, $"The length was rounded up from {options.Length:N0} to {length:N0} bytes: a whole number of {unitSize}-byte values."));
        }

        SavedMemory? saved = options.Save is { } save ? Save(save, address, data, gaps) : null;
        DumpSummary dump = session.Summary with { SymbolNotes = session.SymbolNotes };
        AddressLookup? lookup = session.Runtime is { } runtime ? new AddressLookup(runtime, session.Dac, session.MemoryMap?.Held) : null;
        if (lookup is null)
        {
            notes.Add("No .NET runtime of the dump could be opened, so neither the range nor its values are named.");
        }

        MemoryRow[] rows = RowsOf(address, data, gaps, options.Unit, unitSize);
        return new MemoryReadReport
        {
            SchemaVersion = AnalysisReport.CurrentSchemaVersion,
            Tool = ToolInfo.Current,
            Dump = dump,
            Status = lookup is null ? AnalysisStatus.Partial : RetainedAnalysis.StatusOf(dump, measured: true),
            ReasonCode = lookup is null ? OutcomeReason.NoRuntime : null,
            Address = Hex.Address(address),
            Length = length,
            Unit = options.Unit,
            UnitSize = unitSize,
            HeldBytes = length - (int)gaps.Sum(static g => (long)g.Length),
            Meanings = lookup is null ? [] : [.. lookup.At(address)],
            Rows = rows,
            Unreadable = Describe(session, gaps),
            Symbols = options.Unit != MemoryUnit.Pointers ? null
                : lookup is null ? []
                : SymbolsOf(session.Runtime!, lookup, rows, cancellationToken),
            Saved = saved,
            Notes = notes,
        };
    }

    /// <summary>
    /// A new file's path in <paramref name="folder"/> for a range: <c>&lt;address&gt;-&lt;length&gt;-bytes.bin</c>, with
    /// <c>-2</c>, <c>-3</c> and so on when that name is taken.
    /// </summary>
    public static string NewPath(string folder, string address, int length)
    {
        ArgumentException.ThrowIfNullOrEmpty(folder);
        ArgumentException.ThrowIfNullOrEmpty(address);
        string stem = PortableFileName.MakeValid(string.Create(CultureInfo.InvariantCulture, $"{address}-{length}-bytes"), address);
        string path = Path.Combine(folder, stem + ".bin");
        for (int n = 2; File.Exists(path) || Directory.Exists(path); n++)
        {
            path = Path.Combine(folder, string.Create(CultureInfo.InvariantCulture, $"{stem}-{n}.bin"));
        }

        return path;
    }

    /// <summary>Bytes of each value of <paramref name="unit"/> in a process whose pointers are <paramref name="pointerSize"/> bytes.</summary>
    public static int UnitSizeOf(MemoryUnit unit, int pointerSize) => unit switch
    {
        MemoryUnit.Bytes => 1,
        MemoryUnit.Words => 2,
        MemoryUnit.Dwords => 4,
        MemoryUnit.Qwords => 8,
        MemoryUnit.Pointers => pointerSize,
        _ => throw new ArgumentException($"{unit} is not a unit to read memory in: give bytes, words, dwords, qwords or pointers.", nameof(unit)),
    };

    /// <summary>
    /// A value's name as a debugger's symbol column writes it, from what <c>whatis</c> says it is: <c>Module.dll!Type.Method(…)+0x2a</c>
    /// for native code, <c>Type+0x8 (field)</c> inside an object, <c>libcoreclr.so+0x1234</c> in a module's image.
    /// </summary>
    /// <param name="meaning">What the value is.</param>
    /// <param name="stackPointers">The stack pointer of each thread's innermost frame, by managed thread ID, which a value on a stack is counted from.</param>
    public static string Label(WhatIsMeaning meaning, IReadOnlyDictionary<int, ulong>? stackPointers = null)
    {
        ArgumentNullException.ThrowIfNull(meaning);
        string offset = meaning.Offset is { } value ? (value < 0 ? string.Create(CultureInfo.InvariantCulture, $"-0x{-value:x}") : string.Create(CultureInfo.InvariantCulture, $"+0x{value:x}")) : string.Empty;
        return meaning.Kind switch
        {
            WhatIsKind.ObjectStart => meaning.Type ?? "an object",
            WhatIsKind.InsideObject => $"{meaning.Type ?? "an object"}{offset}" + (meaning.Field is { } field ? $" ({field})"
                : meaning.Index is { } index ? string.Create(CultureInfo.InvariantCulture, $" [{index}]")
                : meaning.Offset < 0 ? " (header word)" : string.Empty),
            WhatIsKind.Free => $"free space{offset}",
            WhatIsKind.HeapSegment => $"heap segment {meaning.Start}{offset}",
            WhatIsKind.MethodTable => $"method table of {meaning.Type ?? "a type without a name"}",
            WhatIsKind.MethodDesc => $"method descriptor of {meaning.Method?.Signature ?? meaning.Method?.Name}",
            WhatIsKind.NativeCode => $"{meaning.Module}!{meaning.Method?.Signature ?? meaning.Method?.Name}" + (meaning.Offset is not null ? offset : meaning.Start is not null ? " (cold code)" : " (stub)"),
            WhatIsKind.ModuleImage => $"{meaning.Module}{offset}",
            WhatIsKind.RuntimeModule => $"the runtime's record of {meaning.Module}",
            WhatIsKind.Thread => string.Create(CultureInfo.InvariantCulture, $"the runtime's record of thread {meaning.Thread}"),
            WhatIsKind.Stack => StackLabel(meaning, stackPointers),
            WhatIsKind.Handle => $"{Reporting.Markdown.Words(meaning.Handle ?? GCHandleKind.Unknown)} GC handle" + (meaning.ObjectAddress is { } target ? $" to {target}" : string.Empty),
            WhatIsKind.LoaderHeap => $"{Reporting.Markdown.Words(meaning.LoaderHeap ?? LoaderHeapKind.Unknown)} loader heap{offset}",
            _ => meaning.Description,
        };
    }

    // Counted from the thread's stack pointer, the innermost frame's, where the address is at or above it.
    private static string StackLabel(WhatIsMeaning meaning, IReadOnlyDictionary<int, ulong>? stackPointers)
    {
        string thread = string.Create(CultureInfo.InvariantCulture, $"stack of thread {meaning.Thread}");
        if (meaning.Thread is { } id && stackPointers?.GetValueOrDefault(id) is > 0 and var sp
            && ObjectReport.TryParseAddress(meaning.Start, out ulong start) && meaning.Offset is { } offset && start + (ulong)offset >= sp)
        {
            return string.Create(CultureInfo.InvariantCulture, $"{thread}, sp+0x{start + (ulong)offset - sp:x}");
        }

        return thread;
    }

    // Reads the range into data, and returns the parts the dump does not hold, which are left as zeros in data. Only the
    // ranges the dump's own index lists are read, where DumpMiner reads the index: a reader can return bytes of the file
    // that are no memory, as ClrMD reads an ELF core's notes at address 0. A read that stops short is tried again where it
    // stopped, as a reader can stop at the end of one of the dump's ranges; where nothing can be read, the next byte held
    // is found at the next page.
    private static List<AddressRange> ReadHeld(IDataReader memory, ulong address, byte[] data, DumpMemoryMap? map)
    {
        ulong end = address + (ulong)data.Length;
        List<AddressRange> listed = [];
        if (map?.Held is { Ranges.Count: > 0 } held)
        {
            for (int i = held.Seek(address); i < held.Ranges.Count && held.Ranges[i].Start < end; i++)
            {
                listed.Add(new AddressRange(Math.Max(address, held.Ranges[i].Start), Math.Min(end, held.Ranges[i].End)));
            }
        }
        else
        {
            listed.Add(new AddressRange(address, end));
        }

        ulong page = map?.PageSize ?? 0x1000;
        Span<byte> probe = stackalloc byte[1];
        List<AddressRange> gaps = [];
        ulong covered = address;
        foreach (AddressRange part in listed)
        {
            Missing(covered, part.Start);
            for (ulong at = part.Start; at < part.End;)
            {
                int read = memory.Read(at, data.AsSpan((int)(at - address), (int)(part.End - at)));
                if (read > 0)
                {
                    at += (ulong)read;
                    continue;
                }

                ulong next = part.End;
                for (ulong candidate = (at | (page - 1)) + 1; candidate < part.End; candidate += page)
                {
                    if (memory.Read(candidate, probe) > 0)
                    {
                        next = candidate;
                        break;
                    }
                }

                Missing(at, next);
                at = next;
            }

            covered = part.End;
        }

        Missing(covered, end);
        return gaps;

        void Missing(ulong from, ulong to)
        {
            if (from >= to)
            {
                return;
            }

            data.AsSpan((int)(from - address), (int)(to - from)).Clear();
            if (gaps.Count > 0 && gaps[^1].End == from)
            {
                gaps[^1] = gaps[^1] with { End = to };
            }
            else
            {
                gaps.Add(new AddressRange(from, to));
            }
        }
    }

    private static MemoryRow[] RowsOf(ulong address, byte[] data, List<AddressRange> gaps, MemoryUnit unit, int unitSize)
    {
        bool[] missing = new bool[data.Length];
        foreach (AddressRange gap in gaps)
        {
            missing.AsSpan((int)(gap.Start - address), (int)gap.Length).Fill(true);
        }

        int rowBytes = unit == MemoryUnit.Pointers ? unitSize : 16;
        var rows = new MemoryRow[(data.Length + rowBytes - 1) / rowBytes];
        var text = new StringBuilder(rowBytes);
        for (int r = 0; r < rows.Length; r++)
        {
            int start = r * rowBytes;
            int end = Math.Min(start + rowBytes, data.Length);
            var values = new string?[(end - start) / unitSize];
            for (int v = 0; v < values.Length; v++)
            {
                int at = start + (v * unitSize);
                values[v] = missing.AsSpan(at, unitSize).Contains(true) ? null : Value(data.AsSpan(at, unitSize));
            }

            text.Clear();
            for (int i = start; i < end; i++)
            {
                text.Append(missing[i] ? UnreadableCharacter : data[i] is >= 0x20 and < 0x7f ? (char)data[i] : '.');
            }

            rows[r] = new MemoryRow(Hex.Address(address + (ulong)start), values, text.ToString());
        }

        return rows;
    }

    // A little-endian value as hexadecimal digits, as many as its bytes hold.
    private static string Value(ReadOnlySpan<byte> bytes) => bytes.Length switch
    {
        1 => bytes[0].ToString("x2", CultureInfo.InvariantCulture),
        2 => BinaryPrimitives.ReadUInt16LittleEndian(bytes).ToString("x4", CultureInfo.InvariantCulture),
        4 => BinaryPrimitives.ReadUInt32LittleEndian(bytes).ToString("x8", CultureInfo.InvariantCulture),
        _ => BinaryPrimitives.ReadUInt64LittleEndian(bytes).ToString("x16", CultureInfo.InvariantCulture),
    };

    private static List<MemorySymbol> SymbolsOf(ClrRuntime runtime, AddressLookup lookup, MemoryRow[] rows, CancellationToken cancellationToken)
    {
        Dictionary<int, ulong>? stackPointers = null;
        List<MemorySymbol> symbols = [];
        foreach (ulong value in rows.SelectMany(static r => r.Values).OfType<string>()
                     .Select(static v => ulong.Parse(v, NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture)).Distinct().Order())
        {
            cancellationToken.ThrowIfCancellationRequested();
            WhatIsMeaning[] meanings = [.. lookup.At(value)];
            if (meanings.Length > 0)
            {
                stackPointers ??= meanings[0].Kind == WhatIsKind.Stack ? StackPointers(runtime) : null;
                symbols.Add(new MemorySymbol(Hex.Address(value), Label(meanings[0], stackPointers), meanings));
            }
        }

        return symbols;
    }

    /// <summary>The stack pointer of each thread's innermost frame, by managed thread ID.</summary>
    internal static Dictionary<int, ulong> StackPointers(ClrRuntime runtime)
    {
        var pointers = new Dictionary<int, ulong>();
        foreach (ClrThread thread in runtime.Threads)
        {
            if (thread.EnumerateStackTrace().FirstOrDefault(static f => f.StackPointer != 0) is { } innermost)
            {
                pointers.TryAdd(thread.ManagedThreadId, innermost.StackPointer);
            }
        }

        return pointers;
    }

    // Why each part of the range the dump does not hold is missing, split where what the process had there changes.
    private static MemoryGap[] Describe(DumpSession session, List<AddressRange> gaps)
    {
        if (gaps.Count == 0)
        {
            return [];
        }

        DumpMemoryMap? map = session.MemoryMap;
        (ulong Base, ulong End, string File)[] images =
        [
            .. session.Target.EnumerateModules().Select(m => (Module: m, Size: ModuleImage.Size(m, session.Target.DataReader))).Where(static m => m.Size > 0)
                .Select(static m => (m.Module.ImageBase, m.Module.ImageBase + m.Size, ModuleExtractor.FileNameOf(m.Module.FileName ?? Hex.Address(m.Module.ImageBase)))),
        ];
        List<MemoryGap> described = [];
        foreach (AddressRange gap in gaps)
        {
            for (ulong at = gap.Start; at < gap.End;)
            {
                (MapRegion? region, ulong regionEnd) = RegionAt(map, at);
                var image = images.FirstOrDefault(i => i.Base <= at && at < i.End);
                ulong end = Math.Min(gap.End, Math.Min(regionEnd, image.File is null ? ulong.MaxValue : image.End));
                (MemoryGapReason reason, string why) = image.File is not null
                    ? (MemoryGapReason.NotSaved, $"The dump did not save these bytes of the image of {image.File} (+0x{at - image.Base:x}): heap dumps keep only the parts of module images that the runtime's data access library reads. The module's file holds them.")
                    : region is { Committed: true } held
                        ? (MemoryGapReason.NotSaved, held.Backing switch
                        {
                            RegionBacking.Mapped or RegionBacking.Image when held.File is { } file => $"The process had the file {Path.GetFileName(file)} mapped here, but the dump did not save these bytes.",
                            RegionBacking.Image => "The process had a module's image here, but the dump did not save these bytes.",
                            RegionBacking.Mapped => "The process had a file or shared memory mapped here, but the dump did not save these bytes.",
                            _ => "The process had memory of its own here, but the dump did not save it.",
                        })
                    : region is not null ? (MemoryGapReason.NotMapped, "The process had only reserved these addresses: no memory was committed here.")
                    : map?.KnowsReserved == true ? (MemoryGapReason.NotMapped, "The process had no memory at these addresses.")
                    : (MemoryGapReason.NotDescribed, "The dump holds no bytes here and describes no memory of the process here: the process may have had none, or the dump left it out.");
                described.Add(new MemoryGap(Hex.Address(at), (int)(end - at), reason, why));
                at = end;
            }
        }

        // One entry for neighbouring parts missing for the same reason.
        List<MemoryGap> merged = [];
        foreach (MemoryGap gap in described)
        {
            if (merged.Count > 0 && merged[^1] is var last && last.Reason == gap.Reason && last.Description == gap.Description
                && ObjectReport.TryParseAddress(last.Start, out ulong lastStart) && ObjectReport.TryParseAddress(gap.Start, out ulong start) && lastStart + (ulong)last.Length == start)
            {
                merged[^1] = last with { Length = last.Length + gap.Length };
            }
            else
            {
                merged.Add(gap);
            }
        }

        return [.. merged];
    }

    // The region of the process's memory at an address and where it ends, or none and where the next one starts.
    private static (MapRegion? Region, ulong End) RegionAt(DumpMemoryMap? map, ulong address)
    {
        ulong next = ulong.MaxValue;
        foreach (MapRegion region in map?.Regions ?? [])
        {
            if (region.Range.Start <= address && address < region.Range.End)
            {
                return (region, region.Range.End);
            }

            if (region.Range.Start > address)
            {
                next = Math.Min(next, region.Range.Start);
            }
        }

        return (null, next);
    }

    private static SavedMemory Save(MemorySave save, ulong address, byte[] data, List<AddressRange> gaps)
    {
        ArgumentException.ThrowIfNullOrEmpty(save.Path);
        long filled = gaps.Sum(static g => (long)g.Length);
        if (filled > 0 && !save.FillUnreadable)
        {
            throw new UnreadableMemoryException(string.Create(
                CultureInfo.InvariantCulture,
                $"The dump does not hold {filled:N0} of the {data.Length:N0} bytes from {Hex.Address(address)}, the first at {Hex.Address(gaps[0].Start)}, so nothing was saved: a saved range holds exactly the process's bytes."));
        }

        string path = Path.GetFullPath(save.Path);
        FileStream file;
        try
        {
            file = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new ObjectSaveException(File.Exists(path) ? $"Refusing to replace {path}: a saved range never replaces a file." : $"Cannot write {path}: {ex.Message}", ex);
        }

        using (file)
        {
            try
            {
                file.Write(data);
            }
            catch (IOException ex)
            {
                // A file that could not be written whole is removed.
                file.Dispose();
                File.Delete(path);
                throw new ObjectSaveException($"Cannot write {path}: {ex.Message}", ex);
            }
        }

        return new SavedMemory(path, data.Length, filled);
    }
}

/// <summary>How many bytes to read, how to show them, and where to save them.</summary>
public sealed record MemoryReadOptions
{
    /// <summary>Bytes to read, from 1 to <see cref="MemoryReadReport.MaxLength"/>; rounded up to whole values of <see cref="Unit"/>.</summary>
    public int Length { get; init; } = MemoryReadReport.DefaultLength;

    /// <summary>How to show the bytes.</summary>
    public MemoryUnit Unit { get; init; } = MemoryUnit.Bytes;

    /// <summary>Where to save the bytes read; null to save nothing.</summary>
    public MemorySave? Save { get; init; }
}

/// <summary>Where to save a range of memory, and what to write for the bytes the dump does not hold.</summary>
public sealed record MemorySave
{
    /// <summary>The file to write. It must not exist: a file is never replaced.</summary>
    public required string Path { get; init; }

    /// <summary>
    /// Whether to write zeros for the bytes the dump does not hold. Without it, a range the dump does not hold whole is
    /// not saved, so that a saved file holds exactly the process's bytes.
    /// </summary>
    public bool FillUnreadable { get; init; }
}

/// <summary>A file a range of memory was saved to.</summary>
/// <param name="Path">The file written.</param>
/// <param name="Bytes">The file's size in bytes: the length read.</param>
/// <param name="FilledBytes">How many of them are zeros written for bytes the dump does not hold.</param>
public sealed record SavedMemory(string Path, long Bytes, long FilledBytes);

/// <summary>A row of values.</summary>
/// <param name="Address">The address of its first byte.</param>
/// <param name="Values">
/// Its values in order, each as hexadecimal digits, two for each byte, without <c>0x</c>, as a debugger prints them
/// (little-endian values read as numbers); null for a value the dump does not hold all of.
/// </param>
/// <param name="Text">Its bytes as ASCII, as a debugger's ASCII column: a printable character as itself, any other byte <c>.</c>, a byte the dump does not hold <c>?</c>.</param>
public sealed record MemoryRow(string Address, IReadOnlyList<string?> Values, string? Text);

/// <summary>A part of a range that the dump does not hold.</summary>
/// <param name="Start">Its first address.</param>
/// <param name="Length">Its bytes.</param>
/// <param name="Reason">Why the dump does not hold it.</param>
/// <param name="Description">A sentence that says why, and what the process had there when the dump says.</param>
public sealed record MemoryGap(string Start, int Length, MemoryGapReason Reason, string Description);

/// <summary>A value of a range that something of the dump is at.</summary>
/// <param name="Value">The value, as <c>0x…</c>.</param>
/// <param name="Label">Its first meaning as a debugger's symbol column writes it, such as <c>App.dll!App.Program.Main()+0x2a</c>.</param>
/// <param name="Meanings">What it is, the most specific first, as <c>whatis</c> says.</param>
public sealed record MemorySymbol(string Value, string Label, IReadOnlyList<WhatIsMeaning> Meanings);

/// <summary>How the bytes of a range are shown. New units may be added.</summary>
[JsonConverter(typeof(KebabCaseEnumConverter<MemoryUnit>))]
public enum MemoryUnit
{
    /// <summary>A value this version does not know, read from a document of a later version. Never written.</summary>
    Unknown = -1,

    /// <summary>Bytes, as <c>db</c> prints them.</summary>
    Bytes,

    /// <summary>2-byte values, as <c>dw</c> prints them.</summary>
    Words,

    /// <summary>4-byte values, as <c>dd</c> prints them.</summary>
    Dwords,

    /// <summary>8-byte values, as <c>dq</c> prints them.</summary>
    Qwords,

    /// <summary>Pointers, one a row with what each points to, as <c>dps</c> prints them.</summary>
    Pointers,
}

/// <summary>Why a dump does not hold part of a range. New reasons may be added.</summary>
[JsonConverter(typeof(KebabCaseEnumConverter<MemoryGapReason>))]
public enum MemoryGapReason
{
    /// <summary>A value this version does not know, read from a document of a later version. Never written.</summary>
    Unknown = -1,

    /// <summary>The process had memory here, as the dump's map of its memory says, but the dump did not save it, as heap dumps leave out most of the images of modules.</summary>
    NotSaved,

    /// <summary>The process had no committed memory here, as the dump's map of its whole address space says.</summary>
    NotMapped,

    /// <summary>The dump neither holds nor describes memory here, so whether the process had any is not known.</summary>
    NotDescribed,
}

/// <summary>A range was to be saved, but the dump does not hold all of it and filling the rest was not asked for.</summary>
public sealed class UnreadableMemoryException : Exception
{
    /// <inheritdoc/>
    public UnreadableMemoryException()
    {
    }

    /// <inheritdoc/>
    public UnreadableMemoryException(string message)
        : base(message)
    {
    }

    /// <inheritdoc/>
    public UnreadableMemoryException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}
