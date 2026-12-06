// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using DumpMiner.Analysis;

namespace DumpMiner.Tests.Analysis;

public sealed class CompatibilityTests
{
    private const string Golden = "tests/golden";
    private const string Released = "schemas/SHA256SUMS";

    [Fact]
    public void The_golden_report_of_this_version_is_what_the_sample_serializes_to()
    {
        string path = $"{Golden}/{AnalysisReport.CurrentSchemaVersion}/analysis-report.json";
        Directory.CreateDirectory(Path.GetDirectoryName(RepositoryFiles.PathOf(path))!);

        SchemaSnapshot.AssertMatches(Serialize(SampleReport.Create()), path);
    }

    [Fact]
    public void Every_golden_report_of_this_major_version_can_be_read()
    {
        string[] reports = [.. GoldenReports()];
        Assert.Contains($"{Golden}/{AnalysisReport.CurrentSchemaVersion}/analysis-report.json", reports);

        Assert.All(reports.Where(r => Major(VersionOf(r)) == Major(AnalysisReport.CurrentSchemaVersion)), path =>
        {
            string json = RepositoryFiles.ReadText(path);
            var report = JsonSerializer.Deserialize<AnalysisReport>(json, AnalysisJsonContext.Tolerant)!;

            Assert.Equal(VersionOf(path), report.SchemaVersion);
            Assert.All(report.Findings.SelectMany(f => f.EvidenceIds), id => Assert.True(report.Evidence.ContainsKey(id), $"{path}: {id} is cited but missing."));
            if (report.SchemaVersion == AnalysisReport.CurrentSchemaVersion)
            {
                Assert.Equal(json, Serialize(JsonSerializer.Deserialize(json, AnalysisJsonContext.Default.AnalysisReport)!));
            }
        });
    }

    [Fact]
    public void Released_schemas_never_change_and_only_the_newest_version_of_a_schema_is_unreleased()
    {
        Dictionary<string, string> released = ReleasedHashes();
        string[] files = [.. Directory.EnumerateFiles(RepositoryFiles.PathOf("schemas"), "*.schema.json", SearchOption.AllDirectories)
            .Select(f => Path.GetRelativePath(RepositoryFiles.PathOf("schemas"), f).Replace('\\', '/'))];

        Assert.All(released, entry =>
        {
            Assert.Contains(entry.Key, files);
            Assert.True(entry.Value == Sha256($"schemas/{entry.Key}"), $"schemas/{entry.Key} was released and must not change; publish a new version instead.");
        });

        foreach (IGrouping<string, string> schema in files.GroupBy(f => f[(f.IndexOf('/', StringComparison.Ordinal) + 1)..], StringComparer.Ordinal))
        {
            string newest = schema.MaxBy(f => Version.Parse(f[..f.IndexOf('/', StringComparison.Ordinal)]))!;
            Assert.All(schema.Where(f => f != newest), older => Assert.True(
                released.ContainsKey(older),
                $"schemas/{older} is older than schemas/{newest} but was never released: delete it, or list it in {Released} if it was released."));
        }
    }

    // Indented JSON uses the platform's line ending; golden files use LF on every platform.
    private static string Serialize(AnalysisReport report) =>
        JsonSerializer.Serialize(report, AnalysisJsonContext.Default.AnalysisReport).ReplaceLineEndings("\n") + "\n";

    private static IEnumerable<string> GoldenReports() =>
        Directory.EnumerateFiles(RepositoryFiles.PathOf(Golden), "analysis-report.json", SearchOption.AllDirectories)
            .Select(f => Path.GetRelativePath(RepositoryFiles.Root, f).Replace('\\', '/'));

    private static string VersionOf(string path) => path.Split('/')[^2];

    private static int Major(string version) => Version.Parse(version).Major;

    // sha256sum's format, so a release can write the file with `sha256sum <version>/*.schema.json` in schemas/.
    // A leading '*' on the name marks binary mode, which sha256sum on Windows may write.
    private static Dictionary<string, string> ReleasedHashes()
    {
        string path = RepositoryFiles.PathOf(Released);
        return File.Exists(path)
            ? RepositoryFiles.ReadText(Released).Split('\n', StringSplitOptions.RemoveEmptyEntries)
                .Select(line => line.Split(' ', 2))
                .ToDictionary(parts => parts[1].TrimStart(' ', '*'), parts => parts[0], StringComparer.Ordinal)
            : [];
    }

    private static string Sha256(string relativePath) =>
        Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(RepositoryFiles.ReadText(relativePath))));
}
