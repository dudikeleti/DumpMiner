// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Buffers.Binary;
using DumpMiner.Dumps;

namespace DumpMiner.Tests.Dumps;

public sealed class RuntimeAsyncMethodsTests
{
    private const ulong MethodDesc = 0x7f00_0000_1000;

    // The sizes .NET 11.0 publishes for a 64-bit process.
    private const string Types = """
        "MethodDesc": { "!": 16, "Flags": 6 },
        "MethodImpl": { "!": 16 },
        "InstantiatedMethodDesc": { "!": 40 },
        "FCallMethodDesc": { "!": 24 }
        """;

    // The slots that the descriptor's flags add stand before the one with the async flags.
    [Theory]
    [InlineData(0x40, 16)]
    [InlineData(0x40 | 0x8, 24)]
    [InlineData(0x40 | 0x10, 32)]
    [InlineData(0x40 | 0x20, 24)]
    [InlineData(0x40 | 0x8 | 0x10 | 0x20, 48)]
    [InlineData(0x40 | 5, 40)]
    [InlineData(0x40 | 0x20 | 5, 48)]
    public void A_wrapper_is_told_by_the_flags_after_the_descriptor_s_own_slots(int flags, int offset)
    {
        RuntimeAsyncMethods methods = Methods(flags, offset, 0x12);

        Assert.True(methods.IsWrapper(MethodDesc));
        Assert.False(methods.IsFormOfOtherMethod(MethodDesc));
    }

    [Theory]
    [InlineData(0x02, false, false)]
    [InlineData(0x05, false, false)]
    [InlineData(0x0d, false, false)]
    [InlineData(0x12, true, false)]
    [InlineData(0x15, false, true)]
    [InlineData(0x1d, false, true)]
    public void The_async_form_of_a_method_that_is_not_async_is_no_wrapper(int asyncFlags, bool wrapper, bool other)
    {
        RuntimeAsyncMethods methods = Methods(0x40, 16, asyncFlags);

        Assert.Equal((wrapper, other), (methods.IsWrapper(MethodDesc), methods.IsFormOfOtherMethod(MethodDesc)));
    }

    [Fact]
    public void Only_code_that_is_called_as_async_code_takes_a_continuation_and_the_dump_may_not_say()
    {
        Assert.True(Methods(0x40, 16, 0x05).TakesContinuation(MethodDesc));
        Assert.False(Methods(0x40, 16, 0x12).TakesContinuation(MethodDesc));
        Assert.False(Methods(0, 16, 0x05).TakesContinuation(MethodDesc));
        Assert.Null(Methods(0x40, 16, 0x05).TakesContinuation(MethodDesc + 0x1000));
        Assert.Null(Methods(0x40 | 2, 16, 0x05).TakesContinuation(MethodDesc));
    }

    // Without the flag that says that the slot is there, what stands at its place is something else; a class of
    // descriptors whose size the runtime does not publish cannot be read past.
    [Theory]
    [InlineData(0, 16)]
    [InlineData(0x20, 24)]
    [InlineData(0x40 | 2, 16)]
    public void A_descriptor_without_the_slot_or_of_an_unknown_size_is_neither(int flags, int offset)
    {
        RuntimeAsyncMethods methods = Methods(flags, offset, 0x12);

        Assert.False(methods.IsWrapper(MethodDesc));
        Assert.False(methods.IsFormOfOtherMethod(MethodDesc));
    }

    [Fact]
    public void A_descriptor_the_dump_lacks_is_neither()
    {
        RuntimeAsyncMethods methods = Methods(0x40, 16, 0x12);

        Assert.False(methods.IsWrapper(MethodDesc + 0x1000));
        Assert.False(methods.IsWrapper(0));
    }

    [Fact]
    public void A_runtime_that_describes_no_async_forms_has_none() =>
        Assert.Null(RuntimeAsyncMethods.TryCreate(Descriptor(Types), static (_, _) => 0));

    private static RuntimeAsyncMethods Methods(int flags, int asyncDataOffset, int asyncFlags)
    {
        byte[] memory = new byte[96];
        BinaryPrimitives.WriteUInt16LittleEndian(memory.AsSpan(6), (ushort)flags);
        BinaryPrimitives.WriteInt32LittleEndian(memory.AsSpan(asyncDataOffset), asyncFlags);
        return Assert.IsType<RuntimeAsyncMethods>(RuntimeAsyncMethods.TryCreate(Descriptor($$"""{{Types}}, "AsyncMethodData": { "!": 24, "Flags": 0 }"""), (address, buffer) =>
        {
            if (address < MethodDesc || address - MethodDesc + (ulong)buffer.Length > (ulong)memory.Length)
            {
                return 0;
            }

            memory.AsSpan((int)(address - MethodDesc), buffer.Length).CopyTo(buffer);
            return buffer.Length;
        }));
    }

    private static RuntimeDataDescriptor Descriptor(string types) =>
        RuntimeDataDescriptor.Parse(System.Text.Encoding.UTF8.GetBytes($$"""{ "version": 0, "types": { {{types}} } }"""), []);
}
