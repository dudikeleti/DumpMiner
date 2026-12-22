// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Diagnostics;
using System.Text;

namespace DumpMiner.Dumps;

/// <summary>
/// Reads the version stamp that every .NET runtime binary (coreclr, DAC, DBI) embeds, for example
/// <c>10.0.1526.53008 @Commit: 8e0f8ed2...</c>. Binaries of one runtime build carry the same stamp, so it can tie a
/// DAC to a runtime when only the runtime's build identity is known.
/// </summary>
internal static class RuntimeBuildStamp
{
    private const int MaxLength = 200;
    private const int ChunkSize = 1 << 16;

    /// <summary>Gets the marker that precedes the stamp.</summary>
    public static ReadOnlySpan<byte> Marker => "@(#)Version "u8;

    /// <summary>Returns the first stamp in <paramref name="data"/>, or <see langword="null"/>.</summary>
    public static string? TryFind(ReadOnlySpan<byte> data)
    {
        int start;
        while ((start = data.IndexOf(Marker)) >= 0)
        {
            data = data[(start + Marker.Length)..];
            int end = data.IndexOfAnyExceptInRange((byte)' ', (byte)'~');
            if (end is > 0 and <= MaxLength && data[end] == 0)
            {
                return Encoding.ASCII.GetString(data[..end]);
            }
        }

        return null;
    }

    /// <summary>The file version a stamp starts with, such as <c>10.0.1526.53008</c>, or <see langword="null"/>.</summary>
    public static string? FileVersion(string? stamp) =>
        stamp?.Split(' ', 2)[0] is { } version && Version.TryParse(version, out Version? parsed) && parsed.Major > 0 ? version : null;

    /// <summary>Returns the stamp of the binary at <paramref name="path"/>, or <see langword="null"/>.</summary>
    public static string? TryRead(string path)
    {
        try
        {
            using var stream = File.OpenRead(path);
            var buffer = new byte[ChunkSize + Marker.Length + MaxLength];
            int carried = 0;
            int read;
            while ((read = stream.Read(buffer, carried, buffer.Length - carried)) > 0)
            {
                int length = carried + read;
                if (TryFind(buffer.AsSpan(0, length)) is { } stamp)
                {
                    return stamp;
                }

                // Keep the tail so a stamp that spans two chunks is still found.
                carried = Math.Min(length, Marker.Length + MaxLength);
                buffer.AsSpan(length - carried, carried).CopyTo(buffer);
            }

            // A binary built for Windows keeps the stamp in its version resource, with commas: 11,0,126,57004 @Commit: ...
            string? resource = FileVersionInfo.GetVersionInfo(path).FileVersion;
            return resource?.Split(" @", 2) is [var version, var commit] ? $"{version.Replace(", ", ".").Replace(',', '.')} @{commit}" : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }
}
