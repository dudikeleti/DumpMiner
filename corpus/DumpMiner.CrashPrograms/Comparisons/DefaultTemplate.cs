// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Runtime.CompilerServices;
using DumpMiner.CrashContract;

namespace DumpMiner.CrashPrograms.Templates;

/// <summary>The missing value is a static field, which has nothing to be compared with.</summary>
public sealed class DefaultTemplateProgram : ComparedProgram
{
    private readonly List<Letter> _letters = [];

    public override string Name => "default-template";

    public override string Title => "No default template was set, and a letter without a template of its own is written with it.";

    public override CrashLabel Label { get; } = new(CrashLabel.NullReference, "DumpMiner.CrashPrograms.Templates.LetterWriter.Write", MissingValue.Null,
        ValueSource.Static("DumpMiner.CrashPrograms.Templates.LetterWriter.Default").AsKey());

    public override IReadOnlyList<object> Objects => [];

    public override void Arrange()
    {
        LetterWriter.Default = null;
        for (int i = 0; i < 250; i++)
        {
            _letters.Add(new Letter { Template = i == 77 ? null : new Template { Text = $"Dear {i}" }, To = $"reader{i}" });
        }
    }

    public override void Repair() => LetterWriter.Default = _letters[0].Template;

    public override void Run() => LetterWriter.Write(_letters[77]);
}

public sealed class Template
{
    public string Text { get; init; }
}

public sealed class Letter
{
    public Template Template { get; init; }

    public string To { get; init; }
}

public static class LetterWriter
{
    public static Template Default { get; set; }

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static string Write(Letter letter) => (letter.Template ?? Default).Text + letter.To;
}
