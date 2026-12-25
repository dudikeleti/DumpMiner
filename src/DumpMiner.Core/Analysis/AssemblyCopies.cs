// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Collections;
using System.Reflection.Metadata;
using DumpMiner.Dumps;
using DumpMiner.Modules;
using Microsoft.Diagnostics.Runtime;

namespace DumpMiner.Analysis;

/// <summary>An assembly that the process loaded or generated several times: modules that define the same types.</summary>
internal sealed class AssemblyCopies
{
    // Types that tell one generated assembly from another: a module without a file is small.
    private const int MaxTypes = 512;

    // Frames of a thread in which the code of a copy can run.
    private const int MaxFrames = 1024;

    private AssemblyCopies(IReadOnlyList<ClrModule> modules, IReadOnlyList<string> types, string? path, int builds)
    {
        Modules = modules;
        Types = types;
        Path = path;
        Builds = builds;
    }

    /// <summary>The name they have; empty when the dump gives none.</summary>
    public string Name => NameOf(Modules[0]);

    /// <summary>The copies, in the order the runtime lists them.</summary>
    public IReadOnlyList<ClrModule> Modules { get; }

    /// <summary>
    /// The names of the types that each of them defines, in the order of its metadata; none when the dump lacks the metadata,
    /// as a heap dump that Windows writes does for assemblies loaded from bytes.
    /// </summary>
    public IReadOnlyList<string> Types { get; }

    /// <summary>The file they were all loaded from; null for assemblies that were loaded from bytes or generated.</summary>
    public string? Path { get; }

    /// <summary>
    /// How many different builds the copies loaded from bytes are, by the ID that a compiler gives each module it writes: 1
    /// when they are copies of one file, more when code compiled the assembly again. 0 for the others, and when the dump
    /// lacks the metadata of one.
    /// </summary>
    public int Builds { get; }

    /// <summary>
    /// The assemblies that the process has at least <paramref name="minCopies"/> of, the most copies first. Copies have the
    /// same file, or, without a file, define types with the same names; where the dump lacks what names the types, they have
    /// the same name and size.
    /// </summary>
    public static List<AssemblyCopies> Find(DumpSession session, ClrRuntime runtime, int minCopies, CancellationToken cancellationToken)
    {
        List<ClrModule> modules = [.. runtime.EnumerateModules().DistinctBy(static m => m.Address)];
        List<AssemblyCopies> found = [];
        foreach (IGrouping<string?, ClrModule> file in modules.GroupBy(PathOf, StringComparer.Ordinal))
        {
            ClrModule[] same = [.. file];
            if (same.Length < minCopies)
            {
                continue;
            }

            if (file.Key is { } path)
            {
                found.Add(new AssemblyCopies(same, Read(session, runtime, same[0]).Types, path, builds: 0));
                continue;
            }

            Dictionary<(string Names, ulong Size), (List<ClrModule> Modules, IReadOnlyList<string> Types, HashSet<Guid?> Builds)> alike = [];
            foreach (ClrModule module in same)
            {
                cancellationToken.ThrowIfCancellationRequested();
                (IReadOnlyList<string> types, Guid? build) = Read(session, runtime, module);
                (string Names, ulong Size) key = types.Count > 0 || build is not null || module.IsDynamic ? (string.Join('\n', types), 0) : (NameOf(module), module.Size);
                if (key.Names.Length > 0)
                {
                    if (!alike.TryGetValue(key, out var copies))
                    {
                        alike.Add(key, copies = ([], types, []));
                    }

                    copies.Modules.Add(module);
                    copies.Builds.Add(build);
                }
            }

            found.AddRange(alike.Values
                .Where(c => c.Modules.Count >= minCopies)
                .Select(static c => new AssemblyCopies(c.Modules, c.Types, path: null, c.Builds.Contains(null) ? 0 : c.Builds.Count)));
        }

        return [.. found.OrderByDescending(static c => c.Modules.Count)];
    }

    /// <summary>
    /// Those of <paramref name="copies"/>' modules that the program can still use: a live object has a type of theirs, a live
    /// delegate calls a method of theirs, or a thread runs one. What only the static fields of the copies' own types keep
    /// alive does not count: nothing outside them reaches it.
    /// </summary>
    /// <param name="copies">The copies to look for.</param>
    /// <param name="runtime">The runtime that loaded them.</param>
    /// <param name="dac">What tells where the static fields are of types that have no metadata in the dump, and so no roots of their own.</param>
    /// <param name="heap">The live objects.</param>
    /// <param name="cancellationToken">Stops the search.</param>
    public static HashSet<ulong> InUse(IReadOnlyList<AssemblyCopies> copies, ClrRuntime runtime, DacProcess? dac, HeapGraph heap, CancellationToken cancellationToken)
    {
        HashSet<ulong> among = [.. copies.SelectMany(static c => c.Modules).Select(static m => m.Address)];
        HashSet<string> defined = [.. copies.SelectMany(static c => c.Types)];
        HashSet<ulong> ownFields = dac is null ? [] :
        [
            .. copies.Where(static c => c.Types.Count == 0).SelectMany(static c => c.Modules)
                .SelectMany(static m => m.EnumerateTypeDefToMethodTableMap()).SelectMany(t => dac.StaticObjectSlots(t.MethodTable)),
        ];
        HashSet<ulong> used = [];
        foreach (ClrThread thread in runtime.Threads)
        {
            foreach (ClrStackFrame frame in ThreadWalk.Frames(thread, includeContext: false, MaxFrames))
            {
                Use(frame.Method?.Type?.Module);
            }
        }

        ObjectMarks live = heap.Marks;
        live.BuildIndex();
        BitArray reached = new(live.ReachedCount);
        Dictionary<ClrType, (ulong Module, bool IsDelegate)> types = [];
        HashSet<ulong> called = [];
        Stack<HeapGraph.ReferenceCursor> pending = [];
        int steps = 0;
        foreach (HeapRoot root in heap.RootReferences)
        {
            if (root.IsField && defined.Contains(root.Name[..Math.Max(0, root.Name.LastIndexOf('.'))]))
            {
                continue;
            }

            Reach(root.Object);
            while (pending.TryPop(out HeapGraph.ReferenceCursor cursor))
            {
                if (++steps % 4096 == 0)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                }

                ReadOnlySpan<ulong> references = heap.NextReferences(ref cursor, withoutStaticFields: true, ownFields);
                if (!cursor.IsDone)
                {
                    pending.Push(cursor);
                }

                foreach (ulong reference in references)
                {
                    Reach(reference);
                }
            }
        }

        return used;

        void Reach(ulong address)
        {
            if (live.IndexOf(address) is not (>= 0 and var index) || reached[index])
            {
                return;
            }

            reached[index] = true;
            pending.Push(HeapGraph.ReferenceCursor.Before(address));
            ClrObject obj = heap.GetObject(address);
            if (obj.Type is not { } type)
            {
                return;
            }

            if (!types.TryGetValue(type, out (ulong Module, bool IsDelegate) of))
            {
                ulong module = (type.ComponentType ?? type).Module?.Address ?? 0;
                types.Add(type, of = (among.Contains(module) ? module : 0, ClrDelegates.IsDelegate(type)));
            }

            if (of.Module != 0)
            {
                used.Add(of.Module);
            }

            foreach (ulong code in of.IsDelegate ? ClrDelegates.CodeAddresses(obj) : [])
            {
                if (called.Add(code))
                {
                    Use(ClrCode.MethodAt(runtime, code)?.Type?.Module);
                }
            }
        }

        void Use(ClrModule? module)
        {
            if (module is not null && among.Contains(module.Address))
            {
                used.Add(module.Address);
            }
        }
    }

    /// <summary>
    /// Whether the runtime keeps a module that the program no longer uses: always, unless it was loaded or generated to be
    /// collected; then as long as something holds its loader allocator, and its load context was not dropped, whose
    /// finalizer unloads it.
    /// </summary>
    /// <returns>Whether it is kept, and whether it can be unloaded at all.</returns>
    public static (bool Kept, bool Collectible) Kept(ClrModule module, ClrRuntime runtime, HeapGraph heap)
    {
        return AnyType(module, runtime) is { IsCollectible: true } type
            ? (heap.IsLive(HeapGraph.LoaderAllocatorOf(type)) && (type.AssemblyLoadContextAddress is var context && (context == 0 || heap.IsLive(context))), true)
            : (true, false);
    }

    /// <summary>What must be let go of before the runtime unloads the module: its loader allocator; 0 for a module that stays.</summary>
    public static ulong LoaderAllocatorOf(ClrModule module, ClrRuntime runtime) => AnyType(module, runtime) is { } type ? HeapGraph.LoaderAllocatorOf(type) : 0;

    private static ClrType? AnyType(ClrModule module, ClrRuntime runtime) =>
        module.EnumerateTypeDefToMethodTableMap().Select(t => runtime.GetTypeByMethodTable(t.MethodTable)).FirstOrDefault(static t => t is not null);

    // The file the module was loaded from; the name of an assembly loaded from bytes is no path.
    private static string? PathOf(ClrModule module) =>
        !module.IsDynamic && module.Name is { } name && name.AsSpan().ContainsAny('/', '\\') ? name : null;

    private static string NameOf(ClrModule module) => ModuleExtractor.FileNameOf(module.Name ?? module.AssemblyName ?? string.Empty);

    // The names of the types a module defines, and the ID its compiler gave it. A type builder has no metadata in the dump,
    // but the runtime loads each type as it is created.
    private static (IReadOnlyList<string> Types, Guid? Build) Read(DumpSession session, ClrRuntime runtime, ClrModule module)
    {
        if (!module.IsDynamic && new ModuleSources(session, module).Metadata() is { } metadata)
        {
            MetadataReader reader = metadata.Provider.GetMetadataReader();
            return ([.. reader.TypeDefinitions.Skip(1).Take(MaxTypes).Select(t => CodeTarget.FullName(reader, t))], reader.GetGuid(reader.GetModuleDefinition().Mvid));
        }

        return
        (
            [
                .. module.EnumerateTypeDefToMethodTableMap()
                    .Take(MaxTypes)
                    .Select(t => runtime.GetTypeByMethodTable(t.MethodTable)?.DisplayName)
                    .OfType<string>(),
            ],
            null);
    }
}
