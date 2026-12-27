// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Collections.Immutable;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using DumpMiner.Analysis;

namespace DumpMiner.Tests.Code;

public sealed class ILNamesTests
{
    [Theory]
    [InlineData("_customer", "_customer")]
    [InlineData("Größe2", "Größe2")]
    [InlineData("Cache.Entry<System.String, System.Int32[]>", "Cache.Entry<System.String, System.Int32[]>")]
    [InlineData("Grid<System.Int32[,,], System.String>", "Grid<System.Int32[,,], System.String>")]
    [InlineData("Customer[,]", "Customer[,]")]
    [InlineData("unit price", "unit_0020price")]
    [InlineData("the lock table is wrong, and-these are\nhealthy", "the_0020lock_0020table_0020is_0020wrong_002C_0020and_002Dthese_0020are_000Ahealthy")]
    public void A_name_in_an_expression_has_no_words_apart(string name, string written) => Assert.Equal(written, ILNames.Identifier(name));

    [Fact]
    public void A_type_the_metadata_lacks_is_named_by_its_token()
    {
        var builder = new MetadataBuilder();
        builder.AddModule(0, builder.GetOrAddString("Probe.dll"), builder.GetOrAddGuid(Guid.Empty), default, default);
        var image = new BlobBuilder();
        new MetadataRootBuilder(builder).Serialize(image, 0, 0);
        using MetadataReaderProvider provider = MetadataReaderProvider.FromMetadataImage(ImmutableArray.Create(image.ToArray()));

        Assert.Equal("0x01000001", new ILNames(provider.GetMetadataReader(), 0).Type(MetadataTokens.TypeReferenceHandle(1)));
    }
}
