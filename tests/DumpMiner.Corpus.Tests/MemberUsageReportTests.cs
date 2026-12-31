// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Text.Json;
using DumpMiner.Analysis;
using DumpMiner.Dumps;
using DumpMiner.Modules;

namespace DumpMiner.Tests.Corpus;

/// <summary>
/// The code around a member that is asked for by name, in the crash programs that every corpus has: the dump of one of them
/// has the code of all.
/// </summary>
public sealed class MemberUsageReportTests
{
    private const string Programs = "DumpMiner.CrashPrograms.dll!DumpMiner.CrashPrograms.";
    private const string Orders = "DumpMiner.CrashPrograms.OrderContacts.";
    private const string Contact = Programs + "OrderContacts.Order.Contact";

    public static TheoryData<string> Cases => [.. CorpusCase.IdsOf("imported-order-crash")];

    public static TheoryData<string> ReadByReferenceCases => [.. CorpusCase.IdsOf("closed-connections"), .. CorpusCase.IdsOf("type-layouts").Where(static id => id.EndsWith(".net48", StringComparison.Ordinal))];

    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    [Theory]
    [MemberData(nameof(Cases))]
    public void The_code_around_a_field_is_listed_with_what_it_does(string id)
    {
        MemberUsage usage = Assert.Single(Read(id, Contact).Members!);

        Assert.Equal((Orders + "Order.Contact", MemberKind.Field, Orders + "Contact", MissingValue.Null), (usage.Member, usage.Kind, usage.Type, usage.Missing));
        Assert.Equal((6, 2), (usage.Sets!.Total, usage.Sets.CountClearing));
        Assert.Equal(
            [
                ("Desk.AtCounter", "null", true, null),
                ("Archive.Anonymize", "null", true, null),
                ("OrderContactsProgram.Repair", "new Contact(…)", false, null),
                ("Desk.FromWeb", "new Contact(…)", false, null),
                ("Desk.Assign", "contact", false, "contact"),
                ("Archive.Copy", "order.Contact", false, null),
            ],
            usage.Sets.Items.Select(static s => (Short(s.Method), s.Expression, s.Clears, s.Parameter)));
        // Code that sets the field of a new object to null is told once, as code that sets it.
        Assert.Equal([("Desk.ByPhone", false), ("Archive.Copy", true)], usage.Creations!.Items.Select(static c => (Short(c.Method), c.Sometimes)));
        Assert.Equal(
            [
                ("Mailer.Confirm", "order.Contact", "Contact.Address"),
                ("Mailer.Remind", "order.Contact", "Contact.Address"),
                ("Mailer.Domain", "order.Contact", "Contact.Address"),
                ("Mailer.Subject", "order.Contact", "Contact.Language"),
                ("Labels.CopiedUnchecked", "contact", "Contact.Language"),
            ],
            usage.Uses!.Items.Select(static u => (Short(u.Method), u.Expression, Short(u.Target!))));
        Assert.All(usage.Uses.Items, static u => Assert.Equal((MemberUseKind.Dereferenced, "OrderContacts.cs", "DumpMiner.CrashPrograms.dll"), (u.Kind, ModuleExtractor.FileNameOf(u.Source!.File), u.Module)));
        Assert.Empty(usage.NotFollowed);
        Assert.Empty(usage.ModulesNotRead);
    }

    [Theory]
    [MemberData(nameof(Cases))]
    public void Each_way_to_name_a_member_finds_the_same_code(string id)
    {
        CorpusCase corpusCase = CorpusCase.Load(id);
        using var session = DumpSession.Open(corpusCase.DumpPath, corpusCase.OpenOptions, Cancellation);
        MemberUsage subject = Named(Programs + "OrderContacts.Labels.Copied");
        MemberUsage field = Named(Contact);

        // A property that gives back a field, a parameter that a primary constructor keeps in one, a member that a type
        // inherits, a type as the source and as the metadata write it, a method and a field by its token, and spaces that were
        // pasted along.
        Assert.Equal(Text(Programs + "HelperChecks.Parcel._carrier"), Text(Programs + "HelperChecks.Parcel.Carrier"));
        Assert.Equal(Text(Programs + "Connections.QueryRunner.<pool>P"), Text(Programs + "Connections.QueryRunner.pool"));
        Assert.Equal(Text(Programs + "DriverLogs.Vehicle.Log"), Text(Programs + "DriverLogs.Truck.Log"));
        Assert.Equal(Text("System.Collections.Generic.List`1._items"), Text("System.Private.CoreLib.dll!System.Collections.Generic.List<T>._items"));
        Assert.Equal(Json(subject), Text($"{subject.Module}!{subject.MetadataToken}"));
        Assert.Equal((MemberKind.Field, Json(field)), (field.Kind, Text($"{field.Module}!{field.MetadataToken}")));
        Assert.Equal(Json(subject), Text($" {subject.Module} ! {subject.Member} "));
        Assert.Equal((MemberKind.Method, "System.String", "OrderContacts.Order"), (subject.Kind, subject.Type, Short(Assert.Single(subject.Parameters!))));

        MemberUsage Named(string target) => Assert.Single(MemberUsageReport.Read(session, target, new MemberUsageOptions(), Cancellation).Members!);

        string Text(string target) => Json(Named(target));
    }

    [Theory]
    [MemberData(nameof(Cases))]
    public void A_name_of_several_methods_finds_the_code_of_each(string id)
    {
        IReadOnlyList<MemberUsage> members = Read(id, "System.Private.CoreLib.dll!System.String.Trim").Members!;

        Assert.Equal([string.Empty, "System.Char", "System.Char[]"], members.Select(static m => string.Join(", ", m.Parameters!)).Order(StringComparer.Ordinal).Take(3));
        Assert.All(members, static m => Assert.Equal((MemberKind.Method, "System.String", null, null), (m.Kind, m.Type, m.Sets, m.Creations)));
    }

    /// <summary>
    /// Not when an exception gets out of the block that ends an inner loop, nor for an object that no more names tell from
    /// others: each made the search go round one place until it gave up on the method.
    /// </summary>
    [Theory]
    [MemberData(nameof(Cases))]
    public void No_caller_is_too_long_to_follow_for_where_the_call_is(string id)
    {
        MemberUsage usage = Assert.Single(Read(id, Programs + "StockCatalog.Catalog.Find").Members!);

        Assert.Equal(
            ["Shelf.Tag", "Shelf.Price", "Shelf.OtherAsked", "Shelf.Total", "Shelf.Cheapest", "Shelf.Cheapest", "Shelf.PriceOfChosen", "Shelf.TotalOfOrders"],
            usage.Uses!.Items.Select(static u => Short(u.Method)));
        Assert.Empty(usage.NotFollowed);
    }

    /// <summary>
    /// So much code that some of it does have too many ways through it, but not a loop that fills a list, whose count is
    /// another on each way round.
    /// </summary>
    [Theory]
    [MemberData(nameof(Cases))]
    public void Hardly_any_caller_of_a_common_method_is_too_long_to_follow(string id)
    {
        MemberUsage usage = Assert.Single(Read(id, "System.Private.CoreLib.dll!System.Collections.Generic.List<T>.Count").Members!);

        // .NET's own code has fewer of them on Windows.
        Assert.True(usage.CountReaders > 400, $"Only {usage.CountReaders} methods call it.");
        Assert.DoesNotContain("System.Collections.Generic.List<T>.FindAll", usage.NotFollowed);
        Assert.True(usage.NotFollowed.Count * 25 < usage.CountReaders, $"{usage.NotFollowed.Count} of {usage.CountReaders} are not searched: {string.Join(", ", usage.NotFollowed)}");
    }

    [Theory]
    [MemberData(nameof(Cases))]
    public void The_places_come_a_page_at_a_time(string id)
    {
        CorpusCase corpusCase = CorpusCase.Load(id);
        using var session = DumpSession.Open(corpusCase.DumpPath, corpusCase.OpenOptions, Cancellation);
        MemberUsage all = Page(0, 0);
        MemberUsage[] pages = [Page(0, 2), Page(2, 2), Page(4, 2), Page(6, 2)];

        Assert.All(pages, p => Assert.Equal((all.Sets!.Total, all.Sets.CountClearing, all.Creations!.Total, all.Uses!.Total), (p.Sets!.Total, p.Sets.CountClearing, p.Creations!.Total, p.Uses!.Total)));
        Assert.Equal(all.Sets!.Items, pages.SelectMany(static p => p.Sets!.Items));
        Assert.Equal(all.Creations!.Items, pages.SelectMany(static p => p.Creations!.Items));
        Assert.Equal(all.Uses!.Items, pages.SelectMany(static p => p.Uses!.Items));
        Assert.Equal([true, true, false, false], pages.Select(static p => p.Uses!.Truncated));
        Assert.All(pages, static p => Assert.False(p.Creations!.Truncated));

        MemberUsage Page(int skip, int top) => Assert.Single(MemberUsageReport.Read(session, Contact, new MemberUsageOptions { Skip = skip, Top = top }, Cancellation).Members!);
    }

    [Theory]
    [MemberData(nameof(Cases))]
    public void A_name_that_fits_nothing_or_too_much_says_what_there_is(string id)
    {
        CorpusCase corpusCase = CorpusCase.Load(id);
        using var session = DumpSession.Open(corpusCase.DumpPath, corpusCase.OpenOptions, Cancellation);

        Fails<ArgumentException>("DumpMiner.CrashPrograms.OrderContacts.Order.Contact", "name the module, as DumpMiner.CrashPrograms");
        Fails<ArgumentException>(Programs + "OrderContacts.Order.Contacts", "DumpMiner.CrashPrograms.OrderContacts.Order has no field, property or method named Contacts that has a value. It has Number, Contact, Note.");
        Fails<ArgumentException>(Programs + "OrderContacts.Desk.Assign", "returns nothing");
        Fails<ArgumentException>("DumpMiner.CrashPrograms.dll!0x02000002", "is a type: name one of its members");
        Fails<ArgumentException>("DumpMiner.CrashPrograms.dll!0x04FFFFFF", "DumpMiner.CrashPrograms.dll has no field with the metadata token 0x04ffffff");
        Fails<ArgumentException>("DumpMiner.CrashPrograms.dll!0x04000000", "has no field with the metadata token 0x04000000");
        Fails<ArgumentException>("DumpMiner.CrashPrograms.dll!0xFF000001", "0xff000001 is neither a method (0x06…) nor a type (0x02…) token");
        Fails<UnknownTypeException>("NoSuchModule.dll!0x04000001", "no module named NoSuchModule.dll");
        Fails<UnknownTypeException>(Programs + "OrderContacts.Ordr.Contact", "Types with a similar name: DumpMiner.CrashPrograms.OrderContacts.Order");
        Fails<UnknownTypeException>("NoSuchModule.dll!Shop.Order.Contact", "no module named NoSuchModule.dll");
        Fails<UnknownMethodException>("0x10", "0x10");

        void Fails<T>(string target, string message)
            where T : Exception => Assert.Contains(message, Assert.Throws<T>(() => MemberUsageReport.Read(session, target, new MemberUsageOptions(), Cancellation)).Message, StringComparison.Ordinal);
    }

    [Theory]
    [MemberData(nameof(Cases))]
    public void A_search_ends_when_it_is_cancelled(string id)
    {
        CorpusCase corpusCase = CorpusCase.Load(id);
        using var session = DumpSession.Open(corpusCase.DumpPath, corpusCase.OpenOptions, Cancellation);

        Assert.Throws<OperationCanceledException>(() => MemberUsageReport.Read(session, Contact, new MemberUsageOptions(), new CancellationToken(canceled: true)));
    }

    [Theory]
    [MemberData(nameof(Cases))]
    public void The_finding_of_a_crash_says_who_leaves_the_field_without_a_value(string id)
    {
        CorpusCase corpusCase = CorpusCase.Load(id);
        AnalysisReport report = AnalysisRunner.CreateDefault().Analyze(corpusCase.DumpPath, new AnalysisOptions { Dump = corpusCase.OpenOptions, RuleIds = new HashSet<string> { "DM0016" } }, Cancellation);

        if (corpusCase.Architecture != "x64")
        {
            Assert.Skip("Registers and arguments are read on x64 only, so elsewhere the dump can say too little to name the value.");
        }

        Finding finding = Assert.Single(report.Findings);
        Assert.Equal(
            "DumpMiner.CrashPrograms.OrderImports.Order.Customer can be left null by the code that creates the object in DumpMiner.CrashPrograms.OrderImports.LateImportProgram.Arrange. "
            + "No other code was found that uses it without a check for null.",
            finding.Message.Text);
        Assert.Equal([Subject.Field("DumpMiner.CrashPrograms.OrderImports.Order.Customer"), Subject.Method("DumpMiner.CrashPrograms.OrderImports.LateImportProgram.Arrange")], finding.Subjects);
        MemberUsage usage = Assert.IsType<MemberUsageEvidence>(report.Evidence[finding.EvidenceIds[0]]).Usage;
        Assert.Equal(["LateImportProgram.Arrange", "LateImportProgram.Repair"], usage.Sets!.Items.Select(static s => Short(s.Method)));
        Assert.Equal(Json(Assert.Single(Read(id, Programs + "OrderImports.Order.Customer").Members!).Sets!), Json(usage.Sets));
    }

    /// <summary><c>Interlocked.Read</c> takes a <c>ref readonly</c> since .NET 8, and before that a <c>ref</c>, as a method that writes does.</summary>
    [Theory]
    [MemberData(nameof(ReadByReferenceCases))]
    public void A_field_that_is_read_by_reference_is_not_set_there(string id)
    {
        (string field, string setter) = CorpusCase.Load(id).IsNetFramework
            ? ("mscorlib.dll!System.Threading.Tasks.ParallelLoopStateFlags64.m_lowestBreakIteration", "ParallelLoopStateFlags64..ctor")
            : ("DumpMiner.Corpus.dll!DumpMiner.Corpus.Scenarios.Weighbridges.WeightReceiver._bytes", "WeightReceiver.ReceiveAsync");
        MemberUsage usage = Assert.Single(Read(id, field).Members!);

        Assert.True(usage.CountReaders > 0);
        Assert.Contains(usage.Sets!.Items, s => s.Method.EndsWith(setter, StringComparison.Ordinal));
        Assert.DoesNotContain(usage.Sets.Items, static s => s.Method.Contains("LowestBreakIteration", StringComparison.Ordinal) || s.Method.EndsWith("Bytes", StringComparison.Ordinal));
    }

    /// <summary>A minidump has no code of the program, and this machine has its files.</summary>
    [Fact]
    public void A_dump_without_a_heap_gives_the_same_answer()
    {
        const string guard = "DumpMiner.Corpus.dll!DumpMiner.Corpus.Scenarios.Banking.Account.Guard";
        CorpusCase corpusCase = CorpusCase.Load("deadlock.net11.0");
        using var full = DumpSession.Open(corpusCase.DumpPath, corpusCase.OpenOptions, Cancellation);
        using var mini = DumpSession.Open(Path.Combine(corpusCase.Directory, "dump.mini.dmp"), corpusCase.OpenOptions, Cancellation);

        MemberUsage expected = Assert.Single(MemberUsageReport.Read(full, guard, new MemberUsageOptions(), Cancellation).Members!);
        MemberUsage usage = Assert.Single(MemberUsageReport.Read(mini, guard, new MemberUsageOptions(), Cancellation).Members!);

        Assert.True(expected.Sets!.Total > 0);
        Assert.Equal((Json(expected.Sets), Json(expected.Creations!), expected.CountReaders), (Json(usage.Sets!), Json(usage.Creations!), usage.CountReaders));
    }

    private static MemberUsageReport Read(string id, string target)
    {
        CorpusCase corpusCase = CorpusCase.Load(id);
        using var session = DumpSession.Open(corpusCase.DumpPath, corpusCase.OpenOptions, Cancellation);
        return MemberUsageReport.Read(session, target, new MemberUsageOptions(), Cancellation);
    }

    // Records compare their lists by reference.
    private static string Json(object value) => JsonSerializer.Serialize(value, AnalysisJsonContext.Default.Options);

    // A member's name and its type's.
    private static string Short(string name) => name[(name[..name.LastIndexOf('.')].LastIndexOf('.') + 1)..];
}
