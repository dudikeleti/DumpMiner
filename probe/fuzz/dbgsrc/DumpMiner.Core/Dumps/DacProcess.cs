// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Reflection.PortableExecutable;
using System.Runtime.InteropServices;
using DumpMiner.Analysis;
using DumpMiner.Native;
using DumpMiner.Symbols;
using Microsoft.Diagnostics.Runtime;
using Microsoft.Diagnostics.Runtime.Utilities;
using Microsoft.Win32.SafeHandles;

namespace DumpMiner.Dumps;

/// <summary>
/// Asks the runtime's data access library what debuggers ask it: the IL offset of a native instruction, in whichever
/// version of its method's native code holds it; the managed frames of a thread with their arguments; and the tier of
/// the code a frame runs. ClrMD reads only the map of a method's current native code, which a frame that still runs
/// tier-0 code, or code compiled to replace a long-running loop, lies outside, and reads no arguments.
/// </summary>
/// <remarks>
/// A second instance of the library ClrMD loaded, made over the same dump: it reads the dump's memory, and the module
/// files the dump lacks as ClrMD does. Calls are serialized; the library is not safe to call from several threads.
/// </remarks>
internal sealed unsafe class DacProcess : IDisposable
{
    /// <summary>What the runtime's map has for the instructions that set up a method's part of the stack.</summary>
    public const int Prolog = -2;

    /// <summary>What the runtime's map has for the instructions that take a method's part of the stack down.</summary>
    public const int Epilog = -3;

    private const int S_OK = 0;
    private const int E_FAIL = unchecked((int)0x80004005);
    private const int E_NOTIMPL = unchecked((int)0x80004001);
    private const int E_NOINTERFACE = unchecked((int)0x80004002);

    // CORDBG_E_READVIRTUAL_FAILURE: the dump lacks memory that the library asked for.
    private const int MemoryNotRead = unchecked((int)0x80131C49);

    // What the library answers where ClrMD, whose reads never fail, gives it fewer bytes than it asked for.
    private const int MemoryReadInPart = unchecked((int)0x8007012B);

    private static readonly Guid IUnknown = new("00000000-0000-0000-C000-000000000046");
    private static readonly Guid ICLRDataTarget = new("3E11CCEE-D08B-43e5-AF01-32717A64DA03");
    private static readonly Guid ICLRRuntimeLocator = new("b760bf44-9377-4597-8be7-58083bdc5146");
    private static readonly Guid IXCLRDataProcess = new("5c552ab6-fc09-4cb3-8e36-22fa03c798b7");
    private static readonly Guid ISOSDacInterface = new("436f00f2-b42a-4b9f-870c-e73db66ae930");
    private static readonly Guid ISOSDacInterface5 = new("127d6abe-6c86-4e48-8e7b-220781c58101");
    private static readonly Guid ISOSDacInterface7 = new("c1020dde-fe98-4536-a53b-f35a74c327eb");
    private static readonly Guid ISOSDacInterface13 = new("3176a8ed-597b-4f54-a71f-83695c6a8c5e");
    private static readonly Guid ISOSDacInterface14 = new("9aa22aca-6dc6-4a0c-b4e0-70d2416b9837");
    private static readonly Guid ISOSDacInterface15 = new("7ed81261-52a9-4a23-a358-c3313dea30a8");

    // Slots in the interfaces' tables of methods, IUnknown's three first.
    private const int QueryInterfaceSlot = 0;
    private const int ReleaseSlot = 2;
    private const int Flush = 3;
    private const int GetTaskByOSThreadID = 7;
    private const int StartEnumMethodInstancesByAddress = 27;
    private const int EnumMethodInstanceByAddress = 28;
    private const int EndEnumMethodInstancesByAddress = 29;
    private const int GetILOffsetsByAddress = 12;
    private const int GetILAddressMap = 14;
    private const int GetRepresentativeEntryAddress = 19;
    private const int CreateStackWalk = 11;
    private const int StackWalkGetContext = 3;
    private const int StackWalkSetContext = 4;
    private const int StackWalkNext = 5;
    private const int StackWalkGetFrame = 8;
    private const int StackWalkRequest = 9;
    private const uint RequestFrameData = 0xf0000000;
    private const int FrameGetNumArguments = 6;
    private const int FrameGetArgumentByIndex = 7;
    private const int FrameGetNumLocalVariables = 8;
    private const int FrameGetLocalVariableByIndex = 9;
    private const int ValueGetFlags = 3;
    private const int ValueGetBytes = 6;
    private const int ValueGetNumLocations = 28;
    private const int ValueGetLocationByIndex = 29;
    private const int GetThreadStoreData = 3;
    private const int GetThreadData = 17;
    private const int GetMethodDescData = 20;
    private const int GetMethodDescPtrFromIP = 21;
    private const int GetMethodDescName = 22;
    private const int GetMethodDescFromToken = 24;
    private const int GetCodeHeaderData = 26;
    private const int GetMethodTableData = 37;
    private const int GetMethodTableSlot = 38;
    private const int GetMethodTableFieldData = 39;
    private const int GetFieldDescData = 42;
    private const int GetFrameName = 43;
    private const int GetGCHeapData = 46;
    private const int GetHeapSegmentData = 50;
    private const int GetMethodTableSlotEnumerator = 3;
    private const int MethodEnumNext = 6;
    private const int TraverseEHInfo = 64;
    private const int GetDomainLocalModuleDataFromModule = 57;
    private const int GetSyncBlockData = 59;
    private const int GetHandleEnum = 61;
    private const int NextHandles = 6;
    private const int GetCodeHeapList = 68;
    private const int TraverseLoaderHeapOfKind = 3;
    private const int GetLoaderAllocatorHeaps = 6;

    // Some ten of a loader allocator, a list that new versions of .NET make longer.
    private const int MaxLoaderHeaps = 64;
    private const int GetTieredVersions = 3;
    private const int GetReJITInformation = 4;
    private const int GetProfilerModifiedILInformation = 5;
    private const int GetMethodsWithProfilerModifiedIL = 6;
    private const int MaxRejitMethods = 1 << 16;

    // CLRDATA_SIMPFRAME_UNRECOGNIZED | MANAGED_METHOD | RUNTIME_MANAGED_CODE | RUNTIME_UNMANAGED_CODE.
    private const uint AllFrames = 0xF;

    // An x64 CONTEXT: its size, the flags of its control and integer registers, and where it holds Rsp and Rip.
    private const int X64ContextSize = 0x4D0;
    private const uint X64ContextControlInteger = 0x100003;
    private const int X64ContextFlags = 0x30;
    private const int X64Rax = 0x78;
    private const int X64Rsp = 0x98;
    private const int X64Rip = 0xF8;

    private const uint LocationInRegister = 1;
    private const int MaxValueBytes = 1 << 16;
    private const int MaxNameLength = 512;

    // The most arguments, or local variables, that the JIT compiles: a count above it is damage.
    private const uint MaxVariables = ushort.MaxValue;

    private const int MaxTieredVersions = 16;
    private const int MaxExceptionClauses = 4096;
    private const int MaxSlots = 1 << 16;
    private const int MaxMethodNameLength = 2048;
    private const int MaxCodeHeaps = 1024;
    private const int MaxHeapBlocks = 1 << 16;
    private const uint LoaderCodeHeap = 0;
    private const uint HostCodeHeap = 1;
    private const int LoaderHeapKindExplicitControl = 1;
    private const uint NoSlot = 0xFFFFFFFF;
    private const int MaxSyncBlocks = 1 << 22;

    // Each lost entry costs the library an exception.
    private const int MaxLostSyncBlocks = 1 << 16;

    private static readonly nint TargetMethods = Table(
        (nint)(delegate* unmanaged<nint, Guid*, nint*, int>)&QueryInterface,
        (nint)(delegate* unmanaged<nint, uint>)&AddRef,
        (nint)(delegate* unmanaged<nint, uint>)&Release,
        (nint)(delegate* unmanaged<nint, uint*, int>)&GetMachineType,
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
    private readonly IReadOnlySet<ulong> _flat;
    private readonly Dictionary<ulong, ImageFile?> _images = [];
    private readonly List<ulong> _unreadable = [];

    // The entries that the dump lacks of the runtime's table of basic types, by address; null before one was needed.
    private Dictionary<ulong, ulong>? _basicTypes;

    // Where the runtime's table of basic types starts when the dump lacks one that is a number, a character or a truth value, 0
    // when it does not; null before that was needed.
    private ulong? _lackingTable;

    // The method table of string, while the library gets it for the table's entry of each such type; 0 otherwise.
    private ulong _standIn;

    // Where the library read each pointer, by its value, while that is asked for.
    private Dictionary<ulong, ulong>? _pointers;

    // The last address of a pointer that the library asked for and the dump lacks, or that leads to memory that the dump lacks.
    private ulong _missed;

    // What the library gets for the registers of managed code that are lost, since native code it called need not keep them.
    private ulong _lostRegister;

    private GCHandle _self;
    private nint _target;
    private nint _locator;
    private nint _library;
    private nint _process;

    private DacProcess(IDataReader reader, ModuleInfo[] images, IReadOnlySet<ulong> flat, SymbolStoreFileLocator files, ulong runtimeBase)
    {
        _reader = reader;
        _files = files;
        _runtimeBase = runtimeBase;
        _modules = images;
        _flat = flat;
        _self = GCHandle.Alloc(this);
        _target = Instance(TargetMethods);
        _locator = Instance(LocatorMethods);
    }

    /// <summary>
    /// Makes a second instance of the runtime's data access library at <paramref name="dacPath"/>, the one the runtime
    /// was opened with; null when it cannot be made, or the dumped process is not 64-bit.
    /// </summary>
    /// <param name="reader">The dump.</param>
    /// <param name="images">The images whose files stand in for the memory the dump lacks: <see cref="DumpModules.Images"/>.</param>
    /// <param name="flat">Which of the images are laid out as their files are: <see cref="DumpModules.FlatImages"/>.</param>
    /// <param name="files">Finds those files.</param>
    /// <param name="dacPath">The library.</param>
    /// <param name="runtimeBase">Where the runtime module is loaded in the dumped process.</param>
    /// <param name="verifySignature">Whether a Windows library must be signed by Microsoft, as ClrMD checks it.</param>
    /// <param name="failure">Why it could not be made; null when it was.</param>
    public static DacProcess? TryCreate(IDataReader reader, ModuleInfo[] images, IReadOnlySet<ulong> flat, SymbolStoreFileLocator files, string dacPath, ulong runtimeBase, bool verifySignature, out string? failure)
    {
        if (reader.PointerSize != 8 || !Environment.Is64BitProcess)
        {
            failure = "Only 64-bit processes are read.";
            return null;
        }

        var lookup = new DacProcess(reader, images, flat, files, runtimeBase);
        try
        {
            lookup.Open(dacPath, verifySignature);
            failure = null;
            return lookup;
        }
        catch (Exception ex) when (ex is DllNotFoundException or BadImageFormatException or EntryPointNotFoundException or InvalidOperationException or IOException)
        {
            failure = $"{ex.GetType().Name}: {ex.Message}";
            lookup.Dispose();
            return null;
        }
    }

    /// <summary>
    /// Sets what gives <see cref="BasicTypesOf"/> the dump's runtime, for a dump that lacks the runtime's own table of them.
    /// The library reads no variable of such a type without it.
    /// </summary>
    public Func<IEnumerable<(ClrElementType Kind, ulong MethodTable)>>? BasicTypes { private get; set; }

    /// <summary>
    /// The types that a signature names by a number alone, such as <c>int</c> and <c>string</c>, by that number and method
    /// table. A minidump tells those of <c>string</c> and <c>object</c> alone.
    /// </summary>
    public static IEnumerable<(ClrElementType Kind, ulong MethodTable)> BasicTypesOf(ClrRuntime runtime)
    {
        foreach ((ulong type, _) in runtime.CoreLibrary?.EnumerateTypeDefToMethodTableMap() ?? [])
        {
            if (runtime.GetTypeByMethodTable(type) is { IsPrimitive: true, IsEnum: false, ElementType: var kind })
            {
                yield return (kind, type);
            }
        }

        yield return (ClrElementType.String, runtime.Heap.StringType.MethodTable);
        yield return (ClrElementType.Object, runtime.Heap.ObjectType.MethodTable);
    }

    /// <summary>
    /// The entries that the dump lacks of the runtime's table of those types: the address of each, and that of the method
    /// table it holds.
    /// </summary>
    public IReadOnlyDictionary<ulong, ulong> LackingBasicTypes()
    {
        lock (_lock)
        {
            SupplyBasicTypes();
            return _basicTypes ?? [];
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
            string unread = _unreadable.Count == 0 ? string.Empty : $" Unreadable: {string.Join(", ", _unreadable.Select(Describe))}.";
            throw new InvalidOperationException($"The DAC {dacPath} could not read the dump (0x{result:X8}).{unread}");
        }

        _process = process;
    }

    /// <summary>
    /// The IL offset the runtime maps the native instruction at <paramref name="address"/> to, or one of its marks:
    /// -1 for no IL, -2 for the prolog, -3 for the epilog. Null when no method's native code holds the address, or the
    /// runtime's map of that code cannot be read.
    /// </summary>
    public int? IlOffset(ulong address) => IlOffsets(address, 1, address) is [var (_, offset)] ? offset : null;

    /// <summary>
    /// What <see cref="IlOffset"/> gives for each byte of a method's native code, as the addresses where it changes, in
    /// order. Empty when the runtime's map of the code cannot be read.
    /// </summary>
    /// <param name="start">The first byte.</param>
    /// <param name="size">How many bytes.</param>
    /// <param name="known">
    /// An address in the same method's code whose byte the dump has: the library finds the method by it, and then maps the
    /// other bytes without reading them, of which a heap dump that Windows wrote can have only those next to a frame's stop.
    /// </param>
    /// <remarks>Unlike the map as a whole, which the runtime gives for a method's current code alone, this is of the code at the address.</remarks>
    public IReadOnlyList<(ulong Start, int Offset)> IlOffsets(ulong start, ulong size, ulong known)
    {
        lock (_lock)
        {
            if (_process == 0 || !HasInstances(known))
            {
                return [];
            }

            nint* methods = *(nint**)_process;
            ulong handle;
            if (((delegate* unmanaged<nint, ulong, nint, ulong*, int>)methods[StartEnumMethodInstancesByAddress])(_process, known, 0, &handle) != S_OK)
            {
                return [];
            }

            try
            {
                nint instance;
                while (((delegate* unmanaged<nint, ulong*, nint*, int>)methods[EnumMethodInstanceByAddress])(_process, &handle, &instance) == S_OK)
                {
                    try
                    {
                        if (Environment.GetEnvironmentVariable("DMMAP") is not null && size > 1) { var q = OffsetsOfCurrent(instance, start, size, known); if (q is null) { Console.Error.WriteLine("  map other"); } else { bool same = q.SequenceEqual(IlOffsets(instance, start, size)); Console.Error.WriteLine($"  map {(same ? "same" : "DIFFERENT")} {q.Count} code {start:x} {size:x} {string.Join(" ", q.Select(m => $"{m.Start - start:x}:{m.Offset:x}"))} | {string.Join(" ", IlOffsets(instance, start, size).Select(m => $"{m.Start - start:x}:{m.Offset:x}"))}"); } }
                        if ((OffsetsOfCurrent(instance, start, size, known) ?? IlOffsets(instance, start, size)) is { Count: > 0 } found)
                        {
                            return found;
                        }
                    }
                    finally
                    {
                        ReleaseInstance(instance);
                    }
                }

                return [];
            }
            finally
            {
                ((delegate* unmanaged<nint, ulong, int>)methods[EndEnumMethodInstancesByAddress])(_process, handle);
            }
        }
    }

    // The same from the whole map, which the library reads once and not for each byte: only where the code is the method's
    // current one, whose map that is. Null for other code.
    private List<(ulong Start, int Offset)>? OffsetsOfCurrent(nint instance, ulong start, ulong size, ulong known)
    {
        nint* methods = *(nint**)instance;
        ulong code;
        uint count;
        if (size == 1 || ((delegate* unmanaged<nint, ulong*, int>)methods[GetRepresentativeEntryAddress])(instance, &code) != S_OK || CodeHeaderAt(known)?.Start != code
            || ((delegate* unmanaged<nint, uint, uint*, DacILAddress*, int>)methods[GetILAddressMap])(instance, 0, &count, null) != S_OK || count == 0)
        {
            return null;
        }

        DacILAddress[] map = new DacILAddress[count];
        fixed (DacILAddress* entries = map)
        {
            if (((delegate* unmanaged<nint, uint, uint*, DacILAddress*, int>)methods[GetILAddressMap])(instance, count, &count, entries) != S_OK || count != map.Length)
            {
                return null;
            }
        }

        // The last entry has no end: it is of all bytes from its start on, as the library says when it is asked about one of them.
        if (map[^1].End <= map[^1].Start)
        {
            map[^1] = map[^1] with { End = ulong.MaxValue };
        }

        List<(ulong Start, int Offset)> found = [];
        foreach (ulong at in map.SelectMany(static e => (ulong[])[e.Start, e.End]).Append(start).Where(a => a >= start && a - start < size).Distinct().Order())
        {
            int entry = Array.FindIndex(map, e => at >= e.Start && at < e.End);
            if (entry >= 0 && (found.Count == 0 || found[^1].Offset != map[entry].Offset))
            {
                found.Add((at, map[entry].Offset));
            }
        }

        return found;
    }

    // Empty when the library does not know the code of each byte: a heap dump of Windows and a minidump hold what tells it the
    // method of an address only for the 256 bytes around a frame's stop, and the map would seem to change where that ends.
    private static List<(ulong Start, int Offset)> IlOffsets(nint instance, ulong start, ulong size)
    {
        List<(ulong Start, int Offset)> found = [];
        nint* methods = *(nint**)instance;
        for (ulong address = start; address < start + size; address++)
        {
            uint count;
            uint offset;
            int status = ((delegate* unmanaged<nint, ulong, uint, uint*, uint*, int>)methods[GetILOffsetsByAddress])(instance, address, 1, &count, &offset);
            if (status is not (S_OK or E_NOINTERFACE))
            {
                return [];
            }

            if (status == S_OK && count >= 1 && (found.Count == 0 || found[^1].Offset != (int)offset))
            {
                found.Add((address, (int)offset));
            }
        }

        return found;
    }

    /// <summary>
    /// The managed frames of the thread with OS ID <paramref name="osThreadId"/>, innermost first, each with its
    /// arguments and local variables as the library reads them, as SOS's <c>clrstack -a</c> shows them; null when the
    /// library does not know the thread, or the dump is not of an x64 process.
    /// </summary>
    /// <param name="osThreadId">The thread's operating system ID.</param>
    /// <param name="last">
    /// The stack pointer and instruction of the frame to stop at, as for a stack that overflowed, whose frames past those
    /// read are not needed; null to walk the whole stack.
    /// </param>
    /// <remarks>
    /// The library reads a variable where the JIT recorded it lives at the frame's instruction: unoptimized code keeps
    /// every variable in its home on the stack, optimized code records only those still live there, if any.
    /// </remarks>
    public IReadOnlyList<DacFrame>? Frames(uint osThreadId, (ulong StackPointer, ulong InstructionPointer)? last = null)
    {
        if (_reader.Architecture != Architecture.X64)
        {
            return null;
        }

        if (_reader is WalkContextReader reader && reader.LacksStack(osThreadId))
        {
            return [];
        }

        lock (_lock)
        {
            List<DacFrame>? frames = Walk(osThreadId, last);
            if (frames is [var first, ..] && (_reader as WalkContextReader)?.ManagedCaller(osThreadId) is not null)
            {
                // The library tells that a variable is in a register, not in which: one in a lost register changes with it.
                _lostRegister = ulong.MaxValue;
                try
                {
                    if (Walk(osThreadId, (first.StackPointer, first.InstructionPointer)) is [var changed, ..])
                    {
                        frames[0] = first.WithoutWhatChangedIn(changed);
                    }
                }
                finally
                {
                    _lostRegister = 0;
                }
            }

            return frames;
        }
    }

    /// <summary>
    /// A frame that a fault interrupted, with the registers that its variables live in. The library tells only that one is in
    /// a register, so it reads the frame again with a number of its own in each.
    /// </summary>
    /// <param name="osThreadId">The thread's operating system ID.</param>
    /// <param name="frame">The frame, as <see cref="Frames"/> gives it.</param>
    public DacFrame AtFault(uint osThreadId, DacFrame frame)
    {
        lock (_lock)
        {
            return Marked(osThreadId, frame, frame.InstructionPointer - 1, frame.InstructionPointer + 1) is [var before, var within] ? frame.Located(before, within) : frame;
        }
    }

    /// <summary>
    /// A frame as if it had stopped within another instruction of its method, with a <see cref="DacVariable.Mark"/> in each
    /// register: the variables that the JIT recorded to be in one there; null when the library does not read it.
    /// </summary>
    /// <param name="osThreadId">The thread's operating system ID.</param>
    /// <param name="frame">The frame, as <see cref="Frames"/> gives it.</param>
    /// <param name="instruction">The address of the instruction, which is longer than a byte.</param>
    public DacFrame? MarkedWithin(uint osThreadId, DacFrame frame, ulong instruction)
    {
        lock (_lock)
        {
            return Marked(osThreadId, frame, instruction + 1) is [var within] ? within : null;
        }
    }

    private List<DacFrame>? Walk(uint osThreadId, (ulong StackPointer, ulong InstructionPointer)? last) => Completed(() => WithWalk(osThreadId, walk => Walk(walk, last)));

    // A minidump can lack int and the like, as those that .NET 8 and 10 write on Windows always do. By the type of string, the
    // library says where a variable of such a type is and gives the eight bytes there, so a second walk completes the first.
    private List<DacFrame>? Completed(Func<List<DacFrame>?> read)
    {
        List<DacFrame>? frames = read();
        if (frames?.Exists(static f => f.Failed) != true || (_lackingTable ??= FindLackingTable()) == 0)
        {
            return frames;
        }

        // The library keeps what it read, and nothing else may be read by a type that is not its own.
        Forget();
        _standIn = BasicTypes!().Single(static t => t.Kind == ClrElementType.String).MethodTable;
        try
        {
            return read() is { } others && others.Count == frames.Count ? [.. frames.Zip(others, static (one, other) => one.CompletedBy(other))] : frames;
        }
        finally
        {
            _standIn = 0;
            Forget();
        }
    }

    private void Forget() => _ = ((delegate* unmanaged<nint, int>)(*(nint**)_process)[Flush])(_process);

    // Where the runtime's table of basic types starts when the dump lacks one that is a number, a character or a truth value; 0 otherwise.
    private ulong FindLackingTable()
    {
        Forget();
        if (FindBasicTypeTable() is not (not 0 and var table) || Interface(ISOSDacInterface) is not (not 0 and var sos))
        {
            return 0;
        }

        try
        {
            return Enum.GetValues<ClrElementType>().Where(static k => k.IsPrimitive).Select(kind => EntryOf(table, kind))
                .All(entry => (_reader.ReadPointer(entry, out ulong type) || _basicTypes?.TryGetValue(entry, out type) == true) && MethodTableAt(sos, type) is not null) ? 0 : table;
        }
        finally
        {
            ReleaseInstance(sos);
        }
    }

    private T? WithWalk<T>(uint osThreadId, Func<nint, T?> read)
        where T : class
    {
        if (_process == 0)
        {
            return null;
        }

        nint task;
        if (((delegate* unmanaged<nint, uint, nint*, int>)(*(nint**)_process)[GetTaskByOSThreadID])(_process, osThreadId, &task) != S_OK || task == 0)
        {
            return null;
        }

        try
        {
            nint walk;
            if (((delegate* unmanaged<nint, uint, nint*, int>)(*(nint**)task)[CreateStackWalk])(task, AllFrames, &walk) != S_OK || walk == 0)
            {
                return null;
            }

            try
            {
                return read(walk);
            }
            finally
            {
                ReleaseInstance(walk);
            }
        }
        finally
        {
            ReleaseInstance(task);
        }
    }

    private List<DacFrame> Walk(nint walk, (ulong StackPointer, ulong InstructionPointer)? last)
    {
        List<DacFrame> frames = [];
        nint* methods = *(nint**)walk;
        byte* context = stackalloc byte[X64ContextSize];
        ulong interruption = 0;
        int next = S_OK;
        do
        {
            uint size;
            if (((delegate* unmanaged<nint, uint, uint, uint*, byte*, int>)methods[StackWalkGetContext])(walk, X64ContextControlInteger, X64ContextSize, &size, context) != S_OK)
            {
                continue;
            }

            // A frame of the runtime (an explicit Frame, such as the one a platform call pushes) can stand at a method's
            // stack pointer and instruction, with the arguments of another method: SOS prints no variables for it.
            ulong explicitFrame = 0;
            if (((delegate* unmanaged<nint, uint, uint, byte*, uint, ulong*, int>)methods[StackWalkRequest])(walk, RequestFrameData, 0, null, sizeof(ulong), &explicitFrame) == S_OK && explicitFrame != 0)
            {
                interruption = explicitFrame;
                continue;
            }

            if (ReadFrame(walk, context, interruption) is not { } frame)
            {
                continue;
            }

            frames.Add(frame);
            interruption = 0;

            if (last is { } stop && frames[^1].StackPointer == stop.StackPointer && frames[^1].InstructionPointer == stop.InstructionPointer)
            {
                break;
            }
        }
        while ((next = ((delegate* unmanaged<nint, int>)methods[StackWalkNext])(walk)) == S_OK);

        if (next == MemoryNotRead && frames is [.., var outermost])
        {
            frames[^1] = outermost with { LacksCaller = true };
        }

        return frames;
    }

    private DacFrame? ReadFrame(nint walk, byte* context, ulong interruption)
    {
        nint frame;
        if (((delegate* unmanaged<nint, nint*, int>)(*(nint**)walk)[StackWalkGetFrame])(walk, &frame) != S_OK || frame == 0)
        {
            return null;
        }

        try
        {
            List<DacVariable?>? arguments = Variables(frame, FrameGetNumArguments, FrameGetArgumentByIndex);
            List<DacVariable?>? locals = Variables(frame, FrameGetNumLocalVariables, FrameGetLocalVariableByIndex);
            return new DacFrame(*(ulong*)(context + X64Rsp), *(ulong*)(context + X64Rip), arguments, locals)
            {
                Registers = X64Registers.From(*(AMD64Context*)context),
                RuntimeFrame = interruption,
            };
        }
        finally
        {
            ReleaseInstance(frame);
        }
    }

    private List<DacFrame>? Marked(uint osThreadId, DacFrame frame, params ulong[] at) => Completed(() => WithWalk(osThreadId, walk => ReadMarked(walk, frame, at)));

    // A frame read as if it had stopped at each of some addresses, with a mark in each register. At the start of the instruction
    // that failed, the library takes the registers from what the runtime kept of the fault.
    private List<DacFrame>? ReadMarked(nint walk, DacFrame frame, ulong[] addresses)
    {
        nint* methods = *(nint**)walk;
        byte* context = stackalloc byte[X64ContextSize];
        do
        {
            uint size;
            ulong explicitFrame = 0;
            if (((delegate* unmanaged<nint, uint, uint, uint*, byte*, int>)methods[StackWalkGetContext])(walk, X64ContextControlInteger, X64ContextSize, &size, context) != S_OK
                || *(ulong*)(context + X64Rsp) != frame.StackPointer || *(ulong*)(context + X64Rip) != frame.InstructionPointer
                || (((delegate* unmanaged<nint, uint, uint, byte*, uint, ulong*, int>)methods[StackWalkRequest])(walk, RequestFrameData, 0, null, sizeof(ulong), &explicitFrame) == S_OK && explicitFrame != 0))
            {
                continue;
            }

            // The flags of a dump's context can speak of more than fits here.
            *(uint*)(context + X64ContextFlags) = X64ContextControlInteger;
            for (int register = 0; register < X64Registers.Count; register++)
            {
                if (register is not (X64Registers.Rsp or X64Registers.Rbp))
                {
                    ((ulong*)(context + X64Rax))[register] = DacVariable.Mark + (ulong)register;
                }
            }

            List<DacFrame> frames = [];
            foreach (ulong address in addresses)
            {
                *(ulong*)(context + X64Rip) = address;
                if (((delegate* unmanaged<nint, uint, byte*, int>)methods[StackWalkSetContext])(walk, X64ContextSize, context) != S_OK || ReadFrame(walk, context, frame.RuntimeFrame) is not { } read)
                {
                    return null;
                }

                frames.Add(read);
            }

            return frames;
        }
        while (((delegate* unmanaged<nint, int>)methods[StackWalkNext])(walk) == S_OK);

        return null;
    }

    // The arguments, or the local variables, of a frame, null for each that the library fails to read; null when it cannot
    // read the method's signature, or for locals its IL header, which lists them. The library knows no names of locals.
    private List<DacVariable?>? Variables(nint frame, int countSlot, int itemSlot)
    {
        nint* methods = *(nint**)frame;
        uint count;
        // S_FALSE with a count of 0 when the method has no arguments, or its signature no locals.
        if (((delegate* unmanaged<nint, uint*, int>)methods[countSlot])(frame, &count) < 0)
        {
            return null;
        }

        List<DacVariable?> variables = new((int)Math.Min(count, 64));
        char* name = stackalloc char[MaxNameLength];
        for (uint i = 0; i < Math.Min(count, MaxVariables); i++)
        {
            name[0] = '\0';
            uint nameLength;
            nint value;
            var read = (delegate* unmanaged<nint, uint, nint*, uint, uint*, char*, int>)methods[itemSlot];
            int result = read(frame, i, &value, MaxNameLength, &nameLength, name);
            if (result != S_OK && SupplyBasicTypes())
            {
                result = read(frame, i, &value, MaxNameLength, &nameLength, name);
            }

            name[MaxNameLength - 1] = '\0';
            string variableName = new(name);
            if (result != S_OK || value == 0)
            {
                variables.Add(null);
                continue;
            }

            try
            {
                variables.Add(Read(variableName, value));
            }
            finally
            {
                ReleaseInstance(value);
            }
        }

        return variables;
    }

    // The library finds a basic type in a table that the runtime keeps, at the number that a signature has for it. The heap
    // dumps that .NET 10 writes on Windows lack the table, though not the types. Whether the dump lacks an entry whose type is
    // known, the first time only.
    private bool SupplyBasicTypes()
    {
        if (_basicTypes is not null)
        {
            return false;
        }

        _basicTypes = [];
        if (FindBasicTypeTable() is not (not 0 and var table))
        {
            return false;
        }

        foreach ((ClrElementType kind, ulong methodTable) in BasicTypes!())
        {
            if (!_reader.ReadPointer(EntryOf(table, kind), out _))
            {
                _basicTypes.TryAdd(EntryOf(table, kind), methodTable);
            }
        }

        return _basicTypes.Count > 0;
    }

    private static ulong EntryOf(ulong table, ClrElementType kind) => table + ((ulong)kind * sizeof(ulong));

    // When the library describes a field of a basic type, it asks for the type's entry in the table, and says what the field's
    // signature names also when the dump lacks the entry or the type. 0 when it asks for none, as when it has read them before.
    private ulong FindBasicTypeTable()
    {
        if (BasicTypes is null || Interface(ISOSDacInterface) is not (not 0 and var sos))
        {
            return 0;
        }

        _pointers = [];
        try
        {
            foreach ((_, ulong methodTable) in BasicTypes())
            {
                MethodTableFieldData fields;
                if (((delegate* unmanaged<nint, ulong, MethodTableFieldData*, int>)(*(nint**)sos)[GetMethodTableFieldData])(sos, methodTable, &fields) != S_OK)
                {
                    continue;
                }

                ulong next = fields.FirstField;
                for (int left = fields.NumInstanceFields + fields.NumStaticFields; left > 0 && next != 0; left--)
                {
                    _missed = 0;
                    if (FieldAt(sos, next) is not { } field)
                    {
                        break;
                    }

                    ulong entry = field.MethodTableOfType == 0 ? _missed : _pointers.GetValueOrDefault(field.MethodTableOfType);
                    if (entry != 0 && ((ClrElementType)field.SignatureType).IsPrimitive && entry - EntryOf(0, (ClrElementType)field.SignatureType) is var table && IsBasicTypeTable(table))
                    {
                        return table;
                    }

                    next = field.NextField;
                }
            }
        }
        finally
        {
            _pointers = null;
            ReleaseInstance(sos);
        }

        return 0;
    }

    // Whether nothing in the dump says that it is another place that has a pointer to a basic type.
    private bool IsBasicTypeTable(ulong table) => BasicTypes!().All(type => !_reader.ReadPointer(EntryOf(table, type.Kind), out ulong entry) || entry == type.MethodTable);

    private static DacVariable Read(string name, nint value)
    {
        nint* methods = *(nint**)value;
        uint flags = 0;
        ((delegate* unmanaged<nint, uint*, int>)methods[ValueGetFlags])(value, &flags);

        ulong? home = null;
        bool inRegister = false;
        uint locations;
        if (((delegate* unmanaged<nint, uint*, int>)methods[ValueGetNumLocations])(value, &locations) == S_OK)
        {
            for (uint i = 0; i < locations; i++)
            {
                uint locationFlags;
                ulong address;
                if (((delegate* unmanaged<nint, uint, uint*, ulong*, int>)methods[ValueGetLocationByIndex])(value, i, &locationFlags, &address) != S_OK)
                {
                    continue;
                }

                if (locationFlags == LocationInRegister)
                {
                    inRegister = true;
                }
                else if (locations == 1)
                {
                    home = address;
                }
            }
        }

        // A value the JIT did not record where it lives at the frame's instruction has no bytes.
        byte[]? bytes = null;
        uint size = 0;
        ((delegate* unmanaged<nint, uint, uint*, byte*, int>)methods[ValueGetBytes])(value, 0, &size, null);
        if (size is > 0 and <= MaxValueBytes)
        {
            bytes = new byte[size];
            fixed (byte* buffer = bytes)
            {
                if (((delegate* unmanaged<nint, uint, uint*, byte*, int>)methods[ValueGetBytes])(value, size, &size, buffer) != S_OK || size != bytes.Length)
                {
                    bytes = null;
                }
            }
        }

        return new DacVariable(name, (DacValueFlags)flags, bytes, home, inRegister);
    }

    /// <summary>
    /// The start of the native code that holds the instruction at <paramref name="address"/>, and the tier the runtime
    /// compiled it at; null when no managed method's code holds the address.
    /// </summary>
    public (ulong CodeStart, DacCodeTier Tier)? CodeOf(ulong address)
    {
        lock (_lock)
        {
            if (_process == 0 || Interface(ISOSDacInterface) is not (not 0 and var sos))
            {
                return null;
            }

            try
            {
                return Header(sos, address) is { } header ? (header.MethodStart, TierOf(header)) : null;
            }
            finally
            {
                ReleaseInstance(sos);
            }
        }
    }

    /// <summary>
    /// The method whose native code holds the instruction at <paramref name="address"/>: its descriptor, and the runtime's
    /// name for it with its parameter types as SOS's <c>clrstack</c> prints it, null when the runtime cannot name it;
    /// null when no managed method's code holds the address. The runtime names dynamic methods too, such as the code of a
    /// compiled regular expression or lambda, which ClrMD does not. It finds the method by the instruction alone, not by
    /// the header of its code, which a heap dump can lack in part, as one of .NET 10 on Windows lacks the GC information.
    /// </summary>
    public (ulong MethodDesc, string? Name)? MethodAt(ulong address)
    {
        lock (_lock)
        {
            if (_process == 0 || Interface(ISOSDacInterface) is not (not 0 and var sos))
            {
                return null;
            }

            try
            {
                ulong methodDesc;
                return ((delegate* unmanaged<nint, ulong, ulong*, int>)(*(nint**)sos)[GetMethodDescPtrFromIP])(sos, address, &methodDesc) == S_OK && methodDesc != 0
                    ? (methodDesc, NameOf(sos, methodDesc))
                    : null;
            }
            finally
            {
                ReleaseInstance(sos);
            }
        }
    }

    /// <summary>The runtime's name for the method of <paramref name="methodDesc"/>, as <see cref="MethodAt"/> gives it; null when it cannot name it.</summary>
    public string? MethodName(ulong methodDesc)
    {
        lock (_lock)
        {
            if (_process == 0 || Interface(ISOSDacInterface) is not (not 0 and var sos))
            {
                return null;
            }

            try
            {
                return NameOf(sos, methodDesc);
            }
            finally
            {
                ReleaseInstance(sos);
            }
        }
    }

    /// <summary>
    /// The method descriptor of the method definition <paramref name="token"/> of the module at <paramref name="module"/>,
    /// from the module's map of its definitions, when it is a method of <paramref name="methodTable"/>, or of any type
    /// when that is 0; 0 otherwise: when
    /// the map holds none, as for a method the runtime has not loaded, when the dump lacks it, or when it is the method
    /// of the generic definition rather than of an instantiation.
    /// </summary>
    public ulong MethodDescOf(ulong module, uint token, ulong methodTable)
    {
        lock (_lock)
        {
            if (_process == 0 || Interface(ISOSDacInterface) is not (not 0 and var sos))
            {
                return 0;
            }

            try
            {
                ulong methodDesc = Mapped(sos, module, token);
                MethodDescData data;
                return methodDesc != 0
                    && ((delegate* unmanaged<nint, ulong, ulong, MethodDescData*, uint, nint, uint*, int>)(*(nint**)sos)[GetMethodDescData])(sos, methodDesc, 0, &data, 0, 0, null) == S_OK
                    && (methodTable == 0 || data.MethodTable == methodTable)
                    ? methodDesc
                    : 0;
            }
            finally
            {
                ReleaseInstance(sos);
            }
        }
    }

    /// <summary>
    /// The method descriptor the module at <paramref name="module"/> maps its method definition <paramref name="token"/>
    /// to, whatever its method table; 0 when the map holds none, as for a method the runtime has not loaded, or when the
    /// dump lacks it.
    /// </summary>
    public ulong MappedMethodDesc(ulong module, uint token)
    {
        lock (_lock)
        {
            if (_process == 0 || Interface(ISOSDacInterface) is not (not 0 and var sos))
            {
                return 0;
            }

            try
            {
                return Mapped(sos, module, token);
            }
            finally
            {
                ReleaseInstance(sos);
            }
        }
    }

    /// <summary>
    /// What a library, an <c>ISOSDacInterface</c>, says that a module maps one of its tokens to: the method descriptor of a
    /// method, the method table of a type; 0 when the map holds none, or when the dump lacks it.
    /// </summary>
    internal static ulong Mapped(nint sos, ulong module, uint token)
    {
        ulong mapped;
        return ((delegate* unmanaged<nint, ulong, uint, ulong*, int>)(*(nint**)sos)[GetMethodDescFromToken])(sos, module, token, &mapped) == S_OK ? mapped : 0;
    }

    /// <summary>
    /// The method descriptor that ClrMD finds for the instruction at <paramref name="address"/>: that of the managed code
    /// the runtime maps there (<paramref name="inCode"/> true), else that of the stub there; 0 when neither is.
    /// </summary>
    public ulong MethodDescAt(ulong address, out bool inCode)
    {
        inCode = false;
        lock (_lock)
        {
            if (_process == 0 || Interface(ISOSDacInterface) is not (not 0 and var sos))
            {
                return 0;
            }

            try
            {
                ulong methodDesc;
                if (((delegate* unmanaged<nint, ulong, ulong*, int>)(*(nint**)sos)[GetMethodDescPtrFromIP])(sos, address, &methodDesc) == S_OK && methodDesc != 0)
                {
                    inCode = true;
                    return methodDesc;
                }

                CodeHeader header;
                return ((delegate* unmanaged<nint, ulong, CodeHeader*, int>)(*(nint**)sos)[GetCodeHeaderData])(sos, address, &header) >= 0 ? header.MethodDesc : 0;
            }
            finally
            {
                ReleaseInstance(sos);
            }
        }
    }

    /// <summary>
    /// The header the runtime keeps of the native code that holds the instruction at <paramref name="address"/>: where
    /// the code is, how it was made and where its GC information is; null when no managed method's code holds it.
    /// </summary>
    public DacCodeHeader? CodeHeaderAt(ulong address)
    {
        lock (_lock)
        {
            if (_process == 0 || Interface(ISOSDacInterface) is not (not 0 and var sos))
            {
                return null;
            }

            try
            {
                return Header(sos, address) is { } header
                    ? new DacCodeHeader(header.MethodStart, header.MethodSize, header.HotRegionSize, header.ColdRegionStart, header.ColdRegionSize, header.GCInfo, (DacJitKind)header.JitType)
                    : null;
            }
            finally
            {
                ReleaseInstance(sos);
            }
        }
    }

    /// <summary>
    /// The versions of native code the runtime keeps of the method whose descriptor is <paramref name="methodDesc"/>,
    /// as tiered compilation and on-stack replacement made them, oldest first, each with its size where its header is
    /// in the dump; null when the library keeps no record of versions.
    /// </summary>
    public IReadOnlyList<DacCodeVersion>? CodeVersions(ulong methodDesc)
    {
        lock (_lock)
        {
            if (_process == 0 || Interface(ISOSDacInterface5) is not (not 0 and var sos5))
            {
                return null;
            }

            try
            {
                TieredVersion* versions = stackalloc TieredVersion[MaxTieredVersions];
                int count;
                if (((delegate* unmanaged<nint, ulong, int, TieredVersion*, int, int*, int>)(*(nint**)sos5)[GetTieredVersions])(sos5, methodDesc, 0, versions, MaxTieredVersions, &count) < 0)
                {
                    return null;
                }

                nint sos = Interface(ISOSDacInterface);
                try
                {
                    // The runtime lists the version the method started with, then the ones it made later, newest
                    // first: it links each new version in at the head of its list.
                    int listed = Math.Min(count, MaxTieredVersions);
                    List<DacCodeVersion> found = [];
                    for (int n = 0; n < listed; n++)
                    {
                        int i = n == 0 ? 0 : listed - n;
                        if (versions[i].NativeCode == 0)
                        {
                            continue;
                        }

                        CodeHeader? header = sos == 0 ? null : Header(sos, versions[i].NativeCode);
                        found.Add(new DacCodeVersion(versions[i].NativeCode, header?.MethodSize, (DacCodeTier)versions[i].Tier));
                    }

                    return found;
                }
                finally
                {
                    if (sos != 0)
                    {
                        ReleaseInstance(sos);
                    }
                }
            }
            finally
            {
                ReleaseInstance(sos5);
            }
        }
    }

    /// <summary>
    /// The IL the runtime compiles the method whose descriptor is <paramref name="methodDesc"/> from, when it is not the
    /// IL of the method's module: a body a profiler gave it with <c>ICorProfilerInfo::SetILFunctionBody</c>, or the IL of
    /// a version a profiler asked for with ReJIT. <see cref="DacRuntimeIL.HeaderAddress"/> is 0 when a ReJIT version
    /// has no IL of its own, so it runs the module's. Null when the method runs its module's IL, and also, with
    /// <paramref name="failure"/> saying why, when the library could not say.
    /// </summary>
    public DacRuntimeIL? RuntimeIL(ulong methodDesc, out string? failure)
    {
        failure = null;
        lock (_lock)
        {
            if (_process == 0 || Interface(ISOSDacInterface7) is not (not 0 and var sos7))
            {
                failure = "the runtime's data access library does not report IL a profiler gave a method";
                return null;
            }

            try
            {
                nint* methods = *(nint**)sos7;
                ProfilerILData data;
                if (((delegate* unmanaged<nint, ulong, ProfilerILData*, int>)methods[GetProfilerModifiedILInformation])(sos7, methodDesc, &data) is var hr and not S_OK)
                {
                    failure = $"the runtime's data access library could not read whether a profiler changed the method's IL (0x{hr:x8})";
                    return null;
                }

                // The library reports a ReJIT version by its id alone, then overwrites the kind when the module also keeps a
                // body set with SetILFunctionBody, which is the IL of the method's first version. The active version is
                // the ReJIT one, so its IL wins.
                if (data.RejitId != 0)
                {
                    ReJitData rejit;
                    if (((delegate* unmanaged<nint, ulong, int, ReJitData*, int>)methods[GetReJITInformation])(sos7, methodDesc, (int)data.RejitId, &rejit) == S_OK
                        && (rejit.IL != 0 || data.Type == ProfilerILReJit))
                    {
                        return new DacRuntimeIL(DacILOrigin.ReJit, rejit.IL, (int)data.RejitId);
                    }
                }

                return data.Type switch
                {
                    ProfilerILModified when data.IL != 0 => new DacRuntimeIL(DacILOrigin.Profiler, data.IL, null),
                    ProfilerILReJit => new DacRuntimeIL(DacILOrigin.ReJit, 0, (int)data.RejitId),
                    _ => null,
                };
            }
            finally
            {
                ReleaseInstance(sos7);
            }
        }
    }

    /// <summary>
    /// The method descriptors of the methods of the module at <paramref name="module"/> that run a version a profiler
    /// asked for with ReJIT; null, with <paramref name="failure"/> saying why, when the library could not say. Before
    /// .NET 11 the library also lists those a profiler gave a body with <c>SetILFunctionBody</c> alone.
    /// </summary>
    public IReadOnlyList<ulong>? RejitMethods(ulong module, out string? failure)
    {
        failure = null;
        lock (_lock)
        {
            if (_process == 0 || Interface(ISOSDacInterface7) is not (not 0 and var sos7))
            {
                failure = "the runtime's data access library does not list the methods ReJIT changed";
                return null;
            }

            try
            {
                // The library fills the buffer and stops, so a full buffer is asked again with a larger one.
                for (int size = 256; ; size *= 16)
                {
                    ulong[] methods = new ulong[size];
                    int count = 0;
                    fixed (ulong* buffer = methods)
                    {
                        if (((delegate* unmanaged<nint, ulong, ulong*, int, int*, int>)(*(nint**)sos7)[GetMethodsWithProfilerModifiedIL])(sos7, module, buffer, size, &count) is var hr and not S_OK)
                        {
                            failure = $"the runtime's data access library could not list the methods ReJIT changed (0x{hr:x8})";
                            return null;
                        }
                    }

                    if (count < size || size >= MaxRejitMethods)
                    {
                        return methods.AsSpan(0, Math.Clamp(count, 0, size)).ToArray();
                    }
                }
            }
            finally
            {
                ReleaseInstance(sos7);
            }
        }
    }

    // DacpProfilerILData::ModificationType.
    private const int ProfilerILModified = 1;
    private const int ProfilerILReJit = 2;

    // DacpProfilerILData.
    [StructLayout(LayoutKind.Sequential)]
    private struct ProfilerILData
    {
        public int Type;
        public ulong IL;
        public uint RejitId;
    }

    // DacpReJitData2.
    [StructLayout(LayoutKind.Sequential)]
    private struct ReJitData
    {
        public uint RejitId;
        public int Flags;
        public ulong IL;
        public ulong ILCodeVersionNode;
    }

    // TraverseLoaderHeap's callback takes no state: the blocks of the heap being walked, on the thread that walks it.
    [ThreadStatic]
    private static List<(ulong Start, ulong Size)>? t_blocks;

    /// <summary>
    /// The JIT compiler's heaps of code that the code manager at <paramref name="jitManager"/> keeps, as SOS's
    /// <c>eeheap -loader</c> lists them: each block of a loader code heap, and each host code heap from its start to
    /// where it is filled. Null when they could not be read, or the runtime is older than .NET 8, whose data access
    /// library cannot walk a loader code heap by its kind.
    /// </summary>
    public IReadOnlyList<DacCodeHeap>? CodeHeaps(ulong jitManager)
    {
        lock (_lock)
        {
            if (_process == 0 || Interface(ISOSDacInterface) is not (not 0 and var sos))
            {
                return null;
            }

            nint sos13 = 0;
            try
            {
                uint needed;
                var list = (delegate* unmanaged<nint, ulong, uint, JitCodeHeapInfo*, uint*, int>)(*(nint**)sos)[GetCodeHeapList];
                if (list(sos, jitManager, 0, null, &needed) != S_OK || needed > MaxCodeHeaps || (sos13 = Interface(ISOSDacInterface13)) == 0)
                {
                    return null;
                }

                var infos = new JitCodeHeapInfo[needed];
                fixed (JitCodeHeapInfo* at = infos)
                {
                    if (needed > 0 && list(sos, jitManager, needed, at, &needed) != S_OK)
                    {
                        return null;
                    }
                }

                var heaps = new List<DacCodeHeap>();
                foreach (JitCodeHeapInfo info in infos)
                {
                    if (info.Type == HostCodeHeap)
                    {
                        heaps.Add(new DacCodeHeap(Host: true, info.Address, info.Current - info.Address));
                    }
                    else if (info.Type == LoaderCodeHeap && info.Address != 0)
                    {
                        t_blocks = [];
                        try
                        {
                            if (((delegate* unmanaged<nint, ulong, int, delegate* unmanaged<ulong, nuint, int, void>, int>)(*(nint**)sos13)[TraverseLoaderHeapOfKind])(
                                    sos13, info.Address, LoaderHeapKindExplicitControl, &AddBlock) != S_OK)
                            {
                                return null;
                            }

                            heaps.AddRange(t_blocks.Select(static b => new DacCodeHeap(Host: false, b.Start, b.Size)));
                        }
                        finally
                        {
                            t_blocks = null;
                        }
                    }
                }

                return heaps;
            }
            finally
            {
                if (sos13 != 0)
                {
                    ReleaseInstance(sos13);
                }

                ReleaseInstance(sos);
            }
        }
    }

    [UnmanagedCallersOnly]
    private static void AddBlock(ulong start, nuint size, int current)
    {
        if (t_blocks is { Count: < MaxHeapBlocks } blocks)
        {
            blocks.Add((start, size));
        }
    }

    /// <summary>
    /// The exception handling clauses of the native code that holds the instruction at <paramref name="address"/>, as
    /// the JIT compiler laid them out, in the order the runtime keeps them: offsets from the start of the code, as
    /// SOS's <c>ehinfo</c> prints them. Null when no managed method's code holds the address, or its clauses could not
    /// be read.
    /// </summary>
    public IReadOnlyList<DacExceptionClause>? ExceptionClauses(ulong address)
    {
        lock (_lock)
        {
            if (_process == 0 || Interface(ISOSDacInterface) is not (not 0 and var sos))
            {
                return null;
            }

            var clauses = new List<DacExceptionClause>();
            GCHandle handle = GCHandle.Alloc(clauses);
            try
            {
                int result = ((delegate* unmanaged<nint, ulong, delegate* unmanaged<uint, uint, EHInfo*, nint, int>, nint, int>)(*(nint**)sos)[TraverseEHInfo])(
                    sos, address, &AddClause, GCHandle.ToIntPtr(handle));
                // A damaged dump that lists clauses without end is cut at the limit.
                return result == S_OK || clauses.Count >= MaxExceptionClauses ? clauses : null;
            }
            finally
            {
                handle.Free();
                ReleaseInstance(sos);
            }
        }
    }

    [UnmanagedCallersOnly]
    private static int AddClause(uint index, uint count, EHInfo* clause, nint token)
    {
        var clauses = (List<DacExceptionClause>)GCHandle.FromIntPtr(token).Target!;
        clauses.Add(new DacExceptionClause(
            (DacClauseKind)clause->ClauseType,
            clause->TryStartOffset,
            clause->TryEndOffset,
            clause->HandlerStartOffset,
            clause->HandlerEndOffset,
            clause->IsDuplicateClause != 0,
            clause->ClauseType == (int)DacClauseKind.Filter ? clause->FilterOffset : null,
            clause->IsCatchAllHandler != 0,
            clause->ModuleAddress,
            clause->CatchMethodTable,
            clause->CatchToken));
        return clauses.Count < MaxExceptionClauses ? 1 : 0;
    }

    /// <summary>
    /// How many of the managed threads that the runtime counts are not in <paramref name="runtime"/>'s list, which in a damaged
    /// dump ends at the first thread that cannot be read; 1 when the dump lists no thread and the library cannot read how many
    /// there are, as it does not without the first thread or the finalizer thread. A dump can also catch the runtime between
    /// taking a thread off its list and counting it off: the list then ends as it should, and none is lost.
    /// </summary>
    public int LostThreads(ClrRuntime runtime) => ThreadCount() is not { } count
        ? runtime.Threads.IsEmpty ? 1 : 0
        : count > runtime.Threads.Length && (runtime.Threads is not [.., var last] || NextThread(last.Address) != 0) ? count - runtime.Threads.Length
        : 0;

    /// <summary>
    /// How many managed threads the runtime counts, ones that ended or never started included; null when the library cannot
    /// read it.
    /// </summary>
    private int? ThreadCount()
    {
        lock (_lock)
        {
            if (_process == 0 || Interface(ISOSDacInterface) is not (not 0 and var sos))
            {
                return null;
            }

            try
            {
                ThreadStoreData data;
                return ((delegate* unmanaged<nint, ThreadStoreData*, int>)(*(nint**)sos)[GetThreadStoreData])(sos, &data) == S_OK ? data.ThreadCount : null;
            }
            finally
            {
                ReleaseInstance(sos);
            }
        }
    }

    /// <summary>
    /// Where the runtime's frames on a thread's stack are, innermost first: what the runtime puts there where managed code
    /// calls its own code or native code, and where managed code starts. Empty for a thread that runs none.
    /// </summary>
    public IReadOnlyList<ulong> RuntimeFrames(ClrThread thread) => RuntimeFrames(_reader, DataOf(thread.Address)?.Frame ?? 0);

    /// <summary>
    /// Where the runtime's frames of one kind are on the stacks of <paramref name="threads"/>. Unlike a walk of the stacks, it
    /// reads no method and no reference of them.
    /// </summary>
    internal static IReadOnlyList<ulong> RuntimeFrames(ClrRuntime runtime, IEnumerable<ClrThread> threads, string name)
    {
        if (FieldRecords.LibraryOf(runtime) is not (not 0 and var sos))
        {
            return [];
        }

        IDataReader reader = runtime.DataTarget.DataReader;
        Dictionary<ulong, bool> kinds = [];
        List<ulong> frames = [];
        foreach (ClrThread thread in threads)
        {
            ThreadData data;
            if (((delegate* unmanaged<nint, ulong, ThreadData*, int>)(*(nint**)sos)[GetThreadData])(sos, thread.Address, &data) != S_OK)
            {
                continue;
            }

            foreach (ulong frame in RuntimeFrames(reader, data.Frame))
            {
                // A frame starts with its kind, which the library names.
                if (!reader.ReadPointer(frame, out ulong kind))
                {
                    continue;
                }

                if (!kinds.TryGetValue(kind, out bool isNamed))
                {
                    kinds.Add(kind, isNamed = IsNamed(sos, kind, name));
                }

                if (isNamed)
                {
                    frames.Add(frame);
                }
            }
        }

        return frames;
    }

    private static bool IsNamed(nint sos, ulong kind, string name)
    {
        const int MaxName = 256;
        char* buffer = stackalloc char[MaxName];
        uint needed;
        return ((delegate* unmanaged<nint, ulong, uint, char*, uint*, int>)(*(nint**)sos)[GetFrameName])(sos, kind, MaxName, buffer, &needed) == S_OK
            && MemoryMarshal.CreateReadOnlySpanFromNullTerminated(buffer).SequenceEqual(name);
    }

    private static List<ulong> RuntimeFrames(IDataReader reader, ulong first)
    {
        List<ulong> frames = [];
        ulong end = reader.PointerSize == sizeof(uint) ? uint.MaxValue : ulong.MaxValue;
        for (ulong frame = first; frame != 0 && frame != end && frames.Count <= ClrMapping.MaxStackDepth;)
        {
            frames.Add(frame);
            if (!reader.ReadPointer(frame + (ulong)reader.PointerSize, out ulong next) || next <= frame)
            {
                break;
            }

            frame = next;
        }

        return frames;
    }

    /// <summary>The thread after the one at <paramref name="thread"/> in the runtime's list, 0 for the last; null when the library cannot read it.</summary>
    private ulong? NextThread(ulong thread) => DataOf(thread)?.NextThread;

    private ThreadData? DataOf(ulong thread)
    {
        lock (_lock)
        {
            if (_process == 0 || Interface(ISOSDacInterface) is not (not 0 and var sos))
            {
                return null;
            }

            try
            {
                ThreadData data;
                return ((delegate* unmanaged<nint, ulong, ThreadData*, int>)(*(nint**)sos)[GetThreadData])(sos, thread, &data) == S_OK ? data : null;
            }
            finally
            {
                ReleaseInstance(sos);
            }
        }
    }

    /// <summary>
    /// The runtime's sync block table as SOS's <c>syncblk -all</c> reads it (<c>DacpSyncBlockData</c>), one entry per index
    /// from 1, free ones included; null when the library does not answer.
    /// </summary>
    public DacSyncBlocks? SyncBlocks()
    {
        lock (_lock)
        {
            if (_process == 0 || Interface(ISOSDacInterface) is not (not 0 and var sos))
            {
                return null;
            }

            try
            {
                var read = (delegate* unmanaged<nint, uint, SyncBlockData*, int>)(*(nint**)sos)[GetSyncBlockData];
                SyncBlockData data = default;
                int result = read(sos, 1, &data);
                if (data.SyncBlockCount == 0)
                {
                    // An empty table can answer the first index with a failure too, but then its count was read.
                    return new DacSyncBlocks([], new HashSet<uint>(), LacksCount: result == MemoryNotRead);
                }

                uint count = Math.Min(data.SyncBlockCount, MaxSyncBlocks);
                List<DacSyncBlock> blocks = [];
                HashSet<uint> lost = [];
                for (uint index = 1; index <= count && lost.Count < MaxLostSyncBlocks; index++)
                {
                    result = index == 1 ? result : read(sos, index, &data);
                    if (result == MemoryNotRead)
                    {
                        lost.Add(index);
                    }
                    else if (result != S_OK)
                    {
                        return null;
                    }
                    else
                    {
                        blocks.Add(new DacSyncBlock(
                            index, data.Object, data.IsFree != 0, data.SyncBlockPointer, data.ComFlags, data.MonitorHeld, data.Recursion, data.HoldingThread, data.AdditionalThreadCount));
                    }
                }

                return new DacSyncBlocks(blocks, lost, LacksCount: lost.Count == MaxLostSyncBlocks);
            }
            finally
            {
                ReleaseInstance(sos);
            }
        }
    }

    /// <summary>
    /// The entry at <paramref name="index"/> of the runtime's sync block table as SOS's <c>syncblk &lt;index&gt;</c> reads it;
    /// null when the library cannot read it or the table has no such entry.
    /// </summary>
    public DacSyncBlock? SyncBlock(uint index)
    {
        lock (_lock)
        {
            if (index == 0 || _process == 0 || Interface(ISOSDacInterface) is not (not 0 and var sos))
            {
                return null;
            }

            try
            {
                SyncBlockData data;
                return ((delegate* unmanaged<nint, uint, SyncBlockData*, int>)(*(nint**)sos)[GetSyncBlockData])(sos, index, &data) == S_OK && index <= data.SyncBlockCount
                    ? new DacSyncBlock(
                        index, data.Object, data.IsFree != 0, data.SyncBlockPointer, data.ComFlags, data.MonitorHeld, data.Recursion, data.HoldingThread, data.AdditionalThreadCount)
                    : null;
            }
            finally
            {
                ReleaseInstance(sos);
            }
        }
    }

    /// <summary>
    /// What the runtime keeps of the type whose method table is at <paramref name="methodTable"/>
    /// (<c>DacpMethodTableData</c> and <c>DacpMethodTableFieldData</c>); null when the library finds no method table there.
    /// </summary>
    public DacMethodTable? MethodTableAt(ulong methodTable)
    {
        lock (_lock)
        {
            if (_process == 0 || Interface(ISOSDacInterface) is not (not 0 and var sos))
            {
                return null;
            }

            try
            {
                return MethodTableAt(sos, methodTable);
            }
            finally
            {
                ReleaseInstance(sos);
            }
        }
    }

    /// <summary>What <see cref="MethodTableAt(ulong)"/> gives, from the library that <paramref name="sos"/> is an <c>ISOSDacInterface</c> of.</summary>
    internal static DacMethodTable? MethodTableAt(nint sos, ulong methodTable)
    {
        MethodTableData data;
        if (((delegate* unmanaged<nint, ulong, MethodTableData*, int>)(*(nint**)sos)[GetMethodTableData])(sos, methodTable, &data) != S_OK || data.IsFree != 0)
        {
            return null;
        }

        MethodTableFieldData fields;
        bool hasFields = ((delegate* unmanaged<nint, ulong, MethodTableFieldData*, int>)(*(nint**)sos)[GetMethodTableFieldData])(sos, methodTable, &fields) == S_OK;
        return new DacMethodTable(
            data.Module, data.Class, data.ParentMethodTable, data.NumInterfaces, data.NumMethods, data.NumVtableSlots, data.NumVirtuals, data.BaseSize,
            data.ComponentSize, data.Token, data.AttrClass, data.ContainsPointers != 0, data.IsDynamic != 0,
            hasFields ? fields.NumInstanceFields : null, hasFields ? fields.NumStaticFields : null, hasFields ? fields.NumThreadStaticFields : null,
            hasFields ? fields.FirstField : 0);
    }

    /// <summary>
    /// Whether the dump lacks the runtime's record of a segment of the heap, or of one of the heaps of a server GC. A segment's
    /// record leads to the next one, so ClrMD then lists none of the segments behind it either.
    /// </summary>
    internal static bool LacksSegments(ClrHeap heap)
    {
        if (FieldRecords.LibraryOf(heap.Runtime) is not (not 0 and var sos))
        {
            return false;
        }

        GCHeapData gc;
        if (((delegate* unmanaged<nint, GCHeapData*, int>)(*(nint**)sos)[GetGCHeapData])(sos, &gc) == S_OK && gc.HeapCount > heap.SubHeaps.Length)
        {
            return true;
        }

        HashSet<ulong> seen = [0];
        foreach (ClrGenerationData generation in heap.SubHeaps.SelectMany(static h => h.GenerationTable))
        {
            HeapSegmentData data;
            for (ulong segment = generation.StartSegment; seen.Add(segment); segment = data.Next)
            {
                if (((delegate* unmanaged<nint, ulong, HeapSegmentData*, int>)(*(nint**)sos)[GetHeapSegmentData])(sos, segment, &data) != S_OK)
                {
                    return true;
                }
            }
        }

        return false;
    }

    /// <summary>
    /// Whether the dump lacks some of the runtime's GC handles: the library stops at the first part of their table that it cannot
    /// read, and ClrMD then lists what came before it, which can be none.
    /// </summary>
    internal static bool LacksHandles(ClrRuntime runtime)
    {
        nint handles;
        if (FieldRecords.LibraryOf(runtime) is not (not 0 and var sos) ||
            ((delegate* unmanaged<nint, nint*, int>)(*(nint**)sos)[GetHandleEnum])(sos, &handles) != S_OK || handles == 0)
        {
            return false;
        }

        try
        {
            const int AtOnce = 256;
            HandleData* page = stackalloc HandleData[AtOnce];
            uint fetched;
            int result;
            do
            {
                result = ((delegate* unmanaged<nint, uint, HandleData*, uint*, int>)(*(nint**)handles)[NextHandles])(handles, AtOnce, page, &fetched);
            }
            while (result >= 0 && fetched > 0);

            return result is MemoryNotRead or MemoryReadInPart;
        }
        finally
        {
            ReleaseInstance(handles);
        }
    }

    /// <summary>
    /// Whether the dump lacks a part of the lists of the memory in which the runtime keeps its types and the stubs that lead to
    /// its methods. ClrMD then leaves out every heap of that kind. False for a runtime before .NET 8, whose library lists them
    /// in another way.
    /// </summary>
    internal static bool LacksLoaderHeaps(ClrRuntime runtime)
    {
        if (FieldRecords.LibraryOf(runtime) is not (not 0 and var sos) || InterfaceOf(sos, ISOSDacInterface13) is not (not 0 and var sos13))
        {
            return false;
        }

        try
        {
            ulong* heaps = stackalloc ulong[MaxLoaderHeaps];
            int* kinds = stackalloc int[MaxLoaderHeaps];
            foreach (ulong allocator in runtime.EnumerateModules().Select(static m => m.LoaderAllocator).Where(static a => a != 0).Distinct())
            {
                int count;
                int result = ((delegate* unmanaged<nint, ulong, int, ulong*, int*, int*, int>)(*(nint**)sos13)[GetLoaderAllocatorHeaps])(sos13, allocator, MaxLoaderHeaps, heaps, kinds, &count);
                for (int i = 0; result == S_OK && i < count; i++)
                {
                    result = heaps[i] == 0 ? S_OK
                        : ((delegate* unmanaged<nint, ulong, int, delegate* unmanaged<ulong, nuint, int, void>, int>)(*(nint**)sos13)[TraverseLoaderHeapOfKind])(sos13, heaps[i], kinds[i], &PassBlock);
                }

                // Where a block cannot be read, some versions call it a bad pointer.
                if (result < 0)
                {
                    return true;
                }
            }

            return false;
        }
        finally
        {
            ReleaseInstance(sos13);
        }
    }

    [UnmanagedCallersOnly]
    private static void PassBlock(ulong start, nuint size, int current)
    {
    }

    /// <summary>Whether a library, an <c>ISOSDacInterface</c>, says where the static fields of one type are, as .NET 9 and later do.</summary>
    internal static bool HasStaticsByType(nint sos)
    {
        nint instance = InterfaceOf(sos, ISOSDacInterface14);
        if (instance != 0)
        {
            ReleaseInstance(instance);
        }

        return instance != 0;
    }

    // Another interface of what a library gave, to be released; 0 when it has none.
    private static nint InterfaceOf(nint instance, Guid iid)
    {
        nint other;
        return ((delegate* unmanaged<nint, Guid*, nint*, int>)(*(nint**)instance)[QueryInterfaceSlot])(instance, &iid, &other) == S_OK ? other : 0;
    }

    /// <summary>Where the runtime keeps the static fields of a module's types, up to .NET 8; null when the library cannot say.</summary>
    internal static ModuleStatics? StaticsOf(nint sos, ulong module)
    {
        ModuleStatics statics;
        return ((delegate* unmanaged<nint, ulong, ModuleStatics*, int>)(*(nint**)sos)[GetDomainLocalModuleDataFromModule])(sos, module, &statics) == S_OK ? statics : null;
    }

    /// <summary>What a library says of the field whose record is at <paramref name="field"/>; null when it cannot describe it.</summary>
    internal static FieldDescData? FieldAt(nint sos, ulong field)
    {
        FieldDescData data;
        return ((delegate* unmanaged<nint, ulong, FieldDescData*, int>)(*(nint**)sos)[GetFieldDescData])(sos, field, &data) == S_OK ? data : null;
    }

    // Whether the library can go through the instances of the method whose code is at an address: see MethodTableCheck.
    private bool HasInstances(ulong address)
    {
        if (Interface(ISOSDacInterface) is not (not 0 and var sos))
        {
            return true;
        }

        try
        {
            ulong methodDesc;
            return ((delegate* unmanaged<nint, ulong, ulong*, int>)(*(nint**)sos)[GetMethodDescPtrFromIP])(sos, address, &methodDesc) != S_OK
                || methodDesc == 0 || MethodTableCheck.HasInstances(_reader, methodDesc);
        }
        finally
        {
            ReleaseInstance(sos);
        }
    }

    /// <summary>
    /// The slots of the method table at <paramref name="methodTable"/>, as SOS's <c>dumpmt -md</c> lists them: those of
    /// its virtual table, then the methods it introduces, each with the method descriptor and the address the runtime
    /// calls; null when the library cannot list them. Libraries before .NET 9 give the descriptor only where the address is
    /// in compiled code; <see cref="WithMethod"/> takes one that is found another way.
    /// </summary>
    /// <param name="methodTable">The method table.</param>
    /// <param name="methods">How many methods the method table has, which libraries before .NET 9 list by slot number.</param>
    public IReadOnlyList<DacSlot>? SlotsOf(ulong methodTable, int methods)
    {
        lock (_lock)
        {
            if (_process == 0 || Interface(ISOSDacInterface) is not (not 0 and var sos))
            {
                return null;
            }

            try
            {
                // The runtime makes the types of .NET 11's async continuations without metadata and without slots, and the
                // library crashes the process when asked to list theirs.
                MethodTableData table;
                if (((delegate* unmanaged<nint, ulong, MethodTableData*, int>)(*(nint**)sos)[GetMethodTableData])(sos, methodTable, &table) == S_OK
                    && table.NumMethods == 0 && (table.Token & 0xFFFFFF) == 0)
                {
                    return [];
                }

                List<(uint? Slot, ulong Entry, ulong MethodDesc, uint? Token)>? raw;
                if (Interface(ISOSDacInterface15) is not 0 and var sos15)
                {
                    try
                    {
                        raw = EnumeratedSlots(sos15, methodTable);
                    }
                    finally
                    {
                        ReleaseInstance(sos15);
                    }
                }
                else
                {
                    raw = NumberedSlots(sos, methodTable, methods);
                }

                if (raw is null)
                {
                    return null;
                }

                List<DacSlot> slots = new(raw.Count);
                foreach ((uint? slot, ulong entry, ulong methodDesc, uint? token) in raw)
                {
                    slots.Add(Described(sos, slot, entry, methodDesc, token));
                }

                return slots;
            }
            finally
            {
                ReleaseInstance(sos);
            }
        }
    }

    /// <summary>A slot whose method descriptor the library did not give, with what it tells of the method at <paramref name="methodDesc"/>.</summary>
    public DacSlot WithMethod(DacSlot slot, ulong methodDesc)
    {
        lock (_lock)
        {
            if (_process == 0 || Interface(ISOSDacInterface) is not (not 0 and var sos))
            {
                return slot;
            }

            try
            {
                return Described(sos, slot.Slot, slot.Entry, methodDesc, slot.Token);
            }
            finally
            {
                ReleaseInstance(sos);
            }
        }
    }

    // Libraries before .NET 9 have no enumerator: the slots are numbered from 0 up to the number of methods.
    private static List<(uint? Slot, ulong Entry, ulong MethodDesc, uint? Token)> NumberedSlots(nint sos, ulong methodTable, int methods)
    {
        List<(uint?, ulong, ulong, uint?)> slots = [];
        for (uint slot = 0; slot < (uint)methods; slot++)
        {
            ulong entry;
            if (((delegate* unmanaged<nint, ulong, uint, ulong*, int>)(*(nint**)sos)[GetMethodTableSlot])(sos, methodTable, slot, &entry) < 0)
            {
                continue;
            }

            ulong methodDesc = 0;
            if (entry != 0 && ((delegate* unmanaged<nint, ulong, ulong*, int>)(*(nint**)sos)[GetMethodDescPtrFromIP])(sos, entry, &methodDesc) != S_OK)
            {
                methodDesc = 0;
            }

            slots.Add((slot, entry, methodDesc, null));
        }

        return slots;
    }

    // As SOS's dumpmt -md tells it: what made the code from the code header at the entry point, else at the method's
    // native code, and the method's name.
    private static DacSlot Described(nint sos, uint? slot, ulong entry, ulong methodDesc, uint? token)
    {
        DacJitKind code = entry != 0 && Header(sos, entry) is { } atEntry ? (DacJitKind)atEntry.JitType : DacJitKind.Unknown;
        ulong nativeCode = 0;
        ulong module = 0;
        string? name = null;
        if (methodDesc != 0)
        {
            MethodDescData data;
            if (((delegate* unmanaged<nint, ulong, ulong, MethodDescData*, uint, nint, uint*, int>)(*(nint**)sos)[GetMethodDescData])(sos, methodDesc, 0, &data, 0, 0, null) == S_OK)
            {
                nativeCode = data.NativeCodeAddr;
                module = data.Module;
                if (code == DacJitKind.Unknown && nativeCode != 0 && Header(sos, nativeCode) is { } atCode)
                {
                    code = (DacJitKind)atCode.JitType;
                }
            }

            name = NameOf(sos, methodDesc);
        }

        return new DacSlot(slot, entry, methodDesc, code, nativeCode, name, token, module);
    }

    // The runtime's name of a method, with its parameter types: Namespace.Type.Method(System.String, Int32).
    private static string? NameOf(nint sos, ulong methodDesc)
    {
        char* text = stackalloc char[MaxMethodNameLength];
        uint needed;
        return ((delegate* unmanaged<nint, ulong, uint, char*, uint*, int>)(*(nint**)sos)[GetMethodDescName])(sos, methodDesc, MaxMethodNameLength, text, &needed) == S_OK
            ? new string(text, 0, new ReadOnlySpan<char>(text, MaxMethodNameLength).IndexOf('\0') is >= 0 and var length ? length : MaxMethodNameLength)
            : null;
    }

    private static List<(uint? Slot, ulong Entry, ulong MethodDesc, uint? Token)>? EnumeratedSlots(nint sos15, ulong methodTable)
    {
        nint enumerator;
        if (((delegate* unmanaged<nint, ulong, nint*, int>)(*(nint**)sos15)[GetMethodTableSlotEnumerator])(sos15, methodTable, &enumerator) != S_OK || enumerator == 0)
        {
            return null;
        }

        try
        {
            List<(uint?, ulong, ulong, uint?)> slots = [];
            MethodData* page = stackalloc MethodData[64];
            while (slots.Count < MaxSlots)
            {
                uint read;
                int result = ((delegate* unmanaged<nint, uint, MethodData*, uint*, int>)(*(nint**)enumerator)[MethodEnumNext])(enumerator, 64, page, &read);
                if (result < 0)
                {
                    return null;
                }

                for (int i = 0; i < (int)Math.Min(read, 64u); i++)
                {
                    slots.Add((page[i].Slot == NoSlot ? null : page[i].Slot, page[i].Entrypoint, page[i].MethodDesc, page[i].Token == 0 ? null : page[i].Token));
                }

                if (result != S_OK || read < 64)
                {
                    break;
                }
            }

            return slots;
        }
        finally
        {
            ReleaseInstance(enumerator);
        }
    }

    private static CodeHeader? Header(nint sos, ulong address)
    {
        CodeHeader header;
        return ((delegate* unmanaged<nint, ulong, CodeHeader*, int>)(*(nint**)sos)[GetCodeHeaderData])(sos, address, &header) == S_OK && header.MethodStart != 0 ? header : null;
    }

    private DacCodeTier TierOf(in CodeHeader header)
    {
        if (Interface(ISOSDacInterface5) is not (not 0 and var sos5))
        {
            return DacCodeTier.NotRead;
        }

        try
        {
            TieredVersion* versions = stackalloc TieredVersion[MaxTieredVersions];
            int count;
            int result = ((delegate* unmanaged<nint, ulong, int, TieredVersion*, int, int*, int>)(*(nint**)sos5)[GetTieredVersions])(sos5, header.MethodDesc, 0, versions, MaxTieredVersions, &count);
            if (result < 0)
            {
                return DacCodeTier.NotRead;
            }

            for (int i = 0; i < Math.Min(count, MaxTieredVersions); i++)
            {
                if (versions[i].NativeCode == header.MethodStart)
                {
                    return (DacCodeTier)versions[i].Tier;
                }
            }

            return DacCodeTier.NotRead;
        }
        finally
        {
            ReleaseInstance(sos5);
        }
    }

    private nint Interface(Guid iid) => InterfaceOf(_process, iid);

    // DacpCodeHeaderData.
    [StructLayout(LayoutKind.Sequential)]
    private struct CodeHeader
    {
        public ulong GCInfo;
        public int JitType;
        public ulong MethodDesc;
        public ulong MethodStart;
        public uint MethodSize;
        public ulong ColdRegionStart;
        public uint ColdRegionSize;
        public uint HotRegionSize;
    }

    // DACEHInfo, 0x58 bytes.
    [StructLayout(LayoutKind.Sequential)]
    private struct EHInfo
    {
        public int ClauseType;
        public ulong TryStartOffset;
        public ulong TryEndOffset;
        public ulong HandlerStartOffset;
        public ulong HandlerEndOffset;
        public int IsDuplicateClause;
        public ulong FilterOffset;
        public int IsCatchAllHandler;
        public ulong ModuleAddress;
        public ulong CatchMethodTable;
        public int CatchToken;
    }

    // DacpMethodDescData: whether the method has native code, where, and the method table and module it belongs to.
    [StructLayout(LayoutKind.Explicit, Size = 0x98)]
    private struct MethodDescData
    {
        [FieldOffset(0)]
        public int HasNativeCode;

        [FieldOffset(16)]
        public ulong NativeCodeAddr;

        [FieldOffset(40)]
        public ulong MethodTable;

        [FieldOffset(48)]
        public ulong Module;
    }

    // DacpJitCodeHeapInfo: the kind, then a loader code heap's address, or a host code heap's start and fill.
    [StructLayout(LayoutKind.Sequential)]
    private struct JitCodeHeapInfo
    {
        public uint Type;
        public ulong Address;
        public ulong Current;
    }

    // DacpMethodTableData.
    [StructLayout(LayoutKind.Sequential)]
    internal struct MethodTableData
    {
        public int IsFree;
        public ulong Module;
        public ulong Class;
        public ulong ParentMethodTable;
        public ushort NumInterfaces;
        public ushort NumMethods;
        public ushort NumVtableSlots;
        public ushort NumVirtuals;
        public uint BaseSize;
        public uint ComponentSize;
        public uint Token;
        public uint AttrClass;
        public int IsShared;
        public int IsDynamic;
        public int ContainsPointers;
    }

    // DacpHeapSegmentData.
    [StructLayout(LayoutKind.Sequential)]
    private struct HeapSegmentData
    {
        public ulong Address;
        public ulong Allocated;
        public ulong Committed;
        public ulong Reserved;
        public ulong Used;
        public ulong Start;
        public ulong Next;
        public ulong Heap;
        public ulong HighAllocationMark;
        public ulong Flags;
        public ulong BackgroundAllocated;
    }

    // DacpThreadStoreData.
    [StructLayout(LayoutKind.Sequential)]
    private struct ThreadStoreData
    {
        public int ThreadCount;
        public int UnstartedThreadCount;
        public int BackgroundThreadCount;
        public int PendingThreadCount;
        public int DeadThreadCount;
        public ulong FirstThread;
        public ulong FinalizerThread;
        public ulong GCThread;
        public uint HostConfig;
    }

    // DacpThreadData.
    [StructLayout(LayoutKind.Sequential)]
    private struct ThreadData
    {
        public uint ManagedThreadId;
        public uint OSThreadId;
        public int State;
        public uint PreemptiveGCDisabled;
        public ulong AllocationContextPointer;
        public ulong AllocationContextLimit;
        public ulong Context;
        public ulong Domain;
        public ulong Frame;
        public uint LockCount;
        public ulong FirstNestedException;
        public ulong Teb;
        public ulong FiberData;
        public ulong LastThrownObjectHandle;
        public ulong NextThread;
    }

    // DacpGcHeapData.
    [StructLayout(LayoutKind.Sequential)]
    private struct GCHeapData
    {
        public int IsServer;
        public int StructuresValid;
        public uint HeapCount;
        public uint MaxGeneration;
    }

    // SOSHandleData.
    [StructLayout(LayoutKind.Sequential)]
    private struct HandleData
    {
        public ulong AppDomain;
        public ulong Handle;
        public ulong Secondary;
        public uint Type;
        public int StrongReference;
        public uint RefCount;
        public uint JupiterRefCount;
        public int IsPegged;
    }

    // DacpSyncBlockData.
    [StructLayout(LayoutKind.Sequential)]
    private struct SyncBlockData
    {
        public ulong Object;
        public int IsFree;
        public ulong SyncBlockPointer;
        public uint ComFlags;
        public uint MonitorHeld;
        public uint Recursion;
        public ulong HoldingThread;
        public uint AdditionalThreadCount;
        public ulong AppDomain;
        public uint SyncBlockCount;
    }

    // DacpMethodTableFieldData.
    [StructLayout(LayoutKind.Sequential)]
    private struct MethodTableFieldData
    {
        public ushort NumInstanceFields;
        public ushort NumStaticFields;
        public ushort NumThreadStaticFields;
        public ulong FirstField;
        public ushort ContextStaticOffset;
        public ushort ContextStaticsSize;
    }

    // DacpDomainLocalModuleData.
    [StructLayout(LayoutKind.Sequential)]
    internal struct ModuleStatics
    {
        public ulong Domain;
        public ulong ModuleId;
        public ulong Flags;
        public ulong DynamicTypes;
        public ulong Objects;
        public ulong Values;
    }

    // DacpFieldDescData.
    [StructLayout(LayoutKind.Sequential)]
    internal struct FieldDescData
    {
        public int Type;
        public int SignatureType;
        public ulong MethodTableOfType;
        public ulong ModuleOfType;
        public uint TokenOfType;
        public uint Field;
        public ulong MethodTableOfEnclosingClass;
        public uint Offset;
        public int IsThreadStatic;
        public int IsContextStatic;
        public int IsStatic;
        public ulong NextField;
    }

    // SOSMethodData.
    [StructLayout(LayoutKind.Sequential)]
    private struct MethodData
    {
        public ulong MethodDesc;
        public ulong Entrypoint;
        public ulong DefiningMethodTable;
        public ulong DefiningModule;
        public uint Token;
        public uint Slot;
    }

    // DacpTieredVersionData.
    [StructLayout(LayoutKind.Sequential)]
    private struct TieredVersion
    {
        public ulong NativeCode;
        public int Tier;
        public ulong NativeCodeVersionNode;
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

            foreach (ImageFile? image in _images.Values)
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

    private static DacProcess Of(nint instance) => (DacProcess)GCHandle.FromIntPtr(((nint*)instance)[1]).Target!;

    /// <summary>
    /// Reads memory as the runtime's data access library reads it through this lookup: from the dump, and where the dump
    /// lacks memory of a module, as heap dumps lack most images, from the same build of the module's file.
    /// </summary>
    /// <returns>The bytes read from the start of <paramref name="buffer"/>.</returns>
    public int Read(ulong address, Span<byte> buffer)
    {
        int count = Math.Max(_reader.Read(address, buffer), 0);
        return count < buffer.Length ? count + Math.Max(ReadImage(address + (ulong)count, buffer[count..]), 0) : count;
    }

    // Where the dump lacks memory of a module, as heap dumps lack most images, the same build of the module's file has it.
    private int ReadImage(ulong address, Span<byte> buffer)
    {
        if (Module(address) is not { FileName: { Length: > 0 } } module)
        {
            return 0;
        }

        if (!_images.TryGetValue(module.ImageBase, out ImageFile? image))
        {
            image = module.Kind == ModuleKind.Elf
                ? _files.FindElfImage(module.FileName, module.BuildId) is { } elf ? ElfImage.Open(elf.Path) : null
                : _files.FindPEImage(module.FileName, module.IndexTimeStamp, module.IndexFileSize, checkProperties: true) is { } path ? PEImage.Open(path, _flat.Contains(module.ImageBase)) : null;
            _images[module.ImageBase] = image;
        }

        return image?.Read(checked((int)(address - module.ImageBase)), buffer) ?? 0;
    }

    private ModuleInfo? Module(ulong address)
    {
        int index = Array.FindLastIndex(_modules, m => m.ImageBase <= address);
        return index >= 0 && address - _modules[index].ImageBase < (ulong)_modules[index].ImageSize ? _modules[index] : null;
    }

    private string Describe(ulong address) =>
        Module(address) is { } module ? $"0x{address:x} ({Path.GetFileName(module.FileName)}+0x{address - module.ImageBase:x})" : $"0x{address:x}";

    // A module's file, read at addresses relative to where the module is loaded.
    private abstract class ImageFile(SafeFileHandle file) : IDisposable
    {
        protected SafeFileHandle Handle { get; } = file;

        public abstract int Read(int rva, Span<byte> buffer);

        public void Dispose() => Handle.Dispose();
    }

    // A PE file read as the loader lays it out, the headers at the start and each section at its relative address, or for a
    // flat image as the file is.
    private sealed class PEImage(SafeFileHandle file, PEHeaders headers, bool flat) : ImageFile(file)
    {
        public static PEImage? Open(string path, bool flat)
        {
            PEHeaders headers;
            try
            {
                using FileStream stream = File.OpenRead(path);
                headers = new PEHeaders(stream);
            }
            catch (BadImageFormatException)
            {
                return null;
            }

            return new PEImage(File.OpenHandle(path), headers, flat);
        }

        public override int Read(int rva, Span<byte> buffer)
        {
            if (flat)
            {
                return RandomAccess.Read(Handle, buffer, rva);
            }

            if (headers.PEHeader is { } pe && rva < pe.SizeOfHeaders)
            {
                return RandomAccess.Read(Handle, buffer[..Math.Min(buffer.Length, pe.SizeOfHeaders - rva)], rva);
            }

            foreach (SectionHeader section in headers.SectionHeaders)
            {
                int offset = rva - section.VirtualAddress;
                if (offset >= 0 && offset < Math.Max(section.VirtualSize, section.SizeOfRawData))
                {
                    // Past the file's data a section is zeros up to its size in memory.
                    int length = Math.Min(buffer.Length, Math.Max(section.VirtualSize, section.SizeOfRawData) - offset);
                    int fromFile = Math.Clamp(section.SizeOfRawData - offset, 0, length);
                    int read = fromFile == 0 ? 0 : RandomAccess.Read(Handle, buffer[..fromFile], section.PointerToRawData + (long)offset);
                    buffer[read..length].Clear();
                    return length;
                }
            }

            return 0;
        }
    }

    /// <summary>
    /// A 64-bit ELF shared library read as the loader maps it: each loadable segment at its address. Linux dumps leave out
    /// the runtime's read-only pages, which the library reads from in places, such as the names of the fields of
    /// <c>System.Threading.Lock</c> that a .NET 11 sync block is read through.
    /// </summary>
    private sealed class ElfImage(SafeFileHandle file, (ulong Address, ulong Offset, ulong FileSize, ulong MemorySize)[] segments) : ImageFile(file)
    {
        private const uint LoadSegment = 1;
        private const int MaxSegments = 64;

        public static ElfImage? Open(string path)
        {
            SafeFileHandle file = File.OpenHandle(path);
            try
            {
                Span<byte> header = stackalloc byte[64];
                if (RandomAccess.Read(file, header, 0) != header.Length || header[4] != 2 || header[5] != 1)
                {
                    file.Dispose();
                    return null;
                }

                long table = BitConverter.ToInt64(header[32..]);
                int entrySize = BitConverter.ToUInt16(header[54..]);
                int count = Math.Min((int)BitConverter.ToUInt16(header[56..]), MaxSegments);
                List<(ulong, ulong, ulong, ulong)> loaded = [];
                Span<byte> entry = stackalloc byte[56];
                for (int i = 0; i < count && entrySize >= entry.Length; i++)
                {
                    if (RandomAccess.Read(file, entry, table + ((long)i * entrySize)) == entry.Length && BitConverter.ToUInt32(entry) == LoadSegment)
                    {
                        loaded.Add((BitConverter.ToUInt64(entry[16..]), BitConverter.ToUInt64(entry[8..]), BitConverter.ToUInt64(entry[32..]), BitConverter.ToUInt64(entry[40..])));
                    }
                }

                return new ElfImage(file, [.. loaded]);
            }
            catch (IOException)
            {
                file.Dispose();
                return null;
            }
        }

        public override int Read(int rva, Span<byte> buffer)
        {
            foreach ((ulong address, ulong offset, ulong fileSize, ulong memorySize) in segments)
            {
                ulong at = (ulong)rva - address;
                if ((ulong)rva >= address && at < memorySize)
                {
                    // Past the file's data a segment is zeros up to its size in memory.
                    int length = (int)Math.Min((ulong)buffer.Length, memorySize - at);
                    int fromFile = (int)Math.Min((ulong)length, fileSize > at ? fileSize - at : 0);
                    int read = fromFile == 0 ? 0 : RandomAccess.Read(Handle, buffer[..fromFile], (long)(offset + at));
                    buffer[read..length].Clear();
                    return length;
                }
            }

            return 0;
        }
    }

    [UnmanagedCallersOnly]
    private static int QueryInterface(nint instance, Guid* iid, nint* result)
    {
        DacProcess lookup = Of(instance);
        *result = *iid == IUnknown || *iid == ICLRDataTarget ? lookup._target : *iid == ICLRRuntimeLocator ? lookup._locator : 0;
        return *result == 0 ? E_NOINTERFACE : S_OK;
    }

    // The lookup owns its interfaces and frees them after it releases the library's instance, which releases them.
    [UnmanagedCallersOnly]
    private static uint AddRef(nint instance) => 1;

    [UnmanagedCallersOnly]
    private static uint Release(nint instance) => 1;

    // A ULONG32, though machine types fit in two bytes: the library reads all four.
    [UnmanagedCallersOnly]
    private static int GetMachineType(nint instance, uint* machine)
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
            DacProcess lookup = Of(instance);
            if (lookup._standIn != 0 && size == sizeof(ulong) && lookup._lackingTable is { } table && address > table && ((ClrElementType)((address - table) / sizeof(ulong))).IsPrimitive)
            {
                *(ulong*)buffer = lookup._standIn;
                *read = size;
                return S_OK;
            }

            var span = new Span<byte>(buffer, checked((int)size));
            int count = lookup._reader.Read(address, span);
            if (count <= 0)
            {
                count = lookup.ReadImage(address, span);
            }

            if (count <= 0 && size == sizeof(ulong))
            {
                if (lookup._basicTypes?.TryGetValue(address, out ulong type) == true)
                {
                    *(ulong*)buffer = type;
                    count = sizeof(ulong);
                }
                else
                {
                    lookup._missed = address;
                }
            }
            else if (count <= 0 && lookup._pointers?.TryGetValue(address, out ulong pointer) == true)
            {
                lookup._missed = pointer;
            }

            if (count == sizeof(ulong) && size == sizeof(ulong))
            {
                lookup._pointers?.TryAdd(*(ulong*)buffer, address);
            }

            if (count <= 0 && lookup._process == 0 && lookup._unreadable.Count < 5)
            {
                lookup._unreadable.Add(address);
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
            DacProcess process = Of(instance);
            var registers = new Span<byte>(context, checked((int)size));
            bool read = process._reader is WalkContextReader walk
                ? walk.GetThreadContext(threadId, flags, registers, process._lostRegister)
                : process._reader.GetThreadContext(threadId, flags, registers);
            return read ? S_OK : E_FAIL;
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

/// <summary>A managed frame as the runtime's data access library walks it.</summary>
/// <param name="StackPointer">The frame's stack pointer.</param>
/// <param name="InstructionPointer">The frame's instruction pointer.</param>
/// <param name="ReadArguments">
/// The arguments, <c>this</c> first, null for one that the library failed to read, as it does when the dump lacks its type;
/// null when the library cannot read the method's signature.
/// </param>
/// <param name="ReadLocals">
/// The local variables, by slot, in the same way; null when the library cannot read the method's IL header, as for a method
/// without locals or a dump that lacks the header.
/// </param>
internal sealed record DacFrame(ulong StackPointer, ulong InstructionPointer, IReadOnlyList<DacVariable?>? ReadArguments, IReadOnlyList<DacVariable?>? ReadLocals)
{
    /// <summary>Whether the library failed to read one of the variables. SOS then prints no further one of the frame.</summary>
    public bool Failed => ReadArguments?.Contains(null) == true || ReadLocals?.Contains(null) == true;

    /// <summary>The arguments, when the library read all variables; null otherwise.</summary>
    public IReadOnlyList<DacVariable>? Arguments { get; } = Whole(ReadArguments, ReadLocals);

    /// <summary>The local variables, when the library read all variables; null otherwise.</summary>
    public IReadOnlyList<DacVariable>? Locals { get; } = Whole(ReadLocals, ReadArguments);

    /// <summary>
    /// The registers as the library unwinds them to the frame. In a frame that a fault interrupted, all are as they were at
    /// the instruction that faulted; in any other, only those that a call preserves are the frame's own.
    /// </summary>
    public required X64Registers Registers { get; init; }

    /// <summary>
    /// The address of the runtime's own frame that stands right above this one, such as the one it keeps for an instruction
    /// that faulted or a method that throws; 0 when none does.
    /// </summary>
    public ulong RuntimeFrame { get; init; }

    /// <summary>
    /// Whether the library's walk ended at this frame because the dump lacks memory that it needs to find the caller, such
    /// as what the runtime keeps about the caller's code.
    /// </summary>
    public bool LacksCaller { get; init; }

    /// <summary>
    /// The frame without the values that differ in <paramref name="other"/>, the same frame read with other values in the
    /// registers that the dump lost.
    /// </summary>
    public DacFrame WithoutWhatChangedIn(DacFrame other)
    {
        return new DacFrame(StackPointer, InstructionPointer, Unchanged(ReadArguments, other.ReadArguments), Unchanged(ReadLocals, other.ReadLocals)) { Registers = Registers, RuntimeFrame = RuntimeFrame, LacksCaller = LacksCaller };

        static IReadOnlyList<DacVariable?>? Unchanged(IReadOnlyList<DacVariable?>? variables, IReadOnlyList<DacVariable?>? others) =>
            others is null || others.Count != variables?.Count ? variables
            : [.. variables.Zip(others, static (one, two) => one is { Bytes: { } bytes } && two?.Bytes?.AsSpan().SequenceEqual(bytes) != true ? one with { Bytes = null, Home = null, InRegister = false } : one)];
    }

    /// <summary>
    /// The frame with the variables that the library failed to read as <paramref name="other"/> has them, the same frame read
    /// with another type in place of those that the dump lacks. That type says nothing of what kind of value one is.
    /// </summary>
    public DacFrame CompletedBy(DacFrame other)
    {
        return new DacFrame(StackPointer, InstructionPointer, Completed(ReadArguments, other.ReadArguments), Completed(ReadLocals, other.ReadLocals)) { Registers = Registers, RuntimeFrame = RuntimeFrame, LacksCaller = LacksCaller };

        static IReadOnlyList<DacVariable?>? Completed(IReadOnlyList<DacVariable?>? variables, IReadOnlyList<DacVariable?>? others) =>
            others is null || others.Count != variables?.Count ? variables : [.. variables.Zip(others, static (one, two) => one ?? (two is null ? null : two with { Flags = 0 }))];
    }

    /// <summary>
    /// The frame with the registers that its variables are in, by the same frame read with a <see cref="DacVariable.Mark"/> in
    /// each: a byte before its instruction, and within it.
    /// </summary>
    public DacFrame Located(DacFrame before, DacFrame within)
    {
        return new DacFrame(StackPointer, InstructionPointer, Of(ReadArguments, before.ReadArguments, within.ReadArguments), Of(ReadLocals, before.ReadLocals, within.ReadLocals)) { Registers = Registers, RuntimeFrame = RuntimeFrame, LacksCaller = LacksCaller };

        IReadOnlyList<DacVariable?>? Of(IReadOnlyList<DacVariable?>? variables, IReadOnlyList<DacVariable?>? earlier, IReadOnlyList<DacVariable?>? inside) =>
            earlier is null || inside is null || earlier.Count != variables?.Count || inside.Count != variables.Count ? variables : [.. variables.Select((v, i) => v is null ? null : OneOf(v, earlier[i], inside[i]))];

        // The library finds a variable also right behind its place, and there rather than in the one that starts there.
        DacVariable OneOf(DacVariable variable, DacVariable? earlier, DacVariable? inside) => inside switch
        {
            { Marked: { } register } when variable.Bytes is not null && Registers.TryGet(register, out ulong value) =>
                variable with { Bytes = BitConverter.GetBytes(value)[..Math.Min(inside.Bytes!.Length, sizeof(ulong))], Home = null, InRegister = true, Register = register },
            { Home: { } home } when home != variable.Home => inside,
            { Bytes: null } when variable.InRegister => variable with { Register = earlier?.Marked, IsEnding = true },
            _ => variable,
        };
    }

    private static IReadOnlyList<DacVariable>? Whole(IReadOnlyList<DacVariable?>? variables, IReadOnlyList<DacVariable?>? others) =>
        variables is null || variables.Contains(null) || others?.Contains(null) == true ? null : [.. variables.OfType<DacVariable>()];
}

/// <summary>An argument or a local variable of a frame as the runtime's data access library reads it.</summary>
/// <param name="Name">The parameter's name, or <c>this</c>; empty when the library does not know it, as for every local.</param>
/// <param name="Flags">What kind of value it is; none when the dump lacks its type, so that only its declared type says it.</param>
/// <param name="Bytes">
/// The value: an object's address for a reference; null when the JIT did not record where it lives at the frame's instruction.
/// Where the dump lacks its type, they can be more than the value has.
/// </param>
/// <param name="Home">The stack address the value lives at; null when it lives in a register, in more than one place, or nowhere.</param>
/// <param name="InRegister">Whether it lives in a register, wholly or in part.</param>
internal sealed record DacVariable(string Name, DacValueFlags Flags, byte[]? Bytes, ulong? Home, bool InRegister)
{
    /// <summary>What a register gets that the library is to find: no address and no small number.</summary>
    public const ulong Mark = 0x5EED_0000_5EED_0000;

    /// <summary>The register it lives in, by its number in a CONTEXT record; null when that is not known, or it lives in none.</summary>
    public int? Register { get; init; }

    /// <summary>Whether the place ends at the frame's instruction: that is the last to read it, or comes after code that did not run.</summary>
    public bool IsEnding { get; init; }

    /// <summary>The register whose <see cref="Mark"/> the value is.</summary>
    public int? Marked
    {
        get
        {
            for (int register = 0; InRegister && register < X64Registers.Count; register++)
            {
                if (Bytes is { Length: > 0 and <= sizeof(ulong) } bytes && BitConverter.GetBytes(Mark + (ulong)register).AsSpan().StartsWith(bytes))
                {
                    return register;
                }
            }

            return null;
        }
    }
}

/// <summary>The header the runtime keeps of a range of native code (<c>DacpCodeHeaderData</c>).</summary>
/// <param name="Start">Where the code starts.</param>
/// <param name="Size">The code's size in bytes, hot and cold parts together.</param>
/// <param name="HotSize">The size of the part that runs usually.</param>
/// <param name="ColdStart">Where the rarely run part starts; 0 when the code is not split.</param>
/// <param name="ColdSize">The size of the rarely run part.</param>
/// <param name="GCInfo">Where the information the garbage collector reads about the code's live references is.</param>
/// <param name="Kind">Which part of the runtime made the code.</param>
internal sealed record DacCodeHeader(ulong Start, uint Size, uint HotSize, ulong ColdStart, uint ColdSize, ulong GCInfo, DacJitKind Kind);

/// <summary>One of the JIT compiler's heaps of code: a block of a loader code heap, or a host code heap, which holds dynamic methods' code.</summary>
internal sealed record DacCodeHeap(bool Host, ulong Start, ulong Size);

/// <summary>An entry of the runtime's sync block table, as <c>DacpSyncBlockData</c> describes it.</summary>
/// <param name="Index">Its index in the table, from 1, as object headers hold it.</param>
/// <param name="Object">The object it belongs to; meaningless when <paramref name="Free"/>.</param>
/// <param name="Free">Whether the entry is free: its object was collected and the index waits for reuse.</param>
/// <param name="Address">The address of the runtime's <c>SyncBlock</c>.</param>
/// <param name="ComFlags">The interop data it holds: 1 a COM callable wrapper, 2 a runtime callable wrapper, 4 a class factory.</param>
/// <param name="MonitorHeld">
/// The monitor's state as SOS prints it in <c>MonitorHeld</c>: 1 when a thread holds it, plus 2 for each thread waiting to
/// take it.
/// </param>
/// <param name="Recursion">How many times the holder entered the monitor without leaving it; 0 when no thread holds it.</param>
/// <param name="HoldingThread">The runtime's <c>Thread</c> object of the holder; 0 when no thread holds it.</param>
/// <param name="Waiters">How many threads wait in <c>Monitor.Wait</c> on the object, to be pulsed.</param>
internal sealed record DacSyncBlock(
    uint Index, ulong Object, bool Free, ulong Address, uint ComFlags, uint MonitorHeld, uint Recursion, ulong HoldingThread, uint Waiters);

/// <summary>The runtime's sync block table.</summary>
/// <param name="Entries">Its entries that can be read, by index.</param>
/// <param name="Lost">The indexes of entries whose memory a damaged dump lacks.</param>
/// <param name="LacksCount">Whether other entries can be lost as well, since the dump lacks the memory that tells how many there are.</param>
internal sealed record DacSyncBlocks(IReadOnlyList<DacSyncBlock> Entries, IReadOnlySet<uint> Lost, bool LacksCount)
{
    /// <summary>Whether the dump lacks part of the table.</summary>
    public bool IsDamaged => LacksCount || Lost.Count > 0;
}

/// <summary>What the runtime keeps of a type in its method table (<c>DacpMethodTableData</c>, <c>DacpMethodTableFieldData</c>).</summary>
/// <param name="Module">The runtime's module that defines the type.</param>
/// <param name="Class">
/// The type's EEClass for runtimes before .NET 9; from .NET 9 the library gives the canonical method table in its place.
/// </param>
/// <param name="Parent">The method table of the base type; 0 for none.</param>
/// <param name="Interfaces">How many interfaces the runtime's interface map holds.</param>
/// <param name="Methods">How many methods the method table has, as SOS's <c>dumpmt</c> counts them.</param>
/// <param name="VtableSlots">How many slots its virtual table has; 0 from .NET 9, whose library no longer says.</param>
/// <param name="Virtuals">How many of those are virtual methods; 0 from .NET 9, whose library no longer says.</param>
/// <param name="BaseSize">The size of an instance without its elements.</param>
/// <param name="ComponentSize">The size of an element of an array or a character of a string; 0 for other types.</param>
/// <param name="Token">The type's metadata token.</param>
/// <param name="Attributes">The type's attributes as its metadata gives them.</param>
/// <param name="ContainsPointers">Whether instances hold references the garbage collector follows.</param>
/// <param name="HasOwnStatics">Before .NET 9, whether its static fields are apart from those of its module, as a generic type's are.</param>
/// <param name="InstanceFields">How many instance fields, those of base types included; null when the library does not say.</param>
/// <param name="StaticFields">How many static fields it declares; null when the library does not say.</param>
/// <param name="ThreadStaticFields">How many thread-static fields it declares; null when the library does not say.</param>
/// <param name="FirstField">The record of the first field it declares; those of the others follow, the static ones last. 0 when the library does not say.</param>
internal sealed record DacMethodTable(
    ulong Module, ulong Class, ulong Parent, int Interfaces, int Methods, int VtableSlots, int Virtuals, uint BaseSize, uint ComponentSize, uint Token,
    uint Attributes, bool ContainsPointers, bool HasOwnStatics, int? InstanceFields, int? StaticFields, int? ThreadStaticFields, ulong FirstField);

/// <summary>One slot of a method table, as SOS's <c>dumpmt -md</c> lists it.</summary>
/// <param name="Slot">Its number; null for a method added by edit and continue, which has none.</param>
/// <param name="Entry">The address the runtime calls through the slot; 0 when the method has none yet.</param>
/// <param name="MethodDesc">The descriptor of the method in the slot; 0 when the library does not say.</param>
/// <param name="Code">What made the method's native code, from the code header at the entry point or at the native code.</param>
/// <param name="NativeCode">Where the method's native code starts; 0 when it has none.</param>
/// <param name="Name">The method's name as the library writes it; null when it gives none.</param>
/// <param name="Token">The method's metadata token, from the library's enumerator of slots (.NET 9 and later); null otherwise.</param>
/// <param name="Module">
/// The module of the method, whose metadata the token is of; 0 when the library does not say, as for a method it cannot
/// describe, such as one that never ran.
/// </param>
internal sealed record DacSlot(uint? Slot, ulong Entry, ulong MethodDesc, DacJitKind Code, ulong NativeCode, string? Name, uint? Token, ulong Module = 0);

/// <summary>A version of a method's native code (<c>DacpTieredVersionData</c>).</summary>
/// <param name="Start">Where the code starts.</param>
/// <param name="Size">Its size in bytes; null when the dump lacks its header.</param>
/// <param name="Tier">The tier it was compiled at.</param>
internal sealed record DacCodeVersion(ulong Start, uint? Size, DacCodeTier Tier);

/// <summary>IL the runtime compiles a method from that its module does not define.</summary>
/// <param name="Origin">Who gave the runtime the IL.</param>
/// <param name="HeaderAddress">Where the method body starts, its header first; 0 when the runtime has not received it yet.</param>
/// <param name="RejitId">The ReJIT version's id; null for a body set with SetILFunctionBody.</param>
internal sealed record DacRuntimeIL(DacILOrigin Origin, ulong HeaderAddress, int? RejitId);

/// <summary>Who gave the runtime a method's IL.</summary>
internal enum DacILOrigin
{
    /// <summary>A profiler, with <c>ICorProfilerInfo::SetILFunctionBody</c>.</summary>
    Profiler,

    /// <summary>A profiler, as the IL of a ReJIT version.</summary>
    ReJit,
}

/// <summary>An exception handling clause of native code (<c>DACEHInfo</c>), with offsets from the start of the code.</summary>
/// <param name="Kind">What the handler is.</param>
/// <param name="TryStart">Where the protected block starts.</param>
/// <param name="TryEnd">Where it ends, exclusive.</param>
/// <param name="HandlerStart">Where the handler starts.</param>
/// <param name="HandlerEnd">Where it ends, exclusive.</param>
/// <param name="Duplicate">Whether the clause copies another one for a handler compiled apart (runtimes before .NET 9).</param>
/// <param name="FilterStart">Where a filter starts; null for other kinds.</param>
/// <param name="CatchAll">Whether a typed handler catches every exception (<c>catch (object)</c>).</param>
/// <param name="Module">The module whose token <paramref name="CatchToken"/> names the caught type; 0 when <paramref name="CatchMethodTable"/> does.</param>
/// <param name="CatchMethodTable">The method table of the caught type, when the runtime cached it.</param>
/// <param name="CatchToken">The metadata token of the caught type in <paramref name="Module"/>.</param>
internal sealed record DacExceptionClause(
    DacClauseKind Kind, ulong TryStart, ulong TryEnd, ulong HandlerStart, ulong HandlerEnd, bool Duplicate, ulong? FilterStart, bool CatchAll, ulong Module, ulong CatchMethodTable, int CatchToken);

/// <summary>The library's kinds of exception handling clause (<c>EHClauseType</c>).</summary>
internal enum DacClauseKind
{
    Fault = 0,
    Finally = 1,
    Filter = 2,
    Typed = 3,
    Unknown = 4,
}

internal static class DacCodeTiers
{
    /// <summary>The tier as reports name it; null for one this version does not know, which reports cannot write.</summary>
    public static CodeTier? Reported(this DacCodeTier tier) => tier switch
    {
        DacCodeTier.Untiered => CodeTier.Untiered,
        DacCodeTier.MinOptJitted => CodeTier.MinOpts,
        DacCodeTier.Optimized => CodeTier.Optimized,
        DacCodeTier.QuickJitted => CodeTier.QuickJitted,
        DacCodeTier.QuickJittedInstrumented => CodeTier.QuickJittedInstrumented,
        DacCodeTier.OptimizedTier1 => CodeTier.Tier1,
        DacCodeTier.OptimizedTier1Instrumented => CodeTier.Tier1Instrumented,
        DacCodeTier.OptimizedTier1Osr => CodeTier.Tier1Osr,
        DacCodeTier.ReadyToRun => CodeTier.ReadyToRun,
        _ => null,
    };
}

/// <summary>An entry of the library's map from native code to IL (<c>CLRDATA_IL_ADDRESS_MAP</c>).</summary>
/// <param name="Offset">The IL offset, or one of the runtime's marks.</param>
/// <param name="Start">Where its code starts.</param>
/// <param name="End">Where its code ends; no end for the last entry, which then has the start of the method's code.</param>
/// <param name="Source">What the JIT compiler recorded of the place.</param>
[StructLayout(LayoutKind.Sequential)]
internal readonly record struct DacILAddress(int Offset, ulong Start, ulong End, uint Source);

/// <summary>Which code manager of the runtime made native code (<c>JITTypes</c>).</summary>
internal enum DacJitKind
{
    Unknown = 0,
    Jit = 1,
    Precompiled = 2,
    Interpreter = 3,
}

/// <summary>The library's kinds of value (<c>CLRDATA_VALUE_*</c>).</summary>
[Flags]
internal enum DacValueFlags : uint
{
    Primitive = 0x1,
    ValueType = 0x2,
    String = 0x4,
    Array = 0x8,
    Reference = 0x10,
    Pointer = 0x20,
    Enum = 0x40,
}

/// <summary>The runtime's tiers of native code (<c>DacpTieredVersionData::OptimizationTier</c>), and <see cref="NotRead"/>.</summary>
internal enum DacCodeTier
{
    /// <summary>The library could not say: an older runtime, or code it no longer lists.</summary>
    NotRead = -1,

    /// <summary>The method is not compiled in tiers: tiered compilation is off, its module was built for debugging, or the method asks to be optimized at once.</summary>
    Untiered = 0,
    MinOptJitted = 1,
    Optimized = 2,
    QuickJitted = 3,
    OptimizedTier1 = 4,
    ReadyToRun = 5,
    OptimizedTier1Osr = 6,
    QuickJittedInstrumented = 7,
    OptimizedTier1Instrumented = 8,
}
