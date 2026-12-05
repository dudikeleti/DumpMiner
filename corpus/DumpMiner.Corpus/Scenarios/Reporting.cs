// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

namespace DumpMiner.Corpus.Scenarios.Reporting;

internal static class ReportCache
{
    // The defect: nothing ever removes entries.
    private static readonly List<byte[]> Entries = [];

    public static void Add(byte[] report) => Entries.Add(report);
}
