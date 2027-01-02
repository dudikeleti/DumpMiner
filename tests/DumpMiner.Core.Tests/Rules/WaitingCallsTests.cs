// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using DumpMiner.Rules;

namespace DumpMiner.Tests.Rules;

public sealed class WaitingCallsTests
{
    private const string Start = "Async calls that wait are often normal, but the place to look first if the program hangs: ";

    [Fact]
    public void Nothing_is_said_when_no_call_waits() => Assert.Null(WaitingCalls.Sentence([]));

    [Fact]
    public void One_call_and_many_calls_read_right() =>
        Assert.Equal(
            $"{Start}1,200 of Shop.Mailer.ConnectAsync, each for a SemaphoreSlim; 1 of Shop.Outbox.RunAsync, for a channel.",
            WaitingCalls.Sentence([Group("Shop.Mailer.ConnectAsync", "a SemaphoreSlim", 1200), Group("Shop.Outbox.RunAsync", "a channel", 1)]));

    [Theory]
    [InlineData(1, "; and those of 1 more method.")]
    [InlineData(2, "; and those of 2 more methods.")]
    public void Three_methods_are_named_and_the_others_counted(int others, string end)
    {
        string? sentence = WaitingCalls.Sentence([.. Enumerable.Range(0, WaitingCalls.MaxMethods + others).Select(static i => Group($"Shop.Job{i}.RunAsync", "a channel", 2))]);

        Assert.Equal($"{Start}2 of Shop.Job0.RunAsync, each for a channel; 2 of Shop.Job1.RunAsync, each for a channel; 2 of Shop.Job2.RunAsync, each for a channel{end}", sentence);
    }

    // The calls of one method can wait for two things, and count as one method.
    [Fact]
    public void A_method_that_is_named_is_not_counted_among_the_others() =>
        Assert.EndsWith(
            "2 of Shop.Job2.RunAsync, each for a channel.",
            WaitingCalls.Sentence([.. Enumerable.Range(0, WaitingCalls.MaxMethods).Select(static i => Group($"Shop.Job{i}.RunAsync", "a channel", 2)), Group("Shop.Job0.RunAsync", "a socket", 1)]),
            StringComparison.Ordinal);

    private static WaitingCalls.Group Group(string method, string awaited, int calls) => new(method, new WaitingCalls.Awaited(awaited), calls);
}
