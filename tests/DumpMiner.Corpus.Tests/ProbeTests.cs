// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

#pragma warning disable
using System.Text.Json.Nodes;
using DumpMiner.Analysis;
using DumpMiner.Code;
using DumpMiner.Dumps;
using Microsoft.Diagnostics.Runtime;

namespace DumpMiner.Tests.Corpus;

/// <summary>Prints what the search saw of the crashes it said nothing of. Only for the probe branch.</summary>
public sealed class ProbeTests
{
    public static TheoryData<string> Cases => CorpusCase.CrashIds();

    [Theory]
    [MemberData(nameof(Cases))]
    public void Shows_what_the_search_saw(string id)
    {
        CorpusCase corpusCase = CorpusCase.Load(id);
        List<string> lines = [$"#### {id}"];
        using (DumpSession session = DumpSession.Open(corpusCase.DumpPath, corpusCase.OpenOptions, TestContext.Current.CancellationToken))
        {
            ClrRuntime runtime = session.Runtime!;
            var code = new CodeReader(session, runtime);
            using var sources = new SourceLines(session);
            foreach (JsonNode? crash in corpusCase.Facts["crashes"]!.AsArray())
            {
                int thread = crash!["thread"]!["managedThreadId"]!.GetValue<int>();
                ClrThread found = runtime.Threads.First(t => t.ManagedThreadId == thread);
                string name = crash["thread"]!["name"]!.GetValue<string>();
                if (name.StartsWith("trap", StringComparison.Ordinal) || found.CurrentException is not { } exception || FaultingValueFinder.Search(session, runtime, code, exception, found) is not { } finder || finder.Describe(sources) is not null)
                {
                    continue;
                }

                CrashFrame frame = finder.Stack.Frames[0];
                lines.Add($"{name} {exception.Type.Name} {finder.Stack.Stop} native {N(finder.Native)} near {frame.NativeFlow?.NearNull()?.Displacement:x} frames {string.Join(" < ", finder.Stack.Frames.Take(3).Select(x => $"{x.Method.Type.Name?.Split('.')[^1]}.{x.Method.Name}{(x.Live is null ? "(gone)" : "")}{x.Statement}"))}");
                lines.AddRange(finder.Candidates.Where(c => c.Shape != Agreement.Contradicts && c.Origin != Agreement.Contradicts).Select(c => $"   cand {Show(finder.Reader.Simplify(c.Place))} shape {c.Shape} origin {c.Origin} missing {c.Missing} by {c.By?.Code}").Distinct().Take(6));
                var formatter = new Iced.Intel.IntelFormatter();
                if (frame.Native is { IsWhole: var whole } native)
                {
                    int stop = frame.Stop;
                    lines.Add($"   whole {whole} " + string.Join(" ; ", Enumerable.Range(Math.Max(stop - 8, 0), Math.Min(native.Instructions.Count, stop + 5) - Math.Max(stop - 8, 0)).Select(i =>
                    {
                        var output = new Iced.Intel.StringOutput();
                        formatter.Format(native.Instructions[i], output);
                        return (i == stop ? "=> " : "") + output.ToStringAndReset() + (native.IsCall(i) ? $" <{native.Target(i)?.Method?.Name ?? native.Target(i)?.Helper}>" : "");
                    })));
                }
            }
        }

        lock (typeof(ProbeTests))
        {
            File.AppendAllLines(Environment.GetEnvironmentVariable("PROBE_OUT")!, lines);
        }
    }

    static string N(NativeValue? v, int d = 0) => v is null ? "-" : d > 6 ? "…" : (v.Kind switch {
      NativeValueKind.Loaded => $"[{(v.Base is null ? "" : N(v.Base, d+1))}{(v.Index is null ? "" : $"+{N(v.Index, d+1)}*{v.Scale}")}+{v.Displacement:x}]:{v.Size}",
      NativeValueKind.Computed => $"({N(v.Base, d+1)}{(v.Index is null ? "" : $"+{N(v.Index, d+1)}*{v.Scale}")}+{v.Displacement:x})",
      NativeValueKind.Returned => $"ret({v.Target?.Method?.Signature ?? v.Target?.Helper ?? "?"})",
      NativeValueKind.Exposed => $"out({v.Target?.Method?.Signature ?? v.Target?.Helper ?? "?"})",
      NativeValueKind.Passed => $"arg(r{v.Register})", NativeValueKind.Choice => "choice(" + string.Join(" | ", v.Choices.Select(c => N(c, d+1))) + ")",
      NativeValueKind.Constant => "const", _ => "?" }) + (v.Now is { } n ? $"={n:x}" : "");
    
  static string Show(CodePlace p) => Show(p, p.Expression);
  static string Show(CodePlace p, ILExpression? e) => e switch {
    null => "static", ILArgument a => (p.Scope.Depth > 0 ? "^" : "") + p.Scope.Flow.Method.ArgumentName(a.Index), ILLocal l => $"{(p.Scope.Depth > 0 ? "^" : "")}loc{l.Index}", ILAddress a => "&" + Show(p, a.Of), ILIndirect i => "*" + Show(p, i.Address),
    ILField f => (f.Target is null ? f.Field.Type.Split('.')[^1] : Show(p, f.Target)) + "." + f.Field.SourceName, ILElement x => $"{Show(p, x.Array)}[{string.Join(",", x.Indexes.Select(i => Show(p, i)))}]",
    ILLength l => Show(p, l.Array) + ".Length", ILCall c => $"{(c.Creates ? "new " : "")}{c.Method.Type.Split('.')[^1]}.{c.Method.Name}({string.Join(", ", c.Arguments.Select(a => Show(p, a)))})",
    ILWritten w => $"out#{w.Argument} {Show(p, w.Call)}", ILCast c => $"({Show(p, c.Value)} {(c.OrNull ? "as" : "to")} {c.Type.Name})", ILConversion c => $"conv({Show(p, c.Value)})",
    ILArithmetic a => $"({Show(p, a.Left)} {a.Operation.Name} {Show(p, a.Right)})", ILFunction k => "&&" + k.Method.Name, ILConstant k => k.Value?.ToString() ?? "null", ILChoice c => $"({string.Join(" ?: ", c.Values.Select(v => Show(p, v)))})", _ => "other" };

}
