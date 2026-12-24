// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Runtime.CompilerServices;
using DumpMiner.CrashContract;

namespace DumpMiner.CrashPrograms.Branches;

/// <summary>Only the numbers can be told: two objects of one derived type miss the value, next to objects of others.</summary>
public sealed class BranchManagerProgram : ComparedProgram
{
    private readonly List<Site> _sites = [];

    public override string Name => "branch-manager";

    public override string Title => "Two of 26 branches have no manager, warehouses never have one, and the manager of a branch is called.";

    public override bool HeldOut => true;

    public override CrashLabel Label { get; } = new(CrashLabel.NullReference, "DumpMiner.CrashPrograms.Branches.Directory.PhoneOf", MissingValue.Null,
        ValueSource.Field("DumpMiner.CrashPrograms.Branches.Site._manager").AsKey());

    public override IReadOnlyList<object> Objects => [.. _sites.OfType<Branch>()];

    public override IReadOnlyList<object> ObjectsWithField => _sites;

    public override void Arrange()
    {
        for (int i = 0; i < 104; i++)
        {
            _sites.Add(i % 4 == 0 ? new Branch { _name = $"Branch {i}", _manager = i is 24 or 60 ? null : new Manager { Phone = $"06-{i:D8}" }, _desks = i % 7 } : new Warehouse { _name = $"Warehouse {i}" });
        }
    }

    public override void Repair() => _sites[60]._manager = _sites[0]._manager;

    public override void Run() => Directory.PhoneOf(_sites[60]);
}

public sealed class Manager
{
    public string Phone { get; init; }
}

public abstract class Site
{
    internal string _name;
    internal Manager _manager;
}

public sealed class Branch : Site
{
    internal int _desks;
}

public sealed class Warehouse : Site;

public static class Directory
{
    [MethodImpl(MethodImplOptions.NoInlining)]
    public static string PhoneOf(Site site) => site._manager.Phone;
}
