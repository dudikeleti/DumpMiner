// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using DumpMiner.Dumps;
using DumpMiner.Native;

namespace DumpMiner.Core.Tests.Dumps;

public sealed class DacFrameTests
{
    private static readonly DacVariable This = new("this", DacValueFlags.Reference, [1, 0, 0, 0, 0, 0, 0, 0], 0x1000, InRegister: false);
    private static readonly DacVariable Count = new("", DacValueFlags.Primitive, [2, 0, 0, 0], 0x1008, InRegister: false);

    // SOS prints none of a frame's variables after one that the library fails to read, and what DumpMiner lists agrees with it.
    [Fact]
    public void A_variable_that_fails_to_be_read_leaves_the_others_to_the_search_and_none_to_the_list()
    {
        DacFrame frame = Frame([This], [null, Count]);

        Assert.True(frame.Failed);
        Assert.Null(frame.Arguments);
        Assert.Null(frame.Locals);
        Assert.Equal([This], frame.ReadArguments);
        Assert.Equal([null, Count], frame.ReadLocals);
    }

    [Fact]
    public void Variables_that_were_all_read_are_listed()
    {
        DacFrame frame = Frame([This], [Count]);

        Assert.False(frame.Failed);
        Assert.Equal([This], frame.Arguments);
        Assert.Equal([Count], frame.Locals);
    }

    [Fact]
    public void A_method_without_an_IL_header_in_the_dump_still_lists_its_arguments()
    {
        DacFrame frame = Frame([This], null);

        Assert.False(frame.Failed);
        Assert.Equal([This], frame.Arguments);
        Assert.Null(frame.Locals);
    }

    private static DacFrame Frame(DacVariable?[]? arguments, DacVariable?[]? locals) =>
        new(0x1000, 0x2000, arguments, locals) { Registers = new X64Registers() };
}
