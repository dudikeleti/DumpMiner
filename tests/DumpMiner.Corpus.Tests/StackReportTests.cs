// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using System.Runtime.InteropServices;
using DumpMiner.Analysis;
using DumpMiner.Code;
using DumpMiner.Dumps;
using DumpMiner.Reproduce;
using DumpMiner.Symbols;
using Microsoft.Diagnostics.Runtime;

namespace DumpMiner.Tests.Corpus;

/// <summary>
/// The stack report of every thread of every corpus dump, checked against the runtime's own stack walk and stack roots
/// read independently, against the stack memory each root names, and against the program's sources.
/// </summary>
public sealed class StackReportTests
{
    public static TheoryData<string> Cases => CorpusCase.Ids();

    public static TheoryData<string> DeadlockCases => [.. CorpusCase.IdsOf("deadlock")];

    [Theory]
    [MemberData(nameof(Cases))]
    public void Every_thread_lists_the_runtime_s_frames_and_the_objects_each_holds_in_its_own_stack_memory(string id)
    {
        var corpusCase = CorpusCase.Load(id);
        using DumpSession session = Open(corpusCase);
        using OpenDump dump = corpusCase.Open();
        IDataReader memory = dump.Runtime.DataTarget.DataReader;
        int dynamicFrames = 0;
        Dictionary<ulong, MetadataReader?> metadata = [];
        // The images of the modules, measured as a macOS core's must be: ClrMD reads only their headers' size there.
        (ulong Base, ulong Size)[] modules = [.. dump.Runtime.DataTarget.EnumerateModules().Select(m => (m.ImageBase, ModuleImage.Size(m, memory, map: null)))];
        int? protectedObjectsOffset = HeapGraph.ProtectedObjectsOffset(dump.Runtime);
        ThreadReport threads = ThreadReport.Read(session, TestContext.Current.CancellationToken);

        foreach (ClrThread thread in dump.Runtime.Threads.Where(t => t.IsAlive).DistinctBy(t => t.ManagedThreadId))
        {
            StackReport report = StackReport.Read(session, thread.ManagedThreadId, new StackOptions { Top = 0 }, TestContext.Current.CancellationToken);
            // ClrMD names no dynamic method, whose code the runtime makes outside every module; the runtime's library, when
            // DumpMiner uses it, does. ClrMD can also report a frame of no method in native code: that is no frame.
            // The walk stops at a depth, as on a stack that overflowed, and the report says so.
            ClrStackFrame[] runtimeWalk = [.. ThreadWalk.Frames(thread, includeContext: corpusCase.RuntimeMajorVersion < 9, maxFrames: ClrMapping.MaxStackDepth + 1)];
            bool cut = runtimeWalk.Length > ClrMapping.MaxStackDepth;
            ClrStackFrame[] frames = [.. runtimeWalk.Take(ClrMapping.MaxStackDepth).Where(f => f.Kind == ClrStackFrameKind.Runtime || f.Kind == ClrStackFrameKind.ManagedMethod
                && (f.Method is not null || session.Dac is not null && f.InstructionPointer != 0 && !modules.Any(m => f.InstructionPointer - m.Base < m.Size)))];
            // The frames .NET walks, in its order; native frames stand between them, and hold no references.
            ThreadFrame[] all = [.. report.Frames!.Items];
            ThreadFrame[] items = [.. all.Where(f => f.Kind != FrameKind.Native)];
            Assert.All(all.Where(f => f.Kind == FrameKind.Native), f => Assert.Equal((null, report.RootsNote is null), (f.Method, f.Roots is [])));
            // Native unwinding stops at managed code: no native frame stands where a managed one does.
            Assert.DoesNotContain(all, f => f.Kind == FrameKind.Native && items.Any(m => m.Kind == FrameKind.Managed && (m.InstructionPointer, m.StackPointer) == (f.InstructionPointer, f.StackPointer)));

            // A stack is walked from the registers the dump saved for the thread; a thread without them is not walked.
            if (ThreadRegisters.Read(memory, thread.OSThreadId, new byte[ThreadRegisters.ContextSize]) is not { } registers)
            {
                Assert.Equal((StackRootsNote.NoThreadContext, 0), (report.RootsNote, report.Frames.Total));
                Assert.Empty(frames);
                continue;
            }

            Assert.NotEqual(StackRootsNote.NoThreadContext, report.RootsNote);

            // A walk that finds no frame is said to, rather than shown as a stack of native frames alone.
            if (frames.Length == 0)
            {
                Assert.Equal(StackRootsNote.NoFrames, report.RootsNote);
                Assert.Empty(items);
                continue;
            }

            Assert.Equal((thread.OSThreadId, Hex.Address(thread.Address)), (report.Thread!.OSThreadId, report.Thread.Address));
            Assert.Equal((all.Length, cut, frames.Length, 0, false), (report.Frames.Total, report.Frames.TotalIsLowerBound, items.Length, report.Frames.Skip, report.Frames.Truncated));
            Assert.Equal(
                frames.Select(f => (Hex.Address(f.StackPointer), Hex.Address(f.InstructionPointer), f.Method is { } m && !IsDynamic(session, f) ? ClrMapping.Method(m) : null)),
                items.Zip(frames).Select(p => (p.First.StackPointer, p.First.InstructionPointer, IsDynamic(session, p.Second) ? null : p.First.Method)));

            // The thread's group, which findings cite, names the frames as its stack does, dynamic methods included, and
            // the stack's thread row has the group's signature.
            ThreadGroupEvidence group = Assert.Single(threads.Groups, g => g.Threads.Any(t => t.ManagedThreadId == thread.ManagedThreadId));
            Assert.Equal(
                items.Take(ClrMapping.MaxFrames).Select(f => (f.Kind, f.Name, f.Module)),
                group.Frames.Select(f => (f.Kind, f.Name, f.Module)));
            Assert.Equal(group.StackSignature, report.ThreadDetails!.StackSignature);

            // ClrMD names no dynamic method, such as the code of a compiled regular expression, or reads it without its
            // class where the dump holds the runtime's loader heaps whole; the runtime's library names it as SOS's
            // clrstack does, with its parameter types, and gives its descriptor. Only where ClrMD reads the method is its
            // code read.
            foreach ((ThreadFrame item, ClrStackFrame frame) in items.Zip(frames).Where(p => IsDynamic(session, p.Second)))
            {
                Assert.StartsWith("DynamicClass.", item.Name, StringComparison.Ordinal);
                Assert.Equal((FrameKind.Managed, null, null), (item.Kind, item.Module, item.Source));
                Assert.Equal(item.Name, item.Method!.Name);
                Assert.StartsWith($"{item.Name}(", item.Method.Signature, StringComparison.Ordinal);
                if (frame.Method is { } read)
                {
                    Assert.Equal(Hex.Address(read.MethodDesc), item.Method.MethodDesc);
                    Assert.NotNull(MethodReport.Read(session, Address(item.InstructionPointer)).Method);
                }
                else
                {
                    Assert.True(Assert.Throws<UnknownMethodException>(() => MethodReport.Read(session, Address(item.InstructionPointer))).InDynamicMethod);
                }

                dynamicFrames++;
            }

            // A thread that runs no managed code has no roots: the runtime reports none for it either.
            Assert.Equal(HeapGraph.HoldsNoReferences(thread, frames, protectedObjectsOffset), report.RootsNote == StackRootsNote.NoManagedCode);
            if (report.RootsNote == StackRootsNote.NoManagedCode)
            {
                Assert.DoesNotContain(items, f => f.Kind == FrameKind.Managed);
                Assert.All(items, f => Assert.Null(f.Roots));
                Assert.Empty(thread.EnumerateStackRoots());
                continue;
            }

            // A thread that throws runs managed code even where its walk shows no .NET method, as on a stack that overflowed
            // on Windows, which the runtime walks no further than its handler's transition frame: the report says the walk
            // found no .NET frame, and reads no roots.
            if (report.RootsNote == StackRootsNote.NoFrames)
            {
                Assert.NotNull(thread.CurrentException);
                Assert.DoesNotContain(items, f => f.Kind == FrameKind.Managed);
                Assert.All(items, f => Assert.Null(f.Roots));
                continue;
            }

            // Reading the roots of a thread that throws from managed code crashes the .NET 10 runtime's data access
            // library, here as in the report: such a thread's roots are said to be not read.
            if (report.RootsNote is not null)
            {
                Assert.Equal(StackRootsNote.ExceptionDispatch, report.RootsNote);
                Assert.True(corpusCase.RuntimeMajorVersion < 11);
                Assert.Contains(items, f => f is { Kind: FrameKind.Runtime, Name: "SoftwareExceptionFrame" });
                Assert.All(items, f => Assert.Null(f.Roots));
                continue;
            }

            // Every root the runtime reports for the thread belongs to one frame, and a slot holds the object's address,
            // or an address inside it for an interior reference. A managed frame's slot lies in its own part of the stack
            // or, for an argument, in its caller's: passed on the stack, or homed in the space the Windows x64 calling
            // convention reserves there. A funclet, such as a catch block, reports the locals of its parent frame further
            // out. A runtime frame's slots are in the native code that erected it, wherever that keeps them.
            // A ref to a location on the stack, such as a struct method's this, is reported as an interior root of the
            // object that location references. The ref keeps nothing alive itself, so the report leaves it out: the
            // location is a root only when the frame that owns it reports it, as a slot that holds that object. The frame
            // need not, as when the location is a copy that the frame no longer needs while a call it made runs: the
            // calls under Socket.Receive hold refs to such copies of the socket and its handle.
            // The runtime reports a frame's slots only where it can stop the frame for a collection: at a call, or
            // anywhere in code compiled to be interruptible, which leaves out the method's prolog and epilog. A dump stops
            // a thread wherever it runs. Stopped in the prolog before the frame is set up, or in the epilog after it is
            // torn down, the frame the thread runs in has its slots read relative to registers that hold its caller's
            // values, so they can lie in any outer frame or below the frame. Only the frames that called are bound to
            // their part of the stack.
            // The runtime reports the roots of the whole stack: on a stack whose walk stopped, such as one that
            // overflowed, only the roots of the frames walked are compared.
            HashSet<(ulong, ulong)> walked = [.. frames.Select(f => (f.StackPointer, f.InstructionPointer))];
            ClrStackRoot[] roots = [.. thread.EnumerateStackRoots().Where(r => !cut || r.StackFrame is { } f && walked.Contains((f.StackPointer, f.InstructionPointer)))];
            StackRoot[] listed = [.. items.SelectMany(f => f.Roots!)];
            ClrStackRoot[] toStack = [.. roots.Where(r => r.IsInterior && r.Address != 0 && dump.Heap.GetSegmentByAddress(memory.ReadPointer(r.Address)) is null)];
            Assert.True(
                roots.Length - toStack.Length == listed.Length,
                $"Thread {thread.ManagedThreadId} ({thread.State}, OS thread {thread.OSThreadId:x}): the runtime reports {roots.Length} roots ({toStack.Length} refs to the stack), the report lists {listed.Length}.\n"
                + $"Frames: {string.Join(", ", items.Select(f => $"{f.Kind} {f.StackPointer}/{f.InstructionPointer}"))}\n"
                + $"Roots: {string.Join(", ", roots.Take(40).Select(r => $"{r.StackFrame?.Kind} {r.StackFrame?.StackPointer:x}/{r.StackFrame?.InstructionPointer:x} {r.StackFrame?.Method?.Name ?? "no method"} slot {r.Address:x} {r.RegisterName}"))}");
            Assert.All(toStack, r => Assert.All(
                listed.Where(l => l.Slot is { } s && Address(s) == memory.ReadPointer(r.Address)),
                l => Assert.Equal(Hex.Address(r.Object.Address), l.Target?.Address)));
            for (int i = 0; i < items.Length; i++)
            {
                ThreadFrame frame = items[i];
                ulong low = Address(frame.StackPointer);
                ulong[] outer = [.. items.Skip(i + 1).Where(f => f.Kind == FrameKind.Managed).Select(f => Address(f.StackPointer)).Where(sp => sp > low).Take(2)];
                foreach (StackRoot root in frame.Roots!)
                {
                    Assert.True(root.Slot is not null || root.Register is not null, $"A root of frame {i} of thread {thread.ManagedThreadId} says neither where nor how it is held.");
                    if (root is not { Slot: { } slot, Target: { } target })
                    {
                        // Only a slot's interior reference can be read back.
                        Assert.Null(root.InteriorAddress);
                        continue;
                    }

                    ulong address = Address(slot);
                    if (frame.Kind == FrameKind.Managed && low != registers.StackPointer)
                    {
                        Assert.True(address >= low, $"Slot {slot} of frame {i} ({frame.Name}, {frame.StackPointer}) of thread {thread.ManagedThreadId} is below the frame.");
                        Assert.True(
                            outer.Length < 2 || address < outer[1] || items.Skip(i + 1).Any(f => f.Method is { } parent && parent == frame.Method && Address(f.StackPointer) <= address),
                            $"Slot {slot} of frame {i} ({frame.Name}, {frame.StackPointer}) of thread {thread.ManagedThreadId} is beyond its caller's part of the stack.");
                    }

                    ulong held = memory.ReadPointer(address);
                    ulong start = Address(target.Address);
                    // An interior reference says the address it holds, inside its object, where the memory layout marks it.
                    Assert.Equal(root.Interior ? Hex.Address(held) : null, root.InteriorAddress);
                    if (root.Interior)
                    {
                        Assert.InRange(held, start, start + dump.Heap.GetObject(start).Size - 1);
                    }
                    else if (held != start)
                    {
                        Assert.Fail($"Slot {slot} ({root.Register}) of frame {i} ({frame.Name}) of thread {thread.ManagedThreadId} holds {Hex.Address(held)}, not {target}. In the dump: {DumpMemory.Copies(corpusCase.DumpPath, address)}");
                    }
                }
            }

            // An IL offset lies in the method's IL, and the runtime's own frames have neither offset nor line.
            Assert.All(items.Index(), pair =>
            {
                (int walked, ThreadFrame frame) = pair;
                if (frame.Kind == FrameKind.Runtime)
                {
                    Assert.Equal((null, null, null, null), (frame.IlOffset, frame.IlOffsetNote, frame.Source, frame.SourceNote));
                    return;
                }

                Assert.True(frame.IlOffset is null != frame.IlOffsetNote is null, $"Frame {frame.Index} has both or neither an IL offset and a note.");
                Assert.True(frame.Source is null != frame.SourceNote is null, $"Frame {frame.Index} has both or neither a line and a note.");
                if (frames[walked].Method is not { } method)
                {
                    return;
                }

                // Only a frame at the thread's own stack pointer stands at an instruction, and one whose instruction the
                // processor refused: the exception keeps that address. Every other waits for a call to return.
                // Before .NET 9 it keeps the one before it, as it does for a call: there the thread's registers tell.
                bool refused = walked > 0 && items[walked - 1].Name == ThreadWalk.FaultFrameName
                    && (corpusCase.RuntimeMajorVersion < 9
                        ? ThreadWalk.CodeAddress(frames[walked], frames[walked - 1], session.Dac) == Address(frame.InstructionPointer)
                        : thread.CurrentException?.StackTrace is [var kept, ..] && (kept.StackPointer, kept.InstructionPointer) == (Address(frame.StackPointer), Address(frame.InstructionPointer)));
                ulong at = Address(frame.InstructionPointer) - (refused || (walked == 0 && Address(frame.StackPointer) == registers.StackPointer) ? 0UL : 1UL);
                // The wrapper of an async method runs none of its IL, so a map to IL is to other IL.
                if (IsAsyncWrapper(session, method, metadata) is { } wrapper)
                {
                    Assert.True(wrapper == frame.IlOffsetNote is IlOffsetNote.AsyncWrapper, $"Frame {frame.Index} ({frame.Name}, {frame.Method?.MethodDesc}): {(wrapper ? "a" : "no")} wrapper, the report {frame.IlOffset} {frame.IlOffsetNote}.");
                }

                if (frame.IlOffsetNote is IlOffsetNote.AsyncWrapper)
                {
                    Assert.Equal((null, SourceNote.NoIlOffset), (frame.Source, frame.SourceNote));
                    return;
                }

                // Whatever the dump keeps of a stub's map, its IL is in no file. The stub that calls a native method can
                // carry that method's name.
                if (method.Name?.StartsWith("IL_STUB", StringComparison.Ordinal) == true || method.Attributes.HasFlag(System.Reflection.MethodAttributes.PinvokeImpl))
                {
                    Assert.Equal((null, IlOffsetNote.NoMap, null, SourceNote.NoIlOffset), (frame.IlOffset, frame.IlOffsetNote, frame.Source, frame.SourceNote));
                    return;
                }

                // Where ClrMD's map of the method's current native code holds the instruction, it gives the same offset.
                if (method.ILOffsetMap.FirstOrDefault(e => e.StartAddress <= at && at < e.EndAddress) is { StartAddress: not 0 } entry)
                {
                    (int?, IlOffsetNote?) expected = entry.ILOffset switch
                    {
                        >= 0 => (entry.ILOffset, null),
                        -2 => (null, IlOffsetNote.Prolog),
                        -3 => (null, IlOffsetNote.Epilog),
                        _ => (null, IlOffsetNote.NoMap),
                    };
                    Assert.True(expected == (frame.IlOffset, frame.IlOffsetNote), $"Frame {frame.Index} ({frame.Name}, {frame.InstructionPointer}): the map gives {expected}, the report {frame.IlOffset} {frame.IlOffsetNote}.");
                }

                if (frame.IlOffset is { } offset && method.GetILInfo() is { Length: > 0 } il)
                {
                    Assert.InRange(offset, 0, il.Length - 1);
                }
            });
        }

        // The compiled regular expression runs in methods the program made.
        Assert.True(dynamicFrames > 0 || corpusCase.Scenario != "regex-backtracking-compiled" || session.Dac is null, $"No frame of {id} runs a dynamic method.");
    }

    // Whether a method's descriptor is the wrapper of an async method, by what neither the report nor the runtime's
    // description of its structures says: a method that its metadata marks as async (0x2000) has two descriptors, and the
    // one its module maps the definition to returns the task, so it is the wrapper. Null where the module maps the
    // definition to a descriptor of another type, as for a generic one, or none, and for a generic method.
    private static bool? IsAsyncWrapper(DumpSession session, ClrMethod method, Dictionary<ulong, MetadataReader?> metadata)
    {
        if (session.Dac is not { } dac || MetadataTokens.EntityHandle(method.MetadataToken) is not { Kind: HandleKind.MethodDefinition, IsNil: false } handle
            || dac.MethodDescOf(method.Type.Module.Address, (uint)method.MetadataToken, method.Type.MethodTable) is not (not 0 and var mapped))
        {
            return null;
        }

        ref MetadataReader? reader = ref CollectionsMarshal.GetValueRefOrAddDefault(metadata, method.Type.Module.Address, out bool known);
        if (!known)
        {
            reader = method.Type.Module.IsDynamic ? null : new ModuleSources(session, method.Type.Module).Metadata()?.Provider.GetMetadataReader();
        }

        // The module maps a generic method to the descriptor of its definition, which has no code.
        return reader?.GetMethodDefinition((MethodDefinitionHandle)handle) is not { } definition || definition.GetGenericParameters().Count > 0
            ? null
            : mapped == method.MethodDesc && ((int)definition.ImplAttributes & 0x2000) != 0;
    }

    // A frame ClrMD reads no method of, or a method of a class that no metadata defines, which the runtime names DynamicClass.
    private static bool IsDynamic(DumpSession session, ClrStackFrame frame) =>
        frame is { Kind: ClrStackFrameKind.ManagedMethod } && (frame.Method is null || StackReport.DynamicMethodAt(session.Dac, frame) is not null);

    [Theory]
    [MemberData(nameof(Cases))]
    public void Frames_hold_the_arguments_and_locals_their_stack_memory_holds(string id)
    {
        var corpusCase = CorpusCase.Load(id);
        using DumpSession session = Open(corpusCase);
        using OpenDump dump = corpusCase.Open();
        IDataReader memory = dump.Runtime.DataTarget.DataReader;
        bool read = !corpusCase.IsNetFramework && memory.Architecture == System.Runtime.InteropServices.Architecture.X64;
        int homes = 0;
        int named = 0;
        foreach (ClrThread thread in dump.Runtime.Threads.Where(t => t.IsAlive).DistinctBy(t => t.ManagedThreadId))
        {
            StackReport report = StackReport.Read(session, thread.ManagedThreadId, new StackOptions { Top = 0 }, TestContext.Current.CancellationToken);
            ThreadFrame[] items = [.. report.Frames!.Items];
            // The library walks nothing where the one managed frame is that of a method in native code whose unwind information the dump lacks.
            bool walked = read && (!ThreadWalk.IsManagedCallerOnly(session.Runtime!.Threads.First(t => t.OSThreadId == thread.OSThreadId)) || session.Dac!.Frames(thread.OSThreadId) is not (null or []));
            // Nor does either library walk anything of a thread whose code the dump lacks.
            bool noted = items.Any(static f => f.Kind != FrameKind.Native) ? !walked : read && CorpusCase.LacksItsCode(thread) && session.Dac!.Frames(thread.OSThreadId) is null;
            Assert.True(noted == report.VariablesNote is not null, report.VariablesNote);
            foreach (ThreadFrame frame in items)
            {
                if (!walked || frame.Kind is FrameKind.Runtime or FrameKind.Native)
                {
                    Assert.Equal((null, null, null), (frame.Arguments, frame.Locals, frame.VariablesNote));
                    continue;
                }

                string where = $"Thread {thread.ManagedThreadId}, frame {frame.Index} {frame.Name}";
                if (frame.VariablesNote is FrameVariablesNote.VariablesNotRead)
                {
                    Assert.Equal((null, null), (frame.Arguments, frame.Locals));
                    continue;
                }

                // The arguments are this, then the parameters the signature declares.
                Assert.True(frame.VariablesNote is null or FrameVariablesNote.LocalsNotRead or FrameVariablesNote.AsyncWrapper, $"{where}: {frame.VariablesNote}");
                Assert.Equal(frame.IlOffsetNote is IlOffsetNote.AsyncWrapper, frame.VariablesNote is FrameVariablesNote.AsyncWrapper);
                Assert.True(frame.VariablesNote is null || frame.Locals is null, $"{where}: {frame.VariablesNote}, with locals.");
                // A dynamic method, which ClrMD does not name, is static: the runtime's name of it gives its parameters.
                ClrMethod? method = dump.Runtime.GetMethodByInstructionPointer(Address(frame.InstructionPointer));
                string? signature = method is null ? frame.Method?.Signature : method.Signature;
                // A method without metadata, such as an IL stub, has no attributes; the library names its this.
                bool isStatic = method is null || ((method.MetadataToken & 0x00FFFFFF) != 0
                    ? (method.Attributes & System.Reflection.MethodAttributes.Static) != 0
                    : frame.Arguments is not [{ Name: "this" }, ..]);
                int declared = FrameStateReader.ParameterTypes(signature ?? string.Empty).Length + (isStatic ? 0 : 1);
                Assert.True(declared == frame.Arguments!.Count, $"{where}: {signature} declares {declared} arguments, the library read {frame.Arguments.Count}.");
                if (!isStatic)
                {
                    Assert.Equal(("this", method!.Type.DisplayName), (frame.Arguments[0].Name, frame.Arguments[0].Type));
                }

                foreach (FrameVariable variable in frame.Arguments.Concat(frame.Locals ?? []))
                {
                    if (!variable.Available)
                    {
                        Assert.Equal((null, false, null, null, null, null), (variable.Home, variable.InRegister, variable.Value, variable.Address, variable.ObjectType, variable.Fields));
                        continue;
                    }

                    Assert.True(variable is not { Kind: ObjectValueKind.Struct, Home: { } place } || memory.Read(Address(place), out byte _), $"{where}: nothing is at the home of {variable}.");

                    // A reference, or the ref a struct's method has to its struct, is the pointer its home holds; the type
                    // is that of the object the heap has there.
                    if (variable.Home is { } home && (variable.Kind == ObjectValueKind.Reference || variable is { Kind: ObjectValueKind.Struct, Value: not null }))
                    {
                        ulong held = memory.ReadPointer(Address(home));
                        Assert.True(held == (variable.Kind == ObjectValueKind.Reference ? (variable.Address is { } a ? Address(a) : 0) : Address(variable.Value!)), $"{where}: {variable} holds 0x{held:x}.");
                        Assert.Equal(variable.Address is { } at ? dump.Heap.GetObject(Address(at)).Type?.DisplayName : null, variable.ObjectType);
                        homes++;
                    }
                }

                // The program waits in ScenarioHost.Run(string name), whose locals its PDB names.
                if (frame is { Name: "DumpMiner.Corpus.ScenarioHost.Run", Source: not null, Locals: { } locals })
                {
                    // On Windows the dump can hold no object at the address the argument's home holds.
                    FrameVariable name = Assert.Single(frame.Arguments, a => a.Name == "name");
                    Assert.True(name.ObjectType is not null || corpusCase.Labels["dump"]!["os"]!.GetValue<string>() == "windows", $"{where}: no string at {name.Address}.");
                    if (name.ObjectType is not null)
                    {
                        Assert.Equal(corpusCase.Scenario, dump.Heap.GetObject(Address(name.Address!)).AsString());
                    }

                    FrameVariable scenario = Assert.Single(locals, l => l.Name == "scenario");
                    // The dump that .NET writes at a crash holds what names a local's type only where the runtime's own walk
                    // gets to the frame, which it does not from the runtime's code that damaged-reference crashed in.
                    string? Named(string type) => corpusCase.Scenario == "damaged-reference" ? null : type;
                    Assert.Equal((Named("DumpMiner.Corpus.Scenario"), ObjectValueKind.Reference), (scenario.Type, scenario.Kind));
                    Assert.Equal("DumpMiner.Corpus.Scenario", dump.Heap.GetObject(Address(scenario.Address!)).Type!.BaseType!.DisplayName);
                    Assert.Equal(Named("DumpMiner.Corpus.ScenarioContext"), Assert.Single(locals, l => l.Name == "context").Type);
                    named++;
                }
            }
        }

        Assert.True(!read || homes > 0, $"No reference of {id} has a home on the stack.");
        // A heap dump of Windows can lack the IL headers that list a method's locals.
        Assert.True(!read || named > 0 || !corpusCase.IsCorpusProgram || corpusCase.Labels["dump"]!["os"]!.GetValue<string>() == "windows", $"No frame of {id} is ScenarioHost.Run with named locals.");
    }

    // As in a heap dump that .NET 10 writes on Windows, which lacks what comes before the code of some methods.
    [Theory]
    [MemberData(nameof(DeadlockCases))]
    public void A_stack_ends_where_the_dump_lacks_the_code_of_the_caller_and_says_so(string id)
    {
        Assert.SkipUnless(OperatingSystem.IsLinux() && RuntimeInformation.ProcessArchitecture == Architecture.X64, "Memory is taken out of a Linux core only, and DumpMiner walks stacks with the runtime's library on x64.");
        CorpusCase corpusCase = CorpusCase.Load(id);
        string copy = Path.Combine(Path.GetTempPath(), $"dumpminer-{Guid.NewGuid():N}.dmp");
        try
        {
            int thread;
            ulong code;
            ThreadFrame[] whole;
            using (DumpSession session = Open(corpusCase))
            {
                (thread, ClrMethod caller) = session.Runtime!.Threads
                    .SelectMany(static t => ThreadWalk.Frames(t).Select(static f => f.Method).OfType<ClrMethod>().Select(m => (t.ManagedThreadId, Method: m)))
                    .First(static f => f.Method.Name?.Contains("<StartThread>", StringComparison.Ordinal) == true);
                code = caller.HotColdInfo.HotStart;
                whole = [.. StackReport.Read(session, thread, new StackOptions { Top = 0 }, TestContext.Current.CancellationToken).Frames!.Items];
            }

            File.Copy(corpusCase.DumpPath, copy);
            DumpMemory.Hide(copy, [(code - sizeof(ulong), code)]);
            using var lacking = DumpSession.Open(copy, corpusCase.OpenOptions, TestContext.Current.CancellationToken);
            ThreadFrame[] shown = [.. StackReport.Read(lacking, thread, new StackOptions { Top = 0 }, TestContext.Current.CancellationToken).Frames!.Items];

            Assert.DoesNotContain(whole, static f => f.UnwindNote == UnwindNote.CallerMemoryMissing);

            // Not by name: another test can fetch the symbols of the runtime's native functions between the two reads.
            Assert.Equal(whole.TakeWhile(static f => !f.Name.Contains("<StartThread>", StringComparison.Ordinal)).Select(static f => (f.InstructionPointer, f.StackPointer)), shown.Select(static f => (f.InstructionPointer, f.StackPointer)));
            Assert.Equal(UnwindNote.CallerMemoryMissing, shown[^1].UnwindNote);
        }
        finally
        {
            File.Delete(copy);
        }
    }

    [Theory]
    [MemberData(nameof(Cases))]
    public void Frames_of_the_program_name_a_line_of_its_sources(string id)
    {
        var corpusCase = CorpusCase.Load(id);
        using DumpSession session = Open(corpusCase);
        using OpenDump dump = corpusCase.Open();

        HashSet<int> withoutCode = [.. session.Runtime!.Threads.Where(t => t.IsAlive && CorpusCase.LacksItsCode(t)).Select(static t => t.ManagedThreadId)];
        (int Thread, ThreadFrame Frame)[] frames = [.. dump.Runtime.Threads.Where(t => t.IsAlive).DistinctBy(t => t.ManagedThreadId)
            .SelectMany(t => StackReport.Read(session, t.ManagedThreadId, new StackOptions { Top = 0 }, TestContext.Current.CancellationToken).Frames!.Items.Select(f => (Thread: t.ManagedThreadId, Frame: f)))
            .Where(f => f.Frame.Kind == FrameKind.Managed && f.Frame.Module == corpusCase.ProgramFile)];
        ThreadFrame[] program = [.. frames.Select(static f => f.Frame)];
        ThreadFrame[] own = [.. program.Where(f => f.IlOffset is not null)];

        // The runtime's library maps every frame of the program, including those that run another version of the code,
        // such as one compiled to replace a long-running loop.
        Assert.All(frames, f => Assert.False(
            f.Frame.IlOffsetNote is IlOffsetNote.OtherCode || (f.Frame.IlOffsetNote is IlOffsetNote.MapNotRead && !withoutCode.Contains(f.Thread) && !LacksMap(f.Frame)),
            $"{f.Frame.Name} at {f.Frame.InstructionPointer}: {f.Frame.IlOffsetNote}."));
        Assert.True(own.Length > 0 || Array.TrueForAll(program, LacksMap));
        Assert.All(own, frame =>
        {
            // The compiler gives no line to the code that starts an async method's state machine, whose MoveNext it called.
            if (frame.SourceNote is SourceNote.NoSequencePoint)
            {
                // Nor to the members that it writes for a record.
                int dot = frame.Name.LastIndexOf('.');
                if (frame.Name[dot..] is ".GetHashCode" or ".Equals")
                {
                    return;
                }

                Assert.Contains(program, f => f.Name.StartsWith($"{frame.Name[..dot]}+<{frame.Name[(dot + 1)..]}>d__", StringComparison.Ordinal) && f.Name.EndsWith(".MoveNext", StringComparison.Ordinal));
                return;
            }

            SourceLocation source = Assert.IsType<SourceLocation>(frame.Source);
            string file = RepositoryFiles.SourceOf(source.File);
            Assert.True(File.Exists(file), $"{frame.Name} names {source.File}, which does not exist.");
            Assert.InRange(source.Line, 1, File.ReadLines(file).Count());
            Assert.True(source.Column >= 1);
        });

        bool LacksMap(ThreadFrame frame) => OperatingSystem.IsWindows() && CorpusCase.LaterCode(session, Address(frame.InstructionPointer), Address(frame.Method!.MethodDesc!)) is not null;
    }

    [Theory]
    [MemberData(nameof(Cases))]
    public void Frames_come_a_page_at_a_time_and_an_unknown_thread_is_an_error(string id)
    {
        var corpusCase = CorpusCase.Load(id);
        using DumpSession session = Open(corpusCase);
        int[] ids = [.. session.Runtime!.Threads.Select(t => t.ManagedThreadId)];
        int busiest = session.Runtime.Threads.Where(t => t.IsAlive).MaxBy(t => ThreadWalk.Frames(t).Count())!.ManagedThreadId;

        CancellationToken cancellationToken = TestContext.Current.CancellationToken;
        StackFrames all = StackReport.Read(session, busiest, new StackOptions { Top = 0 }, cancellationToken).Frames!;
        StackFrames page = StackReport.Read(session, busiest, new StackOptions { Skip = 1, Top = 2 }, cancellationToken).Frames!;
        StackFrames past = StackReport.Read(session, busiest, new StackOptions { Skip = all.Total + 1 }, cancellationToken).Frames!;

        Assert.Equal(all.Items.Skip(1).Take(2).Select(Text), page.Items.Select(Text));
        Assert.Equal((all.Total, 1, all.Total > 3), (page.Total, page.Skip, page.Truncated));
        Assert.Equal((all.Total, false), (past.Total, past.Truncated));
        Assert.Empty(past.Items);
        int unknown = ids.Max() + 1;
        Assert.Equal(unknown, Assert.Throws<UnknownThreadException>(() => StackReport.Read(session, unknown, new StackOptions(), cancellationToken)).ManagedThreadId);
    }

    // Offline, as the corpus runs DumpMiner: only PDBs on this machine count.
    [Theory]
    [MemberData(nameof(Cases))]
    public void The_runtime_s_library_is_asked_for_IL_offsets_directly(string id)
    {
        var corpusCase = CorpusCase.Load(id);
        using DumpSession session = Open(corpusCase);

        if (corpusCase.IsNetFramework)
        {
            Assert.Null(session.Dac);
            Assert.StartsWith("The runtime is older than .NET 5", session.DacFailure, StringComparison.Ordinal);
            return;
        }

        Assert.True(session.Dac is not null, session.DacFailure);
        Assert.Null(session.Dac.IlOffset(0));
    }

    // The map of the code that a method has now is read at once, and only that of older code byte by byte.
    [Theory]
    [MemberData(nameof(Cases))]
    public void The_map_from_code_to_IL_is_what_the_library_says_of_each_byte(string id)
    {
        const int MaxMethods = 25;
        const ulong MaxSize = 4096;
        var corpusCase = CorpusCase.Load(id);
        using DumpSession session = Open(corpusCase);
        if (session.Dac is not { } dac)
        {
            return;
        }

        IEnumerable<ulong> stops = session.Runtime!.Threads.SelectMany(static t => t.EnumerateStackTrace().Take(100)).Where(static f => f.Method is not null).Select(static f => f.InstructionPointer);
        foreach ((ulong stop, (ulong start, ulong size)) in stops.Select(s => (s, NativeCode.Regions(session, s) is [var first, ..] ? first : default)).DistinctBy(static c => c.Item2)
            .Where(static c => c.Item2.Size is > 0 and <= MaxSize).Take(MaxMethods))
        {
            (ulong Start, int Offset)[] told = [.. Enumerable.Range(0, (int)size).SelectMany(i => dac.IlOffsets(start + (ulong)i, 1, stop))];
            IReadOnlyList<(ulong Start, int Offset)> map = dac.IlOffsets(start, size, stop);
            if (session.Target.DataReader.TargetPlatform != OSPlatform.Windows)
            {
                Assert.Equal(told.Where((at, i) => i == 0 || told[i - 1].Offset != at.Offset), map);
            }
            else if (map.Count > 0)
            {
                // A heap dump of Windows can lack what tells the library the method of an address. The whole map does not need that.
                Assert.All(told, at => Assert.Equal(at.Offset, map.Last(m => m.Start <= at.Start).Offset));
            }
            else
            {
                Assert.True((ulong)told.Length < size);
            }
        }
    }

    // A small dump lacks what tells the library the method of most bytes, so the map of code that a method no longer runs can be lost. So
    // does a heap dump of Windows, which can lack that of code of which the small one has it.
    [Theory]
    [MemberData(nameof(CorpusCase.VariantIds), MemberType = typeof(CorpusCase))]
    public void The_map_that_a_small_dump_gives_is_that_of_the_whole_dump(string id)
    {
        (CorpusCase corpusCase, DumpVariant variant) = CorpusCase.LoadVariant(id);
        using DumpSession whole = Open(corpusCase);
        using DumpSession small = DumpSession.Open(variant.Path, corpusCase.OpenOptions, TestContext.Current.CancellationToken);
        Assert.SkipWhen(whole.Dac is null || small.Dac is null, whole.DacFailure ?? small.DacFailure ?? "No data access library.");

        ulong[] stops = [.. small.Runtime!.Threads.SelectMany(static t => t.EnumerateStackTrace().Take(100)).Where(static f => f.Method is not null).Select(static f => f.InstructionPointer).Distinct()];
        Assert.All(stops, stop => Assert.All(NativeCode.Regions(whole, stop), code =>
        {
            IReadOnlyList<(ulong Start, int Offset)> map = small.Dac.IlOffsets(code.Start, code.Size, stop), known = whole.Dac.IlOffsets(code.Start, code.Size, stop);
            Assert.True(map.Count == 0 || (OperatingSystem.IsWindows() && known.Count == 0) || map.SequenceEqual(known),
                $"{corpusCase.Id}: the map of the code at {stop:x} is another one in {Path.GetFileName(variant.Path)}: {string.Join(' ', map)} and not {string.Join(' ', known)}.");
        }));
    }

    /// <summary>
    /// The library finds the method of an address by the runtime's map of where code starts, of which a heap dump of Windows and a
    /// minidump have only what the walk of the stacks read. The map from older code to IL is read byte by byte, and is none where one is
    /// lacking.
    /// </summary>
    [Theory]
    [MemberData(nameof(Cases))]
    public void The_map_of_code_is_whole_or_none_where_the_dump_lacks_most_of_what_finds_a_method(string id)
    {
        Assert.SkipUnless(OperatingSystem.IsLinux(), "Memory is taken out of a Linux core only.");
        var corpusCase = CorpusCase.Load(id);
        string copy = Path.Combine(Path.GetTempPath(), $"dumpminer-{Guid.NewGuid():N}.dmp");
        try
        {
            using DumpSession whole = Open(corpusCase);
            IDataReader memory = whole.Target.DataReader;
            (ClrMethod Method, ulong Stop, ulong Start, ulong Size)[] codes =
            [
                .. from frame in whole.Runtime!.Threads.SelectMany(static t => t.EnumerateStackTrace().Take(100))
                   where frame.Method is not null
                   from code in NativeCode.Regions(whole, frame.InstructionPointer).Take(1)
                   where frame.InstructionPointer - code.Start < code.Size
                   select (frame.Method, frame.InstructionPointer, code.Start, code.Size),
            ];
            var older = codes.Where(static c => c.Method.NativeCode != c.Start).DistinctBy(static c => c.Stop).ToArray();
            Assert.SkipWhen(older.Length == 0, $"No frame of {id} runs code that its method no longer has.");
            File.Copy(corpusCase.DumpPath, copy);
            // The library makes sure of a method by the code that it had first.
            (ulong Start, ulong End)[] kept = [.. codes.Select(static c => (c.Start, c.Stop)), .. codes.Select(c => whole.Dac!.CodeVersions(c.Method.MethodDesc)).OfType<IReadOnlyList<DacCodeVersion>>().Where(static v => v.Count > 0).Select(static v => (v[0].Start, v[0].Start))];
            DumpMemory.Hide(copy, whole.Runtime.EnumerateJitManagers().SelectMany(m => CodeStarts(memory, m)).SelectMany(m => m.Without(kept)));

            using DumpSession lacking = DumpSession.Open(copy, corpusCase.OpenOptions, TestContext.Current.CancellationToken);

            var maps = older.Select(c => (c.Stop, Whole: whole.Dac!.IlOffsets(c.Start, c.Size, c.Stop), Lacking: lacking.Dac!.IlOffsets(c.Start, c.Size, c.Stop))).ToArray();
            Assert.All(maps, m => Assert.True(m.Lacking is [] || m.Lacking.SequenceEqual(m.Whole), $"The map of the code at {m.Stop:x} is another one."));
            Assert.All(older, c => Assert.Equal(whole.Dac!.IlOffset(c.Stop), lacking.Dac!.IlOffset(c.Stop)));
            Assert.SkipUnless(maps.Any(static m => m is { Whole: not [], Lacking: [] }), $"The library still knows all code of {id} as what the methods run now.");
        }
        finally
        {
            File.Delete(copy);
        }
    }

    // The map of each code heap that a manager of compiled code has: four bits for each 32 bytes from an address on. The runtime
    // chains the heaps: the next one, the heap, where its code starts and ends, where the map starts, and the map.
    private static IEnumerable<CodeStartMap> CodeStarts(IDataReader memory, ClrJitManager manager)
    {
        ulong[] heaps = [.. manager.EnumerateNativeHeaps().Select(static h => h.MemoryRange.Start)];
        ulong first = Enumerable.Range(0, 64).Select(i => memory.ReadPointer(manager.Address + ((ulong)i * 8)))
            .FirstOrDefault(p => p != 0 && heaps.Any(h => memory.ReadPointer(p + 0x10) is var start && start >= h && start - h < 0x1000));
        for (ulong heap = first; heap != 0; heap = memory.ReadPointer(heap))
        {
            yield return new CodeStartMap(memory.ReadPointer(heap + 0x20), memory.ReadPointer(heap + 0x18), memory.ReadPointer(heap + 0x28));
        }
    }

    private readonly record struct CodeStartMap(ulong Base, ulong End, ulong Map)
    {
        private const ulong BytesOfEntry = 256;

        // The parts of the map but those of some code.
        public IEnumerable<(ulong Start, ulong End)> Without((ulong Start, ulong End)[] kept)
        {
            for (ulong code = Base; code < End; code += BytesOfEntry)
            {
                if (!kept.Any(k => k.Start < code + BytesOfEntry && k.End >= code))
                {
                    ulong entry = Map + ((code - Base) / BytesOfEntry * sizeof(uint));
                    yield return (entry, entry + sizeof(uint));
                }
            }
        }
    }

    private static DumpSession Open(CorpusCase corpusCase) =>
        DumpSession.Open(corpusCase.DumpPath, corpusCase.OpenOptions with { Symbols = new SymbolStoreOptions { Offline = true } }, TestContext.Current.CancellationToken);

    private static ulong Address(string hex) => Convert.ToUInt64(hex, 16);

    // A frame's values and its roots', which a record compares by reference.
    private static string Text(ThreadFrame frame) => $"{frame with { Roots = null }} {string.Join("; ", frame.Roots ?? [])}";
}
