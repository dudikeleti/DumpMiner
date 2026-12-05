// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Collections.Immutable;
using System.Runtime.InteropServices;
using DumpMiner.Dumps;
using Microsoft.Diagnostics.Runtime;

namespace DumpMiner.Symbols;

/// <summary>
/// Serves ClrMD's file requests from a <see cref="SymbolStore"/>. ClrMD asks for module images when a dump lacks
/// their pages (for example metadata of assemblies in heap dumps); without this locator it downloads them from
/// Microsoft's server on its own, unverified and regardless of offline mode.
/// </summary>
/// <remarks>
/// Only files of the dumped runtimes' installations, and the runtime's libraries indexed under its build ID, are
/// requested from symbol servers. Every other module comes from this machine or the cache, so the names of the
/// application's own files never leave the machine.
/// </remarks>
internal sealed class SymbolStoreFileLocator(SymbolStore store, CancellationToken cancellationToken) : IFileLocator
{
    private const string NotRuntimeFile =
        "it is not in a runtime version folder of a .NET installation recorded in the dump, and only those files are requested, so that the names of the application's own files stay on this machine.";

    private readonly Lock _notesLock = new();
    private readonly List<string> _notes = [];
    private volatile string[] _runtimeInstallations = [];

    /// <summary>Gets what each lookup so far fetched or refused.</summary>
    public IReadOnlyList<string> Notes
    {
        get
        {
            lock (_notesLock)
            {
                return [.. _notes];
            }
        }
    }

    /// <summary>
    /// Sets the installation folders of the dumped runtimes. Files in their runtime version folders may be requested
    /// from symbol servers; see <see cref="DacLocator.IsRuntimeFile"/>.
    /// </summary>
    /// <param name="runtimeInstallations">Folders as recorded in the dump; see <see cref="DacLocator.RuntimeInstallationRoot"/>.</param>
    public void AllowServerLookupsUnder(IEnumerable<string> runtimeInstallations) => _runtimeInstallations = [.. runtimeInstallations];

    public string? FindPEImage(string fileName, int buildTimeStamp, int imageSize, bool checkProperties)
    {
        // ClrMD asks with a zero stamp and size for modules that are not PE files; no server indexes those.
        if (buildTimeStamp == 0 || imageSize == 0)
        {
            return null;
        }

        var expected = new ModuleIdentity(null, buildTimeStamp, imageSize);
        SymbolFileCheck sameBuild = SymbolFileChecks.Module(ModuleFormat.PE, build: expected);
        if (DacLocator.IsLocalPath(fileName) && sameBuild(fileName) is null)
        {
            return fileName;
        }

        if (SymbolKey.TryNormalizeFileName(fileName) is null)
        {
            return null;
        }

        var key = SymbolKey.ForPE(fileName, buildTimeStamp, imageSize);
        SymbolFileCheck check = checkProperties ? sameBuild : SymbolFileChecks.Module(ModuleFormat.PE);
        return _runtimeInstallations.Any(root => DacLocator.IsRuntimeFile(fileName, root))
            ? Record(store.Fetch(key, check, cancellationToken))
            : Record(store.FetchCached(key, check, NotRuntimeFile));
    }

    public string? FindPEImage(string fileName, SymbolProperties archivedUnder, ImmutableArray<byte> buildIdOrUUID, OSPlatform originalPlatform, bool checkProperties)
    {
        bool ofRuntime = archivedUnder == SymbolProperties.Coreclr;
        if (buildIdOrUUID.IsDefaultOrEmpty || SymbolKey.TryNormalizeFileName(fileName) is null
            || SymbolKey.ForBuildId(DumpOS.From(originalPlatform), fileName, buildIdOrUUID.AsSpan(), ofRuntime) is not { } key)
        {
            return null;
        }

        ModuleIdentity? own = ofRuntime ? null : new ModuleIdentity(Convert.ToHexString(buildIdOrUUID.AsSpan()), 0, 0);
        SymbolFileCheck check = SymbolFileChecks.Module(DumpOS.Current.NativeModuleFormat, RuntimeInformation.ProcessArchitecture, own);

        // A runtime library is indexed under the runtime's build ID, so its key reveals nothing about the application.
        return ofRuntime
            ? Record(store.Fetch(key, check, cancellationToken))
            : Record(store.FetchCached(key, check, NotRuntimeFile));
    }

    private string? Record(SymbolFetchResult result)
    {
        lock (_notesLock)
        {
            _notes.AddRange(result.Notes);
        }

        return result.Path;
    }
}
