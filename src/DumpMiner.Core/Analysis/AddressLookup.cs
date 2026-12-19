// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Buffers.Binary;
using System.Globalization;
using DumpMiner.Dumps;
using DumpMiner.Memory;
using DumpMiner.Modules;
using Microsoft.Diagnostics.Runtime;
using Microsoft.Diagnostics.Runtime.DataReaders.Implementation;

namespace DumpMiner.Analysis;

/// <summary>
/// What addresses are in a dump's runtime, as <c>whatis</c> names them, the most specific first. The runtime's lists of
/// modules, domains with their loader heaps, threads with their stacks and GC handles are each read once, when the first
/// address needs them, so that many addresses, such as every pointer of a range of memory, cost one read of each.
/// </summary>
/// <param name="runtime">The dump's runtime.</param>
/// <param name="dac">A second instance of the runtime's data access library, which finds the method of native code
/// before ClrMD reads it; null to let ClrMD find it.</param>
/// <param name="held">
/// The addresses the dump holds, by its own index, when DumpMiner reads it. A method table or descriptor is looked up only
/// at an address the dump holds: ClrMD reads an ELF core's notes as memory at address 0.
/// </param>
internal sealed class AddressLookup(ClrRuntime runtime, DacProcess? dac, AddressRanges? held)
{
    private const int MaxFrames = 4096;

    private (ulong Base, ulong Size, ClrModule? Managed, string? File)[]? _images;
    private Dictionary<ulong, List<ClrModule>>? _moduleRecords;
    private (ClrAppDomain Domain, RuntimeDomainKind Kind, ClrNativeHeapInfo[] Heaps)[]? _domains;
    private (string Owner, ClrNativeHeapInfo[] Heaps)[]? _collectibleHeaps;
    private AddressRanges? _loaderHeaps;
    private ThreadStack[]? _threads;
    private Dictionary<ulong, List<ClrHandle>>? _handles;

    /// <summary>What the address is, the most specific first; nothing for 0 and for an address nothing of the dump is at.</summary>
    public IEnumerable<WhatIsMeaning> At(ulong address)
    {
        if (address == 0)
        {
            yield break;
        }

        foreach (WhatIsMeaning meaning in OnHeap(runtime.Heap, address))
        {
            yield return meaning;
        }

        bool typeData = address % (ulong)runtime.DataTarget.DataReader.PointerSize == 0 && MayHoldTypeData(address);
        if (typeData && runtime.GetTypeByMethodTable(address) is { } type && type.MethodTable == address)
        {
            yield return new WhatIsMeaning
            {
                Kind = WhatIsKind.MethodTable,
                Description = $"The method table of {type.DisplayName ?? "a type without a name"}: what the runtime keeps of the type.",
                Type = type.DisplayName,
                MethodTable = Hex.Address(address),
                Module = type.Module is { } module ? CodeTarget.FileName(module) : null,
            };
        }

        if (typeData && MethodByDescriptor(address) is { } described)
        {
            MethodRef method = ClrMapping.Method(described);
            yield return new WhatIsMeaning
            {
                Kind = WhatIsKind.MethodDesc,
                Description = $"The method descriptor of {method.Signature ?? method.Name}: the runtime's record of the method.",
                Method = method,
                Module = method.Module,
            };
        }

        if (MethodByInstruction(address) is { } running)
        {
            MethodRef method = ClrMapping.Method(running);
            HotColdRegions code = running.HotColdInfo;
            bool hot = address - code.HotStart < code.HotSize;
            bool cold = !hot && code.ColdSize > 0 && address - code.ColdStart < code.ColdSize;
            long? offset = hot ? (long)(address - code.HotStart) : null;

            // Outside the method's code, the address is in a stub the runtime keeps for the method, such as its precode.
            string where = hot ? $"+0x{offset:x} into the native code of" : cold ? "in the cold part of the native code of" : "in a stub the runtime keeps for";
            yield return new WhatIsMeaning
            {
                Kind = WhatIsKind.NativeCode,
                Description = $"{where} {method.Signature ?? method.Name}.",
                Method = method,
                Module = method.Module,
                Start = hot ? Hex.Address(code.HotStart) : cold ? Hex.Address(code.ColdStart) : null,
                Offset = offset,
            };
        }

        foreach (WhatIsMeaning meaning in InRuntime(address))
        {
            yield return meaning;
        }

        foreach (var (imageBase, size, managed, fileName) in _images ??= Images())
        {
            if (address - imageBase < Math.Max(size, 1))
            {
                string file = managed is not null ? CodeTarget.FileName(managed) : ModuleExtractor.FileNameOf(fileName ?? Hex.Address(imageBase));
                long offset = (long)(address - imageBase);
                string kind = managed is not null ? ".NET module" : "native module";
                yield return new WhatIsMeaning
                {
                    Kind = WhatIsKind.ModuleImage,
                    Description = offset == 0 ? $"The image base of the {kind} {file}." : $"+0x{offset:x} into the image of the {kind} {file}.",
                    Module = file,
                    Start = Hex.Address(imageBase),
                    Offset = offset,
                };
            }
        }

        foreach (ThreadStack stack in _threads ??= [.. runtime.Threads.Select(static t => new ThreadStack(t))])
        {
            ClrThread thread = stack.Thread;
            if (thread.Address == address)
            {
                yield return new WhatIsMeaning
                {
                    Kind = WhatIsKind.Thread,
                    Description = $"The runtime's record of thread {thread.ManagedThreadId} (OS thread 0x{thread.OSThreadId:x}).",
                    Thread = thread.ManagedThreadId,
                    OsThreadId = thread.OSThreadId,
                };
            }

            if (thread.StackLimit != 0 && thread.StackBase > thread.StackLimit)
            {
                if (address - thread.StackLimit < thread.StackBase - thread.StackLimit)
                {
                    yield return new WhatIsMeaning
                    {
                        Kind = WhatIsKind.Stack,
                        Description = $"On the stack of thread {thread.ManagedThreadId} (OS thread 0x{thread.OSThreadId:x}), 0x{thread.StackBase - address:x} bytes below its base.",
                        Thread = thread.ManagedThreadId,
                        OsThreadId = thread.OSThreadId,
                        Start = Hex.Address(thread.StackLimit),
                        Offset = (long)(address - thread.StackLimit),
                    };
                }
            }
            else if (stack.FrameSpan is ({ } lowest, { } highest) && address >= lowest && address <= highest)
            {
                // Dumps of Linux give no stack bounds: the stack pointers of the frames the runtime walks stand for them.
                yield return new WhatIsMeaning
                {
                    Kind = WhatIsKind.Stack,
                    Description = $"On the stack of thread {thread.ManagedThreadId} (OS thread 0x{thread.OSThreadId:x}), among its frames.",
                    Thread = thread.ManagedThreadId,
                    OsThreadId = thread.OSThreadId,
                    Start = Hex.Address(lowest),
                    Offset = (long)(address - lowest),
                };
            }
        }

        _handles ??= runtime.EnumerateHandles().GroupBy(static h => h.Address).ToDictionary(static g => g.Key, static g => g.ToList());
        foreach (ClrHandle handle in _handles.GetValueOrDefault(address) ?? [])
        {
            string? target = handle.Object.IsValid ? handle.Object.Type?.DisplayName : null;
            yield return new WhatIsMeaning
            {
                Kind = WhatIsKind.Handle,
                Description = handle.Object.IsValid
                    ? $"A {Reporting.Markdown.Words(HandleTable.KindOf(handle.HandleKind))} GC handle to the {target ?? "object"} at {Hex.Address(handle.Object.Address)}."
                    : $"A {Reporting.Markdown.Words(HandleTable.KindOf(handle.HandleKind))} GC handle that holds no object.",
                Handle = HandleTable.KindOf(handle.HandleKind),
                ObjectAddress = handle.Object.IsValid ? Hex.Address(handle.Object.Address) : null,
                Type = target,
            };
        }
    }

    // The images of the modules, by image base, in the order the data target and then the runtime list them. A macOS core
    // lists no PE images in its loader list, so the runtime's own module list is read as well; a module of unknown size
    // still owns its image base.
    private (ulong Base, ulong Size, ClrModule? Managed, string? File)[] Images()
    {
        var images = new Dictionary<ulong, (ulong Size, ClrModule? Managed, string? File)>();
        foreach (ModuleInfo image in runtime.DataTarget.EnumerateModules())
        {
            images.TryAdd(image.ImageBase, (ModuleImage.Size(image, runtime.DataTarget.DataReader), null, image.FileName));
        }

        foreach (ClrModule module in runtime.EnumerateModules())
        {
            if (!module.IsDynamic && module.ImageBase != 0)
            {
                images[module.ImageBase] = images.TryGetValue(module.ImageBase, out var listed)
                    ? listed with { Managed = module }
                    : (module.Size, module, null);
            }
        }

        return [.. images.Select(static i => (i.Key, i.Value.Size, i.Value.Managed, i.Value.File))];
    }

    private static IEnumerable<WhatIsMeaning> OnHeap(ClrHeap heap, ulong address)
    {
        if (heap.GetSegmentByAddress(address) is not { } segment)
        {
            yield break;
        }

        // The object is found by walking the segment before its type is asked for: the type of what is not an object, such
        // as a header word read as a method table, hands the runtime's DAC an arbitrary pointer.
        ClrObject start = ObjectReader.At(heap, address) is { } exact ? exact.Object : heap.FindPreviousObjectOnSegment(address + 1);
        int pointer = heap.Runtime.DataTarget.DataReader.PointerSize;

        // An object's own bytes start at the header word in front of it, which its size counts, so they end a pointer short
        // of where the walk steps to the next object: what lies past them is padding or the next object's header word.
        bool pastOwnBytes = !start.IsValid || address - start.Address + (ulong)pointer >= start.Size;
        if (pastOwnBytes && HeaderWord(heap, segment, start, address, pointer) is { } header)
        {
            yield return header;
            yield break;
        }

        if (pastOwnBytes || start.Type is not { } type)
        {
            yield return new WhatIsMeaning
            {
                Kind = WhatIsKind.HeapSegment,
                Description = $"In the heap's segment at {Hex.Address(segment.Start)}, outside every object.",
                Start = Hex.Address(segment.Start),
                Offset = (long)(address - segment.Start),
            };
            yield break;
        }

        if (type.IsFree)
        {
            yield return new WhatIsMeaning
            {
                Kind = WhatIsKind.Free,
                Description = $"Free space of the heap: {start.Size:N0} bytes from {Hex.Address(start.Address)} that the GC can allocate again.",
                Start = Hex.Address(start.Address),
                Offset = (long)(address - start.Address),
            };
            yield break;
        }

        long offset = (long)(address - start.Address);
        if (offset == 0)
        {
            yield return new WhatIsMeaning
            {
                Kind = WhatIsKind.ObjectStart,
                Description = $"An object of the type {type.DisplayName ?? "without a name"}, {start.Size:N0} bytes.",
                ObjectAddress = Hex.Address(start.Address),
                Type = type.DisplayName,
                MethodTable = Hex.Address(type.MethodTable),
            };
            yield break;
        }

        string? field = null;
        long? index = null;
        if (type.IsArray && type.ComponentSize > 0 && offset >= 2 * pointer)
        {
            index = (offset - (2 * pointer)) / type.ComponentSize;
        }
        else
        {
            field = type.Fields.FirstOrDefault(f => f.Size > 0 && offset - pointer >= f.Offset && offset - pointer < f.Offset + f.Size)?.Name;
        }

        string what = field is not null ? $", in its field {field}" : index is not null ? $", in its element {index.Value.ToString(CultureInfo.InvariantCulture)}" : string.Empty;
        yield return new WhatIsMeaning
        {
            Kind = WhatIsKind.InsideObject,
            Description = $"+0x{offset:x} into the {type.DisplayName ?? "object"} at {Hex.Address(start.Address)}{what}.",
            ObjectAddress = Hex.Address(start.Address),
            Type = type.DisplayName,
            MethodTable = Hex.Address(type.MethodTable),
            Offset = offset,
            Field = field,
            Index = index,
        };
    }

    // The header word that holds the address: of the object after the one the walk found, or of the segment's first object.
    private static WhatIsMeaning? HeaderWord(ClrHeap heap, ClrSegment segment, ClrObject before, ulong address, int pointer)
    {
        ulong next = before.IsValid ? heap.FindNextObjectOnSegment(before.Address, carefully: true) : segment.FirstObjectAddress;
        if (next <= address || next - address > (ulong)pointer || heap.GetObject(next) is not { IsValid: true, IsFree: false, Type: { } type })
        {
            return null;
        }

        return new WhatIsMeaning
        {
            Kind = WhatIsKind.InsideObject,
            Description = string.Create(CultureInfo.InvariantCulture, $"In the header word of the {type.DisplayName ?? "object"} at {Hex.Address(next)}: the {pointer} bytes in front of it, which its size counts."),
            ObjectAddress = Hex.Address(next),
            Type = type.DisplayName,
            MethodTable = Hex.Address(type.MethodTable),
            Offset = -(long)(next - address),
        };
    }

    // The runtime's own records at the address: a module's, a domain's, and the loader heap that holds it.
    private IEnumerable<WhatIsMeaning> InRuntime(ulong address)
    {
        _moduleRecords ??= runtime.EnumerateModules().GroupBy(static m => m.Address).ToDictionary(static g => g.Key, static g => g.ToList());
        foreach (ClrModule module in _moduleRecords.GetValueOrDefault(address) ?? [])
        {
            string file = CodeTarget.FileName(module);
            yield return new WhatIsMeaning
            {
                Kind = WhatIsKind.RuntimeModule,
                Description = $"The runtime's record of the module {file}.",
                Module = file,
            };
        }

        foreach (var (domain, kind, heaps) in Domains())
        {
            if (domain.Address == address)
            {
                yield return new WhatIsMeaning
                {
                    Kind = WhatIsKind.Domain,
                    Description = $"The runtime's record of the {DomainName(domain, kind)}.",
                };
            }

            if (InLoaderHeap(address, heaps, $"of the {DomainName(domain, kind)}") is { } meaning)
            {
                yield return meaning;
            }
        }

        foreach ((string owner, ClrNativeHeapInfo[] heaps) in CollectibleHeaps())
        {
            if (InLoaderHeap(address, heaps, owner) is { } meaning)
            {
                yield return meaning;
            }
        }
    }

    private static WhatIsMeaning? InLoaderHeap(ulong address, ClrNativeHeapInfo[] heaps, string whose)
    {
        foreach (ClrNativeHeapInfo heap in heaps)
        {
            if (heap.MemoryRange.Contains(address))
            {
                LoaderHeapKind heapKind = RuntimeReport.HeapKind(heap.Kind);
                return new WhatIsMeaning
                {
                    Kind = WhatIsKind.LoaderHeap,
                    Description = $"In a {Reporting.Markdown.Words(heapKind)} loader heap {whose}, where the runtime keeps its data of the types and methods it loaded.",
                    LoaderHeap = heapKind,
                    Start = Hex.Address(heap.MemoryRange.Start),
                    Offset = (long)(address - heap.MemoryRange.Start),
                };
            }
        }

        return null;
    }

    private (ClrAppDomain Domain, RuntimeDomainKind Kind, ClrNativeHeapInfo[] Heaps)[] Domains() =>
        _domains ??= [.. ((IEnumerable<(ClrAppDomain?, RuntimeDomainKind)>)[(runtime.SystemDomain, RuntimeDomainKind.System), (runtime.SharedDomain, RuntimeDomainKind.Shared), .. runtime.AppDomains.Select(static d => ((ClrAppDomain?)d, RuntimeDomainKind.Application))])
            .Where(static d => d.Item1 is not null)
            .Select(static d => (d.Item1!, d.Item2, d.Item1!.EnumerateLoaderAllocatorHeaps().ToArray()))];

    // The loader heaps of every loader allocator: each domain's, and each collectible assembly's own, which keeps the
    // method tables and descriptors of the types it loaded apart from the domain's.
    private IEnumerable<ClrNativeHeapInfo> LoaderHeaps() =>
        Domains().SelectMany(static d => d.Heaps).Concat(CollectibleHeaps().SelectMany(static c => c.Heaps));

    // Each collectible loader allocator, named by its address and the modules it loaded, which are named by address when
    // they have no name (Reflection.Emit), as the runtime view names them.
    private (string Owner, ClrNativeHeapInfo[] Heaps)[] CollectibleHeaps()
    {
        if (_collectibleHeaps is null)
        {
            HashSet<ulong> domains = [.. Domains().Select(static d => d.Domain.LoaderAllocator)];
            _collectibleHeaps = [.. runtime.EnumerateModules()
                .Where(m => m.LoaderAllocator != 0 && !domains.Contains(m.LoaderAllocator))
                .GroupBy(static m => m.LoaderAllocator)
                .Select(static g =>
                {
                    string[] modules = [.. g.Select(static m => DumpAssemblies.NameOf(m) ?? Hex.Address(m.Address)).Distinct(StringComparer.Ordinal)];
                    string owner = $"of the loader allocator {Hex.Address(g.Key)} of collectible module{(modules.Length == 1 ? "" : "s")} {string.Join(", ", modules)}";
                    return (owner, g.First().EnumerateLoaderAllocatorHeaps().ToArray());
                })];
        }

        return _collectibleHeaps;
    }

    // The runtime's data access library crashes on some memory read as a method table or descriptor, so an address is
    // looked up only where the runtime keeps them: in its loader heaps, at the free space's method table, and with .NET
    // Framework in the images of modules, where native images keep theirs. A runtime that lists no loader heaps has every
    // address the dump holds looked up.
    private bool MayHoldTypeData(ulong address)
    {
        if (held is { Ranges.Count: > 0 } && !held.Contains(address))
        {
            return false;
        }

        _loaderHeaps ??= AddressRanges.From(LoaderHeaps().Select(static h => new AddressRange(h.MemoryRange.Start, h.MemoryRange.End)));
        return _loaderHeaps.Ranges.Count == 0
            || _loaderHeaps.Contains(address)
            || address == runtime.Heap.FreeType.MethodTable
            || (runtime.ClrInfo.Flavor == ClrFlavor.Desktop && (_images ??= Images()).Any(i => address - i.Base < Math.Max(i.Size, 1)));
    }

    // The method whose native code, or stub, holds the instruction at the address. ClrMD finds the descriptor of the
    // code's method, else the stub's, and reads the method from it. A stub's can be one the data access library crashes
    // on, as a collected dynamic method's stub stays, so the descriptor is found first, and a stub's is checked as
    // MethodByDescriptor checks one.
    private ClrMethod? MethodByInstruction(ulong address)
    {
        // A stub's descriptor is read from the stub's own data: asked for that of a return buffer stub, the data access
        // library crashes (see ClrCode.MethodAt).
        if (ClrCode.InStubHeap(runtime, address))
        {
            IDataReader reader = runtime.DataTarget.DataReader;
            return ClrCode.StubMethodDesc(reader, reader.Architecture, address) is { } stubDescriptor ? MethodByDescriptor(stubDescriptor) : null;
        }

        if (dac is null)
        {
            return runtime.GetMethodByInstructionPointer(address);
        }

        ulong methodDesc = dac.MethodDescAt(address, out bool inCode);
        return methodDesc != 0 && (inCode || MethodByDescriptor(methodDesc) is not null) ? runtime.GetMethodByInstructionPointer(address) : null;
    }

    // The method whose descriptor is at the address. The data access library crashes on some memory read as a method
    // descriptor: a collected dynamic method's, or one whose code data is missing. So with .NET 8 and later (and a .NET
    // whose version the dump does not tell, as on Linux) the descriptor is found among the methods of the method table its
    // chunk records, which is read as the runtime lays it out: the chunk's header (its method table, the next chunk, and four bytes, aligned to a pointer) comes as many
    // pointers before the descriptor as the descriptor's byte at offset 2 says. In every runtime the low three bits of the
    // flags at offset 6 are 7 for a dynamic method, whose type lists collected ones too, so none of those is looked up.
    private ClrMethod? MethodByDescriptor(ulong address)
    {
        IDataReader reader = runtime.DataTarget.DataReader;
        Span<byte> start = stackalloc byte[8];
        if (reader.Read(address, start) != start.Length || (BinaryPrimitives.ReadUInt16LittleEndian(start[6..]) & 7) == 7)
        {
            return null;
        }

        if (runtime.ClrInfo is not { Flavor: ClrFlavor.Core, Version.Major: 0 or >= 8 })
        {
            return runtime.GetMethodByHandle(address);
        }

        ulong pointer = (ulong)reader.PointerSize;
        ulong chunk = address - ((2 * pointer) + 4 + pointer - 1) / pointer * pointer - (start[2] * pointer);
        return chunk < address && reader.ReadPointer(chunk, out ulong table) && table % pointer == 0 && MayHoldTypeData(table)
            && runtime.GetTypeByMethodTable(table) is { } type && type.MethodTable == table
                ? type.Methods.FirstOrDefault(m => m.MethodDesc == address)
                : null;
    }

    private static string DomainName(ClrAppDomain domain, RuntimeDomainKind kind) => kind switch
    {
        RuntimeDomainKind.System => "system domain",
        RuntimeDomainKind.Shared => "shared domain",
        _ => string.IsNullOrEmpty(domain.Name) ? $"application domain {domain.Id}" : $"application domain {domain.Id} ({domain.Name})",
    };

    // A thread, with the lowest and highest stack pointers of its frames (at most the first thousands of them), walked
    // when an address first needs them.
    private sealed class ThreadStack(ClrThread thread)
    {
        private (ulong? Lowest, ulong? Highest)? _frameSpan;

        public ClrThread Thread => thread;

        public (ulong? Lowest, ulong? Highest) FrameSpan => _frameSpan ??= Walk(thread);

        private static (ulong? Lowest, ulong? Highest) Walk(ClrThread thread)
        {
            ulong? lowest = null;
            ulong? highest = null;
            foreach (ClrStackFrame frame in thread.EnumerateStackTrace().Take(MaxFrames))
            {
                if (frame.StackPointer != 0)
                {
                    lowest = Math.Min(lowest ?? ulong.MaxValue, frame.StackPointer);
                    highest = Math.Max(highest ?? 0, frame.StackPointer);
                }
            }

            return (lowest, highest);
        }
    }
}
