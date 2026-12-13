// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Reflection.PortableExecutable;
using System.Runtime.InteropServices;
using DumpMiner.Symbols;
using Microsoft.Diagnostics.Runtime;
using Microsoft.Diagnostics.Runtime.Utilities;

namespace DumpMiner.Dumps;

/// <summary>
/// Asks the runtime's data access library for the IL offset of a native instruction, in whichever version of its method's
/// native code holds it, as debuggers ask. ClrMD reads only the map of a method's current native code, which a frame that
/// still runs tier-0 code, or code compiled to replace a long-running loop, lies outside.
/// </summary>
/// <remarks>
/// A second instance of the library ClrMD loaded, made over the same dump: it reads the dump's memory, and the module
/// files the dump lacks as ClrMD does. Calls are serialized; the library is not safe to call from several threads.
/// </remarks>
internal sealed unsafe class IlOffsetLookup : IDisposable
{
    private const int S_OK = 0;
    private const int E_FAIL = unchecked((int)0x80004005);
    private const int E_NOTIMPL = unchecked((int)0x80004001);
    private const int E_NOINTERFACE = unchecked((int)0x80004002);

    private static readonly Guid IUnknown = new("00000000-0000-0000-C000-000000000046");
    private static readonly Guid ICLRDataTarget = new("3E11CCEE-D08B-43e5-AF01-32717A64DA03");
    private static readonly Guid ICLRRuntimeLocator = new("b760bf44-9377-4597-8be7-58083bdc5146");
    private static readonly Guid IXCLRDataProcess = new("5c552ab6-fc09-4cb3-8e36-22fa03c798b7");

    // Slots in the interfaces' tables of methods, after IUnknown's three.
    private const int ReleaseSlot = 2;
    private const int StartEnumMethodInstancesByAddress = 27;
    private const int EnumMethodInstanceByAddress = 28;
    private const int EndEnumMethodInstancesByAddress = 29;
    private const int GetILOffsetsByAddress = 12;

    private static readonly nint TargetMethods = Table(
        (nint)(delegate* unmanaged<nint, Guid*, nint*, int>)&QueryInterface,
        (nint)(delegate* unmanaged<nint, uint>)&AddRef,
        (nint)(delegate* unmanaged<nint, uint>)&Release,
        (nint)(delegate* unmanaged<nint, ushort*, int>)&GetMachineType,
        (nint)(delegate* unmanaged<nint, uint*, int>)&GetPointerSize,
        (nint)(delegate* unmanaged<nint, char*, ulong*, int>)&GetImageBase,
        (nint)(delegate* unmanaged<nint, ulong, byte*, uint, uint*, int>)&ReadVirtual,
        (nint)(delegate* unmanaged<nint, ulong, byte*, uint, uint*, int>)&WriteVirtual,
        (nint)(delegate* unmanaged<nint, uint, uint, ulong*, int>)&GetTLSValue,
        (nint)(delegate* unmanaged<nint, uint, uint, ulong, int>)&SetTLSValue,
        (nint)(delegate* unmanaged<nint, uint*, int>)&GetCurrentThreadID,
        (nint)(delegate* unmanaged<nint, uint, uint, uint, byte*, int>)&GetThreadContext,
        (nint)(delegate* unmanaged<nint, uint, uint, byte*, int>)&SetThreadContext,
        (nint)(delegate* unmanaged<nint, uint, uint, byte*, uint, byte*, int>)&Request);

    private static readonly nint LocatorMethods = Table(
        (nint)(delegate* unmanaged<nint, Guid*, nint*, int>)&QueryInterface,
        (nint)(delegate* unmanaged<nint, uint>)&AddRef,
        (nint)(delegate* unmanaged<nint, uint>)&Release,
        (nint)(delegate* unmanaged<nint, ulong*, int>)&GetRuntimeBase);

    private readonly Lock _lock = new();
    private readonly IDataReader _reader;
    private readonly SymbolStoreFileLocator _files;
    private readonly ulong _runtimeBase;
    private readonly ModuleInfo[] _modules;
    private readonly Dictionary<ulong, PEReader?> _images = [];
    private GCHandle _self;
    private nint _target;
    private nint _locator;
    private nint _library;
    private nint _process;

    private IlOffsetLookup(IDataReader reader, SymbolStoreFileLocator files, ulong runtimeBase)
    {
        _reader = reader;
        _files = files;
        _runtimeBase = runtimeBase;
        _modules = [.. reader.EnumerateModules().Where(m => m.ImageBase != 0).OrderBy(m => m.ImageBase)];
        _self = GCHandle.Alloc(this);
        _target = Instance(TargetMethods);
        _locator = Instance(LocatorMethods);
    }

    /// <summary>
    /// Makes a second instance of the runtime's data access library at <paramref name="dacPath"/>, the one the runtime
    /// was opened with; null when it cannot be made, or the dumped process is not 64-bit.
    /// </summary>
    /// <param name="reader">The dump.</param>
    /// <param name="files">Finds the module files the dump lacks.</param>
    /// <param name="dacPath">The library.</param>
    /// <param name="runtimeBase">Where the runtime module is loaded in the dumped process.</param>
    /// <param name="verifySignature">Whether a Windows library must be signed by Microsoft, as ClrMD checks it.</param>
    public static IlOffsetLookup? TryCreate(IDataReader reader, SymbolStoreFileLocator files, string dacPath, ulong runtimeBase, bool verifySignature)
    {
        if (reader.PointerSize != 8 || !Environment.Is64BitProcess)
        {
            return null;
        }

        var lookup = new IlOffsetLookup(reader, files, runtimeBase);
        try
        {
            lookup.Open(dacPath, verifySignature);
            return lookup;
        }
        catch (Exception ex) when (ex is DllNotFoundException or BadImageFormatException or EntryPointNotFoundException or InvalidOperationException or IOException)
        {
            lookup.Dispose();
            return null;
        }
    }

    private void Open(string dacPath, bool verifySignature)
    {
        IDisposable? fileLock = null;
        try
        {
            // The check holds the file until it is loaded, so that it cannot be replaced in between.
            if (verifySignature && OperatingSystem.IsWindows() && !AuthenticodeUtil.VerifyDacDll(dacPath, out fileLock))
            {
                throw new InvalidOperationException($"The DAC {dacPath} is not signed by Microsoft.");
            }

            _library = NativeLibrary.Load(dacPath);
        }
        finally
        {
            fileLock?.Dispose();
        }

        // Outside Windows the library brings its own platform layer, which its entry point starts, as ClrMD starts it.
        if (!OperatingSystem.IsWindows()
            && (NativeLibrary.TryGetExport(_library, "DAC_PAL_InitializeDLL", out _) || NativeLibrary.TryGetExport(_library, "PAL_InitializeDLL", out _)))
        {
            var main = (delegate* unmanaged<nint, int, nint, int>)NativeLibrary.GetExport(_library, "DllMain");
            main(_library, 1, 0);
        }

        var create = (delegate* unmanaged<Guid*, nint, nint*, int>)NativeLibrary.GetExport(_library, "CLRDataCreateInstance");
        Guid iid = IXCLRDataProcess;
        nint process;
        int result = create(&iid, _target, &process);
        if (result != S_OK || process == 0)
        {
            throw new InvalidOperationException($"The DAC {dacPath} could not read the dump (0x{result:X8}).");
        }

        _process = process;
    }

    /// <summary>
    /// The IL offset the runtime maps the native instruction at <paramref name="address"/> to, or one of its marks:
    /// -1 for no IL, -2 for the prolog, -3 for the epilog. Null when no method's native code holds the address, or the
    /// runtime's map of that code cannot be read.
    /// </summary>
    public int? Find(ulong address)
    {
        lock (_lock)
        {
            if (_process == 0)
            {
                return null;
            }

            nint* methods = *(nint**)_process;
            ulong handle;
            if (((delegate* unmanaged<nint, ulong, nint, ulong*, int>)methods[StartEnumMethodInstancesByAddress])(_process, address, 0, &handle) != S_OK)
            {
                return null;
            }

            try
            {
                nint instance;
                while (((delegate* unmanaged<nint, ulong*, nint*, int>)methods[EnumMethodInstanceByAddress])(_process, &handle, &instance) == S_OK)
                {
                    try
                    {
                        nint* instanceMethods = *(nint**)instance;
                        uint count;
                        uint offset;
                        int result = ((delegate* unmanaged<nint, ulong, uint, uint*, uint*, int>)instanceMethods[GetILOffsetsByAddress])(instance, address, 1, &count, &offset);
                        if (result == S_OK && count >= 1)
                        {
                            return (int)offset;
                        }
                    }
                    finally
                    {
                        ReleaseInstance(instance);
                    }
                }

                return null;
            }
            finally
            {
                ((delegate* unmanaged<nint, ulong, int>)methods[EndEnumMethodInstancesByAddress])(_process, handle);
            }
        }
    }

    /// <inheritdoc/>
    public void Dispose()
    {
        lock (_lock)
        {
            if (_process != 0)
            {
                ReleaseInstance(_process);
                _process = 0;
            }

            if (_library != 0)
            {
                NativeLibrary.Free(_library);
                _library = 0;
            }

            NativeMemory.Free((void*)_target);
            NativeMemory.Free((void*)_locator);
            _target = _locator = 0;
            if (_self.IsAllocated)
            {
                _self.Free();
            }

            foreach (PEReader? image in _images.Values)
            {
                image?.Dispose();
            }

            _images.Clear();
        }
    }

    private static void ReleaseInstance(nint instance) => ((delegate* unmanaged<nint, uint>)(*(nint**)instance)[ReleaseSlot])(instance);

    private static nint Table(params ReadOnlySpan<nint> methods)
    {
        nint* table = (nint*)NativeMemory.Alloc((nuint)methods.Length, (nuint)sizeof(nint));
        methods.CopyTo(new Span<nint>(table, methods.Length));
        return (nint)table;
    }

    // An interface the library calls: its table of methods, then the handle of the lookup the methods serve.
    private nint Instance(nint methods)
    {
        nint* instance = (nint*)NativeMemory.Alloc(2, (nuint)sizeof(nint));
        instance[0] = methods;
        instance[1] = GCHandle.ToIntPtr(_self);
        return (nint)instance;
    }

    private static IlOffsetLookup Of(nint instance) => (IlOffsetLookup)GCHandle.FromIntPtr(((nint*)instance)[1]).Target!;

    // Where the dump lacks memory of a module, as heap dumps lack most images, the same build of the module's file has it.
    private int ReadImage(ulong address, Span<byte> buffer)
    {
        int index = Array.FindLastIndex(_modules, m => m.ImageBase <= address);
        if (index < 0 || _modules[index] is not { FileName: { Length: > 0 } } module || address - module.ImageBase >= (ulong)module.ImageSize)
        {
            return 0;
        }

        if (!_images.TryGetValue(module.ImageBase, out PEReader? image))
        {
            string? path = _files.FindPEImage(module.FileName, module.IndexTimeStamp, module.IndexFileSize, checkProperties: true);
            image = path is null ? null : new PEReader(File.OpenRead(path));
            _images[module.ImageBase] = image;
        }

        if (image is null)
        {
            return 0;
        }

        PEMemoryBlock section = image.GetSectionData(checked((int)(address - module.ImageBase)));
        int length = Math.Min(section.Length, buffer.Length);
        new ReadOnlySpan<byte>(section.Pointer, length).CopyTo(buffer);
        return length;
    }

    [UnmanagedCallersOnly]
    private static int QueryInterface(nint instance, Guid* iid, nint* result)
    {
        IlOffsetLookup lookup = Of(instance);
        *result = *iid == IUnknown || *iid == ICLRDataTarget ? lookup._target : *iid == ICLRRuntimeLocator ? lookup._locator : 0;
        return *result == 0 ? E_NOINTERFACE : S_OK;
    }

    // The lookup owns its interfaces and frees them after it releases the library's instance, which releases them.
    [UnmanagedCallersOnly]
    private static uint AddRef(nint instance) => 1;

    [UnmanagedCallersOnly]
    private static uint Release(nint instance) => 1;

    [UnmanagedCallersOnly]
    private static int GetMachineType(nint instance, ushort* machine)
    {
        *machine = Of(instance)._reader.Architecture switch
        {
            Architecture.X64 => 0x8664,
            Architecture.Arm64 => 0xAA64,
            _ => 0,
        };
        return *machine == 0 ? E_FAIL : S_OK;
    }

    [UnmanagedCallersOnly]
    private static int GetPointerSize(nint instance, uint* size)
    {
        *size = (uint)Of(instance)._reader.PointerSize;
        return S_OK;
    }

    // The library names the module it needs, such as the runtime's, without folder and sometimes without extension.
    [UnmanagedCallersOnly]
    private static int GetImageBase(nint instance, char* name, ulong* imageBase)
    {
        string wanted = Path.GetFileNameWithoutExtension(new string(name));
        ModuleInfo? module = Of(instance)._modules.FirstOrDefault(m => string.Equals(Path.GetFileNameWithoutExtension(m.FileName), wanted, StringComparison.OrdinalIgnoreCase));
        *imageBase = module?.ImageBase ?? 0;
        return module is null ? E_FAIL : S_OK;
    }

    [UnmanagedCallersOnly]
    private static int ReadVirtual(nint instance, ulong address, byte* buffer, uint size, uint* read)
    {
        *read = 0;
        try
        {
            IlOffsetLookup lookup = Of(instance);
            var span = new Span<byte>(buffer, checked((int)size));
            int count = lookup._reader.Read(address, span);
            if (count <= 0)
            {
                count = lookup.ReadImage(address, span);
            }

            *read = (uint)Math.Max(count, 0);
            return count > 0 ? S_OK : E_FAIL;
        }
        catch (Exception)
        {
            // An exception cannot cross into the library: it ends the process.
            return E_FAIL;
        }
    }

    [UnmanagedCallersOnly]
    private static int WriteVirtual(nint instance, ulong address, byte* buffer, uint size, uint* written)
    {
        *written = 0;
        return E_NOTIMPL;
    }

    [UnmanagedCallersOnly]
    private static int GetTLSValue(nint instance, uint threadId, uint index, ulong* value)
    {
        *value = 0;
        return E_NOTIMPL;
    }

    [UnmanagedCallersOnly]
    private static int SetTLSValue(nint instance, uint threadId, uint index, ulong value) => E_NOTIMPL;

    [UnmanagedCallersOnly]
    private static int GetCurrentThreadID(nint instance, uint* threadId)
    {
        *threadId = 0;
        return E_NOTIMPL;
    }

    [UnmanagedCallersOnly]
    private static int GetThreadContext(nint instance, uint threadId, uint flags, uint size, byte* context)
    {
        try
        {
            return Of(instance)._reader.GetThreadContext(threadId, flags, new Span<byte>(context, checked((int)size))) ? S_OK : E_FAIL;
        }
        catch (Exception)
        {
            return E_FAIL;
        }
    }

    [UnmanagedCallersOnly]
    private static int SetThreadContext(nint instance, uint threadId, uint size, byte* context) => E_NOTIMPL;

    [UnmanagedCallersOnly]
    private static int Request(nint instance, uint code, uint inSize, byte* input, uint outSize, byte* output) => E_NOTIMPL;

    [UnmanagedCallersOnly]
    private static int GetRuntimeBase(nint instance, ulong* runtimeBase)
    {
        *runtimeBase = Of(instance)._runtimeBase;
        return S_OK;
    }
}
