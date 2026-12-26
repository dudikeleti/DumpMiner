// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Globalization;
using System.Text.RegularExpressions;
using DumpMiner.Analysis;
using DumpMiner.Dumps;

namespace DumpMiner.Tests.Cli;

/// <summary>
/// A heap query answers what a person would work out from SOS by hand: <c>dumpheap</c> for the objects of a type, and
/// <c>dumpobj</c> of each for its fields.
/// </summary>
public sealed partial class SosAgreementTests
{
    private const string Order = "DumpMiner.Corpus.Scenarios.Marketplace.Order";

    // dumpobj for this many orders: each is an argument of dotnet-dump, and Windows takes 32,767 characters of them.
    private const int MaxOrders = 100;

    // The header, the method table, the length and the terminating character of a string of a 64-bit process.
    private const int EmptyStringSize = 22;

    public static TheoryData<string> OrderCases() => Cases(["stored-orders"]);

    public static TheoryData<string> SubscriberCases() => Cases(["held-objects"]);

    public static TheoryData<string> RequestCases() => Cases(["requests-in-flight", "aspnetcore-slow-dependency"]);

    [Theory]
    [MemberData(nameof(OrderCases))]
    public void A_query_finds_the_objects_whose_fields_dumpobj_prints_with_that_value(string id)
    {
        (string sos, string dump, RuntimeSummary runtime, string runtimeDirectory) = SosCase(id);
        Assert.SkipUnless(Version.Parse(runtime.Version!).Major >= 11, "dumpobj of this SOS crashes on .NET 10 dumps of Linux, as DumpMiner_lists_what_sos_prints says.");
        using var walkable = new WalkableDump(dump);
        Match type = Assert.Single(TypeOfOrders().Matches(Sos(sos, walkable.DumpPath, runtimeDirectory, [$"dumpheap -stat -live -type {Order}"])[0]));
        ulong[] all = [.. Addresses(Sos(sos, walkable.DumpPath, runtimeDirectory, [$"dumpheap -live -short -mt {type.Groups["mt"].Value}"])[0])];
        Assert.Equal(all.Order(), Matching().Order());

        ulong[] some = [.. all.Where((_, i) => i % 3 == 0).Take(MaxOrders)];
        string[] printed = Sos(sos, dump, runtimeDirectory, [.. some.Select(static a => $"dumpobj {a:x}")]);
        Dictionary<string, string>[] orders = [.. printed.Select(static p => InstanceField().Matches(p).ToDictionary(static m => m.Groups["name"].Value, static m => m.Groups["value"].Value))];

        // SOS prints an enum and a boolean as numbers, and a reference as an address.
        Same("Status = Paid", static o => o["<Status>k__BackingField"] == "5");
        Same("Handling = 3", static o => o["<Handling>k__BackingField"] == "3");
        Same("Units >= 300", static o => long.Parse(o["<Units>k__BackingField"], CultureInfo.InvariantCulture) >= 300);
        Same("Shelf < 0", static o => o["<Shelf>k__BackingField"][0] == '-');
        Same("Weight > 3", static o => double.Parse(o["<Weight>k__BackingField"], CultureInfo.InvariantCulture) > 3);
        Same("Gift = true", static o => o["<Gift>k__BackingField"] == "1");
        Same("TenantId = null", static o => Parse(o["<TenantId>k__BackingField"]) == 0);
        Same("Buyer != null", static o => Parse(o["<Buyer>k__BackingField"]) != 0);

        // A tenant is a string of its own in every order, so its text is what dumpobj prints of the string. dotnet-dump
        // leaves out the characters that the encoding of its output lacks, which the size of the string tells.
        ulong[] tenants = [.. orders.Select(static o => Parse(o["<TenantId>k__BackingField"])).Where(static t => t != 0).Distinct()];
        string[] strings = Sos(sos, dump, runtimeDirectory, [.. tenants.Select(static t => $"dumpobj {t:x}")]);
        Dictionary<ulong, string> texts = tenants.Zip(strings, static (t, o) => (Address: t, StringLine().Match(o).Groups["text"].Value, Size: int.Parse(SizeLine().Match(o).Groups[1].Value, CultureInfo.InvariantCulture)))
            .Where(static t => t.Size == EmptyStringSize + (t.Value.Length * sizeof(char))).ToDictionary(static t => t.Address, static t => t.Value);
        string[] distinct = [.. texts.Values.Distinct()];
        Assert.InRange(distinct.Length, 5, tenants.Length);
        foreach (string text in distinct)
        {
            Same($"TenantId = \"{text}\"", o => texts.GetValueOrDefault(Parse(o["<TenantId>k__BackingField"])) == text);
        }

        void Same(string condition, Func<Dictionary<string, string>, bool> holds)
        {
            ulong[] expected = [.. some.Where((_, i) => holds(orders[i]))];
            Assert.InRange(expected.Length, 1, some.Length - 1);
            Assert.True(expected.Order().SequenceEqual(Matching("--where", condition).Intersect(some).Order()), $"{condition} finds other objects than SOS shows.");
        }

        ulong[] Matching(params string[] where) =>
            [.. Read(AnalysisJsonContext.Default.HeapQueryReport, ["query", dump, "--offline", "--type", Order, "--top", "0", .. where]).Result!.Objects!.Items.Select(static o => Address(o.Address))];
    }

    [Theory]
    [MemberData(nameof(SubscriberCases))]
    public void A_delegate_has_as_many_subscribers_as_dumpdelegate_prints(string id)
    {
        (string sos, string dump, RuntimeSummary runtime, string runtimeDirectory) = SosCase(id);
        Assert.SkipWhen(Version.Parse(runtime.Version!).Major >= 11, "dumpdelegate of this SOS lists no method for the delegates of .NET 11, whose invocation list moved to other fields.");
        HeapQueryObject[] delegates = [.. Read(AnalysisJsonContext.Default.HeapQueryReport, "query", dump, "--offline", "--ready", "event-subscribers", "--set", "subscribers=2").Result!.Objects!.Items];
        Assert.InRange(delegates.Length, 4, MaxDelegates);

        string[] printed = Sos(sos, dump, runtimeDirectory, [.. delegates.Select(static d => $"dumpdelegate {d.Address}")]);

        Assert.Equal(printed.Select(static p => DelegateRow().Count(p).ToString(CultureInfo.InvariantCulture)), delegates.Select(static d => d.Values[0].Text));
    }

    [Theory]
    [MemberData(nameof(RequestCases))]
    public void The_web_requests_are_those_dumprequests_prints(string id)
    {
        (string sos, string dump, RuntimeSummary runtime, string runtimeDirectory) = SosCase(id);
        Assert.SkipWhen(OperatingSystem.IsWindows() && Version.Parse(runtime.Version!).Major == 10, "dumprequests of this SOS ends with an error on .NET 10 dumps of Windows, whose runtime library gives a request's method another type than string.");
        HeapQueryObject[] requests = [.. Read(AnalysisJsonContext.Default.HeapQueryReport, "query", dump, "--offline", "--ready", "web-requests", "--top", "0").Result!.Objects!.Items];

        using var walkable = new WalkableDump(dump);
        Match[] printed = RequestRow().Matches(Sos(sos, walkable.DumpPath, runtimeDirectory, ["dumprequests"])[0]).ToArray();

        Assert.InRange(requests.Length, 20, int.MaxValue);
        Assert.Equal(
            printed.Select(static p => (Address: Parse(p.Groups["address"].Value), Url: p.Groups["url"].Value.TrimEnd())).Order(),
            requests.Select(static r => (Address: Address(r.Address), Url: r.Values[1].Text + r.Values[2].Text)).Order());
    }

    [GeneratedRegex(@"^\s*(?<address>[0-9a-f]{8,16})\s+\S+\s+\S+\s+(?<url>/.*?)\r?$", RegexOptions.Multiline)]
    private static partial Regex RequestRow();

    [GeneratedRegex(@"^\s*(?<mt>[0-9a-f]+)\s+[\d,]+\s+[\d,]+ DumpMiner\.Corpus\.Scenarios\.Marketplace\.Order\s*$", RegexOptions.Multiline)]
    private static partial Regex TypeOfOrders();

    // The text may end in a space, and be empty.
    [GeneratedRegex(@"^String:      (?<text>.*?)\r?$", RegexOptions.Multiline)]
    private static partial Regex StringLine();
}
