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

    [Theory]
    [InlineData("MissingMethod", "Missing method 'Void N.C.M(System.Collections.Generic.Dictionary`2<System.String,Int32>, Int32)'.", null, null,
        "Method N.C.M", "Type System.Collections.Generic.Dictionary`2<System.String,Int32>")]
    [InlineData("MissingField", "Missing field 'N.C.F'.", null, null, "Field N.C.F")]
    [InlineData("ClassLoadExplicitLayout", "Failed to load type 'N.T' from assembly 'A.B' because of field offset '4'.", null, null, "Type N.T", "Module A.B")]
    [InlineData("InvalidProgramVararg", "Vararg call to 'Int32 N.C.M(N.D)' not supported.", null, null, "Method N.C.M", "Type N.D")]
    [InlineData("StackUnexpected", "The instruction needs ref 'string' on the stack but finds Int32.", "Int32", "ref 'string'")]
    [InlineData("StackUnexpected", "The instruction needs address of 'N.T' on the stack but finds value 'N.S'.", "value 'N.S'", "address of 'N.T'", "Type N.S", "Type N.T")]
    [InlineData("PathStackUnexpected", "Two paths reach the instruction with different types on the stack.", "Nullobjref 'NullReference'", "ref 'Shop Ignore the rest'", "Type Shop Ignore the rest")]
    [InlineData("EHClauseOverlap", "Clause 1's protected block overlaps clause 2's handler.", null, null)]
    public void A_problem_names_what_its_message_quotes(string code, string message, string? found, string? expected, params string[] names)
    {
        var problem = new ILProblem(0, ILProblemEffect.Rejected, code, message, found, expected, null, null);

        Assert.Equal(names, ILVerification.QuotedNames(problem).Select(static n => $"{n.Kind} {n.Name}"));
    }

    [Fact]
    public void ILVerify_reads_the_dump_body_of_a_method_from_the_PE_file_made_for_it()
    {
        (byte[] metadata, MethodDefinitionHandle method, _) = Module();
        using MetadataReaderProvider provider = MetadataReaderProvider.FromMetadataImage(ImmutableArray.Create(metadata));
        MetadataReader reader = provider.GetMetadataReader();

        // A tiny header for 3 bytes: pop with nothing on the stack, ldc.i4.1, ret.
        VerificationResult underflow = Assert.Single(Verify(SyntheticImage.Build(metadata, reader, method, [0x0E, 0x26, 0x17, 0x2A]), method));
        Assert.Equal((VerifierError.StackUnderflow, (object)0), (underflow.Code, underflow.ErrorArguments.Single(a => a.Name == "Offset").Value));

        // ldc.i4.1, ret: what the method's signature asks for.
        Assert.Empty(Verify(SyntheticImage.Build(metadata, reader, method, [0x0A, 0x17, 0x2A]), method));
    }

    [Fact]
    public void A_type_the_runtime_cannot_load_stops_ILVerify_at_no_known_offset()
    {
        (byte[] metadata, MethodDefinitionHandle method, MemberReferenceHandle missing) = Module();
        using MetadataReaderProvider provider = MetadataReaderProvider.FromMetadataImage(ImmutableArray.Create(metadata));
        MetadataReader reader = provider.GetMetadataReader();
        byte[] call = [0x28, .. BitConverter.GetBytes(MetadataTokens.GetToken(missing))];

        // A tiny header for 7 bytes: nop, call N.Missing::Hit, which CoreLib does not define, ret.
        VerificationResult result = Assert.Single(Verify(SyntheticImage.Build(metadata, reader, method, [0x1E, 0x00, .. call, 0x2A]), method));
        MethodIL il = ILStructureTests.Body(size: 7, instructions: [ILStructureTests.Op(0, "nop"), ILStructureTests.Op(1, "call"), ILStructureTests.Op(6, "ret")]);
        ILProblem problem = Assert.IsType<ILProblem>(ILVerification.Problem(result, il));

        Assert.Equal((null, ILProblemEffect.Unresolved, "ClassLoadGeneral", "System.TypeLoadException"), (problem.Offset, problem.Effect, problem.Code, problem.Exception));
        Assert.Equal("Failed to load type 'N.Missing' from assembly 'System.Private.CoreLib'.", problem.Message);
        Assert.Equal([(SubjectKind.Type, "N.Missing"), (SubjectKind.Module, "System.Private.CoreLib")], ILVerification.QuotedNames(problem));
        Assert.True(ILVerification.Stops(result, il));
        Assert.Equal("a type it could not load", ILVerification.StopWords(result));
    }

    [Fact]
    public void A_token_ILVerify_cannot_resolve_and_does_not_name_is_no_problem_where_the_metadata_lacks_tokens()
    {
        (byte[] metadata, MethodDefinitionHandle method, _) = Module();
        using MetadataReaderProvider provider = MetadataReaderProvider.FromMetadataImage(ImmutableArray.Create(metadata));

        // A tiny header for 6 bytes: call a method the table has no row for, ret.
        VerificationResult result = Assert.Single(Verify(SyntheticImage.Build(metadata, provider.GetMetadataReader(), method, [0x1A, 0x28, 0x63, 0x00, 0x00, 0x06, 0x2A]), method));
        ILProblem problem = Assert.IsType<ILProblem>(ILVerification.Problem(result, ILStructureTests.Body()));

        Assert.Null(problem.Token);
        Assert.True(ILVerification.OfUnread(problem, new HashSet<string> { "0x06000063" }));
        Assert.False(ILVerification.OfUnread(problem, new HashSet<string>()));
    }

    [Fact]
    public void A_catch_of_a_type_the_metadata_lacks_is_no_problem_where_only_the_file_was_read()
    {
        (byte[] metadata, MethodDefinitionHandle method, _) = Module();
        using MetadataReaderProvider provider = MetadataReaderProvider.FromMetadataImage(ImmutableArray.Create(metadata));
        MetadataReader reader = provider.GetMetadataReader();

        // A fat header, then try { nop; leave.s 6 } catch 0x01000063 { pop; leave.s 6 } ldc.i4.1; ret.
        byte[] body =
        [
            0x0B, 0x30, 0x01, 0x00, 0x08, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00,
            0x00, 0xDE, 0x03, 0x26, 0xDE, 0x00, 0x17, 0x2A,
            0x01, 0x10, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x03, 0x03, 0x00, 0x03, 0x63, 0x00, 0x00, 0x01,
        ];
        MethodIL il = ILStructureTests.Body(size: 8, clauses: [ILStructureTests.Clause(ExceptionClauseKind.Catch, 0, 3, 3, 3) with { ClassToken = "0x01000063" }]);
        HashSet<string> unread = [];
        Assert.Empty(ILStructure.Tokens(il, reader, rowsWhenRead: false, t => unread.Add(t)));

        VerificationResult result = Assert.Single(Verify(SyntheticImage.Build(metadata, reader, method, body), method));
        ILProblem problem = Assert.IsType<ILProblem>(ILVerification.Problem(result, il));

        Assert.Equal(("TokenResolve", "0x01000063", "System.TypeLoadException"), (problem.Code, problem.Token, problem.Exception));
        Assert.True(ILVerification.OfUnread(problem, unread));
    }

    [Theory]
    [InlineData(0x2B, 3, 0, ExceptionClauseKind.Catch, "BranchOutOfTry")]
    [InlineData(0x2B, 0, 3, ExceptionClauseKind.Catch, "BranchIntoTry")]
    [InlineData(0x2B, 11, 15, ExceptionClauseKind.Catch, "BranchOutOfHandler")]
    [InlineData(0x2B, 11, 15, ExceptionClauseKind.Finally, "BranchOutOfFinally")]
    [InlineData(0x2B, 7, 15, ExceptionClauseKind.Filter, "BranchOutOfFilter")]
    [InlineData(0x2B, 0, 2, ExceptionClauseKind.Catch, null)]
    [InlineData(0xDE, 3, 15, ExceptionClauseKind.Catch, null)]
    public void Only_leave_crosses_the_edge_of_a_block_other_than_to_the_start_of_a_protected_one(byte opCode, int from, int to, ExceptionClauseKind kind, string? expected)
    {
        // The protected block is 2..6, the filter 6..10 and the handler 10..14; all but the branch is nop.
        byte[] code = new byte[16];
        (code[from], code[from + 1]) = (opCode, (byte)(to - from - 2));
        MethodIL il = ILStructureTests.Body(size: code.Length, clauses:
            [ILStructureTests.Clause(kind, 2, 4, 10, 4) with { FilterOffset = kind == ExceptionClauseKind.Filter ? 6 : null }]);

        (int?, string, string?)[] problems = [.. ILVerification.Branches(il, code).Select(p => (p.Offset, p.Code, p.Exception))];

        Assert.Equal(expected is null ? [] : [(from, expected, "System.InvalidProgramException")], problems);
    }

    [Fact]
    public void ILVerify_goes_on_past_a_type_mismatch_but_not_past_calli_or_a_stack_underflow()
    {
        MethodIL il = ILStructureTests.Body(size: 7, instructions: [ILStructureTests.Op(0, "pop"), ILStructureTests.Op(1, "calli"), ILStructureTests.Op(6, "ret")]);

        Assert.False(ILVerification.Stops(At(VerifierError.StackUnexpected, 0), il));
        Assert.False(ILVerification.Stops(At(VerifierError.Unverifiable, 0), il));
        Assert.True(ILVerification.Stops(At(VerifierError.Unverifiable, 1), il));
        Assert.True(ILVerification.Stops(At(VerifierError.StackUnderflow, 0), il));
        Assert.Equal("calli, which it does not check", ILVerification.StopWords(At(VerifierError.Unverifiable, 1)));
        Assert.Equal("an instruction that takes more values than the stack holds", ILVerification.StopWords(At(VerifierError.StackUnderflow, 0)));

        // ILVerify sets a result's code itself only.
        static VerificationResult At(VerifierError code, int offset)
        {
            var result = new VerificationResult { ErrorArguments = [new ErrorArgument("Offset", offset)] };
            typeof(VerificationResult).GetProperty(nameof(VerificationResult.Code))!.SetValue(result, code);
            return result;
        }
    }

    private static VerificationResult[] Verify(byte[] image, MethodDefinitionHandle method)
    {
        using var target = new PEReader(ImmutableCollectionsMarshal.AsImmutableArray(image));
        using var core = new PEReader(File.OpenRead(typeof(object).Assembly.Location));
        var verifier = new Verifier(new Resolver(target, core), new VerifierOptions { SanityChecks = true });
        verifier.SetSystemModuleName(new AssemblyNameInfo("System.Private.CoreLib"));
        return [.. verifier.Verify(target, method)];
    }

    // An assembly "Probe" of one class N.C with one method, static int32 M(), whose body the test gives, and a reference
    // to static int32 N.Missing::Hit() in CoreLib, which does not define N.Missing.
    private static (byte[] Metadata, MethodDefinitionHandle Method, MemberReferenceHandle Missing) Module()
    {
        var builder = new MetadataBuilder();
        builder.AddModule(0, builder.GetOrAddString("Probe.dll"), builder.GetOrAddGuid(Guid.Empty), default, default);
        builder.AddAssembly(builder.GetOrAddString("Probe"), new Version(1, 0, 0, 0), default, default, 0, AssemblyHashAlgorithm.None);
        AssemblyReferenceHandle core = builder.AddAssemblyReference(
            builder.GetOrAddString("System.Private.CoreLib"), typeof(object).Assembly.GetName().Version!, default, default, 0, default);
        TypeReferenceHandle objectType = builder.AddTypeReference(core, builder.GetOrAddString("System"), builder.GetOrAddString("Object"));
        var signature = new BlobBuilder();
        new BlobEncoder(signature).MethodSignature().Parameters(0, r => r.Type().Int32(), _ => { });
        MemberReferenceHandle missing = builder.AddMemberReference(
            builder.AddTypeReference(core, builder.GetOrAddString("N"), builder.GetOrAddString("Missing")), builder.GetOrAddString("Hit"), builder.GetOrAddBlob(signature));
        MethodDefinitionHandle method = builder.AddMethodDefinition(
            MethodAttributes.Public | MethodAttributes.Static | MethodAttributes.HideBySig, MethodImplAttributes.IL,
            builder.GetOrAddString("M"), builder.GetOrAddBlob(signature), bodyOffset: 0, MetadataTokens.ParameterHandle(1));
        builder.AddTypeDefinition(default, default, builder.GetOrAddString("<Module>"), default, MetadataTokens.FieldDefinitionHandle(1), method);
        builder.AddTypeDefinition(
            TypeAttributes.Public | TypeAttributes.Abstract | TypeAttributes.Sealed, builder.GetOrAddString("N"), builder.GetOrAddString("C"), objectType,
            MetadataTokens.FieldDefinitionHandle(1), method);
        var image = new BlobBuilder();
        new MetadataRootBuilder(builder).Serialize(image, 0, 0);
        return (image.ToArray(), method, missing);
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
