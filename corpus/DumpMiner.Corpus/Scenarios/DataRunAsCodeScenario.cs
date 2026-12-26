// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Globalization;
using System.Text.Json.Nodes;
using DumpMiner.Corpus.Scenarios.Campaigns;

namespace DumpMiner.Corpus.Scenarios;

/// <summary>
/// A call to memory that holds no code the process may run. The page before it does, and the .NET runtime's dumps on Linux
/// give the memory around the code that a thread runs the protection of the page before.
/// </summary>
internal sealed class DataRunAsCodeScenario : Scenario
{
    public override string Name => "data-run-as-code";

    public override string Title => "Crash on a call to memory that may not be run as code";

    public override string Description =>
        "The CampaignPricing thread computes discounts, which the shop compiles to machine code, one page for each campaign. " +
        "The function of the spring campaign was made executable after it was written, and works. That was forgotten for the " +
        "autumn campaign, whose page follows it, so the call in Campaign.DiscountPercent goes to memory that may be read and " +
        "written but not run: an access violation (SIGSEGV on Linux). The process ends.";

    public override string Problem => "fatal-error";

    public override DumpTrigger Trigger => DumpTrigger.Crash;

    // A macOS core records no crash, so the thread cannot be told apart there.
    public override bool RunsOnMacOS => false;

    public override IReadOnlyList<ExpectedFinding> Expected(JsonObject facts) =>
        [new(Problem, [Subject.Thread(facts["thread"]!["managedThreadId"]!.GetValue<int>()), Subject.Method(facts["caller"]!.GetValue<string>())])];

    public override JsonObject Arrange(ScenarioContext context)
    {
        var compiler = new DiscountCompiler();
        var spring = new Campaign("Spring", compiler.Compile(percent: 15));
        DiscountCompiler.MakeExecutable(spring.Compiled);

        // The defect: nothing makes the second function executable.
        var autumn = new Campaign("Autumn", compiler.Compile(percent: 20));

        using var started = new ManualResetEventSlim();
        var proceed = new ManualResetEventSlim();
        int threadId = 0;
        ScenarioContext.StartThread("CampaignPricing", () =>
        {
            threadId = Environment.CurrentManagedThreadId;
            int discount = spring.DiscountPercent();
            if (discount != 15)
            {
                throw new InvalidOperationException($"{spring.Name} gives {discount}%.");
            }

            started.Set();
            proceed.Wait();
            _ = autumn.DiscountPercent();
        });

        started.Wait();
        var facts = new JsonObject
        {
            ["thread"] = new JsonObject { ["name"] = "CampaignPricing", ["managedThreadId"] = threadId },
            ["caller"] = "DumpMiner.Corpus.Scenarios.Campaigns.Campaign.DiscountPercent",
            // SIGSEGV on Linux; an access violation on Windows.
            ["signal"] = OperatingSystem.IsWindows() ? null : 11,
            ["exceptionCode"] = OperatingSystem.IsWindows() ? "0xc0000005" : null,
            ["faultAddress"] = string.Create(CultureInfo.InvariantCulture, $"0x{autumn.Compiled:x}"),
        };
        context.ReportFacts(facts);
        proceed.Set();
        Thread.Sleep(Timeout.Infinite);
        return facts;
    }
}
