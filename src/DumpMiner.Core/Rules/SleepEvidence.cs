// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using DumpMiner.Analysis;
using DumpMiner.Modules;
using Microsoft.Diagnostics.Runtime;
using static DumpMiner.Rules.HeapFindings;

namespace DumpMiner.Rules;

/// <summary>Evidence of what the code of threads in <c>Thread.Sleep</c> says about how long they sleep.</summary>
internal static class SleepEvidence
{
    /// <summary>
    /// Threads counted as asleep for good on code read outside the dump: the same dump can be read differently on a
    /// machine without that file.
    /// </summary>
    public static string[] ReadOutsideTheDump(RuleContext context, IEnumerable<SleepCheck> sleeps) =>
    [
        .. sleeps
            .Where(static s => s is { ForGood: true, FileSource: not null })
            .GroupBy(static s => (Method: ClrMapping.MethodName(s.Caller), File: FileName(s.Caller), Where: s.FileSource!.Value))
            .Select(g => context.AddEvidence(new CounterEvidence
            {
                Title = $"{Threads(g, "sleeps", "sleep")} for good in Thread.Sleep, as the code of {g.Key.Method} shows; the dump lacks that code, "
                    + $"so it was read from the same build of {g.Key.File} {Where(g.Key.Where)}",
                Name = "sleeps-read-outside-the-dump",
                Value = g.Count(),
                Unit = CounterUnit.Count,
            })),
    ];

    /// <summary>"Thread 7 sleeps" for one thread, "3 threads sleep" for more.</summary>
    public static string Threads(IEnumerable<SleepCheck> sleeps, string verb, string pluralVerb) => sleeps.ToList() switch
    {
        [var one] => $"Thread {one.ThreadId} {verb}",
        var many => $"{Count(many.Count)} threads {pluralVerb}",
    };

    /// <summary>The file name of the module that defines <paramref name="method"/>.</summary>
    public static string FileName(ClrMethod method) => FileName(method.Type.Module);

    /// <summary>The file name of <paramref name="module"/>.</summary>
    public static string FileName(ClrModule module) =>
        Path.GetFileName(module.Name ?? module.AssemblyName) is { Length: > 0 } name ? name : "its module";

    /// <summary>Where a module file that the dump lacks was read from, as words that follow "read".</summary>
    public static string Where(ModuleFileSource source) => source switch
    {
        ModuleFileSource.LocalFile => "on this machine",
        ModuleFileSource.ProgramFolder => "in the program's folder",
        ModuleFileSource.SymbolCache => "in the symbol cache",
        ModuleFileSource.SymbolServer => "from a symbol server",
        _ => "outside the dump",
    };
}
