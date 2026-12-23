// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Runtime.CompilerServices;
using DumpMiner.CrashContract;

namespace DumpMiner.CrashPrograms.Imports;

/// <summary>Trap: an exception that was caught and kept is thrown again elsewhere, by a statement that dereferences nothing null.</summary>
public sealed class StoredErrorProgram : CrashProgram
{
    private ImportRun _run;

    public override string Name => "trap-stored-error";

    public override string Title => "An import keeps its first error, a NullReferenceException, and throws it again when the import is closed.";

    public override bool HeldOut => true;

    public override CrashLabel Label { get; } = new(CrashLabel.NullReference, "DumpMiner.CrashPrograms.Imports.ImportRun.Close", MissingValue.None);

    public override void Arrange()
    {
        _run = new ImportRun();
        _run.Read(new ImportLine { Text = null });
    }

    public override void Repair() => _run.Outcome.Error = null;

    public override void RepairDecoys() => _run.Outcome.File = "lines.csv";

    public override void Run() => _run.Close();
}

public sealed class ImportLine
{
    public string Text { get; set; }
}

public sealed class ImportOutcome
{
    public string File { get; set; }

    public Exception Error { get; set; }
}

public sealed class ImportRun
{
    private int _characters;

    public ImportOutcome Outcome { get; } = new();

    public void Read(ImportLine line)
    {
        try
        {
            _characters += line.Text.Length;
        }
        catch (NullReferenceException error)
        {
            Outcome.Error ??= error;
        }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    public int Close()
    {
        if (Outcome.Error is not null)
        {
            throw Outcome.Error;
        }

        return _characters;
    }
}
