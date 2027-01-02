// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using DumpMiner.Analysis;
using DumpMiner.Rules;

namespace DumpMiner.Tests.Rules;

public sealed class HeapFindingsTests
{
    private const long MiB = 1024 * 1024;

    [Theory]
    [InlineData(0, 16 * MiB)]
    [InlineData(100 * MiB, 16 * MiB)]
    [InlineData(160 * MiB, 16 * MiB)]
    [InlineData(1000 * MiB, 100 * MiB)]
    public void Significant_size_is_the_larger_of_the_minimum_and_the_share_of_the_live_heap(long liveBytes, long significant) =>
        Assert.Equal(significant, HeapFindings.SignificantBytes(liveBytes));

    [Fact]
    public void Ruled_out_messages_say_how_the_significant_size_was_chosen() =>
        Assert.Equal("the larger of 16.0 MiB and 10% of the live heap's 1000.0 MiB", HeapFindings.SignificantBytesReason(1000 * MiB));

    [Theory]
    [InlineData(50, 100, Severity.High)]
    [InlineData(49, 100, Severity.Medium)]
    public void Memory_of_half_the_live_heap_or_more_is_high_severity(long bytes, long liveBytes, Severity severity) =>
        Assert.Equal(severity, HeapFindings.SeverityOf(bytes, liveBytes));

    [Theory]
    [InlineData(0, "0 bytes")]
    [InlineData(1, "1 byte")]
    [InlineData(1023, "1,023 bytes")]
    [InlineData(1024, "1.0 KiB")]
    [InlineData(1023 * 1024, "1023.0 KiB")]
    [InlineData(MiB - 1, "1.0 MiB")]
    [InlineData(1024 * MiB - 1, "1.0 GiB")]
    [InlineData(64 * MiB, "64.0 MiB")]
    [InlineData(64_138_012, "61.2 MiB")]
    [InlineData(10L * 1024 * MiB, "10.0 GiB")]
    public void Sizes_are_written_in_binary_units(long bytes, string text) => Assert.Equal(text, HeapFindings.Bytes(bytes));

    [Theory]
    [InlineData(999, 1000, 99)]
    [InlineData(1000, 1000, 100)]
    [InlineData(1, 0, 0)]
    public void A_part_smaller_than_the_whole_never_reads_as_all_of_it(long part, long whole, double percent) =>
        Assert.Equal(percent, HeapFindings.Percent(part, whole));

    [Theory]
    [InlineData(0, 1000, 1, "0.0%")]
    [InlineData(1, 1_000_000, 1, "<0.1%")]
    [InlineData(1, 1000, 1, "0.1%")]
    [InlineData(0.29, 1, 1, "29.0%")]
    [InlineData(1199, 10_000, 1, "11.9%")]
    [InlineData(9999, 10_000, 1, "99.9%")]
    [InlineData(10_000, 10_000, 1, "100.0%")]
    [InlineData(0, 1000, 0, "0%")]
    [InlineData(9, 1000, 0, "<1%")]
    [InlineData(10, 1000, 0, "1%")]
    [InlineData(999, 1000, 0, "99%")]
    [InlineData(1000, 1000, 0, "100%")]
    public void A_share_never_reads_as_nothing_or_as_all_when_it_is_neither(double part, double whole, int decimals, string text) =>
        Assert.Equal(text, HeapFindings.Share(part, whole, decimals));

    [Theory]
    [InlineData("<Instance>k__BackingField", "Instance")]
    [InlineData("Instance@", "Instance")]
    [InlineData("init@12", "init@12")]
    [InlineData("@", "@")]
    [InlineData("_entries", "_entries")]
    [InlineData("<name>P", "name")]
    [InlineData("<>P", "<>P")]
    [InlineData("<>9__0_0", "<>9__0_0")]
    [InlineData("<count>5__2", "<count>5__2")]
    public void A_field_the_compiler_made_is_named_after_the_property_or_the_constructor_parameter(string field, string name) => Assert.Equal(name, HeapGraph.FieldName(field));

    [Fact]
    public void A_field_is_found_by_the_name_it_is_shown_with() => Assert.All(HeapGraph.StoredFieldNames("Status"), static stored => Assert.Equal("Status", HeapGraph.FieldName(stored)));

    [Theory]
    [InlineData(Confidence.High, 0, Confidence.High)]
    [InlineData(Confidence.Medium, 0, Confidence.Medium)]
    [InlineData(Confidence.High, 1, Confidence.Medium)]
    [InlineData(Confidence.Medium, 3, Confidence.Low)]
    [InlineData(Confidence.Low, 1, Confidence.Low)]
    public void Missing_stacks_lower_the_confidence_one_step(Confidence confidence, int unscannedStacks, Confidence expected) =>
        Assert.Equal(expected, HeapFindings.GivenStackGaps(confidence, unscannedStacks));

    [Theory]
    [InlineData("DumpMiner.Corpus.Scenarios.Pricing.PriceWidget", "PriceWidget")]
    [InlineData("System.Collections.Generic.Dictionary<System.String, DumpMiner.Corpus.Scenarios.Sessions.SessionState>", "Dictionary<System.String, DumpMiner.Corpus.Scenarios.Sessions.SessionState>")]
    [InlineData("Program", "Program")]
    public void Short_names_drop_the_namespace(string typeName, string shortName) => Assert.Equal(shortName, HeapFindings.ShortName(typeName));
}
