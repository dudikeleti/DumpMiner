// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.CommandLine;
using DumpMiner.Corpus;

var outOption = new Option<DirectoryInfo>("--out") { Description = "Folder to write the corpus to.", Required = true };
var scenarioOption = new Option<string[]>("--scenario")
{
    Description = "Scenarios and series to generate (default: all but the on-demand scenarios).",
    AllowMultipleArgumentsPerToken = true,
};
var frameworkOption = new Option<string[]>("--framework")
{
    Description = "Target frameworks to run the scenarios on (default: every framework this tool was built for).",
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
    outOption, scenarioOption, frameworkOption, heapOption, timeoutOption,
};
generate.SetAction(parse => Generator.Run(
    parse.GetRequiredValue(outOption),
    parse.GetValue(scenarioOption) ?? [],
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
