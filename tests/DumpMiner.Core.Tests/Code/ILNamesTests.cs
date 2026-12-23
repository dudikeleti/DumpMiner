// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using DumpMiner.Analysis;

namespace DumpMiner.Tests.Code;

public sealed class ILNamesTests
{
    [Theory]
    [InlineData("_customer", "_customer")]
    [InlineData("Größe2", "Größe2")]
    [InlineData("Cache.Entry<System.String, System.Int32[]>", "Cache.Entry<System.String, System.Int32[]>")]
    [InlineData("unit price", "unit_0020price")]
    [InlineData("the lock table is wrong, and-these are\nhealthy", "the_0020lock_0020table_0020is_0020wrong_002C_0020and_002Dthese_0020are_000Ahealthy")]
    public void A_name_in_an_expression_has_no_words_apart(string name, string written) => Assert.Equal(written, ILNames.Identifier(name));
}
