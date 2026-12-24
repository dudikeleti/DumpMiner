// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

namespace DumpMiner.CrashPrograms.Tests;

/// <summary>The tests that run crash programs, one after another: some programs keep their missing value in a static field.</summary>
[CollectionDefinition(Name)]
public sealed class ProgramRuns
{
    public const string Name = "Crash program runs";
}
