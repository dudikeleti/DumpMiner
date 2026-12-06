// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using DumpMiner.Analysis;

namespace DumpMiner.Tests.Analysis;

public sealed class HeapCutTests
{
    [Theory]
    [InlineData("root:Shop.Cache.Entries", HeapCutKind.Root, "Shop.Cache.Entries")]
    [InlineData("root:strong handle to Shop.Session", HeapCutKind.Root, "strong handle to Shop.Session")]
    [InlineData("field:Shop.Widget._image", HeapCutKind.Field, "Shop.Widget._image")]
    [InlineData("field:System.EventHandler<System.String>._target", HeapCutKind.Field, "System.EventHandler<System.String>._target")]
    [InlineData("field:Shop.Widget.<Image>k__BackingField", HeapCutKind.Field, "Shop.Widget.<Image>k__BackingField")]
    [InlineData("field:Shop.Page+<>c__DisplayClass0_0.<>4__this", HeapCutKind.Field, "Shop.Page+<>c__DisplayClass0_0.<>4__this")]
    [InlineData("owner:0123456789abcdef", HeapCutKind.Owner, "0123456789abcdef")]
    public void Reads_each_kind_and_writes_it_back(string text, HeapCutKind kind, string target)
    {
        Assert.True(HeapCut.TryParse(text, out HeapCut? cut, out string? error), error);
        Assert.Equal(new HeapCut(kind, target), cut);
        Assert.Equal(text, cut.ToString());
    }

    [Theory]
    [InlineData("Shop.Cache.Entries")]
    [InlineData("root:")]
    [InlineData("field:Widget")]
    [InlineData("field:.x")]
    [InlineData("field:Shop.Widget.")]
    [InlineData("field:System.Collections.Generic.List<System.String>")]
    [InlineData("field:Shop.Widget.a,b")]
    [InlineData("owner:0123456789ABCDEF")]
    [InlineData("owner:0123")]
    public void Refuses_what_names_nothing(string text)
    {
        Assert.False(HeapCut.TryParse(text, out HeapCut? cut, out string? error));
        Assert.Null(cut);
        Assert.Contains(text, error, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("Shop.Widget._image", "Shop.Widget", "_image")]
    [InlineData("System.EventHandler<System.String>._target", "System.EventHandler<System.String>", "_target")]
    [InlineData("Shop.Box<Shop.Item>.<Value>k__BackingField", "Shop.Box<Shop.Item>", "<Value>k__BackingField")]
    [InlineData("Shop.Page+<>c__DisplayClass0_0.<>4__this", "Shop.Page+<>c__DisplayClass0_0", "<>4__this")]
    public void A_field_cut_splits_at_the_last_dot_outside_angle_brackets(string target, string type, string field)
    {
        Assert.True(HeapCut.TryParse("field:" + target, out HeapCut? cut, out string? error), error);
        Assert.Equal((type, field), cut.FieldParts);
    }
}
