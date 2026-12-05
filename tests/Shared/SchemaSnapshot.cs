// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

namespace DumpMiner.Tests;

/// <summary>Compares a generated schema with the copy published in the repository.</summary>
internal static class SchemaSnapshot
{
    public const string UpdateVariable = "DUMPMINER_UPDATE_SCHEMA";

    /// <summary>Fails when the published file differs; rewrites it instead when <see cref="UpdateVariable"/> is 1.</summary>
    public static void AssertMatches(string generated, string repositoryRelativePath)
    {
        string path = RepositoryFiles.PathOf(repositoryRelativePath);
        if (Environment.GetEnvironmentVariable(UpdateVariable) == "1")
        {
            File.WriteAllText(path, generated);
        }

        Assert.True(
            File.Exists(path) && RepositoryFiles.ReadText(repositoryRelativePath) == generated,
            $"{path} is out of date with the contract types. Run the tests with {UpdateVariable}=1 to regenerate it, and review the diff.");
    }
}
