// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Collections.Immutable;
using System.Reflection;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using System.Reflection.PortableExecutable;
using System.Runtime.InteropServices;
using DumpMiner.Analysis;
using ILVerify;

namespace DumpMiner.Tests.Analysis;

/// <summary>What the runtime does with what ILVerify reports, and the PE file ILVerify reads a dump's method from.</summary>
public sealed class ILVerificationTests
{
    [Theory]
    [InlineData(VerifierError.StackUnderflow, null, ILProblemEffect.Rejected, "System.InvalidProgramException")]
    [InlineData(VerifierError.BadJumpTarget, null, ILProblemEffect.Rejected, "System.InvalidProgramException")]
    [InlineData(VerifierError.LeaveOutOfFinally, null, ILProblemEffect.Rejected, "System.InvalidProgramException")]
    [InlineData(VerifierError.ExpectedMethodToken, null, ILProblemEffect.Rejected, "System.BadImageFormatException")]
    [InlineData(VerifierError.TokenResolve, "0x01000009", ILProblemEffect.Unresolved, "System.TypeLoadException")]
    [InlineData(VerifierError.TokenResolve, "0x04000009", ILProblemEffect.Unresolved, "System.MissingFieldException")]
    [InlineData(VerifierError.TokenResolve, "0x2b000009", ILProblemEffect.Unresolved, "System.MissingMethodException")]
    [InlineData(VerifierError.TokenResolve, "0x0a000009", ILProblemEffect.Unresolved, null)]
    [InlineData(VerifierError.MethodAccess, null, ILProblemEffect.Throws, "System.MethodAccessException")]
    [InlineData(VerifierError.StackUnexpected, null, ILProblemEffect.TypeUnsafe, null)]
    [InlineData(VerifierError.InitLocals, null, ILProblemEffect.Unverifiable, null)]
    [InlineData(VerifierError.UnmanagedPointer, null, ILProblemEffect.Unverifiable, null)]
    public void Each_problem_is_classed_by_what_the_runtime_does_with_it(VerifierError code, string? token, ILProblemEffect effect, string? exception)
    {
        Assert.Equal((effect, exception), ILVerification.EffectOf(code, token));
    }

    [Theory]
    [InlineData("address of Char", "Native Int", true)]
    [InlineData("Native Int", "Int32", true)]
    [InlineData("address of Byte", "Long", true)]
    [InlineData("Nullobjref 'NullReference'", "address of Int32", true)]
    [InlineData("Int32", "ref 'string'", false)]
    [InlineData("Int32", "ref 'object'", false)]
    [InlineData("Double", "Native Int", false)]
    [InlineData("value 'System.Guid'", "address of Guid", false)]
    [InlineData("Nullobjref 'NullReference'", "ref 'string'", false)]
    [InlineData("Int32", "Long", false)]
    [InlineData(null, "Native Int", false)]
    public void Only_mismatches_between_addresses_and_numbers_count_as_unsafe_code_rather_than_type_unsafe(string? found, string? expected, bool unsafeCode)
    {
        Assert.Equal(unsafeCode, ILVerification.PointerConversion(found, expected));
    }

    [Fact]
    public void ILVerify_reads_the_dump_body_of_a_method_from_the_PE_file_made_for_it()
    {
        (byte[] metadata, MethodDefinitionHandle method) = Module();
        using MetadataReaderProvider provider = MetadataReaderProvider.FromMetadataImage(ImmutableArray.Create(metadata));
        MetadataReader reader = provider.GetMetadataReader();

        // A tiny header for 3 bytes: pop with nothing on the stack, ldc.i4.1, ret.
        VerificationResult underflow = Assert.Single(Verify(SyntheticImage.Build(metadata, reader, method, [0x0E, 0x26, 0x17, 0x2A]), method));
        Assert.Equal((VerifierError.StackUnderflow, (object)0), (underflow.Code, underflow.ErrorArguments.Single(a => a.Name == "Offset").Value));

        // ldc.i4.1, ret: what the method's signature asks for.
        Assert.Empty(Verify(SyntheticImage.Build(metadata, reader, method, [0x0A, 0x17, 0x2A]), method));
    }

    private static VerificationResult[] Verify(byte[] image, MethodDefinitionHandle method)
    {
        using var target = new PEReader(ImmutableCollectionsMarshal.AsImmutableArray(image));
        using var core = new PEReader(File.OpenRead(typeof(object).Assembly.Location));
        var verifier = new Verifier(new Resolver(target, core), new VerifierOptions { SanityChecks = true });
        verifier.SetSystemModuleName(new AssemblyNameInfo("System.Private.CoreLib"));
        return [.. verifier.Verify(target, method)];
    }

    // An assembly "Probe" of one class N.C with one method, static int32 M(), whose body the test gives.
    private static (byte[] Metadata, MethodDefinitionHandle Method) Module()
    {
        var builder = new MetadataBuilder();
        builder.AddModule(0, builder.GetOrAddString("Probe.dll"), builder.GetOrAddGuid(Guid.Empty), default, default);
        builder.AddAssembly(builder.GetOrAddString("Probe"), new Version(1, 0, 0, 0), default, default, 0, AssemblyHashAlgorithm.None);
        AssemblyReferenceHandle core = builder.AddAssemblyReference(
            builder.GetOrAddString("System.Private.CoreLib"), typeof(object).Assembly.GetName().Version!, default, default, 0, default);
        TypeReferenceHandle objectType = builder.AddTypeReference(core, builder.GetOrAddString("System"), builder.GetOrAddString("Object"));
        var signature = new BlobBuilder();
        new BlobEncoder(signature).MethodSignature().Parameters(0, r => r.Type().Int32(), _ => { });
        MethodDefinitionHandle method = builder.AddMethodDefinition(
            MethodAttributes.Public | MethodAttributes.Static | MethodAttributes.HideBySig, MethodImplAttributes.IL,
            builder.GetOrAddString("M"), builder.GetOrAddBlob(signature), bodyOffset: 0, MetadataTokens.ParameterHandle(1));
        builder.AddTypeDefinition(default, default, builder.GetOrAddString("<Module>"), default, MetadataTokens.FieldDefinitionHandle(1), method);
        builder.AddTypeDefinition(
            TypeAttributes.Public | TypeAttributes.Abstract | TypeAttributes.Sealed, builder.GetOrAddString("N"), builder.GetOrAddString("C"), objectType,
            MetadataTokens.FieldDefinitionHandle(1), method);
        var image = new BlobBuilder();
        new MetadataRootBuilder(builder).Serialize(image, 0, 0);
        return (image.ToArray(), method);
    }

    private sealed class Resolver(PEReader target, PEReader core) : IResolver
    {
        public PEReader? ResolveAssembly(AssemblyNameInfo name) => name.Name switch
        {
            "Probe" => target,
            "System.Private.CoreLib" => core,
            _ => null,
        };

        public PEReader? ResolveModule(AssemblyNameInfo referencingAssembly, string fileName) => null;
    }
}
