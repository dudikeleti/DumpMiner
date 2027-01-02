// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Globalization;
using System.Text.Json.Nodes;
using DumpMiner.Corpus.Scenarios.StreetMaps;

namespace DumpMiner.Corpus.Scenarios;

/// <summary>Trap: most of the process's memory is a file that it maps, which a core dump does not name as a file.</summary>
internal sealed class MappedFilesScenario : Scenario
{
    // More than DM0200 needs for a finding.
    private const long TableBytes = 136L * 1024 * 1024;

    private readonly bool _native;
    private StreetCounts? _counts;
    private StreetIndex? _index;

    private MappedFilesScenario(bool native) => _native = native;

    public static MappedFilesScenario Managed { get; } = new(native: false);

    public static MappedFilesScenario Native { get; } = new(native: true);

    public override string Name => _native ? "mapped-database" : "mapped-file";

    public override string Title => _native
        ? "A database of 136 MiB that SQLite reads through a map of its file (trap)"
        : "A table of 136 MiB in a file that the program maps (trap)";

    public override string Description => _native
        ? "StreetIndex looks streets up in a SQLite database whose pages SQLite reads through a map of the file " +
          "(PRAGMA mmap_size). The process may only read that memory, which belongs to the file: no code allocated it, and " +
          "the system can take it back at any time. A correct analysis does not report it as native memory that nothing " +
          "accounts for."
        : "StreetCounts counts how often each street is used in a table that it keeps in a memory-mapped file, through a " +
          "writable view. The memory belongs to the file: no code allocated it, and the system writes it back. A correct " +
          "analysis does not report it as native memory that nothing accounts for.";

    public override string Problem => "none";

    public override IReadOnlyList<string> TrapFor => ["native-memory"];

    // A Windows dump tells mapped files from allocated memory, whoever maps them.
    public override bool NeedsGlibc => _native;

    public override bool FullDump => _native;

    public override JsonObject Arrange(ScenarioContext context)
    {
        if (_native)
        {
            _index = new StreetIndex(TableBytes);
            return new JsonObject { ["mappedBytes"] = _index.MappedBytes, ["map"] = Address(_index.Map), ["shapeBytes"] = _index.Find(street: 1000) };
        }

        _counts = new StreetCounts(TableBytes);
        return new JsonObject
        {
            ["mappedBytes"] = TableBytes,
            ["map"] = Address(_counts.View.SafeMemoryMappedViewHandle.DangerousGetHandle()),
            ["lastStreet"] = _counts.Count(street: 7, steps: 200_000),
        };
    }

    public override IReadOnlyList<ExpectedFinding> Expected(JsonObject facts) => [];

    private static string Address(nint map) => string.Create(CultureInfo.InvariantCulture, $"0x{map:x}");
}
