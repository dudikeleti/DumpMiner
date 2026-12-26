// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using DumpMiner.Analysis;
using DumpMiner.Dumps;
using Microsoft.Diagnostics.Runtime;

namespace DumpMiner.Tests.Corpus;

/// <summary>The names that DumpMiner gives types itself, on dumps in which the runtime's library names each.</summary>
public sealed class MetadataNamesTests
{
    public static TheoryData<string> Cases => CorpusCase.Ids();

    [Theory]
    [MemberData(nameof(Cases))]
    public void A_type_gets_the_name_that_the_runtime_gives_it(string id)
    {
        CorpusCase corpusCase = CorpusCase.Load(id);
        using var session = DumpSession.Open(corpusCase.DumpPath, corpusCase.OpenOptions, TestContext.Current.CancellationToken);
        // The runtime itself makes the types of a runtime-async method's continuations: no metadata has them, and they have no token.
        ClrType[] types =
        [
            .. session.Runtime!.Heap.EnumerateObjects(carefully: true).Select(static o => o.Type).OfType<ClrType>().DistinctBy(static t => t.MethodTable)
                .Where(static t => t is { Name: not null, IsFree: false, Module: { IsDynamic: false } } && (t.IsArray || (t.MetadataToken & 0xffffff) != 0)),
        ];

        (string? Runtime, string? Own)[] other = [.. types.Select(static t => (Runtime: t.DisplayName, Own: MetadataNames.WithoutLibrary(t))).Where(static n => n.Runtime != n.Own)];
        Assert.True(other.Length == 0, $"{other.Length} of {types.Length} types have another name:\n{string.Join('\n', other.Take(20))}");
        Assert.Contains(types, static t => t.Name!.Contains('<', StringComparison.Ordinal));
    }

    [Theory]
    [MemberData(nameof(Cases))]
    public void The_classes_that_the_compiler_makes_for_lambdas_are_told_without_their_names(string id)
    {
        CorpusCase corpusCase = CorpusCase.Load(id);
        using var session = DumpSession.Open(corpusCase.DumpPath, corpusCase.OpenOptions, TestContext.Current.CancellationToken);
        // A closure can be a struct too, for a local function, but no delegate or thread runs on such a one.
        ClrType[] types =
        [
            .. session.Runtime!.EnumerateModules().Where(static m => !m.IsDynamic).SelectMany(static m => m.EnumerateTypeDefToMethodTableMap())
                .Select(t => session.Runtime.GetTypeByMethodTable(t.MethodTable)).OfType<ClrType>().Where(static t => t is { Name: not null, IsValueType: false }),
        ];
        ILookup<LambdaClass, ClrType> byName = types.ToLookup(static t => ClrClosures.IsClosure(t) ? LambdaClass.Capturing : ClrClosures.IsShared(t) ? LambdaClass.Shared : LambdaClass.None);

        // The class of an outer block has the variables that an inner lambda uses, and only a constructor.
        var metadata = new TokenLookup(session, session.Runtime);
        bool HasLambdas(ClrType type) => metadata.Reader(type.Module!)!.GetTypeDefinition((TypeDefinitionHandle)MetadataTokens.EntityHandle(type.MetadataToken)).GetMethods().Count > 1;
        Assert.All(byName[LambdaClass.Capturing], t => Assert.Equal(HasLambdas(t) ? LambdaClass.Capturing : LambdaClass.Variables, MetadataNames.LambdaClassOf(t)));
        Assert.All(byName[LambdaClass.Shared], static t => Assert.Equal(LambdaClass.Shared, MetadataNames.LambdaClassOf(t)));
        Assert.NotEmpty(byName[LambdaClass.Capturing]);
        Assert.NotEmpty(byName[LambdaClass.Shared]);

        // A program can write a class with methods that looks the same, as System.Uri+UriInfo does.
        string[] taken = [.. byName[LambdaClass.None].Where(static t => MetadataNames.LambdaClassOf(t) is LambdaClass.Capturing or LambdaClass.Shared).Select(static t => t.Name!)];
        Assert.True(taken.Length * 1000 <= types.Length, $"{taken.Length} of {types.Length} types are taken for a class of lambdas: {string.Join(", ", taken)}");
    }
}
