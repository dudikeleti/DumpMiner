// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Globalization;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using System.Reflection.PortableExecutable;
using DumpMiner.Analysis;
using Microsoft.Diagnostics.Runtime;

namespace DumpMiner.Tests.Corpus;

/// <summary>A method reference must lead back to the method it names, in the same dump and in the module's metadata.</summary>
public sealed class MethodRefTests
{
    private const int MethodDefTable = 0x06;

    public static TheoryData<string> Cases => CorpusCase.Ids();

    [Theory]
    [MemberData(nameof(Cases))]
    public void The_method_of_every_managed_frame_resolves_back_to_itself(string id)
    {
        var corpusCase = CorpusCase.Load(id);
        using OpenDump dump = corpusCase.Open();

        List<ClrMethod> methods = [.. dump.Runtime.Threads
            .SelectMany(static t => t.EnumerateStackTrace().Take(ClrMapping.MaxFrames))
            .Select(static f => f.Method)
            .OfType<ClrMethod>()
            .DistinctBy(static m => m.MethodDesc)];
        Assert.NotEmpty(methods);
        Dictionary<ulong, MetadataReaderProvider> metadataOf = [];

        Assert.All(methods, method =>
        {
            MethodRef reference = ClrMapping.Method(method);

            Assert.Equal(ClrMapping.MethodName(method), reference.Name);
            Assert.Equal(ClrMapping.FileName(method.Type.Module.Name), reference.Module);
            // The signature is the runtime's own text, which writes a generic type as Name`1[[...]] where the name has Name<...>.
            Assert.Contains($".{method.Name}(", reference.Signature, StringComparison.Ordinal);

            Assert.NotNull(reference.MethodDesc);
            ClrMethod? resolved = dump.Runtime.GetMethodByHandle(ulong.Parse(reference.MethodDesc.AsSpan(2), NumberStyles.HexNumber, CultureInfo.InvariantCulture));
            Assert.NotNull(resolved);
            Assert.Equal(reference, ClrMapping.Method(resolved));

            if ((method.MetadataToken & 0xFFFFFF) == 0)
            {
                // The runtime made the method, as it makes IL stubs for calls between managed and native code
                // (ILStubClass.IL_STUB_PInvoke): it has no row in its module's metadata.
                Assert.Null(reference.MetadataToken);
                return;
            }

            Assert.NotNull(reference.MetadataToken);
            int token = int.Parse(reference.MetadataToken.AsSpan(2), NumberStyles.HexNumber, CultureInfo.InvariantCulture);
            Assert.Equal(MethodDefTable, token >>> 24);
            ClrModule module = method.Type.Module;
            if (module.IsDynamic)
            {
                // A module made by Reflection.Emit has no file, and its metadata is not where a module file's would be.
                return;
            }

            if (!metadataOf.TryGetValue(module.Address, out MetadataReaderProvider? provider))
            {
                metadataOf[module.Address] = provider = ReadMetadata(dump, module);
            }

            MetadataReader metadata = provider.GetMetadataReader();
            MethodDefinition definition = metadata.GetMethodDefinition(MetadataTokens.MethodDefinitionHandle(token & 0xFFFFFF));
            // An explicit interface implementation is defined as Interface.Method, which ClrMD names Method.
            string name = DefinitionName(method.Name!);
            string defined = metadata.GetString(definition.Name);
            Assert.True(defined == name || defined.EndsWith($".{name}", StringComparison.Ordinal), $"{defined} is not {name}");
        });

        foreach (MetadataReaderProvider provider in metadataOf.Values)
        {
            provider.Dispose();
        }
    }

    // The runtime names an instantiation of a generic method with its type arguments: M[[System.Char, System.Private.CoreLib]].
    private static string DefinitionName(string name) => name.IndexOf("[[", StringComparison.Ordinal) is var i and >= 0 ? name[..i] : name;

    // ClrModule.MetadataReader is internal in ClrMD 4.2, so the test reads the module's metadata from the dump, or from
    // the module's file when the dump holds no image memory, as a Windows heap dump does not.
    private static MetadataReaderProvider ReadMetadata(OpenDump dump, ClrModule module)
    {
        byte[] image = new byte[module.MetadataLength];
        if (image.Length > 0 && dump.Runtime.DataTarget.DataReader.Read(module.MetadataAddress, image) == image.Length)
        {
            return MetadataReaderProvider.FromMetadataImage([.. image]);
        }

        Assert.True(File.Exists(module.Name), $"Neither the dump nor this machine holds the metadata of {module.Name}.");
        using var pe = new PEReader(File.OpenRead(module.Name!));
        return MetadataReaderProvider.FromMetadataImage(pe.GetMetadata().GetContent());
    }
}
