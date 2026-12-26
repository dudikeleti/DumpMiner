// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using DumpMiner.CrashContract;

namespace DumpMiner.Tests.CrashPrograms;

public sealed class FieldGettersTests
{
    private static readonly FieldGetters[] Builds = [new(CrashCatalog.Debug.Build), new(CrashCatalog.Release.Build)];

    [Theory]
    [InlineData("DumpMiner.CrashPrograms.Shapes.Order.Customer", "DumpMiner.CrashPrograms.Shapes.Order.get_Customer")]
    [InlineData("DumpMiner.CrashPrograms.Shapes.AccessShapes.StaticNode", "DumpMiner.CrashPrograms.Shapes.AccessShapes.get_StaticNode")]
    [InlineData("DumpMiner.CrashPrograms.Shapes.Order.Lines", "DumpMiner.CrashPrograms.Shapes.Order.get_Lines", "DumpMiner.CrashPrograms.Shapes.Order.get_View")]
    [InlineData("DumpMiner.CrashPrograms.Shapes.Repository<T>.CachedValue", "DumpMiner.CrashPrograms.Shapes.OrderRepository.get_Cached")]
    [InlineData("System.Collections.Generic.List<T>.Count", "System.Collections.Generic.List<T>.get_Count",
        "System.Collections.Generic.ICollection<T>.get_Count", "System.Collections.ICollection.get_Count", "System.Collections.Generic.IReadOnlyCollection<T>.get_Count")]
    [InlineData("DumpMiner.CrashPrograms.DocumentTitles.Report.Template", "DumpMiner.CrashPrograms.DocumentTitles.Report.get_Template",
        "DumpMiner.CrashPrograms.DocumentTitles.Document.get_Template", "DumpMiner.CrashPrograms.DocumentTitles.ITemplated.get_Template")]
    [InlineData("System.Collections.Generic.List<T>+Enumerator._current", "System.Collections.Generic.List<T>+Enumerator.get_Current")]
    [InlineData("System.Collections.Generic.KeyValuePair<TKey, TValue>.Value", "System.Collections.Generic.KeyValuePair<TKey, TValue>.get_Value")]
    public void A_property_that_only_reads_the_field_is_found_in_both_builds(string field, params string[] getters) =>
        Assert.All(Builds, build => Assert.Equal(getters, build.Of(field)));

    [Theory]
    [InlineData("DumpMiner.CrashPrograms.Shapes.Node.Next")]
    [InlineData("DumpMiner.CrashPrograms.Shapes.Node.NoSuchField")]
    [InlineData("No.Such.Type.Field")]
    [InlineData("System.Collections.Generic.List<T>._items")]
    public void A_field_that_no_property_only_reads_has_none(string field) => Assert.All(Builds, build => Assert.Empty(build.Of(field)));
}
