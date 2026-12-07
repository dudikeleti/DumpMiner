// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using DumpMiner.Analysis;

namespace DumpMiner.Tests.Analysis;

public sealed class OwnerSignatureTests
{
    [Theory]
    [InlineData("System.String", "System.String")]
    [InlineData("Program+<>c", "Program+<>c")]
    [InlineData("Program+<>c__DisplayClass12_0", "Program+<>c__DisplayClass")]
    [InlineData("Shop.Cart+<Run>d__4", "Shop.Cart+<Run>d__")]
    [InlineData("Program+<>c.<>9", "Program+<>c.<>9")]
    [InlineData("Program+<>c.<>9__3_0", "Program+<>c.<>9__")]
    [InlineData("Shop.Cart+<Run>d__4.<item>5__2", "Shop.Cart+<Run>d__.<item>5__")]
    [InlineData("Shop.Cart+<Run>d__4.<>u__1", "Shop.Cart+<Run>d__.<>u__")]
    [InlineData("Shop.Cart.<Total>k__BackingField", "Shop.Cart.<Total>k__BackingField")]
    [InlineData("<>f__AnonymousType3<System.Int32, System.String>", "<>f__AnonymousType<System.Int32,System.String>")]
    [InlineData("Program+<<Main>$>g__Local|0_0", "Program+<<Main>$>g__Local")]
    [InlineData("<PrivateImplementationDetails>", "<PrivateImplementationDetails>")]
    [InlineData("System.Collections.Generic.Dictionary<System.String, System.Object>+Entry[]", "System.Collections.Generic.Dictionary<System.String,System.Object>+Entry[]")]
    [InlineData(
        "System.Runtime.CompilerServices.AsyncTaskMethodBuilder<System.Decimal>+AsyncStateMachineBox<Shop.Quotes+<GetQuoteAsync>d__6>",
        "System.Runtime.CompilerServices.AsyncTaskMethodBuilder<System.Decimal>+AsyncStateMachineBox<Shop.Quotes+<GetQuoteAsync>d__>")]
    [InlineData("System.Func<System.Threading.Tasks.Task<System.Decimal[]>, System.Decimal>", "System.Func<System.Threading.Tasks.Task<System.Decimal[]>,System.Decimal>")]
    [InlineData("System.String[,]", "System.String[,]")]
    [InlineData("System.Collections.Generic.List`1", "System.Collections.Generic.List")]
    [InlineData(
        "System.Collections.Generic.List`1[[System.String, mscorlib, Version=4.0.0.0, Culture=neutral, PublicKeyToken=b77a5c561934e089]]",
        "System.Collections.Generic.List<System.String>")]
    [InlineData(
        "System.Collections.Generic.Dictionary`2[[System.String, mscorlib],[System.Collections.Generic.List`1[[Shop.Item, Shop]], mscorlib]][]",
        "System.Collections.Generic.Dictionary<System.String,System.Collections.Generic.List<Shop.Item>>[]")]
    public void Normalizes_type_names(string name, string expected) => Assert.Equal(expected, OwnerSignature.NormalizeType(name));

    [Fact]
    public void Same_ownership_in_another_build_has_the_same_signature() =>
        Assert.Equal(
            OwnerSignature.Compute(RootKind.StaticField, "Shop.Cache.items", ["Shop.Cache+<>c__DisplayClass3_0", "System.Byte[]"]),
            OwnerSignature.Compute(RootKind.StaticField, "Shop.Cache.items", ["Shop.Cache+<>c__DisplayClass7_1", "System.Byte[]"]));

    [Fact]
    public void Root_names_lose_what_differs_between_builds()
    {
        Assert.Equal(
            OwnerSignature.Compute(RootKind.StaticField, "Shop.Cache+<>c.<>9__3_0", ["System.Func<System.Int32>"]),
            OwnerSignature.Compute(RootKind.StaticField, "Shop.Cache+<>c.<>9__7_1", ["System.Func<System.Int32>"]));
        Assert.Equal(
            OwnerSignature.Compute(RootKind.Handle, "strong handle to Shop.Cache+<>c__DisplayClass2_0", ["Shop.Cache+<>c__DisplayClass2_0"]),
            OwnerSignature.Compute(RootKind.Handle, "strong handle to Shop.Cache+<>c__DisplayClass5_0", ["Shop.Cache+<>c__DisplayClass5_0"]));
    }

    [Fact]
    public void Stack_roots_differ_only_by_thread()
    {
        string first = OwnerSignature.Compute(RootKind.Stack, "thread 1 (OS 0x10)", ["Shop.Order"]);
        Assert.Equal(first, OwnerSignature.Compute(RootKind.Stack, "thread 7 (OS 0x2a)", ["Shop.Order"]));
        Assert.NotEqual(first, OwnerSignature.Compute(RootKind.Multiple, string.Empty, ["Shop.Order"]));
    }

    [Theory]
    [InlineData("Shop.Cache+<>c__DisplayClass3_0", "System.Collections.Generic.Dictionary<System.String, System.Object>+Entry[]")]
    [InlineData("(unknown type)", "Shop.Node")]
    public void Names_normalized_once_hash_as_the_names_they_came_from(string first, string second) =>
        Assert.Equal(
            OwnerSignature.Compute(RootKind.StaticField, "Shop.Cache.items", [first, second]),
            OwnerSignature.ComputeNormalized(RootKind.StaticField, "Shop.Cache.items", [OwnerSignature.NormalizeType(first), OwnerSignature.NormalizeType(second)]));

    [Fact]
    public void A_linked_list_has_one_signature_at_any_length() =>
        Assert.Equal(
            OwnerSignature.Compute(RootKind.Handle, "strong handle to Shop.Node", ["Shop.Node", "Shop.Node", "System.String"]),
            OwnerSignature.Compute(RootKind.Handle, "strong handle to Shop.Node", ["Shop.Node", "System.String"]));

    [Fact]
    public void Root_name_type_and_order_matter()
    {
        string signature = OwnerSignature.Compute(RootKind.StaticField, "Shop.Cache.items", ["Shop.A", "Shop.B"]);
        Assert.Matches("^[0-9a-f]{16}$", signature);
        Assert.NotEqual(signature, OwnerSignature.Compute(RootKind.StaticField, "Shop.Cache.other", ["Shop.A", "Shop.B"]));
        Assert.NotEqual(signature, OwnerSignature.Compute(RootKind.Handle, "Shop.Cache.items", ["Shop.A", "Shop.B"]));
        Assert.NotEqual(signature, OwnerSignature.Compute(RootKind.ThreadStatic, "Shop.Cache.items", ["Shop.A", "Shop.B"]));
        Assert.NotEqual(signature, OwnerSignature.Compute(RootKind.StaticField, "Shop.Cache.items", ["Shop.B", "Shop.A"]));
        Assert.NotEqual(signature, OwnerSignature.Compute(RootKind.StaticField, "Shop.Cache.items", ["Shop.AShop.B"]));
    }

    [Fact]
    public void Path_signatures_ignore_addresses_and_fields()
    {
        var root = new PathRoot { Kind = RootKind.StaticField, Name = "Shop.Cache.items" };
        PathStep[] first = [new() { Address = "0x1000", Type = "Shop.A", Field = "x" }, new() { Address = "0x2000", Type = "Shop.B", Field = null }];
        PathStep[] second = [new() { Address = "0x5000", Type = "Shop.A", Field = "y" }, new() { Address = "0x6000", Type = "Shop.B", Field = "z" }];
        Assert.Equal(OwnerSignature.Compute(root, first), OwnerSignature.Compute(root, second));
        Assert.Equal(OwnerSignature.Compute(root, first), OwnerSignature.Compute(RootKind.StaticField, "Shop.Cache.items", ["Shop.A", "Shop.B"]));
    }
}
