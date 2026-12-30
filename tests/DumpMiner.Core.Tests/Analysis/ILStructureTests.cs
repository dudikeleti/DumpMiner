// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Collections.Immutable;
using System.Reflection;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using DumpMiner.Analysis;
using DumpMiner.Modules;

namespace DumpMiner.Tests.Analysis;

/// <summary>The checks of a method body that ILVerify does not make: header, local signature, token ranges and clauses.</summary>
public sealed class ILStructureTests : IDisposable
{
    private readonly MetadataReaderProvider _provider;
    private readonly MetadataReader _metadata;

    public ILStructureTests()
    {
        var builder = new MetadataBuilder();
        builder.AddModule(0, builder.GetOrAddString("Probe.dll"), builder.GetOrAddGuid(Guid.Empty), default, default);
        AssemblyReferenceHandle core = builder.AddAssemblyReference(builder.GetOrAddString("System.Runtime"), new Version(11, 0, 0, 0), default, default, 0, default);
        TypeReferenceHandle text = builder.AddTypeReference(core, builder.GetOrAddString("System"), builder.GetOrAddString("String"));
        var getter = new BlobBuilder();
        new BlobEncoder(getter).MethodSignature(isInstanceMethod: true).Parameters(0, r => r.Type().Int32(), _ => { });
        builder.AddMemberReference(text, builder.GetOrAddString("get_Length"), builder.GetOrAddBlob(getter));

        // StandAloneSig 1: one int32 local. 2: a method signature, not a local one. 3: two locals but only one written.
        // 4: no locals, as Reflection.Emit writes for a method without any.
        builder.AddStandaloneSignature(builder.GetOrAddBlob(new byte[] { 0x07, 0x01, 0x08 }));
        builder.AddStandaloneSignature(builder.GetOrAddBlob(new byte[] { 0x00, 0x00, 0x01 }));
        builder.AddStandaloneSignature(builder.GetOrAddBlob(new byte[] { 0x07, 0x02, 0x08 }));
        builder.AddStandaloneSignature(builder.GetOrAddBlob(new byte[] { 0x07, 0x00 }));
        builder.GetOrAddUserString("probe");

        var image = new BlobBuilder();
        new MetadataRootBuilder(builder).Serialize(image, 0, 0);
        _provider = MetadataReaderProvider.FromMetadataImage(ImmutableArray.Create(image.ToArray()));
        _metadata = _provider.GetMetadataReader();
    }

    public void Dispose() => _provider.Dispose();

    [Fact]
    public void A_tiny_header_and_a_whole_fat_header_have_no_problem()
    {
        Assert.Empty(ILStructure.Header([0x0A, 0x17, 0x2A]));
        Assert.Empty(ILStructure.Header([0x03, 0x30, 0x08, 0x00, 0x02, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x17, 0x2A]));
    }

    [Theory]
    [InlineData(new byte[0], "empty")]
    [InlineData(new byte[] { 0x01, 0x2A }, "first two bits are 1")]
    [InlineData(new byte[] { 0x03, 0x30, 0x08, 0x00 }, "needs 12 bytes, but the body has 4")]
    [InlineData(new byte[] { 0x03, 0x20, 0x08, 0x00, 0x02, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x17, 0x2A }, "says it is 8 bytes long")]
    [InlineData(new byte[] { 0x03, 0x30, 0x08, 0x00, 0x09, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x17, 0x2A }, "the code is 9 bytes, but the body holds 2")]
    public void A_header_the_runtime_cannot_read_is_a_bad_image(byte[] body, string why)
    {
        ILProblem problem = Assert.Single(ILStructure.Header(body));

        Assert.Equal(("BodyHeader", ILProblemEffect.Rejected, "System.BadImageFormatException"), (problem.Code, problem.Effect, problem.Exception));
        Assert.Contains(why, problem.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void A_local_signature_that_decodes_has_no_problem()
    {
        Assert.Empty(Locals("0x11000001"));
        Assert.Empty(Locals(null));

        // ECMA-335 asks for at least one local; the runtime compiles none, as the methods Reflection.Emit writes.
        Assert.Empty(Locals("0x11000004"));
    }

    [Theory]
    [InlineData("0x01000001", "is not of the StandAloneSig table")]
    [InlineData("0x11000000", "past the end of the StandAloneSig table, which has 4 rows")]
    [InlineData("0x11000077", "past the end of the StandAloneSig table, which has 4 rows")]
    [InlineData("0x11000002", "does not start with 0x07")]
    [InlineData("0x11000003", "does not decode")]
    public void A_local_signature_the_runtime_cannot_read_is_a_bad_image(string token, string why)
    {
        ILProblem problem = Assert.Single(Locals(token));

        Assert.Equal(("LocalSignature", ILProblemEffect.Rejected, "System.BadImageFormatException", token), (problem.Code, problem.Effect, problem.Exception, problem.Token));
        Assert.Null(problem.Offset);
        Assert.Contains(why, problem.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Tokens_in_range_have_no_problem()
    {
        MethodIL il = Body(instructions: [new(0, "ldstr", null, "0x70000001", "7201000070"), new(5, "callvirt", null, "0x0a000001", "6f0100000a"), new(10, "ret", null, null, "2a")]);

        Assert.Empty(ILStructure.Tokens(il, _metadata, rowsWhenRead: true, _ => Assert.Fail("No token is unread.")));
    }

    [Fact]
    public void A_token_past_its_table_or_of_no_table_is_a_bad_image_where_the_metadata_has_every_row()
    {
        MethodIL il = Body(instructions:
        [
            new(0, "call", null, "0x0a000002", "280200000a"),
            new(5, "call", null, "0x0a000000", "280000000a"),
            new(10, "ldstr", null, "0x70ffffff", "72ffffff70"),
            new(15, "call", null, "0x05000001", "2801000005"),
        ]);

        ILProblem[] problems = [.. ILStructure.Tokens(il, _metadata, rowsWhenRead: true, _ => Assert.Fail("Every row was read."))];

        Assert.Equal(
            [(0, "TokenRange", "0x0a000002"), (5, "TokenRange", "0x0a000000"), (10, "TokenRange", "0x70ffffff"), (15, "TokenTable", "0x05000001")],
            problems.Select(p => (p.Offset!.Value, p.Code, p.Token!)));
        Assert.All(problems, p => Assert.Equal("System.BadImageFormatException", p.Exception));
        Assert.Contains("past the end of the user strings", problems[2].Message, StringComparison.Ordinal);
    }

    [Fact]
    public void A_token_past_the_file_metadata_is_unread_rather_than_bad_where_the_runtime_metadata_was_not_read()
    {
        MethodIL il = Body(instructions: [new(0, "call", null, "0x0a000002", "280200000a"), new(5, "ldstr", null, "0x70ffffff", "72ffffff70")], locals: "0x11000077");
        List<string> unread = [];

        Assert.Empty(ILStructure.Locals(il, _metadata, rowsWhenRead: false, unread.Add));
        Assert.Empty(ILStructure.Tokens(il, _metadata, rowsWhenRead: false, unread.Add));
        Assert.Equal(["0x11000077", "0x0a000002", "0x70ffffff"], unread);
    }

    [Fact]
    public void A_catch_of_a_type_past_the_file_metadata_is_unread_where_the_runtime_metadata_was_not_read()
    {
        // The module has one TypeRef and no TypeDef or TypeSpec; a MethodDef is no type to catch, whatever the tables hold.
        string?[] types = ["0x01000001", "0x01000002", "0x02000003", "0x1b000001", "0x06000009", "0x00000000", null];
        MethodIL il = Body(clauses: [.. types.Select(static type => Clause(ExceptionClauseKind.Catch, 0, 2, 2, 2) with { ClassToken = type })]);
        List<string> unread = [];

        Assert.Empty(ILStructure.Tokens(il, _metadata, rowsWhenRead: false, unread.Add));
        Assert.Equal(["0x01000002", "0x02000003", "0x1b000001"], unread);
        Assert.Empty(ILStructure.Tokens(il, _metadata, rowsWhenRead: true, _ => Assert.Fail("Every row was read.")));
    }

    [Fact]
    public void Clauses_that_nest_share_a_protected_block_or_lie_apart_have_no_problem()
    {
        // 0..8 try { 2..4 try {} catch 4..6 {} } catch 8..10, then a second catch of the same outer try at 10..12.
        MethodIL il = Body(size: 14, clauses:
        [
            Clause(ExceptionClauseKind.Catch, 2, 2, 4, 2),
            Clause(ExceptionClauseKind.Catch, 0, 8, 8, 2),
            Clause(ExceptionClauseKind.Catch, 0, 8, 10, 2),
        ]);

        Assert.Empty(ILStructure.Clauses(il));
    }

    [Fact]
    public void A_clause_of_a_kind_the_runtime_does_not_know_is_rejected()
    {
        ILProblem problem = Assert.Single(ILStructure.Clauses(Body(size: 4, clauses: [Clause(ExceptionClauseKind.Unknown, 0, 2, 2, 2) with { Flags = 8 }])));

        Assert.Equal(("EHClauseKind", ILProblemEffect.Rejected, "System.InvalidProgramException"), (problem.Code, problem.Effect, problem.Exception));
        Assert.Contains("0x8", problem.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("0x00000000")]
    public void A_catch_of_no_type_is_rejected(string? classToken)
    {
        ILProblem problem = Assert.Single(ILStructure.Clauses(Body(size: 4, clauses: [Clause(ExceptionClauseKind.Catch, 0, 2, 2, 2) with { ClassToken = classToken }])));

        Assert.Equal(("EHClauseCatchType", 2), (problem.Code, problem.Offset!.Value));
    }

    [Fact]
    public void An_empty_handler_is_rejected()
    {
        ILProblem problem = Assert.Single(ILStructure.Clauses(Body(size: 4, clauses: [Clause(ExceptionClauseKind.Finally, 0, 2, 2, 0)])));

        Assert.Equal("EHClauseEmpty", problem.Code);
        Assert.Contains("handler is empty", problem.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void A_block_that_starts_or_ends_inside_an_instruction_is_rejected()
    {
        MethodIL il = Body(size: 8, instructions: [Op(0, "nop"), Op(1, "ldc.i4.1"), Op(2, "ldc.i4", 5), Op(7, "ret")], clauses: [Clause(ExceptionClauseKind.Finally, 0, 3, 3, 4)]);

        ILProblem[] problems = [.. ILStructure.Clauses(il)];

        Assert.Equal([("EHClauseBoundary", 0), ("EHClauseBoundary", 3)], problems.Select(p => (p.Code, p.Offset!.Value)));
        Assert.Contains("protected block ends inside an instruction", problems[0].Message, StringComparison.Ordinal);
        Assert.Contains("handler starts inside an instruction", problems[1].Message, StringComparison.Ordinal);
    }

    [Fact]
    public void A_protected_block_that_overlaps_its_own_handler_is_rejected()
    {
        ILProblem problem = Assert.Single(ILStructure.Clauses(Body(size: 8, clauses: [Clause(ExceptionClauseKind.Finally, 0, 4, 2, 4)])));

        Assert.Equal("EHClauseOverlap", problem.Code);
        Assert.Contains("overlaps its own handler", problem.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Clauses_whose_blocks_cross_without_one_holding_the_other_are_rejected()
    {
        ILProblem problem = Assert.Single(ILStructure.Clauses(Body(size: 12, clauses:
        [
            Clause(ExceptionClauseKind.Finally, 0, 4, 8, 2),
            Clause(ExceptionClauseKind.Finally, 2, 4, 10, 2),
        ])));

        Assert.Equal("EHClauseOverlap", problem.Code);
        Assert.Contains("without one holding the other", problem.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void A_finally_that_shares_a_protected_block_with_a_catch_is_rejected()
    {
        ILProblem problem = Assert.Single(ILStructure.Clauses(Body(size: 8, clauses:
        [
            Clause(ExceptionClauseKind.Catch, 0, 4, 4, 2),
            Clause(ExceptionClauseKind.Finally, 0, 4, 6, 2),
        ])));

        Assert.Equal("EHClauseOverlap", problem.Code);
        Assert.Contains("only catches and filters may share", problem.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void An_inner_clause_listed_after_the_clause_it_is_nested_in_is_rejected()
    {
        ILProblem problem = Assert.Single(ILStructure.Clauses(Body(size: 14, clauses:
        [
            Clause(ExceptionClauseKind.Catch, 0, 8, 8, 2),
            Clause(ExceptionClauseKind.Catch, 2, 2, 4, 2),
        ])));

        Assert.Equal(("EHClauseOrder", 2), (problem.Code, problem.Offset!.Value));
        Assert.Contains("Clause 2 is nested in the protected block of clause 1", problem.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void A_clause_whose_handler_lies_in_another_clause_while_its_protected_block_does_not_is_rejected()
    {
        // Clause 1 protects 0..2 but its handler 6..8 is inside clause 2's protected block 4..10.
        ILProblem problem = Assert.Single(ILStructure.Clauses(Body(size: 14, clauses:
        [
            Clause(ExceptionClauseKind.Catch, 0, 2, 6, 2),
            Clause(ExceptionClauseKind.Catch, 4, 6, 10, 2),
        ])));

        Assert.Equal(("EHClauseNesting", 0), (problem.Code, problem.Offset!.Value));
    }

    [Fact]
    public void A_filter_that_does_not_end_with_its_endfilter_is_rejected()
    {
        MethodIL ends = Body(size: 8, instructions: [Op(0, "nop"), Op(1, "nop"), Op(2, "ldc.i4.1"), Op(3, "nop"), Op(4, "endfilter"), Op(6, "pop"), Op(7, "ret")],
            clauses: [Clause(ExceptionClauseKind.Filter, 0, 2, 6, 2) with { FilterOffset = 2 }]);
        MethodIL doesNot = ends with { Instructions = [Op(0, "nop"), Op(1, "nop"), Op(2, "ldc.i4.1"), Op(3, "endfilter"), Op(5, "nop"), Op(6, "pop"), Op(7, "ret")] };

        Assert.Empty(ILStructure.Clauses(ends));
        ILProblem problem = Assert.Single(ILStructure.Clauses(doesNot));
        Assert.Equal(("EHClauseFilterEnd", 2), (problem.Code, problem.Offset!.Value));
    }

    [Fact]
    public void A_protected_block_inside_a_filter_is_rejected()
    {
        // The filter is 2..8; clause 2 protects 3..4 inside it.
        MethodIL il = Body(size: 12, instructions: [.. Enumerable.Range(0, 6).Select(i => Op(i, "nop")), Op(6, "endfilter"), .. Enumerable.Range(8, 4).Select(i => Op(i, "nop"))],
            clauses:
            [
                Clause(ExceptionClauseKind.Finally, 3, 1, 4, 1),
                Clause(ExceptionClauseKind.Filter, 0, 2, 8, 2) with { FilterOffset = 2 },
            ]);

        ILProblem problem = Assert.Single(ILStructure.Clauses(il));

        Assert.Equal(("EHClauseNesting", 3), (problem.Code, problem.Offset!.Value));
        Assert.Contains("inside a filter", problem.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void A_block_past_the_end_of_the_code_is_left_to_ILVerify()
    {
        Assert.Empty(ILStructure.Clauses(Body(size: 4, clauses: [Clause(ExceptionClauseKind.Finally, 0, 2, 2, 9)])));
    }

    private IEnumerable<ILProblem> Locals(string? token) =>
        ILStructure.Locals(Body(locals: token), _metadata, rowsWhenRead: true, _ => Assert.Fail("Every row was read."));

    internal static ExceptionClause Clause(ExceptionClauseKind kind, int tryOffset, int tryLength, int handlerOffset, int handlerLength) =>
        new(kind, tryOffset, tryLength, handlerOffset, handlerLength, null, null, (int)kind, kind == ExceptionClauseKind.Catch ? "0x01000001" : null, Fat: false, string.Empty);

    internal static ILInstruction Op(int offset, string opCode, int? operand = null) => new(offset, opCode, operand?.ToString(System.Globalization.CultureInfo.InvariantCulture), null, string.Empty);

    // One-byte instructions over the whole body unless given.
    internal static MethodIL Body(int size = 2, IReadOnlyList<ILInstruction>? instructions = null, IReadOnlyList<ExceptionClause>? clauses = null, string? locals = null) => new()
    {
        Source = ModuleFileSource.Dump,
        Origin = MethodILOrigin.Profiler,
        OriginNote = null,
        RejitId = null,
        MetadataChange = MetadataChange.Read,
        MetadataNote = null,
        Address = "0x1000",
        SizeBytes = size,
        MaxStack = 8,
        InitLocals = true,
        LocalSignature = locals,
        LocalSignatureBytes = null,
        Header = new MethodBodyHeader(MethodBodyFormat.Fat, string.Empty, 0x13),
        MetadataSource = ModuleFileSource.Dump,
        Instructions = instructions ?? [.. Enumerable.Range(0, size).Select(i => Op(i, "nop"))],
        ExceptionClauses = clauses ?? [],
        Locals = [],
    };
}
