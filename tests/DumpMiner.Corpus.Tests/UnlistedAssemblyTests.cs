// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Runtime.InteropServices;
using DumpMiner.Analysis;
using DumpMiner.Dumps;
using Microsoft.Diagnostics.Runtime;

namespace DumpMiner.Tests.Corpus;

/// <summary>
/// The assemblies of a dump that does not list them. A macOS core lists Mach-O images only, and a heap dump lacks most of
/// the precompiled code of .NET's own assemblies. Linux dumps are read here as though they listed none either.
/// </summary>
public sealed class UnlistedAssemblyTests
{
    [Theory]
    [MemberData(nameof(CorpusCase.RuntimeAsyncIds), MemberType = typeof(CorpusCase))]
    public void The_runtimes_library_names_the_code_of_assemblies_the_dump_does_not_list(string id)
    {
        var corpusCase = CorpusCase.Load(id);
        using DumpSession session = DumpSession.Open(corpusCase.DumpPath, corpusCase.OpenOptions, TestContext.Current.CancellationToken);
        ClrRuntime runtime = session.Runtime!;
        IDataReader dump = session.Target.DataReader;
        Assert.SkipWhen(dump.TargetPlatform == OSPlatform.Windows, "A Windows dump lists every module.");
        HashSet<ulong> assemblies = [.. runtime.EnumerateModules().Select(static m => m.ImageBase)];
        var unlisted = new WithoutModules(dump, assemblies);

        ModuleInfo[] images = DumpModules.Images(unlisted, runtime);

        Assert.DoesNotContain(unlisted.EnumerateModules(), m => assemblies.Contains(m.ImageBase));
        Assert.Contains(images, static m => Path.GetFileName(m.FileName) == "System.Private.CoreLib.dll");
        // An assembly laid out as its file is holds no code that the runtime runs.
        HashSet<ulong> flat = [.. runtime.EnumerateModules().Where(static m => m.Layout == ModuleLayout.Flat).Select(static m => m.ImageBase)];
        Assert.Equal(DumpModules.Images(dump, runtime).Where(m => !flat.Contains(m.ImageBase)).Select(Build), images.Select(Build));

        Assert.True(session.Dac is not null, session.DacFailure);
        string dacPath = session.Summary.Runtimes.Single(r => r.RuntimeModulePath == runtime.ClrInfo.ModuleInfo.FileName).Dac!.Path;
        using DacProcess? dac = DacProcess.TryCreate(unlisted, images, flat, session.Files, dacPath, runtime.ClrInfo.ModuleInfo.ImageBase, corpusCase.OpenOptions.VerifyDacSignature, out string? failure);
        Assert.True(dac is not null, failure);
        ulong[] calls =
        [
            .. runtime.Threads.Where(static t => t.IsAlive).SelectMany(static t => ThreadWalk.Frames(t))
                .Where(static f => f.Kind == ClrStackFrameKind.ManagedMethod)
                .Concat(runtime.Heap.EnumerateObjects().Where(static o => o.IsException).SelectMany(static o => o.AsException()!.EnumerateExceptionStackTrace()))
                .Select(static f => f.InstructionPointer - 1)
                .Distinct(),
        ];
        Assert.NotEmpty(calls);
        Assert.Equal(calls.Select(ip => (ip, session.Dac.MethodAt(ip))), calls.Select(ip => (ip, dac.MethodAt(ip))));
        Assert.Contains(calls, ip => dac.MethodAt(ip)?.Name?.StartsWith("System.", StringComparison.Ordinal) == true);
    }

    private static (ulong Base, string? File, int TimeStamp, int FileSize) Build(ModuleInfo module) =>
        (module.ImageBase, Path.GetFileName(module.FileName), module.IndexTimeStamp, module.IndexFileSize);

    private sealed class WithoutModules(IDataReader dump, HashSet<ulong> bases) : IDataReader
    {
        public string DisplayName => dump.DisplayName;

        public bool IsThreadSafe => dump.IsThreadSafe;

        public OSPlatform TargetPlatform => dump.TargetPlatform;

        public Architecture Architecture => dump.Architecture;

        public int ProcessId => dump.ProcessId;

        public int PointerSize => dump.PointerSize;

        public IEnumerable<ModuleInfo> EnumerateModules() => dump.EnumerateModules().Where(m => !bases.Contains(m.ImageBase));

        public bool GetThreadContext(uint threadID, uint contextFlags, Span<byte> context) => dump.GetThreadContext(threadID, contextFlags, context);

        public void FlushCachedData() => dump.FlushCachedData();

        public int Read(ulong address, Span<byte> buffer) => dump.Read(address, buffer);

        public bool Read<T>(ulong address, out T value)
            where T : unmanaged => dump.Read(address, out value);

        public T Read<T>(ulong address)
            where T : unmanaged => dump.Read<T>(address);

        public bool ReadPointer(ulong address, out ulong value) => dump.ReadPointer(address, out value);

        public ulong ReadPointer(ulong address) => dump.ReadPointer(address);
    }
}
