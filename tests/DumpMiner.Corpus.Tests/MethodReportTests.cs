// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Buffers.Binary;
using System.Globalization;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using System.Reflection.PortableExecutable;
using System.Runtime.InteropServices;
using DumpMiner.Analysis;
using DumpMiner.Dumps;
using DumpMiner.Modules;
using Microsoft.Diagnostics.Runtime;

namespace DumpMiner.Tests.Corpus;

/// <summary>
/// The method report of every method on a corpus dump's stacks must hold the IL the module defines, byte for byte, with
/// the same header, locals and exception clauses as System.Reflection.Metadata reads from the module's file.
/// </summary>
public sealed class MethodReportTests
{
    public static TheoryData<string> Cases => CorpusCase.Ids();

    public static TheoryData<string> WebCases => [.. CorpusCase.IdsOf("aspnetcore-sync-over-async"), .. CorpusCase.IdsOf("http-clients-shared")];

    [Theory]
    [MemberData(nameof(Cases))]
    public void Every_stack_method_reads_with_the_il_of_its_module_file(string id)
    {
        var corpusCase = CorpusCase.Load(id);
        using DumpSession session = DumpSession.Open(corpusCase.DumpPath, corpusCase.OpenOptions, TestContext.Current.CancellationToken);
        ClrRuntime runtime = Assert.IsType<ClrRuntime>(session.Runtime);
        // A transition frame, such as a call into native code, names a method but its instruction pointer is elsewhere.
        List<(ClrMethod Method, ulong InstructionPointer)> frames = [.. runtime.Threads
            .SelectMany(static t => ThreadWalk.Frames(t).Take(ClrMapping.MaxFrames))
            .Where(static f => f.Kind == ClrStackFrameKind.ManagedMethod && f.Method is not null && f.InstructionPointer != 0)
            .Select(static f => (f.Method!, f.InstructionPointer))
            .DistinctBy(static f => f.Item1.MethodDesc)];
        Assert.NotEmpty(frames);

        int compared = 0;
        foreach ((ClrMethod method, ulong ip) in frames)
        {
            MethodReport byHandle = MethodReport.Read(session, method.MethodDesc);
            MethodReport byCode = MethodReport.Read(session, ip);
            Assert.Equal(MethodFoundBy.MethodDesc, byHandle.FoundBy);
            Assert.Equal(MethodFoundBy.InstructionPointer, byCode.FoundBy);
            Assert.Equal(byHandle.Method, byCode.Method);
            Assert.Equal(ClrMapping.Method(method), byHandle.Method);
            if (byHandle.Code.Count == 0)
            {
                Assert.NotNull(byHandle.CodeNote);
                Assert.Equal(byHandle.CodeNote, byCode.CodeNote);
                Assert.Empty(byHandle.ILToNative);
                Assert.Null(byHandle.ILToNativeNote);
            }
            else
            {
                Assert.Null(byHandle.CodeNote);
                // A frame can run an earlier version of the code than the one the runtime records.
                Assert.Equal(byHandle.Code.Any(r => InRegion(r, ip)), byCode.CodeNote is null);
                Assert.Equal(byHandle.ILToNative.Count == 0, byHandle.ILToNativeNote is not null);
                Assert.All(byHandle.ILToNative, e => Assert.Contains(byHandle.Code, r => InRegion(r, Address(e.Start))));
            }

            string? file = method.Type.Module.Name;
            if (method.GetILInfo() is not { Address: not 0 } info || file is null || !File.Exists(file))
            {
                continue;
            }

            using var pe = new PEReader(File.OpenRead(file));
            MetadataReader metadata = pe.GetMetadataReader();
            int rva = metadata.GetMethodDefinition(MetadataTokens.MethodDefinitionHandle(method.MetadataToken & 0xFFFFFF)).RelativeVirtualAddress;
            MethodBodyBlock expected = pe.GetMethodBody(rva);
            // A method whose IL a profiler replaced reports the module's IL apart; a ReJIT version without IL of its own
            // runs the module's.
            MethodIL runs = Assert.IsType<MethodIL>(byHandle.IL, exactMatch: true);
            MethodIL il = runs.Origin is MethodILOrigin.Profiler or MethodILOrigin.Rejit ? byHandle.ModuleIL ?? runs : runs;
            Assert.Equal(runs.Origin is MethodILOrigin.Profiler or MethodILOrigin.Rejit && runs.Address != il.Address, byHandle.ModuleIL is not null);
            Assert.Null(byHandle.ILNote);

            compared++;
            // A Windows heap dump holds no module images: the IL then comes from the module's file.
            if (MethodBodyReader.ReadFromDump(session.Target.DataReader.Read, info) is { } bytes)
            {
                Assert.Equal(ModuleFileSource.Dump, il.Source);
                PEMemoryBlock section = pe.GetSectionData(rva);
                Assert.Equal(section.GetContent(0, bytes.Length), bytes);
            }

            Assert.Equal(expected.GetILBytes()!.Length, il.SizeBytes);
            Assert.Equal(Convert.ToHexStringLower(expected.GetILBytes()!), string.Concat(il.Instructions.Select(static i => i.Bytes)));
            Assert.Equal(expected.MaxStack, il.MaxStack);
            Assert.Equal(expected.LocalVariablesInitialized, il.InitLocals);
            Assert.Equal(expected.LocalSignature.IsNil ? null : ILNames.Token(MetadataTokens.GetToken(expected.LocalSignature)), il.LocalSignature);
            Assert.Equal(
                expected.ExceptionRegions.Select(static r => (r.Kind.ToString(), r.TryOffset, r.TryLength, r.HandlerOffset, r.HandlerLength)),
                il.ExceptionClauses.Select(static c => (c.Kind.ToString(), c.TryOffset, c.TryLength, c.HandlerOffset, c.HandlerLength)));
            Assert.All(il.ExceptionClauses.Where(static c => c.Kind == ExceptionClauseKind.Catch), static c => Assert.DoesNotMatch("^0x", c.CatchType!));
            if (!expected.LocalSignature.IsNil)
            {
                Assert.Equal(metadata.GetStandaloneSignature(expected.LocalSignature).DecodeLocalSignature(new LocalCounter(), null).Length, il.Locals.Count);
            }

            AssertInstructionsCoverTheCode(il);
            AssertStoredAsDecoded(il);
        }

        Assert.True(compared > 0, "No method on the stacks has IL and a module file on this machine to compare it with.");
    }

    [Theory]
    [MemberData(nameof(Cases))]
    public void Every_stack_method_has_the_runtimes_records_of_the_code_it_gives(string id)
    {
        var corpusCase = CorpusCase.Load(id);
        using DumpSession session = DumpSession.Open(corpusCase.DumpPath, corpusCase.OpenOptions, TestContext.Current.CancellationToken);
        ClrRuntime runtime = Assert.IsType<ClrRuntime>(session.Runtime);
        List<(ClrMethod Method, ulong InstructionPointer)> frames = [.. runtime.Threads
            .SelectMany(static t => ThreadWalk.Frames(t).Take(ClrMapping.MaxFrames))
            .Where(static f => f.Kind == ClrStackFrameKind.ManagedMethod && f.Method is not null && f.InstructionPointer != 0)
            .Select(static f => (f.Method!, f.InstructionPointer))
            .DistinctBy(static f => f.Item1.MethodDesc)];
        Assert.NotEmpty(frames);

        int clauses = 0, expected = 0, typed = 0, lacked = 0, linked = 0, mapped = 0;
        string? traceable = null;
        foreach ((ClrMethod method, ulong ip) in frames)
        {
            MethodReport report = MethodReport.Read(session, ip);
            if (session.Dac is null)
            {
                // Dumps of .NET Framework: each record says why it is missing.
                Assert.Null(report.CodeHeader);
                Assert.Null(report.CodeVersions);
                Assert.Null(report.NativeExceptionClauses);
                Assert.All((string?[])[report.CodeHeaderNote, report.CodeVersionsNote, report.NativeExceptionClausesNote], static n => Assert.StartsWith("DumpMiner reads these records through", n, StringComparison.Ordinal));
                continue;
            }

            IReadOnlyList<CodeVersion> versions = Assert.IsAssignableFrom<IReadOnlyList<CodeVersion>>(report.CodeVersions);
            Assert.Null(report.CodeVersionsNote);
            Assert.True(versions.Count(static v => v.HoldsAddress) <= 1, $"{method.Name}: more than one version holds {Hex.Address(ip)}.");
            if (report.Code.Count == 0)
            {
                Assert.Null(report.CodeHeader);
                Assert.Null(report.NativeExceptionClauses);
                Assert.NotNull(report.CodeHeaderNote);
                Assert.NotNull(report.NativeExceptionClausesNote);
                continue;
            }

            // The header is that of the code the report gives, and the version the runtime calls now is that code.
            NativeCodeHeader header = Assert.IsType<NativeCodeHeader>(report.CodeHeader);
            Assert.Null(report.CodeHeaderNote);
            Assert.Equal(report.Code[0].Start, header.Start);
            Assert.Equal(report.Code.Sum(static r => (long)r.SizeBytes), (long)header.SizeBytes);
            if (versions.SingleOrDefault(static v => v.Current) is { } current)
            {
                Assert.Equal(header.Start, current.Start);
                Assert.Equal(header.SizeBytes, current.SizeBytes);
                // A frame runs the current code, or an earlier version the runtime still keeps.
                Assert.Equal(report.Code.Any(r => InRegion(r, ip)), current.HoldsAddress);
            }

            // Heap dumps of Windows and macOS can lack them, as SOS's ehinfo finds; the SOS agreement test checks it does.
            if (report.NativeExceptionClauses is null && !OperatingSystem.IsLinux())
            {
                Assert.Equal("The dump lacks the exception handling clauses the runtime keeps of the method's native code.", report.NativeExceptionClausesNote);
                lacked++;
                continue;
            }

            IReadOnlyList<NativeExceptionClause> native = Assert.IsAssignableFrom<IReadOnlyList<NativeExceptionClause>>(report.NativeExceptionClauses);
            Assert.Null(report.NativeExceptionClausesNote);
            foreach (NativeExceptionClause clause in native)
            {
                Assert.All(
                    (string?[])[clause.TryStart, clause.TryEnd, clause.HandlerStart, clause.HandlerEnd, clause.FilterStart],
                    a => Assert.True(a is null || report.Code.Any(r => InRegion(r, Address(a)) || Address(a) == Address(r.Start) + (ulong)r.SizeBytes), $"{method.Name}: {a} is outside its code."));
                Assert.Equal(clause.Kind == ExceptionClauseKind.Filter, clause.FilterStart is not null);
                Assert.Equal(clause.Kind == ExceptionClauseKind.Catch, clause.CatchType is not null);
                // A clause can say what it catches without a token, as those of an async method's precompiled wrapper do.
                Assert.NotEqual("0x00000000", clause.CatchType);
            }

            // Clauses can outnumber those of the IL: since .NET 10 the JIT compiler inlines methods with clauses. Where
            // they are the IL's, in its order, they handle the same types; the IL names a type with its assembly, as
            // [System.Runtime]System.FormatException.
            NativeExceptionClause[] own = [.. native.Where(static c => !c.Duplicate)];
            if (report.IL is { } il && own.Select(static c => c.Kind).SequenceEqual(il.ExceptionClauses.Select(static c => c.Kind)))
            {
                Assert.All(own.Zip(il.ExceptionClauses).Where(static p => p.First is { CatchType: not null, CatchesAll: false }), p => Assert.True(
                    p.Second.CatchType == p.First.CatchType || p.Second.CatchType!.EndsWith($"]{p.First.CatchType}", StringComparison.Ordinal),
                    $"{method.Name}: the native clause catches {p.First.CatchType}, the IL's {p.Second.CatchType}."));
                typed += own.Count(static c => c is { CatchType: not null, CatchesAll: false });

                // Each clause the IL-to-native map leads back to is the IL's clause in the same place.
                Assert.All(own.Select(static (c, i) => (Clause: c, Index: i)).Where(static p => p.Clause.ILClause is not null), p => Assert.Equal(p.Index, p.Clause.ILClause));
            }

            // A fault can be a finally the JIT compiler copied into every way out of its protected block.
            Assert.All(native.Where(static c => c.ILClause is not null), c => Assert.Contains(
                report.IL!.ExceptionClauses[c.ILClause!.Value].Kind,
                c.Kind == ExceptionClauseKind.Fault ? (ExceptionClauseKind[])[ExceptionClauseKind.Fault, ExceptionClauseKind.Finally] : [c.Kind]));
            linked += native.Count(static c => c.ILClause is not null);
            // Without the IL-to-native map, as for compiled code in heap dumps of .NET 10 on Windows, no native clause can be
            // traced to its IL clause; nor can one the JIT compiler inlined from a method whose IL has none, as precompiled
            // code such as Thread.StartCallback holds.
            Assert.True(report.ILToNative.Count > 0 || native.All(static c => c.ILClause is null));
            if (report.ILToNative.Count > 0 && report.IL is { ExceptionClauses.Count: > 0 })
            {
                mapped += native.Count;
                traceable ??= $"{method.Signature} ({report.Compilation}, {report.ILToNative.Count(static e => e.ILOffset is not null)} of {report.ILToNative.Count} map entries lead to IL)";
            }

            expected += report.IL is { ExceptionClauses.Count: > 0 } && report.Compilation == MethodCompilation.Jit ? 1 : 0;
            clauses += native.Count;
        }

        // The JIT compiler keeps the clauses of quickly compiled code, and the map from IL leads back to their IL clauses.
        Assert.True(expected == 0 || clauses > 0, $"No native clause on {id}, although {expected} compiled methods have clauses in their IL.");
        Assert.True(mapped == 0 || linked > 0, $"No native clause on {id} was linked to its IL clause, although {mapped} are in methods with an IL-to-native map and IL clauses, such as {traceable}.");
        // The handled exception was caught by type, by a method the program's module only refers to.
        Assert.True(id != "handled-exception.net11.0" || typed > 0 || lacked > 0, "No catch clause of a named type was compared.");
    }

    [Theory]
    [MemberData(nameof(Cases))]
    public void A_method_the_runtime_gives_no_il_reads_it_from_its_module_file_at_the_address_the_runtime_would(string id)
    {
        var corpusCase = CorpusCase.Load(id);
        using DumpSession session = DumpSession.Open(corpusCase.DumpPath, corpusCase.OpenOptions, TestContext.Current.CancellationToken);
        ClrRuntime runtime = Assert.IsType<ClrRuntime>(session.Runtime);

        int located = 0, read = 0, noLayout = 0, noFile = 0;
        foreach (ClrModule module in runtime.EnumerateModules().Where(static m => !m.IsDynamic))
        {
            var sources = new ModuleSources(session, module);
            if (sources.Layout() is not { } layout)
            {
                noLayout++;
                continue;
            }

            if (sources.File() is not { } file)
            {
                noFile++;
                continue;
            }

            using var pe = new PEReader(File.OpenRead(file.Path));
            MetadataReader metadata = pe.GetMetadataReader();
            int readHere = 0;
            foreach (ClrMethod method in module.EnumerateTypeDefToMethodTableMap()
                .Select(m => runtime.GetTypeByMethodTable(m.MethodTable))
                .SelectMany(static t => t?.Methods ?? [])
                .DistinctBy(static m => m.MethodDesc)
                // A type lists the methods it inherits too: by its handle, a method's type is the one that declares it.
                .Select(m => runtime.GetMethodByHandle(m.MethodDesc))
                .Where(m => m?.Type.Module == module && (m.MetadataToken & 0xFFFFFF) != 0)
                .Select(static m => m!))
            {
                MethodDefinition definition = metadata.GetMethodDefinition(MetadataTokens.MethodDefinitionHandle(method.MetadataToken & 0xFFFFFF));
                if (method.GetILInfo() is { Address: not 0 } info)
                {
                    // Where the runtime says the IL is: the address computed for the IL the dump lacks must be the same.
                    Assert.Equal(Hex.Address(info.Address), Hex.Address(MethodBodyReader.CodeAddress(module, layout, pe, definition.RelativeVirtualAddress, definition.RelativeVirtualAddress) ?? 0));
                    located++;
                    continue;
                }

                // Each read copies the module's metadata out of the dump: a few methods of each module are enough.
                if (readHere++ >= 20)
                {
                    continue;
                }

                // The IL the module defines, also of a method a profiler gave other IL to run.
                (MethodIL? il, string? note, _) = MethodBodyReader.ReadModule(session, method);
                if (MethodBodyReader.WhyNoIL(definition) is { } why)
                {
                    Assert.Null(il);
                    Assert.Equal(why, note);
                    continue;
                }

                Assert.Null(note);
                MethodIL found = Assert.IsType<MethodIL>(il, exactMatch: true);
                Assert.Equal(file.Source, found.Source);
                Assert.Equal(Hex.Address(MethodBodyReader.CodeAddress(module, layout, pe, definition.RelativeVirtualAddress, definition.RelativeVirtualAddress) ?? 0), found.Address);
                Assert.Equal(pe.GetMethodBody(definition.RelativeVirtualAddress).GetILBytes()!.Length, found.SizeBytes);
                AssertInstructionsCoverTheCode(found);
                AssertStoredAsDecoded(found);
                read++;
            }
        }

        Assert.True(located + read > 0, $"No method was checked: {noLayout} modules have no known layout, {noFile} no file of the same build on this machine.");
    }

    // A generic method of the core library is compiled into the image of the library that uses it, and so is the stub that
    // resumes an async method. A heap dump of Windows lacks the images.
    [Theory]
    [MemberData(nameof(WebCases))]
    public void Code_that_was_compiled_into_the_image_of_another_module_is_read_from_its_file(string id)
    {
        Assert.SkipUnless(OperatingSystem.IsLinux(), "Memory is taken out of a Linux core only.");
        const ulong PageSize = 0x1000;
        const int MostMethods = 40;
        var corpusCase = CorpusCase.Load(id);
        Dictionary<ulong, MethodReport> expected = [];
        List<(ulong Start, ulong End)> pages = [];
        using (DumpSession session = DumpSession.Open(corpusCase.DumpPath, corpusCase.OpenOptions, TestContext.Current.CancellationToken))
        {
            ClrRuntime runtime = Assert.IsType<ClrRuntime>(session.Runtime);
            ClrModule[] modules = [.. runtime.EnumerateModules().Where(static m => m.ImageBase != 0 && File.Exists(m.Name))];
            IEnumerable<ClrMethod> onStacks = runtime.Threads.SelectMany(static t => ThreadWalk.Frames(t).Take(ClrMapping.MaxFrames)).Select(static f => f.Method).OfType<ClrMethod>();
            IEnumerable<ClrMethod> ofObjects = runtime.Heap.EnumerateObjects().Select(static o => o.Type).OfType<ClrType>().DistinctBy(static t => t.MethodTable).SelectMany(static t => t.Methods);
            foreach (ClrMethod method in onStacks.Concat(ofObjects).DistinctBy(static m => m.MethodDesc))
            {
                if (expected.Count < MostMethods && modules.FirstOrDefault(m => method.NativeCode - m.ImageBase < m.Size) is { } holder && holder.Address != method.Type.Module.Address)
                {
                    MethodReport report = MethodReport.Read(session, method.MethodDesc);
                    expected.Add(method.MethodDesc, report);
                    pages.AddRange(report.Code.Select(r => (Address(r.Start) / PageSize * PageSize, (Address(r.Start) + r.SizeBytes + PageSize - 1) / PageSize * PageSize)));
                }
            }
        }

        Assert.NotEmpty(expected);
        string copy = Path.Combine(Path.GetTempPath(), $"dumpminer-{Guid.NewGuid():N}.dmp");
        try
        {
            File.Copy(corpusCase.DumpPath, copy);
            DumpMemory.Hide(copy, pages.Distinct());
            using DumpSession session = DumpSession.Open(copy, corpusCase.OpenOptions, TestContext.Current.CancellationToken);
            foreach ((ulong method, MethodReport whole) in expected)
            {
                MethodReport report = MethodReport.Read(session, method);
                Assert.Null(report.DisassemblyNote);
                Assert.NotEqual(ModuleFileSource.Dump, report.Disassembly!.Source);
                Assert.Equal(whole.Disassembly!.Instructions.Select(static i => (i.Address, i.Bytes)), report.Disassembly.Instructions.Select(static i => (i.Address, i.Bytes)));
            }
        }
        finally
        {
            File.Delete(copy);
        }
    }

    [Theory]
    [MemberData(nameof(Cases))]
    public void Every_stack_method_disassembles_into_its_whole_code(string id)
    {
        var corpusCase = CorpusCase.Load(id);
        using DumpSession session = DumpSession.Open(corpusCase.DumpPath, corpusCase.OpenOptions, TestContext.Current.CancellationToken);
        ClrRuntime runtime = Assert.IsType<ClrRuntime>(session.Runtime);
        ClrMethod[] methods = [.. runtime.Threads
            .SelectMany(static t => ThreadWalk.Frames(t).Take(ClrMapping.MaxFrames))
            .Where(static f => f.Method is not null && f.InstructionPointer != 0)
            .Select(static f => f.Method!)
            .DistinctBy(static m => m.MethodDesc)];
        Assert.NotEmpty(methods);
        bool decodable = session.Target.DataReader.Architecture is Architecture.X64 or Architecture.X86;

        int decoded = 0;
        List<string> notDecoded = [];
        foreach (ClrMethod method in methods)
        {
            MethodReport report = MethodReport.Read(session, method.MethodDesc);
            if (report.Disassembly is null)
            {
                notDecoded.Add($"{ClrMapping.MethodName(method)}: {report.CodeNote} {report.DisassemblyNote}");
            }

            if (report.Code.Count == 0)
            {
                // A transition frame's method can have no code of its own; codeNote says why.
                Assert.Null(report.Disassembly);
                Assert.NotNull(report.CodeNote);
                Assert.Equal("There is no native code to disassemble.", report.DisassemblyNote);
                continue;
            }

            if (!decodable)
            {
                Assert.Null(report.Disassembly);
                Assert.Contains("not disassembled yet", report.DisassemblyNote, StringComparison.Ordinal);
                continue;
            }

            if (report.Disassembly is not { } code)
            {
                // Only code the dump lacks, with no same build of its module at hand, goes undecoded.
                Assert.StartsWith("The dump lacks the method's native code", report.DisassemblyNote, StringComparison.Ordinal);
                Assert.Contains(report.Code, r => session.Target.DataReader.Read(Address(r.Start), new byte[r.SizeBytes]) != (int)r.SizeBytes);
                Assert.False(
                    !corpusCase.IsNetFramework && method.CompilationType == MethodCompilationType.Ngen && File.Exists(method.Type.Module.Name),
                    $"{ClrMapping.MethodName(method)} was compiled ahead of time, and its file is here.");
                continue;
            }

            decoded++;
            Assert.Null(report.DisassemblyNote);
            Assert.DoesNotContain(code.Instructions, static i => i.Text == "(bad)");
            int next = 0;
            foreach (CodeRegion region in report.Code)
            {
                ulong address = Address(region.Start);
                ulong end = address + region.SizeBytes;
                for (; address < end; next++)
                {
                    NativeInstruction instruction = code.Instructions[next];
                    Assert.Equal(Hex.Address(address), instruction.Address);
                    address += (ulong)(instruction.Bytes.Length / 2);
                }

                Assert.Equal(end, address);
            }

            Assert.Equal(code.Instructions.Count, next);
            HashSet<string> starts = [.. code.Instructions.Select(static i => i.Address)];
            Assert.All(report.ILToNative.Where(static e => e.Start != e.End), e => Assert.Contains(e.Start, starts));
        }

        // A heap dump of Windows has only the code around some frames, so when the JIT compiler wrote the code of all of them,
        // there can be none to decode.
        Assert.True(!decodable || decoded > 0 || OperatingSystem.IsWindows(), $"No method on the stacks was disassembled:\n{string.Join('\n', notDecoded)}");
    }

    [Theory]
    [MemberData(nameof(Cases))]
    public void The_deadlocked_transfer_names_the_locks_and_the_barrier_it_calls(string id)
    {
        var corpusCase = CorpusCase.Load(id);
        Assert.SkipUnless(corpusCase.Scenario == "deadlock" && !corpusCase.IsNetFramework, "Only the .NET deadlock scenario runs Ledger.Transfer.");
        using DumpSession session = DumpSession.Open(corpusCase.DumpPath, corpusCase.OpenOptions, TestContext.Current.CancellationToken);
        ClrRuntime runtime = Assert.IsType<ClrRuntime>(session.Runtime);
        Assert.SkipUnless(session.Target.DataReader.Architecture is Architecture.X64 or Architecture.X86, "Native code of this processor is not disassembled yet.");
        ClrMethod transfer = runtime.Threads
            .SelectMany(static t => ThreadWalk.Frames(t))
            .Select(static f => f.Method)
            .First(static m => m?.Name == "Transfer" && m.Type.DisplayName?.EndsWith(".Ledger", StringComparison.Ordinal) == true)!;

        MethodReport report = MethodReport.Read(session, transfer.MethodDesc);
        // A Windows heap dump holds no executable memory, so it can lack code the JIT compiler wrote.
        Assert.SkipWhen(
            report.Disassembly is null && OperatingSystem.IsWindows(),
            $"The Windows heap dump does not give Transfer's native code: {report.CodeNote ?? report.DisassemblyNote}");

        List<string?> called = [.. Assert.IsType<MethodDisassembly>(report.Disassembly, exactMatch: true).Instructions
            .Where(i => i.Text.StartsWith("call ", StringComparison.Ordinal) && i.Target?.Method?.Name != report.Method!.Name)
            .Select(static i => i.Target?.Method?.Name)];
        // lock (from) { lock (to) { ... } }, waiting at the barrier between the two; a finally leaves each lock.
        Assert.Equal(2, called.Count(static n => n == "System.Threading.Monitor.Enter"));
        Assert.Equal(2, called.Count(static n => n == "System.Threading.Monitor.Exit"));
        Assert.Contains("System.Threading.Barrier.SignalAndWait", called);
    }

    [Theory]
    [MemberData(nameof(Cases))]
    public void An_address_that_is_no_method_is_refused(string id)
    {
        var corpusCase = CorpusCase.Load(id);
        using DumpSession session = DumpSession.Open(corpusCase.DumpPath, corpusCase.OpenOptions, TestContext.Current.CancellationToken);

        Assert.Throws<UnknownMethodException>(() => MethodReport.Read(session, 0x10));
    }

    private static bool InRegion(CodeRegion region, ulong address)
    {
        ulong start = Address(region.Start);
        return address >= start && address < start + region.SizeBytes;
    }

    private static ulong Address(string hex) => ulong.Parse(hex.AsSpan(2), NumberStyles.HexNumber, CultureInfo.InvariantCulture);

    /// <summary>Instructions follow each other without gaps, none is unknown, and every branch lands on one.</summary>
    // The header, clauses and local signature as stored read as System.Reflection.Metadata decodes them.
    private static void AssertStoredAsDecoded(MethodIL il)
    {
        byte[] header = Convert.FromHexString(il.Header.Bytes);
        if (il.Header.Format == MethodBodyFormat.Tiny)
        {
            Assert.Equal((1, il.SizeBytes, 8, null, null), (header.Length, header[0] >> 2, il.MaxStack, il.LocalSignature, il.Header.Flags));
            Assert.Empty(il.ExceptionClauses);
        }
        else
        {
            Assert.Equal(MethodBodyFormat.Fat, il.Header.Format);
            int flags = BinaryPrimitives.ReadUInt16LittleEndian(header) & 0xFFF;
            int localSignature = BinaryPrimitives.ReadInt32LittleEndian(header.AsSpan(8));
            Assert.Equal(
                (flags, il.MaxStack, il.SizeBytes, il.LocalSignature, il.InitLocals, il.ExceptionClauses.Count > 0),
                (il.Header.Flags, (int)BinaryPrimitives.ReadUInt16LittleEndian(header.AsSpan(2)), (int)BinaryPrimitives.ReadUInt32LittleEndian(header.AsSpan(4)),
                    localSignature == 0 ? null : ILNames.Token(localSignature), (flags & 0x10) != 0, (flags & 0x8) != 0));
        }

        Assert.All(il.ExceptionClauses, clause =>
        {
            byte[] bytes = Convert.FromHexString(clause.Bytes);
            (int Flags, int Try, int TryLength, int Handler, int HandlerLength, uint Last) stored = clause.Fat
                ? ((int)BinaryPrimitives.ReadUInt32LittleEndian(bytes), (int)BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(4)), (int)BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(8)),
                    (int)BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(12)), (int)BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(16)), BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(20)))
                : (BinaryPrimitives.ReadUInt16LittleEndian(bytes), BinaryPrimitives.ReadUInt16LittleEndian(bytes.AsSpan(2)), bytes[4],
                    BinaryPrimitives.ReadUInt16LittleEndian(bytes.AsSpan(5)), bytes[7], BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(8)));
            Assert.Equal(clause.Fat ? 24 : 12, bytes.Length);
            Assert.Equal((clause.Flags, clause.TryOffset, clause.TryLength, clause.HandlerOffset, clause.HandlerLength), (stored.Flags, stored.Try, stored.TryLength, stored.Handler, stored.HandlerLength));
            Assert.Equal(clause.Kind switch { ExceptionClauseKind.Catch => 0, ExceptionClauseKind.Filter => 1, ExceptionClauseKind.Finally => 2, _ => 4 }, clause.Flags);
            Assert.Equal(clause.Kind == ExceptionClauseKind.Catch ? ILNames.Token((int)stored.Last) : null, clause.ClassToken);
            Assert.Equal(clause.Kind == ExceptionClauseKind.Filter ? (int)stored.Last : null, clause.FilterOffset);
        });

        // A local signature is its kind (0x07), the number of locals, then each local's bytes.
        if (il.Locals.Count > 0)
        {
            string signature = Assert.IsType<string>(il.LocalSignatureBytes);
            Assert.StartsWith("07", signature, StringComparison.Ordinal);
            Assert.EndsWith(string.Concat(il.Locals.Select(static l => l.Bytes)), signature, StringComparison.Ordinal);
        }
    }

    private static void AssertInstructionsCoverTheCode(MethodIL il)
    {
        HashSet<string> labels = [.. il.Instructions.Select(static i => ILDecoder.Label(i.Offset))];
        Assert.All(il.Instructions, instruction =>
        {
            Assert.DoesNotMatch("^0x", instruction.OpCode);
            if (instruction.Operand is { } operand && (instruction.OpCode.StartsWith('b') && instruction.OpCode != "box" || instruction.OpCode is "leave" or "leave.s" or "switch"))
            {
                Assert.All(operand.Trim('(', ')').Split(", "), target => Assert.Contains(target, labels));
            }

            if (instruction.Token is { } token && instruction.OpCode != "ldstr")
            {
                Assert.NotEqual(token, instruction.Operand);
            }
        });
        Assert.Equal(0, il.Instructions[0].Offset);
        // Each instruction's bytes end where the next one starts, and together they are the method's IL.
        Assert.All(il.Instructions.Zip(il.Instructions.Skip(1)), pair => Assert.Equal(pair.Second.Offset, pair.First.Offset + pair.First.Bytes.Length / 2));
        Assert.Equal(il.SizeBytes, il.Instructions[^1].Offset + il.Instructions[^1].Bytes.Length / 2);
    }

    private sealed class LocalCounter : ISignatureTypeProvider<int, object?>
    {
        public int GetArrayType(int elementType, ArrayShape shape) => 0;

        public int GetByReferenceType(int elementType) => 0;

        public int GetFunctionPointerType(MethodSignature<int> signature) => 0;

        public int GetGenericInstantiation(int genericType, System.Collections.Immutable.ImmutableArray<int> typeArguments) => 0;

        public int GetGenericMethodParameter(object? genericContext, int index) => 0;

        public int GetGenericTypeParameter(object? genericContext, int index) => 0;

        public int GetModifiedType(int modifier, int unmodifiedType, bool isRequired) => 0;

        public int GetPinnedType(int elementType) => 0;

        public int GetPointerType(int elementType) => 0;

        public int GetPrimitiveType(PrimitiveTypeCode typeCode) => 0;

        public int GetSZArrayType(int elementType) => 0;

        public int GetTypeFromDefinition(MetadataReader reader, TypeDefinitionHandle handle, byte rawTypeKind) => 0;

        public int GetTypeFromReference(MetadataReader reader, TypeReferenceHandle handle, byte rawTypeKind) => 0;

        public int GetTypeFromSpecification(MetadataReader reader, object? genericContext, TypeSpecificationHandle handle, byte rawTypeKind) => 0;
    }
}
