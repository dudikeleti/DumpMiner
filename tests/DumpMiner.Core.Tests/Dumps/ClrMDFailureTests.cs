// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Globalization;
using DumpMiner.Dumps;
using Microsoft.Diagnostics.Runtime;

namespace DumpMiner.Tests.Dumps;

public sealed class ClrMDFailureTests
{
    [Fact]
    public void An_exception_that_ClrMD_throws_is_named_with_the_method_that_threw_it()
    {
        string file = Path.GetTempFileName();
        try
        {
            File.WriteAllBytes(file, new byte[4096]);
            Exception thrown = Assert.ThrowsAny<Exception>(() => DataTarget.LoadDump(file).Dispose());

            string? failure = DumpSession.ClrMDFailure(thrown);

            Assert.Equal($"ClrMD failed with {thrown.GetType().Name} in DataTarget.CreateDumpReader", failure);
        }
        finally
        {
            File.Delete(file);
        }
    }

    [Fact]
    public void A_read_past_the_end_of_a_cut_short_dump_is_a_failure_to_read_the_dump()
    {
        // ClrMD's memory-mapped reader reports it as running out of memory, with the read's error inside.
        var thrown = new InsufficientMemoryException("Read failed.", new IOException("Past the end."));

        Assert.Equal("ClrMD could not read a part of the dump file, which is cut short or damaged", DumpSession.ClrMDFailure(thrown));
        Assert.True(DumpSession.IsUnreadable(thrown));
    }

    [Fact]
    public void Running_out_of_memory_or_stack_space_is_no_ClrMD_failure()
    {
        Assert.Null(DumpSession.ClrMDFailure(new InsufficientMemoryException()));
        Assert.Null(DumpSession.ClrMDFailure(new InsufficientExecutionStackException()));
    }

    [Fact]
    public void A_check_that_ClrMD_makes_of_its_caller_is_not_a_ClrMD_failure()
    {
        Exception thrown = Assert.Throws<InvalidOperationException>(() => default(ClrObject).ReadObjectField("_field"));

        Assert.Null(DumpSession.ClrMDFailure(thrown));
    }

    [Fact]
    public void A_null_argument_that_ClrMD_rejects_is_not_a_ClrMD_failure()
    {
        Exception thrown = Assert.ThrowsAny<ArgumentException>(() => DataTarget.LoadDump(null!).Dispose());

        Assert.Null(DumpSession.ClrMDFailure(thrown));
    }

    [Fact]
    public void An_exception_that_the_framework_throws_for_DumpMiner_is_not_ClrMD_s()
    {
        Exception thrown = Assert.Throws<FormatException>(() => int.Parse("not a number", CultureInfo.InvariantCulture));

        Assert.Null(DumpSession.ClrMDFailure(thrown));
    }

    [Fact]
    public void An_exception_that_DumpMiner_throws_is_not_ClrMD_s()
    {
        Exception thrown = Assert.Throws<InvalidOperationException>(() => ThrowOwn());

        Assert.Null(DumpSession.ClrMDFailure(thrown));
    }

    [Fact]
    public void An_exception_that_was_never_thrown_is_not_ClrMD_s()
    {
        Assert.Null(DumpSession.ClrMDFailure(new InvalidDataException("never thrown")));
    }

    private static void ThrowOwn() => throw new InvalidOperationException("DumpMiner's own failure");
}
