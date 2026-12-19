// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Buffers.Binary;
using System.Runtime.InteropServices;
using DumpMiner.Analysis;

namespace DumpMiner.Tests.Analysis;

// Method tables written byte by byte as methodtable.h and gcdesc.h of each runtime lay them out: the formats no dump of
// the corpus has, .NET Framework and .NET Core 1 to 2.1, and the cases a dump has rarely.
public sealed class MethodTableLayoutTests
{
    private const ulong Table = 0x7f00_0000_1000;
    private static readonly MethodTableLayouts.Platform LinuxX64 = new(Architecture.X64, OSPlatform.Linux);
    private static readonly MethodTableLayouts.Platform WindowsX64 = new(Architecture.X64, OSPlatform.Windows);
    private static readonly MethodTableLayouts.Platform WindowsX86 = new(Architecture.X86, OSPlatform.Windows);

    [Fact]
    public void A_net11_class_with_references_has_its_gc_descriptor_in_front_and_the_fixed_part_after()
    {
        var source = new Source(8, LinuxX64);
        // A sealed class with a finalizer and 5 references from +8 in an object of 88 bytes; token 0x02000328, a cctor.
        source.Pointer(Table - 24, unchecked((ulong)(40L - 88)));
        source.Pointer(Table - 16, 8);
        source.Pointer(Table - 8, 1);
        source.Fixed(Table, flags: 0x0110_0000, baseSize: 88, flags2: (0x328u << 8) | 0x40, virtuals: 4, interfaces: 0,
            parent: 0x7f00_0000_2000, module: 0x7f00_0000_9000, data: 0x7f00_0000_5000, union: 0x7f00_0000_6000, slot1: 0, slot2: 0x7f00_0000_7000);
        source.Types[0x7f00_0000_2000] = "System.Runtime.ConstrainedExecution.CriticalFinalizerObject";
        source.Modules[0x7f00_0000_9000] = "System.Private.CoreLib.dll";

        MethodTableLayout layout = Read(source, MethodTableFormat.Net11);

        Assert.Equal(MethodTableCategory.Class, layout.Category);
        Assert.Equal(
            [
                (-24L, MethodTablePartKind.GcSeriesSize, "series[0].seriessize"),
                (-16L, MethodTablePartKind.GcSeriesOffset, "series[0].startoffset"),
                (-8L, MethodTablePartKind.GcSeriesCount, "NumSeries"),
                (0L, MethodTablePartKind.Flags, "m_dwFlags"),
                (4L, MethodTablePartKind.BaseSize, "m_BaseSize"),
                (8L, MethodTablePartKind.Flags2AndToken, "m_dwFlags2"),
                (12L, MethodTablePartKind.VirtualCount, "m_wNumVirtuals"),
                (14L, MethodTablePartKind.InterfaceCount, "m_wNumInterfaces"),
                (16L, MethodTablePartKind.Parent, "m_pParentMethodTable"),
                (24L, MethodTablePartKind.Module, "m_pModule"),
                (32L, MethodTablePartKind.AuxiliaryData, "m_pAuxiliaryData"),
                (40L, MethodTablePartKind.ClassOrCanonical, "m_pEEClass"),
                (48L, MethodTablePartKind.Unused, "m_pPerInstInfo"),
                (56L, MethodTablePartKind.InterfaceMap, "m_pInterfaceMap"),
            ],
            layout.Parts.Select(p => (p.Offset, p.Kind, p.Member)));
        Assert.Equal(new GcSeries(8, 40, -48, null), Assert.Single(layout.GcDescriptor!.Series));
        Assert.False(layout.GcDescriptor.Repeats);
        Assert.Equal("0xffffffffffffffd0", layout.Parts[0].Value);
        Assert.Equal("0x00000058", Part(layout, MethodTablePartKind.BaseSize).Value);
        Assert.Equal("System.Runtime.ConstrainedExecution.CriticalFinalizerObject", Part(layout, MethodTablePartKind.Parent).TargetName);
        Assert.Equal("System.Private.CoreLib.dll", Part(layout, MethodTablePartKind.Module).TargetName);
        Assert.Equal(1, Bit(layout, MethodTablePartKind.Flags, MethodTableBit.Finalizer));
        Assert.Equal(1, Bit(layout, MethodTablePartKind.Flags, MethodTableBit.ContainsPointers));
        Assert.Equal(0x328, Bit(layout, MethodTablePartKind.Flags2AndToken, MethodTableBit.Token));
        Assert.Equal(1, Bit(layout, MethodTablePartKind.Flags2AndToken, MethodTableBit.ClassConstructor));
        // The bytes run from the descriptor's first to the fixed part's last, lowest address first.
        Assert.Equal((24 + 64) * 2, layout.Bytes!.Length);
        Assert.StartsWith("d0ffffffffffffff", layout.Bytes, StringComparison.Ordinal);
    }

    [Fact]
    public void An_array_of_structs_repeats_one_run_of_references_for_each_element()
    {
        var source = new Source(8, LinuxX64);
        // Mixed[] of .NET 11: elements of 24 bytes from +16, each a reference at its start, then 16 bytes to skip.
        source.Pointer(Table - 24, 1UL | (16UL << 32));
        source.Pointer(Table - 16, 16);
        source.Pointer(Table - 8, unchecked((ulong)-1L));
        source.Fixed(Table, flags: 0x810a_0018, baseSize: 24, flags2: 0, virtuals: 4, interfaces: 7,
            parent: 0x7f00_0000_2000, module: 0x7f00_0000_9000, data: 0x7f00_0000_5000, union: 0x7f00_0000_6001, slot1: 0x7f00_0000_8000, slot2: 0x7f00_0000_7000);

        MethodTableLayout layout = Read(source, MethodTableFormat.Net11, elementType: "Probe.Mixed");

        Assert.Equal(MethodTableCategory.SingleDimensionArray, layout.Category);
        Assert.True(layout.GcDescriptor!.Repeats);
        Assert.Equal(new GcSeries(16, 8, 1, 16), Assert.Single(layout.GcDescriptor.Series));
        Assert.Equal([MethodTablePartKind.GcRepeatingRun, MethodTablePartKind.GcSeriesOffset, MethodTablePartKind.GcSeriesCount], layout.Parts.Take(3).Select(p => p.Kind));
        Assert.Equal(24, Bit(layout, MethodTablePartKind.Flags, MethodTableBit.ComponentSize));
        Assert.Equal(1, Bit(layout, MethodTablePartKind.Flags, MethodTableBit.HasComponentSize));
        MethodTablePart element = Part(layout, MethodTablePartKind.ElementType);
        Assert.Equal((48L, "m_ElementTypeHnd", "Probe.Mixed"), (element.Offset, element.Member, element.TargetName));
        // The canonical method table, tagged with bit 0 from .NET 7.
        MethodTablePart canonical = Part(layout, MethodTablePartKind.ClassOrCanonical);
        Assert.Equal(("m_pCanonMT", "0x7f0000006000"), (canonical.Member, canonical.Target));
        // An array's reference run covers its elements, whatever its length: no size of its own.
        source.Pointer(Table - 24, unchecked((ulong)-24L));
        source.Pointer(Table - 16, 16);
        source.Pointer(Table - 8, 1);
        Assert.Equal(new GcSeries(16, null, -24, null), Assert.Single(Read(source, MethodTableFormat.Net11).GcDescriptor!.Series));
    }

    [Fact]
    public void A_32_bit_repeating_run_reads_its_counts_as_unsigned_half_pointers()
    {
        var source = new Source(4, WindowsX86);
        source.Pointer(Table - 12, 2u | (0x8000u << 16));
        source.Pointer(Table - 8, 8);
        source.Pointer(Table - 4, unchecked((uint)-1));
        source.Fixed(Table, flags: 0x810a_0008, baseSize: 12, flags2: 0, virtuals: 4, interfaces: 0, parent: 0x2000, module: 0x9000, data: 0x5000, union: 0x6001, slot1: 0x8000, slot2: 0x7000);

        MethodTableLayout layout = Read(source, MethodTableFormat.Net8);

        Assert.Equal(new GcSeries(8, 8, 2, 0x8000), Assert.Single(layout.GcDescriptor!.Series));
        Assert.Equal(4, layout.PointerSize);
        Assert.Equal(40, layout.Parts.Where(p => p.Offset >= 0).Sum(p => p.Size));
    }

    [Fact]
    public void A_framework_table_finds_an_indirect_parent_and_a_canonical_table_through_their_cells()
    {
        var source = new Source(8, WindowsX64);
        // An NGen image's table: the parent pointer leads to a cell at +16 from it, the tag 3 to a cell that holds the
        // canonical table (methodtable.h of .NET Core 1.0, which .NET Framework 4.6 shares).
        const ulong Cell = 0x7f00_0000_3000;
        source.Pointer(Cell + 16, 0x7f00_0000_2000);
        source.Pointer(0x7f00_0000_4000, 0x7f00_0000_6000);
        source.Fixed(Table, flags: 0x0080_0000, baseSize: 24, flags2: 0x0002, virtuals: 4, interfaces: 1,
            parent: Cell, module: 0x7f00_0000_9000, data: 0x7f00_0000_5000, union: 0x7f00_0000_4003, slot1: 0, slot2: 0x7f00_0000_7000);
        source.Types[0x7f00_0000_2000] = "System.Object";
        source.Types[0x7f00_0000_6000] = "System.Collections.Generic.List`1[[System.__Canon, mscorlib]]";

        MethodTableLayout layout = Read(source, MethodTableFormat.Framework);

        MethodTablePart parent = Part(layout, MethodTablePartKind.Parent);
        Assert.Equal(("0x7f0000003000", "0x7f0000002000", "System.Object"), (parent.Value, parent.Target, parent.TargetName));
        Assert.Equal(1, Bit(layout, MethodTablePartKind.Flags, MethodTableBit.IndirectParent));
        MethodTablePart canonical = Part(layout, MethodTablePartKind.ClassOrCanonical);
        Assert.Equal(("m_pCanonMT", "0x7f0000006000"), (canonical.Member, canonical.Target));
        Assert.StartsWith("System.Collections.Generic.List`1", canonical.TargetName, StringComparison.Ordinal);
        Assert.Equal("m_pLoaderModule", Part(layout, MethodTablePartKind.Module).Member);
        Assert.Equal(MethodTablePartKind.Flags2, layout.Parts.Single(p => p.Offset == 8).Kind);
        Assert.Equal(MethodTablePartKind.Token, layout.Parts.Single(p => p.Offset == 10).Kind);
    }

    [Fact]
    public void Core_2_1_stores_the_loader_module_as_its_distance_from_the_slot()
    {
        var source = new Source(8, LinuxX64);
        const ulong Module = 0x7f00_0000_0040;
        ulong delta = unchecked(Module - (Table + 24));
        source.Fixed(Table, flags: 0, baseSize: 24, flags2: 0, virtuals: 4, interfaces: 0, parent: 0x7f00_0000_2000, module: delta, data: 0x7f00_0000_5000, union: 0x7f00_0000_6000, slot1: 0, slot2: 0);
        source.Modules[Module] = "System.Private.CoreLib.dll";

        MethodTablePart module = Part(Read(source, MethodTableFormat.Core21), MethodTablePartKind.Module);
        Assert.Equal(("0x7f0000000040", "System.Private.CoreLib.dll"), (module.Target, module.TargetName));
        // .NET Core 3.0 stores the address itself: the runtime is built without NGen support from then.
        Assert.Null(Part(Read(source, MethodTableFormat.Core3), MethodTablePartKind.Module).Target);
    }

    [Fact]
    public void From_net10_a_nullable_keeps_its_value_fields_size_and_offset_in_the_interface_maps_place()
    {
        var source = new Source(8, LinuxX64);
        source.Fixed(Table, flags: 0x0005_0000, baseSize: 24, flags2: 0x10 << 8, virtuals: 4, interfaces: 0, parent: 0x7f00_0000_2000, module: 0x7f00_0000_9000, data: 0x7f00_0000_5000, union: 0x7f00_0000_6000, slot1: 0x7f00_0000_8000, slot2: (4UL << 32) | 4);

        MethodTableLayout layout = Read(source, MethodTableFormat.Net10);
        MethodTablePart nullable = Part(layout, MethodTablePartKind.NullableValue);
        Assert.Equal((56L, "m_encodedNullableUnboxData"), (nullable.Offset, nullable.Member));
        Assert.Equal([(63, 32, MethodTableBit.NullableValueSize, 4L), (31, 0, MethodTableBit.NullableValueOffset, 4L)], nullable.Bits!.Select(b => (b.High, b.Low, b.Meaning, b.Value)));
        // .NET 9 has the interface map there.
        Assert.Equal(MethodTablePartKind.InterfaceMap, Read(source, MethodTableFormat.Net9).Parts[^1].Kind);
    }

    // Before .NET 9 each of the two last pointers holds what the flags give it, in the order of the flags, else the first
    // optional member that has no place: methodtable.cpp MultipurposeSlotOffset.
    [Theory]
    [InlineData(0x0000, MethodTablePartKind.Unused, "m_pMultipurposeSlot1", MethodTablePartKind.Unused, "m_pMultipurposeSlot2")]
    [InlineData(0x0002, MethodTablePartKind.Unused, "m_pMultipurposeSlot1", MethodTablePartKind.InterfaceMap, "m_pInterfaceMap")]
    [InlineData(0x0006, MethodTablePartKind.OptionalMember, "m_pDispatchMap", MethodTablePartKind.InterfaceMap, "m_pInterfaceMap")]
    [InlineData(0x0004, MethodTablePartKind.OptionalMember, "m_pDispatchMap", MethodTablePartKind.Unused, "m_pMultipurposeSlot2")]
    [InlineData(0x000C, MethodTablePartKind.OptionalMember, "m_pDispatchMap", MethodTablePartKind.OptionalMember, "m_pNonVirtualSlots")]
    [InlineData(0x0007, MethodTablePartKind.PerInstanceInfo, "m_pPerInstInfo", MethodTablePartKind.InterfaceMap, "m_pInterfaceMap")]
    [InlineData(0x0011, MethodTablePartKind.PerInstanceInfo, "m_pPerInstInfo", MethodTablePartKind.OptionalMember, "m_pModuleOverride")]
    public void Before_net9_the_multipurpose_slots_hold_what_the_flags_give_them(int flags2, MethodTablePartKind first, string firstMember, MethodTablePartKind second, string secondMember)
    {
        var source = new Source(8, LinuxX64);
        source.Fixed(Table, flags: 0, baseSize: 24, flags2: (uint)flags2, virtuals: 4, interfaces: 0, parent: 0x7f00_0000_2000, module: 0x7f00_0000_9000, data: 0x7f00_0000_5000, union: 0x7f00_0000_6000, slot1: 0x7f00_0000_8000, slot2: 0x7f00_0000_7000);

        MethodTableLayout layout = Read(source, MethodTableFormat.Net8);

        Assert.Equal([(first, firstMember), (second, secondMember)], layout.Parts.TakeLast(2).Select(p => (p.Kind, p.Member)));
    }

    [Theory]
    [InlineData(0xF, MethodTableFormat.Framework, MethodTableCategory.AsyncPin)]
    [InlineData(0xF, MethodTableFormat.Core21, MethodTableCategory.AsyncPin)]
    [InlineData(0xF, MethodTableFormat.Core3, MethodTableCategory.Other)]
    [InlineData(0x2, MethodTableFormat.Framework, MethodTableCategory.MarshalByRef)]
    [InlineData(0x2, MethodTableFormat.Net8, MethodTableCategory.Other)]
    [InlineData(0x6, MethodTableFormat.Net11, MethodTableCategory.PrimitiveValueType)]
    [InlineData(0xA, MethodTableFormat.Net6, MethodTableCategory.SingleDimensionArray)]
    [InlineData(0xC, MethodTableFormat.Core1, MethodTableCategory.Interface)]
    public void The_category_bits_name_what_the_runtime_of_the_format_defines(uint bits, MethodTableFormat format, MethodTableCategory category) =>
        Assert.Equal(category, MethodTableLayouts.CategoryOf(bits << 16, format));

    [Theory]
    [InlineData(false, "11.0.1", null, MethodTableFormat.Net11, true)]
    [InlineData(false, "10.0.0-rc.2.25502.107", null, MethodTableFormat.Net10, true)]
    [InlineData(false, "9.0.11", null, MethodTableFormat.Net9, true)]
    [InlineData(false, "3.1.32", null, MethodTableFormat.Core3, true)]
    [InlineData(false, "2.2.8", null, MethodTableFormat.Core21, true)]
    [InlineData(false, "2.0.9", null, MethodTableFormat.Core20, true)]
    [InlineData(false, "1.1.13", null, MethodTableFormat.Core1, true)]
    [InlineData(false, null, "8.0.24.52809", MethodTableFormat.Net8, true)]
    [InlineData(false, null, "4.700.22.55902", MethodTableFormat.Core3, true)]
    [InlineData(false, null, "4.6.28619.1", MethodTableFormat.Core21, false)]
    [InlineData(false, null, "0.0.0.0", MethodTableFormat.Net11, false)]
    [InlineData(true, null, "4.8.9290.0", MethodTableFormat.Framework, true)]
    public void The_format_follows_the_runtimes_version(bool framework, string? product, string? file, MethodTableFormat format, bool known) =>
        Assert.Equal((format, known), MethodTableLayouts.FormatOf(framework, product, file is null ? null : Version.Parse(file)));

    // Every bit of each word is in exactly one run, from the highest down, in every format, on every platform, with and
    // without a component size: a bit the runtime does not use is an unused run, never a gap.
    [Fact]
    public void Every_bit_of_the_flags_is_in_one_run()
    {
        MethodTableLayouts.Platform[] platforms = [LinuxX64, WindowsX64, WindowsX86, new(Architecture.Arm, OSPlatform.Linux), new(Architecture.Arm64, OSPlatform.OSX)];
        foreach (MethodTableFormat format in Enum.GetValues<MethodTableFormat>().Where(f => f != MethodTableFormat.Unknown))
        {
            foreach (MethodTableLayouts.Platform platform in platforms)
            {
                foreach (uint flags in new uint[] { 0, 0x8000_0002, 0x000C_0000 })
                {
                    AssertCovers(MethodTableLayouts.FlagBits(flags, format, MethodTableLayouts.CategoryOf(flags, format), platform), 31);
                }

                AssertCovers(MethodTableLayouts.Flags2Bits(0xFFFF_FFFF, format, platform), format >= MethodTableFormat.Net9 ? 31 : 15);
            }
        }

        static void AssertCovers(List<MethodTableBits> runs, int highest)
        {
            int next = highest;
            foreach (MethodTableBits run in runs)
            {
                Assert.Equal(next, run.High);
                Assert.True(run.Low <= run.High);
                next = run.Low - 1;
            }

            Assert.Equal(-1, next);
        }
    }

    // Bits that moved: the finalizer's critical flag, ICastable, IDynamicInterfaceCastable, the collectible flag.
    [Theory]
    [InlineData(MethodTableFormat.Net8, 0x0800_0000u, MethodTableBit.CriticalFinalizer)]
    [InlineData(MethodTableFormat.Net9, 0x0000_0002u, MethodTableBit.CriticalFinalizer)]
    [InlineData(MethodTableFormat.Net8, 0x0040_0000u, MethodTableBit.Castable)]
    [InlineData(MethodTableFormat.Net9, 0x0040_0000u, MethodTableBit.Castable)]
    [InlineData(MethodTableFormat.Net10, 0x0040_0000u, MethodTableBit.Unused)]
    [InlineData(MethodTableFormat.Net5, 0x0020_0000u, MethodTableBit.DynamicInterfaceCastable)]
    [InlineData(MethodTableFormat.Net9, 0x1000_0000u, MethodTableBit.DynamicInterfaceCastable)]
    [InlineData(MethodTableFormat.Core3, 0x0020_0000u, MethodTableBit.MarshalableOrGuidInfo)]
    [InlineData(MethodTableFormat.Net8, 0x1000_0000u, MethodTableBit.Collectible)]
    [InlineData(MethodTableFormat.Net9, 0x0020_0000u, MethodTableBit.Collectible)]
    [InlineData(MethodTableFormat.Net6, 0x0080_0000u, MethodTableBit.IndirectParent)]
    [InlineData(MethodTableFormat.Net7, 0x0080_0000u, MethodTableBit.Unused)]
    [InlineData(MethodTableFormat.Framework, 0x0000_0040u, MethodTableBit.ContextStatic)]
    [InlineData(MethodTableFormat.Core21, 0x0000_0080u, MethodTableBit.RemotingData)]
    [InlineData(MethodTableFormat.Core3, 0x0000_0080u, MethodTableBit.Unused)]
    public void A_set_bit_has_the_meaning_its_runtime_gives_it(MethodTableFormat format, uint flags, MethodTableBit meaning)
    {
        List<MethodTableBits> runs = MethodTableLayouts.FlagBits(flags, format, MethodTableCategory.Class, LinuxX64);
        Assert.Equal(meaning, Assert.Single(runs, r => r.Value != 0).Meaning);
    }

    private static MethodTableLayout Read(Source source, MethodTableFormat format, string? elementType = null) =>
        MethodTableLayouts.Read(source, Table, (format, true), elementType) ?? throw new InvalidOperationException("No layout.");

    private static MethodTablePart Part(MethodTableLayout layout, MethodTablePartKind kind) => layout.Parts.Single(p => p.Kind == kind);

    private static long Bit(MethodTableLayout layout, MethodTablePartKind kind, MethodTableBit meaning) => Part(layout, kind).Bits!.Single(b => b.Meaning == meaning).Value;

    private sealed class Source(int pointerSize, MethodTableLayouts.Platform platform) : MethodTableLayouts.MethodTableSource
    {
        private readonly Dictionary<ulong, byte> _bytes = [];

        public Dictionary<ulong, string> Types { get; } = [];

        public Dictionary<ulong, string> Modules { get; } = [];

        public override int PointerSize => pointerSize;

        public override MethodTableLayouts.Platform Platform => platform;

        public override bool Read(ulong address, Span<byte> buffer)
        {
            for (int i = 0; i < buffer.Length; i++)
            {
                if (!_bytes.TryGetValue(address + (ulong)i, out buffer[i]))
                {
                    return false;
                }
            }

            return true;
        }

        public override string? TypeName(ulong methodTable) => Types.GetValueOrDefault(methodTable);

        public override string? ModuleName(ulong module) => Modules.GetValueOrDefault(module);

        public void Pointer(ulong address, ulong value)
        {
            Span<byte> bytes = stackalloc byte[8];
            BinaryPrimitives.WriteUInt64LittleEndian(bytes, value);
            Write(address, bytes[..pointerSize]);
        }

        // The fixed part: before .NET 9 flags2 is 16 bits and the token the 16 above them, as m_wFlags2 and m_wToken.
        public void Fixed(ulong at, uint flags, uint baseSize, uint flags2, ushort virtuals, ushort interfaces, ulong parent, ulong module, ulong data, ulong union, ulong slot1, ulong slot2)
        {
            Span<byte> head = stackalloc byte[16];
            BinaryPrimitives.WriteUInt32LittleEndian(head, flags);
            BinaryPrimitives.WriteUInt32LittleEndian(head[4..], baseSize);
            BinaryPrimitives.WriteUInt32LittleEndian(head[8..], flags2);
            BinaryPrimitives.WriteUInt16LittleEndian(head[12..], virtuals);
            BinaryPrimitives.WriteUInt16LittleEndian(head[14..], interfaces);
            Write(at, head);
            ulong[] pointers = [parent, module, data, union, slot1, slot2];
            for (int i = 0; i < pointers.Length; i++)
            {
                Pointer(at + 16 + (ulong)(i * pointerSize), pointers[i]);
            }
        }

        private void Write(ulong address, ReadOnlySpan<byte> bytes)
        {
            for (int i = 0; i < bytes.Length; i++)
            {
                _bytes[address + (ulong)i] = bytes[i];
            }
        }
    }
}
