using System.Diagnostics;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using System.Reflection.PortableExecutable;
using System.Security.Cryptography;
using ICSharpCode.Decompiler;
using ICSharpCode.Decompiler.CSharp;
using ICSharpCode.Decompiler.CSharp.ProjectDecompiler;
using ICSharpCode.Decompiler.Metadata;
using ICSharpCode.Decompiler.TypeSystem;

namespace DumpMiner.ModuleExtraction;

public sealed class Validation
{
    public bool PeValid { get; set; }
    public bool HasMetadata { get; set; }
    public bool MetadataValid { get; set; }
    public int Types { get; set; }
    public int MethodsWithBody { get; set; }
    public int MethodBodiesOk { get; set; }
    public string? MetadataSha { get; set; }
    public string? ILSha { get; set; }
    public string? FileSha { get; set; }
    public string? Error { get; set; }

    // Ground truth (original file on disk, same TimeDateStamp + SizeOfImage)
    public string? TruthStatus { get; set; }      // null = not checked; "match"/"no-file"/"other-version"
    public bool? FileIdentical { get; set; }
    public bool? MetadataIdentical { get; set; }
    public bool? ILIdentical { get; set; }
    public long? BytesDiffering { get; set; }
    /// <summary>Headers + every non-writable section identical to disk. Writable sections legitimately hold runtime state.</summary>
    public bool? ReadOnlyIdentical { get; set; }
    public long? BytesDifferingInWritable { get; set; }

    public int? DecompiledTypesOk { get; set; }
    public int? DecompiledTypesFailed { get; set; }
    public long? DecompileMs { get; set; }
    public string? ProjectExportError { get; set; }
}

public static class Validator
{
    public static Validation Validate(byte[] file)
    {
        var v = new Validation { FileSha = Sha(file) };
        try
        {
            using var pe = new PEReader(new MemoryStream(file, writable: false));
            _ = pe.PEHeaders;
            v.PeValid = true;
            v.HasMetadata = pe.HasMetadata;
            if (!pe.HasMetadata) return v;

            var md = pe.GetMetadataReader();
            var mdBlock = pe.GetMetadata();
            unsafe { v.MetadataSha = Sha(new ReadOnlySpan<byte>(mdBlock.Pointer, mdBlock.Length)); }

            foreach (var th in md.TypeDefinitions) { _ = md.GetString(md.GetTypeDefinition(th).Name); v.Types++; }

            using var ilHash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            foreach (var mh in md.MethodDefinitions)
            {
                var m = md.GetMethodDefinition(mh);
                _ = md.GetString(m.Name);
                if (m.RelativeVirtualAddress == 0) continue;
                v.MethodsWithBody++;
                try
                {
                    var body = pe.GetMethodBody(m.RelativeVirtualAddress);
                    var il = body.GetILBytes() ?? [];
                    ilHash.AppendData(BitConverter.GetBytes(MetadataTokens.GetToken(mh)));
                    ilHash.AppendData(il);
                    v.MethodBodiesOk++;
                }
                catch { /* counted as bad body */ }
            }
            v.ILSha = Convert.ToHexString(ilHash.GetHashAndReset());
            v.MetadataValid = true;
        }
        catch (Exception ex)
        {
            v.Error = $"{ex.GetType().Name}: {ex.Message}";
        }
        return v;
    }

    /// <summary>Compare against the original file if it is the same build (TimeDateStamp + SizeOfImage).</summary>
    public static void CompareWithTruth(Validation v, byte[] extracted, string? truthPath)
    {
        if (truthPath == null || !File.Exists(truthPath)) { v.TruthStatus = "no-file"; return; }
        byte[] truth;
        try { truth = File.ReadAllBytes(truthPath); } catch { v.TruthStatus = "unreadable"; return; }

        if (!SameBuild(extracted, truth)) { v.TruthStatus = "other-version"; return; }
        v.TruthStatus = "match";

        var tv = Validate(truth);
        v.FileIdentical = tv.FileSha == v.FileSha;
        v.MetadataIdentical = tv.MetadataSha != null && tv.MetadataSha == v.MetadataSha;
        v.ILIdentical = tv.ILSha != null && tv.ILSha == v.ILSha;
        long diff = Math.Abs((long)truth.Length - extracted.Length);
        int n = Math.Min(truth.Length, extracted.Length);
        for (int i = 0; i < n; i++) if (truth[i] != extracted[i]) diff++;
        v.BytesDiffering = diff;

        try
        {
            var h = new PEHeaders(new MemoryStream(truth, false));
            var writable = h.SectionHeaders.Where(x => (x.SectionCharacteristics & SectionCharacteristics.MemWrite) != 0)
                .Select(x => (start: x.PointerToRawData, end: x.PointerToRawData + x.SizeOfRawData)).ToList();
            long wdiff = 0, rodiff = Math.Abs((long)truth.Length - extracted.Length);
            for (int i = 0; i < n; i++)
            {
                if (truth[i] == extracted[i]) continue;
                if (writable.Any(w => i >= w.start && i < w.end)) wdiff++; else rodiff++;
            }
            v.ReadOnlyIdentical = rodiff == 0;
            v.BytesDifferingInWritable = wdiff;
        }
        catch { }
    }

    private static bool SameBuild(byte[] a, byte[] b)
    {
        try
        {
            var ha = new PEHeaders(new MemoryStream(a, false));
            var hb = new PEHeaders(new MemoryStream(b, false));
            return ha.CoffHeader.TimeDateStamp == hb.CoffHeader.TimeDateStamp && ha.PEHeader!.SizeOfImage == hb.PEHeader!.SizeOfImage;
        }
        catch { return false; }
    }

    /// <summary>Decompile every type; count failures. Optionally export a full .csproj.</summary>
    public static void Decompile(Validation v, string fileName, byte[] file, IEnumerable<string> searchDirs, string? projectDir, int maxTypes)
    {
        var sw = Stopwatch.StartNew();
        try
        {
            var peFile = new PEFile(fileName, new MemoryStream(file, false), PEStreamOptions.PrefetchEntireImage);
            var resolver = new UniversalAssemblyResolver(fileName, false, peFile.DetectTargetFrameworkId());
            foreach (var d in searchDirs) resolver.AddSearchDirectory(d);
            var settings = new DecompilerSettings { ThrowOnAssemblyResolveErrors = false };
            var dec = new CSharpDecompiler(peFile, resolver, settings);

            int ok = 0, failed = 0;
            foreach (var t in dec.TypeSystem.MainModule.TypeDefinitions.Where(t => t.DeclaringTypeDefinition == null).Take(maxTypes))
            {
                try { _ = dec.DecompileTypeAsString(t.FullTypeName); ok++; }
                catch { failed++; }
            }
            v.DecompiledTypesOk = ok; v.DecompiledTypesFailed = failed;

            if (projectDir != null)
            {
                try
                {
                    Directory.CreateDirectory(projectDir);
                    var wpd = new WholeProjectDecompiler(settings, resolver, null, null, null);
                    wpd.DecompileProject(peFile, projectDir);
                }
                catch (Exception ex) { v.ProjectExportError = $"{ex.GetType().Name}: {ex.Message}"; }
            }
        }
        catch (Exception ex)
        {
            v.ProjectExportError ??= $"decompiler load: {ex.GetType().Name}: {ex.Message}";
        }
        v.DecompileMs = sw.ElapsedMilliseconds;
    }

    public static string Sha(ReadOnlySpan<byte> data) => Convert.ToHexString(SHA256.HashData(data));
}
