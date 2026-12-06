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
        "Shop.Cache<System.String>.LoadAsync")]
    [InlineData(
        "System.Runtime.CompilerServices.AsyncTaskMethodBuilder<System.Threading.Tasks.VoidTaskResult>+AsyncStateMachineBox<Shop.Program+<>c+<<Main>b__0_0>d>",
        "Shop.Program+<>c+<<Main>b__0_0>d.MoveNext")]
    public void A_state_machine_box_names_its_async_method(string boxType, string method) =>
        Assert.Equal(method, ClrTasks.AsyncMethod(boxType));

    [Theory]
    [InlineData("System.Threading.Tasks.Task<System.Decimal>")]
    [InlineData("System.Threading.Tasks.Task+DelayPromise")]
    [InlineData("Shop.Orders+<CountAsync>d__0")]
    public void Other_types_name_no_async_method(string type) => Assert.Null(ClrTasks.AsyncMethod(type));
}
