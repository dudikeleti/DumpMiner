// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Globalization;
using DumpMiner.Dumps;
using Microsoft.Diagnostics.Runtime;

namespace DumpMiner.Analysis;

/// <summary>
/// Where calls of async methods wait: the await of the state their state machine holds, at the IL offset where the
/// state machine's <c>MoveNext</c> stores that state before it returns to wait, and the source line of that offset. A
/// method that runtime async runs has no state machine; its continuation says which await of the method it resumes at.
/// </summary>
/// <remarks>
/// The C# compiler stores the state of an await just before the method yields to wait for it, as
/// <c>ldc.i4 N; dup; stloc; stfld &lt;&gt;1__state</c>, in debug and release builds alike. The store, not the order of
/// the awaits, says which await a state is, so a method whose states are not numbered in source order is read right.
/// </remarks>
internal sealed class AwaitPoints(DumpSession session, SourceLines sources)
{
    private const string StateField = "<>1__state";

    private readonly Dictionary<ulong, (int MoveNext, Dictionary<int, int> Yields)?> _machines = [];

    /// <summary>The await a method that runtime async runs waits at; null when the dump does not say which method it is.</summary>
    public AwaitPoint? Of(SuspendedMethod suspended)
    {
        if (suspended is not { Method: { } method, State: { } state })
        {
            return null;
        }

        if (suspended.IlOffset is not { } offset)
        {
            return new AwaitPoint { State = state, IlOffset = null, Source = null, SourceNote = SourceNote.NoIlOffset };
        }

        (SourceLocation? source, SourceNote? note) = sources.Find(method, offset);
        return new AwaitPoint { State = state, IlOffset = offset, Source = source, SourceNote = note };
    }

    /// <summary>The await a call waits at; null while it runs, once it finished, and for a call with no C# state machine.</summary>
    public AwaitPoint? Of(ClrObject call)
    {
        if (ClrTasks.StateMachineIn(call) is not { } machine ||
            machine.Type.GetFieldByName(StateField) is not { ElementType: ClrElementType.Int32 } field ||
            field.Read<int>(machine.Address, machine.Interior) is not (>= 0 and var state))
        {
            return null;
        }

        if (!_machines.TryGetValue(machine.Type.MethodTable, out var read))
        {
            read = Read(machine.Type, field);
            _machines.Add(machine.Type.MethodTable, read);
        }

        if (read is not var (moveNext, yields) || !yields.TryGetValue(state, out int offset))
        {
            return new AwaitPoint { State = state, IlOffset = null, Source = null, SourceNote = SourceNote.NoIlOffset };
        }

        (SourceLocation? source, SourceNote? note) = sources.Find(machine.Type.Module, moveNext, offset);
        return new AwaitPoint { State = state, IlOffset = offset, Source = source, SourceNote = note };
    }

    // MoveNext by the methods ClrMD lists, or by its module's metadata when ClrMD leaves it out, as it can on a heap dump.
    private (int, Dictionary<int, int>)? Read(ClrType machine, ClrInstanceField state)
    {
        (MethodIL? il, int token) = machine.Methods.FirstOrDefault(static m => m.Name == "MoveNext") is { } listed
            ? (MethodBodyReader.Read(session, listed).IL, listed.MetadataToken)
            : (MethodBodyReader.ReadDefined(session, machine, "MoveNext", out int defined)?.IL, defined);
        return il is null ? null : (token, Yields(il.Instructions, ILNames.Token(state.Token)));
    }

    /// <summary>The IL offset of each state's store before a yield, by state, from the code of <c>MoveNext</c>.</summary>
    internal static Dictionary<int, int> Yields(IReadOnlyList<ILInstruction> code, string stateToken)
    {
        Dictionary<int, int> yields = [];
        for (int i = 0; i + 3 < code.Count; i++)
        {
            // A generic state machine names its own field through a member reference, not by the field's definition.
            if (Constant(code[i]) is >= 0 and var state && code[i + 1].OpCode == "dup" && code[i + 2].OpCode.StartsWith("stloc", StringComparison.Ordinal) &&
                code[i + 3] is { OpCode: "stfld", Token: { } token } && (token == stateToken || token.StartsWith("0x0a", StringComparison.Ordinal)))
            {
                yields.TryAdd(state, code[i].Offset);
            }
        }

        return yields;
    }

    private static int? Constant(ILInstruction instruction) => instruction.OpCode switch
    {
        ['l', 'd', 'c', '.', 'i', '4', '.', var digit] when char.IsAsciiDigit(digit) => digit - '0',
        "ldc.i4.s" or "ldc.i4" when int.TryParse(instruction.Operand, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out int value) => value,
        _ => null,
    };
}

/// <summary>The await a call of an async method waits at.</summary>
public sealed record AwaitPoint
{
    /// <summary>
    /// The number of the await: the state machine's <c>&lt;&gt;1__state</c>, which the compiler gave it, or, for a method
    /// that runtime async runs, the <c>State</c> of its continuation, which the runtime's compiler gave it.
    /// </summary>
    public required int State { get; init; }

    /// <summary>
    /// The IL offset in the state machine's <c>MoveNext</c> where it stores that state before it waits; null when that
    /// IL cannot be read, as when the dump lacks the module's image and no file of the same build is found, or holds no
    /// such store, as a state machine the C# compiler did not write. For a method that runtime async runs, the offset of
    /// the await in the method's own IL; null when the runtime maps the await to none.
    /// </summary>
    public required int? IlOffset { get; init; }

    /// <summary>The source line of the await, from the module's PDB; null when not known, and <see cref="SourceNote"/> says why.</summary>
    public required SourceLocation? Source { get; init; }

    /// <summary>Why <see cref="Source"/> is not known.</summary>
    public required SourceNote? SourceNote { get; init; }
}
