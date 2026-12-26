// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using DumpMiner.Analysis;
using DumpMiner.Dumps;

namespace DumpMiner.Code;

/// <summary>Answers what the code of an open dump does with a member. It keeps the code that it read, and the last answer for its other pages.</summary>
/// <param name="session">The open dump; it stays open.</param>
internal sealed class MemberSearch(DumpSession session) : IDisposable
{
    private readonly SourceLines _sources = new(session);
    private CodeReader? _code;
    private (string Target, List<MemberUsages> Usages)? _last;

    /// <summary>What the code does with the members that <paramref name="target"/> names.</summary>
    /// <param name="target">The name, as <see cref="MemberFinder.Hint"/> says.</param>
    /// <param name="options">The page of the places.</param>
    /// <param name="cancellationToken">Cancels the search.</param>
    public MemberUsageReport Report(string target, MemberUsageOptions options, CancellationToken cancellationToken)
    {
        MemberUsageOptions.Validate(options);
        DumpSummary dump = session.Summary;
        List<MemberUsages>? usages = null;
        if (session.Runtime is { } runtime)
        {
            if (_last?.Target != target)
            {
                CodeReader code = _code ??= new CodeReader(session, runtime);
                _last = (target, [.. MemberFinder.Find(session, runtime, code, target).Select(m => MemberUsages.Find(session, runtime, code, MemberTarget.Of(code, m), cancellationToken))]);
            }

            usages = _last.Value.Usages;
        }

        return new MemberUsageReport
        {
            SchemaVersion = AnalysisReport.CurrentSchemaVersion,
            Tool = ToolInfo.Current,
            Dump = dump,
            Status = usages is null ? AnalysisStatus.Failed : RetainedAnalysis.StatusOf(dump, measured: true),
            ReasonCode = usages is null ? OutcomeReason.NoRuntime : null,
            Target = target,
            Members = usages?.ConvertAll(u => new UsageDescriber(u, _sources).Describe(options.Skip, options.Top, except: [])),
        };
    }

    public void Dispose() => _sources.Dispose();
}
