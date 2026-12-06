// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using DumpMiner.Dumps;

namespace DumpMiner.Tests.Dumps;

public sealed class RuntimeVersionTests
{
    [Theory]
    [InlineData("/usr/share/dotnet/shared/Microsoft.NETCore.App/10.0.15/libcoreclr.so", "10.0.15")]
    [InlineData(@"C:\Program Files\dotnet\shared\Microsoft.NETCore.App\11.0.0\coreclr.dll", "11.0.0")]
    [InlineData("/home/u/.dotnet/shared/microsoft.netcore.app/11.0.0-rc.2.25502.107/libcoreclr.so", "11.0.0-rc.2.25502.107")]
    [InlineData("/app/libcoreclr.so", null)]
    [InlineData("/opt/app/publish/libcoreclr.so", null)]
    [InlineData("/usr/share/dotnet/shared/Microsoft.AspNetCore.App/10.0.15/libcoreclr.so", null)]
    [InlineData("/usr/share/dotnet/shared/Microsoft.NETCore.App/current/libcoreclr.so", null)]
    [InlineData("libcoreclr.so", null)]
    public void The_product_version_comes_from_the_shared_framework_folder(string path, string? expected)
    {
        Assert.Equal(expected, DumpSession.ProductVersion(path));
    }

    [Theory]
    [InlineData("11.0.26.53018 @Commit: 8e0f8ed2a9", "11.0.26.53018")]
    [InlineData("10.0.1526.53008", "10.0.1526.53008")]
    [InlineData("0.0.0.0 @Commit: x", null)]
    [InlineData("not-a-version @Commit: x", null)]
    [InlineData(null, null)]
    public void The_file_version_is_the_start_of_the_runtime_stamp(string? stamp, string? expected)
    {
        Assert.Equal(expected, RuntimeBuildStamp.FileVersion(stamp));
    }
}
