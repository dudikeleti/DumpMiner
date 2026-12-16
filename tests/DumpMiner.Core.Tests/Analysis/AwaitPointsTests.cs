// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using DumpMiner.Analysis;

namespace DumpMiner.Tests.Analysis;

public sealed class AwaitPointsTests
{
    private const string State = "0x04000012";

    private static ILInstruction At(int offset, string opCode, string? operand = null, string? token = null) => new(offset, opCode, operand, token, "00");

    // ldarg.0; ldc.i4 N; dup; stloc.0; stfld <>1__state, as the C# compiler stores a state before the method waits.
    private static IEnumerable<ILInstruction> Store(int offset, string constant, string? operand = null, string token = State) =>
    [
        At(offset, "ldarg.0"),
        At(offset + 1, constant, operand),
        At(offset + 2, "dup"),
        At(offset + 3, "stloc.0"),
        At(offset + 4, "stfld", "int32 Shop.Orders/'<CountAsync>d__0'::'<>1__state'", token),
    ];

    [Fact]
    public void A_state_is_the_await_whose_store_names_it_not_the_await_in_that_place()
    {
        // The second store in the code is of state 0: the order of the stores says nothing.
        ILInstruction[] code =
        [
            .. Store(0x10, "ldc.i4.1"),
            .. Store(0x30, "ldc.i4.0"),
            .. Store(0x50, "ldc.i4.s", "12"),
            .. Store(0x70, "ldc.i4", "300"),
        ];

        Assert.Equal(new Dictionary<int, int> { [1] = 0x11, [0] = 0x31, [12] = 0x51, [300] = 0x71 }, AwaitPoints.Yields(code, State));
    }

    [Fact]
    public void Only_a_store_of_a_waiting_state_into_the_state_field_counts()
    {
        ILInstruction[] code =
        [
            // Running again, and finished.
            .. Store(0x10, "ldc.i4.m1"),
            .. Store(0x20, "ldc.i4.s", "-2"),
            // Another field of the state machine.
            .. Store(0x30, "ldc.i4.0", token: "0x04000013"),
            // A store without the copy the compiler keeps in a local.
            At(0x40, "ldarg.0"),
            At(0x41, "ldc.i4.1"),
            At(0x42, "stfld", null, State),
        ];

        Assert.Empty(AwaitPoints.Yields(code, State));
    }

    [Fact]
    public void A_generic_state_machine_names_its_state_field_through_a_member_reference()
    {
        Assert.Equal(new Dictionary<int, int> { [0] = 0x11 }, AwaitPoints.Yields([.. Store(0x10, "ldc.i4.0", token: "0x0a000020")], State));
    }
}
