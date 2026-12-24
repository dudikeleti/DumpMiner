// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text.Json.Nodes;

namespace DumpMiner.Corpus.Scenarios.Instrumentation;

/// <summary>
/// The methods whose IL the corpus profiler replaces (Profiler/profiler.c). Their C# bodies are what the module holds;
/// the profiler gives each the body its name describes, at load or, for the two ReJIT ones, once the program has run them.
/// </summary>
internal static class InstrumentedMethods
{
    [MethodImpl(MethodImplOptions.NoInlining)]
    public static int Replaced(int x) => x + 1;

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static int Rejitted(int x) => x + 2;

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static int RejitBroken(int x) => x + 3;

    /// <summary>Compiling this method makes the profiler request the ReJIT of <see cref="Rejitted"/> and <see cref="RejitBroken"/>.</summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    public static void TriggerRejit()
    {
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static int StackUnderflow(int x) => x + 4;

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static int MaxStackTooSmall(int x) => x + 5;

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static int StackNotEmptyAtRet(int x) => x + 6;

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static object? WrongReturnType(int x) => x > 0 ? null : string.Empty;

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static int WrongArgType(int x) => x + 7;

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static int ValidEH(int x) => x + 8;

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static int BadEHOverlap(int x) => x + 9;

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static int BadEHBounds(int x) => x + 10;

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static int BadLocalSig(int x) => x + 11;

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static int BranchIntoInstruction(int x) => x + 12;

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static int NewTokens(int x) => x + 13;

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static int MissingType(int x) => x + 14;

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static int MissingMethod(int x) => x + 15;

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static int NewCatchType(int x) => x + 17;

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static int NewLocals(int x) => x + 18;

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static int NewMethod(int x) => x + 19;

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static int BranchOutOfTry(int x) => x + 20;

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static int ParkedWrongArgType(int x, ManualResetEventSlim gate)
    {
        gate.Wait();
        return x + 16;
    }
}

/// <summary>What the program caught from the instrumented methods, kept as a monitoring agent keeps the errors it logs.</summary>
internal static class CallLog
{
    /// <summary>One slot per method, in the order of the profiler's report; null where the call did not throw.</summary>
    public static Exception?[] Failures = [];
}

/// <summary>The corpus profiler: where the build puts it, how the runtime is told to load it, and what it reports.</summary>
internal static class CorpusProfiler
{
    /// <summary>The class ID the profiler's <c>DllGetClassObject</c> answers to.</summary>
    public const string ClassId = "{EE577C4D-F797-469E-8F75-E79E198DF7FF}";

    private const string ReportExport = "dumpminer_profiler_report";

    /// <summary>The file the build writes next to each .NET build of the corpus program.</summary>
    public static string FileName { get; } =
        OperatingSystem.IsWindows() ? "dumpminer-corpus-profiler.dll"
        : OperatingSystem.IsMacOS() ? "libdumpminer-corpus-profiler.dylib"
        : "libdumpminer-corpus-profiler.so";

    public static string FilePath { get; } = Path.Combine(AppContext.BaseDirectory, FileName);

    /// <summary>Whether the build compiled the profiler; it needs a C compiler, which only CI requires.</summary>
    public static bool IsBuilt => File.Exists(FilePath);

    /// <summary>The variables that make the runtime load the profiler when the process starts.</summary>
    public static IReadOnlyDictionary<string, string> Environment { get; } = new Dictionary<string, string>
    {
        ["CORECLR_ENABLE_PROFILING"] = "1",
        ["CORECLR_PROFILER"] = ClassId,
        ["CORECLR_PROFILER_PATH"] = FilePath,
    };

    /// <summary>
    /// What the profiler did, as its report says: the references it added, and for each method its token, its new body
    /// and what the runtime told the profiler about it. Fails when the profiler is not loaded or reports a failure.
    /// </summary>
    public static unsafe JsonObject Report()
    {
        string path = System.Environment.GetEnvironmentVariable("CORECLR_PROFILER_PATH")
            ?? throw new InvalidOperationException("The process was not started with the corpus profiler.");

        // The runtime has loaded the library already; loading it again returns the same one.
        nint library = NativeLibrary.Load(path);
        var report = (delegate* unmanaged<nint>)NativeLibrary.GetExport(library, ReportExport);
        JsonObject json = JsonNode.Parse(Marshal.PtrToStringUTF8(report())!)!.AsObject();
        // Loading the library is not the runtime loading the profiler: it never called Initialize when the class ID or
        // the profiling variables were not taken.
        if (json["initialized"]?.GetValue<int>() is not { } initialized)
        {
            throw new InvalidOperationException("The runtime did not load the profiler.");
        }

        if (initialized != 0)
        {
            throw new InvalidOperationException($"The profiler failed to initialize: 0x{initialized:x8}.");
        }

        if (json["modulePath"] is null)
        {
            throw new InvalidOperationException("The profiler did not see the corpus program's module load.");
        }

        if (json["failure"]?.GetValue<string>() is { } failure)
        {
            throw new InvalidOperationException($"The profiler failed: {failure}.");
        }

        return json;
    }
}
