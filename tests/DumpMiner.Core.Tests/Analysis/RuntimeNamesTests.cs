// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using DumpMiner.Analysis;

namespace DumpMiner.Tests.Analysis;

public sealed class RuntimeNamesTests
{
    [Theory]
    [InlineData("Shop.Cart.Add(System.String, Int32)", "Shop.Cart.Add")]
    [InlineData("Shop.Cart..ctor()", "Shop.Cart..ctor")]
    [InlineData("Shop.Cart", "Shop.Cart")]
    [InlineData("Shop.Cache`1[[System.Int32, System.Private.CoreLib]].Load(System.String)", "Shop.Cache<System.Int32>.Load")]
    [InlineData("Shop.Map`2[[System.Int32, System.Private.CoreLib],[Shop.Item, Shop]].Load()", "Shop.Map<System.Int32, Shop.Item>.Load")]
    [InlineData("Shop.Cache`1[[Shop.Map`2[[System.Byte[,], System.Private.CoreLib],[Shop.Item, Shop]], Shop]].Load()", "Shop.Cache<Shop.Map<System.Byte[,], Shop.Item>>.Load")]
    [InlineData("Shop.Cache`1+Entry[[System.Int32, System.Private.CoreLib]].Touch()", "Shop.Cache<System.Int32>+Entry.Touch")]
    [InlineData("Shop.Outer`1+Inner`2[[A, x],[B, x],[C, x]].Run()", "Shop.Outer<A>+Inner<B, C>.Run")]
    [InlineData("Shop.Cart+<>c__DisplayClass3_0.<Add>b__0(Int32)", "Shop.Cart+<>c__DisplayClass3_0.<Add>b__0")]
    [InlineData("Shop.Cart+<LoadAsync>d__4.MoveNext()", "Shop.Cart+<LoadAsync>d__4.MoveNext")]
    [InlineData("Shop.Finder.Find[[System.__Canon, System.Private.CoreLib]](System.String)", "Shop.Finder.Find[[System.__Canon, System.Private.CoreLib]]")]
    [InlineData("Shop.Cache`1[[System.Int32, System.Private.CoreLib]].Find[[Shop.Item, Shop]]()", "Shop.Cache<System.Int32>.Find[[Shop.Item, Shop]]")]
    [InlineData("Shop.Cart.System.IDisposable.Dispose()", "Shop.Cart.System.IDisposable.Dispose")]
    [InlineData("Shop.Box`1[[Shop.Item, Shop]].Shop.ISource<TItem>.Get(Int16)", "Shop.Box<Shop.Item>.Shop.ISource<TItem>.Get")]
    [InlineData("Shop.Cache`1.Load()", "Shop.Cache`1.Load")]
    [InlineData("Shop.Cache`1[[System.Int32, System.Private.Co", "Shop.Cache<System.Int32>")]
    public void A_method_is_named_as_ClrMD_names_it(string signature, string name) => Assert.Equal(name, RuntimeNames.Method(signature));

    [Theory]
    [InlineData("Shop.Table<Shop.Pool<Shop.Item[]>+Entry[], Shop>System.Object, System.Private.CoreLib", true)]
    [InlineData("Shop.Table<Shop.Pool<Shop.Item[]>+Entry[], Shop>+NodeSystem.Object, System.Private.CoreLib", true)]
    [InlineData("Shop.Table<Shop.Pool<Shop.Item[]>+Entry[], System.Object>+Node", false)]
    [InlineData("Shop.Cache<System.Byte[,], System.Int32>[,]", false)]
    [InlineData("Shop.Cart+<>c__DisplayClass3_0<System.Byte[]>[]", false)]
    [InlineData("Shop.Cart+<LoadAsync>d__4<System.Byte[]>", false)]
    [InlineData("Shop.Cart", false)]
    public void A_name_in_which_ClrMD_lost_its_place_is_told(string name, bool misread) => Assert.Equal(misread, RuntimeNames.IsMisread(name));
}
