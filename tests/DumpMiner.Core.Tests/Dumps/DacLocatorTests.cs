// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using DumpMiner.Dumps;

namespace DumpMiner.Tests.Dumps;

public sealed class DacLocatorTests : IDisposable
{
    private static readonly ModuleIdentity DumpedRuntime = new("AAAA", 0, 0);
    private static readonly ModuleIdentity OtherRuntime = new("BBBB", 0, 0);

    private readonly string _root = Directory.CreateTempSubdirectory("dumpminer-tests-").FullName;
    private readonly Dictionary<string, ModuleIdentity> _identities = new(StringComparer.Ordinal);

    public void Dispose() => Directory.Delete(_root, recursive: true);

    [Fact]
    public void Uses_the_recorded_runtime_directory_when_it_holds_the_same_build()
    {
        string directory = Runtime("recorded", DumpedRuntime);

        var lookup = Locator().Locate(Request(Path.Combine(directory, "libcoreclr.so")));

        Assert.Equal(new DacCandidate(Path.Combine(directory, "libmscordaccore.so"), DacSource.RuntimeDirectory, Verified: true), lookup.Dac);
    }

    [Fact]
    public void Falls_back_to_an_installed_runtime_with_the_same_build()
    {
        string recorded = Runtime("recorded", OtherRuntime);
        Runtime(Path.Combine("install", "shared", "Microsoft.NETCore.App", "10.0.1"), OtherRuntime);
        string match = Runtime(Path.Combine("install", "shared", "Microsoft.NETCore.App", "10.0.2"), DumpedRuntime);

        var lookup = Locator(Path.Combine(_root, "install")).Locate(Request(Path.Combine(recorded, "libcoreclr.so")));

        Assert.Equal(new DacCandidate(Path.Combine(match, "libmscordaccore.so"), DacSource.InstalledRuntime, Verified: true), lookup.Dac);
        Assert.Contains(lookup.Notes, n => n.Contains("Skipped", StringComparison.Ordinal) && n.Contains(recorded, StringComparison.Ordinal));
    }

    [Fact]
    public void Finds_nothing_when_no_local_build_matches()
    {
        Runtime(Path.Combine("install", "shared", "Microsoft.NETCore.App", "10.0.1"), OtherRuntime);

        var lookup = Locator(Path.Combine(_root, "install")).Locate(Request("/does/not/exist/libcoreclr.so"));

        Assert.Null(lookup.Dac);
        Assert.Contains("No runtime build on this machine matches the dump.", lookup.Notes);
    }

    [Fact]
    public void Ignores_a_directory_without_a_dac()
    {
        string directory = Runtime("recorded", DumpedRuntime);
        File.Delete(Path.Combine(directory, "libmscordaccore.so"));

        Assert.Null(Locator().Locate(Request(Path.Combine(directory, "libcoreclr.so"))).Dac);
    }

    [Fact]
    public void Refuses_a_dump_from_another_operating_system()
    {
        var request = new DacRequest(DumpOS.Windows, RuntimeKind.Core, @"C:\Program Files\dotnet\shared\Microsoft.NETCore.App\10.0.1\coreclr.dll", DumpedRuntime);

        var lookup = Locator().Locate(request);

        Assert.Null(lookup.Dac);
        Assert.Contains(lookup.Notes, n => n.Contains("cannot be loaded on Linux", StringComparison.Ordinal));
    }

    [Fact]
    public void Refuses_to_guess_when_the_dump_has_no_build_identity()
    {
        string directory = Runtime("recorded", DumpedRuntime);

        var lookup = Locator().Locate(Request(Path.Combine(directory, "libcoreclr.so"), new ModuleIdentity(null, 0, 0)));

        Assert.Null(lookup.Dac);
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
    [InlineData(DumpOS.Windows, RuntimeKind.Framework, "mscordacwks.dll")]
    [InlineData(DumpOS.Windows, RuntimeKind.Core, "mscordaccore.dll")]
    [InlineData(DumpOS.Linux, RuntimeKind.Core, "libmscordaccore.so")]
    [InlineData(DumpOS.MacOS, RuntimeKind.Core, "libmscordaccore.dylib")]
    public void Knows_the_dac_file_name_of_each_platform(DumpOS os, RuntimeKind kind, string expected)
    {
        Assert.Equal(expected, DacLocator.DacFileName(os, kind));
    }

    private DacLocator Locator(params string[] installRoots) => new(installRoots, DumpOS.Linux, ReadIdentity);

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
