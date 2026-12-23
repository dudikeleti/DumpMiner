// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using DumpMiner.Analysis;

namespace DumpMiner.Tests.Analysis;

public sealed class SubjectTests
{
    [Theory]
    [InlineData("Shop.Notifier.OnShipped", "Shop.Notifier.OnShipped")]
    [InlineData("Shop.Notifier+<OnShipped>d__0.MoveNext", "Shop.Notifier.OnShipped")]
    [InlineData("Shop.Outer+Inner+<ReadAll>d__12.MoveNext", "Shop.Outer+Inner.ReadAll")]
    [InlineData("Shop.Cache<System.String>+<LoadAsync>d__4<System.Int32>.MoveNext", "Shop.Cache<System.String>.LoadAsync")]
    [InlineData("Shop.Notifier+<OnShipped>d__0.Dispose", "Shop.Notifier+<OnShipped>d__0.Dispose")]
    [InlineData("Shop.Notifier+<<Run>g__Local|0_0>d.MoveNext", "Shop.Notifier.<Run>g__Local|0_0")]
    [InlineData("Shop.Notifier+<>c+<<Run>b__0_0>d.MoveNext", "Shop.Notifier+<>c.<Run>b__0_0")]
    [InlineData("Shop.Notifier+<>c__DisplayClass1_0+<<Run>b__0>d<System.Collections.Generic.List+Enumerator<System.Int32>>.MoveNext", "Shop.Notifier+<>c__DisplayClass1_0.<Run>b__0")]
    [InlineData("Program+<>c+<<<Main>$>b__0_0>d.MoveNext", "Program+<>c.<<Main>$>b__0_0")]
    [InlineData("Shop.Feed+<System-IAsyncDisposable-DisposeAsync>d__3.MoveNext", "Shop.Feed.System.IAsyncDisposable.DisposeAsync")]
    [InlineData("Shop.Pump<Shop.Server+<RunAsync>d__4>.MoveNext", "Shop.Pump<Shop.Server+<RunAsync>d__4>.MoveNext")]
    public void Method_names_a_state_machine_by_the_method_it_was_generated_from(string frame, string expected)
    {
        Assert.Equal(expected, Subject.Method(frame).Id);
    }

    [Fact]
    public void Names_must_not_be_empty()
    {
        Assert.Throws<ArgumentNullException>(() => Subject.Type(null!));
        Assert.Throws<ArgumentException>(() => Subject.Method(""));
        Assert.Throws<ArgumentNullException>(() => Subject.Field(null!));
        Assert.Throws<ArgumentException>(() => Subject.Module(""));
    }
}
