// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Globalization;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text.Json.Nodes;

namespace DumpMiner.Corpus.Scenarios;

/// <summary>
/// Control case: arrays and strings of each shape the runtime lays out differently, and a GC handle of each kind a
/// program makes, so that a dump shows each layout and each handle next to the values that made them.
/// </summary>
internal sealed class MemoryShapesScenario : Scenario
{
    private static readonly ConditionalWeakTable<Shapes.Tag, Shapes.Attached> Attachments = new();
    private static readonly List<GCHandle> Handles = [];

    public override string Name => "memory-shapes";

    public override string Title => "Arrays, strings and GC handles of each shape (control)";

    public override string Description =>
        "Shapes.Cabinet holds a two-dimensional int array whose indexes start at 5 and 10, a long array of one dimension " +
        "whose index starts at 7 (long[*]), a three-dimensional byte array, a jagged array, an array of structs, arrays " +
        "of references, a 5-byte array, a string with a character outside the Basic Multilingual Plane, and an empty " +
        "string. Shapes.Unfilled has fields of a type that is never loaded. The program holds a strong, a pinned, a weak and a resurrection-tracking weak GC handle, and a " +
        "ConditionalWeakTable entry, which the runtime keeps in a dependent handle. Nothing is wrong.";

    public override string Problem => "none";

    public override IReadOnlyList<ExpectedFinding> Expected(JsonObject facts) => [];

    public override JsonObject Arrange(ScenarioContext context)
    {
        GC.KeepAlive(Shapes.Unfilled.Current);
        var cabinet = Shapes.Cabinet.Current = new Shapes.Cabinet();
        GCHandle strong = Keep(GCHandle.Alloc(cabinet.Strong, GCHandleType.Normal));
        GCHandle pinned = Keep(GCHandle.Alloc(cabinet.Buffer, GCHandleType.Pinned));
        GCHandle weak = Keep(GCHandle.Alloc(cabinet.Weak, GCHandleType.Weak));
        GCHandle tracked = Keep(GCHandle.Alloc(cabinet.Tracked, GCHandleType.WeakTrackResurrection));
        Attachments.Add(cabinet.Key, new Shapes.Attached(4));

        return new JsonObject
        {
            ["cabinetType"] = typeof(Shapes.Cabinet).FullName,
            // GCHandle.ToIntPtr: the address of the handle's slot in the handle table, with bit 0 set for a pinned handle.
            ["handles"] = new JsonObject
            {
                ["strong"] = Hex(strong),
                ["pinned"] = Hex(pinned),
                ["weak"] = Hex(weak),
                ["weakTrackResurrection"] = Hex(tracked),
            },
        };
    }

    private static GCHandle Keep(GCHandle handle)
    {
        Handles.Add(handle);
        return handle;
    }

    private static string Hex(GCHandle handle) => "0x" + GCHandle.ToIntPtr(handle).ToInt64().ToString("x", CultureInfo.InvariantCulture);
}
