// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Runtime.CompilerServices;
using DumpMiner.CrashContract;

namespace DumpMiner.CrashPrograms.Tables;

/// <summary>A null object is unboxed.</summary>
public sealed class RowCountProgram : CrashProgram
{
    private Row _row;

    public override string Name => "row-count";

    public override string Title => "A row has no such column, and what the row returns for it is cast to a number.";

    public override CrashLabel Label { get; } = new(CrashLabel.NullReference, "DumpMiner.CrashPrograms.Tables.RowReader.Count", MissingValue.Null,
        ValueSource.Return("DumpMiner.CrashPrograms.Tables.Row.get_Item").AsKey());

    public override void Arrange()
    {
        _row = new Row();
        _row.Set("id", 7);
        _row.Set("total", 12);
    }

    public override void Repair() => _row.Set("count", 3);

    public override void Run()
    {
        RowReader.Count(_row, "total");
        RowReader.Count(_row, "count");
    }
}

public sealed class Row
{
    private readonly Dictionary<string, object> _values = [];

    public object this[string column]
    {
        [MethodImpl(MethodImplOptions.NoInlining)]
        get => _values.TryGetValue(column, out object value) ? value : null;
    }

    public void Set(string column, object value) => _values[column] = value;
}

public static class RowReader
{
    [MethodImpl(MethodImplOptions.NoInlining)]
    public static int Count(Row row, string column) => (int)row[column] + 1;
}
