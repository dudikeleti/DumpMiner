// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Text.Encodings.Web;
using System.Text.Json;
using DumpMiner.AI;
using DumpMiner.Analysis;

namespace DumpMiner.Tests.Corpus;

/// <summary>Builds what <c>explain</c> would send to a model for every corpus dump, without sending it.</summary>
public sealed class ExplanationTests
{
    // Far above what most dumps give (under 4,000 characters); the one with 14 broken methods, each a finding with its
    // evidence, gives 34,000. A jump past it means the context stopped being a summary.
    private const int MaxSentCharacters = 40_960;

    public static TheoryData<string> Cases => CorpusCase.Ids();

    [Theory]
    [MemberData(nameof(Cases))]
    public void What_would_be_sent_holds_no_path_or_exception_message(string id)
    {
        var corpusCase = CorpusCase.Load(id);
        var report = AnalysisRunner.CreateDefault().Analyze(corpusCase.DumpPath, cancellationToken: TestContext.Current.CancellationToken);
        using var connection = ModelConnection.Create(ModelSettings.Resolve(null, null, null, null, _ => null));
        var explainer = new Explainer(connection);
        var request = new ExplanationRequest { FindingIds = [], IncludeExceptionMessages = false, IncludePaths = false };

        Explanation explanation = explainer.Prepare(report, request);

        string sent = string.Concat(explanation.Sent.Messages.Select(m => m.Text));
        Assert.Equal(ExplanationStatus.NotSent, explanation.Status);
        Assert.InRange(explanation.Sent.Characters, 1, MaxSentCharacters);
        NotIn(sent, Path.GetFullPath(corpusCase.Directory));
        NotIn(sent, Path.GetFullPath(Path.GetTempPath()).TrimEnd(Path.DirectorySeparatorChar));
        NotIn(sent, Environment.GetFolderPath(Environment.SpecialFolder.UserProfile));
        var messages = Messages(report).ToList();
        Assert.Equal(messages.Count, explanation.Sent.WithheldExceptionMessages);
        Assert.All(messages.Where(m => m.Length > 0), message => NotIn(sent, message));
        Assert.All(report.Findings, finding => Assert.Contains($"\"{finding.Id}\"", sent, StringComparison.Ordinal));
        Assert.Equal(sent, string.Concat(explainer.Prepare(report, request).Sent.Messages.Select(m => m.Text)));
    }

    // The report travels as JSON, where a Windows path's backslashes are escaped.
    private static void NotIn(string sent, string value)
    {
        Assert.DoesNotContain(value, sent, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(JsonEncodedText.Encode(value, JavaScriptEncoder.UnsafeRelaxedJsonEscaping).ToString(), sent, StringComparison.OrdinalIgnoreCase);
    }

    // Each place that holds text the program wrote: the messages of exceptions, and the message given to
    // Environment.FailFast in its evidence, in the finding that quotes it and in the verdict when it quotes the finding.
    private static IEnumerable<string> Messages(AnalysisReport report)
    {
        string[] failFast = [.. report.Evidence.Values.OfType<FatalErrorEvidence>().Select(e => e.Message).OfType<string>()];
        return
        [
            .. report.Evidence.Values.OfType<ExceptionEvidence>().SelectMany(e => Chain(e.Exception)).Select(e => e.Message).OfType<string>(),
            .. failFast,
            .. report.Findings.SelectMany(f => f.Message.Arguments).Select(a => a.Text).Where(failFast.Contains),
            .. failFast.Where(m => report.Verdict.Text.Contains(m, StringComparison.Ordinal)),
        ];
    }

    private static IEnumerable<ExceptionDetail> Chain(ExceptionDetail? exception)
    {
        for (; exception is not null; exception = exception.InnerException)
        {
            yield return exception;
        }
    }
}
