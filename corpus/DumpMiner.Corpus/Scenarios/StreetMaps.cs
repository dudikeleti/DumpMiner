// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Globalization;
using System.IO.MemoryMappedFiles;
using Microsoft.Data.Sqlite;

namespace DumpMiner.Corpus.Scenarios.StreetMaps;

/// <summary>How often each street was used, in a table that lives in a file and that the program changes in place.</summary>
internal sealed class StreetCounts
{
    private readonly MemoryMappedFile _file;

    public StreetCounts(long bytes)
    {
        string path = Path.Combine(Path.GetTempPath(), Path.GetRandomFileName());

        // The file goes when the process ends, also when it is killed: Windows deletes it with its last handle, and
        // elsewhere a file that is still open can lose its name at once.
        var stream = new FileStream(path, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.Read | FileShare.Delete, 4096, FileOptions.DeleteOnClose);
        if (!OperatingSystem.IsWindows())
        {
            File.Delete(path);
        }

        byte[] block = new byte[64 * 1024];
        Array.Fill<byte>(block, 1);
        for (long written = 0; written < bytes; written += block.Length)
        {
            stream.Write(block);
        }

        stream.Flush();
        _file = MemoryMappedFile.CreateFromFile(stream, null, 0, MemoryMappedFileAccess.ReadWrite, HandleInheritability.None, leaveOpen: false);
        View = _file.CreateViewAccessor(0, bytes);
    }

    public MemoryMappedViewAccessor View { get; }

    /// <summary>Counts each street on a walk of some steps, and returns the last one.</summary>
    public long Count(long street, int steps)
    {
        long streets = View.Capacity / sizeof(int);
        for (int i = 0; i < steps; i++)
        {
            View.Write(street * sizeof(int), View.ReadInt32(street * sizeof(int)) + 1);
            street = (street * 31 + 17) % streets;
        }

        return street;
    }
}

/// <summary>The shapes of the streets, in a SQLite database that SQLite reads through a map of its file.</summary>
internal sealed class StreetIndex
{
    private const int ShapeBytes = 1000;

    private readonly SqliteConnection _connection;

    public StreetIndex(long bytes)
    {
        string path = Path.Combine(Path.GetTempPath(), Path.GetRandomFileName());
        _connection = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = path, Pooling = false }.ConnectionString);
        _connection.Open();
        File.Delete(path);
        Run(string.Create(CultureInfo.InvariantCulture, $"""
            PRAGMA journal_mode = OFF;
            PRAGMA synchronous = OFF;
            CREATE TABLE Streets (Id INTEGER PRIMARY KEY, Shape BLOB NOT NULL);
            WITH RECURSIVE Ids(Id) AS (SELECT 1 UNION ALL SELECT Id + 1 FROM Ids WHERE Id < {bytes / ShapeBytes})
            INSERT INTO Streets SELECT Id, randomblob({ShapeBytes}) FROM Ids;
            PRAGMA mmap_size = {2 * bytes};
            """));
        MappedBytes = Number("PRAGMA page_count") * Number("PRAGMA page_size");
        Find(street: 1);
        Map = nint.Parse(File.ReadLines("/proc/self/maps").Single(l => l.Contains(path, StringComparison.Ordinal)).Split('-')[0], NumberStyles.HexNumber, CultureInfo.InvariantCulture);
    }

    /// <summary>The size of the database, all of which SQLite maps.</summary>
    public long MappedBytes { get; }

    /// <summary>Where SQLite mapped it, as Linux tells.</summary>
    public nint Map { get; }

    /// <summary>The size of a street's shape.</summary>
    public long Find(int street) => Number(string.Create(CultureInfo.InvariantCulture, $"SELECT length(Shape) FROM Streets WHERE Id = {street}"));

    private long Number(string sql) => Convert.ToInt64(Run(sql), CultureInfo.InvariantCulture);

    private object? Run(string sql)
    {
        using SqliteCommand command = _connection.CreateCommand();
#pragma warning disable CA2100 // The text holds only numbers of this class.
        command.CommandText = sql;
#pragma warning restore CA2100
        return command.ExecuteScalar();
    }
}
