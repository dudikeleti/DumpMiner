// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Buffers;
using System.Buffers.Binary;
using System.Globalization;
using System.Reflection;
using System.Text.Json.Serialization;
using DumpMiner.Dumps;
using DumpMiner.Serialization;
using Microsoft.Diagnostics.Runtime;

namespace DumpMiner.Analysis;

/// <summary>
/// What the runtime keeps of the code it loaded, as <c>dumpminer runtime --json</c> writes it: its application domains
/// with the loader heaps that hold its own data of the types and methods it loaded, and the heaps of the JIT compiler's
/// code; or, for one type, what its method table holds: its sizes and counts, the slots of its methods, its interface map
/// and its static fields with their values.
/// </summary>
public sealed record RuntimeReport
{
    /// <summary>Version of the JSON format, shared by every JSON document DumpMiner writes.</summary>
    public required string SchemaVersion { get; init; }

    /// <summary>The tool that wrote the report.</summary>
    public required ToolInfo Tool { get; init; }

    /// <summary>The dump.</summary>
    public required DumpSummary Dump { get; init; }

    /// <summary>
    /// Complete when what was asked for was read and every runtime in the dump was opened; partial when another runtime
    /// could not be opened, or when a damaged dump lacks a part of the lists of the loader heaps, with <see cref="ReasonCode"/>
    /// <c>dump-damaged</c>; failed when no runtime could be opened, with <c>no-runtime</c>.
    /// </summary>
    public required AnalysisStatus Status { get; init; }

    /// <summary>Why nothing was read, or not all of it; null when all was.</summary>
    public required OutcomeReason? ReasonCode { get; init; }

    /// <summary>The type asked for, by its method table or full name; null when the domains were asked for.</summary>
    public required string? Target { get; init; }

    /// <summary>The application domains, in the order SOS's <c>eeheap -loader</c> lists them; null when a type was asked for.</summary>
    public required IReadOnlyList<RuntimeDomain>? Domains { get; init; }

    /// <summary>The JIT compiler's code managers with the heaps of code each keeps; null when a type was asked for.</summary>
    public required IReadOnlyList<CodeManager>? CodeManagers { get; init; }

    /// <summary>The type asked for; null when the domains were asked for, or no runtime could be opened.</summary>
    public required RuntimeType? Type { get; init; }

    /// <summary>What the report lacks and why, such as records the runtime's data access library would give.</summary>
    public required IReadOnlyList<string> Notes { get; init; }

    /// <summary>Where to find a type to give, for messages.</summary>
    public const string TypeHint =
        "Give a method table as 0x and hexadecimal digits (methodTable of an object, of a type of the types list, or of a type's metadata), or the full name of a loaded type as its metadata writes it (Name`1 for a generic one, whose instantiations only their method tables tell apart).";

    /// <summary>The most threads whose values of a thread-static field are listed.</summary>
    public const int MaxThreads = 256;

    /// <summary>Reads the domains and loader heaps of an open dump's runtime.</summary>
    /// <param name="session">The open dump; it stays open.</param>
    /// <param name="cancellationToken">Stops the reading between heaps.</param>
    public static RuntimeReport ReadDomains(DumpSession session, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(session);
        RuntimeReport report = Empty(session, target: null);
        if (session.Runtime is not { } runtime)
        {
            return report;
        }

        var reader = new HeapReader(runtime.DataTarget.DataReader);
        // As SOS lists them: a loader allocator, and a heap, once, for the first domain that has it.
        HashSet<ulong> seen = [];
        List<RuntimeDomain> domains = [];
        foreach ((ClrAppDomain? domain, RuntimeDomainKind kind) in (IEnumerable<(ClrAppDomain?, RuntimeDomainKind)>)
                 [(runtime.SystemDomain, RuntimeDomainKind.System), (runtime.SharedDomain, RuntimeDomainKind.Shared), .. runtime.AppDomains.Select(static d => ((ClrAppDomain?)d, RuntimeDomainKind.Application))])
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (domain is null)
            {
                continue;
            }

            bool shared = domain.LoaderAllocator != 0 && !seen.Add(domain.LoaderAllocator);
            ClrNativeHeapInfo[] all = shared ? [] : [.. domain.EnumerateLoaderAllocatorHeaps()];
            LoaderHeap[] heaps = [.. all.Where(h => seen.Add(h.MemoryRange.Start)).OrderBy(static h => Order(h.Kind)).Select(reader.Heap)];
            // A domain whose every heap a domain before it has, as .NET 10's application domain has the system domain's.
            shared |= all.Length > 0 && heaps.Length == 0;
            domains.Add(new RuntimeDomain
            {
                Kind = kind,
                Address = Hex.Address(domain.Address),
                Id = kind == RuntimeDomainKind.Application ? domain.Id : null,
                Name = string.IsNullOrEmpty(domain.Name) ? null : domain.Name,
                LoaderAllocator = domain.LoaderAllocator == 0 ? null : Hex.Address(domain.LoaderAllocator),
                Modules = domain.Modules.Length,
                SharesHeaps = shared,
                Heaps = heaps,
            });
        }

        OutcomeReason? lost = DacProcess.LacksLoaderHeaps(runtime) ? OutcomeReason.DumpDamaged : null;
        CodeManager[] managers = [.. runtime.EnumerateJitManagers().Select(m => new CodeManager(Hex.Address(m.Address), [.. ClrCode.Heaps(m, session.Dac).OrderBy(static h => h.Kind).ThenBy(static h => h.MemoryRange.Start).Select(reader.Heap)]))];
        return report with
        {
            Status = lost is null ? RetainedAnalysis.StatusOf(report.Dump, measured: true) : AnalysisStatus.Partial,
            ReasonCode = lost,
            Domains = domains,
            CodeManagers = managers,
        };
    }

    /// <summary>Reads what the runtime keeps of one type of an open dump.</summary>
    /// <param name="session">The open dump; it stays open.</param>
    /// <param name="target">The type's method table as <c>0x…</c>, or its full name as the dump writes it.</param>
    /// <param name="cancellationToken">Stops the reading between fields.</param>
    /// <exception cref="UnknownTypeException">No method table is at the address, or no module has a loaded type of that name.</exception>
    /// <exception cref="ArgumentException">The address is malformed, or several loaded types have the name.</exception>
    public static RuntimeReport ReadType(DumpSession session, string target, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(session);
        ArgumentException.ThrowIfNullOrWhiteSpace(target);
        target = target.Trim();
        RuntimeReport report = Empty(session, target);
        if (session.Runtime is not { } runtime)
        {
            return report;
        }

        ClrType type = Find(runtime, target);
        DacProcess? dac = session.Dac;
        DacMethodTable? table = dac?.MethodTableAt(type.MethodTable);
        if (dac is not null && table is null)
        {
            throw new UnknownTypeException(target, $"The runtime's data access library finds no method table at {Hex.Address(type.MethodTable)}.") { Hint = TypeHint };
        }

        List<string> notes = [];
        if (dac is null)
        {
            notes.Add($"DumpMiner reads the method table's counts and slots through the runtime's data access library, which it does not use for this dump. {session.DacFailure}");
        }

        // The library gives the EEClass before .NET 9, and the canonical method table from it on. ClrMD reads a Linux
        // runtime's file version as 0.0, so the version is the product's.
        string? version = session.Summary.Runtimes.FirstOrDefault(r => r.RuntimeModulePath == runtime.ClrInfo.ModuleInfo.FileName)?.Version;
        int? major = Version.TryParse(version?.Split('-', 2)[0], out Version? parsed) ? parsed.Major : null;
        bool net9 = major >= 9;
        bool beforeNet9 = major < 9;
        var objects = new ObjectReader(runtime.Heap, new FieldSignatures(session), cancellationToken);
        var values = new StaticReader(runtime, objects, cancellationToken);
        string[]? map = table is null ? null : InterfaceMap(runtime, type.MethodTable, type.DisplayName ?? Hex.Address(type.MethodTable), table);
        string[] interfaces = map ?? InterfacesOf(type);
        if (table is not null && map is null)
        {
            notes.Add(string.Create(CultureInfo.InvariantCulture, $"The interfaces are those the metadata names, {interfaces.Length} of the {table.Interfaces} in the runtime's interface map: DumpMiner could not read the map itself."));
        }

        var runtimeType = new RuntimeType
        {
            MethodTable = Hex.Address(type.MethodTable),
            Name = type.DisplayName ?? HeapGraph.UnknownType,
            CanonicalMethodTable = net9 && table is not null && table.Class != type.MethodTable ? Hex.Address(table.Class) : null,
            EEClass = beforeNet9 && table is not null && table.Class != 0 ? Hex.Address(table.Class) : null,
            Parent = type.BaseType is { } parent ? new ParentType(Hex.Address(parent.MethodTable), parent.DisplayName ?? HeapGraph.UnknownType) : null,
            Module = type.Module is { } module ? new TypeModule(Hex.Address(module.Address), FileName(module)) : null,
            Token = Hex.Token(type.MetadataToken),
            Attributes = AttributesOf(type.TypeAttributes),
            AttributeFlags = string.Create(CultureInfo.InvariantCulture, $"0x{(uint)type.TypeAttributes:x8}"),
            BaseSize = type.StaticSize,
            ComponentSize = type.ComponentSize,
            ContainsPointers = type.ContainsPointers,
            Collectible = type.IsCollectible,
            Methods = table?.Methods,
            VtableSlots = beforeNet9 ? table?.VtableSlots : null,
            Virtuals = beforeNet9 ? table?.Virtuals : null,
            InterfaceCount = table?.Interfaces,
            InstanceFields = table?.InstanceFields,
            StaticFields = table?.StaticFields,
            ThreadStaticFields = table?.ThreadStaticFields,
            Slots = table is null ? null : SlotsOf(runtime, dac!, type.MethodTable, table.Methods),
            Interfaces = interfaces,
            Statics = [.. type.StaticFields.Select(values.Static)],
            ThreadStatics = [.. type.ThreadStaticFields.Select(values.ThreadStatic)],
            Layout = MethodTableLayouts.Read(runtime, type, version),
            Struct = new StructShapes(session, objects).OfType(type),
        };
        if (runtimeType.Statics.Concat(runtimeType.ThreadStatics).Any(static f => f.Values.Any(static v => v.NotRead)))
        {
            notes.Add(StaticStorage.Of(runtime).IsKnown(type)
                ? "The thread-static fields are not read: before .NET 9 the runtime's data access library cannot be asked for those of a module that keeps no object in one, or whose file is missing."
                : "The static fields are not read: before .NET 9 the runtime keeps those of a generic type, and of a type made while the process ran, in a place that DumpMiner does not look up.");
        }

        if (runtimeType.Statics.Any(static f => f.Values.Any(static v => v is { NotRead: false, Initialized: null })))
        {
            notes.Add("The dump does not say whether the type's static constructor has run: a heap dump that .NET 7 or 8 writes on Windows lacks the runtime's record of that, and the static fields that hold no object.");
        }

        if (runtimeType.ThreadStatics.Any(static f => f.Values.Count >= MaxThreads))
        {
            notes.Add(string.Create(CultureInfo.InvariantCulture, $"A thread-static field lists its values on the first {MaxThreads} threads that have one."));
        }

        return report with
        {
            Status = RetainedAnalysis.StatusOf(report.Dump, measured: true),
            ReasonCode = null,
            Type = runtimeType,
            Notes = notes,
        };
    }

    /// <summary>The kind of a loader heap, as the report names it.</summary>
    internal static LoaderHeapKind HeapKind(NativeHeapKind kind) => HeapReader.Kind(kind);

    private static RuntimeReport Empty(DumpSession session, string? target) => new()
    {
        SchemaVersion = AnalysisReport.CurrentSchemaVersion,
        Tool = ToolInfo.Current,
        Dump = session.Summary with { SymbolNotes = session.SymbolNotes },
        Status = AnalysisStatus.Failed,
        ReasonCode = OutcomeReason.NoRuntime,
        Target = target,
        Domains = null,
        CodeManagers = null,
        Type = null,
        Notes = [],
    };

    private static ClrType Find(ClrRuntime runtime, string target)
    {
        if (target.StartsWith("0x", StringComparison.OrdinalIgnoreCase))
        {
            if (target.Length is <= 2 or > 18 || !ulong.TryParse(target.AsSpan(2), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out ulong address))
            {
                throw new ArgumentException($"{target} is not a method table's address: give 0x and up to 16 hexadecimal digits.", nameof(target));
            }

            return (address == 0 ? null : runtime.GetTypeByMethodTable(address))
                ?? throw new UnknownTypeException(target, $"No type of the dump's runtime has its method table at {target}.") { Hint = TypeHint };
        }

        ClrType[] found = [.. runtime.EnumerateModules().Select(m => m.GetTypeByName(target)).OfType<ClrType>().DistinctBy(static t => t.MethodTable)];
        return found switch
        {
            [var type] => type,
            [] => throw new UnknownTypeException(target, $"No module of the dump's runtime has a loaded type named {target}.") { Hint = TypeHint },
            _ => throw new ArgumentException($"{found.Length} loaded types are named {target}: give the method table of one of them ({string.Join(", ", found.Select(static t => Hex.Address(t.MethodTable)))}).", nameof(target)),
        };
    }

    private static List<RuntimeSlot>? SlotsOf(ClrRuntime runtime, DacProcess dac, ulong methodTable, int methods)
    {
        if (dac.SlotsOf(methodTable, methods) is not { } slots)
        {
            return null;
        }

        ModuleInfo self = runtime.ClrInfo.ModuleInfo;
        ulong selfSize = ModuleImage.Size(self, runtime.DataTarget.DataReader, map: null);
        List<RuntimeSlot> listed = new(slots.Count);
        foreach (DacSlot given in slots)
        {
            // An entry can lead to a stub, which jumps to the method or has it compiled first.
            ClrMethod? method = given.MethodDesc != 0 ? runtime.GetMethodByHandle(given.MethodDesc) : ClrCode.MethodAt(runtime, given.Entry);
            DacSlot slot = given.MethodDesc == 0 && method is not null ? dac.WithMethod(given, method.MethodDesc) : given;
            if (method is null && Environment.GetEnvironmentVariable("PROBEDIAG") is not null)
            {
                IDataReader m = runtime.DataTarget.DataReader;
                byte[] near = new byte[32];
                int got = m.Read(slot.Entry, near);
                string held = string.Concat(Enumerable.Range(-32, 96).Select(i => m.Read(slot.Entry + (ulong)(long)i, out byte _) ? '#' : '.'));
                Console.WriteLine($"DIAG slot {slot.Slot} entry {slot.Entry:x} desc {slot.MethodDesc:x} code {slot.Code} native {slot.NativeCode:x} name {slot.Name} read {got} {Convert.ToHexString(near.AsSpan(0, Math.Max(0, got)))} held {held} stub {ClrCode.InStubHeap(runtime, slot.Entry)} method {runtime.GetMethodByInstructionPointer(slot.Entry)?.Signature} heaps {string.Join(' ', runtime.EnumerateClrNativeHeaps().Where(h => slot.Entry - h.MemoryRange.Start < h.MemoryRange.End - h.MemoryRange.Start).Select(h => h.Kind))} clr {runtime.ClrInfo.ModuleInfo.ImageBase:x} header {dac.CodeHeaderAt(slot.Entry)?.Kind}");
                Console.WriteLine("DIAG threads at " + string.Join(' ', runtime.Threads.SelectMany(t => ThreadWalk.Frames(t)).Where(f => f.InstructionPointer - slot.Entry < 0x400).Select(f => $"{f.InstructionPointer:x} {f.Method?.Signature}")));
            }

            listed.Add(new RuntimeSlot(
                slot.Slot is { } number ? (int)number : null,
                slot.Entry == 0 ? null : Hex.Address(slot.Entry),
                slot.MethodDesc == 0 ? null : Hex.Address(slot.MethodDesc),
                method?.Signature ?? method?.Name ?? slot.Name,
                slot.Code switch
                {
                    DacJitKind.Jit => SlotCode.Jit,
                    DacJitKind.Precompiled => SlotCode.ReadyToRun,
                    DacJitKind.Interpreter => SlotCode.Interpreter,
                    _ when slot.NativeCode >= self.ImageBase && slot.NativeCode - self.ImageBase < selfSize => SlotCode.Runtime,
                    _ => SlotCode.None,
                }));
        }

        return listed;
    }

    // The method table's interface map, read where every runtime since .NET Framework 4 keeps its pointer, once the fields
    // before it match what the library gives: the interface count, the parent and the module. Null when they do not, or
    // an entry is not an interface's method table.
    private static string[]? InterfaceMap(ClrRuntime runtime, ulong methodTable, string self, DacMethodTable table)
    {
        const int Head = 64;
        IDataReader memory = runtime.DataTarget.DataReader;
        Span<byte> head = stackalloc byte[Head];
        if (memory.PointerSize != sizeof(ulong) || memory.Read(methodTable, head) != Head
            || BinaryPrimitives.ReadUInt16LittleEndian(head[14..]) != table.Interfaces
            || BinaryPrimitives.ReadUInt64LittleEndian(head[16..]) != table.Parent
            || BinaryPrimitives.ReadUInt64LittleEndian(head[24..]) != table.Module)
        {
            return null;
        }

        if (table.Interfaces == 0)
        {
            return [];
        }

        byte[] entries = new byte[table.Interfaces * sizeof(ulong)];
        if (memory.Read(BinaryPrimitives.ReadUInt64LittleEndian(head[56..]), entries) != entries.Length)
        {
            return null;
        }

        string[] names = new string[table.Interfaces];
        for (int i = 0; i < names.Length; i++)
        {
            ulong entry = BinaryPrimitives.ReadUInt64LittleEndian(entries.AsSpan(i * sizeof(ulong)));
            if (runtime.GetTypeByMethodTable(entry) is not { DisplayName: { } name } entryType || (entryType.TypeAttributes & TypeAttributes.Interface) == 0)
            {
                return null;
            }

            // The runtime marks an interface instantiated over the type itself, such as IComparable<DateTime> in
            // DateTime, with the interface's generic definition.
            names[i] = name.IndexOf('<', StringComparison.Ordinal) is > 0 and var open && IsDefinition(entryType)
                ? $"{name[..open]}<{string.Join(", ", Enumerable.Repeat(self, name.AsSpan(open).Count(',') + 1))}>"
                : name;
        }

        return names;
    }

    // Whether a type is the generic definition: the method table its module maps its metadata token to.
    private static bool IsDefinition(ClrType type) =>
        type.Module is { } module && ModuleTypes.MethodTableOf(module, type.MetadataToken) == type.MethodTable;

    // The interfaces of the type and of its base types, with those each interface extends, as the metadata names them:
    // the runtime's map holds the same set, but the library gives only its size.
    private static string[] InterfacesOf(ClrType type)
    {
        List<string> names = [];
        HashSet<string> seen = [];
        Stack<ClrType> chain = [];
        for (ClrType? current = type; current is not null; current = current.BaseType)
        {
            chain.Push(current);
        }

        foreach (ClrType current in chain)
        {
            foreach (ClrInterface declared in current.EnumerateInterfaces())
            {
                for (ClrInterface? item = declared; item is not null && seen.Add(item.Name); item = item.BaseInterface)
                {
                    names.Add(item.Name);
                }
            }
        }

        return [.. names];
    }

    private static List<string> AttributesOf(TypeAttributes attributes)
    {
        List<string> words = [];
        if ((attributes & TypeAttributes.Interface) != 0)
        {
            words.Add("interface");
        }

        if ((attributes & TypeAttributes.Abstract) != 0)
        {
            words.Add("abstract");
        }

        if ((attributes & TypeAttributes.Import) != 0)
        {
            words.Add("com-import");
        }

        if ((attributes & TypeAttributes.Sealed) != 0)
        {
            words.Add("sealed");
        }

        return words;
    }

    private static string? FileName(ClrModule module) => module.Name is { Length: > 0 } name ? Path.GetFileName(name.Replace('\\', '/')) : null;

    // The order SOS's eeheap lists the kinds in.
    private static int Order(NativeHeapKind kind) => kind switch
    {
        NativeHeapKind.LowFrequencyHeap => 0,
        NativeHeapKind.HighFrequencyHeap => 1,
        NativeHeapKind.StubHeap => 2,
        NativeHeapKind.ExecutableHeap => 3,
        NativeHeapKind.FixupPrecodeHeap => 4,
        NativeHeapKind.NewStubPrecodeHeap => 5,
        NativeHeapKind.IndirectionCellHeap => 6,
        NativeHeapKind.LookupHeap => 7,
        NativeHeapKind.ResolveHeap => 8,
        NativeHeapKind.DispatchHeap => 9,
        NativeHeapKind.CacheEntryHeap => 10,
        NativeHeapKind.VtableHeap => 11,
        _ => 100 + (int)kind,
    };

    private sealed class HeapReader(IDataReader memory)
    {
        private const int Page = 0x1000;

        public LoaderHeap Heap(ClrNativeHeapInfo heap) => new(Kind(heap.Kind), Hex.Address(heap.MemoryRange.Start), (long)heap.MemoryRange.Length, InDump(heap.MemoryRange));

        // As SOS's eeheap counts it: pages from the start, up to the first whose start the dump lacks. A page counts
        // whole when the dump holds only its first bytes, as Windows dumps hold parts of precode pages.
        private long InDump(MemoryRange range)
        {
            byte[] buffer = ArrayPool<byte>.Shared.Rent(Page);
            try
            {
                long bytes = 0;
                for (ulong at = range.Start; at < range.End && memory.Read(at, buffer.AsSpan(0, Page)) > 0; at += Page)
                {
                    bytes += Page;
                }

                return bytes;
            }
            finally
            {
                ArrayPool<byte>.Shared.Return(buffer);
            }
        }

        public static LoaderHeapKind Kind(NativeHeapKind kind) => kind switch
        {
            NativeHeapKind.LowFrequencyHeap => LoaderHeapKind.LowFrequency,
            NativeHeapKind.HighFrequencyHeap => LoaderHeapKind.HighFrequency,
            NativeHeapKind.StubHeap => LoaderHeapKind.Stub,
            NativeHeapKind.ExecutableHeap => LoaderHeapKind.Executable,
            NativeHeapKind.FixupPrecodeHeap => LoaderHeapKind.FixupPrecode,
            NativeHeapKind.NewStubPrecodeHeap => LoaderHeapKind.StubPrecode,
            NativeHeapKind.IndirectionCellHeap => LoaderHeapKind.IndirectionCell,
            NativeHeapKind.LookupHeap => LoaderHeapKind.Lookup,
            NativeHeapKind.ResolveHeap => LoaderHeapKind.Resolve,
            NativeHeapKind.DispatchHeap => LoaderHeapKind.Dispatch,
            NativeHeapKind.CacheEntryHeap => LoaderHeapKind.CacheEntry,
            NativeHeapKind.VtableHeap => LoaderHeapKind.Vtable,
            NativeHeapKind.LoaderCodeHeap => LoaderHeapKind.Code,
            NativeHeapKind.HostCodeHeap => LoaderHeapKind.DynamicCode,
            NativeHeapKind.ThunkHeap => LoaderHeapKind.Thunk,
            _ => LoaderHeapKind.Other,
        };
    }

    private sealed class StaticReader(ClrRuntime runtime, ObjectReader objects, CancellationToken cancellationToken)
    {
        public StaticField Static(ClrStaticField field)
        {
            cancellationToken.ThrowIfCancellationRequested();
            bool known = StaticStorage.Of(runtime).IsKnown(field.ContainingType);
            bool made = known && StaticStorage.Of(runtime).IsMadeKnown(field.ContainingType);
            List<StaticValue> values = [];
            ClrType? structType = null;
            foreach (ClrAppDomain domain in runtime.AppDomains)
            {
                ulong at = known ? field.GetAddress(domain) : 0;
                values.Add(Read(field, at, Kind(field) == ObjectValueKind.Struct && at != 0 ? field.ReadStruct(domain).Address : 0, ref structType) with
                {
                    Domain = Hex.Address(domain.Address),
                    Initialized = made ? field.IsInitialized(domain) : null,
                });
            }

            return Field(field, structType, values);
        }

        public StaticField ThreadStatic(ClrThreadStaticField field)
        {
            cancellationToken.ThrowIfCancellationRequested();
            List<StaticValue> values = [];
            ClrType? structType = null;
            if (!StaticStorage.Of(runtime).IsKnown(field))
            {
                return Field(field, structType, [Read(field, 0, 0, ref structType)]);
            }

            foreach (ClrThread thread in runtime.Threads)
            {
                ulong at = field.GetAddress(thread);
                if (at == 0)
                {
                    continue;
                }

                values.Add(Read(field, at, Kind(field) == ObjectValueKind.Struct ? field.ReadStruct(thread).Address : 0, ref structType) with
                {
                    ManagedThreadId = thread.ManagedThreadId,
                    OSThreadId = thread.OSThreadId,
                });
                if (values.Count == MaxThreads)
                {
                    break;
                }
            }

            return Field(field, structType, values);
        }

        // A reference has no declared type, as an object's fields have none: ClrMD names some, such as an interface's,
        // as Object. The referenced object's own type is exact.
        private StaticField Field(ClrField field, ClrType? structType, List<StaticValue> values) =>
            new(HeapGraph.FieldName(field), Kind(field) switch
            {
                ObjectValueKind.Reference => null,
                ObjectValueKind.Struct => (structType ?? objects.TypeOf(field)) is { } type && !FieldSignatures.IsShared(type) ? type.DisplayName : null,
                _ => field.Type?.DisplayName,
            }, Hex.Token(field.Token), values);

        private StaticValue Read(ClrField field, ulong at, ulong structAt, ref ClrType? structType)
        {
            var value = new StaticValue
            {
                Domain = null,
                ManagedThreadId = null,
                OSThreadId = null,
                Initialized = null,
                Location = at == 0 ? null : Hex.Address(at),
                Kind = ObjectValueKind.Value,
                Value = null,
                EnumMember = null,
                Address = null,
                ObjectType = null,
                Fields = null,
            };
            if (at == 0)
            {
                return value with { Kind = Kind(field) };
            }

            switch (Kind(field))
            {
                case ObjectValueKind.Reference:
                    ClrObject target = runtime.Heap.GetObject(ReadPointer(at));
                    return value with
                    {
                        Kind = ObjectValueKind.Reference,
                        Address = target.Address == 0 ? null : Hex.Address(target.Address),
                        ObjectType = target.Address == 0 ? null : target.Type?.DisplayName ?? HeapGraph.UnknownType,
                    };
                case ObjectValueKind.Struct:
                    // The runtime keeps a static struct as a boxed object, whose method table says exactly which type it is.
                    ClrType? type = structAt == 0 ? null : runtime.Heap.GetObjectType(structAt - (uint)runtime.DataTarget.DataReader.PointerSize) ?? objects.TypeOf(field);
                    structType ??= type;
                    return value with
                    {
                        Kind = ObjectValueKind.Struct,
                        Fields = type is null ? null : objects.Fields(type, structAt, interior: true),
                    };
                default:
                    (string? text, string? member) = objects.ValueAt(field.ElementType, field.Type, at);
                    return value with { Value = text, EnumMember = member };
            }
        }

        private ulong ReadPointer(ulong at) => runtime.DataTarget.DataReader.ReadPointer(at, out ulong pointer) ? pointer : 0;

        private static ObjectValueKind Kind(ClrField field) => ObjectReader.IsReference(field) ? ObjectValueKind.Reference
            : field.ElementType == ClrElementType.Struct && field.Type is not { IsEnum: true } ? ObjectValueKind.Struct
            : ObjectValueKind.Value;
    }
}

/// <summary>An application domain of the runtime.</summary>
public sealed record RuntimeDomain
{
    /// <summary>Which domain it is.</summary>
    public required RuntimeDomainKind Kind { get; init; }

    /// <summary>Its address in the runtime.</summary>
    public required string Address { get; init; }

    /// <summary>Its number, 1 for the first application domain; null for the system and shared domains.</summary>
    public required int? Id { get; init; }

    /// <summary>Its name; null when it has none.</summary>
    public required string? Name { get; init; }

    /// <summary>The loader allocator that owns its loader heaps; null when the runtime keeps none apart (before .NET 8).</summary>
    public required string? LoaderAllocator { get; init; }

    /// <summary>How many modules it loaded.</summary>
    public required int Modules { get; init; }

    /// <summary>
    /// Whether it has no loader heap of its own: its loader allocator, or every heap of it, is that of a domain listed
    /// before it, as SOS's <c>eeheap -loader</c> finds no unique loader heaps. Then it lists none.
    /// </summary>
    public required bool SharesHeaps { get; init; }

    /// <summary>
    /// The loader heaps of its loader allocator, by kind in the order SOS's <c>eeheap -loader</c> lists them, a heap once
    /// for the first domain that has it.
    /// </summary>
    public required IReadOnlyList<LoaderHeap> Heaps { get; init; }
}

/// <summary>Which application domain.</summary>
[JsonConverter(typeof(KebabCaseEnumConverter<RuntimeDomainKind>))]
public enum RuntimeDomainKind
{
    /// <summary>A value this version does not know, read from a document of a later version. Never written.</summary>
    Unknown = -1,

    /// <summary>The domain the runtime itself loads into, such as the core library on .NET Framework.</summary>
    System,

    /// <summary>The domain of assemblies loaded once for every application domain (.NET Framework).</summary>
    Shared,

    /// <summary>A domain applications run in; .NET (Core) has one.</summary>
    Application,
}

/// <summary>A heap the runtime allocates its own data or code in.</summary>
/// <param name="Kind">What the runtime keeps in it.</param>
/// <param name="Address">Where it starts.</param>
/// <param name="Size">The bytes it spans.</param>
/// <param name="InDumpBytes">
/// The bytes of the 4 KiB pages from its start that the dump holds, up to the first page whose start it lacks, as SOS's
/// <c>eeheap</c> counts them: a page counts whole when the dump holds only its first bytes.
/// </param>
public sealed record LoaderHeap(LoaderHeapKind Kind, string Address, long Size, long InDumpBytes);

/// <summary>What a runtime heap holds. New kinds may be added; treat an unknown kind as <see cref="Other"/>.</summary>
[JsonConverter(typeof(KebabCaseEnumConverter<LoaderHeapKind>))]
public enum LoaderHeapKind
{
    /// <summary>A value this version does not know, read from a document of a later version. Never written.</summary>
    Unknown = -1,

    /// <summary>Data the runtime reads rarely once a type is loaded, such as EEClasses and field descriptors.</summary>
    LowFrequency,

    /// <summary>Data the runtime reads often, such as method tables and their slots.</summary>
    HighFrequency,

    /// <summary>Stubs the runtime generates.</summary>
    Stub,

    /// <summary>Executable stubs, such as those of delegates.</summary>
    Executable,

    /// <summary>Precode stubs a method's calls go through until it is compiled.</summary>
    FixupPrecode,

    /// <summary>Stub precodes, which call a method through its descriptor.</summary>
    StubPrecode,

    /// <summary>Indirection cells of interface calls (virtual stub dispatch).</summary>
    IndirectionCell,

    /// <summary>Lookup stubs of interface calls at their first call (virtual stub dispatch).</summary>
    Lookup,

    /// <summary>Resolve stubs of interface calls made with more than one type (virtual stub dispatch).</summary>
    Resolve,

    /// <summary>Dispatch stubs of interface calls made with one type (virtual stub dispatch).</summary>
    Dispatch,

    /// <summary>The cache of resolved interface calls (virtual stub dispatch).</summary>
    CacheEntry,

    /// <summary>Virtual stub dispatch's stubs of virtual calls.</summary>
    Vtable,

    /// <summary>The JIT compiler's code.</summary>
    Code,

    /// <summary>The JIT compiler's code of dynamic methods.</summary>
    DynamicCode,

    /// <summary>Thunks of a module.</summary>
    Thunk,

    /// <summary>A heap the library names no kind for, or of a kind this version does not tell apart.</summary>
    Other,
}

/// <summary>A code manager of the JIT compiler and the heaps of code it keeps.</summary>
/// <param name="Address">The manager's address in the runtime.</param>
/// <param name="Heaps">Its heaps, by kind, then by address.</param>
public sealed record CodeManager(string Address, IReadOnlyList<LoaderHeap> Heaps);

/// <summary>What the runtime keeps of a loaded type, as SOS's <c>dumpmt -md</c> and <c>dumpclass</c> print it.</summary>
public sealed record RuntimeType
{
    /// <summary>Its method table.</summary>
    public required string MethodTable { get; init; }

    /// <summary>Its full name as the dump writes it.</summary>
    public required string Name { get; init; }

    /// <summary>
    /// The method table whose data the type shares, as a generic type's instantiations over reference types share it;
    /// null when it is its own, and before .NET 9, which gives <see cref="EEClass"/> instead.
    /// </summary>
    public required string? CanonicalMethodTable { get; init; }

    /// <summary>
    /// The EEClass, the rarely used part of what the runtime keeps of the type; null from .NET 9, whose data access
    /// library no longer gives its address, when the runtime's version is not known, and when the library is not used.
    /// </summary>
    public required string? EEClass { get; init; }

    /// <summary>The base type; null for <c>System.Object</c> and interfaces.</summary>
    public required ParentType? Parent { get; init; }

    /// <summary>The runtime's module that defines the type; null when the library does not say.</summary>
    public required TypeModule? Module { get; init; }

    /// <summary>Its metadata token (<c>0x02…</c>); null for a type without one, such as an array.</summary>
    public required string? Token { get; init; }

    /// <summary>What its metadata says it is, as SOS's <c>dumpclass</c> names it: interface, abstract, com-import, sealed.</summary>
    public required IReadOnlyList<string> Attributes { get; init; }

    /// <summary>Its metadata's type attributes as a number (<c>0x00100101</c>), which SOS's <c>dumpclass</c> prints as Class Attributes.</summary>
    public string? AttributeFlags { get; init; }

    /// <summary>The size of an instance without its elements, header and method table pointer included.</summary>
    public required int BaseSize { get; init; }

    /// <summary>The size of an element of an array, or of a character of a string; 0 for other types.</summary>
    public required int ComponentSize { get; init; }

    /// <summary>Whether its instances hold references the garbage collector follows.</summary>
    public required bool ContainsPointers { get; init; }

    /// <summary>Whether it belongs to a collectible assembly, which the runtime can unload.</summary>
    public required bool Collectible { get; init; }

    /// <summary>How many methods its method table has, as SOS's <c>dumpmt</c> counts them; null when the library is not used.</summary>
    public required int? Methods { get; init; }

    /// <summary>How many slots its virtual table has; null from .NET 9, whose library no longer says, and when it is not used.</summary>
    public required int? VtableSlots { get; init; }

    /// <summary>How many of those slots hold virtual methods; null from .NET 9, and when the library is not used.</summary>
    public required int? Virtuals { get; init; }

    /// <summary>How many interfaces the runtime's interface map holds; null when the library is not used.</summary>
    public required int? InterfaceCount { get; init; }

    /// <summary>How many instance fields, those of base types included; null when the library does not say.</summary>
    public required int? InstanceFields { get; init; }

    /// <summary>How many static fields it declares; null when the library does not say.</summary>
    public required int? StaticFields { get; init; }

    /// <summary>How many thread-static fields it declares; null when the library does not say.</summary>
    public required int? ThreadStaticFields { get; init; }

    /// <summary>
    /// The slots of its method table, as SOS's <c>dumpmt -md</c> lists them: those of its virtual table, then the methods
    /// it introduces; null when the library is not used or cannot list them.
    /// </summary>
    public required IReadOnlyList<RuntimeSlot>? Slots { get; init; }

    /// <summary>
    /// The interfaces it implements, those of its base types and those its interfaces extend included, as the metadata
    /// names them, its base types' first.
    /// </summary>
    public required IReadOnlyList<string> Interfaces { get; init; }

    /// <summary>Its static fields with their values in each application domain.</summary>
    public required IReadOnlyList<StaticField> Statics { get; init; }

    /// <summary>Its thread-static fields with their values on each thread that has one.</summary>
    public required IReadOnlyList<StaticField> ThreadStatics { get; init; }

    /// <summary>
    /// Its method table byte by byte: the garbage collector's descriptor in front of it, when its objects hold references,
    /// and the fixed part, each flag bit named as the dump's runtime defines it. Null when the dump lacks the table's bytes.
    /// Null also in a document older than version 1.1, which lacks it.
    /// </summary>
    public MethodTableLayout? Layout { get; init; }

    /// <summary>
    /// For a struct, how its bytes lie wherever it is stored, from its first byte: in a box after the method table
    /// pointer, in an array one copy after another, in a field at the field's offset. Null for a class or an interface,
    /// and for a struct the runtime did not lay out, such as a generic definition.
    /// Null also in a document older than version 1.1, which lacks it.
    /// </summary>
    public StructShape? Struct { get; init; }
}

/// <summary>A type's base type.</summary>
/// <param name="MethodTable">Its method table.</param>
/// <param name="Name">Its full name as the dump writes it.</param>
public sealed record ParentType(string MethodTable, string Name);

/// <summary>The runtime's module that defines a type.</summary>
/// <param name="Address">The module's address in the runtime, as SOS's <c>dumpmt</c> prints it.</param>
/// <param name="File">Its file name; null for a module without one, such as one loaded from bytes.</param>
public sealed record TypeModule(string Address, string? File);

/// <summary>A slot of a method table.</summary>
/// <param name="Slot">Its number; null for a method added by edit and continue, which has none.</param>
/// <param name="Entry">The address the runtime calls through it; null when the method has none yet.</param>
/// <param name="MethodDesc">The method descriptor; null when the library does not say.</param>
/// <param name="Method">The method's name and signature; null when the dump does not describe it.</param>
/// <param name="Code">Whether the method has native code and what made it.</param>
public sealed record RuntimeSlot(int? Slot, string? Entry, string? MethodDesc, string? Method, SlotCode Code);

/// <summary>What made a method's native code, as SOS's <c>dumpmt -md</c> names it in its JIT column.</summary>
[JsonConverter(typeof(KebabCaseEnumConverter<SlotCode>))]
public enum SlotCode
{
    /// <summary>A value this version does not know, read from a document of a later version. Never written.</summary>
    Unknown = -1,

    /// <summary>The method has no native code yet: SOS's NONE.</summary>
    None,

    /// <summary>The JIT compiler: SOS's JIT.</summary>
    Jit,

    /// <summary>Precompiled into its module (ReadyToRun): SOS's PreJIT.</summary>
    ReadyToRun,

    /// <summary>Implemented in the runtime itself, such as an internal call: SOS's FCALL.</summary>
    Runtime,

    /// <summary>Run by the interpreter, which SOS lists as NONE.</summary>
    Interpreter,
}

/// <summary>A static or thread-static field of a type, with its values.</summary>
/// <param name="Name">The field's name; a property's backing field is named after the property.</param>
/// <param name="Type">The field's declared type; null when the dump does not describe it.</param>
/// <param name="Token">The field's metadata token (<c>0x04…</c>); null when the runtime does not say.</param>
/// <param name="Values">
/// Its value in each application domain for a static field; on each thread that has one, up to
/// <see cref="RuntimeReport.MaxThreads"/>, for a thread-static field.
/// </param>
public sealed record StaticField(string Name, string? Type, string? Token, IReadOnlyList<StaticValue> Values);

/// <summary>The value of a static field in an application domain, or of a thread-static field on a thread.</summary>
public sealed record StaticValue
{
    /// <summary>The application domain of a static field's value; null for a thread-static field.</summary>
    public required string? Domain { get; init; }

    /// <summary>The managed ID of the thread of a thread-static field's value; null for a static field, and when the field was not read.</summary>
    public required int? ManagedThreadId { get; init; }

    /// <summary>The operating system's ID of that thread; null for a static field.</summary>
    public required uint? OSThreadId { get; init; }

    /// <summary>
    /// Whether the runtime ran the type's static constructor in the domain; null for a thread-static field, when the dump does not
    /// say, and when the field was not read, which a note of the report explains.
    /// </summary>
    public required bool? Initialized { get; init; }

    /// <summary>Whether the field was not looked at, so that no location does not say that it has none.</summary>
    [JsonIgnore]
    internal bool NotRead => Location is null && Initialized is null;

    /// <summary>Where the value is; null when the runtime has not made room for it, and when the field was not read.</summary>
    public required string? Location { get; init; }

    /// <summary>What the field holds.</summary>
    public required ObjectValueKind Kind { get; init; }

    /// <summary>A value's text, as an object's fields write it; null for a reference or a struct, and when it was not read.</summary>
    public required string? Value { get; init; }

    /// <summary>The name of the enum member whose value <see cref="Value"/> is; null when there is none.</summary>
    public required string? EnumMember { get; init; }

    /// <summary>The address of the object a reference references; null for other values and for a null reference.</summary>
    public required string? Address { get; init; }

    /// <summary>The type of that object; null when there is none.</summary>
    public required string? ObjectType { get; init; }

    /// <summary>A struct's fields, those of structs it holds flattened; null for other values and when they were not read.</summary>
    public required IReadOnlyList<ObjectField>? Fields { get; init; }
}
