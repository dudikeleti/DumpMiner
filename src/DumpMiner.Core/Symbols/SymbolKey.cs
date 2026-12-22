// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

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

    /// <summary>
    /// Key in the cache of a PE file's build for one system, the machine of its header, when a symbol server keeps the
    /// build for another under the key that both have (<see cref="ForPE(string, int, int)"/>).
    /// </summary>
    internal static SymbolKey ForPE(string fileName, int timeStamp, int sizeOfImage, ushort machine)
    {
        SymbolKey shared = ForPE(fileName, timeStamp, sizeOfImage);
        return new(shared.FileName, string.Create(CultureInfo.InvariantCulture, $"{shared.Index}-{machine:x4}"));
    }

    /// <summary>Key of a portable PDB, indexed by the GUID of its ID, as the module's debug directory records it.</summary>
    public static SymbolKey ForPortablePdb(string fileName, Guid id) =>
        new(NormalizeFileName(fileName), string.Create(CultureInfo.InvariantCulture, $"{id:N}ffffffff"));

    /// <summary>
    /// Key of a Windows PDB, indexed by the GUID and the age that the module's debug directory records for it, as
    /// Microsoft's symbol servers index them.
    /// </summary>
    public static SymbolKey ForPdb(string fileName, Guid id, uint age) =>
        new(NormalizeFileName(fileName), string.Create(CultureInfo.InvariantCulture, $"{id:N}{age:x}"));

    /// <summary>
    /// Key of the separate debug file of an ELF module, which keeps the symbol table and debug information stripped from
    /// the module's file, indexed by the module's GNU build ID: <c>_.debug/elf-buildid-sym-1a2b.../_.debug</c>.
    /// </summary>
    public static SymbolKey ForElfDebugFile(ReadOnlySpan<byte> buildId) =>
        buildId.IsEmpty
            ? throw new ArgumentException("The build ID is empty.", nameof(buildId))
            : new SymbolKey("_.debug", $"elf-buildid-sym-{Convert.ToHexStringLower(buildId)}");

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
        return PortableFileName.IsValid(name) ? name.ToLowerInvariant() : null;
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

    private static string NormalizeFileName(string fileName) =>
        TryNormalizeFileName(fileName) ?? throw new ArgumentException($"'{fileName}' is not a valid symbol file name.", nameof(fileName));
}
