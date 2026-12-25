// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Globalization;
using System.Reflection;
using System.Text.Json.Nodes;
using DumpMiner.Corpus.Scenarios.Tariffs;

namespace DumpMiner.Corpus.Scenarios;

/// <summary>An energy supplier's service that loads or generates the same assembly again at each call, three ways.</summary>
internal sealed class RepeatedAssembliesScenario : Scenario
{
    private const int Documents = 300;
    private const int Quotes = 200;
    private const int Checks = 150;

    public override string Name => "assemblies-loaded-again";

    public override string Title => "The same assembly is loaded again and again";

    public override string Description =>
        $"An energy supplier's service imported {Documents} documents, and ReadingImport.Read made an XmlSerializer with a root of its " +
        $"own for each, which generates an assembly each time. QuoteDesk.Quote gave {Quotes} quotes, and loaded the compiled tariffs from " +
        $"their bytes for each. TariffCheck.Run checked {Checks} tariff files in a collectible AssemblyLoadContext each, and unloaded " +
        "them, but keeps the type it checked in a static list, which holds the assembly. Nothing uses any of the copies.";

    public override string Problem => "repeated-assembly";

    public override IReadOnlyList<ExpectedFinding> Expected(JsonObject facts) =>
    [
        .. facts["repeated"]!.AsArray().Select(r => new ExpectedFinding(
            Problem,
            [
                Subject.Method(r!["method"]!.GetValue<string>()),
                .. r["heldBy"] is { } holder ? [Subject.Field(holder.GetValue<string>())] : Array.Empty<Subject>(),
                // A heap dump that Windows writes lacks what names the types of an assembly loaded from bytes.
                OperatingSystem.IsWindows() && r["module"] is { } module ? Subject.Module(module.GetValue<string>()) : Subject.Type(r["type"]!.GetValue<string>()),
            ])),
    ];

    public override JsonObject Arrange(ScenarioContext context)
    {
        for (int document = 0; document < Documents; document++)
        {
            string root = ReadingImport.RootOf(Operator(document));
            ReadingImport.Read(Operator(document), $"<{root}><Meter>{document}</Meter><Month>2027-01</Month><KilowattHours>310</KilowattHours></{root}>");
        }

        byte[] tariffs = TariffCompiler.Compile(0.31, 7.5);
        var desk = new QuoteDesk(tariffs);
        for (int quote = 0; quote < Quotes; quote++)
        {
            desk.Quote(100 + quote);
        }

        string path = TariffFile.Write(tariffs);
        for (int check = 0; check < Checks; check++)
        {
            TariffCheck.Run(path, keepForReport: true);
        }

        TariffFile.CollectAll();
        return new JsonObject
        {
            ["repeated"] = new JsonArray(
                Repeated($"{typeof(ReadingImport).FullName}.{nameof(ReadingImport.Read)}", typeof(MeterReading).FullName!, Documents, inFile: false, heldBy: null),
                Repeated($"{typeof(QuoteDesk).FullName}.{nameof(QuoteDesk.Quote)}", TariffCompiler.TypeName, Quotes, inFile: false, heldBy: null, module: TariffCompiler.AssemblyName),
                Repeated($"{typeof(TariffCheck).FullName}.{nameof(TariffCheck.Run)}", TariffCompiler.TypeName, Checks, inFile: true, $"{typeof(TariffCheck).FullName}.{TariffCheck.ReportList}")),
            ["loaded"] = TariffFile.Loaded(),
        };
    }

    private static string Operator(int document) => string.Create(CultureInfo.InvariantCulture, $"Grid{document % 7}");

    private static JsonObject Repeated(string method, string type, int copies, bool inFile, string? heldBy, string? module = null) => new()
    {
        ["method"] = method,
        ["type"] = type,
        ["copies"] = copies,
        ["inFile"] = inFile,
        ["heldBy"] = heldBy,
        ["module"] = module,
    };
}

/// <summary>Trap: as many copies of assemblies, each of which the service uses, or that the next garbage collection unloads.</summary>
internal sealed class AssembliesInUseScenario : Scenario
{
    private const int Operators = 150;
    private const int Contracts = 120;
    private const int Checks = 130;

    public override string Name => "assemblies-in-use";

    public override string Title => "Trap: many assemblies that define the same types are in use";

    public override string Description =>
        $"The energy supplier's service of assemblies-loaded-again keeps one XmlSerializer for each of its {Operators} grid operators, and the " +
        $"compiled price formula of each of its {Contracts} contracts, which all define the class {TariffCompiler.TypeName}. It has just " +
        $"checked {Checks} tariff files in a collectible AssemblyLoadContext each and holds none of them, so a garbage collection " +
        "unloads what is left of those. There are as many copies, but none too many.";

    public override string Problem => "none";

    public override IReadOnlyList<string> TrapFor => ["repeated-assembly", "native-memory", "memory-leak", "memory-growth"];

    public override IReadOnlyList<ExpectedFinding> Expected(JsonObject facts) => [];

    private static ContractBook? _contracts;

    public override JsonObject Arrange(ScenarioContext context)
    {
        for (int each = 0; each < Operators; each++)
        {
            MoveInExport.Write(string.Create(CultureInfo.InvariantCulture, $"Grid{each}"), new MoveIn { Meter = "17", Customer = "J. Vermeer" });
        }

        _contracts = new ContractBook();
        for (int contract = 0; contract < Contracts; contract++)
        {
            _contracts.Add(string.Create(CultureInfo.InvariantCulture, $"C{contract}"), 0.2 + contract * 0.001, 5);
        }

        string path = TariffFile.Write(TariffCompiler.Compile(0.31, 7.5));
        CheckAll(path);
        TariffFile.CollectAll();

        // The runtime's own answer to whether anything holds such a context: a collection left none of them. The same
        // checks again, so that the dump has them as they are before the next collection.
        JsonObject left = TariffFile.Loaded();
        CheckAll(path);
        return new JsonObject
        {
            ["serializers"] = Operators,
            ["formulas"] = _contracts.Count,
            ["checkedAndUnloaded"] = Checks,
            ["leftAfterCollection"] = left["fromFile"]!.DeepClone(),
        };
    }

    private static void CheckAll(string path)
    {
        for (int check = 0; check < Checks; check++)
        {
            TariffCheck.Run(path, keepForReport: false);
        }
    }
}

/// <summary>The file that the tariff check loads, and what is loaded of it.</summary>
internal static class TariffFile
{
    public static string Write(byte[] tariffs)
    {
        string path = Path.Combine(Directory.CreateTempSubdirectory("tariffs-").FullName, $"{TariffCompiler.AssemblyName}.dll");
        File.WriteAllBytes(path, tariffs);
        return path;
    }

    /// <summary>Unloads what nothing holds: a load context goes in the collection after the one that finds it unused.</summary>
    public static void CollectAll()
    {
        for (int i = 0; i < 3; i++)
        {
            GC.Collect();
            GC.WaitForPendingFinalizers();
        }
    }

    /// <summary>The copies that the process has now, by the runtime's own list.</summary>
    public static JsonObject Loaded()
    {
        Assembly[] loaded = AppDomain.CurrentDomain.GetAssemblies();
        return new JsonObject
        {
            ["generated"] = loaded.Count(static a => a.IsDynamic),
            ["fromBytes"] = loaded.Count(static a => !a.IsDynamic && a.GetName().Name == TariffCompiler.AssemblyName && a.Location.Length == 0),
            ["fromFile"] = loaded.Count(static a => !a.IsDynamic && a.GetName().Name == TariffCompiler.AssemblyName && a.Location.Length > 0),
        };
    }
}
