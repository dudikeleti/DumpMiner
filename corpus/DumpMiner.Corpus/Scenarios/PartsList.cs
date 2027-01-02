// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Collections.Concurrent;
using System.Data;
using System.Runtime.CompilerServices;
using System.Xml.Linq;

namespace DumpMiner.Corpus.Scenarios.PartsList;

/// <summary>What a supplier's parts list says about the supplier.</summary>
internal sealed class Leaflet(XElement address)
{
    public XElement Address { get; } = address;

    /// <summary>Reads a parts list and keeps its leaflet, and one of its parts, for good.</summary>
    /// <param name="sections">How many sections the list has.</param>
    /// <param name="parts">How many parts each section has.</param>
    /// <param name="note">What the text of its last part ends with.</param>
    /// <param name="read">Set once the list is read.</param>
    [MethodImpl(MethodImplOptions.NoInlining)]
    public static void ReadAndWait(int sections, int parts, string note, ManualResetEventSlim read)
    {
        XElement list = new(
            "partsList",
            new XElement("address", "Dock 4"),
            Enumerable.Range(0, sections).Select(section => new XElement("section", Enumerable.Range(section * parts, parts).Select(i =>
                new XElement("part", new XElement("name", $"bolt {i}"), new XElement("note", i == (sections * parts) - 1 ? $"kept by a part: {note}" : $"box {i}"))))));
        var leaflet = new Leaflet(list.Element("address")!);
        XElement shown = list.Element("section")!.Elements().First();
        list = shown;
        read.Set();
        Thread.Sleep(Timeout.Infinite);
        GC.KeepAlive(leaflet);
        GC.KeepAlive(list);
    }
}

/// <summary>Keeps the notes of each thread, and the pages that wait for a printer.</summary>
internal static class Workbench
{
    private static readonly TaskCompletionSource Printer = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public static readonly ThreadLocal<string[]> Notes = new();

    public static readonly List<Task<int>> Printing = [];

    public static async Task<int> PrintAsync(ArraySegment<string> pages)
    {
        await Printer.Task;
        return pages.Count;
    }
}

/// <summary>Cartridges to use again.</summary>
internal sealed class InkStore
{
    public static readonly InkStore Instance = new();

    private readonly ConcurrentBag<string> _spare = [];

    public void Return(string cartridge) => _spare.Add(cartridge);
}

/// <summary>The prices that a grid shows.</summary>
internal sealed class PriceGrid
{
    public static readonly PriceGrid Instance = new();

    private readonly DataTable _prices = new("prices");

    public PriceGrid() => _prices.Columns.Add("part", typeof(string));

    public void Add(string part)
    {
        for (int i = 0; i < 100; i++)
        {
            _prices.Rows.Add($"washer {i}");
        }

        _prices.Rows.Add(part);
        _prices.AcceptChanges();
    }
}
