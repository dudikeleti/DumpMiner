// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using DumpMiner.Analysis;
using DumpMiner.Dumps;
using DumpMiner.Symbols;
using Microsoft.Diagnostics.Runtime;

namespace DumpMiner.Tests.Corpus;

/// <summary>
/// The two descriptors that .NET 11's runtime async gives a method that returns a task, told apart in every dump of a
/// program that ran on it by the runtime's flags, against the methods' metadata, the modules' maps and the methods' IL.
/// </summary>
public sealed class RuntimeAsyncMethodsTests
{
    private const string NightSort = "DumpMiner.Corpus.Scenarios.Parcels.NightSort.";

    public static TheoryData<string> Cases => CorpusCase.RuntimeAsyncIds();

    // A method that its metadata marks as async (0x2000) and that returns a task has its own code in the async form, so
    // the descriptor its module maps the definition to, which callers know, is the wrapper; every other one is not. The
    // code of the async form of a method that is not async comes from the method's own IL: its map says so.
    [Theory]
    [MemberData(nameof(Cases))]
    public void A_wrapper_is_the_descriptor_of_an_async_method_that_its_module_maps_it_to(string id)
    {
        var corpusCase = CorpusCase.Load(id);
        using DumpSession session = Open(corpusCase);
        RuntimeAsyncMethods methods = Assert.IsType<RuntimeAsyncMethods>(session.AsyncMethods);
        DacProcess dac = Assert.IsType<DacProcess>(session.Dac);
        HashSet<ulong> seen = [];
        int wrappers = 0;
        int forms = 0;
        int compiledForms = 0;
        foreach (ClrModule module in session.Runtime!.EnumerateModules().Where(static m => !m.IsDynamic))
        {
            using MetadataReaderProvider? provider = new ModuleSources(session, module).Metadata()?.Provider;
            if (provider?.GetMetadataReader() is not { } metadata)
            {
                continue;
            }

            // A type's methods include the ones it inherits, whose tokens are those of the module that declares them.
            foreach (ClrMethod method in module.EnumerateTypeDefToMethodTableMap()
                .Select(t => session.Runtime.GetTypeByMethodTable(t.MethodTable)).OfType<ClrType>().SelectMany(static t => t.Methods)
                .Select(m => session.Runtime.GetMethodByHandle(m.MethodDesc)).OfType<ClrMethod>().Where(m => m.Type.Module?.Address == module.Address))
            {
                if (!seen.Add(method.MethodDesc) || MetadataTokens.EntityHandle(method.MetadataToken) is not { Kind: HandleKind.MethodDefinition, IsNil: false } handle)
                {
                    continue;
                }

                string name = $"{method.Type.DisplayName}.{method.Name} ({method.MethodDesc:x})";
                bool isAsync = ((int)metadata.GetMethodDefinition((MethodDefinitionHandle)handle).ImplAttributes & 0x2000) != 0;
                bool wrapper = methods.IsWrapper(method.MethodDesc);
                bool form = methods.IsFormOfOtherMethod(method.MethodDesc);
                if (dac.MethodDescOf(module.Address, (uint)method.MetadataToken, method.Type.MethodTable) is not 0 and var mapped)
                {
                    Assert.True(!wrapper || (isAsync && mapped == method.MethodDesc), $"{name} is no wrapper: async {isAsync}, mapped {mapped:x}.");
                    Assert.True(!form || (!isAsync && mapped != method.MethodDesc), $"{name} is no async form of a method that is not async: async {isAsync}, mapped {mapped:x}.");
                    // Such a method that returns no task, such as a helper of the runtime's own, has one descriptor.
                    Assert.True(wrapper || !isAsync || mapped != method.MethodDesc || method.Type.Methods.Count(m => m.MetadataToken == method.MetadataToken) == 1, $"{name} is a wrapper.");
                }

                wrappers += wrapper ? 1 : 0;
                forms += form ? 1 : 0;
                if (form && method.CompilationType != MethodCompilationType.None && !method.ILOffsetMap.IsDefaultOrEmpty && MethodBodyReader.Read(session, method).IL is { } il)
                {
                    HashSet<int> starts = [.. il.Instructions.Select(static i => i.Offset)];
                    Assert.All(method.ILOffsetMap.Where(static e => e.ILOffset >= 0), e => Assert.True(starts.Contains(e.ILOffset), $"{name} maps to {e.ILOffset}, which is no instruction of its IL."));
                    compiledForms++;
                }
            }
        }

        // .NET's core library has methods that return a task and are not async, so every program has some of their forms. The
        // only async method that async-void-crash runs returns no task: whether it has a wrapper depends on the types .NET loads.
        Assert.True(forms > 0, $"{id} has no async form of a method that is not async.");
        Assert.True(wrappers > 0 || corpusCase.Scenario == "async-void-crash", $"{id} has no wrapper.");
        Assert.True(compiledForms > 0 || corpusCase.Scenario != "async-forwarded-calls", $"{id} has no compiled async form of a method that is not async.");
    }

    // A thread sleeps in ScanAsync, which SortAsync awaits through CountAsync, which is not async and returns ScanAsync's
    // task. Runtime async calls each in its async form, and only the outermost through its wrapper; with state machines,
    // the method that starts each is on the stack too.
    [Theory]
    [InlineData("async-forwarded-calls.net10.0", false)]
    [InlineData("async-forwarded-calls.net11.0", false)]
    [InlineData("async-forwarded-calls.net11.0-runtime-async", true)]
    public void Each_frame_of_a_method_s_own_code_stands_at_its_line_and_the_wrapper_at_none(string id, bool runtimeAsync)
    {
        var corpusCase = CorpusCase.Load(id);
        using DumpSession session = Open(corpusCase);
        StackReport report = StackReport.Read(session, corpusCase.Facts["sleepingThread"]!.GetValue<int>(), new StackOptions { Top = 0 }, TestContext.Current.CancellationToken);
        ThreadFrame[] frames = [.. report.Frames!.Items.Where(static f => f.Name.StartsWith(NightSort, StringComparison.Ordinal) || f.Name.Contains(".NightSort+<", StringComparison.Ordinal))];

        ThreadFrame[] wrappers = [.. frames.Where(static f => f.IlOffsetNote is IlOffsetNote.AsyncWrapper)];
        ThreadFrame[] own = [.. frames.Except(wrappers)];
        Assert.All(own, static f => Assert.True(f.IlOffset is not null, $"{f.Name}: {f.IlOffsetNote}."));
        if (!runtimeAsync)
        {
            Assert.Empty(wrappers);
            Assert.Contains(own, static f => f.Name == NightSort + "CountAsync" && Line(f).Contains("CountAsync(int belt) => ScanAsync(belt);", StringComparison.Ordinal));
            return;
        }

        Assert.Equal(["ScanAsync", "CountAsync", "SortAsync", "SortAsync"], frames.Select(static f => f.Name[NightSort.Length..]));
        Assert.Collection(
            own.Select(Line),
            static line => Assert.Contains("Thread.Sleep(", line, StringComparison.Ordinal),
            static line => Assert.Contains("CountAsync(int belt) => ScanAsync(belt);", line, StringComparison.Ordinal),
            static line => Assert.Contains("await CountAsync(belt)", line, StringComparison.Ordinal));
        ThreadFrame wrapper = Assert.Single(wrappers);
        Assert.Same(frames[^1], wrapper);
        Assert.Equal((null, null, SourceNote.NoIlOffset), (wrapper.IlOffset, wrapper.Source, wrapper.SourceNote));

        // Two descriptors of one method; only the one that runs its IL maps to it.
        ThreadFrame sort = frames[^2];
        Assert.NotEqual(sort.Method!.MethodDesc, wrapper.Method!.MethodDesc);
        Assert.Equal(sort.Method.Signature, wrapper.Method.Signature);
        MethodReport wraps = MethodReport.Read(session, Convert.ToUInt64(wrapper.Method.MethodDesc, 16));
        Assert.NotEmpty(wraps.Code);
        Assert.Empty(wraps.ILToNative);
        Assert.StartsWith("This code is the wrapper that the runtime writes around an async method", wraps.ILToNativeNote, StringComparison.Ordinal);
        MethodReport runs = MethodReport.Read(session, Convert.ToUInt64(sort.Method.MethodDesc, 16));
        Assert.Null(runs.ILToNativeNote);

        if (report.VariablesNote is null)
        {
            Assert.Equal((null, FrameVariablesNote.AsyncWrapper), (wrapper.Locals, wrapper.VariablesNote));
            Assert.Null(sort.VariablesNote);
            Assert.Equal("3", Assert.Single(sort.Arguments!, static a => a.Name == "belts").Value);
            Assert.Equal("1", Assert.Single(sort.Locals!, static l => l.Name == "belt").Value);
        }
    }

    private static string Line(ThreadFrame frame) => frame.Source is { } source ? File.ReadLines(RepositoryFiles.SourceOf(source.File)).ElementAt(source.Line - 1) : $"{frame.Name}: {frame.SourceNote}";

    private static DumpSession Open(CorpusCase corpusCase) =>
        DumpSession.Open(corpusCase.DumpPath, corpusCase.OpenOptions with { Symbols = new SymbolStoreOptions { Offline = true } }, TestContext.Current.CancellationToken);
}
