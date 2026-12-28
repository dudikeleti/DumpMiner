// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using DumpMiner.Analysis;
using DumpMiner.Code;
using DumpMiner.Dumps;
using Microsoft.Diagnostics.Runtime;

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

    // The record is planted: the compiler makes such a one only by the profile of a run and for few methods.
    [Theory]
    [MemberData(nameof(Cases))]
    public void A_variable_is_not_read_from_a_register_that_the_code_has_put_something_else_in(string id)
    {
        CorpusCase corpusCase = CorpusCase.Load(id);
        Assert.SkipUnless(corpusCase.Architecture == "x64", "Registers are read on x64 only.");
        using DumpSession session = DumpSession.Open(corpusCase.DumpPath, corpusCase.OpenOptions, TestContext.Current.CancellationToken);
        ClrRuntime runtime = session.Runtime!;
        var code = new CodeReader(session, runtime);
        CrashFrame failing = runtime.Threads.Where(static t => t.CurrentException is not null)
            .Select(t => CrashStack.Read(session, runtime, code, t.CurrentException!, t)?.Frames[0])
            .Single(static f => f is { Faulted: true, Method.Name: "KeptOnStack" })!;
        Assert.SkipUnless(failing is { Live.ReadLocals: not null, Native: not null, Stop: >= 0 }, "The dump lacks the code of the method, or what the runtime keeps of it.");

        int register = NativeCode.Number(failing.Native!.Instructions[failing.Stop].MemoryBase)!.Value;
        Assert.True(failing.Live!.Registers.TryGet(register, out ulong value) && value == 0);
        DacFrame Holding(ulong inRegister) => new(failing.Live.StackPointer, failing.Live.InstructionPointer, failing.Live.ReadArguments,
            [new DacVariable("", DacValueFlags.Reference, BitConverter.GetBytes(inRegister), Home: null, InRegister: true) { Register = register }, .. failing.Live.ReadLocals!.Skip(1)])
        { Registers = failing.Live.Registers };
        var planted = new CrashFrame(session, runtime, code, failing.Method, failing.Address, faulted: true, Holding(value), allRegisters: true, StaleObjects.None, resumed: false,
            _ => Holding(DacVariable.Mark + (ulong)register));

        Assert.Equal(DumpValueKind.Unknown, planted.Variable(new ILLocal(0, 0)).Kind);
    }

    private static IEnumerable<ClrType> Bases(ClrType? type)
    {
        for (; type is not null; type = type.BaseType)
        {
            yield return type;
        }
    }
}
