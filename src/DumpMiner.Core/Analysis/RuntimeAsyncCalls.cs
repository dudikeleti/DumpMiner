// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Buffers.Binary;
using System.Reflection.PortableExecutable;
using System.Text;
using DumpMiner.Dumps;
using Microsoft.Diagnostics.Runtime;

namespace DumpMiner.Analysis;

/// <summary>
/// The calls that .NET 11's runtime async runs. Such a call has no state machine: while it waits, its task keeps a list of
/// continuation objects, first how it awaits what it waits for, then one for each method that waits, innermost first,
/// with that method's locals. Each points to a record of its await, whose code address names the method and the await.
/// Not thread-safe.
/// </summary>
/// <remarks>
/// The record (<c>ResumeInfo</c>) is <c>{ delegate*&lt;…&gt; Resume; void* DiagnosticIP; }</c>, and <c>DiagnosticIP</c> is in
/// the code of the method, at the await. The JIT keeps the record of code it compiled in memory the dump holds;
/// precompiled code has it in its module's image, which a heap dump can lack, and then the same build of the file has it.
/// </remarks>
/// <param name="runtime">The runtime.</param>
/// <param name="session">The open dump, whose files stand in for the images it lacks; null to read the dump alone.</param>
internal sealed class RuntimeAsyncCalls(ClrRuntime runtime, DumpSession? session)
{
    private const string Helpers = "System.Runtime.CompilerServices.AsyncHelpers";

    // Methods of one call: a damaged dump can make the list endless.
    private const int MaxSuspendedMethods = 4096;

    private readonly Dictionary<ulong, (ClrMethod? Method, string Name, int? IlOffset, bool IsAsync)?> _awaits = [];
    private readonly Dictionary<ulong, ModuleImage?> _images = [];
    private readonly Dictionary<ulong, string?> _names = [];
    private ModuleInfo[]? _modules;

    /// <summary>
    /// The call whose task is <paramref name="task"/>, as it waits; null for a task that runtime async does not run, and
    /// for a call that does not wait: one that runs, and one that completed, whose task keeps no continuation.
    /// </summary>
    public RuntimeAsyncCall? Of(ClrObject task)
    {
        if (task.Type is not { } type || !ClrTasks.IsRuntimeAsyncTask(type) ||
            !task.TryReadObjectField("m_stateObject", out ClrObject first) || !IsContinuation(first))
        {
            return null;
        }

        ClrObject? leaf = IsLeaf(first) ? first : null;
        ClrObject awaited = default;
        if (leaf is not null)
        {
            first.TryReadObjectField(first.Type!.DisplayName == ClrTasks.RuntimeAsyncTaskContinuation ? "Task" : "Source", out awaited);
        }

        return new RuntimeAsyncCall(task, leaf, awaited, MethodsFrom(leaf is null ? first : Next(first)));
    }

    /// <summary>The method that <paramref name="continuation"/> resumes and those that wait for it to return, innermost first.</summary>
    public IReadOnlyList<SuspendedMethod> MethodsFrom(ClrObject continuation)
    {
        List<SuspendedMethod> methods = [];
        HashSet<ulong> seen = [];
        while (methods.Count < MaxSuspendedMethods && IsContinuation(continuation) && seen.Add(continuation.Address))
        {
            methods.Add(Method(continuation));
            continuation = Next(continuation);
        }

        return methods;
    }

    /// <summary>The method that <paramref name="continuation"/> resumes, and the await it is suspended at.</summary>
    public SuspendedMethod Method(ClrObject continuation)
    {
        int? state = continuation.TryReadField("State", out int number) ? number : null;
        if (continuation.Type?.GetFieldByName("ResumeInfo") is not { } field ||
            !runtime.DataTarget.DataReader.ReadPointer(field.GetAddress(continuation.Address), out ulong resumeInfo) || resumeInfo == 0)
        {
            return new SuspendedMethod(continuation, null, null, state, null);
        }

        if (!_awaits.TryGetValue(resumeInfo, out (ClrMethod? Method, string Name, int? IlOffset, bool IsAsync)? at))
        {
            _awaits[resumeInfo] = at = AwaitAt(resumeInfo);
        }

        return at is var (method, name, ilOffset, isAsync)
            ? new SuspendedMethod(continuation, method, name, state, ilOffset, isAsync)
            : new SuspendedMethod(continuation, null, null, state, null);
    }

    /// <summary>
    /// The name of the method whose call faulted with <paramref name="exception"/>, as the call's task no longer says: the
    /// outermost method on the exception's stack, past the runtime's own that resumed it. Null when that method has no name.
    /// </summary>
    public string? Faulted(ClrException exception) => Faulted(FramesOf(exception));

    /// <summary>The names of the methods on an exception's stack, as <see cref="NameOf"/> names them, the outermost first; null for one without a name.</summary>
    public IEnumerable<string?> MethodsOf(ClrException exception) => Names(FramesOf(exception));

    // Taking a frame whose method ClrMD lacks for the call's would leave the call without a name: it can be the runtime's own.
    internal string? Faulted(IEnumerable<(ClrMethod? Method, ulong InstructionPointer)> frames) =>
        Names(frames).FirstOrDefault(static name => name?.StartsWith(Helpers, StringComparison.Ordinal) != true);

    private static IEnumerable<(ClrMethod? Method, ulong InstructionPointer)> FramesOf(ClrException exception) =>
        exception.EnumerateExceptionStackTrace().Select(static f => (f.Method, f.InstructionPointer));

    // The instruction after a call, where its caller goes on, can belong to the next method.
    private IEnumerable<string?> Names(IEnumerable<(ClrMethod? Method, ulong InstructionPointer)> frames) =>
        frames.Reverse().Select(f => f.Method is null ? NameAt(f.InstructionPointer - 1) ?? NameAt(f.InstructionPointer) : NameOf(f.Method));

    /// <summary>
    /// The method whose code holds the instruction at <paramref name="ip"/>, as <see cref="NameOf"/> names it, by the
    /// runtime's own library: it reads the precompiled code of assemblies that the dump does not list, which ClrMD does not
    /// (<see cref="DumpModules.Images"/>). Null when it finds none.
    /// </summary>
    internal string? NameAt(ulong ip)
    {
        if (!_names.TryGetValue(ip, out string? name))
        {
            _names[ip] = name = session?.Dac?.MethodAt(ip)?.Name is { } signature ? NameIn(signature) : null;
        }

        return name;
    }

    /// <summary>
    /// A method that runtime async runs, named as <see cref="ClrTasks.AsyncMethod"/> names the async method of a state
    /// machine: without the type arguments of a generic type or method.
    /// </summary>
    internal static string NameOf(ClrMethod method) => !ClrMapping.IsNamed(method) ? ClrMapping.MethodName(method) : $"{ClrTasks.WithoutTypeArguments(ClrMapping.DeclaringType(method) ?? "?")}.{WithoutInstantiation(method.Name ?? "?")}";

    /// <summary>A generic method's name without the instantiation ClrMD adds: <c>Find[[System.__Canon, System.Private.CoreLib]]</c> is <c>Find</c>.</summary>
    internal static string WithoutInstantiation(string method) => method.IndexOf("[[", StringComparison.Ordinal) is > 0 and var at ? method[..at] : method;

    // Shop.Cache`1[[System.Int32, System.Private.CoreLib]].LoadAsync(System.String), as the runtime writes a method, is
    // Shop.Cache.LoadAsync.
    private static string NameIn(string signature)
    {
        var name = new StringBuilder(signature.Length);
        int depth = 0;
        bool arity = false;
        foreach (char c in signature.TakeWhile(static c => c != '('))
        {
            arity = c == '`' || (arity && char.IsAsciiDigit(c));
            depth += c == '[' ? 1 : 0;
            if (depth == 0 && !arity)
            {
                name.Append(c);
            }

            depth -= c == ']' ? 1 : 0;
        }

        return name.ToString();
    }

    private static bool IsContinuation(ClrObject obj) => obj is { IsNull: false, IsValid: true, Type: { } type } && ClrTasks.IsRuntimeAsyncContinuation(type);

    private static bool IsLeaf(ClrObject continuation) =>
        continuation.Type?.DisplayName is ClrTasks.RuntimeAsyncTaskContinuation or ClrTasks.RuntimeAsyncValueTaskContinuation;

    private static ClrObject Next(ClrObject continuation) => continuation.TryReadObjectField("Next", out ClrObject next) ? next : default;

    private (ClrMethod?, string, int?, bool)? AwaitAt(ulong resumeInfo)
    {
        if (DiagnosticIP(resumeInfo + (uint)runtime.DataTarget.DataReader.PointerSize) is not { } ip || ip == 0)
        {
            return null;
        }

        return runtime.GetMethodByInstructionPointer(ip) is { } method
            ? (method, NameOf(method), StackReport.IlOffset(method, ip, session).Offset, session?.AsyncMethods?.IsFormOfOtherMethod(method.MethodDesc) != true)
            : NameAt(ip) is { } name ? (null, name, null, true)
            : null;
    }

    private ulong? DiagnosticIP(ulong address)
    {
        if (runtime.DataTarget.DataReader.ReadPointer(address, out ulong ip))
        {
            return ip;
        }

        _modules ??= DumpModules.Images(runtime.DataTarget.DataReader, runtime);
        int index = Array.FindLastIndex(_modules, m => m.ImageBase <= address);
        if (index < 0 || address - _modules[index].ImageBase >= (ulong)_modules[index].ImageSize)
        {
            return null;
        }

        ModuleInfo module = _modules[index];
        if (!_images.TryGetValue(module.ImageBase, out ModuleImage? image))
        {
            // The file must be the build for the dump's own system: another one can have the same IL and other native data.
            _images[module.ImageBase] = image = session?.Files.FindPEImage(module.FileName, module.IndexTimeStamp, module.IndexFileSize, checkProperties: true) is { } file
                ? ModuleImage.Open(file)
                : null;
        }

        // The file holds the address as it is when the image is loaded where the file prefers.
        return image?.ReadPointer((int)(address - module.ImageBase), runtime.DataTarget.DataReader.PointerSize) is { } relative ? relative + module.ImageBase : null;
    }

    /// <summary>The same build of a module's file, for the data that the dump lacks.</summary>
    private sealed class ModuleImage(string path, PEHeaders headers)
    {
        public static ModuleImage? Open(string path)
        {
            try
            {
                using FileStream stream = File.OpenRead(path);
                var headers = new PEHeaders(stream);
                return headers.PEHeader is null ? null : new ModuleImage(path, headers);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or BadImageFormatException)
            {
                return null;
            }
        }

        /// <summary>The pointer at a relative address, relative to where the image is loaded; null when the file has none there.</summary>
        public ulong? ReadPointer(int rva, int pointerSize)
        {
            int index = headers.GetContainingSectionIndex(rva);
            if (index < 0 || headers.SectionHeaders[index] is var section && rva - section.VirtualAddress > section.SizeOfRawData - pointerSize)
            {
                return null;
            }

            Span<byte> bytes = stackalloc byte[sizeof(ulong)];
            try
            {
                using var file = File.OpenHandle(path);
                if (RandomAccess.Read(file, bytes[..pointerSize], rva - section.VirtualAddress + section.PointerToRawData) != pointerSize)
                {
                    return null;
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                return null;
            }

            ulong value = pointerSize == sizeof(ulong) ? BinaryPrimitives.ReadUInt64LittleEndian(bytes) : BinaryPrimitives.ReadUInt32LittleEndian(bytes);
            return value > headers.PEHeader!.ImageBase ? value - headers.PEHeader.ImageBase : null;
        }
    }
}

/// <summary>A call that runtime async runs, while it waits.</summary>
/// <param name="Task">The call's task, <c>AsyncHelpers+RuntimeAsyncTask&lt;T&gt;</c>.</param>
/// <param name="Leaf">
/// The continuation that awaits a task or a <c>ValueTask</c>'s source; null when the call waits for neither: for an
/// awaiter of another type, such as <c>Task.Yield</c>'s, or for its turn to go on.
/// </param>
/// <param name="Awaited">The task or the source that <paramref name="Leaf"/> awaits; a null object when there is none.</param>
/// <param name="Methods">The methods that wait, innermost first: the first waits for <paramref name="Awaited"/>, each other for the one before it to return.</param>
internal sealed record RuntimeAsyncCall(ClrObject Task, ClrObject? Leaf, ClrObject Awaited, IReadOnlyList<SuspendedMethod> Methods);

/// <summary>A method of a runtime-async call, suspended at an await.</summary>
/// <param name="Continuation">The object that keeps its locals until it resumes.</param>
/// <param name="Method">The method; null when ClrMD does not read it.</param>
/// <param name="Name">Its name, as a method subject names it; null when neither the dump nor a file of the same build tells which it is.</param>
/// <param name="State">The number the runtime gave the await; null when it cannot be read.</param>
/// <param name="IlOffset">The await's offset in the method's IL; null when the runtime maps the await to none.</param>
/// <param name="IsAsync">
/// False for a method known not to be async, such as one that returns another call's <c>Task&lt;T&gt;</c> as a <c>Task</c>:
/// the runtime runs its code in an async form too, and suspends it between the two calls. With state machines, such a
/// method has returned, so what names a call that waits passes over it, for both forms of a program to read alike.
/// </param>
internal readonly record struct SuspendedMethod(ClrObject Continuation, ClrMethod? Method, string? Name, int? State, int? IlOffset, bool IsAsync = true);
