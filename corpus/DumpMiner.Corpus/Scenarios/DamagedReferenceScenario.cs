// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Globalization;
using System.Text.Json.Nodes;
using DumpMiner.Corpus.Scenarios.Weighing;

namespace DumpMiner.Corpus.Scenarios;

/// <summary>
/// A crash in a part of the runtime that managed code calls without a transition, so the stack walk finds nothing between
/// the fault and the managed code, and lists a frame without a method instead.
/// </summary>
internal sealed class DamagedReferenceScenario : Scenario
{
    // Within the addresses a process can use, but where nothing is mapped.
    private const long Damage = 0x4242_4242_4240;

    public override string Name => "damaged-reference";

    public override string Title => "Crash in the runtime on a reference that a native copy damaged";

    public override string Description =>
        "The main thread weighs a truck. A copy from the scale's driver is longer than its target and overwrites the ticket's " +
        "reference to the truck with 0x424242424240. WeighTicket.NetKilograms then calls a virtual method on that reference, " +
        "and the code that counts the types of such calls for the JIT, a part of the runtime, reads the type at that address: " +
        "an access violation (SIGSEGV on Linux) that no handler sees. The process ends.";

    public override string Problem => "fatal-error";

    public override DumpTrigger Trigger => DumpTrigger.Crash;

    // A macOS core records no crash, so the thread cannot be told apart there.
    public override bool RunsOnMacOS => false;

    // Counts the types from the first call on, not only once the method is called often.
    public override IReadOnlyDictionary<string, string> ProcessEnvironment { get; } = new Dictionary<string, string>
    {
        ["DOTNET_TieredCompilation"] = "1",
        ["DOTNET_TieredPGO"] = "1",
        ["DOTNET_TieredPGO_InstrumentOnlyHotCode"] = "0",
    };

    public override IReadOnlyList<ExpectedFinding> Expected(JsonObject facts) =>
        [new(Problem, [Subject.Thread(facts["thread"]!["managedThreadId"]!.GetValue<int>())])];

    public override JsonObject Arrange(ScenarioContext context)
    {
        var truck = new Truck("BX-204-K");
        var ticket = new WeighTicket(truck);
        using var shown = new ManualResetEventSlim();
        var next = new ManualResetEventSlim();
        ScenarioContext.StartThread("ScaleDisplay", () => ScaleDisplay.Show(truck.Plate, shown, next));
        shown.Wait();
        var facts = new JsonObject
        {
            ["thread"] = new JsonObject { ["managedThreadId"] = Environment.CurrentManagedThreadId },
            ["damagedMethod"] = "DumpMiner.Corpus.Scenarios.Weighing.WeighTicket.NetKilograms",
            // SIGSEGV on Linux; an access violation on Windows.
            ["signal"] = OperatingSystem.IsWindows() ? null : 11,
            ["exceptionCode"] = OperatingSystem.IsWindows() ? "0xc0000005" : null,
            ["faultAddress"] = string.Create(CultureInfo.InvariantCulture, $"0x{Damage:x}"),
        };
        context.ReportFacts(facts);

        // The main thread, on which the runtime's own frames below the program's make the stack walk list the frame.
        ticket.CopyFromDriver(unchecked((nint)Damage));
        facts["net"] = ticket.NetKilograms(gross: 21_300);
        throw new InvalidOperationException($"Nothing crashed: {facts["net"]} kg.");
    }
}
