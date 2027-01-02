// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.CommandLine;
using System.Globalization;
using DumpMiner.Corpus;
using DumpMiner.Corpus.Scenarios;
using DumpMiner.Corpus.Scenarios.DeedArchive;

if (args is ["scenario", JournalInMainScenario.ScenarioName])
{
    // The scenario is about what nothing but a variable of Main holds.
    var journal = new Queue<JournalEntry>();
    JournalInMainScenario.Work(journal);
    int exitCode = ScenarioHost.Run(JournalInMainScenario.ScenarioName);
    GC.KeepAlive(journal);
    return exitCode;
}

if (args is ["lines", var lines])
{
    // The process that the scenarios about another process's output start.
    return Tools.Write(int.Parse(lines, CultureInfo.InvariantCulture));
}

var outOption = new Option<DirectoryInfo>("--out") { Description = "Folder to write the corpus to.", Required = true };
var scratchOption = new Option<DirectoryInfo?>("--scratch")
{
    Description = "Folder to write each dump to first, such as one in memory. Only what is left without its zeros then goes to --out.",
};
var scenarioOption = new Option<string[]>("--scenario")
{
    Description = "Scenarios and series to generate (default: all but the on-demand scenarios).",
    AllowMultipleArgumentsPerToken = true,
};
var partOption = new Option<CorpusPart?>("--part")
{
    Description = "One part of the scenarios and series, k/n: every n-th from the k-th on. The n parts together are all of them.",
    CustomParser = static result =>
    {
        if (CorpusPart.TryParse(result.Tokens[0].Value) is { } part)
        {
            return part;
        }

        result.AddError($"--part is \"{result.Tokens[0].Value}\", not k/n with 1 <= k <= n.");
        return null;
    },
};
var frameworkOption = new Option<string[]>("--framework")
{
    Description = $"Target frameworks to run the scenarios on (default: every framework this tool was built for but {Generator.OlderFramework}).",
    AllowMultipleArgumentsPerToken = true,
};
var heapOption = new Option<double>("--heap-gb")
{
    Description = "Heap size in GB for scenarios that build a large heap (large-heap, large-cache).",
    DefaultValueFactory = _ => 10,
};
var timeoutOption = new Option<int>("--timeout") { Description = "Seconds to wait for each scenario, and for each step of a series.", DefaultValueFactory = _ => 120 };

var generate = new Command("generate", "Run scenarios, dump them and write labels.")
{
    outOption, scratchOption, scenarioOption, partOption, frameworkOption, heapOption, timeoutOption,
};
generate.Validators.Add(result =>
{
    if (result.GetResult(scenarioOption) is not null && result.GetResult(partOption) is not null)
    {
        result.AddError("--part takes a part of the whole corpus, so it goes without --scenario.");
    }
});
generate.SetAction(parse => Generator.Run(
    parse.GetRequiredValue(outOption),
    parse.GetValue(scratchOption),
    parse.GetValue(scenarioOption) ?? [],
    parse.GetValue(partOption),
    parse.GetValue(frameworkOption) ?? [],
    parse.GetValue(heapOption),
    TimeSpan.FromSeconds(parse.GetValue(timeoutOption)),
    Console.Out,
    Console.Error));

var list = new Command("list", "List the scenarios and the series.");
list.SetAction(_ =>
{
    ScenarioCatalog.WriteList(Console.Out);
    SeriesCatalog.WriteList(Console.Out);
});

var hosted = new Command("hosted", "List the scenarios and series this build runs (used by generate).") { Hidden = true };
hosted.SetAction(_ =>
{
    ScenarioCatalog.WriteHosted(Console.Out);
    SeriesCatalog.WriteHosted(Console.Out);
});

var nameArgument = new Argument<string>("name");
var run = new Command("scenario", "Run one scenario in this process (used by generate).") { nameArgument };
run.Hidden = true;
run.SetAction(parse => ScenarioHost.Run(parse.GetRequiredValue(nameArgument)));

var runSeries = new Command("series", "Run one series in this process, step by step (used by generate).") { nameArgument };
runSeries.Hidden = true;
runSeries.SetAction(parse => SeriesHost.Run(parse.GetRequiredValue(nameArgument)));

var root = new RootCommand("Generates a labelled corpus of .NET memory dumps for testing DumpMiner.") { generate, list, hosted, run, runSeries };
return root.Parse(args).Invoke();
