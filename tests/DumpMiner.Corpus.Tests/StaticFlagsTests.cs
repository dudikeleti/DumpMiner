// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using DumpMiner.Analysis;
using DumpMiner.Dumps;
using Microsoft.Diagnostics.Runtime;

namespace DumpMiner.Tests.Corpus;

/// <summary>
/// The static fields of a heap dump that lacks the flags and values that .NET 8 keeps for a module, as those that it writes on
/// Windows do: they are taken out of a copy of a Linux dump, and what it shows is held against the whole dump.
/// </summary>
public sealed class StaticFlagsTests
{
    private static readonly string[] Scenarios = ["dictionary-cache", "efcore-units-of-work", "memory-cache-unbounded", "report-in-progress", "singleton-event-leak", "timer-leak"];

    public static TheoryData<string> Cases => [.. Scenarios.SelectMany(CorpusCase.IdsOf)];

    [Theory]
    [MemberData(nameof(Cases))]
    public void Static_fields_hold_what_they_hold_in_the_whole_dump(string id)
    {
        CorpusCase corpusCase = CorpusCase.Load(id);
        Assert.SkipUnless(OperatingSystem.IsLinux() && corpusCase.RuntimeMajorVersion < 9, "Memory is taken out of a Linux dump only, and .NET 9 and later keep a flag with each type.");
        CancellationToken cancellationToken = TestContext.Current.CancellationToken;
        using var whole = DumpSession.Open(corpusCase.DumpPath, corpusCase.OpenOptions, cancellationToken);
        string copy = Path.Combine(Directory.CreateTempSubdirectory("dumpminer-flags-").FullName, "dump.dmp");
        try
        {
            File.Copy(corpusCase.DumpPath, copy);
            DumpMemory.Hide(copy, whole.Runtime!.EnumerateModules().Select(m => FlagsOf(whole.Runtime, m)).Where(static f => f.Start < f.End));
            using var lacking = DumpSession.Open(copy, corpusCase.OpenOptions, cancellationToken);

            Dictionary<string, ulong> all = Objects(whole);
            Dictionary<string, ulong> left = Objects(lacking);
            Assert.NotEmpty(all);
            Assert.Empty(all.Except(left));

            // The runtime itself writes a few, such as String.Empty, before it has made their type.
            HashSet<string> unmade = [.. Fields(whole).Where(static f => !f.Field.IsInitialized(f.Domain)).Select(static f => f.Id)];
            Assert.All(left.Keys.Except(all.Keys), added => Assert.Contains(added, unmade));

            RuntimeType known = RuntimeReport.ReadType(whole, "System.Environment", cancellationToken).Type!;
            RuntimeType read = RuntimeReport.ReadType(lacking, "System.Environment", cancellationToken).Type!;
            Assert.Contains(known.Statics, static f => f.Values.Any(static v => v.Address is not null));
            Assert.Equal(known.Statics.SelectMany(static f => f.Values).Select(static v => (v.Location, v.Address, v.ObjectType)), read.Statics.SelectMany(static f => f.Values).Select(static v => (v.Location, v.Address, v.ObjectType)));
            Assert.All(known.Statics.SelectMany(static f => f.Values), static v => Assert.NotNull(v.Initialized));
            Assert.All(read.Statics.SelectMany(static f => f.Values), static v => Assert.Null(v.Initialized));

            Assert.Equal(whole.Summary.EntryAssembly, lacking.Summary.EntryAssembly);
            Assert.Equal(ThreadPoolCounters.Read(whole.Runtime), ThreadPoolCounters.Read(lacking.Runtime!));
            Assert.Empty(Roots(whole).Except(Roots(lacking)));
        }
        finally
        {
            Directory.Delete(Path.GetDirectoryName(copy)!, recursive: true);
        }
    }

    // The flags of the module's types, one byte for each.
    private static (ulong Start, ulong End) FlagsOf(ClrRuntime runtime, ClrModule module) =>
        DacProcess.StaticsOf(FieldRecords.LibraryOf(runtime), module.Address) is { Flags: not 0 and var flags }
            ? (flags, module.EnumerateTypeDefToMethodTableMap().Select(t => StaticFlags.Of(flags, t.Token) + 1).DefaultIfEmpty(flags).Max())
            : default;

    // What every static field that holds an object holds.
    private static Dictionary<string, ulong> Objects(DumpSession session) =>
        Fields(session).Select(static f => (f.Id, Object: f.Field.ObjectIn(f.Domain))).Where(static f => f.Object.IsValid).ToDictionary(static f => f.Id, static f => f.Object.Address);

    private static IEnumerable<(string Id, ClrStaticField Field, ClrAppDomain Domain)> Fields(DumpSession session) =>
        from module in session.Runtime!.EnumerateModules()
        where !module.IsDynamic
        from type in HeapGraph.TypesWithStaticFields(module)
        from field in type.StaticFields
        where field.IsObjectReference
        from domain in session.Runtime.AppDomains
        select ($"{type.MethodTable:x} {type.DisplayName}.{field.Name} {field.Token:x}", field, domain);

    private static string[] Roots(DumpSession session) =>
        [.. new HeapGraph(session.Runtime!, TestContext.Current.CancellationToken, session: session).Roots.Where(static r => r.Kind == RootKind.StaticField).Select(static r => $"{r.Name} {r.Object:x}").Order(StringComparer.Ordinal)];
}
