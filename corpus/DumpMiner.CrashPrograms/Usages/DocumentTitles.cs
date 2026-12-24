// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Runtime.CompilerServices;
using DumpMiner.CrashContract;

namespace DumpMiner.CrashPrograms.DocumentTitles;

/// <summary>A property that code reads through an interface and through the abstract class that declares it.</summary>
public sealed class DocumentTitlesProgram : UsageProgram
{
    private const string At = "DumpMiner.CrashPrograms.DocumentTitles";

    private Report _report;

    public override string Name => "document-titles";

    public override string Title => "A report has no template, and the printer reads the paper of the template.";

    public override CrashLabel Label { get; } = new(CrashLabel.NullReference, At + ".Printer.Print", MissingValue.Null,
        ValueSource.Field(At + ".Report.Template").AsKey());

    public override IReadOnlyList<MemberUse> Uses =>
    [
        new(At + ".Printer.Preview", static () => Printer.Preview(Library.Draft())),
        new(At + ".Printer.PreviewIfAny", static () => Printer.PreviewIfAny(Library.Draft())),
        new(At + ".Printer.Export", static () => Printer.Export(Library.Draft())),
        new(At + ".Printer.ExportIfAny", static () => Printer.ExportIfAny(Library.Draft())),
        new(At + ".Report.Describe", static () => Library.Draft().Describe()),
    ];

    public override IReadOnlyList<MemberChange> Sets => [new(At + ".Library.Finished", static () => Library.Finished().Template)];

    public override IReadOnlyList<MemberChange> Makes =>
    [
        new(At + ".Library.Draft", static () => Library.Draft().Template),
        new(At + ".Library.Finished", static () => Library.Finished().Template),
    ];

    public override void Arrange() => _report = Library.Draft();

    public override void Repair() => _report.Template = new Template();

    public override void RepairDecoys() => _report.Author = "Ann";

    public override void Run() => Printer.Print(_report);
}

public sealed class Template
{
    public string Paper { get; init; } = "A4";
}

public interface ITemplated
{
    Template Template { get; }
}

public abstract class Document
{
    public abstract Template Template { get; set; }
}

public sealed class Report : Document, ITemplated
{
    public string Author { get; set; }

    public override Template Template { get; set; }

    [MethodImpl(MethodImplOptions.NoInlining)]
    public string Describe() => Author + " on " + Template.Paper;
}

public static class Library
{
    [MethodImpl(MethodImplOptions.NoInlining)]
    public static Report Draft() => new();

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static Report Finished() => new() { Template = new Template() };
}

public static class Printer
{
    [MethodImpl(MethodImplOptions.NoInlining)]
    public static string Print(Report report) => report.Author + report.Template.Paper;

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static string Preview(ITemplated document) => "Preview on " + document.Template.Paper;

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static string PreviewIfAny(ITemplated document) => document.Template == null ? "" : document.Template.Paper;

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static int Export(Document document) => document.Template.Paper.Length;

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static int ExportIfAny(Document document) => document.Template?.Paper.Length ?? 0;
}
