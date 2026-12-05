// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using Microsoft.Diagnostics.Runtime;

namespace DumpMiner.Dumps;

/// <summary>An open dump and the first .NET runtime in it that could be opened, kept open for analysis.</summary>
public sealed class DumpSession : IDisposable
{
    private readonly List<IDisposable> _owned;

    private DumpSession(DumpSummary summary, ClrRuntime? runtime, List<IDisposable> owned)
    {
        Summary = summary;
        Runtime = runtime;
        _owned = owned;
    }

    /// <summary>What the dump contains, including why runtimes could not be opened.</summary>
    public DumpSummary Summary { get; }

    /// <summary>The first runtime that could be opened; <see langword="null"/> when none could.</summary>
    public ClrRuntime? Runtime { get; }

    /// <summary>Opens the dump at <paramref name="dumpPath"/> and its runtimes.</summary>
    /// <exception cref="FileNotFoundException">The dump does not exist.</exception>
    /// <exception cref="InvalidDataException">The file is not a dump ClrMD can read, or it is damaged.</exception>
    /// <exception cref="OperationCanceledException"><paramref name="cancellationToken"/> was cancelled.</exception>
    public static DumpSession Open(string dumpPath, DumpOpenOptions? options = null, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrEmpty(dumpPath);
        options ??= new DumpOpenOptions();
        string fullPath = Path.GetFullPath(dumpPath);
        if (!File.Exists(fullPath))
        {
            throw new FileNotFoundException("The dump file does not exist.", fullPath);
        }

        // Disposed in reverse order, so the runtime goes before the data target it reads from.
        List<IDisposable> owned = [];
        try
        {
            var target = DataTarget.LoadDump(fullPath, CreateTargetOptions(options));
            owned.Add(target);
            DumpOS os = ToDumpOS(target.DataReader.TargetPlatform);
            var locator = options.DacLocator ?? DacLocator.CreateDefault();

            var runtimes = new List<RuntimeSummary>();
            ClrRuntime? kept = null;
            foreach (ClrInfo clr in target.ClrVersions)
            {
                cancellationToken.ThrowIfCancellationRequested();
                (RuntimeSummary summary, ClrRuntime? runtime) = OpenRuntime(clr, os, options, locator, cancellationToken);
                runtimes.Add(summary);
                if (kept is null && runtime is not null)
                {
                    kept = runtime;
                    owned.Add(runtime);
                }
                else
                {
                    runtime?.Dispose();
                }
            }

            return new DumpSession(new DumpSummary(fullPath, os, target.DataReader.Architecture.ToString(), runtimes), kept, owned);
        }
        catch (Exception ex) when (ex is BadImageFormatException or EndOfStreamException)
        {
            DisposeAll(owned);
            throw new InvalidDataException($"The dump is damaged: {ex.Message}", ex);
        }
        catch
        {
            DisposeAll(owned);
            throw;
        }
    }

    /// <inheritdoc/>
    public void Dispose() => DisposeAll(_owned);

    private static DataTargetOptions CreateTargetOptions(DumpOpenOptions options) => new() { VerifyDacOnWindows = options.VerifyDacSignature };

    private static (RuntimeSummary Summary, ClrRuntime? Runtime) OpenRuntime(ClrInfo clr, DumpOS os, DumpOpenOptions options, DacLocator locator, CancellationToken cancellationToken)
    {
        RuntimeKind kind = clr.Flavor == ClrFlavor.Desktop ? RuntimeKind.Framework : RuntimeKind.Core;
        string? version = clr.Version is { Major: > 0 } v ? v.ToString() : null;
        string modulePath = clr.ModuleInfo.FileName;

        DacCandidate? dac;
        IReadOnlyList<string> notes;
        if (options.DacPath is not null)
        {
            dac = new DacCandidate(Path.GetFullPath(options.DacPath), DacSource.UserSpecified, Verified: false);
            notes = ["Using the DAC given by the user."];
        }
        else
        {
            var identity = new ModuleIdentity(
                clr.BuildId.IsDefaultOrEmpty ? null : Convert.ToHexString(clr.BuildId.AsSpan()),
                clr.IndexTimeStamp,
                clr.IndexFileSize);
            var lookup = locator.Locate(new DacRequest(os, kind, modulePath, identity));
            dac = lookup.Dac;
            notes = lookup.Notes;
        }

        ClrRuntime? runtime = null;
        try
        {
            // A located DAC has already been verified by build identity. ClrMD's own version check is skipped
            // because it compares against the runtime version, which ClrMD 4.2 reads as 0.0 from Linux dumps.
            runtime = dac?.Path is { } dacPath
                ? clr.CreateRuntime(dacPath, ignoreMismatch: true)
                : clr.CreateRuntime();
            dac ??= new DacCandidate(null, DacSource.ClrMD, Verified: false);

            ulong heapBytes = 0;
            foreach (var segment in runtime.Heap.Segments)
            {
                cancellationToken.ThrowIfCancellationRequested();
                heapBytes += segment.Length;
            }

            var summary = new RuntimeSummary(kind, version, modulePath, dac, notes, runtime.Threads.Length, heapBytes, runtime.Heap.IsServer, Error: null);
            ClrRuntime opened = runtime;
            runtime = null;
            return (summary, opened);
        }
        catch (Exception ex) when (ex is ClrDiagnosticsException or FileNotFoundException or InvalidDataException or InvalidOperationException)
        {
            return (new RuntimeSummary(kind, version, modulePath, dac, notes, null, null, null, ex.Message), null);
        }
        finally
        {
            // Still set only when the runtime is not handed to the caller.
            runtime?.Dispose();
        }
    }

    private static void DisposeAll(List<IDisposable> owned)
    {
        for (int i = owned.Count - 1; i >= 0; i--)
        {
            owned[i].Dispose();
        }

        owned.Clear();
    }

    private static DumpOS ToDumpOS(System.Runtime.InteropServices.OSPlatform platform) =>
        platform == System.Runtime.InteropServices.OSPlatform.Windows ? DumpOS.Windows
        : platform == System.Runtime.InteropServices.OSPlatform.OSX ? DumpOS.MacOS
        : DumpOS.Linux;
}
