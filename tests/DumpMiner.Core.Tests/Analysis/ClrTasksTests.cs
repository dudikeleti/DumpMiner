// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using DumpMiner.Analysis;

namespace DumpMiner.Tests.Analysis;

public sealed class ClrTasksTests
{
    [Theory]
    [InlineData(
        "System.Runtime.CompilerServices.AsyncTaskMethodBuilder<System.Threading.Tasks.VoidTaskResult>+AsyncStateMachineBox<Shop.Mail.ReceiptMailer+<SendReceiptAsync>d__3>",
        "Shop.Mail.ReceiptMailer.SendReceiptAsync")]
    [InlineData(
        "System.Runtime.CompilerServices.AsyncTaskMethodBuilder<System.Decimal>+AsyncStateMachineBox<Shop.Quotes.QuoteClient+<GetQuoteAsync>d__6>",
        "Shop.Quotes.QuoteClient.GetQuoteAsync")]
    [InlineData(
        "System.Runtime.CompilerServices.AsyncTaskMethodBuilder<System.Int32>+DebugFinalizableAsyncStateMachineBox<Shop.Orders+<CountAsync>d__0>",
        "Shop.Orders.CountAsync")]
    [InlineData(
        "System.Runtime.CompilerServices.AsyncTaskMethodBuilder<System.String>+AsyncStateMachineBox<Shop.Cache<System.String>+<LoadAsync>d__4<System.Int32>>",
        "Shop.Cache.LoadAsync")]
    [InlineData(
        "System.Runtime.CompilerServices.AsyncTaskMethodBuilder<System.Threading.Tasks.VoidTaskResult>+AsyncStateMachineBox<Shop.Program+<>c+<<Main>b__0_0>d>",
        "Shop.Program+<>c.<Main>b__0_0")]
    public void A_state_machine_box_names_its_async_method(string boxType, string method) =>
        Assert.Equal(method, ClrTasks.AsyncMethod(boxType));

    [Theory]
    [InlineData("Shop.Cart", "Shop.Cart")]
    [InlineData("Shop.Cache<System.String>", "Shop.Cache")]
    [InlineData("Shop.Cache<System.Collections.Generic.List<System.String>, System.Int32>", "Shop.Cache")]
    [InlineData("Shop.Cache<System.String>+Entry", "Shop.Cache+Entry")]
    [InlineData("Shop.Cache<System.String>+Entry<System.Int32>+<LoadAsync>d__4<System.Byte>", "Shop.Cache+Entry+<LoadAsync>d__4")]
    [InlineData("Shop.Cart+<>c", "Shop.Cart+<>c")]
    [InlineData("Shop.Cart+<>c__DisplayClass4_0", "Shop.Cart+<>c__DisplayClass4_0")]
    [InlineData("Shop.Cart+<>c__DisplayClass4_0<System.String>", "Shop.Cart+<>c__DisplayClass4_0")]
    [InlineData("Shop.Cache<Shop.Program+<>c>+<>c+<<Main>b__0_0>d", "Shop.Cache+<>c+<<Main>b__0_0>d")]
    [InlineData("Shop.Feed+<Shop-IFeed<System-Int32>-ReadAsync>d__3<System.String>", "Shop.Feed+<Shop-IFeed<System-Int32>-ReadAsync>d__3")]
    [InlineData("<Shop>", "<Shop>")]
    [InlineData("Shop>", "Shop>")]
    [InlineData("Shop.Cache<System.String", "Shop.Cache")]
    [InlineData("", "")]
    public void A_type_is_named_without_type_arguments(string type, string expected) =>
        Assert.Equal(expected, ClrTasks.WithoutTypeArguments(type));

    [Theory]
    [InlineData("System.Threading.Tasks.Task<System.Decimal>")]
    [InlineData("System.Threading.Tasks.Task+DelayPromise")]
    [InlineData("Shop.Orders+<CountAsync>d__0")]
    public void Other_types_name_no_async_method(string type) => Assert.Null(ClrTasks.AsyncMethod(type));
}
