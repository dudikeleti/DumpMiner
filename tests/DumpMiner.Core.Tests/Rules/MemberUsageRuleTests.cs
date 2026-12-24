// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using DumpMiner.Analysis;
using DumpMiner.Code;
using DumpMiner.Rules;
using DumpMiner.Tests.Analysis;

namespace DumpMiner.Tests.Rules;

/// <summary>What DM0016 says when the code of a module is not there to read; what it finds in code is tested on dumps.</summary>
public sealed class MemberUsageRuleTests
{
    private static readonly MemberUsage Nothing = SampleReport.Usage with
    {
        Sets = new MemberSets(0, 0, 0, false, []),
        Creations = new MemberCreations(0, 0, false, []),
        Uses = new MemberUses(0, 0, false, []),
        ModulesNotRead = ["Shop.dll", "Shop.Plugins.dll"],
    };

    [Fact]
    public void Finding_nothing_decides_nothing_when_code_was_not_searched()
    {
        Assert.Equal(
            (OutcomeReason.ImageNotFound, "Neither the dump nor this machine has the code of Shop.dll and Shop.Plugins.dll, so the code that sets and uses Shop.Account.Owner was not found."),
            Said(Nothing));
        Assert.Equal(
            (OutcomeReason.ImageNotFound, "Neither the dump nor this machine has the code of Shop.dll, so the code that uses the result of Shop.Accounts.Find was not found."),
            Said(Nothing with { Kind = MemberKind.Method, Member = "Shop.Accounts.Find", Sets = null, Creations = null, ModulesNotRead = ["Shop.dll"] }));

        static (OutcomeReason, string)? Said(MemberUsage usage) => MemberUsageRule.NotSearched(usage) is { } said ? (said.Code, said.Reason) : null;
    }

    [Fact]
    public void What_was_found_is_told_whatever_was_not_searched()
    {
        Assert.Null(MemberUsageRule.NotSearched(Nothing with { ModulesNotRead = [] }));
        Assert.Null(MemberUsageRule.NotSearched(Nothing with { Sets = SampleReport.Usage.Sets }));
        Assert.Null(MemberUsageRule.NotSearched(Nothing with { Creations = SampleReport.Usage.Creations }));
        Assert.Null(MemberUsageRule.NotSearched(Nothing with { Uses = SampleReport.Usage.Uses }));
    }
}
