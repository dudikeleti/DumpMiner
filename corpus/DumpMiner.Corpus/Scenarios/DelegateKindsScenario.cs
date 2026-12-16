// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Globalization;
using System.Reflection;
using System.Reflection.Emit;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using DumpMiner.Corpus.Scenarios.Discounts;

namespace DumpMiner.Corpus.Scenarios;

/// <summary>Control case: a process that keeps one delegate of each kind, whose methods and targets the labels give.</summary>
internal sealed partial class DelegateKindsScenario : Scenario
{
    public override string Name => "delegate-kinds";

    public override string Title => "Delegates of every kind (control)";

    public override string Description =>
        "A discount engine keeps, in static fields of RuleBook, one delegate of each kind: an instance method of the " +
        "generic class PriceRule<String, Object>; a multicast delegate that calls a lambda that captures nothing, an " +
        "instance method and a static method; an instance method of another class; lambdas that capture a local " +
        "variable, a field, and both; the static extension method Enumerable.Take bound to the sequence it extends; " +
        "an instance method and a virtual method with no object bound, which each call passes first; two compiled " +
        "expressions, methods emitted at run time that are bound to their closures, one of which ran once; and a " +
        "delegate made for a function pointer, which calls the function through a stub. No other method ran. There is " +
        "no problem to find; any finding on this dump is a false positive.";

    public override string Problem => "none";

    public override IReadOnlyList<ExpectedFinding> Expected(JsonObject facts) => [];

    public override JsonObject Arrange(ScenarioContext context)
    {
        new PriceRule<string, object>().Register();
        return new JsonObject
        {
            ["delegates"] = new JsonArray(
                Held(nameof(RuleBook.Normalize), RuleBook.Normalize!),
                Held(nameof(RuleBook.Pipeline), RuleBook.Pipeline!),
                Held(nameof(RuleBook.Format), RuleBook.Format!),
                Held(nameof(RuleBook.ByLocal), RuleBook.ByLocal!),
                Held(nameof(RuleBook.ByField), RuleBook.ByField!),
                Held(nameof(RuleBook.ByFieldAndLocal), RuleBook.ByFieldAndLocal!),
                Held(nameof(RuleBook.CountTo), RuleBook.CountTo!),
                Held(nameof(RuleBook.FormatAny), RuleBook.FormatAny!),
                Held(nameof(RuleBook.FormatAnyVirtual), RuleBook.FormatAnyVirtual!),
                Held(nameof(RuleBook.Compiled), RuleBook.Compiled!),
                Held(nameof(RuleBook.CompiledAndCalled), RuleBook.CompiledAndCalled!),
                Native(nameof(RuleBook.Native), RuleBook.NativeFunction)),
        };
    }

    /// <summary>The static field that holds a delegate, and the method and target of each delegate it calls.</summary>
    private static JsonObject Held(string field, Delegate held) => new()
    {
        ["field"] = $"{typeof(RuleBook).FullName}.{field}",
        ["calls"] = new JsonArray([.. held.GetInvocationList().Select(Call)]),
    };

    /// <summary>The static field that holds a delegate made for a function pointer, and the function it calls.</summary>
    private static JsonObject Native(string field, nint function) => new()
    {
        ["field"] = $"{typeof(RuleBook).FullName}.{field}",
        ["calls"] = new JsonArray(new JsonObject
        {
            ["method"] = null,
            ["token"] = null,
            ["module"] = null,
            ["isStatic"] = null,
            ["dynamic"] = false,
            ["nativeFunction"] = string.Create(CultureInfo.InvariantCulture, $"0x{function:x}"),
            ["targetType"] = null,
        }),
    };

    private static JsonObject Call(Delegate entry)
    {
        // Read from a copy: reading a delegate's method makes it keep a MethodInfo, which the delegates the dump holds
        // must not, as most delegates of a program do not.
        var copy = (Delegate)entry.Clone();
        MethodInfo method = copy.Method;
        bool dynamic = method is DynamicMethod;
        return new JsonObject
        {
            ["method"] = method.Name,
            ["token"] = dynamic ? null : string.Create(CultureInfo.InvariantCulture, $"0x{method.MetadataToken:x8}"),
            ["module"] = dynamic ? null : method.Module.Name,
            ["isStatic"] = method.IsStatic,
            ["dynamic"] = dynamic,
            ["nativeFunction"] = null,
            ["targetType"] = copy.Target is { } target ? DumpName(target.GetType()) : null,
        };
    }

    [GeneratedRegex("`[0-9]+")]
    private static partial Regex Arity();

    /// <summary>A type's name as a dump names it: <c>Namespace.Outer+Inner</c>, with type arguments as <c>&lt;A, B&gt;</c>.</summary>
    private static string DumpName(Type type)
    {
        if (!type.IsGenericType)
        {
            return type.FullName!;
        }

        // A type nested in a generic type has its arguments; the dump gives them to the type that declares them.
        if (type.DeclaringType is { IsGenericType: true } outer && type.GetGenericTypeDefinition().GetGenericArguments().Length == outer.GetGenericArguments().Length)
        {
            return $"{DumpName(outer.MakeGenericType(type.GetGenericArguments()))}+{type.Name}";
        }

        string definition = Arity().Replace(type.GetGenericTypeDefinition().FullName!, string.Empty);
        return $"{definition}<{string.Join(", ", type.GetGenericArguments().Select(DumpName))}>";
    }
}
