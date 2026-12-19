// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Diagnostics;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using DumpMiner.Analysis;
using DumpMiner.Dumps;
using DumpMiner.Modules;
using ICSharpCode.Decompiler;
using ICSharpCode.Decompiler.CSharp;
using ICSharpCode.Decompiler.Metadata;
using ICSharpCode.Decompiler.TypeSystem;
using Microsoft.Diagnostics.Runtime;

namespace DumpMiner.Tests.Corpus;

/// <summary>
/// Decompiling the corpus's deadlock: the frame's method reads as the source wrote it, a type reads as the decompiler
/// reads it from the module's own file, and the whole module becomes a project that builds.
/// </summary>
public sealed class DecompileReportTests
{
    private const string ScenarioType = "DumpMiner.Corpus.Scenarios.DeadlockScenario";

    public static TheoryData<string> Cases => CorpusCase.Ids();

    [Theory]
    [MemberData(nameof(Cases))]
    public void The_deadlocked_transfer_decompiles_into_its_two_locks(string id)
    {
        var corpusCase = CorpusCase.Load(id);
        Assert.SkipUnless(corpusCase.Scenario == "deadlock", "Only the deadlock scenario runs Ledger.Transfer.");
        using DumpSession session = DumpSession.Open(corpusCase.DumpPath, corpusCase.OpenOptions, TestContext.Current.CancellationToken);
        ClrMethod transfer = Transfer(session);

        DecompileReport report = DecompileReport.Read(session, Hex.Address(transfer.MethodDesc), cancellationToken: TestContext.Current.CancellationToken);

        Assert.Null(report.ReasonCode);
        CodeItem item = Assert.IsType<CodeItem>(report.Item);
        Assert.Equal(CodeItemKind.Method, item.Kind);
        Assert.Equal(ClrMapping.Method(transfer), item.Method);
        Assert.Equal(AppModule(session), item.Module);
        Assert.NotNull(report.Source);
        Assert.Null(report.Project);
        string code = Assert.IsType<string>(report.Code);
        Assert.Contains("lock (from)", code, StringComparison.Ordinal);
        Assert.Contains("lock (to)", code, StringComparison.Ordinal);
        Assert.Contains("allHoldFirstLock.SignalAndWait();", code, StringComparison.Ordinal);
        Assert.True(code.IndexOf("lock (from)", StringComparison.Ordinal) < code.IndexOf("SignalAndWait", StringComparison.Ordinal));
        Assert.True(code.IndexOf("SignalAndWait", StringComparison.Ordinal) < code.IndexOf("lock (to)", StringComparison.Ordinal));

        // The frame's address finds the same method.
        ulong ip = session.Runtime!.Threads.SelectMany(static t => t.EnumerateStackTrace())
            .First(f => f.Method?.MethodDesc == transfer.MethodDesc && f.InstructionPointer != 0).InstructionPointer;
        Assert.Equal(code, DecompileReport.Read(session, Hex.Address(ip), cancellationToken: TestContext.Current.CancellationToken).Code);
    }

    [Theory]
    [MemberData(nameof(Cases))]
    public void The_names_the_transfer_uses_open_their_code(string id)
    {
        var corpusCase = CorpusCase.Load(id);
        Assert.SkipUnless(corpusCase.Scenario == "deadlock", "Only the deadlock scenario runs Ledger.Transfer.");
        using DumpSession session = DumpSession.Open(corpusCase.DumpPath, corpusCase.OpenOptions, TestContext.Current.CancellationToken);
        ClrMethod transfer = Transfer(session);

        DecompileReport report = DecompileReport.Read(session, Hex.Address(transfer.MethodDesc), cancellationToken: TestContext.Current.CancellationToken);

        string code = Assert.IsType<string>(report.Code);
        Assert.NotEmpty(report.Links);
        // Each link is a whole name of the code, in the order of the code.
        Assert.All(report.Links, link =>
        {
            string name = code.Substring(link.Start, link.Length);
            Assert.Matches(@"^[\p{L}_][\p{L}\p{Nd}_]*$", name);
            Assert.False(link.Start > 0 && (char.IsLetterOrDigit(code[link.Start - 1]) || code[link.Start - 1] == '_'), name);
        });
        Assert.Equal(report.Links.OrderBy(static l => l.Start), report.Links);

        // The barrier's wait opens by its descriptor where the runtime lists the method, and by its token where it does
        // not, as in the macOS .NET 10 dump. The account is a type of the app.
        CodeLink wait = Assert.Single(report.Links, l => code.Substring(l.Start, l.Length) == "SignalAndWait" && l.Start < code.IndexOf("lock (to)", StringComparison.Ordinal));
        Assert.Equal(CodeLinkKind.Method, wait.Kind);
        if (wait.Target.StartsWith("0x", StringComparison.Ordinal))
        {
            ClrMethod called = Assert.IsType<ClrMethod>(session.Runtime!.GetMethodByHandle(Convert.ToUInt64(wait.Target, 16)));
            Assert.Equal("SignalAndWait", called.Name);
        }
        else
        {
            Assert.StartsWith("System.Threading.dll!0x06", wait.Target, StringComparison.Ordinal);
            CodeItem item = Assert.IsType<CodeItem>(DecompileReport.Read(session, wait.Target, cancellationToken: TestContext.Current.CancellationToken).Item);
            Assert.Equal("System.Threading.Barrier.SignalAndWait", item.Name);
            Assert.Null(item.Method);
        }

        CodeLink account = report.Links.First(l => code.Substring(l.Start, l.Length) == "Account");
        Assert.Equal(CodeLinkKind.Type, account.Kind);
        Assert.Equal($"{CodeTarget.FileName(AppModuleOf(session))}!DumpMiner.Corpus.Scenarios.Banking.Account", account.Target);

        // Every target is one that decompile takes.
        Assert.All(report.Links.DistinctBy(static l => l.Target), link =>
            Assert.Equal(link.Kind == CodeLinkKind.Type ? CodeItemKind.Type : CodeItemKind.Method, DecompileReport.Read(session, link.Target, cancellationToken: TestContext.Current.CancellationToken).Item?.Kind));
    }

    [Theory]
    [MemberData(nameof(Cases))]
    public void Each_piece_of_the_transfers_IL_finds_the_line_it_became(string id)
    {
        var corpusCase = CorpusCase.Load(id);
        Assert.SkipUnless(corpusCase.Scenario == "deadlock", "Only the deadlock scenario runs Ledger.Transfer.");
        using DumpSession session = DumpSession.Open(corpusCase.DumpPath, corpusCase.OpenOptions, TestContext.Current.CancellationToken);
        ClrMethod transfer = Transfer(session);

        DecompileReport report = DecompileReport.Read(session, Hex.Address(transfer.MethodDesc), cancellationToken: TestContext.Current.CancellationToken);

        string[] lines = Assert.IsType<string>(report.Code).Split('\n');
        Assert.NotEmpty(report.SequencePoints);
        Assert.All(report.SequencePoints, point =>
        {
            Assert.Equal(report.Item!.MetadataToken, point.Method);
            Assert.True(point.IlOffset < point.EndIlOffset, point.ToString());
            Assert.InRange(point.Line, 1, point.EndLine);
            Assert.InRange(point.EndLine, point.Line, lines.Length);
        });
        Assert.All(report.SequencePoints.Zip(report.SequencePoints.Skip(1)), pair => Assert.True(pair.First.EndIlOffset <= pair.Second.IlOffset, $"{pair.First} {pair.Second}"));

        // The calls the IL makes are on the lines that make them: the barrier's wait on its own line, and the calls that
        // take the locks, which the C# does not write, on their lock statements rather than on the first line inside.
        IReadOnlyList<ILInstruction> il = Assert.IsType<MethodIL>(MethodReport.Read(session, transfer.MethodDesc).IL).Instructions;
        Assert.Equal("allHoldFirstLock.SignalAndWait();", LinesOf(Assert.Single(Calling("SignalAndWait"))));
        Assert.Equal(["lock (from)", "lock (to)"], Calling("Enter").Select(LinesOf));

        ILInstruction[] Calling(string name) => [.. il.Where(i => i.OpCode.StartsWith("call", StringComparison.Ordinal) && i.Operand?.Contains($"::{name}(", StringComparison.Ordinal) == true)];
        CodeSequencePoint PointOf(ILInstruction instruction) => Assert.Single(report.SequencePoints, p => p.IlOffset <= instruction.Offset && instruction.Offset < p.EndIlOffset);
        string LinesOf(ILInstruction instruction) => PointOf(instruction) is var point ? string.Join('\n', lines[(point.Line - 1)..point.EndLine]).Trim() : "";
    }

    [Theory]
    [MemberData(nameof(Cases))]
    public void A_lock_the_code_takes_itself_stays_on_its_line(string id)
    {
        var corpusCase = CorpusCase.Load(id);
        Assert.SkipUnless(corpusCase.Scenario == "threading-lock-deadlock", "Only this scenario runs Ledger.TransferGuarded.");
        using DumpSession session = DumpSession.Open(corpusCase.DumpPath, corpusCase.OpenOptions, TestContext.Current.CancellationToken);
        ClrMethod guarded = Assert.IsType<ClrRuntime>(session.Runtime).Threads
            .SelectMany(static t => t.EnumerateStackTrace())
            .Select(static f => f.Method)
            .First(static m => m?.Name == "TransferGuarded")!;

        DecompileReport report = DecompileReport.Read(session, Hex.Address(guarded.MethodDesc), cancellationToken: TestContext.Current.CancellationToken);

        // The decompiler writes a lock on a System.Threading.Lock as the scope it enters, so the call is on its line.
        string[] lines = Assert.IsType<string>(report.Code).Split('\n');
        IReadOnlyList<ILInstruction> il = Assert.IsType<MethodIL>(MethodReport.Read(session, guarded.MethodDesc).IL).Instructions;
        ILInstruction[] entered = [.. il.Where(static i => i.Operand?.Contains("System.Threading.Lock::EnterScope(", StringComparison.Ordinal) == true)];
        Assert.Equal(2, entered.Length);
        Assert.All(entered, call =>
        {
            CodeSequencePoint point = Assert.Single(report.SequencePoints, p => p.IlOffset <= call.Offset && call.Offset < p.EndIlOffset);
            Assert.Contains("EnterScope()", lines[point.Line - 1], StringComparison.Ordinal);
        });
    }

    [Theory]
    [MemberData(nameof(Cases))]
    public void An_async_methods_lines_are_found_by_its_state_machines_IL(string id)
    {
        var corpusCase = CorpusCase.Load(id);
        // One scenario is enough: every dump of .NET holds the whole program. The program of .NET Framework is a smaller
        // one, without the quote client.
        Assert.SkipUnless(corpusCase.Scenario == "deadlock" && !corpusCase.IsNetFramework, "The deadlock scenario of .NET.");
        using DumpSession session = DumpSession.Open(corpusCase.DumpPath, corpusCase.OpenOptions, TestContext.Current.CancellationToken);
        using var module = new PEFile(AppModuleFile(session));
        MetadataReader metadata = module.Metadata;
        MethodDefinitionHandle quote = metadata.MethodDefinitions.Single(h =>
            metadata.GetMethodDefinition(h) is var method && metadata.GetString(method.Name) == "GetQuoteAsync"
            && metadata.GetString(metadata.GetTypeDefinition(method.GetDeclaringType()).Name) == "QuoteClient");
        string token = $"0x{MetadataTokens.GetToken(quote):x8}";

        DecompileReport report = DecompileReport.Read(session, $"{AppModule(session)}!{token}", cancellationToken: TestContext.Current.CancellationToken);

        Assert.Contains("await downstream", report.Code, StringComparison.Ordinal);
        // The kickoff method only starts the state machine; the body, and so every line, is the IL of its MoveNext.
        CodeSequencePoint awaiting = Assert.Single(report.SequencePoints, p => report.Code!.Split('\n')[p.Line - 1].Contains("await downstream", StringComparison.Ordinal));
        Assert.NotEqual(token, awaiting.Method);
        MethodDefinition moveNext = metadata.GetMethodDefinition((MethodDefinitionHandle)MetadataTokens.EntityHandle(Convert.ToInt32(awaiting.Method, 16)));
        Assert.Equal("MoveNext", metadata.GetString(moveNext.Name));
        Assert.StartsWith("<GetQuoteAsync>", metadata.GetString(metadata.GetTypeDefinition(moveNext.GetDeclaringType()).Name), StringComparison.Ordinal);
    }

    [Theory]
    [MemberData(nameof(Cases))]
    public void A_type_has_no_sequence_points(string id)
    {
        var corpusCase = CorpusCase.Load(id);
        Assert.SkipUnless(corpusCase.Scenario == "deadlock", "One scenario is enough.");
        using DumpSession session = DumpSession.Open(corpusCase.DumpPath, corpusCase.OpenOptions, TestContext.Current.CancellationToken);

        DecompileReport report = DecompileReport.Read(session, ScenarioType, cancellationToken: TestContext.Current.CancellationToken);

        Assert.NotNull(report.Code);
        Assert.Empty(report.SequencePoints);
    }

    [Theory]
    [MemberData(nameof(Cases))]
    public void A_type_reads_as_the_decompiler_reads_it_from_the_module_file(string id)
    {
        var corpusCase = CorpusCase.Load(id);
        Assert.SkipUnless(corpusCase.Scenario == "deadlock" && !corpusCase.IsNetFramework, "The deadlock scenario of .NET.");
        using DumpSession session = DumpSession.Open(corpusCase.DumpPath, corpusCase.OpenOptions, TestContext.Current.CancellationToken);
        string file = AppModuleFile(session);

        DecompileReport report = DecompileReport.Read(session, ScenarioType, cancellationToken: TestContext.Current.CancellationToken);

        Assert.Equal(CodeItemKind.Type, report.Item!.Kind);
        using var module = new PEFile(file);
        var decompiler = new CSharpDecompiler(module, new UniversalAssemblyResolver(file, false, module.DetectTargetFrameworkId()), new DecompilerSettings());
        string expected = decompiler.DecompileTypeAsString(new FullTypeName(ScenarioType)).Replace("\r\n", "\n", StringComparison.Ordinal);
        Assert.Equal(expected, report.Code);
        Assert.Contains("\"checking\"", report.Code, StringComparison.Ordinal);
        Assert.Equal(0, report.WithheldStrings);

        DecompileReport withheld = DecompileReport.Read(session, $"{AppModule(session)}!{ScenarioType}", new DecompileOptions { WithholdStrings = true }, TestContext.Current.CancellationToken);
        Assert.DoesNotContain("\"checking\"", withheld.Code, StringComparison.Ordinal);
        Assert.True(withheld.WithheldStrings > 0);
        // A literal stays in quotes; the text of an interpolated string stays inside its $"...".
        Assert.Equal(withheld.WithheldStrings, CountOf(withheld.Code!, DecompileReport.WithheldString));
        Assert.Contains("$\"<withheld>{", withheld.Code, StringComparison.Ordinal);
    }

    [Theory]
    [MemberData(nameof(Cases))]
    public void The_app_module_becomes_a_project_that_builds(string id)
    {
        var corpusCase = CorpusCase.Load(id);
        Assert.SkipUnless(corpusCase.Scenario == "deadlock" && corpusCase.TargetFramework == "net11.0", "One build is enough: the deadlock scenario on .NET 11.");
        using DumpSession session = DumpSession.Open(corpusCase.DumpPath, corpusCase.OpenOptions, TestContext.Current.CancellationToken);
        string folder = Path.Combine(Path.GetTempPath(), $"dumpminer-decompile-{Guid.NewGuid():N}");
        try
        {
            DecompileReport report = DecompileReport.Read(session, AppModule(session), new DecompileOptions { ProjectFolder = folder }, TestContext.Current.CancellationToken);

            Assert.Equal(CodeItemKind.Module, report.Item!.Kind);
            Assert.Null(report.Code);
            DecompiledProject project = Assert.IsType<DecompiledProject>(report.Project);
            Assert.Equal(Path.GetFullPath(folder), project.Folder);
            Assert.EndsWith(".csproj", project.ProjectFile, StringComparison.Ordinal);
            Assert.Contains(project.Files, static f => f.EndsWith("/Banking/Ledger.cs", StringComparison.Ordinal) || f.EndsWith("Ledger.cs", StringComparison.Ordinal));
            Assert.All(project.Files, f => Assert.True(File.Exists(Path.Combine(folder, f)), f));
            Assert.Throws<ArgumentException>(() => DecompileReport.Read(session, AppModule(session), new DecompileOptions { ProjectFolder = folder }, TestContext.Current.CancellationToken));

            (int exitCode, string output) = Build(Path.Combine(folder, project.ProjectFile));
            Assert.True(exitCode == 0, output);
        }
        finally
        {
            if (Directory.Exists(folder))
            {
                Directory.Delete(folder, recursive: true);
            }
        }
    }

    [Theory]
    [MemberData(nameof(Cases))]
    public void A_target_that_is_no_method_type_or_module_is_refused(string id)
    {
        var corpusCase = CorpusCase.Load(id);
        Assert.SkipUnless(corpusCase.Scenario == "deadlock", "One scenario is enough.");
        using DumpSession session = DumpSession.Open(corpusCase.DumpPath, corpusCase.OpenOptions, TestContext.Current.CancellationToken);

        CancellationToken cancellation = TestContext.Current.CancellationToken;
        Assert.Throws<UnknownMethodException>(() => DecompileReport.Read(session, "0x10", cancellationToken: cancellation));
        Assert.Throws<UnknownTypeException>(() => DecompileReport.Read(session, "DumpMiner.Corpus.Scenarios.NoSuchType", cancellationToken: cancellation));
        Assert.Throws<UnknownTypeException>(() => DecompileReport.Read(session, $"NoSuchModule.dll!{ScenarioType}", cancellationToken: cancellation));
        Assert.Throws<ArgumentException>(() => DecompileReport.Read(session, AppModule(session), cancellationToken: cancellation));
        Assert.Throws<ArgumentException>(() => DecompileReport.Read(session, "0xnothex", cancellationToken: cancellation));
    }

    private static ClrMethod Transfer(DumpSession session) =>
        Assert.IsType<ClrRuntime>(session.Runtime).Threads
            .SelectMany(static t => t.EnumerateStackTrace())
            .Select(static f => f.Method)
            .First(static m => m?.Name == "Transfer" && m.Type.DisplayName?.EndsWith(".Ledger", StringComparison.Ordinal) == true)!;

    private static string AppModuleFile(DumpSession session)
    {
        ClrModule module = AppModuleOf(session);
        Assert.SkipUnless(File.Exists(module.Name), $"{module.Name} is not on this machine.");
        return module.Name!;
    }

    // The corpus program is DumpMiner.Corpus.dll on .NET and DumpMiner.Corpus.exe on .NET Framework.
    private static string AppModule(DumpSession session) => ModuleExtractor.FileNameOf(AppModuleOf(session).Name!);

    private static ClrModule AppModuleOf(DumpSession session) =>
        Assert.IsType<ClrRuntime>(session.Runtime).EnumerateModules()
            .First(static m => Path.GetFileNameWithoutExtension(ModuleExtractor.FileNameOf(m.Name ?? string.Empty)) == "DumpMiner.Corpus");

    private static int CountOf(string text, string value)
    {
        int count = 0;
        for (int at = text.IndexOf(value, StringComparison.Ordinal); at >= 0; at = text.IndexOf(value, at + value.Length, StringComparison.Ordinal))
        {
            count++;
        }

        return count;
    }

    private static (int ExitCode, string Output) Build(string project)
    {
        var start = new ProcessStartInfo(Environment.GetEnvironmentVariable("DOTNET_HOST_PATH") is { Length: > 0 } dotnet ? dotnet : "dotnet")
        {
            ArgumentList = { "build", project, "-nologo", "-v", "q" },
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            WorkingDirectory = Path.GetDirectoryName(project)!,
        };
        using Process process = Process.Start(start)!;
        Task<string> output = process.StandardOutput.ReadToEndAsync(TestContext.Current.CancellationToken);
        Task<string> errors = process.StandardError.ReadToEndAsync(TestContext.Current.CancellationToken);
        if (!process.WaitForExit(TimeSpan.FromMinutes(5)))
        {
            process.Kill(entireProcessTree: true);
            return (-1, "dotnet build took more than 5 minutes.");
        }

        return (process.ExitCode, output.Result + errors.Result);
    }
}
