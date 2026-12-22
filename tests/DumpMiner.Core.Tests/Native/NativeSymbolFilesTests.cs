// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Buffers.Binary;
using System.Text;
using DumpMiner.Analysis;
using DumpMiner.Native;
using DumpMiner.Symbols;
using DumpMiner.Tests.TestSupport;
using Microsoft.Diagnostics.Runtime;

namespace DumpMiner.Tests.Native;

/// <summary>
/// Names of a module's own functions, beyond its exports, from where native debuggers find them: an ELF module's
/// symbol table, its separate debug file, and a Windows module's PDB. Each file must be of the module's build.
/// </summary>
public sealed class NativeSymbolFilesTests : IDisposable
{
    private const ulong Base = 0x7F00_0000_0000;
    private const int LoadSize = 0x2000;
    private const ulong Worker = 0x1100;
    private const string Installation = "/usr/share/dotnet/shared";
    private static readonly Uri Server = new("https://symbols.example/");
    private static readonly byte[] BuildId = Convert.FromHexString("4a102b862e42fba36b4f67588ae8c77610b1eb24");
    private static readonly (ulong, ulong, string, bool)[] Functions = [(0x1000, 0x40, "write_record", false), (Worker, 0x30, "worker", true)];

    private readonly string _folder = Directory.CreateTempSubdirectory("dumpminer-symbols-").FullName;

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    [Fact]
    public void The_module_files_symbol_table_names_a_function_it_does_not_export()
    {
        string module = Write("libcrash.so", Elf(BuildId, Functions));

        NativeSymbol symbol = Assert.IsType<NativeSymbol>(Find(module, Base + Worker + 0x29));

        Assert.Equal(new NativeSymbol("worker", 0x29, Exact: true, NativeSymbolSource.SymbolTable), symbol);
    }

    [Fact]
    public void A_stripped_modules_debug_file_is_found_by_its_build_id_in_a_debug_folder()
    {
        string module = Write("libcrash.so", Elf(BuildId, []));
        Write(Path.Combine("debug", ".build-id", "4a", "102b862e42fba36b4f67588ae8c77610b1eb24.debug"), Elf(BuildId, Functions));

        Assert.Equal(NativeSymbolSource.DebugFile, Find(module, Base + Worker)?.From);
        Assert.Equal("worker", Find(module, Base + Worker)?.Name);
    }

    [Fact]
    public void A_debug_file_named_by_the_modules_debug_link_is_used_when_its_crc_matches()
    {
        byte[] debug = Elf(buildId: null, Functions);
        string module = Write("libcrash.so", Elf(BuildId, [], ("libcrash.so.debug", Crc32.Of(debug))));
        Write(Path.Combine(".debug", "libcrash.so.debug"), debug);

        Assert.Equal(new NativeSymbol("worker", 0, Exact: true, NativeSymbolSource.DebugFile), Find(module, Base + Worker));
    }

    [Fact]
    public void A_debug_file_whose_crc_differs_from_the_debug_links_is_not_used()
    {
        byte[] debug = Elf(buildId: null, Functions);
        string module = Write("libcrash.so", Elf(BuildId, [], ("libcrash.so.debug", Crc32.Of(debug) ^ 1)));
        Write("libcrash.so.debug", debug);

        Assert.Null(Find(module, Base + Worker));
    }

    [Fact]
    public void A_debug_file_of_another_build_is_not_used()
    {
        string module = Write("libcrash.so", Elf(BuildId, []));
        byte[] other = [.. BuildId];
        other[0] ^= 0xFF;
        Write("libcrash.so.dbg", Elf(other, Functions));

        Assert.Null(Find(module, Base + Worker));
    }

    [Fact]
    public void A_debug_file_in_the_symbol_cache_is_used_without_asking_a_server_for_an_application_module()
    {
        string module = Write("libcrash.so", Elf(BuildId, []));
        using var server = new FakeSymbolServer();
        using var store = new SymbolStore(new SymbolStoreOptions { CacheDirectory = Path.Combine(_folder, "cache"), Servers = [Server] }, server);
        var key = SymbolKey.ForElfDebugFile(BuildId);
        Assert.Null(Find(module, Base + Worker, new SymbolStoreFileLocator(store, TestContext.Current.CancellationToken)));
        Write(Path.Combine("cache", key.FileName, key.Index, key.FileName), Elf(BuildId, Functions));

        Assert.Equal(NativeSymbolSource.DebugFile, Find(module, Base + Worker, new SymbolStoreFileLocator(store, TestContext.Current.CancellationToken))?.From);
        Assert.Empty(server.Requests);
    }

    [Fact]
    public void Only_the_parts_of_a_runtime_modules_debug_file_that_name_functions_are_fetched_from_a_symbol_server()
    {
        string file = Write("libcoreclr.so", Elf(BuildId, []));
        using var server = new FakeSymbolServer();
        using var store = new SymbolStore(new SymbolStoreOptions { CacheDirectory = Path.Combine(_folder, "cache"), Servers = [Server] }, server);
        var key = SymbolKey.ForElfDebugFile(BuildId);
        byte[] debugFile = [.. Elf(BuildId, Functions), .. new byte[0x10000]]; // With DWARF that is not read.
        server.ServeRanges(new Uri(Server, key.RelativePath), debugFile);
        var locator = new SymbolStoreFileLocator(store, TestContext.Current.CancellationToken);
        locator.SetDump([Installation], [], static (_, _) => 0);

        NativeSymbol? symbol = Find($"{Installation}/Microsoft.NETCore.App/10.0.1/libcoreclr.so", Base + Worker, locator, file);

        Assert.Equal("_.debug/elf-buildid-sym-4a102b862e42fba36b4f67588ae8c77610b1eb24/_.debug", key.RelativePath);
        Assert.Equal(new NativeSymbol("worker", 0, Exact: true, NativeSymbolSource.DebugFile), symbol);
        Assert.All(server.Ranges, range => Assert.NotNull(range));
        long fetched = server.Ranges.Sum(range => range!.Ranges.Single().To!.Value - range.Ranges.Single().From!.Value + 1);
        Assert.InRange(fetched, 1, LoadSize);
        string cached = store.CachePath(key);
        Assert.True(new FileInfo(cached).Length < LoadSize);
        Assert.Equal(Convert.ToHexString(BuildId), ElfSymbolFile.TryRead(cached)?.BuildId);
        Assert.Contains(locator.Notes, note => note.StartsWith($"Downloaded the {fetched} bytes of {key} that DumpMiner reads, of its {debugFile.Length}, from symbols.example.", StringComparison.Ordinal));
    }

    [Fact]
    public void A_runtime_modules_debug_file_is_not_downloaded_from_a_server_that_sends_only_whole_files()
    {
        string file = Write("libcoreclr.so", Elf(BuildId, []));
        using var server = new FakeSymbolServer();
        using var store = new SymbolStore(new SymbolStoreOptions { CacheDirectory = Path.Combine(_folder, "cache"), Servers = [Server] }, server);
        var key = SymbolKey.ForElfDebugFile(BuildId);
        server.Serve(new Uri(Server, key.RelativePath), Elf(BuildId, Functions));
        var locator = new SymbolStoreFileLocator(store, TestContext.Current.CancellationToken);
        locator.SetDump([Installation], [], static (_, _) => 0);

        NativeSymbol? symbol = Find($"{Installation}/Microsoft.NETCore.App/10.0.1/libcoreclr.so", Base + Worker, locator, file);

        Assert.Null(symbol);
        Assert.Single(server.Requests);
        Assert.False(File.Exists(store.CachePath(key)));
        Assert.Contains($"symbols.example sends {key} only whole, and it is not downloaded for the few parts that DumpMiner reads of it.", locator.Notes);
    }

    [Fact]
    public void An_application_modules_debug_file_is_not_requested_from_a_symbol_server_and_its_absence_adds_no_note()
    {
        string module = Write("libcrash.so", Elf(BuildId, []));
        using var server = new FakeSymbolServer();
        using var store = new SymbolStore(new SymbolStoreOptions { CacheDirectory = Path.Combine(_folder, "cache"), Servers = [Server] }, server);
        var locator = new SymbolStoreFileLocator(store, TestContext.Current.CancellationToken);
        locator.SetDump([Installation], [], static (_, _) => 0);

        Assert.Null(Find(module, Base + Worker, locator));
        Assert.Empty(server.Requests);
        Assert.Empty(locator.Notes);
    }

    [Fact]
    public void Without_symbols_beyond_the_exports_a_function_that_is_not_exported_has_no_name()
    {
        string module = Write("libcrash.so", Elf(BuildId, []));

        Assert.Null(Find(module, Base + Worker));
    }

    [Fact]
    public void A_pdbs_procedures_name_every_function_with_its_size()
    {
        string module = Write("app.dll", Pe(PdbId, age: 1));
        Write("app.pdb", Pdb(PdbId, age: 1, publics: [(0x0, "?Run@Worker@App@@QEAAHH@Z")], procedures: [(0x0, 0x60, "App::Worker::Run"), (0x140, 0xE, "local_static")]));

        Assert.Equal(new NativeSymbol("local_static", 4, Exact: true, NativeSymbolSource.Pdb), FindPe(module, Base + 0x1144));
        Assert.Equal(new NativeSymbol("App::Worker::Run", 0x10, Exact: true, NativeSymbolSource.Pdb), FindPe(module, Base + 0x1010));
        Assert.Null(FindPe(module, Base + 0x1100));
    }

    [Fact]
    public void A_pdb_stripped_to_its_public_symbols_names_the_nearest_one_before_the_instruction()
    {
        string module = Write("app.dll", Pe(PdbId, age: 1));
        Write("app.pdb", Pdb(PdbId, age: 1, publics: [(0x0, "?Run@Worker@App@@QEAAHH@Z"), (0x60, "??0Worker@App@@QEAA@XZ")], procedures: []));

        Assert.Equal(new NativeSymbol("App::Worker::Worker", 0x8, Exact: false, NativeSymbolSource.Pdb), FindPe(module, Base + 0x1068));
    }

    [Theory]
    [InlineData(1, 2)] // Another age of the same GUID: another link of the module.
    [InlineData(2, 1)]
    public void A_pdb_of_another_build_is_not_used(int moduleAge, int pdbAge)
    {
        string module = Write("app.dll", Pe(PdbId, (uint)moduleAge));
        Write("app.pdb", Pdb(PdbId, (uint)pdbAge, publics: [(0x0, "Run")], procedures: [(0x0, 0x60, "Run")]));

        Assert.Null(FindPe(module, Base + 0x1010));
    }

    [Fact]
    public void A_pdb_in_the_symbol_cache_is_found_by_its_guid_and_age()
    {
        string module = Write(Path.Combine("bin", "app.dll"), Pe(PdbId, age: 3));
        using var store = new SymbolStore(new SymbolStoreOptions { CacheDirectory = Path.Combine(_folder, "cache"), Offline = true });
        var key = SymbolKey.ForPdb("app.pdb", PdbId, 3);
        Write(Path.Combine("cache", key.FileName, key.Index, key.FileName), Pdb(PdbId, age: 3, publics: [], procedures: [(0x0, 0x60, "Run")]));

        NativeSymbol? symbol = FindPe(module, Base + 0x1004, new SymbolStoreFileLocator(store, TestContext.Current.CancellationToken));

        Assert.Equal($"app.pdb/{PdbId:N}3/app.pdb", key.RelativePath);
        Assert.Equal(new NativeSymbol("Run", 4, Exact: true, NativeSymbolSource.Pdb), symbol);
    }

    private static Guid PdbId { get; } = new("3a2ef3fb-653b-9b46-4c4c-44205044422e");

    private string Write(string relative, byte[] bytes)
    {
        string path = Path.Combine(_folder, relative);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllBytes(path, bytes);
        return path;
    }

    // The function that holds the address in an ELF module loaded at Base from the file at the recorded path, as the
    // dump records it, or from another file of its build.
    private NativeSymbol? Find(string recordedPath, ulong address, SymbolStoreFileLocator? files = null, string? file = null)
    {
        byte[] image = File.ReadAllBytes(file ?? recordedPath)[..LoadSize];
        var memory = new RangeMemory(new Dictionary<ulong, byte[]> { [Base] = image });
        ModuleInfo info = Assert.IsType<ModuleInfo>(ModuleInfo.TryCreate(memory, Base, recordedPath, new DataTargetLimits()), exactMatch: false);
        Assert.Equal(BuildId, info.BuildId.ToArray());
        var symbols = new NativeSymbolFiles(files, [Path.Combine(_folder, "debug")]);
        using var modules = new NativeModuleSet([info], memory, _ => LoadedImageFile.Open(file ?? recordedPath), symbols.Find);
        return modules.Find(address)!.FindSymbol(address);
    }

    private static NativeSymbol? FindPe(string recordedPath, ulong address, SymbolStoreFileLocator? files = null)
    {
        byte[] image = File.ReadAllBytes(recordedPath);
        var memory = new RangeMemory(new Dictionary<ulong, byte[]> { [Base] = image });
        ModuleInfo info = Assert.IsType<ModuleInfo>(ModuleInfo.TryCreate(memory, Base, recordedPath, new DataTargetLimits()), exactMatch: false);
        using var modules = new NativeModuleSet([info], memory, _ => null, new NativeSymbolFiles(files, []).Find);
        return modules.Find(address)!.FindSymbol(address);
    }

    // A 64-bit ELF module: one loaded segment of LoadSize bytes, the build ID note in it, and past it the sections that
    // name its functions: a symbol table, a .gnu_debuglink, both or neither.
    private static byte[] Elf(byte[]? buildId, (ulong Address, ulong Size, string Name, bool Local)[] functions, (string Name, uint Crc)? debugLink = null)
    {
        byte[] note = buildId is null ? [] : TestModules.BuildIdNote(buildId);
        var sections = new List<(string Name, uint Type, byte[] Data, uint Link, ulong EntrySize)> { (string.Empty, 0, [], 0, 0) };
        if (functions.Length > 0)
        {
            var strings = new MemoryStream();
            strings.WriteByte(0);
            byte[] symbols = new byte[24 * (functions.Length + 1)];
            for (int i = 0; i < functions.Length; i++)
            {
                Span<byte> symbol = symbols.AsSpan(24 * (i + 1), 24);
                BinaryPrimitives.WriteUInt32LittleEndian(symbol, (uint)strings.Length);
                strings.Write(Encoding.UTF8.GetBytes(functions[i].Name + "\0"));
                symbol[4] = (byte)(((functions[i].Local ? 0 : 1) << 4) | 2);
                BinaryPrimitives.WriteUInt16LittleEndian(symbol[6..], 1);
                BinaryPrimitives.WriteUInt64LittleEndian(symbol[8..], functions[i].Address);
                BinaryPrimitives.WriteUInt64LittleEndian(symbol[16..], functions[i].Size);
            }

            sections.Add((".symtab", 2, symbols, (uint)sections.Count + 1, 24));
            sections.Add((".strtab", 3, strings.ToArray(), 0, 0));
        }

        if (debugLink is var (linkName, crc))
        {
            byte[] name = Encoding.UTF8.GetBytes(linkName + "\0");
            byte[] link = new byte[((name.Length + 3) & ~3) + 4];
            name.CopyTo(link, 0);
            BinaryPrimitives.WriteUInt32LittleEndian(link.AsSpan(link.Length - 4), crc);
            sections.Add((".gnu_debuglink", 1, link, 0, 0));
        }

        if (note.Length > 0)
        {
            sections.Add((".note.gnu.build-id", 7, note, 0, 0));
        }

        var sectionNames = new MemoryStream();
        sectionNames.WriteByte(0);
        uint[] nameOffsets = new uint[sections.Count + 1];
        for (int i = 1; i < sections.Count; i++)
        {
            nameOffsets[i] = (uint)sectionNames.Length;
            sectionNames.Write(Encoding.UTF8.GetBytes(sections[i].Name + "\0"));
        }

        nameOffsets[^1] = (uint)sectionNames.Length;
        sectionNames.Write(".shstrtab\0"u8);
        sections.Add((".shstrtab", 3, sectionNames.ToArray(), 0, 0));

        var file = new MemoryStream();
        file.Write(new byte[LoadSize]);
        ulong[] offsets = new ulong[sections.Count];
        for (int i = 1; i < sections.Count; i++)
        {
            offsets[i] = (ulong)file.Length;
            file.Write(sections[i].Data);
        }

        // The note's copy in the loaded segment, where the dump's memory holds it, and the section that describes it.
        int noteAt = 0x100;
        int noteSection = sections.FindIndex(s => s.Type == 7);
        if (noteSection > 0)
        {
            offsets[noteSection] = (ulong)noteAt;
        }

        long sectionHeaders = file.Length;
        for (int i = 0; i < sections.Count; i++)
        {
            byte[] header = new byte[64];
            BinaryPrimitives.WriteUInt32LittleEndian(header, i == 0 ? 0 : nameOffsets[i]);
            BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(4), sections[i].Type);
            BinaryPrimitives.WriteUInt64LittleEndian(header.AsSpan(24), offsets[i]);
            BinaryPrimitives.WriteUInt64LittleEndian(header.AsSpan(32), (ulong)sections[i].Data.Length);
            BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(40), sections[i].Link);
            BinaryPrimitives.WriteUInt64LittleEndian(header.AsSpan(56), sections[i].EntrySize);
            file.Write(header);
        }

        byte[] bytes = file.ToArray();
        Span<byte> elf = bytes;
        "\u007fELF"u8.CopyTo(elf);
        elf[4] = 2;
        elf[5] = 1;
        elf[6] = 1;
        BinaryPrimitives.WriteUInt16LittleEndian(elf[16..], 3); // ET_DYN
        BinaryPrimitives.WriteUInt16LittleEndian(elf[18..], TestModules.ElfX64);
        BinaryPrimitives.WriteUInt32LittleEndian(elf[20..], 1);
        BinaryPrimitives.WriteUInt64LittleEndian(elf[32..], 64);
        BinaryPrimitives.WriteUInt64LittleEndian(elf[40..], (ulong)sectionHeaders);
        BinaryPrimitives.WriteUInt16LittleEndian(elf[52..], 64);
        BinaryPrimitives.WriteUInt16LittleEndian(elf[54..], 56);
        BinaryPrimitives.WriteUInt16LittleEndian(elf[56..], (ushort)(note.Length > 0 ? 2 : 1));
        BinaryPrimitives.WriteUInt16LittleEndian(elf[58..], 64);
        BinaryPrimitives.WriteUInt16LittleEndian(elf[60..], (ushort)sections.Count);
        BinaryPrimitives.WriteUInt16LittleEndian(elf[62..], (ushort)(sections.Count - 1));

        Span<byte> load = elf.Slice(64, 56);
        BinaryPrimitives.WriteUInt32LittleEndian(load, 1);
        BinaryPrimitives.WriteUInt32LittleEndian(load[4..], 5);
        BinaryPrimitives.WriteUInt64LittleEndian(load[32..], LoadSize);
        BinaryPrimitives.WriteUInt64LittleEndian(load[40..], LoadSize);
        BinaryPrimitives.WriteUInt64LittleEndian(load[48..], 0x1000);
        if (note.Length > 0)
        {
            note.CopyTo(elf[noteAt..]);
            Span<byte> notes = elf.Slice(64 + 56, 56);
            BinaryPrimitives.WriteUInt32LittleEndian(notes, 4);
            BinaryPrimitives.WriteUInt64LittleEndian(notes[8..], (ulong)noteAt);
            BinaryPrimitives.WriteUInt64LittleEndian(notes[16..], (ulong)noteAt);
            BinaryPrimitives.WriteUInt64LittleEndian(notes[32..], (ulong)note.Length);
            BinaryPrimitives.WriteUInt64LittleEndian(notes[40..], (ulong)note.Length);
        }

        return bytes;
    }

    // A PE32+ module of 0x2000 bytes whose debug directory names app.pdb with the given GUID and age, and whose one
    // section, of code, starts at 0x1000.
    private static byte[] Pe(Guid id, uint age)
    {
        byte[] image = new byte[0x2000];
        Span<byte> pe = image;
        "MZ"u8.CopyTo(pe);
        BinaryPrimitives.WriteUInt32LittleEndian(pe[0x3C..], 0x80);
        "PE\0\0"u8.CopyTo(pe[0x80..]);
        Span<byte> coff = pe[0x84..];
        BinaryPrimitives.WriteUInt16LittleEndian(coff, 0x8664);
        BinaryPrimitives.WriteUInt16LittleEndian(coff[2..], 1);
        BinaryPrimitives.WriteUInt16LittleEndian(coff[16..], 240);
        BinaryPrimitives.WriteUInt16LittleEndian(coff[18..], 0x2022);
        Span<byte> optional = pe[0x98..];
        BinaryPrimitives.WriteUInt16LittleEndian(optional, 0x20B);
        BinaryPrimitives.WriteUInt32LittleEndian(optional[32..], 0x1000);
        BinaryPrimitives.WriteUInt32LittleEndian(optional[36..], 0x200);
        BinaryPrimitives.WriteUInt32LittleEndian(optional[56..], 0x2000);
        BinaryPrimitives.WriteUInt32LittleEndian(optional[60..], 0x400);
        BinaryPrimitives.WriteUInt32LittleEndian(optional[108..], 16);
        BinaryPrimitives.WriteUInt32LittleEndian(optional[(112 + (6 * 8))..], 0x300);
        BinaryPrimitives.WriteUInt32LittleEndian(optional[(116 + (6 * 8))..], 28);
        Span<byte> section = pe[(0x98 + 240)..];
        ".text"u8.CopyTo(section);
        BinaryPrimitives.WriteUInt32LittleEndian(section[8..], 0x1000);
        BinaryPrimitives.WriteUInt32LittleEndian(section[12..], 0x1000);
        BinaryPrimitives.WriteUInt32LittleEndian(section[16..], 0x1000);
        BinaryPrimitives.WriteUInt32LittleEndian(section[20..], 0x1000);
        BinaryPrimitives.WriteUInt32LittleEndian(section[36..], 0x60000020);
        Span<byte> debug = pe[0x300..];
        BinaryPrimitives.WriteUInt32LittleEndian(debug[12..], 2);
        BinaryPrimitives.WriteUInt32LittleEndian(debug[16..], 24 + 8);
        BinaryPrimitives.WriteUInt32LittleEndian(debug[20..], 0x340);
        BinaryPrimitives.WriteUInt32LittleEndian(debug[24..], 0x340);
        Span<byte> record = pe[0x340..];
        "RSDS"u8.CopyTo(record);
        id.TryWriteBytes(record[4..]);
        BinaryPrimitives.WriteUInt32LittleEndian(record[20..], age);
        "app.pdb\0"u8.CopyTo(record[24..]);
        return image;
    }

    // An MSF 7.0 PDB of 512-byte blocks: the info stream with the GUID and age, a DBI stream that lists one module, the
    // module's stream with its procedures, and the symbol record stream with the public symbols, all in section 1.
    private static byte[] Pdb(Guid id, uint age, (uint Offset, string Name)[] publics, (uint Offset, uint Size, string Name)[] procedures)
    {
        const int BlockSize = 512;
        byte[] info = new byte[28];
        BinaryPrimitives.WriteUInt32LittleEndian(info, 20000404);
        BinaryPrimitives.WriteUInt32LittleEndian(info.AsSpan(8), age);
        id.TryWriteBytes(info.AsSpan(12));

        var module = new MemoryStream();
        module.Write([4, 0, 0, 0]);
        foreach ((uint offset, uint size, string name) in procedures)
        {
            byte[] body = new byte[35 + Encoding.UTF8.GetByteCount(name) + 1];
            BinaryPrimitives.WriteUInt32LittleEndian(body.AsSpan(12), size);
            BinaryPrimitives.WriteUInt32LittleEndian(body.AsSpan(28), offset);
            BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(32), 1);
            Encoding.UTF8.GetBytes(name).CopyTo(body, 35);
            WriteRecord(module, 0x1110, body);
        }

        var records = new MemoryStream();
        foreach ((uint offset, string name) in publics)
        {
            byte[] body = new byte[10 + Encoding.UTF8.GetByteCount(name) + 1];
            BinaryPrimitives.WriteUInt32LittleEndian(body, 2);
            BinaryPrimitives.WriteUInt32LittleEndian(body.AsSpan(4), offset);
            BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(8), 1);
            Encoding.UTF8.GetBytes(name).CopyTo(body, 10);
            WriteRecord(records, 0x110E, body);
        }

        byte[] moduleInfo = new byte[64 + 8];
        BinaryPrimitives.WriteUInt16LittleEndian(moduleInfo.AsSpan(34), 4);
        BinaryPrimitives.WriteInt32LittleEndian(moduleInfo.AsSpan(36), (int)module.Length);
        "a\0b\0"u8.CopyTo(moduleInfo.AsSpan(64));
        byte[] dbi = new byte[64 + moduleInfo.Length];
        BinaryPrimitives.WriteInt32LittleEndian(dbi, -1);
        BinaryPrimitives.WriteUInt32LittleEndian(dbi.AsSpan(8), age);
        BinaryPrimitives.WriteUInt16LittleEndian(dbi.AsSpan(20), 5);
        BinaryPrimitives.WriteInt32LittleEndian(dbi.AsSpan(24), moduleInfo.Length);
        moduleInfo.CopyTo(dbi, 64);

        byte[][] streams = [[], info, [], dbi, module.ToArray(), records.ToArray()];
        var blocks = new List<byte[]> { new byte[BlockSize], new byte[BlockSize], new byte[BlockSize] };
        var directory = new MemoryStream();
        directory.Write(BitConverter.GetBytes((uint)streams.Length));
        foreach (byte[] stream in streams)
        {
            directory.Write(BitConverter.GetBytes((uint)stream.Length));
        }

        foreach (byte[] stream in streams)
        {
            for (int at = 0; at < stream.Length; at += BlockSize)
            {
                directory.Write(BitConverter.GetBytes((uint)blocks.Count));
                byte[] block = new byte[BlockSize];
                stream.AsSpan(at, Math.Min(BlockSize, stream.Length - at)).CopyTo(block);
                blocks.Add(block);
            }
        }

        byte[] directoryBytes = directory.ToArray();
        Assert.True(directoryBytes.Length <= BlockSize);
        byte[] directoryBlock = new byte[BlockSize];
        directoryBytes.CopyTo(directoryBlock, 0);
        blocks.Add(directoryBlock);
        byte[] map = new byte[BlockSize];
        BinaryPrimitives.WriteUInt32LittleEndian(map, (uint)blocks.Count - 1);
        blocks.Add(map);

        Span<byte> super = blocks[0];
        "Microsoft C/C++ MSF 7.00\r\n\u001aDS\0\0\0"u8.CopyTo(super);
        BinaryPrimitives.WriteUInt32LittleEndian(super[32..], BlockSize);
        BinaryPrimitives.WriteUInt32LittleEndian(super[36..], 1);
        BinaryPrimitives.WriteUInt32LittleEndian(super[40..], (uint)blocks.Count);
        BinaryPrimitives.WriteUInt32LittleEndian(super[44..], (uint)directoryBytes.Length);
        BinaryPrimitives.WriteUInt32LittleEndian(super[52..], (uint)blocks.Count - 1);
        return [.. blocks.SelectMany(b => b)];
    }

    private static void WriteRecord(MemoryStream stream, ushort kind, byte[] body)
    {
        int length = (2 + body.Length + 3) & ~3;
        stream.Write(BitConverter.GetBytes((ushort)length));
        stream.Write(BitConverter.GetBytes(kind));
        stream.Write(body);
        stream.Write(new byte[length - 2 - body.Length]);
    }
}
