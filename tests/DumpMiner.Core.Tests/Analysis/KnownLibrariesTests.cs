// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using System.Reflection.PortableExecutable;
using System.Text.RegularExpressions;
using DumpMiner.Analysis;
using DumpMiner.Rules;

namespace DumpMiner.Tests.Analysis;

public sealed partial class KnownLibrariesTests
{
    /// <summary>
    /// A name of a type of .NET that the code compares with, found in the strings of the compiled engine, is one of a file that
    /// every rule counts on, and one of ASP.NET Core is one of a file that some rule lists.
    /// </summary>
    [Fact]
    public void Every_file_whose_types_the_engine_names_is_known()
    {
        Dictionary<string, List<string>> ofDotNet = TypesOf("Microsoft.NETCore.App");
        Dictionary<string, List<string>> ofAspNet = TypesOf("Microsoft.AspNetCore.App");
        RuleDescriptor[] rules = [.. AnalysisRunner.CreateDefault().Rules];
        string[] named = [.. StringsOf(typeof(KnownLibraries).Assembly.Location).SelectMany(static s => TypeName().Matches(s)).Select(static m => m.Value).Distinct()];

        // A type that several files have a copy of, such as the calls of native code, is found by the one that is listed.
        string[] typesOfDotNet = [.. named.Where(ofDotNet.ContainsKey)];
        Assert.True(typesOfDotNet.Length > 200, $"Only {typesOfDotNet.Length} names of .NET's types were found.");
        Assert.Empty(typesOfDotNet.Where(n => !ofDotNet[n].Any(f => rules.All(r => KnownLibraries.Has(r, f)))).Select(n => $"{n} is in {string.Join(", ", ofDotNet[n])}"));

        string[] typesOfAspNet = [.. named.Where(n => ofAspNet.ContainsKey(n) && !ofDotNet.ContainsKey(n))];
        Assert.True(typesOfAspNet.Length > 5, $"Only {typesOfAspNet.Length} names of ASP.NET Core's types were found.");
        Assert.Empty(typesOfAspNet.Where(n => !ofAspNet[n].Any(f => rules.Any(r => KnownLibraries.Has(r, f)))).Select(n => $"{n} is in {string.Join(", ", ofAspNet[n])}"));
    }

    [Fact]
    public void A_library_that_one_rule_knows_is_no_concern_of_another()
    {
        RuleDescriptor caches = new MemoryCacheWithoutLimitRule().Descriptor;
        RuleDescriptor exceptions = new ExceptionInFlightRule().Descriptor;

        Assert.True(KnownLibraries.Has(caches, "microsoft.extensions.caching.memory.dll"));
        Assert.False(KnownLibraries.Has(exceptions, "Microsoft.Extensions.Caching.Memory.dll"));
        Assert.False(KnownLibraries.Has(caches, "System.CommandLine.dll"));
        Assert.True(KnownLibraries.Has(exceptions, "System.Private.CoreLib.dll"));
    }

    // The installed framework next to the one that runs the tests, in shared/<framework>/<version>.
    private static Dictionary<string, List<string>> TypesOf(string framework)
    {
        string shared = Path.GetFullPath(Path.Combine(Path.GetDirectoryName(typeof(object).Assembly.Location)!, "..", ".."));
        Dictionary<string, List<string>> files = new(StringComparer.Ordinal);
        foreach (string path in Directory.EnumerateFiles(Directory.EnumerateDirectories(Path.Combine(shared, framework), $"{Environment.Version.Major}.*").First(), "*.dll"))
        {
            using var image = new PEReader(File.OpenRead(path));
            if (!image.HasMetadata)
            {
                continue;
            }

            MetadataReader reader = image.GetMetadataReader();
            foreach (TypeDefinitionHandle handle in reader.TypeDefinitions)
            {
                string name = NameOf(reader, handle);
                if (!files.TryGetValue(name, out List<string>? of))
                {
                    files.Add(name, of = []);
                }

                of.Add(Path.GetFileName(path));
            }
        }

        return files;
    }

    // As the engine writes it: without the number of its type parameters.
    private static string NameOf(MetadataReader reader, TypeDefinitionHandle handle)
    {
        TypeDefinition type = reader.GetTypeDefinition(handle);
        string name = reader.GetString(type.Name).Split('`')[0];
        return !type.GetDeclaringType().IsNil ? $"{NameOf(reader, type.GetDeclaringType())}+{name}"
            : type.Namespace.IsNil ? name
            : $"{reader.GetString(type.Namespace)}.{name}";
    }

    private static List<string> StringsOf(string path)
    {
        using var image = new PEReader(File.OpenRead(path));
        MetadataReader reader = image.GetMetadataReader();
        List<string> strings = [];
        for (UserStringHandle handle = MetadataTokens.UserStringHandle(1); !handle.IsNil; handle = reader.GetNextHandle(handle))
        {
            strings.Add(reader.GetUserString(handle));
        }

        return strings;
    }

    [GeneratedRegex(@"\b(?:System|Microsoft|Interop)(?:[.+]\w+)+")]
    private static partial Regex TypeName();
}
