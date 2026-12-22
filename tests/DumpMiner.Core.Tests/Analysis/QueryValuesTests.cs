// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Text;
using DumpMiner.Analysis;

namespace DumpMiner.Tests.Analysis;

/// <summary>How values of a heap compare, group and add up, and how long strings are read, without a dump.</summary>
public sealed class QueryValuesTests
{
    private const ulong Start = 0x1000;

    [Theory]
    [InlineData("Id = 5", 5, true)]
    [InlineData("Id = 5.0", 5, true)]
    [InlineData("Id != 5", 5, false)]
    [InlineData("Id < 5.5", 5, true)]
    [InlineData("Id > 4.999999999999999999999", 5, true)]
    [InlineData("Id = 0xFFFFFFFFFFFFFFFF", -1, false)]
    [InlineData("Id = 0xff", 255, true)]
    [InlineData("Id > 9223372036854775807", long.MaxValue, false)]
    [InlineData("Id >= 9223372036854775807", long.MaxValue, true)]
    [InlineData("Id > 100000000000000000000000000", long.MaxValue, false)]
    public void A_whole_number_compares_exactly(string condition, long value, bool matches) =>
        Assert.Equal(matches, Comparer(condition).Matches(HeapValue.Of(value)));

    [Theory]
    [InlineData("W = 0", -0.0, true)]
    [InlineData("W = 0.1", 0.1, true)]
    [InlineData("W < 1", double.NaN, false)]
    [InlineData("W != 1", double.NaN, true)]
    [InlineData("W > 1e300", double.PositiveInfinity, true)]
    public void A_floating_point_number_compares_as_in_the_program(string condition, double value, bool matches) =>
        Assert.Equal(matches, Comparer(condition).Matches(new HeapValue(ValueForm.Double, BitConverter.DoubleToUInt64Bits(value))));

    [Fact]
    public void A_single_is_compared_with_the_constant_as_a_single()
    {
        Assert.True(Comparer("V = 0.1").Matches(new HeapValue(ValueForm.Single, BitConverter.SingleToUInt32Bits(0.1f))));
    }

    [Fact]
    public void Null_equals_only_null_and_is_in_no_order()
    {
        Assert.True(Comparer("A = null").Matches(HeapValue.Null));
        Assert.False(Comparer("A = null").Matches(HeapValue.Of(0)));
        Assert.True(Comparer("A != null").Matches(HeapValue.Of(0)));
        Assert.False(Comparer("A != null").Matches(HeapValue.Null));
        Assert.True(Comparer("A != 5").Matches(HeapValue.Null));
        Assert.False(Comparer("A < 5").Matches(HeapValue.Null));
        Assert.False(Comparer("A >= 5").Matches(HeapValue.Null));
    }

    [Fact]
    public void An_unreadable_value_is_neither_a_match_nor_none()
    {
        Assert.Null(Comparer("A != 5").Matches(HeapValue.Unreadable));
        Assert.False(Comparer("A != 5").Matches(HeapValue.Absent));
    }

    [Theory]
    [InlineData("A = abc", ValueForm.Integer, "A is a whole number, and \"abc\" is not.")]
    [InlineData("A = 5", ValueForm.Boolean, "A is true or false, and 5 is not.")]
    [InlineData("A = 5", ValueForm.Text, "A is text, so what it is compared with must be text, in quotes: \"5\".")]
    [InlineData("A = 5", ValueForm.Guid, "A is a GUID, as")]
    [InlineData("A < 00000002-04d2-162e-0102-030405060708", ValueForm.Guid, "which has no order: use eq or ne")]
    [InlineData("A > b", ValueForm.Text, "which has no order")]
    [InlineData("A contains 5", ValueForm.Integer, "A is not text, so contains cannot look in it.")]
    [InlineData("A > yesterday", ValueForm.DateTime, "A is a time, as \"2026-03-01T10:00:00Z\", and \"yesterday\" is not.")]
    [InlineData("A = 5", ValueForm.Duration, "A is a duration, as")]
    [InlineData("A = Paid", ValueForm.Object, "compare one of its fields, or its address")]
    [InlineData("A = Paid", ValueForm.Struct, "compare one of its fields")]
    internal void A_constant_that_means_nothing_for_a_value_is_a_problem_to_report(string condition, ValueForm form, string problem)
    {
        QueryComparer comparer = Comparer(condition);

        Assert.False(comparer.Matches(HeapValue.Null));
        Assert.False(comparer.Matches(new HeapValue(form)));

        Assert.Contains(problem, comparer.Problem, StringComparison.Ordinal);
        Assert.False(comparer.Compared);
    }

    [Fact]
    public void A_constant_that_fits_one_of_the_values_is_no_problem()
    {
        QueryComparer comparer = Comparer("Key = 7");

        Assert.False(comparer.Matches(new HeapValue(ValueForm.Text)));
        Assert.True(comparer.Matches(HeapValue.Of(7)));

        Assert.True(comparer.Compared);
    }

    [Theory]
    [InlineData(100)]
    [InlineData((32 * 1024) - 2)]
    [InlineData((32 * 1024) - 1)]
    [InlineData(32 * 1024)]
    [InlineData((64 * 1024) - 3)]
    public void Text_is_found_wherever_the_parts_of_a_long_string_end(int at)
    {
        string text = new string('.', at) + "needle" + new string('.', 70_000);
        using var keys = new HeapText(Memory(text));

        Assert.True(keys.Contains(Start, text.Length, "needle", StringComparison.Ordinal));
        Assert.True(keys.Contains(Start, text.Length, "NEEDLE", StringComparison.OrdinalIgnoreCase));
        Assert.False(keys.Contains(Start, text.Length, "NEEDLE", StringComparison.Ordinal));
        Assert.False(keys.Contains(Start, text.Length, "needles", StringComparison.Ordinal));
    }

    [Fact]
    public void Text_is_compared_at_its_ends_and_not_past_them()
    {
        using var keys = new HeapText(Memory("abcd"));

        Assert.True(keys.StartsWith(Start, 4, "ab", StringComparison.Ordinal));
        Assert.True(keys.EndsWith(Start, 4, "cd", StringComparison.Ordinal));
        Assert.True(keys.EndsWith(Start, 4, "ABCD", StringComparison.OrdinalIgnoreCase));
        Assert.False(keys.EndsWith(Start, 4, "abcde", StringComparison.Ordinal));
        Assert.False(keys.Contains(Start, 4, "abcde", StringComparison.Ordinal));
        Assert.True(keys.Equals(Start, 4, "abcd", StringComparison.Ordinal));
        Assert.False(keys.Equals(Start, 4, "abc", StringComparison.Ordinal));
    }

    [Fact]
    public void Text_the_dump_lacks_is_not_known()
    {
        using var keys = new HeapText(Memory("abcd"));

        Assert.Null(keys.Contains(Start, 5_000, "x", StringComparison.Ordinal));
        Assert.Null(keys.Hash(Start, 5_000));
        Assert.Null(keys.StartsWith(Start + 0x10_0000, 4, "ab", StringComparison.Ordinal));
        // The next string is not mixed with what was read of the last.
        Assert.Equal(new HeapText(Memory("abcd")).Hash(Start, 4), keys.Hash(Start, 4));
    }

    [Fact]
    public void Groups_are_counted_ordered_and_cut_whatever_their_number()
    {
        // Past a page of groups, and with keys whose low bits are all the same.
        const int Keys = (1 << 21) + 5_000;
        using var table = new GroupTable(totals: true);
        for (int i = 0; i < Keys; i++)
        {
            table.Add(new ValueKey((UInt128)i << 40, 1), address: 0x1000 + (ulong)i, bytes: 24, HeapValue.Of(-i));
        }

        for (int i = 0; i < 3; i++)
        {
            table.Add(new ValueKey((UInt128)7 << 40, 1), address: 0x9000_0000, bytes: 1000, HeapValue.Of(1));
            table.Add(new ValueKey((UInt128)7 << 40, 2), address: 0x9000_0001, bytes: 1000, value: null);
        }

        Assert.Equal(Keys + 1, table.Count);
        Assert.Equal(2, table.Sort(minCount: 2, orderBy: null, descending: true));
        (GroupTable.Group first, ValueTotal total) = table[0];
        Assert.Equal((4, 3024, 0x1007UL), (first.Count, first.Bytes, first.Example));
        Assert.Equal(("-4", 4), (total.ToValue().Text, total.Count));
        (GroupTable.Group second, ValueTotal none) = table[1];
        Assert.Equal((3, 0x9000_0001UL, 0), (second.Count, second.Example, none.Count));
    }

    [Theory]
    [InlineData(HeapQueryOrder.Count, true, new ulong[] { 2, 1, 3 })]
    [InlineData(HeapQueryOrder.Count, false, new ulong[] { 1, 3, 2 })]
    [InlineData(HeapQueryOrder.Bytes, true, new ulong[] { 3, 1, 2 })]
    [InlineData(HeapQueryOrder.Sum, true, new ulong[] { 1, 2, 3 })]
    [InlineData(HeapQueryOrder.Sum, false, new ulong[] { 3, 2, 1 })]
    public void Groups_that_are_equal_stay_in_the_order_they_came(string orderBy, bool descending, ulong[] expected)
    {
        using var table = new GroupTable(totals: true);
        table.Add(new ValueKey(1, 0), address: 1, bytes: 50, HeapValue.Of(5));
        table.Add(new ValueKey(2, 0), address: 2, bytes: 10, HeapValue.Of(-1));
        table.Add(new ValueKey(3, 0), address: 3, bytes: 90, HeapValue.Of(-8));
        table.Add(new ValueKey(2, 0), address: 4, bytes: 10, HeapValue.Of(-1));

        int kept = table.Sort(minCount: 1, orderBy, descending);

        Assert.Equal(expected, Enumerable.Range(0, kept).Select(i => table[i].Group.Example));
    }

    [Fact]
    public void A_total_of_whole_numbers_and_decimals_is_exact()
    {
        ValueTotal whole = default;
        whole.Add(HeapValue.Of(long.MaxValue));
        whole.Add(HeapValue.Of(long.MaxValue));
        whole.Add(HeapValue.Of(-1));
        ValueTotal exact = default;
        for (int i = 0; i < 10; i++)
        {
            exact.Add(Of(0.1m));
        }

        Assert.Equal((QueryValueKind.Integer, "18446744073709551613"), (whole.ToValue().Kind, whole.ToValue().Text));
        Assert.Equal((QueryValueKind.Number, "1"), (exact.ToValue().Kind, exact.ToValue().Text));
        exact.Add(HeapValue.Of(3));
        Assert.Equal("4", exact.ToValue().Text);
        exact.Add(Of(decimal.MaxValue));
        Assert.Equal(double.Parse("79228162514264337593543950339", System.Globalization.CultureInfo.InvariantCulture), double.Parse(exact.ToValue().Text!, System.Globalization.CultureInfo.InvariantCulture));
    }

    [Fact]
    public void Numbers_that_are_equal_have_one_key_and_those_of_other_kinds_another()
    {
        using var keys = new ValueKeys(Memory(string.Empty));

        Assert.Equal(keys.Of(Of(12.5m)), keys.Of(Of(12.50m)));
        Assert.Equal(keys.Of(Double(0.0)), keys.Of(Double(-0.0)));
        Assert.Equal(keys.Of(Double(double.NaN)), keys.Of(Double(BitConverter.UInt64BitsToDouble(0x7FF8_0000_0000_0001))));
        Assert.NotEqual(keys.Of(HeapValue.Of(1)), keys.Of(HeapValue.Of(true)));
        Assert.NotEqual(keys.Of(HeapValue.Null), keys.Of(HeapValue.Of(0)));
        Assert.NotEqual(ValueKeys.Of([keys.Of(HeapValue.Of(1))!.Value, keys.Of(HeapValue.Of(2))!.Value]), ValueKeys.Of([keys.Of(HeapValue.Of(2))!.Value, keys.Of(HeapValue.Of(1))!.Value]));
    }

    [Fact]
    public void Values_order_as_numbers_whatever_their_sign()
    {
        ulong?[] orders = [.. new[] { double.NegativeInfinity, -2.5, -0.0, 0.5, 3, double.PositiveInfinity }.Select(static v => Double(v).ToOrder())];

        Assert.Equal(orders.Order(), orders);
        Assert.Equal(Double(0).ToOrder(), Double(-0.0).ToOrder());
        Assert.Null(Double(double.NaN).ToOrder());
        Assert.True(HeapValue.Of(-1).ToOrder() < HeapValue.Of(1).ToOrder());
    }

    private static QueryComparer Comparer(string condition) => new(HeapQueryCondition.Read(condition), new ValueKeys(Memory("text")));

    private static HeapValue Double(double value) => new(ValueForm.Double, BitConverter.DoubleToUInt64Bits(value));

    private static HeapValue Of(decimal value)
    {
        int[] bits = decimal.GetBits(value);
        return new HeapValue(ValueForm.Decimal, new UInt128(((ulong)(uint)bits[3] << 32) | (uint)bits[2], ((ulong)(uint)bits[1] << 32) | (uint)bits[0]));
    }

    // A string as the heap has it: its method table, its length and its characters.
    private static FakeMemory Memory(string text)
    {
        byte[] characters = Encoding.Unicode.GetBytes(text + "\0\0");
        var memory = new FakeMemory(Start, 16 + characters.Length + 8);
        byte[] words = new byte[(characters.Length + 4 + 7) / 8 * 8];
        BitConverter.TryWriteBytes(words, text.Length);
        characters.CopyTo(words, 4);
        for (int i = 0; i < words.Length; i += 8)
        {
            memory.Word(Start + 8 + (ulong)i, BitConverter.ToUInt64(words, i));
        }

        return memory;
    }
}
