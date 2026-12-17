// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using DumpMiner.Analysis;
using DumpMiner.Reproduce;

namespace DumpMiner.Tests.Reproduce;

public sealed class RerunMatchTests
{
    [Fact]
    public void A_rerun_that_throws_the_dumps_exception_from_the_same_frames_reproduces_it()
    {
        (RerunOutcome outcome, string? reason) = RerunMatch.Compare(State(unoptimized: true), 1, Threw(ilOffset: 12), includeFramework: true);

        Assert.Equal(RerunOutcome.Reproduced, outcome);
        Assert.Null(reason);
    }

    [Fact]
    public void Values_set_to_zero_because_they_held_addresses_are_said_once_with_every_type()
    {
        Assert.Equal(
            "Values of types Byte*, IntPtr and UIntPtr are set to zero: they hold addresses in the dumped process, such as native handles and pointers, which mean nothing in the rerun's process. Code that uses one of them can fail in the rerun where the process did not.",
            Reproduction.AddressesNote(["Byte*", "IntPtr", "UIntPtr"]));
        Assert.StartsWith("Values of type IntPtr are set to zero: ", Reproduction.AddressesNote(["IntPtr"]), StringComparison.Ordinal);
    }

    [Fact]
    public void Another_IL_offset_in_unoptimized_code_is_another_exception()
    {
        (RerunOutcome outcome, string? reason) = RerunMatch.Compare(State(unoptimized: true), 1, Threw(ilOffset: 30), includeFramework: true);

        Assert.Equal(RerunOutcome.OtherException, outcome);
        Assert.Contains("IL offset 30", reason, StringComparison.Ordinal);
    }

    [Fact]
    public void Optimized_code_maps_IL_offsets_only_roughly_so_they_are_not_compared()
    {
        (RerunOutcome outcome, _) = RerunMatch.Compare(State(unoptimized: false), 1, Threw(ilOffset: 30), includeFramework: true);

        Assert.Equal(RerunOutcome.Reproduced, outcome);
    }

    [Fact]
    public void Another_stored_message_is_another_exception()
    {
        RerunAttempt attempt = Threw(ilOffset: 12) with { ExceptionMessage = "The given key 'EUR' was not present in the dictionary." };

        (RerunOutcome outcome, _) = RerunMatch.Compare(State(unoptimized: true), 1, attempt, includeFramework: true);

        Assert.Equal(RerunOutcome.OtherException, outcome);
    }

    [Fact]
    public void Choices_of_candidates_come_nearest_first_and_stop_at_the_limit()
    {
        int[][] choices = [.. Reproduction.Choices([2, 3], max: 4)];

        Assert.Equal([[0, 0], [0, 1], [1, 0], [0, 2]], choices);
    }

    [Fact]
    public void Every_choice_of_candidates_is_made_once_when_the_limit_allows()
    {
        int[][] choices = [.. Reproduction.Choices([2, 3, 1], max: 100)];

        Assert.Equal(6, choices.Length);
        Assert.Equal(6, choices.Select(c => string.Join(',', c)).Distinct(StringComparer.Ordinal).Count());
        Assert.All(choices, c => Assert.Equal(0, c[2]));
    }

    private static FrameState State(bool unoptimized) => new()
    {
        ExceptionType = "System.Collections.Generic.KeyNotFoundException",
        ExceptionMessage = "The given key 'CHF' was not present in the dictionary.",
        Frames =
        [
            new StateFrame { Type = "System.Collections.Generic.Dictionary<System.String, System.Decimal>", Method = "get_Item" },
            new StateFrame { Type = "Shop.Rates", Method = "PerEuro", IsProgram = true, IlOffset = 12, Unoptimized = unoptimized, Arguments = [] },
        ],
        Objects = new Dictionary<string, StateObject>(),
        Statics = [],
        Assemblies = [],
        Missing = [],
    };

    private static RerunAttempt Threw(int ilOffset) => new()
    {
        Outcome = AttemptOutcome.Threw,
        ExceptionType = "System.Collections.Generic.KeyNotFoundException",
        ExceptionMessage = "The given key 'CHF' was not present in the dictionary.",
        Frames =
        [
            new RerunFrame("System.Collections.Generic.Dictionary`2", "get_Item", 0),
            new RerunFrame("Shop.Rates", "PerEuro", ilOffset),
        ],
        Runtime = "11.0.0",
        Notes = [],
    };
}
