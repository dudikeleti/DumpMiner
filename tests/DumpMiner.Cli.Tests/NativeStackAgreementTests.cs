// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using DumpMiner.Analysis;
using DumpMiner.Dumps;
using Microsoft.Diagnostics.Runtime;
using static DumpMiner.Tests.Cli.CliRunner;

namespace DumpMiner.Tests.Cli;

/// <summary>
/// The native frames DumpMiner unwinds for every thread of each corpus dump are those the platform's native debugger
/// finds, by instruction and stack pointer: gdb on Linux, cdb on Windows. gdb does not unwind managed code, so where it
/// reaches some, only the frames before are compared; on a thread that runs no managed code, every frame is. cdb
/// unwinds managed code with the runtime's help, so on Windows every native frame of the thread is compared, up to a
/// managed frame whose caller DumpMiner says it cannot find.
/// Skipped unless <see cref="Variable"/> names the debugger and <c>DUMPMINER_CORPUS</c> a generated corpus.
/// </summary>
public sealed partial class NativeStackAgreementTests
{
    /// <summary>The native debugger to run: gdb on Linux, cdb on Windows.</summary>
    public const string Variable = "DUMPMINER_NATIVE_DEBUGGER";

    // CONTEXT_AMD64 | CONTEXT_CONTROL | CONTEXT_INTEGER
    private const uint ControlAndInteger = 0x100003;

    // Where Windows starts a thread again to handle an exception, on the stack of the code that the exception stopped.
    private const string ExceptionDispatcher = "ntdll!KiUserExceptionDispatch";

    // gdb's Python prints each thread's physical frames, inlined ones left out, whether each is in a file gdb knows, in
    // the kernel's shared object, or where a signal interrupted the thread, which can be any address after a call through a
    // bad pointer, and why the last one has no caller.
    private const string GdbScript = """
        import gdb
        for thread in gdb.selected_inferior().threads():
            thread.switch()
            print(f"T {thread.ptid[1]}")
            frame = gdb.newest_frame()
            last = None
            while frame is not None:
                if frame.type() != gdb.INLINE_FRAME:
                    interrupted = last is not None and last.type() == gdb.SIGTRAMP_FRAME
                    print(f"F {frame.pc():x} {int(frame.read_register('rsp')):x} {'known' if interrupted or gdb.current_progspace().objfile_for_address(frame.pc()) else 'other'}")
                last = frame
                try:
                    frame = frame.older()
                except gdb.error:
                    frame = None
            print(f"E {gdb.frame_stop_reason_string(last.unwind_stop_reason()) if last is not None else ''}")
        """;

    public static TheoryData<string> Cases() => SosAgreementTests.Cases();

    [Theory]
    [MemberData(nameof(Cases))]
    public void Native_frames_are_those_the_native_debugger_finds(string id)
    {
        string? debugger = Environment.GetEnvironmentVariable(Variable);
        Assert.SkipWhen(string.IsNullOrEmpty(debugger), $"Set {Variable} to gdb on Linux or cdb on Windows to compare native frames with it.");
        string dump = CorpusDump(id);
        CancellationToken cancellationToken = TestContext.Current.CancellationToken;
        using var session = DumpSession.Open(dump, new DumpOpenOptions { Symbols = new() { Offline = true } }, cancellationToken);
        // The modules as the dump lists them, native ones included, to tell which code a debugger can unwind.
        using DataTarget target = DataTarget.LoadDump(dump);
        IDataReader reader = target.DataReader;
        bool windows = reader.TargetPlatform == OSPlatform.Windows;
        Assert.SkipUnless(reader.Architecture == Architecture.X64, $"{id} is a dump of {reader.Architecture}, whose native frames DumpMiner does not unwind.");
        Assert.SkipUnless(windows ? OperatingSystem.IsWindows() : reader.TargetPlatform == OSPlatform.Linux && OperatingSystem.IsLinux(), $"{id} is read by the native debugger of its own platform.");

        ModuleInfo[] modules = [.. target.EnumerateModules().Where(m => m.ImageSize > 0)];
        IReadOnlyList<DebuggerThread> threads = windows ? Cdb(debugger, dump) : Gdb(debugger, dump, modules);
        Assert.NotEmpty(threads);
        // The debugger unwinds code in modules, managed code aside: precompiled managed code is in a module too. ClrMD
        // does not list a Linux process's dynamic loader and the kernel's shared object, which gdb knows. A precode, the
        // runtime's stub that a call to a method goes through, is in no module, and the runtime names the method at its
        // address as if it were the method's code; it keeps nothing on the stack, so debuggers unwind it. Neither is the
        // page Windows maps right after ntdll's image, with Control Flow Guard's check of an indirect call.
        MemoryRange[] Heaps(params NativeHeapKind[] kinds) => [.. session.Runtime?.EnumerateClrNativeHeaps().Where(h => kinds.Contains(h.Kind)).Select(h => h.MemoryRange) ?? []];
        MemoryRange[] precodes = Heaps(NativeHeapKind.FixupPrecodeHeap, NativeHeapKind.NewStubPrecodeHeap);
        MemoryRange[] dynamicCode = Heaps(NativeHeapKind.HostCodeHeap);
        MemoryRange[] compiledCode = Heaps(NativeHeapKind.LoaderCodeHeap);
        ulong afterNtdll = modules.FirstOrDefault(m => windows && m.FileName.EndsWith("ntdll.dll", StringComparison.OrdinalIgnoreCase)) is { } ntdll ? ntdll.ImageBase + (ulong)ntdll.ImageSize : ulong.MaxValue;
        bool IsManaged(ulong address) => dynamicCode.Any(h => h.Contains(address)) || session.Runtime?.GetMethodByInstructionPointer(address) is not null;
        // The heap dumps that .NET 10 writes on Windows lack what names a method that the runtime's walk does not list, so where
        // the JIT compiler keeps code tells too.
        bool IsCompiled(ulong address) => IsManaged(address) || compiledCode.Any(h => h.Contains(address));
        bool IsNative(ulong address) =>
            precodes.Any(p => p.Contains(address))
            || address >= afterNtdll && address - afterNtdll < 0x1000
            || (modules.Any(m => address >= m.ImageBase && address < m.ImageBase + (ulong)m.ImageSize) || threads.Any(t => t.KnownCode.Contains(address)))
                && !IsManaged(address);

        int compared = 0;
        byte[] context = new byte[Marshal.SizeOf<AMD64Context>()];
        foreach (DebuggerThread thread in threads)
        {
            ThreadFrame[] frames = [.. StackReport.ReadOSThread(session, thread.Id, new StackOptions { Top = 0 }, cancellationToken).Frames!.Items];
            // cdb prints no instruction for the innermost frame: its first row's stack pointer, then each row's return
            // address, are the next frame's. The thread's registers have the first instruction.
            if (thread is { FirstInstructionUnknown: true, Frames.Count: > 0 } && reader.GetThreadContext(thread.Id, ControlAndInteger, context))
            {
                thread.Frames[0] = (MemoryMarshal.Read<AMD64Context>(context).Rip, thread.Frames[0].StackPointer);
            }

            // The runtime runs its write barrier and its stubs in memory of no module, where a debugger takes the word on top
            // of the stack for the return address. They call nothing, so only the frame a thread stopped in can be there.
            bool IsNativeFrame((ulong InstructionPointer, ulong StackPointer) frame) =>
                IsNative(frame.InstructionPointer) || frame == thread.Frames[0] && !IsManaged(frame.InstructionPointer);

            // Where the runtime's walk lists no managed frame, as for a thread whose stack overflowed on Windows, native
            // unwinding ends at the first managed code: DumpMiner does
            // not unwind code the runtime compiled, and the runtime gives no registers past it.
            bool listsManagedCode = frames.Any(f => f.Kind == FrameKind.Managed);
            bool endsAtManagedCode = !listsManagedCode && frames.Any(f => f.UnwindNote == UnwindNote.ManagedCodeNotListed);
            (ulong, ulong)[] expected;
            (ulong, ulong)[] actual;
            string scope;
            // cdb can take managed code that called native code directly for a function that calls nothing, and end there. No thread
            // starts in managed code.
            bool debuggerEndsAtManagedCode = thread.Frames is [.., var outermost] && IsCompiled(outermost.InstructionPointer);
            if (thread.UnwindsManagedCode && !endsAtManagedCode && !debuggerEndsAtManagedCode)
            {
                // Every native frame up to the managed frame, if any, past which DumpMiner says it finds no caller.
                ulong end = frames.FirstOrDefault(f => f.UnwindNote is UnwindNote.NoCallerRegisters or UnwindNote.CallerMemoryMissing) is { } last ? Convert.ToUInt64(last.StackPointer, 16) : ulong.MaxValue;
                expected = [.. thread.Frames.Where(f => f.StackPointer < end && IsNativeFrame(f))];
                actual = [.. frames.Where(f => f.Kind == FrameKind.Native).Select(f => (Convert.ToUInt64(f.InstructionPointer, 16), Convert.ToUInt64(f.StackPointer, 16)))];
                scope = end == ulong.MaxValue ? "every frame" : $"up to managed frame at 0x{end:x}";
            }
            else
            {
                expected = [.. thread.Frames.TakeWhile(IsNativeFrame)];
                bool whole = thread.Outermost && expected.Length == thread.Frames.Count;
                actual = [.. frames.TakeWhile(f => whole || f.Kind != FrameKind.Managed).Where(f => f.Kind == FrameKind.Native)
                    .Select(f => (Convert.ToUInt64(f.InstructionPointer, 16), Convert.ToUInt64(f.StackPointer, 16)))];
                scope = whole ? "every frame" : "up to managed code";
            }

            Assert.True(
                actual.SequenceEqual(expected),
                $"OS thread {thread.Id} ({scope}): the debugger found\n{Rows(expected)}\nDumpMiner unwound\n{Rows(actual)}\nDumpMiner's whole stack:\n{string.Join('\n', frames.Select(f => $"{f.Kind} {f.Name} {f.InstructionPointer} {f.StackPointer} {f.UnwindNote}"))}\nThe debugger wrote:\n{string.Join('\n', thread.Output.Take(80))}");
            compared += expected.Length;

            // Where managed code called the native code without a frame of the runtime on the stack, DumpMiner walks from the
            // registers that native unwinding gives for the managed code. They are those of the debugger's next frame.
            // In a stub that saved registers on the stack, the debugger takes the first of them for the return address, which
            // is one word or two further on.
            if (frames is [{ Kind: FrameKind.Native }, ..] && frames.FirstOrDefault(static f => f.Kind != FrameKind.Native) is { Kind: FrameKind.Managed } caller)
            {
                (ulong InstructionPointer, ulong StackPointer) called = (Convert.ToUInt64(caller.InstructionPointer, 16), Convert.ToUInt64(caller.StackPointer, 16));
                bool afterSavedRegisters = !IsNative(thread.Frames[0].InstructionPointer) && !IsManaged(thread.Frames[1].InstructionPointer)
                    && called.StackPointer - thread.Frames[0].StackPointer is 16 or 24 && reader.ReadPointer(called.StackPointer - 8) == called.InstructionPointer;
                Assert.True(afterSavedRegisters || thread.Frames.SkipWhile(IsNativeFrame).First() == called, $"{Rows([called])}, not the debugger's\n{Rows(thread.Frames)}");
            }

            // Every walk ends where the thread started, at managed code the runtime lists, or at a managed frame native
            // code called: on the corpus, nothing stops it early. Only where the runtime's walk lists no managed frame
            // can unwinding reach managed code the runtime does not list: the code that overflowed, the exception
            // dispatcher's caller, or the code that called a precode or the write barrier. The debugger's next frame is that
            // code too. Only the heap dumps of Windows up to .NET 10 lack what the runtime's own walk needs.
            bool CallsManagedCode(ThreadFrame frame) =>
                thread.Frames.IndexOf((Convert.ToUInt64(frame.InstructionPointer, 16), Convert.ToUInt64(frame.StackPointer, 16))) is var at and >= 0
                && at + 1 < thread.Frames.Count && IsCompiled(thread.Frames[at + 1].InstructionPointer);
            Assert.All(frames, f => Assert.True(
                f.UnwindNote is null or UnwindNote.NoCallerRegisters
                    || f.UnwindNote == UnwindNote.CallerMemoryMissing && windows && session.Runtime!.ClrInfo.Version.Major <= 10
                    || f.UnwindNote == UnwindNote.ManagedCodeNotListed && !listsManagedCode && CallsManagedCode(f),
                $"OS thread {thread.Id}, frame {f.Index} ({f.Name}): {f.UnwindNote}"));
        }

        Assert.True(compared > 0, $"{id}: the debugger found no native frame to compare.");
    }

    private static string Rows(IEnumerable<(ulong Ip, ulong Sp)> frames) => string.Join('\n', frames.Select(f => $"  ip {f.Ip:x} sp {f.Sp:x}"));

    // gdb needs the program's executable to find its shared libraries in a core dump.
    private static List<DebuggerThread> Gdb(string gdb, string dump, ModuleInfo[] modules)
    {
        string executable = modules.Select(m => m.FileName).FirstOrDefault(f => Path.GetFileName(f) is var name && !name.Contains(".so", StringComparison.Ordinal) && !name.EndsWith(".dll", StringComparison.Ordinal) && File.Exists(f))
            ?? throw new InvalidOperationException($"{dump} names no executable on this machine.");
        string script = Path.Combine(Path.GetTempPath(), $"dumpminer-native-frames-{Guid.NewGuid():n}.py");
        File.WriteAllText(script, GdbScript);
        try
        {
            string output = Run(gdb, ["-batch", "-nx", "-x", script, executable, dump]);
            var threads = new List<DebuggerThread>();
            foreach (string line in output.ReplaceLineEndings("\n").Split('\n'))
            {
                if (threads.Count > 0)
                {
                    threads[^1].Output.Add(line);
                }

                switch (line)
                {
                    case ['T', ' ', .. var id]:
                        threads.Add(new DebuggerThread(uint.Parse(id, CultureInfo.InvariantCulture), [], [], [], Outermost: false, FirstInstructionUnknown: false, UnwindsManagedCode: false));
                        break;
                    case ['F', ' ', .. var frame] when frame.Split(' ') is [var ip, var sp, var place]:
                        ulong instruction = ulong.Parse(ip, NumberStyles.HexNumber, CultureInfo.InvariantCulture);
                        threads[^1].Frames.Add((instruction, ulong.Parse(sp, NumberStyles.HexNumber, CultureInfo.InvariantCulture)));
                        if (place == "known")
                        {
                            threads[^1].KnownCode.Add(instruction);
                        }

                        break;
                    case ['E', ' ', .. var reason]:
                        threads[^1] = threads[^1] with { Outermost = reason == "outermost" };
                        break;
                }
            }

            return threads;
        }
        finally
        {
            File.Delete(script);
        }
    }

    // cdb reads the dump's own images: corpus dumps of Windows hold all memory. An empty symbol path keeps it offline.
    // It takes a return to address 0 for the end of a stack, which is also where a call through a null pointer stopped. From
    // the registers that Windows saved for the exception it goes on: they are where the exception dispatcher's frame starts.
    private static List<DebuggerThread> Cdb(string cdb, string dump)
    {
        DirectoryInfo symbols = Directory.CreateTempSubdirectory("dumpminer-cdb-");
        try
        {
            string Commands(string commands) => Run(cdb, ["-z", dump, "-y", symbols.FullName, "-c", $"{commands}; q"]).ReplaceLineEndings("\n");
            var threads = new List<DebuggerThread>();
            ulong? returnAddress = null;
            foreach (string line in Commands("~*k 2000").Split('\n'))
            {
                if (CdbThread().Match(line) is { Success: true } thread)
                {
                    threads.Add(new DebuggerThread(uint.Parse(thread.Groups["id"].Value, NumberStyles.HexNumber, CultureInfo.InvariantCulture), [], [], [], Outermost: false, FirstInstructionUnknown: true, UnwindsManagedCode: true));
                    returnAddress = null;
                }
                else if (threads.Count > 0 && CdbFrame().Match(line) is { Success: true } frame)
                {
                    // Each row's return address is where the next row's frame stands.
                    threads[^1].Frames.Add((returnAddress ?? 0, CdbNumber(frame.Groups["sp"].Value)));
                    returnAddress = CdbNumber(frame.Groups["ret"].Value);
                    threads[^1] = threads[^1] with { Outermost = returnAddress == 0 };
                    if (frame.Groups["site"].Value.StartsWith(ExceptionDispatcher, StringComparison.Ordinal))
                    {
                        // The thread can have been at any address when the exception stopped it.
                        threads[^1].KnownCode.Add(returnAddress.Value);
                    }
                }

                if (threads.Count > 0)
                {
                    threads[^1].Output.Add(line);
                }
            }

            foreach (DebuggerThread thread in threads.Where(static t => t.Outermost && t.KnownCode.Contains(0)))
            {
                ulong at = 0;
                foreach (Match frame in CdbFrame().Matches(Commands($"~~[{thread.Id:x}]s; .cxr {thread.Frames[^1].StackPointer:x}; k 2000")))
                {
                    thread.Frames.Add((at, CdbNumber(frame.Groups["sp"].Value)));
                    at = CdbNumber(frame.Groups["ret"].Value);
                }
            }

            return threads;
        }
        finally
        {
            symbols.Delete(recursive: true);
        }
    }

    private static ulong CdbNumber(string text) => ulong.Parse(text.Replace("`", string.Empty, StringComparison.Ordinal), NumberStyles.HexNumber, CultureInfo.InvariantCulture);

    private static string Run(string fileName, string[] arguments)
    {
        var start = new ProcessStartInfo(fileName) { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
        foreach (string argument in arguments)
        {
            start.ArgumentList.Add(argument);
        }

        using Process process = Process.Start(start)!;
        Task<string> error = process.StandardError.ReadToEndAsync(TestContext.Current.CancellationToken);
        string output = process.StandardOutput.ReadToEnd();
        Assert.True(process.WaitForExit(TimeSpan.FromMinutes(5)), $"{fileName} did not finish in 5 minutes.");
        Assert.True(process.ExitCode == 0, $"{fileName} exited with {process.ExitCode}: {error.Result}\n{output}");
        return output;
    }

    //    0  Id: 1a2c.1b3c Suspend: 0 Teb: 000000c4`1f2a1000 Unfrozen
    [GeneratedRegex(@"^\s*[.#]?\s*\d+\s+Id:\s+[0-9a-f]+\.(?<id>[0-9a-f]+)\s")]
    private static partial Regex CdbThread();

    // 00 000000c4`1f4ff4c8 00007ffc`1b2a3cfe     ntdll!NtWaitForSingleObject+0x14, the frame number shown or not.
    // An inlined function's row has no stack pointer of its own and is not matched.
    [GeneratedRegex(@"^\s*(?:[0-9a-f]+\s+)?(?<sp>[0-9a-f]{8}`[0-9a-f]{8})\s+(?<ret>[0-9a-f]{8}`[0-9a-f]{8})\s+(?<site>\S.*)$", RegexOptions.Multiline)]
    private static partial Regex CdbFrame();

    /// <summary>One thread as the debugger unwound it.</summary>
    /// <param name="Id">The thread's operating system ID.</param>
    /// <param name="Frames">Its physical frames, innermost first.</param>
    /// <param name="KnownCode">The instructions of its frames that gdb finds in a file, in the kernel's shared object or where a signal interrupted the thread; for cdb, where an exception did.</param>
    /// <param name="Output">What the debugger wrote about the thread.</param>
    /// <param name="Outermost">Whether the debugger's last frame is where the thread started.</param>
    /// <param name="FirstInstructionUnknown">Whether the debugger does not print the innermost frame's instruction.</param>
    /// <param name="UnwindsManagedCode">Whether the debugger unwinds managed code too, as cdb does through the runtime's library.</param>
    private sealed record DebuggerThread(uint Id, List<(ulong InstructionPointer, ulong StackPointer)> Frames, HashSet<ulong> KnownCode, List<string> Output, bool Outermost, bool FirstInstructionUnknown, bool UnwindsManagedCode);
}
