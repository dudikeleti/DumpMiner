// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Reflection;
using System.Runtime.InteropServices;
using DumpMiner.Memory;
using Microsoft.Diagnostics.Runtime;

namespace DumpMiner.Dumps;

/// <summary>
/// The memory of a dump as the runtime's library sees it. Where the dump lacks what a module's file was mapped to, and the file is on
/// this machine, ClrMD gives the library what the file has there. So an address that is taken for one of the runtime's records can
/// lead the library into a file's code, to null pointers that the dump does not show.
/// </summary>
internal sealed unsafe class LibraryMemory : IMemoryReader
{
    private const BindingFlags Hidden = BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public;

    private const int FirstMajorVersionWithOneBit = 7;

    private readonly IMemoryReader _dump;

    // Where the runtime's file is in memory, and whether an object that is known to be the runtime's own starts with an address there.
    private readonly AddressRange[] _runtime;
    private readonly bool _knowsObjects;

    // What ClrMD answers the library's reads with, the method for it, and what makes an address of the type that it takes.
    private readonly object? _target;
    private readonly MethodInfo? _read;
    private readonly ConstructorInfo? _address;

    public LibraryMemory(ClrRuntime runtime)
    {
        _dump = runtime.DataTarget.DataReader;
        ModuleInfo image = runtime.ClrInfo.ModuleInfo;
        _runtime = [new(image.ImageBase, image.ImageBase + (ulong)Math.Max(image.ImageSize, 0)), .. image.Kind == ModuleKind.MachO ? MemoryComposition.LoadedSegments(_dump.Read, image.ImageBase)?.Segments ?? [] : []];
        _knowsObjects = runtime.ClrInfo.Flavor == ClrFlavor.Core && HasObjectOfRuntime(runtime.BaseClassLibrary.Address);
        ClassTag = runtime.ClrInfo.Flavor == ClrFlavor.Core && DumpSession.MajorVersion(runtime.ClrInfo) >= FirstMajorVersionWithOneBit ? 1UL : 3;
        KeepsCodeData = FieldRecords.LibraryOf(runtime) is not 0 and var instance && DacProcess.HasStaticsByType(instance);
        object? library = FieldRecords.Services(runtime) is { } services ? services.GetType().GetField("_dac", Hidden)?.GetValue(services) : null;
        _target = library?.GetType().GetProperty("DacDataTarget", Hidden)?.GetValue(library);
        _read = _target?.GetType().GetMethod("ReadVirtual", Hidden);
        _address = _read?.GetParameters() is [{ ParameterType: var address }, _, _, _] ? address.GetConstructor(Hidden, [typeof(ulong)]) : null;
    }

    /// <summary>Whether this version of ClrMD reads the files where that is known. When not, only the dump's own memory is read.</summary>
    public bool ReadsFiles => _address is not null;

    /// <summary>Whether each method's descriptor leads to a record of its own on the method's code, as in .NET 9 and later.</summary>
    public bool KeepsCodeData { get; }

    /// <summary>
    /// The lowest bits of a method table's pointer to its <c>EEClass</c> that say what it leads to. Up to .NET 6 there are two of them.
    /// </summary>
    public ulong ClassTag { get; }

    public int PointerSize => _dump.PointerSize;

    /// <summary>
    /// Whether an object of the runtime itself is at an address: one that starts with where its class has its virtual methods, in the
    /// runtime's file. Of such an object the library reads a copy in which it has put an address of its own there, another one
    /// each time that it is loaded.
    /// </summary>
    public bool HasObjectOfRuntime(ulong address) => ReadPointer(address, out ulong methods) && _runtime.Any(r => r.Contains(methods));

    /// <summary>Whether no module's record can be at an address: something else is there.</summary>
    public bool HasNoModule(ulong address) => _knowsObjects && ReadPointer(address, out _) && !HasObjectOfRuntime(address);

    public int Read(ulong address, Span<byte> buffer)
    {
        int read = _dump.Read(address, buffer);
        if (read > 0 || _address is null)
        {
            return read;
        }

        fixed (byte* start = buffer)
        {
            object?[] arguments = [_address.Invoke([address]), (nint)start, buffer.Length, 0];
            return _read!.Invoke(_target, arguments) is true ? (int)arguments[^1]! : 0;
        }
    }

    public bool Read<T>(ulong address, out T value)
        where T : unmanaged
    {
        if (_dump.Read(address, out value))
        {
            return true;
        }

        Span<byte> bytes = stackalloc byte[sizeof(T)];
        bool isRead = Read(address, bytes) == bytes.Length;
        value = isRead ? MemoryMarshal.Read<T>(bytes) : default;
        return isRead;
    }

    public T Read<T>(ulong address)
        where T : unmanaged => Read(address, out T value) ? value : default;

    public bool ReadPointer(ulong address, out ulong value)
    {
        if (PointerSize == sizeof(ulong))
        {
            return Read(address, out value);
        }

        bool isRead = Read(address, out uint pointer);
        value = pointer;
        return isRead;
    }

    public ulong ReadPointer(ulong address) => ReadPointer(address, out ulong value) ? value : 0;
}
