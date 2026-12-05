// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using DumpMiner.Analysis;

namespace DumpMiner.Tests.Analysis;

public sealed class ReportSchemaTests
{
    private const string UpdateVariable = "DUMPMINER_UPDATE_SCHEMA";

    [Fact]
    public void Published_schema_matches_the_contract_types()
    {
        string generated = ReportSchemaGenerator.Generate();
        string path = Path.Combine(RepositoryRoot(), "schemas", "analysis-report.schema.json");

        if (Environment.GetEnvironmentVariable(UpdateVariable) == "1")
        {
            File.WriteAllText(path, generated);
        }

        Assert.True(
            File.Exists(path) && File.ReadAllText(path).ReplaceLineEndings("\n") == generated,
            $"{path} is out of date with the contract types. Run the tests with {UpdateVariable}=1 to regenerate it, and review the diff.");
    }

    [Fact]
    public void Embedded_schema_is_the_published_file()
    {
        using var reader = new StreamReader(AnalysisReportSchema.Open());

        Assert.Equal(
            File.ReadAllText(Path.Combine(RepositoryRoot(), "schemas", "analysis-report.schema.json")).ReplaceLineEndings("\n"),
            reader.ReadToEnd().ReplaceLineEndings("\n"));
    }

    private static string RepositoryRoot()
    {
        for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
        {
            if (File.Exists(Path.Combine(directory.FullName, "DumpMiner.slnx")))
            {
                return directory.FullName;
            }
        }

        throw new InvalidOperationException("The repository root (DumpMiner.slnx) was not found above the test output directory.");
    }
}
