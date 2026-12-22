// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Runtime.InteropServices;
using DumpMiner.Dumps;
using DumpMiner.Modules;
using DumpMiner.Symbols;
using DumpMiner.Tests.TestSupport;
using Microsoft.Diagnostics.Runtime;

namespace DumpMiner.Tests.Symbols;

public sealed class SymbolStoreFileLocatorTests : IDisposable
{
    private const string Installation = "/usr/share/dotnet/shared";
    private const string FrameworkModule = Installation + "/Microsoft.NETCore.App/10.0.1/Missing.dll";
    private const ulong Address = 0x7f00_0000_0000;

    // The machine of ReadyToRun code: the processor's, XORed with a value per system.
    private const ushort LinuxX64 = 0x8664 ^ 0x7B79;
    private const ushort LinuxArm64 = 0xAA64 ^ 0x7B79;
    private const ushort MacOSX64 = 0x8664 ^ 0x4644;
    private static readonly Uri Server = new("https://symbols.example/");

    private readonly string _cache = Directory.CreateTempSubdirectory("dumpminer-locator-").FullName;
    private readonly string _program = Directory.CreateTempSubdirectory("dumpminer-program-").FullName;
    private readonly FakeSymbolServer _server = new();
    private readonly SymbolStore _store;
    private readonly string _assembly = typeof(SymbolStoreFileLocatorTests).Assembly.Location;
    private readonly ModuleIdentity _identity;

    public SymbolStoreFileLocatorTests()
    {
        _store = new SymbolStore(new SymbolStoreOptions { CacheDirectory = _cache, Servers = [Server] }, _server);
        _identity = ModuleIdentityReader.TryRead(_assembly)!;
    }

    public void Dispose()
    {
        _store.Dispose();
        _server.Dispose();
        Directory.Delete(_cache, recursive: true);
        Directory.Delete(_program, recursive: true);
    }

    [Fact]
    public void A_local_file_of_the_same_build_is_used_without_a_request()
    {
        string? path = Locator().FindPEImage(_assembly, _identity.TimeStamp, _identity.ImageSize, checkProperties: true);

        Assert.Equal(_assembly, path);
        Assert.Empty(_server.Requests);
    }

    [Fact]
    public void A_missing_runtime_module_is_fetched_by_its_pe_key_and_checked_against_its_build()
    {
        var key = SymbolKey.ForPE("Missing.dll", _identity.TimeStamp, _identity.ImageSize);
        _server.Serve(new Uri(Server, key.RelativePath), File.ReadAllBytes(_assembly));

        string? path = Locator().FindPEImage(FrameworkModule, _identity.TimeStamp, _identity.ImageSize, checkProperties: true);

        Assert.Equal(_store.CachePath(key), path);
    }

    [Fact]
    public void A_runtime_module_of_another_build_is_refused()
    {
        var key = SymbolKey.ForPE("Missing.dll", _identity.TimeStamp + 1, _identity.ImageSize);
        _server.Serve(new Uri(Server, key.RelativePath), File.ReadAllBytes(_assembly));

        Assert.Null(Locator().FindPEImage(FrameworkModule, _identity.TimeStamp + 1, _identity.ImageSize, checkProperties: true));
        Assert.Single(_server.Requests);
    }

    [Theory]
    [InlineData("/srv/app/Shop.dll")]
    [InlineData("Shop.dll")]
    [InlineData(Installation + "/Microsoft.NETCore.App/10.0.1/plugins/Shop.dll")]
    public void An_application_module_is_never_requested_from_a_server(string modulePath)
    {
        var locator = Locator();

        Assert.Null(locator.FindPEImage(modulePath, _identity.TimeStamp, _identity.ImageSize, checkProperties: true));

        Assert.Empty(_server.Requests);
        Assert.Contains(locator.Notes, n => n.Contains("stay on this machine", StringComparison.Ordinal));
    }

    [Fact]
    public void An_application_module_in_the_cache_is_used()
    {
        var key = SymbolKey.ForPE("Shop.dll", _identity.TimeStamp, _identity.ImageSize);
        Directory.CreateDirectory(Path.GetDirectoryName(_store.CachePath(key))!);
        File.Copy(_assembly, _store.CachePath(key));

        Assert.Equal(_store.CachePath(key), Locator().FindPEImage("/srv/app/Shop.dll", _identity.TimeStamp, _identity.ImageSize, checkProperties: true));
        Assert.Empty(_server.Requests);
    }

    [Fact]
    public void A_runtime_module_asked_for_by_name_alone_is_fetched_when_the_dump_records_that_build_in_a_runtime_folder()
    {
        var key = SymbolKey.ForPE("Missing.dll", _identity.TimeStamp, _identity.ImageSize);
        _server.Serve(new Uri(Server, key.RelativePath), File.ReadAllBytes(_assembly));

        Assert.Equal(
            _store.CachePath(key),
            Locator(modules: [new RecordedModule(FrameworkModule, _identity)]).FindPEImage("Missing.dll", _identity.TimeStamp, _identity.ImageSize, checkProperties: true));
    }

    [Fact]
    public void A_name_the_dump_records_in_the_apps_folder_or_as_another_build_is_not_requested()
    {
        SymbolStoreFileLocator locator = Locator(modules:
        [
            new RecordedModule(FrameworkModule, _identity with { TimeStamp = _identity.TimeStamp + 1 }),
            new RecordedModule("/srv/app/Missing.dll", _identity),
        ]);

        Assert.Null(locator.FindPEImage("Missing.dll", _identity.TimeStamp, _identity.ImageSize, checkProperties: true));
        Assert.Empty(_server.Requests);
    }

    [Theory]
    [InlineData(MacOSX64, "AMD64 macOS")]
    [InlineData(LinuxArm64, "ARM64 Linux")]
    public void The_build_for_another_system_says_so_and_clrmd_does_not_get_it(ushort served, string system)
    {
        ModuleIdentity build = ServeFor(served);
        SymbolStoreFileLocator locator = Locator(modules: [new RecordedModule(FrameworkModule, build)], memory: HeadersFor(LinuxX64));

        Assert.Equal(system, locator.FindImage(FrameworkModule, build.TimeStamp, build.ImageSize)?.OtherSystem);
        Assert.Null(locator.FindPEImage(FrameworkModule, build.TimeStamp, build.ImageSize, checkProperties: true));
        Assert.EndsWith($"it is the same build for {system}.", locator.Notes[^1], StringComparison.Ordinal);
        Assert.Single(_server.Requests);
    }

    [Fact]
    public void A_file_for_the_system_of_the_dump_is_taken_as_such_and_so_is_any_when_the_dump_lacks_the_header()
    {
        ModuleIdentity build = ServeFor(LinuxX64);
        RecordedModule recorded = new(FrameworkModule, build);

        Assert.Null(Locator(modules: [recorded], memory: HeadersFor(LinuxX64)).FindImage(FrameworkModule, build.TimeStamp, build.ImageSize)!.OtherSystem);
        Assert.Null(Locator(modules: [recorded]).FindImage(FrameworkModule, build.TimeStamp, build.ImageSize)!.OtherSystem);
    }

    [Fact]
    public void A_file_of_il_alone_is_for_every_system()
    {
        SymbolStoreFileLocator locator = Locator(modules: [new RecordedModule(_assembly, _identity)], memory: HeadersFor(LinuxX64));

        Assert.Equal(new ModuleFile(_assembly, ModuleFileSource.LocalFile), locator.FindImage(_assembly, _identity.TimeStamp, _identity.ImageSize));
    }

    [Fact]
    public void The_programs_file_for_another_system_is_taken_only_when_no_server_has_the_build()
    {
        ModuleIdentity build = ServeFor(LinuxX64);
        string programs = Path.Combine(_program, "Missing.dll");
        File.WriteAllBytes(programs, TestModules.PELibrary(MacOSX64, build.TimeStamp));
        const string appModule = "/srv/app/Missing.dll";
        SymbolStoreFileLocator locator = Locator(_program, [new RecordedModule(appModule, build)], HeadersFor(LinuxX64));

        Assert.Equal(new ModuleFile(programs, ModuleFileSource.ProgramFolder) { OtherSystem = "AMD64 macOS" }, locator.FindImage(appModule, build.TimeStamp, build.ImageSize));
        Assert.Equal(ModuleFileSource.SymbolServer, locator.FindImage(FrameworkModule, build.TimeStamp, build.ImageSize)?.Source);
    }

    [Fact]
    public void A_library_archived_under_the_runtime_is_fetched_by_its_coreclr_key()
    {
        var key = SymbolKey.ForElf("libmscordaccore.so", [0xAB], ofRuntime: true);

        Locator().FindPEImage("libmscordaccore.so", SymbolProperties.Coreclr, [0xAB], OSPlatform.Linux, checkProperties: false);

        Assert.Equal(new Uri(Server, key.RelativePath), Assert.Single(_server.Requests));
    }

    [Fact]
    public void A_library_archived_under_its_own_build_id_comes_only_from_the_cache_and_must_have_that_build_id()
    {
        var key = SymbolKey.ForElf("libfoo.so", [0xAB], ofRuntime: false);
        Directory.CreateDirectory(Path.GetDirectoryName(_store.CachePath(key))!);
        File.WriteAllBytes(_store.CachePath(key), TestModules.ElfLibrary("cd", TestModules.ElfX64));

        Assert.Null(Locator().FindPEImage("libfoo.so", SymbolProperties.Self, [0xAB], OSPlatform.Linux, checkProperties: true));
        Assert.Empty(_server.Requests);
    }

    [Fact]
    public void A_module_without_a_pe_stamp_is_not_requested()
    {
        Assert.Null(Locator().FindPEImage(FrameworkModule, 0, 0, checkProperties: false));
        Assert.Empty(_server.Requests);
    }

    [Fact]
    public void A_file_the_dump_records_elsewhere_is_taken_from_the_programs_folder_when_it_is_the_same_build()
    {
        SymbolStoreFileLocator locator = Locator(Path.GetDirectoryName(_assembly));
        string recorded = $"/srv/app/{Path.GetFileName(_assembly)}";

        Assert.Equal(new ModuleFile(_assembly, ModuleFileSource.ProgramFolder), locator.FindImage(recorded, _identity.TimeStamp, _identity.ImageSize));
        Assert.Equal(new ModuleFile(_assembly, ModuleFileSource.ProgramFolder), locator.FindKeptImage(recorded, _identity));
        Assert.Null(locator.FindImage(recorded, _identity.TimeStamp + 1, _identity.ImageSize));
        Assert.Null(locator.FindKeptImage(recorded, _identity with { TimeStamp = _identity.TimeStamp + 1 }));
        Assert.Empty(_server.Requests);
    }

    [Fact]
    public void The_file_at_the_path_the_dump_records_comes_before_the_programs_folder()
    {
        Assert.Equal(ModuleFileSource.LocalFile, Locator(Path.GetDirectoryName(_assembly)).FindImage(_assembly, _identity.TimeStamp, _identity.ImageSize)!.Source);
    }

    [Fact]
    public void A_native_file_in_the_programs_folder_is_used_by_its_build_id()
    {
        string library = Path.Combine(_program, "libshop.so");
        File.WriteAllBytes(library, TestModules.ElfLibrary("abcd", TestModules.ElfX64));
        SymbolStoreFileLocator locator = Locator(_program);

        Assert.Equal(new ModuleFile(library, ModuleFileSource.ProgramFolder), locator.FindElfImage("/srv/app/libshop.so", [0xAB, 0xCD]));
        Assert.Null(locator.FindElfImage("/srv/app/libshop.so", [0xAB, 0xCE]));
        Assert.Empty(_server.Requests);
    }

    [Fact]
    public void Looking_for_a_file_that_is_kept_asks_no_server_and_notes_nothing()
    {
        SymbolStoreFileLocator locator = Locator();

        Assert.Null(locator.FindKeptImage(FrameworkModule, _identity));
        Assert.Null(locator.FindKeptImage("/srv/app/Shop.dll", _identity));

        Assert.Empty(_server.Requests);
        Assert.Empty(locator.Notes);
    }

    private static RangeMemory HeadersFor(ushort machine) => new(new() { [Address] = TestModules.PELibrary(machine) });

    private ModuleIdentity ServeFor(ushort machine)
    {
        byte[] file = TestModules.PELibrary(machine, timeStamp: 0x1234);
        ModuleIdentity build = ModuleIdentityReader.TryRead(new MemoryStream(file))!;
        _server.Serve(new Uri(Server, SymbolKey.ForPE("Missing.dll", build.TimeStamp, build.ImageSize).RelativePath), file);
        return build;
    }

    private SymbolStoreFileLocator Locator(string? programFolder = null, IEnumerable<ModuleInfo>? modules = null, RangeMemory? memory = null)
    {
        var locator = new SymbolStoreFileLocator(_store, TestContext.Current.CancellationToken, programFolder is null ? null : new ProgramFolder(programFolder));
        locator.SetDump([Installation], modules ?? [], (memory ?? new RangeMemory([])).Read);
        return locator;
    }

    private sealed class RecordedModule(string path, ModuleIdentity build) : ModuleInfo(Address, path)
    {
        public override ModuleKind Kind => ModuleKind.PortableExecutable;

        public override int IndexTimeStamp => build.TimeStamp;

        public override int IndexFileSize => build.ImageSize;
    }
}
