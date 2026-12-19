// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Globalization;
using DumpMiner.Analysis;
using DumpMiner.Dumps;

namespace DumpMiner.Tests.Corpus;

/// <summary>
/// Every GC handle of every corpus dump, found in the handle table's memory where handletablepriv.h lays it out: the
/// memory must agree with what the runtime says of each handle, or the handle is not described.
/// </summary>
public sealed class HandleTableTests
{
    public static TheoryData<string> Cases => CorpusCase.Ids();

    [Theory]
    [MemberData(nameof(Cases))]
    public void Each_handle_is_a_slot_of_a_block_of_its_kind_that_holds_its_object(string id)
    {
        var corpusCase = CorpusCase.Load(id);
        using var session = DumpSession.Open(corpusCase.DumpPath, corpusCase.OpenOptions, TestContext.Current.CancellationToken);
        int pointerSize = session.Runtime!.DataTarget.DataReader.PointerSize;
        HandleReport report = HandleTable.Take(session, TestContext.Current.CancellationToken).Report(new HandleOptions { Top = 0 });
        Dictionary<string, HandleTableSegment> segments = report.Segments!.ToDictionary(s => s.Address, StringComparer.Ordinal);
        Assert.NotEmpty(report.Handles!.Items);
        int weakInteriorPointers = 0;

        foreach (GCHandleEntry handle in report.Handles.Items)
        {
            HandleSlot slot = handle.Slot ?? throw new Xunit.Sdk.XunitException($"The table's memory does not agree with the {handle.Kind} handle {handle.Address}.");
            ulong address = Parse(handle.Address);
            Assert.Equal(address & ~0xFFFFul, Parse(slot.Segment));
            Assert.Equal((int)(((address & 0xFFFF) - 0x1000) / (ulong)pointerSize), slot.Index);
            Assert.Equal(slot.Index / 64, slot.Block);
            if (handle.Target is { } target)
            {
                Assert.Equal(target.Address, slot.Value);
            }

            Assert.Equal(Parse(slot.Segment) + HandleTableMemory.BlockTypesOffset(pointerSize) + (ulong)slot.Block, Parse(slot.BlockTypeAddress));

            // The segment's header gives the handle's block the handle's type, and a dependent handle's block a data
            // block whose slot at the same index holds the dependent object.
            HandleTableSegment segment = segments[slot.Segment];
            Assert.Equal(slot.BlockType, segment.BlockTypes[slot.Block]);
            if (handle.Kind == GCHandleKind.Dependent)
            {
                Assert.Equal(segment.DataBlocks[slot.Block], slot.DataBlock);
                if (handle.Dependent is { } dependent)
                {
                    Assert.Equal(dependent.Address, slot.DataValue);
                }

                Assert.Equal(Parse(slot.Segment) + 0x1000 + (ulong)(((slot.DataBlock!.Value * 64) + (slot.Index % 64)) * pointerSize), Parse(slot.DataSlot!));

                // handletableconstants.h: a data block's type is HNDTYPE_INTERNAL_DATABLOCK, the last internal type: 11,
                // or 12 from .NET 10, which made room for a new handle type.
                Assert.Equal(!corpusCase.IsNetFramework && corpusCase.RuntimeMajorVersion >= 10 ? 12 : 11, segment.BlockTypes[slot.DataBlock.Value]);
            }

            // A weak interior pointer handle's data slot holds the address of a pointer that the garbage collector keeps
            // pointing to the handle's object, or into it.
            if (handle is { Kind: GCHandleKind.WeakInteriorPointer, Target: { } held, TargetSize: { } size })
            {
                Assert.True(session.Runtime.DataTarget.DataReader.ReadPointer(Parse(slot.DataValue!), out ulong interior));
                Assert.InRange(interior, Parse(held.Address), Parse(held.Address) + (ulong)size - 1);
                weakInteriorPointers++;
            }
        }

        // The runtime makes one for a collectible type's RuntimeType from .NET 9 (loaderallocator.cpp), and the
        // type-layouts scenario loads one.
        if (corpusCase.Scenario == "type-layouts" && !corpusCase.IsNetFramework && corpusCase.RuntimeMajorVersion >= 9)
        {
            Assert.NotEqual(0, weakInteriorPointers);
        }

        // Each listed segment is one that holds a listed handle.
        Assert.Equal(report.Handles.Items.Select(h => h.Slot!.Segment).Distinct().Order(StringComparer.Ordinal), segments.Keys.Order(StringComparer.Ordinal));
    }

    private static ulong Parse(string address) => ulong.Parse(address.AsSpan(2), NumberStyles.HexNumber, CultureInfo.InvariantCulture);
}
