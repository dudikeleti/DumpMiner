// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using DumpMiner.Analysis;
using DumpMiner.Code;
using DumpMiner.Dumps;
using Microsoft.Diagnostics.Runtime;
using Register = Iced.Intel.Register;

namespace DumpMiner.Tests.Corpus;

/// <summary>The variables of the frames that failed, against the objects of the dump.</summary>
public sealed class CrashFrameTests
{
    public static TheoryData<string> Cases => CorpusCase.CrashIds("crash-shapes-");

    // The compiler goes on to record a variable in the register that it was set in after the code has used that for something else,
    // where it has stored the variable on the stack.
    [Theory]
    [MemberData(nameof(Cases))]
    public void A_register_that_a_variable_is_said_to_be_in_has_an_object_of_its_type(string id)
    {
        CorpusCase corpusCase = CorpusCase.Load(id);
        Assert.SkipUnless(corpusCase.Architecture == "x64", "Registers are read on x64 only.");
        using DumpSession session = DumpSession.Open(corpusCase.DumpPath, corpusCase.OpenOptions, TestContext.Current.CancellationToken);
        ClrRuntime runtime = session.Runtime!;
        var code = new CodeReader(session, runtime);
        int held = 0;
        List<string> others = [];
        foreach (ClrThread thread in runtime.Threads.Where(static t => t.CurrentException is not null))
        {
            if (CrashStack.Read(session, runtime, code, thread.CurrentException!, thread) is not { Frames: [{ Faulted: true, Flow.Method: var method } failing, ..] })
            {
                continue;
            }

            IEnumerable<(ILExpression, DeclaredType?)> variables =
            [
                .. Enumerable.Range(0, method.ArgumentCount).Select(i => ((ILExpression)new ILArgument(0, i), method.Parameter(i)?.Type)),
                .. method.Locals.Select(static (type, i) => ((ILExpression)new ILLocal(0, i), (DeclaredType?)type)),
            ];
            foreach ((ILExpression variable, DeclaredType? declared) in variables)
            {
                if (declared is not { Kind: ClrElementType.Class or ClrElementType.String, Name: var name } || name.Contains('<') || failing.RegisterOf(variable) is not { } register
                    || failing.Variable(variable) is not { Kind: DumpValueKind.Reference, Bits: not 0 and var address })
                {
                    continue;
                }

                held++;
                ClrType? type = runtime.Heap.GetObjectType(address);
                if (!Bases(type).Any(b => b.Name == name))
                {
                    others.Add($"{failing.Method.Type.Name}.{failing.Method.Name}: {variable} is a {name}, and register {register} has {address:x} ({type?.Name ?? "no object"})");
                }
            }
        }

        Assert.True(others.Count == 0, $"{others.Count} of {held}: {string.Join(Environment.NewLine, others)}");
    }

    // Most minidumps lack what the runtime knows of the code, so there only the start tells.
    [Theory]
    [MemberData(nameof(Cases))]
    public void The_start_of_the_code_shows_whether_it_took_over_from_other_code_during_a_loop(string id)
    {
        CorpusCase corpusCase = CorpusCase.Load(id);
        Assert.SkipUnless(corpusCase.Architecture == "x64", "Machine code is read on x64 only.");
        using DumpSession session = DumpSession.Open(corpusCase.DumpPath, corpusCase.OpenOptions, TestContext.Current.CancellationToken);
        ClrRuntime runtime = session.Runtime!;
        var code = new CodeReader(session, runtime);
        int called = 0;
        int tookOver = 0;
        List<string> others = [];
        foreach ((ClrMethod method, ulong address) in runtime.Threads.Where(static t => t.CurrentException is not null)
            .SelectMany(static t => t.EnumerateStackTrace()).Where(static f => f.Method is not null).Select(static f => (f.Method!, f.InstructionPointer)).Distinct())
        {
            // The first instruction of a method can be the one that failed. What is before it belongs to another method.
            if (NativeCode.Regions(session, address - 1) is not [var before, ..] || NativeCode.Regions(session, address) is not [var at, ..] || before != at
                || code.Compiled.Tier(method, address - 1).Tier is not { } tier || code.Method(method) is not { } il
                || NativeCode.At(session, runtime, method.Type.Module, address, returns: true) is not { HasStart: true } native)
            {
                continue;
            }

            (called, tookOver) = tier == CodeTier.Tier1Osr ? (called, tookOver + 1) : (called + 1, tookOver);
            if (native.TakesOver(il.NativeArgumentCount) != (tier == CodeTier.Tier1Osr))
            {
                others.Add($"{method.Type.Name}.{method.Name}: {tier}, starts with {string.Join("; ", native.Instructions.Take(8))}");
            }
        }

        Assert.SkipWhen(called < 100, $"The dump tells of {called} methods only what the runtime knows of their code and how that starts.");
        Assert.True(others.Count == 0, $"{others.Count} of {called} called and {tookOver} that took over: {string.Join(Environment.NewLine, others)}");

        // Of some dumps of Windows, only the code next to where the frames stopped is there.
        Assert.True(tookOver > 0 || called < 300 || !corpusCase.Scenario.StartsWith("crash-shapes-release", StringComparison.Ordinal), $"No code of {called} took over.");
    }

    // The record is planted: the compiler makes such a one only by the profile of a run and for few methods.
    [Theory]
    [MemberData(nameof(Cases))]
    public void A_variable_is_not_read_from_a_register_that_the_code_has_put_something_else_in(string id)
    {
        CorpusCase corpusCase = CorpusCase.Load(id);
        Assert.SkipUnless(corpusCase.Architecture == "x64", "Registers are read on x64 only.");
        using DumpSession session = DumpSession.Open(corpusCase.DumpPath, corpusCase.OpenOptions, TestContext.Current.CancellationToken);
        CrashFrame failing = Failing(session, "KeptOnStack");
        Assert.SkipUnless(failing is { Live.ReadLocals: not null, Native.IsWhole: true, Stop: >= 0 }, "The dump lacks code of the method, or what the runtime keeps of it.");

        int register = NativeCode.Number(failing.Native!.Instructions[failing.Stop].MemoryBase)!.Value;
        Assert.True(failing.Live!.Registers.TryGet(register, out ulong value) && value == 0);

        Assert.Equal(DumpValueKind.Unknown, Holding(session, failing, new ILLocal(0, 0), register, value).Variable(new ILLocal(0, 0)).Kind);
    }

    // Without the code nothing shows what else was put there. The compiler stores a variable that a handler reads on the stack
    // where it sets it, and others only where it runs out of registers.
    [Theory]
    [MemberData(nameof(Cases))]
    public void A_variable_that_a_handler_reads_is_not_read_from_a_register_without_the_code_of_the_method(string id)
    {
        Assert.SkipUnless(OperatingSystem.IsLinux(), "Memory is taken out of a Linux core only.");
        CorpusCase corpusCase = CorpusCase.Load(id);
        Assert.SkipUnless(corpusCase.Architecture == "x64", "Registers are read on x64 only.");
        string copy = Path.Combine(Path.GetTempPath(), $"dumpminer-{Guid.NewGuid():N}.dmp");
        try
        {
            File.Copy(corpusCase.DumpPath, copy);
            using (DumpSession whole = DumpSession.Open(corpusCase.DumpPath, corpusCase.OpenOptions, TestContext.Current.CancellationToken))
            {
                DumpMemory.Hide(copy, CorpusCase.CodeAwayFromFrames(whole));
            }

            using DumpSession session = DumpSession.Open(copy, corpusCase.OpenOptions, TestContext.Current.CancellationToken);
            int register = NativeCode.Number(Register.RBX)!.Value;

            Assert.Equal(DumpValueKind.Unknown, Holding(session, Failing(session, "InTry"), new ILArgument(0, 0), register, 0).Variable(new ILArgument(0, 0)).Kind);
            Assert.Equal(DumpValue.Null, Holding(session, Failing(session, "KeptOnStack"), new ILLocal(0, 0), register, 0).Variable(new ILLocal(0, 0)));
        }
        finally
        {
            File.Delete(copy);
        }
    }

    private static CrashFrame Failing(DumpSession session, string method)
    {
        var code = new CodeReader(session, session.Runtime!);
        return session.Runtime!.Threads.Where(static t => t.CurrentException is not null).Select(t => CrashStack.Read(session, session.Runtime, code, t.CurrentException!, t)?.Frames[0])
            .Single(f => f is { Faulted: true } && f.Method.Name == method)!;
    }

    // A frame whose runtime says that the first argument or local variable is in a register, wherever the frame stops.
    private static CrashFrame Holding(DumpSession session, CrashFrame failing, ILExpression first, int register, ulong value)
    {
        return new CrashFrame(session, session.Runtime!, new CodeReader(session, session.Runtime!), failing.Method, failing.Address, faulted: true, Live(value), allRegisters: true, StaleObjects.None, resumed: false,
            _ => Live(DacVariable.Mark + (ulong)register));

        DacFrame Live(ulong held)
        {
            DacFrame live = failing.Live!;
            DacVariable[] variable = [new DacVariable("", DacValueFlags.Reference, BitConverter.GetBytes(held), Home: null, InRegister: true) { Register = register }];
            return new(live.StackPointer, live.InstructionPointer, first is ILArgument ? variable : live.ReadArguments, first is ILLocal ? variable : live.ReadLocals) { Registers = live.Registers };
        }
    }

    private static IEnumerable<ClrType> Bases(ClrType? type)
    {
        for (; type is not null; type = type.BaseType)
        {
            yield return type;
        }
    }
}
