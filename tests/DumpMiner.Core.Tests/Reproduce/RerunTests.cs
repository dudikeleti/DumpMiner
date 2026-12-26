// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using DumpMiner.Reproduce;
using Xunit;

namespace DumpMiner.Tests.Reproduce;

public sealed class RerunTests
{
    [Fact]
    public void A_nullable_field_gets_the_value_it_had_and_none_when_it_had_none()
    {
        const string Address = "0x1000";
        string type = typeof(Levels).FullName!;
        string assembly = typeof(Levels).Assembly.Location;
        var state = new FrameState
        {
            ExceptionType = typeof(InvalidOperationException).FullName!,
            Frames =
            [
                new StateFrame
                {
                    Type = type,
                    Method = nameof(Levels.Say),
                    IsStatic = true,
                    Arguments = [new StateArgument("levels", Available: true, new StateValue { Ref = Address })],
                },
            ],
            Objects = new Dictionary<string, StateObject>
            {
                [Address] = new()
                {
                    Type = type,
                    Fields = new Dictionary<string, StateValue?>
                    {
                        [nameof(Levels.Two)] = OfNullable(hasValue: true, 2),
                        [nameof(Levels.None)] = OfNullable(hasValue: false, 0),
                        [nameof(Levels.NotRead)] = new() { Struct = "System.Nullable<System.Int32>", Unreadable = "the dump lacks it" },
                    },
                },
            },
            Statics = [],
            Assemblies = [new StateAssembly(Path.GetFileNameWithoutExtension(assembly), assembly)],
        };

        RerunAttempt attempt = Rerun.Run(state, 0, programFolder: null, TimeSpan.FromSeconds(30));

        Assert.Equal((AttemptOutcome.Threw, "2, none, none"), (attempt.Outcome, attempt.ExceptionMessage));
        Assert.Empty(attempt.Notes);

        static StateValue OfNullable(bool hasValue, ulong bits) => new()
        {
            Struct = "System.Nullable<System.Int32>",
            Fields = new Dictionary<string, StateValue?> { ["hasValue"] = new() { Bits = hasValue ? 1UL : 0 }, ["value"] = new() { Bits = bits } },
        };
    }

    private sealed class Levels
    {
#pragma warning disable CS0649 // The rerun sets them.
        public int? Two;
        public int? None;
        public int? NotRead;
#pragma warning restore CS0649

        public static void Say(Levels levels) => throw new InvalidOperationException(string.Join(", ", new[] { levels.Two, levels.None, levels.NotRead }.Select(static l => l?.ToString() ?? "none")));
    }
}
