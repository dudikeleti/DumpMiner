// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Runtime.InteropServices;
using DumpMiner.Dumps;
using DumpMiner.Symbols;
using DumpMiner.Tests.TestSupport;
using Microsoft.Diagnostics.Runtime;

namespace DumpMiner.Tests.Symbols;

public sealed class SymbolStoreFileLocatorTests : IDisposable
{
    private const string Installation = "/usr/share/dotnet/shared";
    private const string FrameworkModule = Installation + "/Microsoft.NETCore.App/10.0.1/Missing.dll";
    private static readonly Uri Server = new("https://symbols.example/");

    private readonly string _cache = Directory.CreateTempSubdirectory("dumpminer-locator-").FullName;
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

    private SymbolStoreFileLocator Locator()
    {
        var locator = new SymbolStoreFileLocator(_store, TestContext.Current.CancellationToken);
        locator.AllowServerLookupsUnder([Installation]);
        return locator;
    }
}
