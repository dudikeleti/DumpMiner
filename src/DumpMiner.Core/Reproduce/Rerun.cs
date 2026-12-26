// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Collections;
using System.Diagnostics;
using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Loader;
using System.Text.Json;
using System.Text.Json.Serialization;
using DumpMiner.Analysis;

namespace DumpMiner.Reproduce;

/// <summary>
/// Runs a frame of a dump's exception again in this process: loads the program's assemblies, rebuilds the objects and
/// static fields the dump holds, and calls the frame's method with its arguments. Meant for a sandboxed process of its
/// own: the program's code runs here, and the state it leaves behind is not undone.
/// </summary>
internal sealed class Rerun
{
    private const BindingFlags Declared = BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly;
    private const int StackBytes = 16 << 20;

    private readonly FrameState _state;
    private readonly ProgramContext _context;
    private readonly TypeNames _types;
    private readonly List<string> _notes = [];
    private readonly HashSet<string> _addresses = [];

    private Rerun(FrameState state, string? programFolder)
    {
        _state = state;
        _context = new ProgramContext(programFolder, state);
        _types = new TypeNames(_context);
    }

    /// <summary>Runs frame <paramref name="frameIndex"/> of <paramref name="state"/> again and says what it did.</summary>
    /// <param name="state">What the dump holds.</param>
    /// <param name="frameIndex">The frame, by position in the exception's stack trace.</param>
    /// <param name="programFolder">A folder of the program's build to load instead of the dump's assemblies, such as a fixed build.</param>
    /// <param name="timeLimit">How long the method may run.</param>
    /// <param name="choice">
    /// For each argument the dump does not hold, in order, which of its candidate objects to pass; null to run only a frame
    /// whose arguments the dump holds.
    /// </param>
    public static RerunAttempt Run(FrameState state, int frameIndex, string? programFolder, TimeSpan timeLimit, IReadOnlyList<int>? choice = null)
    {
        var rerun = new Rerun(state, programFolder);
        try
        {
            return rerun.Run(frameIndex, programFolder, timeLimit, choice);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            return rerun.Attempt(AttemptOutcome.SetupFailed, $"The rerun could not be set up{ProgramText.Failure(ex)}");
        }
    }

    private RerunAttempt Run(int frameIndex, string? programFolder, TimeSpan timeLimit, IReadOnlyList<int>? choice)
    {
        StateFrame frame = _state.Frames[frameIndex];
        if (frame.Arguments is not { } held)
        {
            return Attempt(AttemptOutcome.SetupFailed, "The frame is not on the thread's stack.");
        }

        List<StateArgument> arguments = [];
        int guessed = 0;
        foreach (StateArgument argument in held)
        {
            if (argument.Available)
            {
                arguments.Add(argument);
                continue;
            }

            if (choice is null || guessed >= choice.Count || argument.Candidates is not { } candidates || choice[guessed] < 0 || choice[guessed] >= candidates.Count)
            {
                return Attempt(AttemptOutcome.ArgumentsUnavailable, $"Argument {Named(argument.Name)} could not be read from the dump.");
            }

            arguments.Add(argument with { Available = true, Value = new StateValue { Ref = candidates[choice[guessed++]] } });
        }

        if (programFolder is null && frame.Module is { } module && _state.Missing.Contains(Path.GetFileNameWithoutExtension(module), StringComparer.OrdinalIgnoreCase))
        {
            return Attempt(AttemptOutcome.SetupFailed, $"The dump's build of {module} was not found on this machine, and the dump lacks part of its image; give the folder of that build to run the frame.");
        }

        Type declaring = _types.Resolve(frame.Type) ?? throw new InvalidOperationException($"Class {frame.Type} was not found in the program's assemblies.");
        MethodBase method = Method(declaring, frame, arguments.Count);
        ParameterInfo[] parameters = method.GetParameters();
        int offset = method.IsStatic ? 0 : 1;
        if (arguments.Count != parameters.Length + offset)
        {
            return Attempt(AttemptOutcome.SetupFailed, $"The dump holds {arguments.Count} arguments; the method takes {parameters.Length + offset}.");
        }

        if (parameters.FirstOrDefault(p => p.ParameterType.IsByRef || p.ParameterType.IsPointer || p.ParameterType.IsByRefLike) is { } unsupported)
        {
            return Attempt(AttemptOutcome.SetupFailed, $"Parameter {unsupported.Name} is passed by reference or is a ref struct, which cannot be rebuilt.");
        }

        Dictionary<string, object?> built = Rebuild();
        SetStatics(built);
        RepairHashedCollections(built.Values);

        object? instance = null;
        object?[] values = new object?[parameters.Length];
        for (int i = 0; i < arguments.Count; i++)
        {
            Type type = i < offset ? method.DeclaringType! : parameters[i - offset].ParameterType;
            object? value = Value(arguments[i].Value, type, built);
            if (i < offset)
            {
                instance = value;
            }
            else
            {
                values[i - offset] = value;
            }
        }

        // A method of a generic class runs on the instantiation the object was made of.
        if (method.DeclaringType is { IsGenericTypeDefinition: true } && instance is not null)
        {
            method = MethodBase.GetMethodFromHandle(method.MethodHandle, instance.GetType().TypeHandle)!;
        }

        return Invoke(method, instance, values, timeLimit);
    }

    private static string Named(string name) => name.Length == 0 ? "(unnamed)" : name;

    private static MethodBase Method(Type declaring, StateFrame frame, int argumentCount)
    {
        MethodBase[] candidates = [.. declaring.GetMembers(Declared).OfType<MethodBase>()
            .Where(m => m.Name == frame.Method && m.GetParameters().Length + (m.IsStatic ? 0 : 1) == argumentCount)];
        if (candidates.Length == 1)
        {
            return candidates[0];
        }

        // Overloads with as many parameters: the token tells them apart in the dump's build.
        return candidates.FirstOrDefault(m => m.MetadataToken == frame.Token)
            ?? throw new InvalidOperationException($"Method {frame.Type}.{frame.Method} with {argumentCount} arguments was not found.");
    }

    private RerunAttempt Invoke(MethodBase method, object? instance, object?[] values, TimeSpan timeLimit)
    {
        Exception? thrown = null;
        var thread = new Thread(
            () =>
            {
                try
                {
                    method.Invoke(instance, BindingFlags.DoNotWrapExceptions, binder: null, values, culture: null);
                }
                catch (Exception ex)
                {
                    thrown = ex;
                }
            },
            StackBytes)
        {
            IsBackground = true,
            Name = "Rerun",
        };
        thread.Start();
        if (!thread.Join(timeLimit))
        {
            return Attempt(AttemptOutcome.TimedOut, $"The method ran longer than {timeLimit.TotalSeconds:0} seconds.");
        }

        if (thrown is null)
        {
            return Attempt(AttemptOutcome.Returned, null);
        }

        List<RerunFrame> frames = [];
        foreach (StackFrame stackFrame in new StackTrace(thrown, fNeedFileInfo: false).GetFrames())
        {
            MethodBase? at = stackFrame.GetMethod();
            frames.Add(new RerunFrame(at?.DeclaringType?.FullName ?? "?", at?.Name ?? "?", stackFrame.GetILOffset()));
            if (at is not null && at.MetadataToken == method.MetadataToken && at.Module == method.Module)
            {
                break;
            }
        }

        // The message as the exception stores it, as the dump holds it: without what Message adds, such as a parameter's name.
        string? message = typeof(Exception).GetField("_message", BindingFlags.Instance | BindingFlags.NonPublic)?.GetValue(thrown) as string;
        return Attempt(AttemptOutcome.Threw, null) with { ExceptionType = thrown.GetType().FullName, ExceptionMessage = message, Frames = frames };
    }

    private RerunAttempt Attempt(AttemptOutcome outcome, string? reason) =>
        new() { Outcome = outcome, Reason = reason, Runtime = Environment.Version.ToString(), Notes = _notes, AddressTypes = [.. _addresses] };

    private Dictionary<string, object?> Rebuild()
    {
        Dictionary<string, object?> built = [];
        foreach ((string address, StateObject o) in _state.Objects)
        {
            built[address] = Allocate(o);
        }

        foreach ((string address, StateObject o) in _state.Objects)
        {
            if (o.Calls is { } calls && _types.Resolve(o.Type) is { } delegateType)
            {
                built[address] = Delegate(delegateType, calls, o, built);
            }
        }

        foreach ((string address, StateObject o) in _state.Objects)
        {
            switch (built[address])
            {
                case null or string or Type or System.Delegate:
                    break;
                case Array array when o.Elements is { } elements:
                    Type element = array.GetType().GetElementType()!;
                    for (int i = 0; i < Math.Min(elements.Count, array.Length); i++)
                    {
                        array.SetValue(Value(elements[i], element, built), i);
                    }

                    break;
                case { } target when o.Fields is { } fields:
                    Fill(target, fields, built);
                    break;
            }
        }

        // The objects are rebuilt from the dump's process: their finalizers would release what that process held.
        foreach (object? value in built.Values)
        {
            if (value is not null and not string and not Type)
            {
#pragma warning disable CA1816 // Not a Dispose: objects made without their constructors must not run their finalizers.
                GC.SuppressFinalize(value);
#pragma warning restore CA1816
            }
        }

        return built;
    }

    private object? Allocate(StateObject o)
    {
        if (o.Text is { } text)
        {
            return text;
        }

        if (o.Type == "System.RuntimeType")
        {
            return o.TypeOf is { } stands ? _types.Resolve(stands) : null;
        }

        if (o.Unsupported is { } why)
        {
            _notes.Add($"An object of class {o.Type} is rebuilt as null: {why}.");
            return null;
        }

        if (_types.Resolve(o.Type) is not { } type)
        {
            _notes.Add($"Class {o.Type} was not found; its objects are rebuilt as null.");
            return null;
        }

        if (typeof(System.Delegate).IsAssignableFrom(type))
        {
            return null;
        }

        return type.IsArray ? Array.CreateInstance(type.GetElementType()!, o.Length ?? 0) : RuntimeHelpers.GetUninitializedObject(type);
    }

    private System.Delegate? Delegate(Type delegateType, StateMethod calls, StateObject o, Dictionary<string, object?> built)
    {
        try
        {
            Type owner = _types.Resolve(calls.Type) ?? throw new InvalidOperationException($"class {calls.Type} was not found");
            MethodInfo method = owner.GetMethods(Declared).FirstOrDefault(m => m.Name == calls.Name && m.MetadataToken == calls.Token)
                ?? owner.GetMethods(Declared).Single(m => m.Name == calls.Name);
            object? target = o.Fields?.GetValueOrDefault("_target") is { Ref: { } address } ? built.GetValueOrDefault(address) : null;
            return method.IsStatic && target is null
                ? System.Delegate.CreateDelegate(delegateType, method)
                : System.Delegate.CreateDelegate(delegateType, target, method);
        }
        catch (Exception ex) when (ex is InvalidOperationException or ArgumentException or MissingMethodException)
        {
            _notes.Add($"A delegate of class {o.Type} is rebuilt as null{ProgramText.Failure(ex)}");
            return null;
        }
    }

    private void Fill(object target, IReadOnlyDictionary<string, StateValue?> fields, Dictionary<string, object?> built)
    {
        foreach ((string name, StateValue? value) in fields)
        {
            if (value?.Unreadable is not null)
            {
                continue;
            }

            if (Field(target.GetType(), name) is not { } field)
            {
                _notes.Add($"Class {target.GetType().FullName} has no field {name} in this build.");
                continue;
            }

            try
            {
                field.SetValue(target, Value(value, field.FieldType, built));
            }
            catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or FieldAccessException)
            {
                _notes.Add($"Field {target.GetType().FullName}.{field.Name} was not set{ProgramText.Failure(ex)}");
            }
        }
    }

    private static FieldInfo? Field(Type type, string key)
    {
        int split = key.IndexOf("::", StringComparison.Ordinal);
        string? owner = split < 0 ? null : TypeNames.Plain(key[..split]);
        string name = split < 0 ? key : key[(split + 2)..];
        for (Type? t = type; t is not null; t = t.BaseType)
        {
            if ((owner is null || TypeNames.Plain(t.FullName ?? t.Name) == owner) && t.GetField(name, Declared) is { IsStatic: false } field)
            {
                return field;
            }
        }

        return null;
    }

    private object? Value(StateValue? value, Type type, Dictionary<string, object?> built)
    {
        if (Nullable.GetUnderlyingType(type) is { } optional)
        {
            // A T? without a value is a null once it is an object, and any other is its value.
            return value is null or { Unreadable: not null } ? null
                : value.Fields?.TryGetValue("hasValue", out StateValue? has) != true ? Value(value, optional, built)
                : has is { Bits: not 0 } ? Value(value.Fields.GetValueOrDefault("value"), optional, built)
                : null;
        }

        if (value is null)
        {
            return type.IsValueType ? RuntimeHelpers.GetUninitializedObject(type) : null;
        }

        if (value.Ref is { } address)
        {
            return built.TryGetValue(address, out object? found) ? found : null;
        }

        if (value.Struct is { } structName)
        {
            Type structType = type.IsValueType ? type : _types.Resolve(structName) ?? throw new InvalidOperationException($"Struct {structName} was not found.");
            object box = RuntimeHelpers.GetUninitializedObject(structType);
            if (value.Fields is { } fields)
            {
                Fill(box, fields, built);
            }

            return box;
        }

        if (value.Unreadable is not null)
        {
            return type.IsValueType ? RuntimeHelpers.GetUninitializedObject(type) : null;
        }

        return Primitive(value.Bits, type);
    }

    private object? Primitive(ulong bits, Type type)
    {
        Type primitive = type.IsEnum ? Enum.GetUnderlyingType(type) : type;
        object? number = Type.GetTypeCode(primitive) switch
        {
            TypeCode.Boolean => (byte)bits != 0,
            TypeCode.Char => (char)bits,
            TypeCode.SByte => (sbyte)bits,
            TypeCode.Byte => (byte)bits,
            TypeCode.Int16 => (short)bits,
            TypeCode.UInt16 => (ushort)bits,
            TypeCode.Int32 => (int)bits,
            TypeCode.UInt32 => (uint)bits,
            TypeCode.Int64 => (long)bits,
            TypeCode.UInt64 => bits,
            TypeCode.Single => BitConverter.Int32BitsToSingle((int)bits),
            TypeCode.Double => BitConverter.Int64BitsToDouble((long)bits),
            _ => null,
        };
        if (number is null)
        {
            // Native integers and pointers are addresses in the dumped process, which mean nothing in this one.
            if (bits != 0)
            {
                _addresses.Add(type.Name);
            }

            return type.IsValueType ? RuntimeHelpers.GetUninitializedObject(primitive) : null;
        }

        return type.IsEnum ? Enum.ToObject(type, number) : number;
    }

    private void SetStatics(Dictionary<string, object?> built)
    {
        foreach (StateStatic s in _state.Statics)
        {
            // Compiler-made classes such as <>c hold cached lambdas, which the program makes again when it needs them.
            if (s.Type.Contains("<>", StringComparison.Ordinal) || s.Value?.Unreadable is not null)
            {
                continue;
            }

            if (_types.Resolve(s.Type)?.GetField(s.Field, BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly) is not { } field)
            {
                _notes.Add($"Static field {s.Type}.{s.Field} is not in this build.");
                continue;
            }

            try
            {
                object? value = Value(s.Value, field.FieldType, built);
                if (field.IsInitOnly || field.IsLiteral)
                {
                    StoreReadOnly(field, value);
                }
                else
                {
                    field.SetValue(null, value);
                }
            }
            catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or FieldAccessException or TargetInvocationException or TypeInitializationException)
            {
                _notes.Add($"Static field {s.Type}.{s.Field} was not set{ProgramText.Failure(ex.InnerException ?? ex)}");
            }
        }
    }

    // Reflection refuses to set a static readonly field once its class is initialized; IL may still store it.
    private static void StoreReadOnly(FieldInfo field, object? value)
    {
        if (field.IsLiteral)
        {
            return;
        }

        var store = new DynamicMethod("Store", returnType: null, [typeof(object)], field.Module, skipVisibility: true);
        ILGenerator il = store.GetILGenerator();
        il.Emit(OpCodes.Ldarg_0);
        il.Emit(field.FieldType.IsValueType ? OpCodes.Unbox_Any : OpCodes.Castclass, field.FieldType);
        il.Emit(OpCodes.Stsfld, field);
        il.Emit(OpCodes.Ret);
        store.Invoke(null, [value]);
    }

    /// <summary>
    /// A dictionary or set rebuilt from the dump keeps its keys where the dumped process's hash codes put them; keys
    /// whose hash codes differ per process, as strings' do, are then not found. Every key is looked up, and a collection
    /// that does not find all of them is filled again.
    /// </summary>
    private void RepairHashedCollections(IEnumerable<object?> objects)
    {
        foreach (object? o in objects)
        {
            if (o?.GetType() is not { IsGenericType: true } type)
            {
                continue;
            }

            Type definition = type.GetGenericTypeDefinition();
            bool dictionary = definition == typeof(Dictionary<,>);
            if ((!dictionary && definition != typeof(HashSet<>)) || FindsEveryKey(o, type, dictionary))
            {
                continue;
            }

            try
            {
                if (dictionary)
                {
                    var map = (IDictionary)o;
                    List<DictionaryEntry> entries = [];
                    for (IDictionaryEnumerator e = map.GetEnumerator(); e.MoveNext();)
                    {
                        entries.Add(e.Entry);
                    }

                    map.Clear();
                    foreach (DictionaryEntry entry in entries)
                    {
                        map.Add(entry.Key, entry.Value);
                    }
                }
                else
                {
                    List<object?> items = [.. ((IEnumerable)o).Cast<object?>()];
                    type.GetMethod("Clear")!.Invoke(o, null);
                    MethodInfo add = type.GetMethod("Add")!;
                    foreach (object? item in items)
                    {
                        add.Invoke(o, [item]);
                    }
                }
            }
            catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or TargetInvocationException)
            {
                _notes.Add($"A {TypeNames.Plain(type.FullName ?? type.Name)} rebuilt from the dump could not be filled again{ProgramText.Failure(ex.InnerException ?? ex)}");
            }
        }
    }

    private static bool FindsEveryKey(object collection, Type type, bool dictionary)
    {
        try
        {
            IEnumerable keys = dictionary ? ((IDictionary)collection).Keys : (IEnumerable)collection;
            MethodInfo contains = type.GetMethod(dictionary ? "ContainsKey" : "Contains")!;
            return keys.Cast<object>().All(k => (bool)contains.Invoke(collection, [k])!);
        }
        catch (Exception ex) when (ex is InvalidOperationException or TargetInvocationException or ArgumentException)
        {
            return false;
        }
    }

    /// <summary>
    /// Loads the program's assemblies apart from DumpMiner's own: from the folder given, else from the files the state
    /// names. The runtime's own libraries come from this process's runtime.
    /// </summary>
    private sealed class ProgramContext : AssemblyLoadContext
    {
        private readonly string? _programFolder;
        private readonly Dictionary<string, string> _files = new(StringComparer.OrdinalIgnoreCase);
        private readonly HashSet<string> _missing;
        private readonly List<string> _folders;

        public ProgramContext(string? programFolder, FrameState state)
            : base("program")
        {
            _programFolder = programFolder is null ? null : Path.GetFullPath(programFolder);
            foreach (StateAssembly assembly in state.Assemblies)
            {
                _files.TryAdd(assembly.Name, assembly.Path);
            }

            _missing = new HashSet<string>(state.Missing, StringComparer.OrdinalIgnoreCase);
            _folders = [.. state.Assemblies.Select(a => Path.GetDirectoryName(a.Path)).OfType<string>().Distinct(StringComparer.Ordinal)];
            if (_programFolder is not null)
            {
                _folders.Insert(0, _programFolder);
            }
        }

        public IEnumerable<string> AssemblyNames =>
            _files.Keys.Concat(_programFolder is null ? [] : Directory.EnumerateFiles(_programFolder, "*.dll").Select(Path.GetFileNameWithoutExtension).OfType<string>())
                .Distinct(StringComparer.OrdinalIgnoreCase);

        public static bool IsRuntimeLibrary(string name) => File.Exists(Path.Combine(RuntimeEnvironment.GetRuntimeDirectory(), name + ".dll"));

        // The folder given first; then the dump's build of each assembly the dumped process had loaded, never another
        // build of one; then, for an assembly it had not loaded yet, the folders of the program's files.
        protected override Assembly? Load(AssemblyName assemblyName)
        {
            if (assemblyName.Name is not { } name || IsRuntimeLibrary(name))
            {
                return null;
            }

            string? path = _programFolder is not null && File.Exists(Path.Combine(_programFolder, name + ".dll")) ? Path.Combine(_programFolder, name + ".dll")
                : _files.GetValueOrDefault(name)
                ?? (_missing.Contains(name) ? null : _folders.Select(f => Path.Combine(f, name + ".dll")).FirstOrDefault(File.Exists));
            return path is null ? null : LoadFromAssemblyPath(path);
        }

        protected override nint LoadUnmanagedDll(string unmanagedDllName)
        {
            foreach (string folder in _folders)
            {
                foreach (string candidate in (string[])[unmanagedDllName, $"lib{unmanagedDllName}.so", $"{unmanagedDllName}.so", $"{unmanagedDllName}.dll", $"lib{unmanagedDllName}.dylib"])
                {
                    string path = Path.Combine(folder, candidate);
                    if (File.Exists(path))
                    {
                        return LoadUnmanagedDllFromPath(path);
                    }
                }
            }

            return 0;
        }
    }

    /// <summary>Finds classes by the names the runtime gives them in a dump, such as <c>Outer&lt;A, B&gt;+Inner[]</c>.</summary>
    private sealed class TypeNames(ProgramContext context)
    {
        private readonly Dictionary<string, Type?> _cache = new(StringComparer.Ordinal);
        private List<Assembly>? _assemblies;

        /// <summary>A name without generic arguments or arity: <c>A.B</c> for <c>A.B`1</c>, <c>A.B&lt;C&gt;</c> or <c>A.B`1[[C]]</c>.</summary>
        public static string Plain(string name) => name.Split('`', '<', '[')[0];

        public Type? Resolve(string name)
        {
            if (_cache.TryGetValue(name, out Type? known))
            {
                return known;
            }

            Type? type = name.EndsWith("[]", StringComparison.Ordinal) ? Resolve(name[..^2])?.MakeArrayType() : ResolveClass(name);
            _cache[name] = type;
            return type;
        }

        private Type? ResolveClass(string name)
        {
            List<string> definition = [];
            List<Type> arguments = [];
            foreach (string segment in Split(name, '+'))
            {
                int open = segment.EndsWith('>') ? MatchingOpen(segment) : -1;
                if (open <= 0)
                {
                    definition.Add(segment);
                    continue;
                }

                List<string> names = [.. Split(segment[(open + 1)..^1], ',').Select(a => a.Trim())];
                definition.Add($"{segment[..open]}`{names.Count}");
                foreach (string argument in names)
                {
                    if (Resolve(argument) is not { } resolved)
                    {
                        return null;
                    }

                    arguments.Add(resolved);
                }
            }

            string metadataName = string.Join('+', definition);
            Type? type = Assemblies().Select(a => a.GetType(metadataName)).FirstOrDefault(t => t is not null);
            return type is not null && arguments.Count > 0 ? type.MakeGenericType([.. arguments]) : type;
        }

        // The program's assemblies first, then the runtime's own libraries.
        private List<Assembly> Assemblies()
        {
            if (_assemblies is null)
            {
                _assemblies = [];
                foreach (string name in context.AssemblyNames)
                {
                    try
                    {
                        _assemblies.Add(context.LoadFromAssemblyName(new AssemblyName(name)));
                    }
                    catch (Exception ex) when (ex is FileNotFoundException or FileLoadException or BadImageFormatException)
                    {
                        // Not an assembly, or one this runtime cannot load: its classes are not found.
                    }
                }

                _assemblies.Add(typeof(object).Assembly);
                foreach (string library in Directory.EnumerateFiles(RuntimeEnvironment.GetRuntimeDirectory(), "*.dll"))
                {
                    try
                    {
                        _assemblies.Add(AssemblyLoadContext.Default.LoadFromAssemblyName(AssemblyName.GetAssemblyName(library)));
                    }
                    catch (Exception ex) when (ex is FileNotFoundException or FileLoadException or BadImageFormatException)
                    {
                        // A native library of the runtime.
                    }
                }
            }

            return _assemblies;
        }

        private static int MatchingOpen(string text)
        {
            int depth = 0;
            for (int i = text.Length - 1; i >= 0; i--)
            {
                if (text[i] == '>')
                {
                    depth++;
                }
                else if (text[i] == '<' && --depth == 0)
                {
                    return i;
                }
            }

            return -1;
        }

        // Compiler-made names such as <>c or <Main>b__0_0 hold balanced brackets, so counting them splits names right.
        private static List<string> Split(string text, char separator)
        {
            List<string> parts = [];
            int depth = 0;
            int start = 0;
            for (int i = 0; i < text.Length; i++)
            {
                switch (text[i])
                {
                    case '<':
                        depth++;
                        break;
                    case '>':
                        depth--;
                        break;
                    case var c when c == separator && depth == 0:
                        parts.Add(text[start..i]);
                        start = i + 1;
                        break;
                }
            }

            parts.Add(text[start..]);
            return parts;
        }
    }
}

/// <summary>What a rerun did, as the rerun process writes it.</summary>
internal sealed record RerunAttempt
{
    public required AttemptOutcome Outcome { get; init; }

    public string? Reason { get; init; }

    public string? ExceptionType { get; init; }

    public string? ExceptionMessage { get; init; }

    /// <summary>The frames from where the exception was thrown to the rerun frame.</summary>
    public IReadOnlyList<RerunFrame>? Frames { get; init; }

    /// <summary>The version of the runtime the rerun ran on.</summary>
    public required string Runtime { get; init; }

    public required IReadOnlyList<string> Notes { get; init; }

    /// <summary>The types of the values that held an address in the dumped process and were set to zero.</summary>
    public IReadOnlyList<string> AddressTypes { get; init; } = [];
}

/// <summary>A frame of the exception a rerun threw.</summary>
internal sealed record RerunFrame(string Type, string Method, int IlOffset);

/// <summary>What a rerun process saw.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<AttemptOutcome>))]
internal enum AttemptOutcome
{
    Threw,
    Returned,
    TimedOut,
    ArgumentsUnavailable,
    SetupFailed,
}

/// <summary>
/// The rerun process's work, for the command-line tool's <c>rerun</c> command, which <see cref="ReproduceReport.Read"/>
/// starts in a sandbox: not for people.
/// </summary>
public static class RerunProcess
{
    /// <summary>Runs frame <paramref name="frameIndex"/> of the state at <paramref name="statePath"/> again and writes what it did to <paramref name="resultPath"/>.</summary>
    /// <param name="statePath">The state the reproducing process read from the dump.</param>
    /// <param name="frameIndex">The frame, by position in the exception's stack trace.</param>
    /// <param name="resultPath">Where to write the result.</param>
    /// <param name="programFolder">A folder of the program's build to load instead of the dump's assemblies; null for none.</param>
    /// <param name="timeLimit">How long the method may run.</param>
    /// <param name="choice">For each argument the dump does not hold, which of its candidate objects to pass; null for none.</param>
    public static void Run(string statePath, int frameIndex, string resultPath, string? programFolder, TimeSpan timeLimit, IReadOnlyList<int>? choice = null)
    {
        Sandbox.LeaveSessionKeyring();
        FrameState state = JsonSerializer.Deserialize(File.ReadAllBytes(statePath), ReproduceJsonContext.Default.FrameState)
            ?? throw new InvalidDataException("The rerun state is empty.");
        RerunAttempt attempt = frameIndex >= 0 && frameIndex < state.Frames.Count
            ? Rerun.Run(state, frameIndex, programFolder, timeLimit, choice)
            : new RerunAttempt { Outcome = AttemptOutcome.SetupFailed, Reason = "No such frame.", Runtime = Environment.Version.ToString(), Notes = [] };
        File.WriteAllBytes(resultPath, JsonSerializer.SerializeToUtf8Bytes(attempt, ReproduceJsonContext.Default.RerunAttempt));
    }
}
