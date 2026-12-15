// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Globalization;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using System.Text.Json.Serialization;
using DumpMiner.Dumps;
using DumpMiner.Modules;
using DumpMiner.Serialization;
using Microsoft.Diagnostics.Runtime;

namespace DumpMiner.Analysis;

/// <summary>
/// What an address or a metadata token is in a dump, as <c>dumpminer whatis --json</c> writes it: an object or a place
/// inside one, a method table, a method descriptor, native code, a module's image, a thread's stack, a GC handle, a
/// loader heap, or the definition a token names in each module that has it.
/// </summary>
public sealed record WhatIsReport
{
    /// <summary>Version of the JSON format, shared by every JSON document DumpMiner writes.</summary>
    public required string SchemaVersion { get; init; }

    /// <summary>The tool that wrote the report.</summary>
    public required ToolInfo Tool { get; init; }

    /// <summary>The dump.</summary>
    public required DumpSummary Dump { get; init; }

    /// <summary>
    /// Complete when the value was looked up and every runtime in the dump was opened; partial when another runtime could
    /// not be opened; failed when no runtime could be opened, with <see cref="ReasonCode"/> <c>no-runtime</c>.
    /// </summary>
    public required AnalysisStatus Status { get; init; }

    /// <summary>Why nothing was looked up; null when it was.</summary>
    public required OutcomeReason? ReasonCode { get; init; }

    /// <summary>The value asked about, as given.</summary>
    public required string Value { get; init; }

    /// <summary>
    /// What the value is in the dump, the most specific first: one value can be several things, such as native code inside
    /// a module's image. Empty when nothing of the dump is at it.
    /// </summary>
    public required IReadOnlyList<WhatIsMeaning> Meanings { get; init; }

    /// <summary>What the lookup did not cover and why.</summary>
    public required IReadOnlyList<string> Notes { get; init; }

    /// <summary>Where to find a value to give, for messages.</summary>
    public const string ValueHint =
        "Give an address as 0x and up to 16 hexadecimal digits, a metadata token as 0x and 8 hexadecimal digits (its table in the first two, as 0x06… for a method), or a token after a module's file name, as App.dll!0x06000002.";

    /// <summary>The most modules a token is looked up in, listed first those of the program.</summary>
    public const int MaxTokenMeanings = 50;

    private const int MaxFrames = 4096;

    /// <summary>Looks up what a value is in an open dump.</summary>
    /// <param name="session">The open dump; it stays open.</param>
    /// <param name="value">An address, a metadata token, or a module's file name, <c>!</c> and a token.</param>
    /// <param name="cancellationToken">Stops the lookup between modules.</param>
    /// <exception cref="ArgumentException">The value is no address or token, or names no module of the dump.</exception>
    public static WhatIsReport Read(DumpSession session, string value, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(session);
        ArgumentException.ThrowIfNullOrWhiteSpace(value);
        value = value.Trim();
        int bang = value.IndexOf('!', StringComparison.Ordinal);
        string? moduleName = bang >= 0 ? value[..bang].Trim() : null;
        ulong number = Parse(bang >= 0 ? value[(bang + 1)..].Trim() : value, value);
        var report = new WhatIsReport
        {
            SchemaVersion = AnalysisReport.CurrentSchemaVersion,
            Tool = ToolInfo.Current,
            Dump = session.Summary with { SymbolNotes = session.SymbolNotes },
            Status = AnalysisStatus.Failed,
            ReasonCode = OutcomeReason.NoRuntime,
            Value = value,
            Meanings = [],
            Notes = [],
        };
        if (session.Runtime is not { } runtime)
        {
            return report;
        }

        List<WhatIsMeaning> meanings = [];
        List<string> notes = [];
        if (moduleName is null)
        {
            meanings.AddRange(AtAddress(runtime, number));
        }

        if (TokenKind(number) is not null)
        {
            meanings.AddRange(ByToken(session, runtime, (int)number, moduleName, value, notes, cancellationToken));
        }
        else if (moduleName is not null)
        {
            throw new ArgumentException($"{value[(bang + 1)..].Trim()} is not a metadata token: after {moduleName}! give 0x and 8 hexadecimal digits, as {moduleName}!0x06000002.", nameof(value));
        }

        return report with
        {
            Status = RetainedAnalysis.StatusOf(report.Dump, measured: true),
            ReasonCode = null,
            Meanings = meanings,
            Notes = notes,
        };
    }

    private static ulong Parse(string text, string value) =>
        text.StartsWith("0x", StringComparison.OrdinalIgnoreCase) && text.Length is > 2 and <= 18
        && ulong.TryParse(text.AsSpan(2), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out ulong number)
            ? number
            : throw new ArgumentException($"{value} is neither an address nor a metadata token. {ValueHint}", nameof(value));

    // The table of a value that has the form of a metadata token: a known table in the high byte and a row.
    private static HandleKind? TokenKind(ulong value)
    {
        if (value is 0 or > uint.MaxValue || (value & 0xFFFFFF) == 0)
        {
            return null;
        }

        var kind = (HandleKind)(byte)(value >> 24);
        return TokenLookup.Names(kind) ? kind : null;
    }

    private static IEnumerable<WhatIsMeaning> AtAddress(ClrRuntime runtime, ulong address)
    {
        if (address == 0)
        {
            yield break;
        }

        foreach (WhatIsMeaning meaning in OnHeap(runtime.Heap, address))
        {
            yield return meaning;
        }

        if (runtime.GetTypeByMethodTable(address) is { } type && type.MethodTable == address)
        {
            yield return new WhatIsMeaning
            {
                Kind = WhatIsKind.MethodTable,
                Description = $"The method table of {type.Name ?? "a type without a name"}: what the runtime keeps of the type.",
                Type = type.Name,
                MethodTable = Hex.Address(address),
                Module = type.Module is { } module ? CodeTarget.FileName(module) : null,
            };
        }

        if (runtime.GetMethodByHandle(address) is { } described)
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

        if (runtime.GetMethodByInstructionPointer(address) is { } running)
        {
            MethodRef method = ClrMapping.Method(running);
            HotColdRegions code = running.HotColdInfo;
            bool hot = address - code.HotStart < code.HotSize;
            long? offset = hot ? (long)(address - code.HotStart) : null;
            string where = hot ? $"+0x{offset:x} into the native code of" : "in the cold part of the native code of";
            yield return new WhatIsMeaning
            {
                Kind = WhatIsKind.NativeCode,
                Description = $"{where} {method.Signature ?? method.Name}.",
                Method = method,
                Module = method.Module,
                Start = Hex.Address(hot ? code.HotStart : code.ColdStart),
                Offset = offset,
            };
        }

        foreach (WhatIsMeaning meaning in InRuntime(runtime, address))
        {
            yield return meaning;
        }

        // A macOS core lists no PE images in its loader list, so the runtime's own module list is read as well; a module of
        // unknown size still owns its image base.
        var images = new Dictionary<ulong, (ulong Size, ClrModule? Managed, string? File)>();
        foreach (ModuleInfo image in runtime.DataTarget.EnumerateModules())
        {
            images.TryAdd(image.ImageBase, ((ulong)image.ImageSize, null, image.FileName));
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

        foreach (var (imageBase, (size, managed, fileName)) in images)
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

        foreach (ClrThread thread in runtime.Threads)
        {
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
            else if (FrameSpan(thread) is ({ } lowest, { } highest) && address >= lowest && address <= highest)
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

        foreach (ClrHandle handle in runtime.EnumerateHandles())
        {
            if (handle.Address == address)
            {
                string? target = handle.Object.IsValid ? handle.Object.Type?.Name : null;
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
    }

    // The lowest and highest stack pointers of a thread's frames, at most the first thousands of them.
    private static (ulong? Lowest, ulong? Highest) FrameSpan(ClrThread thread)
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

    private static IEnumerable<WhatIsMeaning> OnHeap(ClrHeap heap, ulong address)
    {
        if (heap.GetSegmentByAddress(address) is not { } segment)
        {
            yield break;
        }

        ClrObject start = heap.GetObject(address) is { IsValid: true } exact ? exact : heap.FindPreviousObjectOnSegment(address + 1);
        if (!start.IsValid || address - start.Address >= start.Size || start.Type is not { } type)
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
                Description = $"An object of the type {type.Name ?? "without a name"}, {start.Size:N0} bytes.",
                ObjectAddress = Hex.Address(start.Address),
                Type = type.Name,
                MethodTable = Hex.Address(type.MethodTable),
            };
            yield break;
        }

        int pointer = heap.Runtime.DataTarget.DataReader.PointerSize;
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
            Description = $"+0x{offset:x} into the {type.Name ?? "object"} at {Hex.Address(start.Address)}{what}.",
            ObjectAddress = Hex.Address(start.Address),
            Type = type.Name,
            MethodTable = Hex.Address(type.MethodTable),
            Offset = offset,
            Field = field,
            Index = index,
        };
    }

    // The runtime's own records at the address: a module's, a domain's, and the loader heap that holds it.
    private static IEnumerable<WhatIsMeaning> InRuntime(ClrRuntime runtime, ulong address)
    {
        foreach (ClrModule module in runtime.EnumerateModules())
        {
            if (module.Address == address)
            {
                string file = CodeTarget.FileName(module);
                yield return new WhatIsMeaning
                {
                    Kind = WhatIsKind.RuntimeModule,
                    Description = $"The runtime's record of the module {file}.",
                    Module = file,
                };
            }
        }

        foreach ((ClrAppDomain? domain, RuntimeDomainKind kind) in (IEnumerable<(ClrAppDomain?, RuntimeDomainKind)>)
                 [(runtime.SystemDomain, RuntimeDomainKind.System), (runtime.SharedDomain, RuntimeDomainKind.Shared), .. runtime.AppDomains.Select(static d => ((ClrAppDomain?)d, RuntimeDomainKind.Application))])
        {
            if (domain is null)
            {
                continue;
            }

            if (domain.Address == address)
            {
                yield return new WhatIsMeaning
                {
                    Kind = WhatIsKind.Domain,
                    Description = $"The runtime's record of the {DomainName(domain, kind)}.",
                };
            }

            foreach (ClrNativeHeapInfo heap in domain.EnumerateLoaderAllocatorHeaps())
            {
                if (heap.MemoryRange.Contains(address))
                {
                    LoaderHeapKind heapKind = RuntimeReport.HeapKind(heap.Kind);
                    yield return new WhatIsMeaning
                    {
                        Kind = WhatIsKind.LoaderHeap,
                        Description = $"In a {Reporting.Markdown.Words(heapKind)} loader heap of the {DomainName(domain, kind)}, where the runtime keeps its data of the types and methods it loaded.",
                        LoaderHeap = heapKind,
                        Start = Hex.Address(heap.MemoryRange.Start),
                        Offset = (long)(address - heap.MemoryRange.Start),
                    };
                }
            }
        }
    }

    private static string DomainName(ClrAppDomain domain, RuntimeDomainKind kind) => kind switch
    {
        RuntimeDomainKind.System => "system domain",
        RuntimeDomainKind.Shared => "shared domain",
        _ => string.IsNullOrEmpty(domain.Name) ? $"application domain {domain.Id}" : $"application domain {domain.Id} ({domain.Name})",
    };

    // The definition a token names in each module that has it, the program's modules first.
    private static List<WhatIsMeaning> ByToken(DumpSession session, ClrRuntime runtime, int token, string? moduleName, string value, List<string> notes, CancellationToken cancellationToken)
    {
        ClrModule[] modules = [.. runtime.EnumerateModules().Where(m => !m.IsDynamic && (moduleName is null || CodeTarget.Matches(m, moduleName))).DistinctBy(static m => m.ImageBase)];
        if (moduleName is not null && modules.Length == 0)
        {
            throw new ArgumentException($"The dump's runtime has no module named {moduleName}. {ValueHint}", nameof(value));
        }

        string? entry = session.Summary.EntryAssembly;
        List<WhatIsMeaning> found = [];
        int unread = 0;
        int more = 0;
        using var lookup = new TokenLookup(session, runtime);
        foreach (ClrModule module in modules.OrderBy(m => Rank(m, entry)).ThenBy(static m => CodeTarget.FileName(m), StringComparer.OrdinalIgnoreCase))
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (lookup.Reader(module) is not { } reader)
            {
                unread++;
            }
            else if (found.Count == MaxTokenMeanings)
            {
                // Past the meanings listed, only how many more modules have the token is counted.
                more += TokenLookup.Has(reader, token) ? 1 : 0;
            }
            else if (lookup.Meaning(module, reader, token) is { } meaning)
            {
                found.Add(meaning);
            }
        }

        if (more > 0)
        {
            notes.Add(string.Create(CultureInfo.InvariantCulture, $"{found.Count + more} modules have {ILNames.Token(token)}; the first {MaxTokenMeanings} are listed, the program's own first. Give the module, as Module.dll!{ILNames.Token(token)}, for another."));
        }

        if (found.Count == 0 && unread < modules.Length)
        {
            notes.Add(moduleName is null
                ? $"No module of the dump has {ILNames.Token(token)}: no metadata row{((token >> 24) == (int)HandleKind.UserString ? " or string" : string.Empty)} of its table is at that number."
                : $"{moduleName} has no {ILNames.Token(token)}: no metadata row{((token >> 24) == (int)HandleKind.UserString ? " or string" : string.Empty)} of its table is at that number.");
        }

        if (unread > 0)
        {
            notes.Add(string.Create(CultureInfo.InvariantCulture, $"Neither the dump nor this machine holds the metadata of {unread} {(unread == 1 ? "module" : "modules")}, so {ILNames.Token(token)} was not looked up there."));
        }

        return found;
    }

    // The program's modules before the runtime's: the entry assembly, then modules outside the runtime's folder.
    private static int Rank(ClrModule module, string? entry) =>
        entry is not null && string.Equals(DumpAssemblies.NameOf(module), entry, StringComparison.OrdinalIgnoreCase) ? 0
        : module.Name is { } path && path.Contains("Microsoft.NETCore.App", StringComparison.OrdinalIgnoreCase) ? 2
        : 1;
}

/// <summary>One thing a value is in the dump. Only the properties of its kind are set.</summary>
public sealed record WhatIsMeaning
{
    /// <summary>What it is.</summary>
    public required WhatIsKind Kind { get; init; }

    /// <summary>A sentence that says what it is.</summary>
    public required string Description { get; init; }

    /// <summary>The object: the object itself, the one the value is inside, or the one a GC handle holds.</summary>
    public string? ObjectAddress { get; init; }

    /// <summary>The type's full name: of the object, of the method table, or of the type a token names or a field is in.</summary>
    public string? Type { get; init; }

    /// <summary>The method table: of the object, the method table itself, or of the type a token names when it is loaded.</summary>
    public string? MethodTable { get; init; }

    /// <summary>The method: of the method descriptor, of the native code, or the one a token names when its type is loaded.</summary>
    public MethodRef? Method { get; init; }

    /// <summary>The file name of the module: of the image, of the type or method, or the one whose metadata has the token.</summary>
    public string? Module { get; init; }

    /// <summary>The start of what holds the value: its native code, module image, stack, loader heap, segment or free space.</summary>
    public string? Start { get; init; }

    /// <summary>How many bytes the value is past <see cref="Start"/>, or past the start of the object it is inside.</summary>
    public long? Offset { get; init; }

    /// <summary>The field: of the object at the offset, or the one a token names.</summary>
    public string? Field { get; init; }

    /// <summary>The element of the array at the offset.</summary>
    public long? Index { get; init; }

    /// <summary>The managed thread ID of the thread whose record or stack it is.</summary>
    public int? Thread { get; init; }

    /// <summary>The operating system's ID of that thread.</summary>
    public uint? OsThreadId { get; init; }

    /// <summary>The kind of the GC handle.</summary>
    public GCHandleKind? Handle { get; init; }

    /// <summary>The kind of the loader heap.</summary>
    public LoaderHeapKind? LoaderHeap { get; init; }

    /// <summary>The metadata token.</summary>
    public string? Token { get; init; }

    /// <summary>What the token names: the table it is of.</summary>
    public WhatIsMember? Member { get; init; }

    /// <summary>
    /// The full name of what the token names: <c>Namespace.Type</c>, or <c>Namespace.Type.Member</c>; for a signature, a
    /// type specification or a method instantiation, as IL assembly writes it; for an assembly reference, the assembly's
    /// full name; for a string literal, the token.
    /// </summary>
    public string? Name { get; init; }

    /// <summary>
    /// The signature as IL assembly writes it: of a method, field, member reference, method instantiation or property; the
    /// type of a type specification, parameter or event's handlers; the local variables (<c>.locals (…)</c>) or the call
    /// site a standalone signature declares.
    /// </summary>
    public string? Signature { get; init; }

    /// <summary>The signature's bytes as the metadata stores them, in hexadecimal.</summary>
    public string? Blob { get; init; }

    /// <summary>The local variables a standalone signature declares, each with its part of the signature's bytes.</summary>
    public IReadOnlyList<LocalVariable>? Locals { get; init; }

    /// <summary>The text of a string literal (<c>0x70…</c>), its first 10,000 characters.</summary>
    public string? Text { get; init; }

    /// <summary>
    /// What else of the metadata the token leads to, each a value <c>whatis</c> takes: the definition a reference names in
    /// the module that defines it, the assemblies that forward it there, the type a member is declared in, a property's
    /// accessors. Set for metadata tokens only.
    /// </summary>
    public IReadOnlyList<WhatIsLink>? Links { get; init; }
}

/// <summary>Something a metadata token leads to.</summary>
/// <param name="Role">How the token leads to it.</param>
/// <param name="Value">It, as <c>whatis</c> takes it: a module's file name, <c>!</c> and a token.</param>
/// <param name="Name">Its name: a type's or member's full name, IL assembly's text, or an assembly's name.</param>
public sealed record WhatIsLink(WhatIsLinkRole Role, string Value, string Name);

/// <summary>How a metadata token leads to another. New roles may be added.</summary>
[JsonConverter(typeof(KebabCaseEnumConverter<WhatIsLinkRole>))]
public enum WhatIsLinkRole
{
    /// <summary>A value this version does not know, read from a document of a later version. Never written.</summary>
    Unknown = -1,

    /// <summary>The definition a reference, an instantiation or a forwarded type names, in the module that defines it.</summary>
    Definition,

    /// <summary>A forwarder on the way to the definition: an assembly's exported type that sends the type to another assembly.</summary>
    ForwardedBy,

    /// <summary>
    /// Where a reference points in its own module: the assembly or module reference a type reference names, the type
    /// reference a nested one is inside, the type or module a member reference belongs to, a generic type instantiated.
    /// </summary>
    Scope,

    /// <summary>The type a member, a nested type, a property or an event is declared in.</summary>
    DeclaringType,

    /// <summary>The method a parameter belongs to, or the generic method an instantiation instantiates.</summary>
    Method,

    /// <summary>The type of an event's handlers.</summary>
    Type,

    /// <summary>A property's get accessor.</summary>
    Getter,

    /// <summary>A property's set accessor.</summary>
    Setter,

    /// <summary>An event's add accessor.</summary>
    Adder,

    /// <summary>An event's remove accessor.</summary>
    Remover,

    /// <summary>An event's raise method.</summary>
    Raiser,
}

/// <summary>What a value is in the dump. New kinds may be added; show an unknown kind by its description.</summary>
[JsonConverter(typeof(KebabCaseEnumConverter<WhatIsKind>))]
public enum WhatIsKind
{
    /// <summary>A value this version does not know, read from a document of a later version. Never written.</summary>
    Unknown = -1,

    /// <summary>The start of an object on the GC heap.</summary>
    ObjectStart,

    /// <summary>A place inside an object, past its start.</summary>
    InsideObject,

    /// <summary>Free space of the GC heap.</summary>
    Free,

    /// <summary>A segment of the GC heap, outside every object.</summary>
    HeapSegment,

    /// <summary>A type's method table.</summary>
    MethodTable,

    /// <summary>A method's descriptor.</summary>
    MethodDesc,

    /// <summary>A method's native code.</summary>
    NativeCode,

    /// <summary>The image of a loaded module.</summary>
    ModuleImage,

    /// <summary>The runtime's record of a module.</summary>
    RuntimeModule,

    /// <summary>The runtime's record of an application domain.</summary>
    Domain,

    /// <summary>The runtime's record of a thread.</summary>
    Thread,

    /// <summary>A thread's stack.</summary>
    Stack,

    /// <summary>A GC handle.</summary>
    Handle,

    /// <summary>A loader heap of the runtime.</summary>
    LoaderHeap,

    /// <summary>A metadata token, in a module whose metadata defines it.</summary>
    MetadataToken,
}

/// <summary>What a metadata token names. New kinds may be added.</summary>
[JsonConverter(typeof(KebabCaseEnumConverter<WhatIsMember>))]
public enum WhatIsMember
{
    /// <summary>A value this version does not know, read from a document of a later version. Never written.</summary>
    Unknown = -1,

    /// <summary>A type definition (0x02…).</summary>
    Type,

    /// <summary>A field definition (0x04…).</summary>
    Field,

    /// <summary>A method definition (0x06…).</summary>
    Method,

    /// <summary>A reference to a type of another assembly or module (0x01…).</summary>
    TypeReference,

    /// <summary>A type made of others, such as a generic instantiation or an array (0x1b…).</summary>
    TypeSpecification,

    /// <summary>A reference to a method or field of another type, assembly or instantiation (0x0a…).</summary>
    MemberReference,

    /// <summary>An instantiation of a generic method (0x2b…).</summary>
    MethodSpecification,

    /// <summary>A signature of local variables or of a call site (0x11…).</summary>
    StandaloneSignature,

    /// <summary>A string literal, as <c>ldstr</c> loads it (0x70…).</summary>
    UserString,

    /// <summary>A method's parameter or return value (0x08…).</summary>
    Parameter,

    /// <summary>A property (0x17…).</summary>
    Property,

    /// <summary>An event (0x14…).</summary>
    Event,

    /// <summary>A reference to another module, as P/Invoke names a native library (0x1a…).</summary>
    ModuleReference,

    /// <summary>A reference to another assembly (0x23…).</summary>
    AssemblyReference,

    /// <summary>A type the assembly exports from another file or forwards to another assembly (0x27…).</summary>
    ExportedType,
}
