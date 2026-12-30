// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Globalization;
using System.Text.RegularExpressions;
using DumpMiner.Analysis;

namespace DumpMiner.Tests.Cli;

/// <summary>
/// The loader heaps, method tables, slots and static values of <c>runtime</c> are those SOS's <c>eeheap -loader</c>,
/// <c>dumpmt -md</c> and <c>dumpclass</c> print for each corpus dump of .NET.
/// </summary>
public sealed partial class SosAgreementTests
{
    // Types every .NET process loads: a class with thread-static and reference statics, one with interfaces, and a
    // struct whose statics the runtime keeps in boxes.
    private static readonly string[] RuntimeTypes = ["System.Threading.Thread", "System.String", "System.DateTime"];

    // The heap kinds of runtime as SOS names them; any other kind SOS prints is "other" here.
    private static readonly Dictionary<LoaderHeapKind, string> SosHeapKinds = new()
    {
        [LoaderHeapKind.LowFrequency] = "LowFrequencyHeap",
        [LoaderHeapKind.HighFrequency] = "HighFrequencyHeap",
        [LoaderHeapKind.Stub] = "StubHeap",
        [LoaderHeapKind.Executable] = "ExecutableHeap",
        [LoaderHeapKind.FixupPrecode] = "FixupPrecodeHeap",
        [LoaderHeapKind.StubPrecode] = "NewStubPrecodeHeap",
        [LoaderHeapKind.IndirectionCell] = "IndirectionCellHeap",
        [LoaderHeapKind.Lookup] = "LookupHeap",
        [LoaderHeapKind.Resolve] = "ResolveHeap",
        [LoaderHeapKind.Dispatch] = "DispatchHeap",
        [LoaderHeapKind.CacheEntry] = "CacheEntryHeap",
        [LoaderHeapKind.Vtable] = "VtableHeap",
        [LoaderHeapKind.Code] = "LoaderCodeHeap",
        [LoaderHeapKind.DynamicCode] = "HostCodeHeap",
        [LoaderHeapKind.Thunk] = "ThunkHeap",
    };

    private static readonly Dictionary<SlotCode, string> SosSlotCode = new()
    {
        [SlotCode.None] = "NONE",
        [SlotCode.Jit] = "JIT",
        [SlotCode.ReadyToRun] = "PreJIT",
        [SlotCode.Runtime] = "FCALL",
        [SlotCode.Interpreter] = "NONE",
    };

    [Theory]
    [MemberData(nameof(Cases))]
    public void Runtime_structures_are_those_sos_prints(string id)
    {
        (string sos, string dump, _, string runtimeDirectory) = SosCase(id);

        RuntimeReport domains = Read(AnalysisJsonContext.Default.RuntimeReport, "runtime", dump, "--offline");
        RuntimeType[] types = [.. RuntimeTypes.Select(t => Read(AnalysisJsonContext.Default.RuntimeReport, "runtime", dump, "--offline", "--type", t).Type!)];
        string[] outputs = Sos(sos, dump, runtimeDirectory, ["eeheap -loader", .. types.SelectMany(t => (string[])[$"dumpmt -md {t.MethodTable}", $"dumpclass {t.EEClass ?? t.CanonicalMethodTable ?? t.MethodTable}"])]);

        LoaderHeap[] heaps = [.. domains.Domains!.SelectMany(d => d.Heaps), .. domains.CodeManagers!.SelectMany(m => m.Heaps)];
        Assert.Equal(
            SosLoaderHeaps(outputs[0]).Order(),
            heaps.Select(h => (SosHeapKinds.GetValueOrDefault(h.Kind, "other"), Address(h.Address), (ulong)h.Size, (ulong)h.InDumpBytes)).Order());

        for (int i = 0; i < types.Length; i++)
        {
            AssertSameMethodTable(types[i], outputs[1 + (2 * i)]);
            AssertSameLayout(types[i], outputs[1 + (2 * i)]);
            AssertSameClass(types[i], outputs[2 + (2 * i)], isByModule: Version.TryParse(Path.GetFileName(runtimeDirectory), out Version? runtime) && runtime.Major < 9);
        }
    }

    // eeheap -loader: per domain and JIT manager, one row per heap kind: Kind: start(size:in the dump) ..., the size
    // and its parentheses left out for an empty heap.
    private static IEnumerable<(string Kind, ulong Start, ulong Size, ulong InDump)> SosLoaderHeaps(string output)
    {
        foreach (Match row in SosHeapRow().Matches(output))
        {
            string kind = row.Groups["kind"].Value;
            if (kind is "System Domain" or "Shared Domain" or "LoaderAllocator" or "JIT Manager" or "Total size" || kind.StartsWith("Domain ", StringComparison.Ordinal))
            {
                continue;
            }

            string list = row.Groups["heaps"].Value;
            foreach (Match heap in SosHeap().Matches(list.IndexOf(" Size:", StringComparison.Ordinal) is >= 0 and var end ? list[..end] : list))
            {
                yield return (
                    SosHeapKinds.ContainsValue(kind) ? kind : "other",
                    Address(heap.Groups["start"].Value),
                    heap.Groups["size"].Success ? Address(heap.Groups["size"].Value) : 0,
                    heap.Groups["actual"].Success ? Address(heap.Groups["actual"].Value) : 0);
            }
        }
    }

    // dumpmt -md: the parent, module, token, size and counts, then one row per slot: entry, MethodDesc, how its code was
    // made, slot.
    private static void AssertSameMethodTable(RuntimeType type, string output)
    {
        Assert.Equal(Address(type.Parent?.MethodTable ?? "0"), Address(SosField(output, "Parent")));
        Assert.Equal(Address(type.Module!.Address), Address(SosField(output, "Module")));
        Assert.Equal(Address(type.Token!), Address(SosField(output, "mdToken")));
        Assert.Equal((ulong)type.BaseSize, Address(SosField(output, "BaseSize")));
        Assert.Equal(type.ContainsPointers, bool.Parse(SosField(output, "Has GC Pointers")));
        Assert.Equal(type.Methods, int.Parse(SosField(output, "Number of Methods"), CultureInfo.InvariantCulture));
        Assert.Equal(type.InterfaceCount, int.Parse(SosField(output, "Number of IFaces in IFaceMap"), CultureInfo.InvariantCulture));
        Assert.Equal(
            SosSlotRow().Matches(output).Select(r => (Address(r.Groups["entry"].Value), Address(r.Groups["md"].Value), r.Groups["jit"].Value, Address(r.Groups["slot"].Value))),
            type.Slots!.Select(s => (Address(s.Entry ?? "0"), Address(s.MethodDesc ?? "0"), SosSlotCode[s.Code], (ulong)(uint)(s.Slot ?? -1))));
    }

    // dumpclass: the class attributes and field counts, then one row per field: MT Field Offset Type VT Attr Value Name, a
    // thread-static one followed by its value on each thread, as OS thread ID:value.
    private static void AssertSameClass(RuntimeType type, string output, bool isByModule)
    {
        Assert.Equal(Address(type.AttributeFlags!), Address(SosField(output, "Class Attributes")));
        Assert.Equal(type.InstanceFields, int.Parse(SosField(output, "NumInstanceFields"), CultureInfo.InvariantCulture));
        Assert.Equal(type.StaticFields, int.Parse(SosField(output, "NumStaticFields"), CultureInfo.InvariantCulture));
        Assert.Equal(type.ThreadStaticFields ?? 0, output.Contains("NumThreadStaticFields:", StringComparison.Ordinal) ? int.Parse(SosField(output, "NumThreadStaticFields"), CultureInfo.InvariantCulture) : 0);

        // Each field's row, and after a thread-static one its values.
        Dictionary<ulong, (string Attr, string Value, List<(ulong Thread, ulong Value)> Threads)> rows = [];
        List<(ulong, ulong)>? threads = null;
        foreach (string line in output.Split('\n'))
        {
            if (SosFieldRow().Match(line) is { Success: true } row)
            {
                string[] rest = row.Groups["rest"].Value.Split(' ', StringSplitOptions.RemoveEmptyEntries);
                threads = [];
                rows[Address(row.Groups["token"].Value)] = (row.Groups["attr"].Value, rest.Length > 1 ? rest[0] : string.Empty, threads);
            }
            else if (threads is not null && SosThreadValue().Match(line) is { Success: true } value)
            {
                threads.Add((Address(value.Groups["thread"].Value), Address(value.Groups["value"].Value)));
            }
        }

        foreach (StaticField field in type.Statics!)
        {
            (string attr, string sosValue, _) = rows[Address(field.Token!)];
            Assert.Equal("static", attr);
            StaticValue value = Assert.Single(field.Values);
            Assert.Equal(value.Initialized == true, value.Location is not null);

            // Since .NET 9 the runtime can allocate a type's statics before its static constructor runs. SOS prints a
            // slot as soon as it is allocated; ClrMD, and so DumpMiner, gives its location only once the constructor ran.
            if (sosValue.Length == 0 || value.Initialized != true)
            {
                continue;
            }
            if (value.Kind == ObjectValueKind.Reference)
            {
                Assert.Equal(Address(sosValue), Address(value.Address ?? "0"));
            }
            else if (field.Type is "System.Int32" or "System.Int64" or "System.UInt32" or "System.UInt64" or "System.Int16" or "System.UInt16" or "System.Byte" or "System.SByte")
            {
                Assert.Equal(sosValue, value.Value);
            }
        }

        // A reference's value on each thread that has room for it. Up to .NET 8 a thread has room for all types of a module once
        // it used one of them; SOS leaves out the thread where it did not use this one, where the value is still null.
        foreach (StaticField field in type.ThreadStatics!)
        {
            (string attr, _, List<(ulong Thread, ulong Value)> values) = rows[Address(field.Token!)];
            Assert.Equal("TLstatic", attr);
            if (field.Type is null)
            {
                Assert.Equal(
                    values.Order(),
                    field.Values.Select(static v => (Thread: (ulong)v.OSThreadId!.Value, Value: Address(v.Address ?? "0"))).Where(v => !isByModule || v.Value != 0 || values.Contains(v)).Order());
            }
        }
    }

    private static string SosField(string output, string name) =>
        Regex.Match(output, $@"^{Regex.Escape(name)}:\s+(?<value>\S+)", RegexOptions.Multiline) is { Success: true } match
            ? match.Groups["value"].Value
            : throw new Xunit.Sdk.XunitException($"SOS printed no {name}:\n{output}");

    [GeneratedRegex(@"^(?<kind>[A-Za-z][A-Za-z0-9 ]*?): +(?<heaps>[0-9a-fA-F]+.*)$", RegexOptions.Multiline)]
    private static partial Regex SosHeapRow();

    [GeneratedRegex(@"\b(?<start>[0-9a-fA-F]{8,16})(?:\((?<size>[0-9a-fA-F]+):(?<actual>[0-9a-fA-F]+)\))?(?=\s|$)")]
    private static partial Regex SosHeap();

    [GeneratedRegex(@"^(?<entry>[0-9A-Fa-f]{16}) (?<md>[0-9A-Fa-f]{16})\s+(?<jit>\S+) (?<slot>[0-9A-Fa-f]{16}) ", RegexOptions.Multiline)]
    private static partial Regex SosSlotRow();

    [GeneratedRegex(@"^[0-9a-fA-F]{16} (?<token>[0-9a-fA-F]{8}) +[0-9a-fA-F]+ .{20} +(?:Yes|No) +(?<attr>instance|static|TLstatic|CLstatic) +(?<rest>.*)$")]
    private static partial Regex SosFieldRow();

    [GeneratedRegex(@"^\s+(?<thread>[0-9a-fA-F]+):(?<value>[0-9a-fA-F]+)\s*$")]
    private static partial Regex SosThreadValue();
}
