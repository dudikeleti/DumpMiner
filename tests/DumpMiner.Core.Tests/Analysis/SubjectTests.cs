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
    [InlineData("Shop.Notifier+<<Run>g__Local|0_0>d.MoveNext", "Shop.Notifier+<<Run>g__Local|0_0>d.MoveNext")]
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
