// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Text.Json.Nodes;

namespace DumpMiner.Corpus.Scenarios;

/// <summary>
/// Control case: structs of each layout the runtime makes differently, as fields, as array elements and boxed, and
/// classes whose method tables differ in their flags, so that a dump shows each method table and each struct's shape
/// next to the declarations that made them.
/// </summary>
internal sealed class TypeLayoutsScenario : Scenario
{
    public override string Name => "type-layouts";

    public override string Title => "Method tables and struct layouts of each kind (control)";

    public override string Description =>
        "Layouts.Holder holds, as fields and as arrays, a sequential struct with a byte, a reference and a short, a struct " +
        "with explicit offsets whose fields overlap, a struct packed to 1 byte, and a struct that holds two others inline, " +
        "one of them with a reference; Holder.Boxes holds a boxed copy of each. Holder also holds a nullable int, a class " +
        "with a finalizer, a class that implements an interface, and an object of a type defined in an assembly that can be " +
        "unloaded. Nothing is wrong.";

    public override string Problem => "none";

    public override IReadOnlyList<ExpectedFinding> Expected(JsonObject facts) => [];

    public override JsonObject Arrange(ScenarioContext context)
    {
        Layouts.Holder.Current = new Layouts.Holder();

        return new JsonObject
        {
            ["holderType"] = typeof(Layouts.Holder).FullName,
            ["structs"] = new JsonArray(
                typeof(Layouts.Padded).FullName,
                typeof(Layouts.Overlay).FullName,
                typeof(Layouts.Packed).FullName,
                typeof(Layouts.Small).FullName,
                typeof(Layouts.Mixed).FullName,
                typeof(Layouts.Nested).FullName),
            ["finalizableType"] = typeof(Layouts.Ticket).FullName,
            ["interfaceType"] = typeof(Layouts.IShape).FullName,
            ["implementingType"] = typeof(Layouts.Circle).FullName,
            ["collectibleType"] = Layouts.Collectibles.TypeName,
        };
    }
}
