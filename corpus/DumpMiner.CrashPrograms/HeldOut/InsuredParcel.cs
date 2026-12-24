// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Runtime.CompilerServices;
using DumpMiner.CrashContract;

namespace DumpMiner.CrashPrograms.Insurance;

/// <summary>One object misses the value, and the value that it alone has is an enum's inside a struct of a struct.</summary>
public sealed class InsuredParcelProgram : ComparedProgram
{
    private readonly List<Policy> _policies = [];

    public override string Name => "insured-parcel";

    public override string Title => "One policy of 1,000 is of a kind that has no broker, and the broker's fee is read.";

    public override bool HeldOut => true;

    public override CrashLabel Label { get; } = new(CrashLabel.NullReference, "DumpMiner.CrashPrograms.Insurance.Fees.Of", MissingValue.Null,
        ValueSource.Field("DumpMiner.CrashPrograms.Insurance.Policy.Broker").AsKey());

    public override IReadOnlyList<object> Objects => _policies;

    public override IReadOnlyList<Trait> Traits => [Trait.Value("Terms.Cover.Kind")];

    public override void Arrange()
    {
        var broker = new Broker { Fee = 12 };
        for (int i = 0; i < 1_000; i++)
        {
            _policies.Add(new Policy
            {
                Id = Guid.NewGuid(),
                Terms = new Terms { Days = i % 365, Cover = new Cover { Limit = 100 * (i % 40), Kind = i == 640 ? CoverKind.Internal : (CoverKind)(i % 3) } },
                Broker = i == 640 ? null : broker,
            });
        }
    }

    public override void Repair() => _policies[640].Broker = _policies[0].Broker;

    public override void Run() => Fees.Of(_policies[640]);
}

public enum CoverKind : short
{
    Basic,
    Extended,
    Full,
    Internal,
}

public struct Cover
{
    public int Limit;
    public CoverKind Kind;
}

public struct Terms
{
    public int Days;
    public Cover Cover;
}

public sealed class Broker
{
    public int Fee { get; init; }
}

public sealed class Policy
{
    public Guid Id;
    public Terms Terms;
    public Broker Broker;
}

public static class Fees
{
    [MethodImpl(MethodImplOptions.NoInlining)]
    public static int Of(Policy policy) => policy.Broker.Fee * policy.Terms.Days;
}
