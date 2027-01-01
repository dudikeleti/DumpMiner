// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using DumpMiner.Dumps;
using Microsoft.Diagnostics.Runtime;

namespace DumpMiner.Tests.Corpus;

/// <summary>The types of a module by their tokens, against the list that the runtime's library gives of them.</summary>
public sealed class ModuleTypesTests
{
    public static TheoryData<string> Cases => [.. CorpusCase.IdsOf("deadlock"), .. CorpusCase.IdsOf("dictionary-cache")];

    [Theory]
    [MemberData(nameof(Cases))]
    public void Each_type_has_the_method_table_that_its_module_lists(string id)
    {
        CorpusCase corpusCase = CorpusCase.Load(id);
        using var session = DumpSession.Open(corpusCase.DumpPath, corpusCase.OpenOptions, TestContext.Current.CancellationToken);
        ClrModule[] modules = [.. session.Runtime!.EnumerateModules()];
        Assert.Contains(modules, static m => m.EnumerateTypeDefToMethodTableMap().Any());
        Assert.All(modules, static m => Assert.All(m.EnumerateTypeDefToMethodTableMap().Concat(m.EnumerateTypeRefToMethodTableMap()), t => Assert.Equal(t.MethodTable, ModuleTypes.MethodTableOf(m, t.Token))));
        Assert.Equal(0u, ModuleTypes.MethodTableOf(session.Runtime.BaseClassLibrary, 0x02FFFFFF));
    }

    [Theory]
    [MemberData(nameof(Cases))]
    public void A_type_is_found_where_the_dump_lacks_the_one_before_it(string id)
    {
        CorpusCase corpusCase = CorpusCase.Load(id);
        Assert.SkipUnless(OperatingSystem.IsLinux(), "Memory is taken out of a Linux dump only.");
        CancellationToken cancellationToken = TestContext.Current.CancellationToken;
        using var whole = DumpSession.Open(corpusCase.DumpPath, corpusCase.OpenOptions, cancellationToken);
        ClrModule library = whole.Runtime!.BaseClassLibrary;
        (ulong MethodTable, int Token)[] types = [.. library.EnumerateTypeDefToMethodTableMap()];
        (ulong MethodTable, int Token) missing = types[types.Length / 2];
        string copy = Path.Combine(Directory.CreateTempSubdirectory("dumpminer-types-").FullName, "dump.dmp");
        try
        {
            File.Copy(corpusCase.DumpPath, copy);
            DumpMemory.Hide(copy, [(missing.MethodTable, missing.MethodTable + sizeof(ulong))]);
            using var lacking = DumpSession.Open(copy, corpusCase.OpenOptions, cancellationToken);
            ClrModule left = lacking.Runtime!.BaseClassLibrary;

            // The runtime's library ends its list there; the types behind it are read one by one.
            Assert.Equal(types.Where(t => t != missing), left.EnumerateTypeDefToMethodTableMap());
            Assert.All(types, t => Assert.Equal(t == missing ? 0 : t.MethodTable, ModuleTypes.MethodTableOf(left, t.Token)));
        }
        finally
        {
            Directory.Delete(Path.GetDirectoryName(copy)!, recursive: true);
        }
    }
}
