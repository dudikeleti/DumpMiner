// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Collections.Concurrent;
using System.Globalization;
using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.Loader;
using System.Xml;
using System.Xml.Serialization;

namespace DumpMiner.Corpus.Scenarios.Tariffs;

/// <summary>What a house used in a month, as a grid operator sends it.</summary>
public sealed class MeterReading
{
    public string Meter { get; set; } = "";

    public string Month { get; set; } = "";

    public decimal KilowattHours { get; set; }
}

/// <summary>What a supplier tells a grid operator of a customer who moves in.</summary>
public sealed class MoveIn
{
    public string Meter { get; set; } = "";

    public string Customer { get; set; } = "";
}

/// <summary>
/// The tariff formulas that a supplier compiles for its programs: a module with the class <c>Supplier.Tariff</c>, whose
/// method <c>Price</c> gives the price of an amount of energy, and which keeps an object of itself in a static field, as the
/// class of a compiler's lambdas does.
/// </summary>
internal static class TariffCompiler
{
    public const string AssemblyName = "Supplier.Tariffs.2027";
    public const string TypeName = "Supplier.Tariff";

    public static byte[] Compile(double pricePerKilowattHour, double standingCharge)
    {
        var assembly = new PersistedAssemblyBuilder(new AssemblyName(AssemblyName), typeof(object).Assembly);
        TypeBuilder tariff = assembly.DefineDynamicModule(AssemblyName).DefineType(TypeName, TypeAttributes.Public | TypeAttributes.Class);
        ConstructorBuilder constructor = tariff.DefineDefaultConstructor(MethodAttributes.Public);
        FieldBuilder instance = tariff.DefineField("Instance", tariff, FieldAttributes.Public | FieldAttributes.Static);
        ILGenerator price = tariff.DefineMethod("Price", MethodAttributes.Public | MethodAttributes.Static, typeof(double), [typeof(double)]).GetILGenerator();
        price.Emit(OpCodes.Newobj, constructor);
        price.Emit(OpCodes.Stsfld, instance);
        price.Emit(OpCodes.Ldarg_0);
        price.Emit(OpCodes.Ldc_R8, pricePerKilowattHour);
        price.Emit(OpCodes.Mul);
        price.Emit(OpCodes.Ldc_R8, standingCharge);
        price.Emit(OpCodes.Add);
        price.Emit(OpCodes.Ret);
        tariff.CreateType();
        using var stream = new MemoryStream();
        assembly.Save(stream);
        return stream.ToArray();
    }

    public static Func<double, double> PriceOf(Assembly tariffs) =>
        tariffs.GetType(TypeName, throwOnError: true)!.GetMethod("Price")!.CreateDelegate<Func<double, double>>();
}

/// <summary>Reads what the grid operators send. Each of them has its own name for the document's root.</summary>
internal static class ReadingImport
{
    // Makes a serializer for each document, and the constructor that takes a root generates its code each time.
    public static MeterReading Read(string gridOperator, string document)
    {
        var serializer = new XmlSerializer(typeof(MeterReading), new XmlRootAttribute(RootOf(gridOperator)));
        using var reader = XmlReader.Create(new StringReader(document));
        return (MeterReading)serializer.Deserialize(reader)!;
    }

    public static string RootOf(string gridOperator) => $"Reading.{gridOperator}";
}

/// <summary>Quotes a price with the tariffs of the day.</summary>
internal sealed class QuoteDesk(byte[] tariffs)
{
    // Loads the module for each quote. Loading from bytes never finds the copy that is loaded already.
    public double Quote(double kilowattHours) => TariffCompiler.PriceOf(Assembly.Load(tariffs))(kilowattHours);
}

/// <summary>Loads a tariff module so that it can be unloaded again.</summary>
internal sealed class TariffContext() : AssemblyLoadContext("tariffs", isCollectible: true)
{
    protected override Assembly? Load(AssemblyName assemblyName) => null;
}

/// <summary>Checks a tariff module before it is published: runs its formula and unloads it.</summary>
internal static class TariffCheck
{
    public const string ReportList = nameof(Checked);

    // The types that were checked, for the report at the end of the day. A type holds the assembly it is of.
    private static readonly List<Type> Checked = [];

    public static bool Run(string path, bool keepForReport)
    {
        var context = new TariffContext();
        Assembly tariffs = context.LoadFromAssemblyPath(path);
        bool passes = TariffCompiler.PriceOf(tariffs)(0) >= 0;
        if (keepForReport)
        {
            Checked.Add(tariffs.GetType(TariffCompiler.TypeName, throwOnError: true)!);
        }

        context.Unload();
        return passes;
    }
}

/// <summary>Tells the grid operators of customers who move in, with one serializer for each operator's root.</summary>
internal static class MoveInExport
{
    private static readonly ConcurrentDictionary<string, XmlSerializer> Serializers = new();

    public static string Write(string gridOperator, MoveIn moveIn)
    {
        XmlSerializer serializer = Serializers.GetOrAdd(gridOperator, static o => new XmlSerializer(typeof(MoveIn), new XmlRootAttribute($"MoveIn.{o}")));
        using var writer = new StringWriter(CultureInfo.InvariantCulture);
        serializer.Serialize(writer, moveIn);
        return writer.ToString();
    }
}

/// <summary>The contracts of customers with a price of their own, each a compiled formula.</summary>
internal sealed class ContractBook
{
    private readonly Dictionary<string, Func<double, double>> _prices = [];

    public int Count => _prices.Count;

    public void Add(string customer, double pricePerKilowattHour, double standingCharge) =>
        _prices[customer] = TariffCompiler.PriceOf(Assembly.Load(TariffCompiler.Compile(pricePerKilowattHour, standingCharge)));

    public double Price(string customer, double kilowattHours) => _prices[customer](kilowattHours);
}
