// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using DumpMiner.Analysis;

namespace DumpMiner.Tests.Analysis;

public sealed class SemaphoreWaitersTests
{
    private const string Gate = "class [System.Threading]System.Threading.SemaphoreSlim Shop.PriceBook::_gate";
    private const string Release = "int32 [System.Threading]System.Threading.SemaphoreSlim::Release()";
    private const string ReleaseMany = "int32 [System.Threading]System.Threading.SemaphoreSlim::Release(int32)";

    [Fact]
    public void A_release_of_the_field_right_after_loading_it_releases_the_field()
    {
        Assert.True(SemaphoreWaiters.ReleasesField([Op(0, "ldloc.1"), Op(1, "ldfld", Gate), Op(6, "callvirt", Release), Op(11, "pop")], "Shop.PriceBook", "_gate"));
        Assert.True(SemaphoreWaiters.ReleasesField([Op(0, "ldloc.1"), Op(1, "ldfld", Gate), Op(6, "ldc.i4.2"), Op(7, "callvirt", ReleaseMany)], "Shop.PriceBook", "_gate"));
    }

    [Theory]
    [InlineData("Shop.PriceBook", "_other")]
    [InlineData("Shop.RateTable", "_gate")]
    [InlineData("Shop.Price", "_gate")]
    public void A_release_of_another_field_does_not_count(string declaringType, string field) =>
        Assert.False(SemaphoreWaiters.ReleasesField([Op(0, "ldloc.1"), Op(1, "ldfld", Gate), Op(6, "callvirt", Release)], declaringType, field));

    [Fact]
    public void A_field_loaded_but_released_through_a_copy_or_not_released_does_not_count()
    {
        // var gate = _gate; ... gate.Release();
        Assert.False(SemaphoreWaiters.ReleasesField([Op(0, "ldfld", Gate), Op(5, "stloc.2"), Op(6, "ldloc.2"), Op(7, "callvirt", Release)], "Shop.PriceBook", "_gate"));

        // await _gate.WaitAsync();
        Assert.False(SemaphoreWaiters.ReleasesField(
            [Op(0, "ldfld", Gate), Op(5, "callvirt", "class [System.Runtime]System.Threading.Tasks.Task [System.Threading]System.Threading.SemaphoreSlim::WaitAsync()")],
            "Shop.PriceBook",
            "_gate"));
    }

    [Theory]
    [InlineData("int32 [Shop]Shop.System.Threading.SemaphoreSlim::Release()")]
    [InlineData("int32 [Shop]Shop.Locks::Release()")]
    public void Only_a_release_of_a_semaphore_slim_counts(string call) =>
        Assert.False(SemaphoreWaiters.ReleasesField([Op(0, "ldfld", Gate), Op(5, "callvirt", call)], "Shop.PriceBook", "_gate"));

    [Theory]
    [InlineData("class [System.Threading]System.Threading.SemaphoreSlim Shop.Store/Prices::_gate", "Shop.Store+Prices")]
    [InlineData("class [System.Threading]System.Threading.SemaphoreSlim class Shop.Cache`2<!0, !1>::_gate", "Shop.Cache<System.String, System.Int32>")]
    [InlineData("class [System.Threading]System.Threading.SemaphoreSlim class Shop.Cache`1/Entry<!0>::_gate", "Shop.Cache<System.String>+Entry")]
    public void Nested_and_generic_declaring_types_are_matched_by_name(string field, string declaringType) =>
        Assert.True(SemaphoreWaiters.ReleasesField([Op(0, "ldarg.0"), Op(1, "ldfld", field), Op(6, "callvirt", Release)], declaringType, "_gate"));

    private static ILInstruction Op(int offset, string opCode, string? operand = null) => new(offset, opCode, operand, Token: null, Bytes: "00");
}
