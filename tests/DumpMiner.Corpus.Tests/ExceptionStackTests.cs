// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Text.Json.Nodes;
using DumpMiner.Analysis;
using DumpMiner.Dumps;
using DumpMiner.Symbols;
using Microsoft.Diagnostics.Runtime;

namespace DumpMiner.Tests.Corpus;

/// <summary>
/// The stacks that exceptions were thrown through. ClrMD lacks some of their methods, depending on which pages of the
/// modules' files a dump holds, so the way they are found without it is checked on every method it reads.
/// </summary>
public sealed class ExceptionStackTests
{
    [Theory]
    [MemberData(nameof(CorpusCase.Ids), MemberType = typeof(CorpusCase))]
    public void An_exceptions_stack_has_every_frame_the_runtime_recorded(string id)
    {
        using DumpSession session = Open(id);
        foreach (ClrException exception in Exceptions(session))
        {
            ulong[] stack = ExceptionStack.Recorded(exception);
            uint recorded = stack is [var counts, ..] ? Math.Min((uint)counts, ClrMapping.MaxStackDepth) : 0;
            // ClrMD finds none when the exception went through a dynamic method since .NET 9.
            if (exception.EnumerateExceptionStackTrace().Take(ClrMapping.MaxStackDepth).ToArray() is { Length: > 0 } read)
            {
                Assert.Equal(read.Select(Told), ExceptionStack.Frames(exception, stack).Take(ClrMapping.MaxStackDepth).Select(Told));
            }

            ExceptionDetail detail = ClrMapping.Exception(exception, session.Dac);

            Assert.True(recorded == detail.FrameCount, $"{detail.Type} at {detail.Address}: {recorded} frames recorded, {detail.FrameCount} listed.");
            Assert.All(detail.Frames, f => Assert.False(session.Dac is not null && f.Name == ExceptionFrame.Unnamed, $"{detail.Type} at {detail.Address}: no name for {f.InstructionPointer} of {f.Module}."));
        }
    }

    private static (string InstructionPointer, string StackPointer, ulong? MethodDesc, ulong? Thread) Told(ClrStackFrame frame) =>
        (Hex.Address(frame.InstructionPointer), Hex.Address(frame.StackPointer), frame.Method?.MethodDesc, frame.Thread?.Address);

    [Theory]
    [MemberData(nameof(CorpusCase.Ids), MemberType = typeof(CorpusCase))]
    public void A_method_found_by_what_the_runtime_recorded_is_the_one_ClrMD_reads(string id)
    {
        using DumpSession session = Open(id);
        Assert.SkipWhen(session.Dac is null, session.DacFailure ?? "No data access library.");
        ClrRuntime runtime = session.Runtime!;
        // Earlier runtimes lay out a descriptor's chunk in other ways, and the module is then that of the code's image.
        bool chunks = runtime.ClrInfo is { Flavor: ClrFlavor.Core, Version.Major: 0 or >= 8 };
        HashSet<ulong> seen = [];
        foreach (ClrException exception in Exceptions(session))
        {
            ulong[] recorded = ExceptionStack.Recorded(exception);
            foreach (ClrStackFrame frame in ExceptionStack.Frames(exception).Take(ClrMapping.MaxFrames))
            {
                if (frame.Method is not { } method || StackReport.DynamicMethodAt(session.Dac, frame) is not null)
                {
                    continue;
                }

                ulong methodDesc = ExceptionStack.MethodDescOf(recorded, frame.InstructionPointer, frame.StackPointer);
                Assert.Equal(Hex.Address(method.MethodDesc), Hex.Address(methodDesc));
                if (seen.Add(methodDesc))
                {
                    (string name, string? module) = ExceptionStack.Described(runtime, session.Dac, methodDesc);
                    Assert.Equal(chunks ? ClrMapping.FileName(method.Type.Module.Name) : null, module);
                    // ClrMD leaves the interface out of the name of a method that implements one explicitly when the type
                    // is generic: IValueTaskSource<TResult>.GetResult is GetResult.
                    string type = $"{method.Type.DisplayName}.";
                    Assert.True(
                        name == type + method.Name || (name.StartsWith(type, StringComparison.Ordinal) && name.EndsWith($".{method.Name}", StringComparison.Ordinal) && method.Signature!.Contains($".{name[type.Length..]}(", StringComparison.Ordinal)),
                        $"The runtime names it {name}, ClrMD {type}{method.Name}: {method.Signature}");
                }
            }
        }
    }

    public static TheoryData<string> LoggedIds => [.. CorpusCase.IdsOf("logged-exceptions")];

    /// <summary>
    /// The text that .NET kept, then the recorded frames, are the stack that the exception told the program, and the list
    /// of exceptions names the first method of each part.
    /// </summary>
    [Theory]
    [MemberData(nameof(LoggedIds))]
    public void An_exception_in_a_log_has_the_stack_it_had_in_the_program(string id)
    {
        using DumpSession session = Open(id);
        ExceptionListReport list = HeapExceptions.Take(session, TestContext.Current.CancellationToken).Report(new ExceptionListOptions { Top = int.MaxValue });
        List<ExceptionDetail> read = [.. Exceptions(session).Select(e => ClrMapping.Exception(e, session.Dac))];
        foreach (JsonNode? logged in CorpusCase.Load(id).Facts["exceptions"]!.AsArray())
        {
            // The facts of each hold those of its first inner exception.
            ExceptionDetail? exception = Assert.Single(read, e => e.Type == logged!["type"]!.GetValue<string>() && e.InnerExceptionCount == Several(logged) && StackMatches(e, logged));
            for (JsonNode? told = logged; told is not null; told = told["inner"], exception = exception.InnerException)
            {
                Assert.NotNull(exception);
                Assert.Equal((told["type"]!.GetValue<string>(), Several(told)), (exception.Type, exception.InnerExceptionCount));
                Assert.True(StackMatches(exception, told), $"{exception.Type}: {string.Join(" | ", exception.KeptStack?.Lines ?? [])} | {string.Join(" | ", exception.Frames.Select(static f => f.Name))}");

                ExceptionEntry entry = Assert.Single(list.Exceptions!.Items, e => e.Address == exception.Address);
                Assert.Equal((exception.KeptStack?.ThrownIn, exception.Frames is [var first, ..] ? first.Name : null), (entry.KeptThrowSite, entry.ThrowSite?.Name));
            }
        }

        static int? Several(JsonNode told) => told["innerExceptions"]!.GetValue<int>() is > 1 and var several ? several : null;
    }

    /// <summary>
    /// The arrays that keep the stacks are of basic types, which a minidump that .NET 8 or 10 writes on Windows does not
    /// describe. A copy of a Linux dump without them has the same stacks.
    /// </summary>
    [Theory]
    [MemberData(nameof(LoggedIds))]
    public void Exceptions_have_their_stacks_in_a_dump_without_the_basic_types(string id)
    {
        Assert.SkipUnless(OperatingSystem.IsLinux(), "Memory is taken out of a Linux core only.");
        var corpusCase = CorpusCase.Load(id);
        string copy = Path.Combine(Path.GetTempPath(), $"dumpminer-{Guid.NewGuid():N}.dmp");
        try
        {
            File.Copy(corpusCase.DumpPath, copy);
            DumpMemory.Hide(copy, LackingBasicTypesTests.Memory(corpusCase));

            using DumpSession whole = Open(corpusCase, corpusCase.DumpPath);
            using DumpSession lacking = Open(corpusCase, copy);
            foreach (ClrException exception in Exceptions(whole))
            {
                Assert.Equal(Stack(whole, exception), Stack(lacking, lacking.Runtime!.Heap.GetObject(exception.Address).AsException()!));
            }
        }
        finally
        {
            File.Delete(copy);
        }

        // The names differ in the basic types among a method's type arguments.
        static IEnumerable<string?> Stack(DumpSession session, ClrException exception) => ClrMapping.Exception(exception, session.Dac).Frames.Select(static f => f.InstructionPointer);
    }

    /// <summary>
    /// A heap dump that .NET 8 writes on Windows has nothing at the descriptors of dynamic methods. A copy of a Linux dump without
    /// them has the names from the objects that the exception keeps.
    /// </summary>
    [Theory]
    [MemberData(nameof(LoggedIds))]
    public void A_dynamic_method_in_an_exceptions_stack_has_its_name_without_the_runtimes_record_of_it(string id)
    {
        Assert.SkipUnless(OperatingSystem.IsLinux(), "Memory is taken out of a Linux core only.");
        var corpusCase = CorpusCase.Load(id);
        string copy = Path.Combine(Path.GetTempPath(), $"dumpminer-{Guid.NewGuid():N}.dmp");
        try
        {
            using DumpSession whole = Open(corpusCase, corpusCase.DumpPath);
            (ulong Exception, ulong MethodDesc, string? Name)[] methods =
            [
                .. from exception in Exceptions(whole)
                   from frame in ExceptionStack.Frames(exception)
                   let method = StackReport.DynamicMethodAt(whole.Dac, frame)
                   where method is not null
                   select (exception.Address, method.Value.MethodDesc, method.Value.Name),
            ];
            Assert.NotEmpty(methods);
            File.Copy(corpusCase.DumpPath, copy);
            DumpMemory.Hide(copy, methods.Select(static m => (m.MethodDesc, m.MethodDesc + sizeof(ulong))));

            using DumpSession lacking = Open(corpusCase, copy);
            foreach (IGrouping<ulong, (ulong Exception, ulong MethodDesc, string? Name)> thrown in methods.GroupBy(static m => m.Exception))
            {
                ClrException there = whole.Runtime!.Heap.GetObject(thrown.Key).AsException()!;
                Assert.All(thrown, m => Assert.StartsWith($"{StackReport.DynamicClass}{ExceptionStack.KeptMethod(there, m.MethodDesc)}(", m.Name, StringComparison.Ordinal));
                Assert.Equal(
                    ClrMapping.Exception(there, whole.Dac).Frames.Select(static f => f.Name),
                    ClrMapping.Exception(lacking.Runtime!.Heap.GetObject(thrown.Key).AsException()!, lacking.Dac).Frames.Select(static f => f.Name));
            }
        }
        finally
        {
            File.Delete(copy);
        }
    }

    /// <summary>Few exceptions go through a dynamic method, and .NET 8 has null in place of the array for the others.</summary>
    [Theory]
    [MemberData(nameof(CorpusCase.Ids), MemberType = typeof(CorpusCase))]
    public void An_exception_keeps_no_name_for_what_is_no_dynamic_method(string id)
    {
        using DumpSession session = Open(id);
        Assert.All(Exceptions(session), static e => Assert.Null(ExceptionStack.KeptMethod(e, 1)));
    }

    // The runtime leaves some of the recorded frames out of its text, such as those that only throw an exception again.
    private static bool StackMatches(ExceptionDetail exception, JsonNode told)
    {
        string[] lines = [.. (told["stackTrace"]?.GetValue<string>() ?? string.Empty).Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)];
        IReadOnlyList<string> kept = exception.KeptStack?.Lines ?? [];
        if (!lines.Take(kept.Count).SequenceEqual(kept))
        {
            return false;
        }

        var frames = new Queue<string>(exception.Frames.Select(static f => Plain(f.Name)));
        string[] methods = [.. lines.Skip(kept.Count).Where(static l => !l.StartsWith("---", StringComparison.Ordinal)).Select(static l => Plain(l["at ".Length..l.IndexOf('(', StringComparison.Ordinal)]))];
        return methods.All(method =>
        {
            while (frames.TryDequeue(out string? frame))
            {
                if (frame == method)
                {
                    return true;
                }
            }

            return false;
        }) && (methods.Length > 0) == (exception.FrameCount > 0);
    }

    // The runtime's text writes Outer.Inner and Method[T], ClrMD Outer+Inner and Method, and it names no type for a method that
    // the program made as it ran.
    private static string Plain(string method) => method.Split('[')[0].Replace('+', '.').Replace("DynamicClass.", string.Empty, StringComparison.Ordinal);

    private static IEnumerable<ClrException> Exceptions(DumpSession session) =>
        session.Runtime!.Heap.EnumerateObjects().Where(static o => o.IsException).Select(static o => o.AsException()).OfType<ClrException>();

    private static DumpSession Open(string id)
    {
        var corpusCase = CorpusCase.Load(id);
        return Open(corpusCase, corpusCase.DumpPath);
    }

    private static DumpSession Open(CorpusCase corpusCase, string path) =>
        DumpSession.Open(path, corpusCase.OpenOptions with { Symbols = new SymbolStoreOptions { Offline = true } }, TestContext.Current.CancellationToken);
}
