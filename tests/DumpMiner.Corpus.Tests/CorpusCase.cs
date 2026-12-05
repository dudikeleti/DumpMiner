// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Text.Json.Nodes;
using DumpMiner.Dumps;
using Microsoft.Diagnostics.Runtime;

namespace DumpMiner.Tests.Corpus;

/// <summary>One generated corpus case: a dump and its labels.</summary>
public sealed class CorpusCase
{
    public const string EnvironmentVariable = "DUMPMINER_CORPUS";
    public const string NoCorpus = "(no corpus)";

    private CorpusCase(string directory, JsonObject labels)
    {
        Directory = directory;
        Labels = labels;
    }

    public string Directory { get; }

    public JsonObject Labels { get; }

    public string Id => Labels["case"]!.GetValue<string>();

    public string Scenario => Labels["scenario"]!["name"]!.GetValue<string>();

    public JsonObject Facts => Labels["facts"]!.AsObject();

    public int RuntimeMajorVersion => Version.Parse(Labels["runtime"]!["version"]!.GetValue<string>()).Major;

    public string DumpPath => Path.Combine(Directory, Labels["dump"]!["file"]!.GetValue<string>());

    public static string? CorpusDirectory => Environment.GetEnvironmentVariable(EnvironmentVariable) is { Length: > 0 } path ? path : null;

    /// <summary>Case IDs for xUnit theories; a single placeholder when no corpus is configured, so the theory is skipped rather than empty.</summary>
    public static TheoryData<string> Ids()
    {
        var data = new TheoryData<string>();
        if (CorpusDirectory is not { } root)
        {
            data.Add(NoCorpus);
            return data;
        }

        foreach (string labels in System.IO.Directory.EnumerateFiles(root, "labels.json", SearchOption.AllDirectories).Order(StringComparer.Ordinal))
        {
            data.Add(Path.GetFileName(Path.GetDirectoryName(labels)!));
        }

        return data;
    }

    public static CorpusCase Load(string id)
    {
        if (id == NoCorpus || CorpusDirectory is not { } root)
        {
            Assert.Skip($"No corpus: set {EnvironmentVariable} to a folder created by 'DumpMiner.Corpus generate'.");
            throw new InvalidOperationException("unreachable");
        }

        string directory = Path.Combine(root, id);
        var labels = JsonNode.Parse(File.ReadAllText(Path.Combine(directory, "labels.json")))!.AsObject();
        return new CorpusCase(directory, labels);
    }

    /// <summary>Opens the dump's single runtime with a DAC verified by build identity.</summary>
    public OpenDump Open()
    {
        var target = DataTarget.LoadDump(DumpPath);
        try
        {
            ClrInfo clr = Assert.Single(target.ClrVersions);
            var identity = new ModuleIdentity(Convert.ToHexString(clr.BuildId.AsSpan()), clr.IndexTimeStamp, clr.IndexFileSize);
            var os = OperatingSystem.IsWindows() ? DumpOS.Windows : OperatingSystem.IsMacOS() ? DumpOS.MacOS : DumpOS.Linux;
            var lookup = DacLocator.CreateDefault().Locate(new DacRequest(os, RuntimeKind.Core, clr.ModuleInfo.FileName, identity));
            ClrRuntime runtime = lookup.Dac?.Path is { } dac ? clr.CreateRuntime(dac, ignoreMismatch: true) : clr.CreateRuntime();
            return new OpenDump(target, runtime);
        }
        catch
        {
            target.Dispose();
            throw;
        }
    }

    public override string ToString() => Id;
}

public sealed class OpenDump(DataTarget target, ClrRuntime runtime) : IDisposable
{
    public ClrRuntime Runtime { get; } = runtime;

    public ClrHeap Heap => Runtime.Heap;

    public void Dispose()
    {
        Runtime.Dispose();
        target.Dispose();
    }

    /// <summary>Returns the managed thread with the given <see cref="Environment.CurrentManagedThreadId"/>.</summary>
    public ClrThread Thread(int managedThreadId) => Assert.Single(Runtime.Threads, t => t.ManagedThreadId == managedThreadId);

    /// <summary>Returns the full method names on a thread's stack, innermost first.</summary>
    public static IReadOnlyList<string> Frames(ClrThread thread) =>
        [.. thread.EnumerateStackTrace().Select(f => f.Method is { } m ? $"{m.Type.Name}.{m.Name}" : string.Empty).Where(n => n.Length > 0)];

    public IEnumerable<ClrObject> Objects(string typeName) =>
        Heap.EnumerateObjects().Where(o => o.IsValid && o.Type?.Name == typeName);
}
