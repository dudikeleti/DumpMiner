// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Buffers.Binary;
using System.Reflection;
using System.Reflection.Metadata;
using System.Runtime.InteropServices;
using DumpMiner.Analysis;
using DumpMiner.Dumps;
using DumpMiner.Modules;
using Microsoft.Diagnostics.Runtime;

namespace DumpMiner.Reproduce;

/// <summary>
/// Reads from a dump what a rerun of its exception's frames needs: each program frame's arguments as the runtime's data
/// access library reads them, and the objects and static fields of the program's classes they reach.
/// </summary>
internal sealed class FrameStateReader
{
    /// <summary>At most this many objects are read; the rest are rebuilt as null, with a note.</summary>
    internal const int MaxObjects = 200_000;

    /// <summary>At most this many objects are candidates for one argument the dump does not hold.</summary>
    internal const int MaxCandidates = 8;

    // A class with more objects than this on the heap gives none as candidates: too many to try.
    private const int MaxHeapCandidates = 20;
    private const ulong MaxStackScanBytes = 1 << 20;

    private readonly DumpSession _session;
    private readonly ClrRuntime _runtime;
    private readonly ClrHeap _heap;
    private readonly IDataReader _memory;
    private readonly string _runtimeDirectory;
    private readonly string? _sharedFrameworks;
    private readonly Dictionary<ulong, StateObject?> _objects = [];
    private readonly Queue<ulong> _pending = new();
    private readonly List<string> _notes = [];
    private readonly Dictionary<ulong, bool> _debuggable = [];
    private readonly List<(int Frame, int Argument, string Declared)> _heapSearches = [];
    private bool _truncated;

    private FrameStateReader(DumpSession session, ClrRuntime runtime)
    {
        _session = session;
        _runtime = runtime;
        _heap = runtime.Heap;
        _memory = session.Target.DataReader;
        _runtimeDirectory = Path.GetDirectoryName(runtime.ClrInfo.ModuleInfo.FileName) ?? string.Empty;
        // <root>/shared/Microsoft.NETCore.App/<version>: other shared frameworks, such as ASP.NET Core's, sit beside it.
        _sharedFrameworks = Path.GetFileName(Path.GetDirectoryName(Path.GetDirectoryName(_runtimeDirectory))) == "shared"
            ? Path.GetDirectoryName(Path.GetDirectoryName(_runtimeDirectory))
            : null;
    }

    /// <summary>What was read.</summary>
    internal sealed record Result(
        ClrThread Thread,
        ClrException Exception,
        FrameState State,
        IReadOnlyList<ReadFrame> Frames,
        IReadOnlyList<ProgramAssembly> Program,
        IReadOnlyList<string> Notes);

    /// <summary>A frame of the program's own code, as the report describes it before it is run.</summary>
    /// <param name="Index">Position in the exception's stack trace.</param>
    /// <param name="Method">The method.</param>
    /// <param name="Module">The simple name of the method's assembly.</param>
    /// <param name="IlOffset">The IL offset the frame stands at.</param>
    /// <param name="Tier">The tier of the frame's code.</param>
    /// <param name="Optimized">Whether that code is optimized.</param>
    /// <param name="Arguments">The arguments; null when the frame is not on the stack or the stack was not walked.</param>
    /// <param name="Walked">Whether the thread's stack was walked, so that a frame without arguments is not on it.</param>
    internal sealed record ReadFrame(int Index, MethodRef Method, string? Module, int? IlOffset, CodeTier? Tier, bool? Optimized, IReadOnlyList<ReproducedArgument>? Arguments, bool Walked);

    /// <summary>The threads that have a managed exception, the crash's own first.</summary>
    internal static IReadOnlyList<ClrThread> ThreadsWithException(DumpSession session, ClrRuntime runtime)
    {
        CrashRecord crash = CrashRecord.Read(session.Summary.Path);
        return [.. runtime.Threads
            .Where(t => t.IsAlive && t.CurrentException is not null)
            .OrderBy(t => crash.Kind is CrashRecordKind.Signal or CrashRecordKind.Exception && t.OSThreadId == crash.OSThreadId ? 0 : 1)
            .ThenBy(t => t.ManagedThreadId)];
    }

    /// <summary>Reads the frames of <paramref name="thread"/>'s exception.</summary>
    /// <param name="session">The open dump.</param>
    /// <param name="thread">A thread with a managed exception.</param>
    /// <param name="programFolder">The folder of the program's build to load, or null for the dump's own build.</param>
    /// <param name="imageFolder">Where to write images of the program's assemblies rebuilt from the dump.</param>
    /// <param name="cancellationToken">Cancels reading.</param>
    internal static Result Read(DumpSession session, ClrThread thread, string? programFolder, string imageFolder, CancellationToken cancellationToken)
    {
        ClrRuntime runtime = session.Runtime ?? throw new InvalidOperationException("No runtime was opened.");
        ClrException exception = thread.CurrentException ?? throw new InvalidOperationException("The thread has no exception.");
        return new FrameStateReader(session, runtime).Read(thread, exception, programFolder, imageFolder, cancellationToken);
    }

    private Result Read(ClrThread thread, ClrException exception, string? programFolder, string imageFolder, CancellationToken cancellationToken)
    {
        DacProcess? dac = _session.Dac;
        IReadOnlyList<DacFrame>? walk = dac?.Frames(thread.OSThreadId);
        if (dac is null)
        {
            _notes.Add($"The runtime's data access library could not be made again, so no arguments were read: {_session.DacFailure}");
        }
        else if (walk is null)
        {
            _notes.Add("The runtime's data access library could not walk the thread's stack, so no arguments were read. Arguments are read from x64 dumps only.");
        }

        ClrStackFrame[] trace = [.. exception.StackTrace];
        List<StateFrame> frames = [];
        List<ReadFrame> program = [];
        for (int i = 0; i < trace.Length; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            ClrStackFrame frame = trace[i];
            if (frame.Method is not { } method)
            {
                frames.Add(new StateFrame { Type = "?", Method = frame.FrameName ?? "?" });
                continue;
            }

            bool isProgram = !IsFramework(method.Type?.Module);
            // A caller's frame stands at the instruction after its call, which can belong to the next statement.
            int? ilOffset = dac?.IlOffset(i == 0 ? frame.InstructionPointer : frame.InstructionPointer - 1) is >= 0 and var offset ? offset : null;
            IReadOnlyList<StateArgument>? arguments = null;
            CodeTier? tier = null;
            bool? optimized = null;
            if (isProgram)
            {
                DacFrame? live = walk?.FirstOrDefault(f => f.StackPointer == frame.StackPointer && f.Arguments is not null);
                arguments = live is null ? null : Arguments(method, live, walk!, i);
                (tier, optimized) = Tier(dac, method, frame.InstructionPointer);
                program.Add(new ReadFrame(
                    i,
                    ClrMapping.Method(method),
                    method.Type?.Module is { } owner ? DumpAssemblies.NameOf(owner) : null,
                    ilOffset,
                    tier,
                    optimized,
                    Arguments: null,
                    walk is not null));
            }

            frames.Add(new StateFrame
            {
                Type = method.Type?.Name ?? "?",
                Method = method.Name ?? "?",
                Module = method.Type?.Module?.Name is { } module ? Path.GetFileName(module) : null,
                Token = (int)method.MetadataToken,
                IsStatic = (method.Attributes & MethodAttributes.Static) != 0,
                IsProgram = isProgram,
                IlOffset = ilOffset,
                Unoptimized = optimized == false,
                Arguments = arguments,
            });
        }

        FindHeapCandidates(frames, cancellationToken);
        for (int i = 0; i < program.Count; i++)
        {
            program[i] = program[i] with
            {
                Arguments = frames[program[i].Index].Arguments?
                    .Select(a => new ReproducedArgument { Name = a.Name, Available = a.Available, Candidates = a.Available ? null : a.Candidates?.Count })
                    .ToList(),
            };
        }

        List<StateStatic> statics = Statics(cancellationToken);
        while (_pending.TryDequeue(out ulong address))
        {
            cancellationToken.ThrowIfCancellationRequested();
            _objects[address] = Capture(address);
        }

        if (_truncated)
        {
            _notes.Add($"The arguments and static fields reach more than {MaxObjects} objects; those past the limit are rebuilt as null.");
        }

        (List<StateAssembly> assemblies, List<ProgramAssembly> sources, List<string> missing) = Assemblies(programFolder, imageFolder);
        var state = new FrameState
        {
            ExceptionType = exception.Type?.Name ?? "?",
            ExceptionMessage = exception.Message,
            DumpRuntime = _session.Summary.Runtimes.FirstOrDefault(r => r.RuntimeModulePath == _runtime.ClrInfo.ModuleInfo.FileName)?.Version,
            Frames = frames,
            Objects = _objects.Where(o => o.Value is not null).ToDictionary(o => StateValue.Hex(o.Key), o => o.Value!),
            Statics = statics,
            Assemblies = assemblies,
            Missing = missing,
        };
        return new Result(thread, exception, state, program, sources, _notes);
    }

    // The runtime's tier names the code. A method that is not tiered runs optimized code, as with tiered compilation off
    // or a method that asks to be optimized at once, unless its module was built for debugging.
    private (CodeTier? Tier, bool? Optimized) Tier(DacProcess? dac, ClrMethod method, ulong instruction)
    {
        if (dac?.CodeOf(instruction) is not { Tier: not DacCodeTier.NotRead and var tier })
        {
            return (null, null);
        }

        CodeTier code = tier switch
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
            _ => CodeTier.Unknown,
        };
        bool? optimized = code switch
        {
            CodeTier.QuickJitted or CodeTier.QuickJittedInstrumented or CodeTier.MinOpts => false,
            CodeTier.Optimized or CodeTier.Tier1 or CodeTier.Tier1Instrumented or CodeTier.Tier1Osr or CodeTier.ReadyToRun => true,
            CodeTier.Untiered => !BuiltForDebugging(method.Type?.Module),
            _ => null,
        };
        return (code, optimized);
    }

    // A module whose assembly carries DebuggableAttribute with DisableOptimizations runs unoptimized code, as a Debug build does.
    private bool BuiltForDebugging(ClrModule? module)
    {
        if (module is null)
        {
            return false;
        }

        if (_debuggable.TryGetValue(module.Address, out bool known))
        {
            return known;
        }

        bool disabled = false;
        if (new ModuleSources(_session, module).Metadata() is { Provider: var provider })
        {
            using (provider)
            {
                MetadataReader reader = provider.GetMetadataReader();
                foreach (CustomAttributeHandle handle in reader.IsAssembly ? reader.GetAssemblyDefinition().GetCustomAttributes() : [])
                {
                    CustomAttribute attribute = reader.GetCustomAttribute(handle);
                    if (attribute.Constructor.Kind == HandleKind.MemberReference
                        && reader.GetMemberReference((MemberReferenceHandle)attribute.Constructor).Parent is { Kind: HandleKind.TypeReference } parent
                        && reader.GetTypeReference((TypeReferenceHandle)parent) is var type
                        && reader.StringComparer.Equals(type.Namespace, "System.Diagnostics")
                        && reader.StringComparer.Equals(type.Name, "DebuggableAttribute"))
                    {
                        // A prolog, then the constructor's arguments: (DebuggingModes) or (bool tracking, bool optimizerDisabled).
                        BlobReader blob = reader.GetBlobReader(attribute.Value);
                        blob.ReadUInt16();
                        if (blob.Length >= 8)
                        {
                            disabled = (blob.ReadInt32() & DisableOptimizations) != 0;
                        }
                        else if (blob.Length >= 6)
                        {
                            blob.ReadBoolean();
                            disabled = blob.ReadBoolean();
                        }
                    }
                }
            }
        }

        _debuggable[module.Address] = disabled;
        return disabled;
    }

    private const int DisableOptimizations = 0x100;

    private List<StateArgument> Arguments(ClrMethod method, DacFrame frame, IReadOnlyList<DacFrame> walk, int frameIndex)
    {
        bool isStatic = (method.Attributes & MethodAttributes.Static) != 0;
        string[] parameterTypes = ParameterTypes(method.Signature ?? string.Empty);
        List<StateArgument> arguments = [];
        List<ulong>? stack = null;
        for (int i = 0; i < frame.Arguments!.Count; i++)
        {
            DacArgument argument = frame.Arguments[i];
            int parameter = isStatic ? i : i - 1;
            string? declared = parameter < 0 ? method.Type?.Name : parameter < parameterTypes.Length ? parameterTypes[parameter] : null;
            if (argument.Bytes is { } bytes)
            {
                arguments.Add(new StateArgument(argument.Name, Available: true, Value(argument, bytes, declared, isThisOfStruct: parameter < 0 && method.Type is { IsValueType: true })));
                continue;
            }

            // Optimized code keeps an argument only while it needs it, but its value often stays where the frame or the
            // methods it called left it: in a stack slot, or in a register a callee saved on the stack.
            List<string>? candidates = null;
            if (declared is not null && FindType(declared) is { IsObjectReference: true } && !(parameter < 0 && method.Type is { IsValueType: true }))
            {
                stack ??= StackObjects(frame, walk);
                candidates = [.. stack.Where(a => _heap.GetObject(a).Type is { } type && IsA(type, declared)).Take(MaxCandidates).Select(StateValue.Hex)];
                if (candidates.Count == 0 && declared is not ("System.String" or "System.Object") && !declared.EndsWith("[]", StringComparison.Ordinal))
                {
                    _heapSearches.Add((frameIndex, i, declared));
                }

                foreach (string candidate in candidates)
                {
                    Reference(ulong.Parse(candidate.AsSpan(2), System.Globalization.NumberStyles.HexNumber, System.Globalization.CultureInfo.InvariantCulture));
                }
            }

            arguments.Add(new StateArgument(argument.Name, Available: false, Value: null, candidates));
        }

        return arguments;
    }

    // The objects that 8-byte slots of the stack refer to, from the innermost frame up to the frame's caller, nearest first.
    private List<ulong> StackObjects(DacFrame frame, IReadOnlyList<DacFrame> walk)
    {
        ulong low = walk.Where(f => f.StackPointer != 0).Select(f => f.StackPointer).DefaultIfEmpty(frame.StackPointer).Min();
        ulong high = walk.Where(f => f.StackPointer > frame.StackPointer).Select(f => f.StackPointer).DefaultIfEmpty(frame.StackPointer + 0x1000).Min();
        high = Math.Min(high, low + MaxStackScanBytes);
        List<ulong> found = [];
        HashSet<ulong> seen = [];
        byte[] buffer = new byte[(int)(high - low)];
        int read = _memory.Read(low, buffer);
        // From the frame's own slots down to the innermost, then up to its caller: the nearest first.
        IEnumerable<int> offsets = Enumerable.Range(0, Math.Max(read, 0) / 8).Select(k => k * 8)
            .OrderBy(o => low + (ulong)o >= frame.StackPointer ? 0 : 1)
            .ThenBy(o => low + (ulong)o >= frame.StackPointer ? (long)o : -(long)o);
        foreach (int offset in offsets)
        {
            ulong value = BinaryPrimitives.ReadUInt64LittleEndian(buffer.AsSpan(offset, 8));
            if (value != 0 && seen.Add(value) && _heap.GetObject(value) is { IsValid: true })
            {
                found.Add(value);
            }
        }

        return found;
    }

    // Objects of a class that only a few objects on the heap have, for the arguments no stack slot names.
    private void FindHeapCandidates(List<StateFrame> frames, CancellationToken cancellationToken)
    {
        if (_heapSearches.Count == 0)
        {
            return;
        }

        Dictionary<string, List<ulong>> byClass = _heapSearches.Select(s => s.Declared).Distinct(StringComparer.Ordinal).ToDictionary(n => n, _ => new List<ulong>(), StringComparer.Ordinal);
        foreach (ClrObject obj in _heap.EnumerateObjects())
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (obj.Type is not { IsString: false, IsArray: false } type)
            {
                continue;
            }

            foreach ((string declared, List<ulong> found) in byClass)
            {
                if (found.Count <= MaxHeapCandidates && IsA(type, declared))
                {
                    found.Add(obj.Address);
                }
            }
        }

        foreach ((int frame, int argument, string declared) in _heapSearches)
        {
            if (byClass[declared] is not { Count: > 0 and <= MaxHeapCandidates } found || frames[frame].Arguments is not { } arguments)
            {
                continue;
            }

            List<StateArgument> updated = [.. arguments];
            updated[argument] = updated[argument] with { Candidates = [.. found.Select(a => Reference(a)!.Ref!)] };
            frames[frame] = frames[frame] with { Arguments = updated };
        }
    }

    private static bool IsA(ClrType type, string declared)
    {
        for (ClrType? t = type; t is not null; t = t.BaseType)
        {
            if (t.Name == declared)
            {
                return true;
            }
        }

        return type.EnumerateInterfaces().Any(i => i.Name == declared);
    }

    private StateValue? Value(DacArgument argument, byte[] bytes, string? declared, bool isThisOfStruct)
    {
        if (isThisOfStruct)
        {
            // The this of a struct's method is a reference to where the struct lives.
            return bytes.Length == 8 && declared is not null && FindType(declared) is { } type
                ? Struct(ClrValueType.FromAddress(BinaryPrimitives.ReadUInt64LittleEndian(bytes), type))
                : new StateValue { Unreadable = "the struct this refers to could not be read" };
        }

        if ((argument.Flags & (DacValueFlags.Reference | DacValueFlags.String | DacValueFlags.Array)) != 0)
        {
            return bytes.Length == 8 ? Reference(BinaryPrimitives.ReadUInt64LittleEndian(bytes)) : new StateValue { Unreadable = "a reference of an unexpected size" };
        }

        if ((argument.Flags & DacValueFlags.ValueType) != 0 && (argument.Flags & (DacValueFlags.Primitive | DacValueFlags.Enum)) == 0)
        {
            // The library reads a struct's first word only; the whole struct lives at its home on the stack.
            return argument.Home is { } home && declared is not null && FindType(declared) is { } type
                ? Struct(ClrValueType.FromAddress(home, type))
                : new StateValue { Unreadable = "the struct's home on the stack is not known" };
        }

        if ((argument.Flags & DacValueFlags.Pointer) != 0)
        {
            return new StateValue { Unreadable = "a pointer or a reference to a variable" };
        }

        return new StateValue { Bits = Bits(bytes) };
    }

    private ClrType? FindType(string name) =>
        _runtime.EnumerateModules().Select(m => m.GetTypeByName(name)).FirstOrDefault(t => t is not null);

    // The parameter types of a signature such as Shop.Prices.Total(Shop.Money, Int32), as the runtime names them.
    internal static string[] ParameterTypes(string signature)
    {
        int open = signature.IndexOf('(');
        int close = signature.LastIndexOf(')');
        if (open < 0 || close <= open + 1)
        {
            return [];
        }

        List<string> parts = [];
        int depth = 0;
        int start = open + 1;
        for (int i = start; i < close; i++)
        {
            switch (signature[i])
            {
                case '<' or '[':
                    depth++;
                    break;
                case '>' or ']':
                    depth--;
                    break;
                case ',' when depth == 0:
                    parts.Add(signature[start..i].Trim());
                    start = i + 1;
                    break;
            }
        }

        parts.Add(signature[start..close].Trim());
        return [.. parts];
    }

    private List<StateStatic> Statics(CancellationToken cancellationToken)
    {
        List<StateStatic> statics = [];
        if (_runtime.AppDomains.FirstOrDefault() is not { } domain)
        {
            return statics;
        }

        foreach (ClrModule module in _runtime.EnumerateModules().Where(m => !m.IsDynamic && !IsFramework(m)))
        {
            foreach ((ulong methodTable, int _) in module.EnumerateTypeDefToMethodTableMap())
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (_runtime.GetTypeByMethodTable(methodTable) is not { Name: { } typeName } type)
                {
                    continue;
                }

                foreach (ClrStaticField field in type.StaticFields)
                {
                    if (field.Name is not { } name || !field.IsInitialized(domain))
                    {
                        continue;
                    }

                    StateValue? value;
                    try
                    {
                        value = field.IsObjectReference ? Reference(field.ReadObject(domain).Address)
                            : field.IsPrimitive ? new StateValue { Bits = Bits(Read(field.GetAddress(domain), field.Size)) }
                            : field.IsValueType ? Struct(field.ReadStruct(domain))
                            : null;
                    }
                    catch (Exception ex) when (ex is InvalidOperationException or ArgumentException or IOException)
                    {
                        value = new StateValue { Unreadable = ex.Message };
                    }

                    statics.Add(new StateStatic(typeName, name, value));
                }
            }
        }

        return statics;
    }

    private StateValue? Reference(ulong address)
    {
        if (address == 0)
        {
            return null;
        }

        if (!_objects.ContainsKey(address))
        {
            if (_objects.Count >= MaxObjects)
            {
                _truncated = true;
                return null;
            }

            _objects[address] = null;
            _pending.Enqueue(address);
        }

        return StateValue.Reference(address);
    }

    private StateObject? Capture(ulong address)
    {
        ClrObject obj = _heap.GetObject(address);
        if (!obj.IsValid || obj.Type is not { Name: { } typeName } type)
        {
            return null;
        }

        if (type.IsString)
        {
            return new StateObject { Type = typeName, Text = obj.AsString(int.MaxValue) };
        }

        if (typeName == "System.RuntimeType")
        {
            return new StateObject { Type = typeName, TypeOf = _runtime.GetTypeByMethodTable(obj.ReadField<ulong>("m_handle"))?.Name };
        }

        if (Derives(type, "System.Runtime.InteropServices.SafeHandle"))
        {
            // A handle of the dumped process names nothing, or something else, in the rerun's.
            return new StateObject { Type = typeName, Unsupported = "an operating system handle of the dumped process" };
        }

        if (type.IsArray)
        {
            return Array(obj, type, typeName);
        }

        StateMethod? calls = null;
        if (Derives(type, "System.MulticastDelegate"))
        {
            // An instance delegate calls _methodPtr with _target; a static one calls a thunk in _methodPtr, and names
            // the method in _methodPtrAux.
            ulong aux = obj.ReadField<ulong>("_methodPtrAux");
            ClrMethod? method = (aux != 0 ? _runtime.GetMethodByInstructionPointer(aux) : null) ?? _runtime.GetMethodByInstructionPointer(obj.ReadField<ulong>("_methodPtr"));
            calls = method is { Type.Name: { } owner, Name: { } name }
                ? new StateMethod(owner, name, (int)method.MetadataToken, (method.Attributes & MethodAttributes.Static) != 0)
                : null;
            if (calls is null)
            {
                _notes.Add($"A delegate of class {typeName} calls a method the dump does not name; it is rebuilt as null.");
            }
        }

        return new StateObject
        {
            Type = typeName,
            Calls = calls,
            Fields = Fields(type, f => f.IsObjectReference ? Reference(obj.ReadObjectField(f.Name!).Address)
                : f.IsValueType && !f.IsPrimitive ? Struct(obj.ReadValueTypeField(f.Name!))
                : new StateValue { Bits = Bits(Read(obj.Address + (ulong)_memory.PointerSize + (ulong)f.Offset, f.Size)) }),
        };
    }

    private StateObject Array(ClrObject obj, ClrType type, string typeName)
    {
        ClrArray array = obj.AsArray();
        if (array.Rank != 1 || type.ComponentType is not { } element)
        {
            return new StateObject { Type = typeName, Unsupported = "an array of more than one dimension, or of an unknown element type" };
        }

        // The size of a primitive element is the array's component size, not the size of the element's boxed class.
        ulong first = array.Address + (ulong)(2 * _memory.PointerSize);
        var elements = new StateValue?[array.Length];
        for (int i = 0; i < elements.Length; i++)
        {
            elements[i] = element.IsObjectReference ? Reference(array.GetObjectValue(i).Address)
                : element.IsPrimitive || element.IsEnum ? new StateValue { Bits = Bits(Read(first + (ulong)i * (ulong)type.ComponentSize, type.ComponentSize)) }
                : element.IsValueType ? Struct(array.GetStructValue(i))
                : null;
        }

        return new StateObject { Type = typeName, Length = array.Length, Elements = elements };
    }

    private StateValue? Struct(ClrValueType value)
    {
        if (!value.IsValid || value.Type is not { Name: { } typeName } type)
        {
            return new StateValue { Unreadable = "the struct could not be read" };
        }

        return new StateValue
        {
            Struct = typeName,
            Fields = Fields(type, f => f.IsObjectReference ? Reference(value.ReadObjectField(f.Name!).Address)
                : f.IsValueType && !f.IsPrimitive ? Struct(value.ReadValueTypeField(f.Name!))
                : new StateValue { Bits = Bits(Read(value.Address + (ulong)f.Offset, f.Size)) }),
        };
    }

    // A field a base class declares under the same name as a derived class's is keyed with its class.
    private static Dictionary<string, StateValue?> Fields(ClrType type, Func<ClrInstanceField, StateValue?> read)
    {
        Dictionary<string, StateValue?> fields = [];
        foreach (ClrInstanceField field in type.Fields)
        {
            if (field.Name is not { } name)
            {
                continue;
            }

            string key = fields.ContainsKey(name) ? $"{field.ContainingType?.Name}::{name}" : name;
            try
            {
                fields[key] = read(field);
            }
            catch (Exception ex) when (ex is InvalidOperationException or ArgumentException or IOException)
            {
                fields[key] = new StateValue { Unreadable = ex.Message };
            }
        }

        return fields;
    }

    private byte[] Read(ulong address, int size)
    {
        byte[] bytes = new byte[Math.Clamp(size, 1, 8)];
        _memory.Read(address, bytes);
        return bytes;
    }

    private static ulong Bits(ReadOnlySpan<byte> bytes)
    {
        Span<byte> padded = stackalloc byte[8];
        bytes[..Math.Min(bytes.Length, 8)].CopyTo(padded);
        return BinaryPrimitives.ReadUInt64LittleEndian(padded);
    }

    private static bool Derives(ClrType type, string baseName)
    {
        for (ClrType? t = type.BaseType; t is not null; t = t.BaseType)
        {
            if (t.Name == baseName)
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// Whether a module belongs to a shared framework, such as the runtime's own libraries or ASP.NET Core's; a
    /// self-contained program carries the runtime's libraries in its own folder.
    /// </summary>
    private bool IsFramework(ClrModule? module)
    {
        if (module?.Name is not { Length: > 0 } path)
        {
            return false;
        }

        if (_sharedFrameworks is not null && path.StartsWith(_sharedFrameworks + Path.DirectorySeparatorChar, StringComparison.Ordinal))
        {
            return true;
        }

        return string.Equals(Path.GetDirectoryName(path), _runtimeDirectory, StringComparison.Ordinal)
            && File.Exists(Path.Combine(RuntimeEnvironment.GetRuntimeDirectory(), Path.GetFileName(path)));
    }

    // The runtime's own libraries come from the rerun's runtime; every other assembly from the program's build.
    private bool IsRuntimeLibrary(ClrModule module) =>
        module.Name is { Length: > 0 } path
        && (string.Equals(Path.GetDirectoryName(path), _runtimeDirectory, StringComparison.Ordinal) && IsFramework(module));

    private (List<StateAssembly> Assemblies, List<ProgramAssembly> Sources, List<string> Missing) Assemblies(string? programFolder, string imageFolder)
    {
        List<StateAssembly> assemblies = [];
        List<ProgramAssembly> sources = [];
        List<string> missing = [];
        foreach (ClrModule module in _runtime.EnumerateModules().Where(m => !m.IsDynamic && !IsRuntimeLibrary(m)).DistinctBy(m => m.ImageBase))
        {
            if (DumpAssemblies.NameOf(module) is not { } name)
            {
                continue;
            }

            if (programFolder is not null)
            {
                string candidate = Path.Combine(programFolder, name + ".dll");
                if (File.Exists(candidate))
                {
                    sources.Add(new ProgramAssembly { Name = name, Source = ProgramAssemblySource.Folder, Path = candidate });
                    continue;
                }
            }

            var found = new ModuleSources(_session, module);
            if (found.File() is { } file)
            {
                assemblies.Add(new StateAssembly(name, file.Path));
                sources.Add(new ProgramAssembly { Name = name, Source = ProgramAssemblySource.File, Path = file.Path });
            }
            else if (found.Image() is { Source: ModuleFileSource.Dump } image)
            {
                Directory.CreateDirectory(imageFolder);
                string path = Path.Combine(imageFolder, PortableFileName.MakeValid(name, "module") + ".dll");
                File.WriteAllBytes(path, image.File);
                assemblies.Add(new StateAssembly(name, path));
                sources.Add(new ProgramAssembly { Name = name, Source = ProgramAssemblySource.Dump });
            }
            else
            {
                missing.Add(name);
                _notes.Add($"The dump's build of assembly {name} was not found: the dump lacks part of its image, and {found.FileNote} Code that needs it is not run; give the folder of that build to run it.");
            }
        }

        return (assemblies, sources, missing);
    }
}
