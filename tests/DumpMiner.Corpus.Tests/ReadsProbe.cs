// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

#pragma warning disable
using System.Text.Json.Nodes;
using DumpMiner.Code;
using DumpMiner.Dumps;
using DumpMiner.Memory;
using Microsoft.Diagnostics.Runtime;

namespace DumpMiner.Tests.Corpus;

/// <summary>Prints what the runtime's library asks for and the dump lacks when it reads a frame's variables. Only for the probe branch.</summary>
public sealed class ReadsProbe
{
    [Fact]
    public void Shows_what_is_lacking()
    {
        List<string> lines = [];
        CorpusCase corpusCase = CorpusCase.Load("crash-programs-debug.net10.0");
        DacProcess.Log = [];
        using (DumpSession session = DumpSession.Open(corpusCase.DumpPath, corpusCase.OpenOptions, TestContext.Current.CancellationToken))
        {
            ClrRuntime runtime = session.Runtime!;
            DumpMemoryMap? map = DumpMemoryMap.Read(corpusCase.DumpPath);
            lines.Add($"opened: {DacProcess.Log.Count} lacking");
            foreach (string primitive in (string[])["System.Int32", "System.Boolean", "System.Double", "System.Decimal", "System.Object", "System.String", "System.DateTime"])
            {
                ClrType? type = runtime.BaseClassLibrary.EnumerateTypeDefToMethodTableMap().Select(t => runtime.GetTypeByMethodTable(t.MethodTable)).FirstOrDefault(t => t?.Name == primitive);
                lines.Add($"{primitive} mt {type?.MethodTable:x} element {type?.ElementType} read {(type is null ? -1 : session.Target.DataReader.Read(type.MethodTable, new byte[64]))} {Region(type?.MethodTable ?? 0)}");
            }

            foreach (JsonNode? crash in corpusCase.Facts["crashes"]!.AsArray())
            {
                string name = crash!["thread"]!["name"]!.GetValue<string>();
                if (!name.Contains("basket-weight") && !name.Contains("invoice-total") && !name.Contains("order-discount") && !name.Contains("card-number"))
                {
                    continue;
                }

                ClrThread found = runtime.Threads.First(t => t.ManagedThreadId == crash["thread"]!["managedThreadId"]!.GetValue<int>());
                for (int round = 0; round < 2; round++)
                {
                    DacProcess.Log.Clear();
                    IReadOnlyList<DacFrame>? frames = session.Dac!.Frames(found.OSThreadId);
                    lines.Add($"== {name} round {round}: {frames?.Count} frames, {frames?.Count(f => f.Failed)} failed, {DacProcess.Log.Count} log");
                    lines.AddRange(DacProcess.Log.GroupBy(l => (l.Address, l.Size, l.Count, l.Where)).Take(60).Select(g => $"  x{g.Count()} {g.Key.Where} size {g.Key.Size} got {g.Key.Count} {Region(g.Key.Address)}"));
                }
            }

            string Region(ulong address) => map?.Regions.FirstOrDefault(r => r.Range.Start <= address && address < r.Range.End) is { } region && region.Range.End != 0 ? region.ToString() : "no region";
        }

        File.AppendAllLines(Environment.GetEnvironmentVariable("PROBE_OUT")!, lines);
    }
}
