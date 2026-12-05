// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Buffers;
using System.Globalization;
using DumpMiner.Dumps;

namespace DumpMiner.Symbols;

/// <summary>
/// Identifies a file on a symbol server, following the Simple Symbol Query Protocol (SSQP) key conventions.
/// The key is also the file's path inside a symbol cache, so it is the same for every server and cache.
/// </summary>
/// <remarks>
/// Keys are built from module names recorded in a dump, which is untrusted input. A name that could escape
/// the cache directory or is not a plain file name is refused, see <see cref="TryNormalizeFileName"/>.
/// </remarks>
public sealed record SymbolKey
{
    private static readonly SearchValues<char> ForbiddenNameChars = SearchValues.Create("/\\:*?\"<>|");

    private SymbolKey(string fileName, string index)
    {
        FileName = fileName;
        Index = index;
    }

    /// <summary>Gets the lower-case file name.</summary>
    public string FileName { get; }

    /// <summary>Gets the lower-case index part of the key, for example <c>elf-buildid-coreclr-1a2b...</c>.</summary>
    public string Index { get; }

    /// <summary>Gets the relative path of the file on a server and in a cache: <c>file/index/file</c>.</summary>
    public string RelativePath => $"{FileName}/{Index}/{FileName}";

    /// <summary>
    /// Key of a PE file (Windows module or managed assembly) indexed by its own <c>TimeDateStamp</c> and
    /// <c>SizeOfImage</c>, or of a file archived under those values of another module.
    /// </summary>
    public static SymbolKey ForPE(string fileName, int timeStamp, int sizeOfImage) =>
        new(NormalizeFileName(fileName), string.Create(CultureInfo.InvariantCulture, $"{(uint)timeStamp:x8}{(uint)sizeOfImage:x}"));

    /// <summary>Key of an ELF file indexed by a GNU build ID.</summary>
    /// <param name="fileName">Name of the file to fetch.</param>
    /// <param name="buildId">The build ID.</param>
    /// <param name="ofRuntime">
    /// <see langword="true"/> when <paramref name="buildId"/> is the runtime's (libcoreclr) build ID and the file is
    /// one of the runtime's debugging libraries (DAC, DBI), which symbol servers index under the runtime.
    /// </param>
    public static SymbolKey ForElf(string fileName, ReadOnlySpan<byte> buildId, bool ofRuntime) =>
        ForUnix(fileName, "elf-buildid", buildId, ofRuntime);

    /// <summary>
    /// Key of a native library of <paramref name="os"/> indexed by a build ID: an ELF build ID on Linux, an LC_UUID on
    /// macOS. Returns <see langword="null"/> for Windows, whose files are indexed by PE stamp and size.
    /// </summary>
    /// <param name="os">Operating system the library is built for.</param>
    /// <param name="fileName">Name of the file to fetch.</param>
    /// <param name="buildId">The build ID.</param>
    /// <param name="ofRuntime">See <see cref="ForElf"/>.</param>
    public static SymbolKey? ForBuildId(DumpOS os, string fileName, ReadOnlySpan<byte> buildId, bool ofRuntime) => os switch
    {
        DumpOS.Linux => ForElf(fileName, buildId, ofRuntime),
        DumpOS.MacOS => ForMachO(fileName, buildId, ofRuntime),
        _ => null,
    };

    /// <summary>Key of a Mach-O file indexed by its LC_UUID; see <see cref="ForElf"/> for <paramref name="ofRuntime"/>.</summary>
    public static SymbolKey ForMachO(string fileName, ReadOnlySpan<byte> uuid, bool ofRuntime) =>
        ForUnix(fileName, "mach-uuid", uuid, ofRuntime);

    /// <summary>
    /// Returns the plain, lower-case file name of <paramref name="path"/> (a module path recorded in a dump,
    /// with either separator), or <see langword="null"/> when it is not usable as a file name in a cache.
    /// </summary>
    public static string? TryNormalizeFileName(string? path)
    {
        if (string.IsNullOrEmpty(path))
        {
            return null;
        }

        string name = DacLocator.FileName(path);
        if (name.Length is 0 or > 255 || name.EndsWith('.') || name.EndsWith(' ') || IsReservedOnWindows(name)
            || name.AsSpan().ContainsAny(ForbiddenNameChars) || name.AsSpan().ContainsAnyInRange('\0', '\u001F'))
        {
            return null;
        }

        return name.ToLowerInvariant();
    }

    /// <inheritdoc/>
    public override string ToString() => RelativePath;

    private static SymbolKey ForUnix(string fileName, string prefix, ReadOnlySpan<byte> id, bool ofRuntime)
    {
        if (id.IsEmpty)
        {
            throw new ArgumentException("The build ID is empty.", nameof(id));
        }

        string index = $"{prefix}-{(ofRuntime ? "coreclr-" : string.Empty)}{Convert.ToHexStringLower(id)}";
        return new SymbolKey(NormalizeFileName(fileName), index);
    }

    private static bool IsReservedOnWindows(string name)
    {
        ReadOnlySpan<char> stem = name.AsSpan(0, name.IndexOf('.') is >= 0 and var dot ? dot : name.Length);
        return stem.Equals("CON", StringComparison.OrdinalIgnoreCase) || stem.Equals("PRN", StringComparison.OrdinalIgnoreCase)
            || stem.Equals("AUX", StringComparison.OrdinalIgnoreCase) || stem.Equals("NUL", StringComparison.OrdinalIgnoreCase)
            || (stem.Length == 4 && (stem.StartsWith("COM", StringComparison.OrdinalIgnoreCase) || stem.StartsWith("LPT", StringComparison.OrdinalIgnoreCase)) && char.IsAsciiDigit(stem[3]));
    }

    private static string NormalizeFileName(string fileName) =>
        TryNormalizeFileName(fileName) ?? throw new ArgumentException($"'{fileName}' is not a valid symbol file name.", nameof(fileName));
}
