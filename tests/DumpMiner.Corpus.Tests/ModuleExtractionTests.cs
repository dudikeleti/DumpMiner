// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Globalization;
using System.Reflection.PortableExecutable;
using System.Text.Json.Nodes;
using DumpMiner.Dumps;
using DumpMiner.Modules;
using DumpMiner.Symbols;

namespace DumpMiner.Tests.Corpus;

/// <summary>
/// The corpus dumps were taken on this machine, so every module's file is here: a module the dump lacks pages of is
/// taken from it, and one rebuilt from the dump must be that file byte for byte, except for a signature, which is
/// never loaded into memory.
/// </summary>
public sealed class ModuleExtractionTests : IDisposable
{
    private const string Application = "DumpMiner.Corpus.dll";

    private readonly string _output = Directory.CreateTempSubdirectory("dumpminer-extract-").FullName;
    private readonly string _cache = Directory.CreateTempSubdirectory("dumpminer-cache-").FullName;

    public static TheoryData<string> Cases => CorpusCase.Ids();

    public void Dispose()
    {
        Directory.Delete(_output, recursive: true);
        Directory.Delete(_cache, recursive: true);
    }

    [Theory]
    [MemberData(nameof(Cases))]
    public void Every_module_is_extracted_complete_and_a_file_rebuilt_from_the_dump_is_the_file_on_disk(string id)
    {
        var corpusCase = CorpusCase.Load(id);
        var options = new DumpOpenOptions { Symbols = new SymbolStoreOptions { Offline = true, CacheDirectory = _cache } };
        using var session = DumpSession.Open(corpusCase.DumpPath, options, TestContext.Current.CancellationToken);
        Assert.NotNull(session.Runtime);
        var extractor = new ModuleExtractor(session);

        var compared = new List<string>();
        var results = new List<string>();
        ModuleExtraction? application = null;
        foreach (DumpModule module in extractor.Modules)
        {
            ModuleExtraction extraction = extractor.Extract(module, _output);
            Assert.True(extraction.IsComplete, $"{module.Name} at {module.ImageBase}: {string.Join(" ", extraction.Notes)}");

            string comparison = "not compared with";
            if (extraction.OutputPath is { } written && module.Path is { } original && SameBuild(original, written))
            {
                AssertSameFile(original, written, extraction.SignatureOmitted);
                comparison = "equal to";
                if (extraction.Source == ModuleFileSource.Dump)
                {
                    compared.Add(module.Name);
                }
            }

            results.Add($"{module.Name}: {extraction.Source}, {comparison} the file on disk");

            if (module is { Name: Application, InRuntimeList: true })
            {
                application = extraction;
            }
        }

        string summary = $"{id}: {string.Join("; ", results)}";
        TestContext.Current.SendDiagnosticMessage(summary);
        Assert.NotNull(application);
        JsonNode dump = corpusCase.Labels["dump"]!;
        if (dump["os"]!.GetValue<string>() == "windows" && dump["type"]!.GetValue<string>() == "heap")
        {
            // A heap dump the runtime writes on Windows lacks even the application's PE headers, so its file comes from disk.
            Assert.True(application.Source == ModuleFileSource.LocalFile && !HeadersInDump(session, application.Module), summary);
        }
        else
        {
            Assert.True(compared.Contains(Application), summary);
        }
    }

    private static bool HeadersInDump(DumpSession session, DumpModule module)
    {
        Span<byte> page = stackalloc byte[0x1000];
        return session.Target.DataReader.Read(ulong.Parse(module.ImageBase.AsSpan(2), NumberStyles.HexNumber, CultureInfo.InvariantCulture), page) == page.Length;
    }

    private static bool SameBuild(string original, string written)
    {
        if (!File.Exists(original))
        {
            return false;
        }

        PEHeaders expected = Headers(original), actual = Headers(written);
        return expected.CoffHeader.TimeDateStamp == actual.CoffHeader.TimeDateStamp && expected.PEHeader!.SizeOfImage == actual.PEHeader!.SizeOfImage;
    }

    private static PEHeaders Headers(string path)
    {
        using var reader = new PEReader(File.OpenRead(path));
        return reader.PEHeaders;
    }

    private static void AssertSameFile(string original, string written, bool signatureOmitted)
    {
        byte[] expected = File.ReadAllBytes(original);
        byte[] actual = File.ReadAllBytes(written);
        if (signatureOmitted)
        {
            DirectoryEntry certificates = Headers(original).PEHeader!.CertificateTableDirectory;
            Assert.Equal(expected.Length, certificates.RelativeVirtualAddress + certificates.Size);
            Assert.InRange(actual.Length, certificates.RelativeVirtualAddress - 7, certificates.RelativeVirtualAddress);
            expected = expected[..actual.Length];
        }

        int same = expected.AsSpan().CommonPrefixLength(actual);
        Assert.True(
            same == expected.Length && same == actual.Length,
            $"{written} differs from {original} at offset {same} (sizes {actual.Length} and {expected.Length}).");
    }
}
