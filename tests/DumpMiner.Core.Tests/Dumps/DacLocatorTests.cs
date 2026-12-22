// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Runtime.InteropServices;
using DumpMiner.Dumps;
using DumpMiner.Symbols;
using DumpMiner.Tests.TestSupport;

namespace DumpMiner.Tests.Dumps;

public sealed class DacLocatorTests : IDisposable
{
    private static readonly ModuleIdentity DumpedRuntime = new("AAAA", 0, 0);
    private static readonly ModuleIdentity OtherRuntime = new("BBBB", 0, 0);

    private static readonly Uri Server = new("https://symbols.example/");
    private static readonly byte[] RuntimeBuildId = Convert.FromHexString("C75D55AF618B5F1A0769385ED23079BBE267BE0D");
    private static readonly DacIndex RuntimeIndexedDac = new(SymbolKey.ForElf("libmscordaccore.so", RuntimeBuildId, ofRuntime: true), Identity: null);
    private static readonly DacIndex WindowsDacOfLinuxRuntime = new(SymbolKey.ForElf("mscordaccore.dll", RuntimeBuildId, ofRuntime: true), Identity: null);
    private static readonly SymbolKey RuntimeBinary = SymbolKey.ForElf("libcoreclr.so", RuntimeBuildId, ofRuntime: false);
    private static readonly ModuleIdentity RuntimeIdentity = new(Convert.ToHexString(RuntimeBuildId), 0, 0);
    private const string Stamp10 = "10.0.1526.53008 @Commit: 8e0f8ed2312954727f8919d7d1c2f78b483b4ee7";
    private const string Stamp11 = "11.0.26.53018 @Commit: 297acf930fb0f5c07fd4e51d78e521b4ad2e5d1f";
    private static readonly DacIndex SelfIndexedDac = new(SymbolKey.ForElf("libmscordaccore.so", [0xDA, 0xC0], ofRuntime: false), new ModuleIdentity("DAC0", 0, 0));

    private readonly string _root = Directory.CreateTempSubdirectory("dumpminer-tests-").FullName;
    private readonly Dictionary<string, ModuleIdentity> _identities = new(StringComparer.Ordinal);
    private readonly FakeSymbolServer _server = new();

    public void Dispose()
    {
        _server.Dispose();
        Directory.Delete(_root, recursive: true);
    }

    [Fact]
    public void Uses_the_recorded_runtime_directory_when_it_holds_the_same_build()
    {
        string directory = Runtime("recorded", DumpedRuntime);

        var lookup = Locator().Locate(Request(Path.Combine(directory, "libcoreclr.so")), TestContext.Current.CancellationToken);

        Assert.Equal(new DacCandidate(Path.Combine(directory, "libmscordaccore.so"), DacSource.RuntimeDirectory, DacVerification.BuildIdentity), lookup.Dac);
    }

    [Fact]
    public void Falls_back_to_an_installed_runtime_with_the_same_build()
    {
        string recorded = Runtime("recorded", OtherRuntime);
        Runtime(Path.Combine("install", "shared", "Microsoft.NETCore.App", "10.0.1"), OtherRuntime);
        string match = Runtime(Path.Combine("install", "shared", "Microsoft.NETCore.App", "10.0.2"), DumpedRuntime);

        var lookup = Locator(Path.Combine(_root, "install")).Locate(Request(Path.Combine(recorded, "libcoreclr.so")), TestContext.Current.CancellationToken);

        Assert.Equal(new DacCandidate(Path.Combine(match, "libmscordaccore.so"), DacSource.InstalledRuntime, DacVerification.BuildIdentity), lookup.Dac);
        Assert.Contains(lookup.Notes, n => n.Contains("Skipped", StringComparison.Ordinal) && n.Contains(recorded, StringComparison.Ordinal));
    }

    [Fact]
    public void Finds_nothing_when_no_local_build_matches()
    {
        Runtime(Path.Combine("install", "shared", "Microsoft.NETCore.App", "10.0.1"), OtherRuntime);

        var lookup = Locator(Path.Combine(_root, "install")).Locate(Request("/does/not/exist/libcoreclr.so"), TestContext.Current.CancellationToken);

        Assert.Null(lookup.Dac);
        Assert.Equal(RuntimeOpenError.DacUnavailableOffline, lookup.Error);
        Assert.Equal(["No runtime build on this machine matches the dump.", "Symbol servers are not used."], lookup.Notes.TakeLast(2));
    }

    [Fact]
    public void A_dump_without_a_build_identity_or_a_symbol_server_key_is_not_identified_and_no_server_is_asked()
    {
        using var symbols = Symbols();

        var lookup = Locator(symbols).Locate(Request("/nowhere/libcoreclr.so", new ModuleIdentity(null, 0, 0)), TestContext.Current.CancellationToken);

        Assert.Null(lookup.Dac);
        Assert.Equal(RuntimeOpenError.RuntimeNotIdentified, lookup.Error);
        Assert.Equal(
            ["The dump does not record a build identity for the runtime, so no local DAC can be verified.", "The dump records no symbol server key for this runtime's DAC, so the symbol servers were not asked."],
            lookup.Notes);
        Assert.Empty(_server.Requests);
    }

    [Fact]
    public void Ignores_a_directory_without_a_dac()
    {
        string directory = Runtime("recorded", DumpedRuntime);
        File.Delete(Path.Combine(directory, "libmscordaccore.so"));

        Assert.Null(Locator().Locate(Request(Path.Combine(directory, "libcoreclr.so")), TestContext.Current.CancellationToken).Dac);
    }

    [Fact]
    public void Refuses_a_dump_from_another_operating_system()
    {
        var request = new DacRequest(DumpOS.Windows, RuntimeKind.Core, @"C:\Program Files\dotnet\shared\Microsoft.NETCore.App\10.0.1\coreclr.dll", DumpedRuntime);

        using var symbols = Symbols();

        var lookup = Locator(symbols).Locate(request, TestContext.Current.CancellationToken);

        Assert.Null(lookup.Dac);
        Assert.Equal(RuntimeOpenError.CrossPlatform, lookup.Error);
        Assert.Contains(lookup.Notes, n => n.Contains("cannot be loaded on Linux, and ClrMD knows no Linux DAC", StringComparison.Ordinal));
        Assert.Empty(_server.Requests);
    }

    [Fact]
    public void Refuses_to_guess_when_the_dump_has_no_build_identity()
    {
        string directory = Runtime("recorded", DumpedRuntime);

        var lookup = Locator().Locate(Request(Path.Combine(directory, "libcoreclr.so"), new ModuleIdentity(null, 0, 0)), TestContext.Current.CancellationToken);

        Assert.Null(lookup.Dac);
    }

    [Fact]
    public void Downloads_the_dac_published_under_the_runtime_build_when_no_local_build_matches()
    {
        _server.Serve(new Uri(Server, RuntimeIndexedDac.Key.RelativePath), TestModules.ElfLibrary("1234"));
        using var symbols = Symbols();
        var request = Request("/does/not/exist/libcoreclr.so") with { SymbolIndexes = [RuntimeIndexedDac] };

        var first = Locator(symbols).Locate(request, TestContext.Current.CancellationToken);
        var second = Locator(symbols).Locate(request, TestContext.Current.CancellationToken);

        Assert.Equal(new DacCandidate(symbols.CachePath(RuntimeIndexedDac.Key), DacSource.SymbolServer, DacVerification.SymbolServerIndex), first.Dac);
        Assert.Equal(new DacCandidate(symbols.CachePath(RuntimeIndexedDac.Key), DacSource.SymbolCache, DacVerification.SymbolServerIndex), second.Dac);
        Assert.Single(_server.Requests, r => r.AbsolutePath.Contains("libmscordaccore", StringComparison.Ordinal));
    }

    [Fact]
    public void A_Linux_dump_on_Windows_uses_the_DAC_published_for_Windows_and_skips_local_runtimes()
    {
        string runtimeDirectory = Runtime("recorded", RuntimeIdentity, dacFile: "mscordaccore.dll");
        _server.Serve(new Uri(Server, WindowsDacOfLinuxRuntime.Key.RelativePath), TestModules.PELibrary());
        using var symbols = Symbols();
        var request = Request(Path.Combine(runtimeDirectory, "libcoreclr.so"), RuntimeIdentity) with { Architecture = Architecture.X64, SymbolIndexes = [WindowsDacOfLinuxRuntime] };

        var lookup = LocatorOn(DumpOS.Windows, symbols).Locate(request, TestContext.Current.CancellationToken);

        Assert.Equal(new DacCandidate(symbols.CachePath(WindowsDacOfLinuxRuntime.Key), DacSource.SymbolServer, DacVerification.SymbolServerIndex), lookup.Dac);
        Assert.DoesNotContain(lookup.Notes, n => n.Contains(runtimeDirectory, StringComparison.Ordinal));
    }

    [Fact]
    public void A_Linux_dump_on_Windows_whose_DAC_the_servers_lack_is_a_cross_platform_error()
    {
        using var symbols = Symbols();
        var request = Request("/nowhere/libcoreclr.so", RuntimeIdentity) with { SymbolIndexes = [WindowsDacOfLinuxRuntime], ReadRuntimeStamp = () => Stamp11 };

        var lookup = LocatorOn(DumpOS.Windows, symbols).Locate(request, TestContext.Current.CancellationToken);

        Assert.Equal(RuntimeOpenError.CrossPlatform, lookup.Error);
        Assert.Contains("The symbol servers have no DAC that runs on Windows and reads this build's Linux runtime.", lookup.Notes);
        Assert.Single(_server.Requests);
    }

    [Fact]
    public void A_Linux_dump_on_Windows_without_symbol_servers_says_the_DAC_is_missing_offline()
    {
        using var symbols = Symbols(offline: true);
        var request = Request("/nowhere/libcoreclr.so", RuntimeIdentity) with { SymbolIndexes = [WindowsDacOfLinuxRuntime], ReadRuntimeStamp = () => Stamp11 };

        Assert.Equal(RuntimeOpenError.DacUnavailableOffline, LocatorOn(DumpOS.Windows, symbols).Locate(request, TestContext.Current.CancellationToken).Error);
    }

    [Fact]
    public void A_dump_of_another_architecture_with_no_dac_for_this_machine_is_a_cross_architecture_error()
    {
        using var symbols = Symbols();

        var lookup = Locator(symbols).Locate(Request("/nowhere/libcoreclr.so", RuntimeIdentity) with { Architecture = Architecture.Arm64 }, TestContext.Current.CancellationToken);

        Assert.Equal(RuntimeOpenError.CrossArchitecture, lookup.Error);
        Assert.Empty(_server.Requests);
    }

    [Fact]
    public void A_dump_of_another_architecture_uses_a_dac_published_for_this_machine_and_skips_local_runtimes()
    {
        string runtimeDirectory = Runtime("recorded", RuntimeIdentity);
        _server.Serve(new Uri(Server, RuntimeIndexedDac.Key.RelativePath), TestModules.ElfLibrary("1234", stamp: Stamp11));
        using var symbols = Symbols();
        var request = Request(Path.Combine(runtimeDirectory, "libcoreclr.so"), RuntimeIdentity) with
        {
            Architecture = Architecture.Arm64,
            SymbolIndexes = [RuntimeIndexedDac],
            ReadRuntimeStamp = () => Stamp11,
        };

        var lookup = Locator(symbols).Locate(request, TestContext.Current.CancellationToken);

        Assert.Equal(DacSource.SymbolServer, lookup.Dac?.Source);
        Assert.DoesNotContain(lookup.Notes, n => n.Contains(runtimeDirectory, StringComparison.Ordinal));
    }

    [Fact]
    public void A_dump_of_another_architecture_whose_dac_the_servers_lack_is_a_cross_architecture_error()
    {
        using var symbols = Symbols();
        var request = Request("/nowhere/libcoreclr.so", RuntimeIdentity) with
        {
            Architecture = Architecture.X86,
            SymbolIndexes = [RuntimeIndexedDac],
            ReadRuntimeStamp = () => Stamp11,
        };

        var lookup = Locator(symbols).Locate(request, TestContext.Current.CancellationToken);

        Assert.Equal(RuntimeOpenError.CrossArchitecture, lookup.Error);
        Assert.Contains(lookup.Notes, n => n.Contains("reads this build's X86 runtime", StringComparison.Ordinal));
        Assert.Single(_server.Requests);
    }

    [Fact]
    public void A_dump_of_this_architecture_whose_dac_the_servers_lack_is_not_found()
    {
        using var symbols = Symbols();
        var request = Request("/nowhere/libcoreclr.so", RuntimeIdentity) with { SymbolIndexes = [RuntimeIndexedDac], ReadRuntimeStamp = () => Stamp11 };

        var lookup = Locator(symbols).Locate(request, TestContext.Current.CancellationToken);

        Assert.Equal(RuntimeOpenError.DacNotFound, lookup.Error);
    }

    [Fact]
    public void A_dac_with_the_runtime_stamp_read_from_the_dump_is_matched_by_version_and_commit()
    {
        _server.Serve(new Uri(Server, RuntimeIndexedDac.Key.RelativePath), TestModules.ElfLibrary("1234", stamp: Stamp11));
        using var symbols = Symbols();

        var lookup = Locator(symbols).Locate(Request("/nowhere/libcoreclr.so", RuntimeIdentity) with { SymbolIndexes = [RuntimeIndexedDac], ReadRuntimeStamp = () => Stamp11 }, TestContext.Current.CancellationToken);

        Assert.Equal(DacVerification.SameVersionAndCommit, lookup.Dac?.Verification);
        Assert.Single(_server.Requests);
    }

    [Fact]
    public void Without_a_stamp_in_the_dump_the_runtime_binary_supplies_it()
    {
        _server.Serve(new Uri(Server, RuntimeIndexedDac.Key.RelativePath), TestModules.ElfLibrary("1234", stamp: Stamp10));
        _server.Serve(new Uri(Server, RuntimeBinary.RelativePath), TestModules.ElfLibrary("C75D55AF618B5F1A0769385ED23079BBE267BE0D", stamp: Stamp10));
        using var symbols = Symbols();

        var lookup = Locator(symbols).Locate(Request("/nowhere/libcoreclr.so", RuntimeIdentity) with { SymbolIndexes = [RuntimeIndexedDac] }, TestContext.Current.CancellationToken);

        Assert.Equal(DacVerification.SameVersionAndCommit, lookup.Dac?.Verification);
    }

    [Fact]
    public void A_dac_from_another_runtime_build_under_the_runtime_key_is_rejected_by_its_stamp()
    {
        _server.Serve(new Uri(Server, RuntimeIndexedDac.Key.RelativePath), TestModules.ElfLibrary("1234", stamp: Stamp11));
        using var symbols = Symbols();

        var lookup = Locator(symbols).Locate(Request("/nowhere/libcoreclr.so", RuntimeIdentity) with { SymbolIndexes = [RuntimeIndexedDac], ReadRuntimeStamp = () => Stamp10 }, TestContext.Current.CancellationToken);

        Assert.Null(lookup.Dac);
        Assert.Equal(RuntimeOpenError.DacFetchFailed, lookup.Error);
        Assert.Contains(lookup.Notes, n => n.Contains(Stamp11, StringComparison.Ordinal) && n.Contains(Stamp10, StringComparison.Ordinal));
    }

    [Fact]
    public void A_runtime_binary_of_another_build_does_not_supply_the_stamp()
    {
        _server.Serve(new Uri(Server, RuntimeIndexedDac.Key.RelativePath), TestModules.ElfLibrary("1234", stamp: Stamp11));
        _server.Serve(new Uri(Server, RuntimeBinary.RelativePath), TestModules.ElfLibrary("FFFF", stamp: Stamp11));
        using var symbols = Symbols();

        var lookup = Locator(symbols).Locate(Request("/nowhere/libcoreclr.so", RuntimeIdentity) with { SymbolIndexes = [RuntimeIndexedDac] }, TestContext.Current.CancellationToken);

        Assert.Equal(DacVerification.SymbolServerIndex, lookup.Dac?.Verification);
        Assert.Contains(lookup.Notes, n => n.Contains("version stamp is not available", StringComparison.Ordinal));
    }

    [Fact]
    public void A_dac_indexed_by_its_own_build_is_verified_by_identity()
    {
        _server.Serve(new Uri(Server, SelfIndexedDac.Key.RelativePath), TestModules.ElfLibrary("DAC0"));
        using var symbols = Symbols();

        var lookup = Locator(symbols).Locate(Request("/nowhere/libcoreclr.so") with { SymbolIndexes = [SelfIndexedDac] }, TestContext.Current.CancellationToken);

        Assert.Equal(DacVerification.BuildIdentity, lookup.Dac?.Verification);
    }

    [Theory]
    [InlineData("DAC1", TestModules.ElfX64)]
    [InlineData("DAC0", TestModules.ElfArm64)]
    public void A_downloaded_dac_of_another_build_or_architecture_is_rejected(string buildId, ushort machine)
    {
        _server.Serve(new Uri(Server, SelfIndexedDac.Key.RelativePath), TestModules.ElfLibrary(buildId, machine));
        using var symbols = Symbols();

        var lookup = Locator(symbols).Locate(Request("/nowhere/libcoreclr.so") with { SymbolIndexes = [SelfIndexedDac] }, TestContext.Current.CancellationToken);

        Assert.Null(lookup.Dac);
        Assert.Equal(RuntimeOpenError.DacFetchFailed, lookup.Error);
        Assert.False(File.Exists(symbols.CachePath(SelfIndexedDac.Key)));
    }

    [Fact]
    public void A_local_runtime_build_is_preferred_to_the_symbol_server()
    {
        string directory = Runtime("recorded", DumpedRuntime);
        using var symbols = Symbols();

        var lookup = Locator(symbols).Locate(Request(Path.Combine(directory, "libcoreclr.so")) with { SymbolIndexes = [RuntimeIndexedDac] }, TestContext.Current.CancellationToken);

        Assert.Equal(DacSource.RuntimeDirectory, lookup.Dac?.Source);
        Assert.Empty(_server.Requests);
    }

    [Fact]
    public void Offline_lookup_of_an_uncached_dac_reports_that_it_is_unavailable_offline()
    {
        using var symbols = Symbols(offline: true);

        var lookup = Locator(symbols).Locate(Request("/nowhere/libcoreclr.so") with { SymbolIndexes = [RuntimeIndexedDac] }, TestContext.Current.CancellationToken);

        Assert.Equal(RuntimeOpenError.DacUnavailableOffline, lookup.Error);
        Assert.Contains(lookup.Notes, n => n.Contains(symbols.CachePath(RuntimeIndexedDac.Key), StringComparison.Ordinal));
        Assert.Empty(_server.Requests);
    }

    [Fact]
    public void A_dac_on_no_server_is_not_found()
    {
        using var symbols = Symbols();

        var lookup = Locator(symbols).Locate(Request("/nowhere/libcoreclr.so") with { SymbolIndexes = [RuntimeIndexedDac] }, TestContext.Current.CancellationToken);

        Assert.Equal(RuntimeOpenError.DacNotFound, lookup.Error);
    }

    [Fact]
    public void A_runtime_without_build_identity_can_still_be_resolved_through_a_symbol_server_key()
    {
        _server.Serve(new Uri(Server, RuntimeIndexedDac.Key.RelativePath), TestModules.ElfLibrary("1234"));
        using var symbols = Symbols();

        var lookup = Locator(symbols).Locate(Request("/nowhere/libcoreclr.so", new ModuleIdentity(null, 0, 0)) with { SymbolIndexes = [RuntimeIndexedDac] }, TestContext.Current.CancellationToken);

        Assert.Equal(DacSource.SymbolServer, lookup.Dac?.Source);
    }

    [Theory]
    [InlineData(@"C:\Program Files\dotnet\shared\Microsoft.NETCore.App\10.0.1\coreclr.dll", @"C:\Program Files\dotnet\shared\Microsoft.NETCore.App\10.0.1", "coreclr.dll")]
    [InlineData("/usr/share/dotnet/shared/Microsoft.NETCore.App/10.0.1/libcoreclr.so", "/usr/share/dotnet/shared/Microsoft.NETCore.App/10.0.1", "libcoreclr.so")]
    [InlineData("libcoreclr.so", null, "libcoreclr.so")]
    public void Splits_paths_recorded_on_any_operating_system(string recorded, string? expectedDirectory, string expectedFile)
    {
        Assert.Equal(expectedDirectory, DacLocator.DirectoryName(recorded));
        Assert.Equal(expectedFile, DacLocator.FileName(recorded));
    }

    [Theory]
    [InlineData(@"\\server\share\dotnet")]
    [InlineData("//server/share/dotnet")]
    [InlineData(@"\\?\UNC\server\share\dotnet")]
    [InlineData(@"\??\UNC\server\share\dotnet")]
    [InlineData(@"\\.\pipe\dotnet")]
    [InlineData("relative/dir")]
    [InlineData("")]
    public void Network_device_and_relative_paths_recorded_in_a_dump_are_not_local(string path)
    {
        Assert.False(DacLocator.IsLocalPath(path));
    }

    [Theory]
    [InlineData("/usr/share/dotnet/shared/Microsoft.NETCore.App/10.0.1/libcoreclr.so", "/usr/share/dotnet/shared")]
    [InlineData(@"C:\Program Files\dotnet\shared\Microsoft.NETCore.App\10.0.1\coreclr.dll", @"C:\Program Files\dotnet\shared")]
    [InlineData(@"C:\Windows\Microsoft.NET\Framework64\v4.0.30319\clr.dll", @"C:\Windows\Microsoft.NET")]
    [InlineData("/app/libcoreclr.so", null)]
    [InlineData("/srv/app/publish/libcoreclr.so", null)]
    public void Only_a_shared_runtime_installation_is_a_runtime_installation(string runtimePath, string? expected)
    {
        Assert.Equal(expected, DacLocator.RuntimeInstallationRoot(runtimePath));
    }

    [Theory]
    [InlineData("/usr/share/dotnet/shared/Microsoft.AspNetCore.App/10.0.1/Microsoft.AspNetCore.dll", true)]
    [InlineData("/usr/share/dotnet/shared/Microsoft.NETCore.App/10.0.1/System.Runtime.dll", true)]
    [InlineData("/usr/share/dotnet/shared/Contoso.Framework/1.0.0/Contoso.dll", false)]
    [InlineData("/usr/share/dotnet/shared/Microsoft.NETCore.App/10.0.1/plugins/App.dll", false)]
    [InlineData("/usr/share/dotnet/shared/Microsoft.NETCore.App/App.dll", false)]
    [InlineData("/usr/share/dotnet/shared-not/Microsoft.NETCore.App/10.0.1/App.dll", false)]
    [InlineData("/srv/app/App.dll", false)]
    [InlineData("/usr/share/dotnet/dotnet", true)]
    [InlineData("/usr/share/dotnet/host/fxr/10.0.1/libhostfxr.so", true)]
    [InlineData("/usr/share/dotnet/host/fxr/10.0.1/App.so", false)]
    [InlineData("/usr/share/dotnet/App.dll", false)]
    [InlineData("/usr/share/dotnet-app/dotnet", false)]
    [InlineData("/srv/app/libhostfxr.so", false)]
    public void Only_files_of_a_runtime_version_folder_and_of_the_host_are_runtime_files(string modulePath, bool expected)
    {
        Assert.Equal(expected, DacLocator.IsRuntimeFile(modulePath, "/usr/share/dotnet/shared"));
    }

    [Theory]
    [InlineData(@"C:\Windows\Microsoft.NET\Framework64\v4.0.30319\mscorlib.dll", true)]
    [InlineData(@"C:\Windows\Microsoft.NET\Framework\v4.0.30319\System.dll", true)]
    [InlineData(@"C:\Windows\Microsoft.NET\assembly\GAC_MSIL\Contoso.Billing\v4.0_1.0.0.0__0123456789abcdef\Contoso.Billing.dll", false)]
    [InlineData(@"C:\Windows\Microsoft.NET\Framework64\v4.0.30319\Temporary ASP.NET Files\root\1a2b3c4d\5e6f7a8b\assembly\dl3\0c1d2e3f\00a1b2c3_d4e5f601\Shop.dll", false)]
    public void Application_assemblies_in_a_net_framework_installation_are_not_runtime_files(string modulePath, bool expected)
    {
        Assert.Equal(expected, DacLocator.IsRuntimeFile(modulePath, @"C:\Windows\Microsoft.NET"));
    }

    [Fact]
    public void A_fully_qualified_path_on_this_machine_is_local()
    {
        Assert.True(DacLocator.IsLocalPath(_root));
    }

    [Theory]
    [InlineData(DumpOS.Windows, RuntimeKind.Framework, "mscordacwks.dll")]
    [InlineData(DumpOS.Windows, RuntimeKind.Core, "mscordaccore.dll")]
    [InlineData(DumpOS.Linux, RuntimeKind.Core, "libmscordaccore.so")]
    [InlineData(DumpOS.MacOS, RuntimeKind.Core, "libmscordaccore.dylib")]
    public void Knows_the_dac_file_name_of_each_platform(DumpOS os, RuntimeKind kind, string expected)
    {
        Assert.Equal(expected, DacLocator.DacFileName(os, kind));
    }

    private DacLocator Locator(params string[] installRoots) => new(installRoots, symbols: null, DumpOS.Linux, Architecture.X64, ReadIdentity);

    private DacLocator Locator(SymbolStore symbols) => LocatorOn(DumpOS.Linux, symbols);

    private DacLocator LocatorOn(DumpOS host, SymbolStore symbols) => new([], symbols, host, Architecture.X64, ReadIdentity);

    private SymbolStore Symbols(bool offline = false) =>
        new(new SymbolStoreOptions { CacheDirectory = Path.Combine(_root, "cache"), Servers = [Server], Offline = offline }, _server);

    private static DacRequest Request(string runtimePath, ModuleIdentity? identity = null) =>
        new(DumpOS.Linux, RuntimeKind.Core, runtimePath, identity ?? DumpedRuntime);

    private ModuleIdentity? ReadIdentity(string path) => _identities.GetValueOrDefault(path);

    private string Runtime(string relativeDirectory, ModuleIdentity identity, string runtimeFile = "libcoreclr.so", string dacFile = "libmscordaccore.so")
    {
        string directory = Path.Combine(_root, relativeDirectory);
        Directory.CreateDirectory(directory);
        string runtimePath = Path.Combine(directory, runtimeFile);
        File.WriteAllBytes(runtimePath, []);
        File.WriteAllBytes(Path.Combine(directory, dacFile), []);
        _identities[runtimePath] = identity;
        return directory;
    }
}
