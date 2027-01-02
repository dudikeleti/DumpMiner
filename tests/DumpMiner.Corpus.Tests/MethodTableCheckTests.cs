// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Reflection.PortableExecutable;
using DumpMiner.Analysis;
using DumpMiner.Dumps;
using DumpMiner.Memory;
using Microsoft.Diagnostics.Runtime;

namespace DumpMiner.Tests.Corpus;

/// <summary>
/// What is given to the runtime's library as a method's descriptor. On Linux and macOS the library of any version can end the process on
/// memory that is none, so a check that let too much through ends the run of these tests, and one that let too little leaves methods out.
/// </summary>
public sealed class MethodTableCheckTests
{
    // Of the types of a dump, enough to have thousands of each kind of address.
    private const int MaxTypes = 2_000;

    // A method table's own words, and those of the records that the runtime puts behind it.
    private const int WordsOfTable = 40;

    private const int WordsOfClass = 12;

    private const int WordsOfModule = 256;

    private const int WordsOfObject = 12;

    private const int Stacks = 3, FreeRegions = 3, WordsOfStack = 100;

    private const int MaxFiles = 20, WordsOfFile = 1_000;

    private const int MaxEnds = 5;

    private const int MaxObjects = 20_000;

    private const int RandomAddresses = 500;

    private const ulong StackBytes = 0x4000;

    private const string NoCheck = "The library is asked about any method on Windows, and a macOS core cannot be written to.";

    public static TheoryData<string> Cases => CorpusCase.Ids();

    public static TheoryData<string> CasesOfDelegates => CorpusCase.Ids(static c => c.Scenario == "delegate-kinds");

    public static TheoryData<string> CasesOfOneProgram => CorpusCase.Ids(static c => c.Scenario == "null-callback");

    [Theory]
    [MemberData(nameof(Cases))]
    public void Every_method_has_a_descriptor_that_can_be_one(string id)
    {
        CorpusCase corpusCase = CorpusCase.Load(id);
        Assert.SkipWhen(corpusCase.IsNetFramework, "The check is made for the libraries of .NET, on Linux and macOS.");
        using DumpSession session = Open(corpusCase);
        ClrRuntime runtime = session.Runtime!;
        var memory = new LibraryMemory(runtime);

        // The session's library is not asked about what the check refuses, so ClrMD's own says whose the compiled code is.
        using OpenDump plain = corpusCase.Open();
        ClrMethod[] compiled = [.. CompiledCode(session).Select(plain.Runtime.GetMethodByInstructionPointer).OfType<ClrMethod>()];
        ClrMethod[] methods = [.. Types(runtime).SelectMany(static t => t.Methods).Concat(compiled).Where(static m => m.MethodDesc != 0).DistinctBy(static m => m.MethodDesc)];

        Assert.True(compiled.Length > 0 || OperatingSystem.IsWindows(), $"{id} has no compiled code.");
        Assert.NotEmpty(methods);
        Assert.Empty(methods.Where(m => !MethodTableCheck.IsPossibleMethod(memory, m.MethodDesc)).Select(static m => $"{m.MethodDesc:x} {m.Signature}"));
        Assert.Empty(Types(runtime).Where(t => !MethodTableCheck.IsPossible(memory, t.MethodTable)).Select(static t => $"{t.MethodTable:x} {t.DisplayName}"));
        Assert.Empty(Types(runtime).Where(t => !MethodTableCheck.HasItsMethods(memory, t.MethodTable)).Select(static t => $"{t.MethodTable:x} {t.DisplayName}"));
        Assert.Empty(Types(runtime).Where(t => !MethodTableCheck.IsMadeOfTypes(memory, t.MethodTable)).Select(static t => $"{t.MethodTable:x} {t.DisplayName}"));
        Assert.Empty(runtime.EnumerateModules().Where(FieldRecords.LacksMethods).Select(static m => m.Name));
    }

    // Where each piece of code starts that the JIT compiler made: 32 bytes hold one start at most.
    private static IEnumerable<ulong> CompiledCode(DumpSession session)
    {
        const ulong Bucket = 32;
        foreach (MemoryRange heap in session.Runtime!.EnumerateJitManagers().SelectMany(static m => m.EnumerateNativeHeaps()).Select(static h => h.MemoryRange))
        {
            for (ulong address = heap.Start; address < heap.End;)
            {
                if (session.Dac?.CodeHeaderAt(address) is { Size: > 0 } code && code.Start + code.Size > address)
                {
                    yield return code.Start;
                    address = code.Start + code.Size;
                }
                else
                {
                    address = (address / Bucket * Bucket) + Bucket;
                }
            }
        }
    }

    /// <summary>
    /// A person can give the address of a method table for that of a method, and a rule can read one where the code of the runtime
    /// looks like a stub.
    /// </summary>
    [Theory]
    [MemberData(nameof(Cases))]
    public void An_address_in_the_runtimes_records_that_is_no_descriptor_names_no_method(string id)
    {
        CorpusCase corpusCase = CorpusCase.Load(id);
        using DumpSession session = Open(corpusCase);
        ClrRuntime runtime = session.Runtime!;
        IDataReader memory = runtime.DataTarget.DataReader;
        uint pointer = (uint)memory.PointerSize;

        // The runtime makes some types that no assembly has, such as those for what async methods keep while they wait.
        ClrObject[] objects = [.. runtime.Heap.EnumerateObjects().Where(static o => o.IsValid).DistinctBy(static o => o.Type!.MethodTable)];
        ulong[] tables = [.. Types(runtime).Take(MaxTypes).Concat(objects.Select(static o => o.Type!)).Select(static t => t.MethodTable).Distinct()];
        ulong[] classes = [.. tables.Select(t => memory.ReadPointer(t + 16 + (3 * pointer), out ulong eeClass) ? eeClass : 0).Where(static c => c != 0 && (c & 3) == 0)];
        ulong[] modules = [.. runtime.EnumerateModules().Select(static m => m.Address)];
        Assert.All((ulong[])[.. tables, .. modules, ulong.MaxValue], a => Assert.Null(runtime.GetMethodByHandle(a)));

        // What the library puts first in its copy of these is another address in each process, and leads to a null pointer only at times.
        var library = new LibraryMemory(runtime);
        Assert.All(modules, a => Assert.True(library.HasObjectOfRuntime(a)));

        // The descriptors of a type's methods can come right behind its method table, so what is there can name one, but no other.
        IEnumerable<ulong> words = [.. Words(tables, WordsOfTable), .. Words(classes, WordsOfClass), .. Words(modules, WordsOfModule)];
        Assert.All(words.Distinct(), a => Assert.Equal(a, runtime.GetMethodByHandle(a)?.MethodDesc ?? a));

        // Two objects that lead to each other can look like a descriptor and its method table, and so can the last one with what is behind it.
        ulong[] stacks = [.. StackBounds.Read(runtime).Values.Take(Stacks).Select(s => s.Base - (WordsOfStack * pointer))];
        ulong[] ends = [.. runtime.Heap.Segments.Select(static s => s.ObjectRange.End)];
        // Memory that the garbage collector keeps for later still holds what was there.
        ulong[] free = [.. runtime.EnumerateClrNativeHeaps().Where(MemoryComposition.IsFreeRegion).Select(static h => h.MemoryRange.Start).Take(FreeRegions)];
        Assert.All((ulong[])[.. Words([.. objects.Select(static o => o.Address), .. ends], WordsOfObject), .. Words([.. stacks, .. free], WordsOfStack)],
            a => Assert.Null(ClrCode.MethodDescribedAt(runtime, a)));

        IEnumerable<ulong> Words(ulong[] starts, int count) => starts.SelectMany(s => Enumerable.Range(0, count).Select(i => s + ((ulong)i * pointer)));
    }

    /// <summary>Where the dump lacks what a module's file was mapped to, the library reads the file.</summary>
    [Theory]
    [MemberData(nameof(Cases))]
    public void An_address_in_a_modules_file_names_no_method_and_no_type(string id)
    {
        CorpusCase corpusCase = CorpusCase.Load(id);
        Assert.SkipWhen(corpusCase.IsNetFramework, "An image that ngen made has records of the runtime.");
        using DumpSession session = Open(corpusCase);
        ClrRuntime runtime = session.Runtime!;
        IDataReader dump = runtime.DataTarget.DataReader;
        var memory = new LibraryMemory(runtime);
        Assert.True(memory.ReadsFiles);

        ulong[] addresses = [.. from module in runtime.EnumerateModules().Where(static m => m.ImageBase != 0 && m.Size != 0).Take(MaxFiles)
            from word in Enumerable.Range(0, WordsOfFile)
            let address = (module.ImageBase + (module.Size / WordsOfFile * (ulong)word)) & ~(ulong)(dump.PointerSize - 1)
            where !dump.ReadPointer(address, out _) && memory.ReadPointer(address, out _)
            select address];

        Assert.SkipWhen(addresses.Length == 0, "The dump has all of its modules' files, or this machine none of them.");
        Assert.All(addresses, a => Assert.Null(runtime.GetMethodByHandle(a)));
        Assert.All(addresses, a => Assert.Null(runtime.GetTypeByMethodTable(a)));
    }

    /// <summary>
    /// ClrMD goes from each type to its base type, and would end the process at one that leads back to itself. An object whose fields all
    /// hold the object looks like the method table of such a type.
    /// </summary>
    [Theory]
    [MemberData(nameof(Cases))]
    public void No_object_is_taken_for_a_type_that_is_its_own_base_type(string id)
    {
        using DumpSession session = Open(CorpusCase.Load(id));
        ClrRuntime runtime = session.Runtime!;

        Assert.All(runtime.Heap.EnumerateObjects().Take(MaxObjects).Select(static o => o.Address).ToArray(), a => Assert.NotEqual(a, runtime.GetTypeByMethodTable(a)?.BaseType?.MethodTable));
    }

    [Theory]
    [MemberData(nameof(CasesOfOneProgram))]
    public void A_type_whose_base_types_lead_back_to_it_is_none(string id)
    {
        Assert.SkipWhen(OperatingSystem.IsMacOS(), "Only a Linux core and a Windows minidump can be written to.");
        CorpusCase corpusCase = CorpusCase.Load(id);
        ulong[] tables, chosen;
        using (DumpSession session = Open(corpusCase))
        {
            ClrType[] types = [.. Types(session.Runtime!)];
            HashSet<ulong> bases = [.. types.Select(static t => t.BaseType?.MethodTable ?? 0)];
            tables = [.. types.Select(static t => t.MethodTable)];
            chosen = [.. types.Where(t => t.BaseType is not null && !bases.Contains(t.MethodTable)).Select(static t => t.MethodTable).Take(3)];
        }

        // The first is its own base type, and the other two are each other's. The pointer comes behind 16 bytes of numbers.
        ulong[] parents = [chosen[0], chosen[2], chosen[1]];
        WithChanges(corpusCase, chosen.Zip(parents, static (table, parent) => (table + 16, parent)),
            runtime => Assert.Equal(chosen, tables.Where(t => runtime.GetTypeByMethodTable(t) is null)));
    }

    /// <summary>
    /// The runtime has other things of its own in the memory of the descriptors, and some start as a chunk of these does, with the
    /// address of a method table.
    /// </summary>
    [Theory]
    [MemberData(nameof(CasesOfOneProgram))]
    public void A_method_in_what_can_be_no_chunk_is_none(string id)
    {
        Assert.SkipUnless(OperatingSystem.IsLinux(), NoCheck);
        CorpusCase corpusCase = CorpusCase.Load(id);
        IGrouping<ulong, ulong>[] chunks;
        ulong[] later;
        ulong pointer, numbers, full;
        IGrouping<ulong, ulong>[] loaded = [];
        (ulong, ulong)[] changesOfLoaded = [];
        using (DumpSession session = Open(corpusCase))
        {
            IDataReader memory = session.Target.DataReader;
            pointer = (ulong)memory.PointerSize;
            IGrouping<ulong, ulong>[] all = [.. Types(session.Runtime!).SelectMany(static t => t.Methods).Select(static m => m.MethodDesc).Where(static m => m != 0).Distinct()
                .GroupBy(m => MethodTableCheck.ChunkOf(memory, m)!.Value).DistinctBy(c => memory.ReadPointer(c.Key))];
            chunks = all[..4];
            later = [.. chunks[2].Where(m => memory.Read(m + 2, out byte index) && index != 0)];
            numbers = memory.ReadPointer(chunks[2].Key + (2 * pointer));
            full = memory.ReadPointer(chunks[3].Key + (2 * pointer)) | (1UL << 32);

            // Since .NET 9 a chunk can have the module that loaded its methods, right behind them. This one says so, and has none there.
            if (new LibraryMemory(session.Runtime!).KeepsCodeData)
            {
                HashSet<ulong> used = [.. Types(session.Runtime!).Select(static t => t.MethodTable), .. all.Select(static c => c.Key)];
                loaded = [all[4..].First(c => !used.Contains(Behind(c.Key)))];
                changesOfLoaded = [(loaded[0].Key + (2 * pointer), memory.ReadPointer(loaded[0].Key + (2 * pointer)) | 0x8000_0000), (Behind(loaded[0].Key), 0)];
            }

            ulong Behind(ulong chunk) => chunk + (3 * pointer) + (((memory.ReadPointer(chunk + (2 * pointer)) & 0xFF) + 1) * pointer);
        }

        Assert.NotEmpty(later);

        // No address leads to the first one's next chunk, the second one's is of another type, the third one has room for the first of its
        // methods alone, and the fourth one's header has something where nothing is.
        WithChanges(corpusCase, [(chunks[0].Key + pointer, 1), (chunks[1].Key + pointer, chunks[2].Key), (chunks[2].Key + (2 * pointer), numbers & ~0xFFUL), (chunks[3].Key + (2 * pointer), full), .. changesOfLoaded],
            runtime => Assert.Equal([.. chunks[0], .. chunks[1], .. later, .. chunks[3], .. loaded.SelectMany(static c => c)],
                chunks.Concat(loaded).SelectMany(static c => c).Where(m => ClrCode.MethodDescribedAt(runtime, m) is null)));
    }

    /// <summary>
    /// The library reads what it takes for the class of a type as a whole. From a module's file it gets what the file has behind the
    /// first byte, also where the part of the file that is mapped there ends in between.
    /// </summary>
    [Theory]
    [MemberData(nameof(CasesOfOneProgram))]
    public void A_type_whose_class_runs_over_the_end_of_a_part_of_a_file_is_none(string id)
    {
        Assert.SkipUnless(OperatingSystem.IsLinux(), NoCheck);
        CorpusCase corpusCase = CorpusCase.Load(id);
        ulong[] types, ends;
        ulong pointer;
        using (DumpSession session = Open(corpusCase))
        {
            ClrRuntime runtime = session.Runtime!;
            IDataReader dump = runtime.DataTarget.DataReader;
            var memory = new LibraryMemory(runtime);
            pointer = (ulong)dump.PointerSize;
            HashSet<ulong> bases = [.. Types(runtime).Select(static t => t.BaseType?.MethodTable ?? 0)];
            types = [.. Types(runtime).Where(t => t.Module != runtime.CoreLibrary && !bases.Contains(t.MethodTable)).Select(static t => t.MethodTable).Take(MaxEnds)];

            // The class leads to its type behind two pointers. The file has null there, and nothing is mapped to it.
            byte[] bytes = new byte[3 * pointer];
            ends = [.. from module in runtime.EnumerateModules().Where(static m => m.ImageBase != 0 && File.Exists(m.Name))
                from end in EndsOfParts(module.Name!)
                let address = (module.ImageBase + end - 1) & ~(pointer - 1)
                where !dump.ReadPointer(address, out _) && !memory.ReadPointer(address + (2 * pointer), out _) && memory.Read(address, bytes) == bytes.Length
                    && BitConverter.ToUInt64(bytes, 2 * sizeof(ulong)) == 0
                select address];
            ends = [.. ends.Take(MaxEnds)];
        }

        Assert.NotEmpty(ends);
        WithChanges(corpusCase, types.Zip(ends, (type, end) => (type + 16 + (3 * pointer), end)),
            runtime => Assert.All(types[..ends.Length], t => Assert.Null(runtime.GetTypeByMethodTable(t))));

        static IEnumerable<ulong> EndsOfParts(string file)
        {
            using var image = new PEReader(File.OpenRead(file));
            return [.. image.PEHeaders.SectionHeaders.Select(static s => (ulong)s.VirtualAddress + (ulong)s.VirtualSize)];
        }
    }

    /// <summary>
    /// The library goes from a method to the module that loaded the method's type, and from a field to the module of the type that has the
    /// field.
    /// </summary>
    [Theory]
    [MemberData(nameof(CasesOfOneProgram))]
    public void No_type_without_a_module_has_a_method_or_a_field(string id)
    {
        Assert.SkipUnless(OperatingSystem.IsLinux(), NoCheck);
        CorpusCase corpusCase = CorpusCase.Load(id);
        (ulong Table, ulong Written, ulong FirstField, ulong[] Methods)[] types;
        ulong pointer;
        bool keepsCodeData;
        using (DumpSession session = Open(corpusCase))
        {
            IDataReader memory = session.Target.DataReader;
            pointer = (ulong)memory.PointerSize;
            nint library = FieldRecords.LibraryOf(session.Runtime!);
            keepsCodeData = new LibraryMemory(session.Runtime!).KeepsCodeData;
            // As a session opens, ClrMD looks through the names of all types of the runtime's own library.
            types = [.. from type in Types(session.Runtime!)
                where type.Module != session.Runtime!.CoreLibrary && type.BaseType is not null && OwnFields(type) >= 2
                let methods = type.Methods.Select(static m => m.MethodDesc).Where(m => MethodTableCheck.ChunkOf(memory, m) is { } chunk && memory.ReadPointer(chunk) == type.MethodTable).ToArray()
                where methods.Length != 0
                select (type.MethodTable, memory.ReadPointer(type.MethodTable + 16 + (2 * pointer)), DacProcess.MethodTableAt(library, type.MethodTable)!.FirstField, methods)];
        }

        // The first type has no module, and the second one's is not one. The second field of the third is of no type, and
        // that of the fourth of one without a module. Since .NET 9 the module that loaded the type is where the runtime writes to:
        // the fifth type has none there, and the sixth no such place.
        ulong toModule = 16 + pointer;
        (ulong, ulong)[] changes =
        [
            (types[0].Table + toModule, 0),
            (types[1].Table + toModule, types[0].Table),
            (types[2].FirstField + pointer + (2 * sizeof(uint)), 0),
            (types[3].FirstField + pointer + (2 * sizeof(uint)), types[0].Table),
            .. keepsCodeData ? [(types[4].Written + pointer, 0UL), (types[5].Table + toModule + pointer, 0UL)] : Array.Empty<(ulong, ulong)>(),
        ];
        WithChanges(corpusCase, changes, runtime =>
        {
            var none = types.Take(7).Where((_, i) => i < 2 || (keepsCodeData && i is 4 or 5)).ToArray();
            Assert.Equal(none.SelectMany(static t => t.Methods), types.Take(7).SelectMany(static t => t.Methods).Where(m => ClrCode.MethodDescribedAt(runtime, m) is null));
            Assert.Equal(none, types.Take(7).Where(t => runtime.GetTypeByMethodTable(t.Table) is null));
            Assert.All(types[2..4], t => Assert.Equal(1, OwnFields(runtime.GetTypeByMethodTable(t.Table)!)));
        });

        static int OwnFields(ClrType type) => type.Fields.Count(f => f.ContainingType == type) + type.StaticFields.Length + type.ThreadStaticFields.Length;
    }

    /// <summary>
    /// The runtime makes places for many DynamicMethods at once, and uses that of one that is gone again. The library follows null in
    /// those that no method has.
    /// </summary>
    [Theory]
    [MemberData(nameof(Cases))]
    public void A_place_for_a_dynamic_method_that_no_method_has_is_no_method(string id)
    {
        CorpusCase corpusCase = CorpusCase.Load(id);
        Assert.SkipWhen(corpusCase.IsNetFramework, "The check is made for the libraries of .NET.");
        using DumpSession session = Open(corpusCase);
        ClrRuntime runtime = session.Runtime!;
        IDataReader memory = runtime.DataTarget.DataReader;
        ulong[] methods = [.. runtime.Heap.EnumerateObjects().Where(static o => o.Type?.Name == "System.Reflection.Emit.DynamicMethod")
            .Select(static o => o.ReadObjectField("_methodHandle")).Where(static h => !h.IsNull)
            .Select(h => memory.ReadPointer(h.ReadValueTypeField("m_value").Address)).Distinct()];
        Assert.SkipWhen(methods.Length == 0, $"{id} has no dynamic method that has code.");
        var library = new LibraryMemory(runtime);
        Assert.All(methods, m => Assert.True(MethodTableCheck.IsPossibleMethod(library, m)));

        ulong pointer = (ulong)memory.PointerSize;
        ulong toResolver = (library.KeepsCodeData ? 5UL : 4) * pointer;
        ulong toHandle = (library.MajorVersion >= 10 ? 3UL : 2) * pointer;
        int unused = 0;
        bool known = false;
        foreach (ulong chunk in methods.Select(m => MethodTableCheck.ChunkOf(memory, m)).OfType<ulong>().Distinct())
        {
            // How many pointers its descriptors take and how many there are, each less one. All have the same size, and only where one
            // starts is a place: the byte that says which one it is can have the right number elsewhere too.
            byte[] sizes = new byte[2];
            if (memory.Read(chunk + (2 * pointer), sizes) != sizes.Length)
            {
                continue;
            }

            ulong first = chunk + (3 * pointer), all = (sizes[0] + 1UL) * pointer, size = all / (sizes[1] + 1UL);
            Assert.All(methods.Where(m => MethodTableCheck.ChunkOf(memory, m) == chunk), m => Assert.Equal(0UL, (m - first) % size));
            for (ulong place = first; place < first + all; place += size)
            {
                if (MethodTableCheck.ChunkOf(memory, place) != chunk)
                {
                    continue;
                }

                known |= !methods.Contains(place) && memory.ReadPointer(place + toResolver, out ulong resolver) && memory.ReadPointer(resolver + toHandle, out ulong handle) && handle == 0;
                ClrMethod? method = runtime.GetMethodByHandle(place);
                if (!MethodTableCheck.IsPossibleMethod(library, place))
                {
                    unused++;
                    // On Windows the library gets over a null, so it is asked about every address.
                    Assert.True(method is null || OperatingSystem.IsWindows());
                }
            }
        }

        // Dumps of Windows can lack the places that no method has, or what they lead to.
        Assert.SkipWhen(unused == 0 && !known, $"{id} lacks what the places lead to.");
        Assert.NotEqual(0, unused);
    }

    /// <summary>
    /// What the runtime writes to call a delegate that has several targets is on the stack of each event that is being raised. To map
    /// it to IL, the library looks for a slot that it has not got.
    /// </summary>
    [Theory]
    [MemberData(nameof(CasesOfDelegates))]
    public void The_code_that_calls_several_targets_has_no_map_to_IL(string id)
    {
        using DumpSession session = Open(CorpusCase.Load(id));
        ClrRuntime runtime = session.Runtime!;
        ClrMethod[] callers = [.. runtime.Heap.EnumerateObjects().Where(static o => o.Type is { } type && ClrDelegates.Layout(type) is { } layout && ClrDelegates.InvocationCount(o, layout) > 1)
            .Select(o => ClrCode.MethodAt(runtime, (ulong)o.ReadField<nint>("_methodPtr"))).OfType<ClrMethod>().Where(static m => m.NativeCode != 0).DistinctBy(static m => m.MethodDesc)];
        Assert.SkipWhen(callers.Length == 0, $"{id} lacks what the delegates lead to.");
        Assert.Contains(callers, static m => !ClrCode.HasInstances(m));

        Assert.All(callers, m =>
        {
            Assert.Null(session.Dac!.IlOffset(m.NativeCode));
            Assert.Empty(ClrCode.ILMapOf(m));
            Assert.Empty(MethodReport.Read(session, m.NativeCode).ILToNative);
        });

        // A method of a generic type that the program wrote has one.
        Assert.All(runtime.Threads.SelectMany(static t => t.EnumerateStackTrace()).Select(static f => f.Method).OfType<ClrMethod>().Where(static m => (m.MetadataToken & 0xFFFFFF) != 0),
            static m => Assert.True(ClrCode.HasInstances(m)));
    }

    /// <summary>
    /// A person can give any address, and so can a word that is read for one. Each process has its records elsewhere, so each new corpus
    /// asks for others.
    /// </summary>
    [Theory]
    [MemberData(nameof(Cases))]
    public void Any_address_can_be_asked_for(string id)
    {
        using DumpSession session = Open(CorpusCase.Load(id));
        ClrRuntime runtime = session.Runtime!;
        IDataReader memory = runtime.DataTarget.DataReader;
        var lookup = new AddressLookup(runtime, session.Dac, session.MemoryMap);
        var random = new Random(RandomAddresses);

        // As many of each kind: the runtime has a hundred heaps, and few stacks.
        MemoryRange[][] kinds = [.. runtime.EnumerateClrNativeHeaps().Select(static h => (Kind: h.Kind.ToString(), h.MemoryRange))
            .Concat(runtime.Heap.Segments.Select(static s => (Kind: nameof(ClrSegment), s.ObjectRange)))
            .Concat(StackBounds.Read(runtime).Values.Select(static s => (Kind: nameof(StackBounds), new MemoryRange(s.Base - StackBytes, s.Base))))
            .Concat(memory.EnumerateModules().Where(static m => m.ImageSize > 0).Select(static m => (Kind: nameof(ModuleInfo), new MemoryRange(m.ImageBase, m.ImageBase + (ulong)m.ImageSize))))
            .Where(static a => a.Item2.Length > (ulong)sizeof(ulong)).GroupBy(static a => a.Kind, static (_, areas) => areas.Select(static a => a.Item2).ToArray())];

        for (int i = 0; i < RandomAddresses; i++)
        {
            MemoryRange[] areas = kinds[random.Next(kinds.Length)];
            MemoryRange area = areas[random.Next(areas.Length)];
            ulong address = (area.Start + (ulong)random.NextInt64((long)area.Length)) & ~(ulong)(memory.PointerSize - 1);

            // What is there can lead to something else, and that again.
            for (int steps = random.Next(3); steps > 0 && memory.ReadPointer(address, out ulong next) && next != 0; steps--)
            {
                address = next;
            }

            _ = lookup.At(address).Count();
            Ask<UnknownMethodException>(() => MethodReport.Read(session, address));
            Ask<UnknownObjectException>(() => ObjectReport.Read(session, address, new ObjectOptions(), TestContext.Current.CancellationToken));
            Ask<UnknownTypeException>(() => RuntimeReport.ReadType(session, Hex.Address(address), TestContext.Current.CancellationToken));
        }

        // Most are none of these.
        static void Ask<TUnknown>(Action read)
            where TUnknown : Exception
        {
            if (Record.Exception(read) is { } exception)
            {
                Assert.IsAssignableFrom<TUnknown>(exception);
            }
        }
    }

    // A copy of a case's dump that holds other words at some addresses.
    private static void WithChanges(CorpusCase corpusCase, IEnumerable<(ulong Address, ulong Word)> changes, Action<ClrRuntime> check)
    {
        string folder = Directory.CreateTempSubdirectory("dumpminer-changed-").FullName;
        try
        {
            string copy = Path.Combine(folder, "dump.dmp");
            File.Copy(corpusCase.DumpPath, copy);
            foreach ((ulong address, ulong word) in changes)
            {
                DumpMemory.Write(copy, address, word);
            }

            using DumpSession changed = DumpSession.Open(copy, corpusCase.OpenOptions, TestContext.Current.CancellationToken);
            check(changed.Runtime!);
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    private static DumpSession Open(CorpusCase corpusCase) => DumpSession.Open(corpusCase.DumpPath, corpusCase.OpenOptions, TestContext.Current.CancellationToken);

    private static IEnumerable<ClrType> Types(ClrRuntime runtime) =>
        runtime.EnumerateModules().SelectMany(static m => m.EnumerateTypeDefToMethodTableMap()).Select(t => runtime.GetTypeByMethodTable(t.MethodTable)).OfType<ClrType>();
}
