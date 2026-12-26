// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.IO.Compression;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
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
    public void A_file_looked_for_again_is_noted_once_and_the_second_lookup_still_says_why()
    {
        SymbolStoreFileLocator locator = Locator();
        Assert.Null(locator.FindPEImage("/srv/app/Shop.dll", _identity.TimeStamp, _identity.ImageSize, checkProperties: true));
        string note = Assert.Single(locator.Notes);
        int before = locator.NoteCount;

        Assert.Null(locator.FindPEImage("/srv/app/Shop.dll", _identity.TimeStamp, _identity.ImageSize, checkProperties: true));

        Assert.Equal([note], locator.Notes);
        Assert.Equal([note], locator.NotesSince(before));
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

    [Theory]
    [InlineData(LinuxX64, false, "linux-x64")]
    [InlineData(LinuxX64, true, "linux-musl-x64")]
    [InlineData(LinuxArm64, false, "linux-arm64")]
    public void The_file_for_the_system_of_the_dump_is_taken_out_of_microsofts_package_of_the_runtime(ushort machine, bool musl, string system)
    {
        ModuleIdentity build = ServeFor(MacOSX64, SymbolStoreOptions.MicrosoftSymbolServer);
        byte[] expected = TestModules.PELibrary(machine, build.TimeStamp);
        Uri package = ServePackage($"microsoft.netcore.app.runtime.{system}", expected);
        using SymbolStore store = MicrosoftStore();
        ModuleInfo[] modules = [new RecordedModule(FrameworkModule, build), .. musl ? [new RecordedModule("/lib/ld-musl-x86_64.so.1", new ModuleIdentity("AB", 0, 0))] : Array.Empty<ModuleInfo>()];
        SymbolStoreFileLocator locator = Locator(modules: modules, memory: HeadersFor(machine), store: store);

        ModuleFile file = locator.FindImage(FrameworkModule, build.TimeStamp, build.ImageSize)!;

        Assert.Equal(expected, File.ReadAllBytes(file.Path));
        Assert.Equal((ModuleFileSource.SymbolServer, null), (file.Source, file.OtherSystem));
        Assert.EndsWith(" from api.nuget.org.", locator.Notes[^1], StringComparison.Ordinal);
        Assert.All(_server.Requests.Zip(_server.Ranges).Where(r => r.First == package), static r => Assert.NotNull(r.Second));

        int asked = _server.Requests.Count;
        Assert.Equal(file.Path, locator.FindPEImage(FrameworkModule, build.TimeStamp, build.ImageSize, checkProperties: true));
        Assert.Equal(asked, _server.Requests.Count);
    }

    [Fact]
    public void A_connection_cut_at_any_request_for_a_part_of_a_package_does_not_lose_the_file()
    {
        ModuleIdentity build = ServeFor(MacOSX64, SymbolStoreOptions.MicrosoftSymbolServer);
        byte[] expected = TestModules.PELibrary(LinuxX64, build.TimeStamp);
        Uri package = ServePackage("microsoft.netcore.app.runtime.linux-x64", expected);
        int parts = Fetch(cut: 0);
        Assert.True(parts > 2, $"The package was read in {parts} parts.");

        // One of them is the list of files, whose failure ZipArchive reports as a corrupt package.
        for (int cut = 1; cut <= parts; cut++)
        {
            Assert.Equal(cut + parts, Fetch(cut));
        }

        int Fetch(int cut)
        {
            _server.Requests.Clear();
            _server.CutAnswer(package, cut);
            using var store = new SymbolStore(new SymbolStoreOptions { CacheDirectory = Path.Combine(_cache, $"cut-{cut}"), PauseBeforeSecondTry = TimeSpan.Zero }, _server);
            SymbolStoreFileLocator locator = Locator(modules: [new RecordedModule(FrameworkModule, build)], memory: HeadersFor(LinuxX64), store: store);

            ModuleFile file = locator.FindImage(FrameworkModule, build.TimeStamp, build.ImageSize)!;

            Assert.Null(file.OtherSystem);
            Assert.Equal(expected, File.ReadAllBytes(file.Path));
            Assert.Equal(cut > 0, locator.Notes.Any(static n => n.Contains(" again after a failure: The response ended prematurely.", StringComparison.Ordinal)));
            return _server.Requests.Count(r => r == package);
        }
    }

    [Fact]
    public void A_package_that_lacks_the_file_or_has_it_for_another_system_too_changes_nothing()
    {
        ModuleIdentity build = ServeFor(MacOSX64, SymbolStoreOptions.MicrosoftSymbolServer);
        using SymbolStore store = MicrosoftStore();
        SymbolStoreFileLocator locator = Locator(modules: [new RecordedModule(FrameworkModule, build)], memory: HeadersFor(LinuxX64), store: store);

        ServePackage("microsoft.netcore.app.runtime.linux-x64", TestModules.PELibrary(MacOSX64, build.TimeStamp));
        Assert.Equal("AMD64 macOS", locator.FindImage(FrameworkModule, build.TimeStamp, build.ImageSize)?.OtherSystem);
        Assert.EndsWith("it is built for AMD64 macOS.", locator.Notes[^1], StringComparison.Ordinal);

        ServePackage("microsoft.netcore.app.runtime.linux-x64", TestModules.PELibrary(LinuxX64, build.TimeStamp), "Other.dll");
        Assert.Equal("AMD64 macOS", locator.FindImage(FrameworkModule, build.TimeStamp, build.ImageSize)?.OtherSystem);
        Assert.Contains("the package does not hold missing.dll.", locator.Notes[^1], StringComparison.Ordinal);
    }

    [Fact]
    public void Nuget_org_is_not_asked_by_who_does_not_ask_microsofts_symbol_server()
    {
        ModuleIdentity build = ServeFor(MacOSX64);
        ServePackage("microsoft.netcore.app.runtime.linux-x64", TestModules.PELibrary(LinuxX64, build.TimeStamp));
        SymbolStoreFileLocator locator = Locator(modules: [new RecordedModule(FrameworkModule, build)], memory: HeadersFor(LinuxX64));

        Assert.Equal("AMD64 macOS", locator.FindImage(FrameworkModule, build.TimeStamp, build.ImageSize)?.OtherSystem);
        Assert.All(_server.Requests, static r => Assert.Equal(Server.Host, r.Host));
        Assert.EndsWith("which is asked only along with msdl.microsoft.com.", locator.Notes[^1], StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("/usr/share/dotnet/shared/Microsoft.NETCore.App/10.0.1/System.Linq.dll", LinuxX64, "Microsoft.NETCore.App.Runtime.linux-x64", "10.0.1")]
    [InlineData("/usr/share/dotnet/shared/Microsoft.AspNetCore.App/11.0.0-rc.2.26502.107/Microsoft.AspNetCore.dll", LinuxArm64, "Microsoft.AspNetCore.App.Runtime.linux-arm64", "11.0.0-rc.2.26502.107")]
    [InlineData(@"C:\Program Files\dotnet\shared\Microsoft.WindowsDesktop.App\10.0.9\System.Drawing.dll", 0xAA64, "Microsoft.WindowsDesktop.App.Runtime.win-arm64", "10.0.9")]
    [InlineData("/usr/local/share/dotnet/shared/Microsoft.NETCore.App/10.0.1/System.Linq.dll", MacOSX64, "Microsoft.NETCore.App.Runtime.osx-x64", "10.0.1")]
    [InlineData("/srv/app/System.Linq.dll", LinuxX64, null, null)]
    [InlineData("/usr/share/dotnet/shared/Microsoft.NETCore.App/10.0.1?x=/System.Linq.dll", LinuxX64, null, null)]
    [InlineData("/usr/share/dotnet/shared/Contoso.App/10.0.1/System.Linq.dll", LinuxX64, null, null)]
    [InlineData("/usr/share/dotnet/shared/Microsoft.NETCore.App/10.0.1/System.Linq.dll", 0x1234, null, null)]
    public void The_package_of_a_file_follows_from_its_framework_version_and_machine(string path, int machine, string? id, string? version)
    {
        Assert.Equal(id is null ? null : new RuntimePackage(id, version!), RuntimePackage.Of(path, (ushort)machine, musl: false));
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

    private SymbolStore MicrosoftStore() => new(new SymbolStoreOptions { CacheDirectory = _cache }, _server);

    private Uri ServePackage(string id, byte[] file, string name = "Missing.dll")
    {
        using var package = new MemoryStream();
        using (var zip = new ZipArchive(package, ZipArchiveMode.Create, leaveOpen: true))
        {
            // Larger than what is read ahead, so that the file is not read along with the list of files.
            Write("Icon.png", RandomNumberGenerator.GetBytes(1 << 19));
            Write($"runtimes/any/lib/net10.0/{name}", file);
            Write("LICENSE.TXT", RandomNumberGenerator.GetBytes(1 << 19));

            void Write(string entry, byte[] content)
            {
                using Stream stream = zip.CreateEntry(entry).Open();
                stream.Write(content);
            }
        }

        Uri uri = new($"https://api.nuget.org/v3-flatcontainer/{id}/10.0.1/{id}.10.0.1.nupkg");
        _server.ServeRanges(uri, package.ToArray());
        return uri;
    }

    private ModuleIdentity ServeFor(ushort machine, Uri? server = null)
    {
        byte[] file = TestModules.PELibrary(machine, timeStamp: 0x1234);
        ModuleIdentity build = ModuleIdentityReader.TryRead(new MemoryStream(file))!;
        _server.Serve(new Uri(server ?? Server, SymbolKey.ForPE("Missing.dll", build.TimeStamp, build.ImageSize).RelativePath), file);
        return build;
    }

    private SymbolStoreFileLocator Locator(string? programFolder = null, IEnumerable<ModuleInfo>? modules = null, RangeMemory? memory = null, SymbolStore? store = null)
    {
        var locator = new SymbolStoreFileLocator(store ?? _store, TestContext.Current.CancellationToken, programFolder is null ? null : new ProgramFolder(programFolder));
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
