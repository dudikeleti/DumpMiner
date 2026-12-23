// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Text.Json.Nodes;
using DumpMiner.Code;
using DumpMiner.Dumps;
using Microsoft.Diagnostics.Runtime;

namespace DumpMiner.Tests.Corpus;

/// <summary>Prints what a dump holds of the code of the methods that failed. Only for the probe branch.</summary>
public sealed class ProbeTests
{
    public static TheoryData<string> Cases => CorpusCase.CrashIds();

    [Theory]
    [MemberData(nameof(Cases))]
    public void Shows_what_the_dump_has_of_the_code(string id)
    {
        CorpusCase corpusCase = CorpusCase.Load(id);
        List<string> lines = [];
        Dictionary<string, int> counts = [];
        using (DumpSession session = DumpSession.Open(corpusCase.DumpPath, corpusCase.OpenOptions, TestContext.Current.CancellationToken))
        {
            ClrRuntime runtime = session.Runtime!;
            var code = new CodeReader(session, runtime);
            IDataReader memory = session.Target.DataReader;
            foreach (JsonNode? crash in corpusCase.Facts["crashes"]!.AsArray())
            {
                int thread = crash!["thread"]!["managedThreadId"]!.GetValue<int>();
                ClrThread found = runtime.Threads.First(t => t.ManagedThreadId == thread);
                if (found.CurrentException is not { } exception || CrashStack.Read(session, runtime, code, exception, found) is not { } stack)
                {
                    lines.Add($"{crash["program"]} no stack");
                    continue;
                }

                for (int i = 0; i < Math.Min(2, stack.Frames.Count); i++)
                {
                    CrashFrame frame = stack.Frames[i];
                    ulong at = frame.Faulted ? frame.Address : frame.Address - 1;
                    var header = session.Dac?.CodeHeaderAt(at);
                    string text = "no header";
                    if (header is { } h)
                    {
                        int before = 0, after = 0;
                        while (at - (ulong)before > h.Start && memory.Read(at - (ulong)before - 1, new byte[1]) == 1)
                        {
                            before++;
                        }

                        while (at + (ulong)after < h.Start + h.Size && memory.Read(at + (ulong)after, new byte[1]) == 1)
                        {
                            after++;
                        }

                        ulong real = memory.ReadPointer(h.Start - 8);
                        string fields = string.Join(" ", Enumerable.Range(0, 5).Select(f => memory.ReadPointer(real + (ulong)(8 * f)) is var p ? $"{p:x}:{memory.Read(p, new byte[64])}" : ""));
                        text = $"size {h.Size} at +{at - h.Start} readable -{before} +{after} whole {memory.Read(h.Start, new byte[h.Size]) == (int)h.Size} real {real:x} [{fields}]";
                        string key = $"frame {i} {stack.Stop} whole {memory.Read(h.Start, new byte[h.Size]) == (int)h.Size} il {(session.Dac!.IlOffset(at) is { } o ? o < 0 ? o.ToString() : "yes" : "none")} instruction {after >= 15}";
                        counts[key] = counts.GetValueOrDefault(key) + 1;
                    }

                    lines.Add($"{(i == 0 ? crash["program"] : "  caller")} {stack.Stop} {frame.Method.Name} il {session.Dac?.IlOffset(at)?.ToString() ?? "none"} map {frame.Method.ILOffsetMap.Length} registers {frame.Live?.Registers is not null} {text}");
                }
            }
        }

        File.AppendAllLines(Environment.GetEnvironmentVariable("PROBE_OUT") ?? "/dev/null", [$"== {id}", .. counts.OrderByDescending(static c => c.Value).Select(static c => $"{c.Value,4} {c.Key}"), .. lines.Take(60)]);
    }
}
