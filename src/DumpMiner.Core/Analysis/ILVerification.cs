// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Buffers.Binary;
using System.Collections.Frozen;
using System.Collections.Immutable;
using System.Globalization;
using System.Reflection;
using System.Reflection.Emit;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using System.Reflection.PortableExecutable;
using System.Runtime.InteropServices;
using DumpMiner.Dumps;
using ILVerify;
using Internal.TypeSystem;
using Microsoft.Diagnostics.Runtime;

namespace DumpMiner.Analysis;

/// <summary>
/// Checks a method's IL as the runtime would meet it: the body DumpMiner read, with the metadata the runtime used,
/// against the assemblies the process loaded. ILVerify checks the evaluation stack, the types on it and every token, from
/// a PE file made for it of the module's metadata and the body; <see cref="ILStructure"/> checks what ILVerify does not.
/// Each problem says what the runtime does with it, from the JIT compiler's own list of what it rejects.
/// </summary>
internal static class ILVerification
{
    private const string InvalidProgram = "System.InvalidProgramException";
    private const string BadImageFormat = "System.BadImageFormatException";
    private const string TypeLoad = "System.TypeLoadException";

    // The types the type system and ILVerify write by their short names, and the null ILVerify writes as a type.
    private static readonly FrozenSet<string> BuiltInTypes = FrozenSet.Create(
        StringComparer.Ordinal,
        "Void", "Boolean", "Char", "SByte", "Byte", "Int16", "UInt16", "Int32", "UInt32", "Int64", "UInt64", "Single", "Double", "IntPtr", "UIntPtr",
        "Object", "String", "TypedReference", "NullReference");

    /// <summary>
    /// Checks <paramref name="il"/>, decoded from <paramref name="body"/>, of <paramref name="method"/>, with the
    /// metadata the runtime uses; null, with the note saying why, when there is nothing to check.
    /// </summary>
    public static (ILCheck? Check, string? Note) Check(DumpSession session, ClrMethod method, MethodIL? il, byte[]? body)
    {
        if (body is null)
        {
            return (null, "The method's IL was not read, so it was not checked.");
        }

        var problems = new List<ILProblem>(ILStructure.Header(body));
        if (il is null)
        {
            return problems.Count > 0
                ? (new ILCheck { Problems = problems, Limits = "Only the header was checked: the body could not be decoded past it." }, null)
                : (null, "The method body could not be decoded, so it was not checked.");
        }

        var sources = new ModuleSources(session, method.Type.Module);
        (MetadataReaderProvider Provider, Modules.ModuleFileSource Source)? names = MethodBodyReader.NamesOf(session, sources, method.Type.Module, out MetadataChange? change);
        if (names is not { } metadata)
        {
            return (null, "The module's metadata could not be read, so the IL was not checked.");
        }

        using MetadataReaderProvider provider = metadata.Provider;
        MetadataReader reader = provider.GetMetadataReader();
        var limits = new List<string>();
        var unreadTokens = new SortedSet<string>(StringComparer.Ordinal);
        bool rowsWhenRead = change is MetadataChange.Read or MetadataChange.Unchanged;
        problems.AddRange(ILStructure.Locals(il, reader, rowsWhenRead, t => unreadTokens.Add(t)));
        problems.AddRange(ILStructure.Tokens(il, reader, rowsWhenRead, t => unreadTokens.Add(t)));
        problems.AddRange(ILStructure.Clauses(il));
        problems.AddRange(Branches(il, body.AsSpan(il.Header.Bytes.Length / 2, il.SizeBytes)));
        if (unreadTokens.Count > 0)
        {
            string tokens = string.Join(", ", unreadTokens.Take(5)) + (unreadTokens.Count > 5 ? ", ..." : string.Empty);
            limits.Add(unreadTokens.Count == 1
                ? $"Token {tokens} is past the end of its table in the module's file, as a reference a profiler adds while the program runs is, and the runtime's copy of the module's metadata was not read, so what it names, and what follows from it, was not checked"
                : $"{Count(unreadTokens.Count, "token")} ({tokens}) are past the end of their tables in the module's file, as references a profiler adds while the program runs are, and the runtime's copy of the module's metadata was not read, so what they name, and what follows from them, was not checked");
        }

        if (problems.Any(static p => p.Code is "BodyHeader" or "LocalSignature"))
        {
            limits.Add("ILVerify did not check the code, as the runtime does not get past a broken header or local signature");
        }
        else
        {
            problems.AddRange(Verify(session, method, il, reader, body, unreadTokens, limits));
        }

        ILProblem[] sorted = [.. problems
            .DistinctBy(static p => (p.Offset, p.Code, p.Token))
            .OrderBy(static p => p.Offset ?? -1)
            .ThenBy(static p => p.Effect)];
        return (new ILCheck { Problems = sorted, Limits = limits.Count == 0 ? null : string.Join("; ", limits) + "." }, null);
    }

    private static List<ILProblem> Verify(DumpSession session, ClrMethod method, MethodIL il, MetadataReader metadata, byte[] body, SortedSet<string> unreadTokens, List<string> limits)
    {
        if (method.Type.Module.AppDomain.Runtime is not { } runtime || runtime.Heap.ObjectType?.Module is not { } core)
        {
            limits.Add("ILVerify did not check the code: the runtime's core library is not known");
            return [];
        }

        byte[] image = SyntheticImage.Build(Copy(metadata), metadata, MetadataTokens.MethodDefinitionHandle(method.MetadataToken & 0xFFFFFF), body);
        using var target = new PEReader(ImmutableCollectionsMarshal.AsImmutableArray(image));
        var resolver = new Resolver(session.VerifierModules, runtime, metadata.IsAssembly ? metadata.GetString(metadata.GetAssemblyDefinition().Name) : null, target);
        var verifier = new Verifier(resolver, new VerifierOptions { IncludeMetadataTokensInErrorMessages = true, SanityChecks = true });
        var coreName = new AssemblyNameInfo(session.VerifierModules.NameOf(core) ?? "System.Private.CoreLib");
        if (resolver.ResolveAssembly(coreName) is null)
        {
            limits.Add($"ILVerify did not check the code: the metadata of the runtime's core library, {coreName.Name}, could not be read");
            return [];
        }

        try
        {
            verifier.SetSystemModuleName(coreName);
            VerificationResult[] results = [.. verifier.Verify(target, MetadataTokens.MethodDefinitionHandle(method.MetadataToken & 0xFFFFFF))];
            List<ILProblem> problems = [];
            if (results.FirstOrDefault(r => Stops(r, il)) is { } stop)
            {
                string at = Argument<int>(stop, "Offset") is { } offset ? $" at {ILDecoder.Label(offset)}" : string.Empty;
                limits.Add($"ILVerify stopped at {StopWords(stop)}{at}, so it did not check the code it had not reached");
            }

            foreach (VerificationResult result in results)
            {
                if (Problem(result, il) is { } problem && !OfUnread(problem, unreadTokens))
                {
                    problems.Add(problem);
                }
            }

            if (resolver.Missing.Count > 0)
            {
                limits.Add($"{(resolver.Missing.Count == 1 ? "the assembly" : "the assemblies")} {string.Join(", ", resolver.Missing.Order(StringComparer.Ordinal))} {(resolver.Missing.Count == 1 ? "is" : "are")} not among the process's modules or could not be read, so what the code uses from {(resolver.Missing.Count == 1 ? "it" : "them")} was not checked");
            }

            return problems;
        }
        catch (Exception ex) when (ex is BadImageFormatException or TypeSystemException or InvalidOperationException or NotImplementedException or ArgumentException
            || ex.GetType().Namespace == typeof(Verifier).Namespace)
        {
            limits.Add($"ILVerify could not check the code: {ex.Message.TrimEnd('.')}");
            return [];
        }
    }

    // Whether ILVerify only met a token that was not read, which the limits say; it does not always name the token.
    internal static bool OfUnread(ILProblem problem, IReadOnlySet<string> unreadTokens) =>
        problem.Token is { } token ? unreadTokens.Contains(token) : problem.Code == nameof(VerifierError.TokenResolve) && unreadTokens.Count > 0;

    // The branches that cross the edge of a block; ILVerify finds only those before the first token it cannot resolve.
    internal static IReadOnlyList<ILProblem> Branches(MethodIL il, ReadOnlySpan<byte> code)
    {
        List<ILProblem> problems = [];
        foreach (ILOperation branch in ILDecoder.Read(code))
        {
            if (branch.Code == OpCodes.Leave || branch.Code == OpCodes.Leave_S)
            {
                continue;
            }

            foreach (int target in branch.Targets)
            {
                foreach (ExceptionClause clause in il.ExceptionClauses)
                {
                    // Code may enter a protected block at its start.
                    if (target != clause.TryOffset)
                    {
                        Cross(branch.Offset, target, clause.TryOffset, clause.TryLength, VerifierError.BranchIntoTry, VerifierError.BranchOutOfTry);
                    }

                    Cross(branch.Offset, target, clause.HandlerOffset, clause.HandlerLength, VerifierError.BranchIntoHandler,
                        clause.Kind == ExceptionClauseKind.Finally ? VerifierError.BranchOutOfFinally : VerifierError.BranchOutOfHandler);
                    if (clause.FilterOffset is { } filter)
                    {
                        Cross(branch.Offset, target, filter, clause.HandlerOffset - filter, VerifierError.BranchIntoFilter, VerifierError.BranchOutOfFilter);
                    }
                }
            }
        }

        return problems;

        void Cross(int from, int to, int start, int length, VerifierError into, VerifierError outOf)
        {
            bool leaves = from >= start && from < start + length;
            if (leaves != (to >= start && to < start + length))
            {
                VerifierError code = leaves ? outOf : into;
                (ILProblemEffect effect, string? exception) = EffectOf(code, token: null);
                problems.Add(new ILProblem(from, effect, code.ToString(), MessageOf(code, string.Empty, il, null, null), null, null, null, exception));
            }
        }
    }

    // A problem of what ILVerify found; null for what is only about an assembly that was not found.
    internal static ILProblem? Problem(VerificationResult result, MethodIL il)
    {
        int? offset = Argument<int>(result, "Offset");
        string? found = Text(result, "Found");
        string? expected = Text(result, "Expected");
        string? token = Argument<int>(result, "Token") is { } t and not 0 ? ILNames.Token(t) : null;
        if (result.Code == VerifierError.None)
        {
            (ILProblemEffect Effect, string? Exception)? kind = result.ExceptionID switch
            {
                ExceptionStringID.FileLoadErrorGeneric => null,
                ExceptionStringID.MissingMethod => (ILProblemEffect.Unresolved, "System.MissingMethodException"),
                ExceptionStringID.MissingField => (ILProblemEffect.Unresolved, "System.MissingFieldException"),
                ExceptionStringID.BadImageFormatGeneric => (ILProblemEffect.Rejected, BadImageFormat),
                >= ExceptionStringID.InvalidProgramDefault and <= ExceptionStringID.InvalidProgramAsync => (ILProblemEffect.Rejected, InvalidProgram),
                ExceptionStringID.MarshalDirectiveGeneric => (ILProblemEffect.Throws, "System.Runtime.InteropServices.MarshalDirectiveException"),
                ExceptionStringID.AmbiguousMatchUnsafeAccessor => (ILProblemEffect.Unresolved, "System.Reflection.AmbiguousMatchException"),
                _ => (ILProblemEffect.Unresolved, TypeLoad),
            };
            return kind is { } k
                ? new ILProblem(offset, k.Effect, result.ExceptionID?.ToString() ?? "TokenResolve", Plain(result.Message), found, expected, token, k.Exception)
                : null;
        }

        (ILProblemEffect effect, string? exception) = EffectOf(result.Code, token);
        if (effect == ILProblemEffect.TypeUnsafe && PointerConversion(found, expected))
        {
            effect = ILProblemEffect.Unverifiable;
        }

        return result.Code == VerifierError.InitLocals
            ? new ILProblem(null, effect, result.Code.ToString(), MessageOf(result.Code, result.Message, il, found, expected), null, null, null, null)
            : new ILProblem(offset, effect, result.Code.ToString(), MessageOf(result.Code, result.Message, il, found, expected), found, expected, token, exception);
    }

    /// <summary>
    /// Whether a mismatch of types on the stack is one between addresses and numbers only, as unsafe code makes on
    /// purpose: <c>fixed</c> turns a managed address into a native integer, pointer arithmetic adds one to it, and
    /// <c>Unsafe</c> reads through it. The JIT compiler compiles those as written. A null where an address is expected is
    /// one too. A mismatch with an object reference, a struct or a floating-point number is not.
    /// </summary>
    internal static bool PointerConversion(string? found, string? expected)
    {
        if (found is null || found.StartsWith("Nullobjref", StringComparison.Ordinal) && expected?.Contains("address of ", StringComparison.Ordinal) != false)
        {
            return found is not null;
        }

        bool address = Address(found) || (expected is not null && Address(expected));
        return address && Scalar(found) && (expected is null || Scalar(expected));

        static bool Address(string value) => value.Contains("address of ", StringComparison.Ordinal) || value == "Native Int";

        static bool Scalar(string value) => Address(value) || value is "Int32" or "Long";
    }

    /// <summary>
    /// What the runtime does with a problem ILVerify reports. Rejected: the JIT compiler stops with an error for it (its
    /// <c>BADCODE</c> checks), or the runtime throws for a bad token before it compiles. Type-unsafe: the JIT compiler
    /// trusts the types on the stack, so wrong ones run. Unverifiable: legal IL that only a verifier objects to.
    /// </summary>
    internal static (ILProblemEffect Effect, string? Exception) EffectOf(VerifierError code, string? token) => code switch
    {
        VerifierError.UnknownOpcode or VerifierError.MethodFallthrough or VerifierError.EHClauseOutOfRange
            or VerifierError.FallthroughException or VerifierError.FallthroughIntoHandler or VerifierError.FallthroughIntoFilter
            or VerifierError.LeaveIntoTry or VerifierError.LeaveIntoHandler or VerifierError.LeaveIntoFilter
            or VerifierError.LeaveOutOfFilter or VerifierError.LeaveOutOfFinally or VerifierError.LeaveOutOfFault
            or VerifierError.Rethrow or VerifierError.Endfinally or VerifierError.Endfilter
            or VerifierError.BranchIntoTry or VerifierError.BranchIntoHandler or VerifierError.BranchIntoFilter
            or VerifierError.BranchOutOfTry or VerifierError.BranchOutOfHandler or VerifierError.BranchOutOfFilter
            or VerifierError.BranchOutOfFinally or VerifierError.ReturnFromTry or VerifierError.ReturnFromHandler
            or VerifierError.ReturnFromFilter or VerifierError.BadJumpTarget or VerifierError.PathStackDepth
            or VerifierError.StackOverflow or VerifierError.StackUnderflow or VerifierError.UnrecognizedLocalNumber
            or VerifierError.UnrecognizedArgumentNumber or VerifierError.ReturnVoid or VerifierError.ReturnMissing
            or VerifierError.ReturnEmpty or VerifierError.CodeSizeZero or VerifierError.TailCall or VerifierError.TailRet
            or VerifierError.TailStackEmpty or VerifierError.MethodEnd or VerifierError.BadBranch or VerifierError.Volatile
            or VerifierError.Unaligned or VerifierError.TryNonEmptyStack or VerifierError.FilterOrCatchUnexpectedStack
            or VerifierError.FinOrFaultNonEmptyStack or VerifierError.EndfilterStack or VerifierError.ReadOnly
            or VerifierError.Constrained or VerifierError.CtorSig or VerifierError.CtorExpected
            or VerifierError.LocallocStackNotEmpty => (ILProblemEffect.Rejected, InvalidProgram),
        VerifierError.ExpectedTypeToken or VerifierError.ExpectedMethodToken or VerifierError.ExpectedFieldToken
            or VerifierError.StringOperand => (ILProblemEffect.Rejected, BadImageFormat),
        VerifierError.ArrayByRef or VerifierError.ByrefOfByref or VerifierError.BadTypeSpec => (ILProblemEffect.Rejected, TypeLoad),
        VerifierError.TokenResolve => (ILProblemEffect.Unresolved, (token is null ? 0 : Convert.ToInt32(token, 16) >> 24) switch
        {
            0x04 => "System.MissingFieldException",
            0x06 or 0x2B => "System.MissingMethodException",
            0x0A => null,
            _ => TypeLoad,
        }),
        VerifierError.UnsatisfiedMethodInst or VerifierError.UnsatisfiedMethodParentInst or VerifierError.UnsatisfiedFieldParentInst
            or VerifierError.UnsatisfiedBoxOperand => (ILProblemEffect.Unresolved, "System.Security.VerificationException"),
        VerifierError.TypeAccess => (ILProblemEffect.Throws, "System.TypeAccessException"),
        VerifierError.MethodAccess => (ILProblemEffect.Throws, "System.MethodAccessException"),
        VerifierError.FieldAccess => (ILProblemEffect.Throws, "System.FieldAccessException"),
        VerifierError.NewobjAbstractClass => (ILProblemEffect.Throws, "System.MemberAccessException"),
        VerifierError.CallAbstract => (ILProblemEffect.Throws, "System.BadImageFormatException"),
        VerifierError.PathStackUnexpected or VerifierError.StackUnexpected or VerifierError.StackUnexpectedArrayType
            or VerifierError.UninitStack or VerifierError.ExpectedIntegerType or VerifierError.ExpectedFloatType
            or VerifierError.ExpectedNumericType or VerifierError.StackObjRef or VerifierError.StackByRef
            or VerifierError.StackMethod or VerifierError.ExpectedArray or VerifierError.ValueTypeExpected
            or VerifierError.ExpectedValClassObjRefVariable or VerifierError.ExpectedStaticField or VerifierError.BoxByRef
            or VerifierError.ReturnPtrToStack or VerifierError.ReadOnlyIllegalWrite or VerifierError.ConstrainedCallWithNonByRefThis
            or VerifierError.ThisMismatch or VerifierError.DelegateCtor => (ILProblemEffect.TypeUnsafe, null),
        _ => (ILProblemEffect.Unverifiable, null),
    };

    private static string MessageOf(VerifierError code, string message, MethodIL il, string? found, string? expected) => code switch
    {
        VerifierError.StackUnderflow => "The instruction takes more values than the evaluation stack holds.",
        VerifierError.StackOverflow => $"The evaluation stack grows past the most values the header allows ({il.MaxStack}).",
        VerifierError.ReturnEmpty => "At ret the evaluation stack holds more than the return value.",
        VerifierError.ReturnMissing => "At ret the evaluation stack holds no return value.",
        VerifierError.ReturnVoid => "The method returns nothing, but the evaluation stack is not empty at ret.",
        VerifierError.PathStackDepth => "Two paths reach the instruction with stacks of different depths.",
        VerifierError.PathStackUnexpected => $"Two paths reach the instruction with different types on the stack{FoundExpected(found, expected)}.",
        VerifierError.StackUnexpected => $"The instruction needs {expected ?? "another type"} on the stack but finds {found ?? "something else"}.",
        VerifierError.BadJumpTarget => "A branch lands inside an instruction.",
        VerifierError.BadBranch => "A branch leaves the method's code.",
        VerifierError.MethodFallthrough => "The code runs past the method's last instruction without returning.",
        VerifierError.MethodEnd => "The code ends in the middle of an instruction.",
        VerifierError.FallthroughIntoHandler => "The code runs on into a handler instead of leaving its protected block with leave.",
        VerifierError.FallthroughIntoFilter => "The code runs on into a filter.",
        VerifierError.FallthroughException => "The code runs past the end of a protected block or handler instead of leaving it with leave.",
        VerifierError.EHClauseOutOfRange => "An exception clause's block reaches past the end of the code.",
        VerifierError.UnknownOpcode => "The byte at this offset starts no known instruction.",
        VerifierError.TokenResolve => "The token names nothing the loaded modules define.",
        VerifierError.UnrecognizedLocalNumber => "The instruction names a local variable the method does not have.",
        VerifierError.UnrecognizedArgumentNumber => "The instruction names an argument the method does not have.",
        VerifierError.TryNonEmptyStack => "The code enters a protected block with values on the evaluation stack.",
        VerifierError.LeaveOutOfFinally => "A leave exits a finally handler, which only endfinally may leave.",
        VerifierError.LeaveOutOfFault => "A leave exits a fault handler, which only endfault may leave.",
        VerifierError.LeaveOutOfFilter => "A leave exits a filter, which only endfilter may leave.",
        VerifierError.LeaveIntoTry => "A leave jumps into the middle of a protected block; code may enter one only at its start.",
        VerifierError.LeaveIntoHandler or VerifierError.BranchIntoHandler => "The code jumps into a handler; only the runtime enters one, for an exception.",
        VerifierError.LeaveIntoFilter or VerifierError.BranchIntoFilter => "The code jumps into a filter; only the runtime enters one, for an exception.",
        VerifierError.BranchIntoTry => "A branch jumps into the middle of a protected block; code may enter one only at its start.",
        VerifierError.BranchOutOfTry => "A branch leaves a protected block; only leave and throw may.",
        VerifierError.BranchOutOfHandler or VerifierError.BranchOutOfFinally => "A branch leaves a handler; only leave, endfinally and throw may.",
        VerifierError.BranchOutOfFilter => "A branch leaves a filter; only endfilter may.",
        VerifierError.ReturnFromTry or VerifierError.ReturnFromHandler or VerifierError.ReturnFromFilter => "The code returns from inside a protected block, handler or filter; it must leave it first.",
        VerifierError.Rethrow => "rethrow is outside a catch handler.",
        VerifierError.Endfinally => "endfinally is outside a finally or fault handler.",
        VerifierError.Endfilter => "endfilter is outside a filter.",
        VerifierError.EndfilterStack => "At endfilter the evaluation stack does not hold exactly the filter's result.",
        VerifierError.CodeSizeZero => "The method has no code.",
        VerifierError.ExpectedTypeToken or VerifierError.ExpectedMethodToken or VerifierError.ExpectedFieldToken => "The instruction's token is of a table the instruction cannot use.",
        VerifierError.StringOperand => "ldstr's token is not a string of the user strings heap.",
        VerifierError.MethodAccess => "The code calls a method it may not call.",
        VerifierError.FieldAccess => "The code uses a field it may not use.",
        VerifierError.TypeAccess => "The code uses a type it may not use.",
        VerifierError.InitLocals => "The method does not zero its local variables (no localsinit), as SkipLocalsInit makes it; the code must write each before it reads it.",
        VerifierError.UnmanagedPointer => "The instruction uses an unmanaged pointer.",
        _ => Plain(message),
    };

    private static string FoundExpected(string? found, string? expected) =>
        found is null && expected is null ? string.Empty : $": {found ?? "?"} on one, {expected ?? "?"} on the other";

    // ILVerify's message without the arguments it appends in parentheses, which the problem carries apart.
    private static string Plain(string message)
    {
        int arguments = message.IndexOf(" (", StringComparison.Ordinal);
        string text = (arguments > 0 && message.EndsWith(')') ? message[..arguments] : message).Trim();
        return text.EndsWith('.') ? text : text + ".";
    }

    // Whether ILVerify stopped checking the method at the result: the type system threw, which leaves no offset, or the
    // importer met a problem it cannot go past (its FatalCheck and AbortMethodVerification), as calli is for it.
    internal static bool Stops(VerificationResult result, MethodIL il) => Argument<int>(result, "Offset") is not { } offset || result.Code switch
    {
        VerifierError.CodeSizeZero or VerifierError.StackOverflow or VerifierError.StackUnderflow or VerifierError.PathStackDepth
            or VerifierError.PathStackUnexpected or VerifierError.ExpectedTypeToken or VerifierError.ExpectedMethodToken
            or VerifierError.ExpectedFieldToken or VerifierError.UnrecognizedArgumentNumber or VerifierError.UnrecognizedLocalNumber
            or VerifierError.MethodEnd or VerifierError.EHClauseOutOfRange => true,
        VerifierError.Unverifiable => il.Instructions.Any(i => i.Offset == offset && i.OpCode == "calli"),
        _ => false,
    };

    // The problem ILVerify stopped at, in words.
    internal static string StopWords(VerificationResult stop) => stop.ExceptionID switch
    {
        >= ExceptionStringID.ClassLoadGeneral and <= ExceptionStringID.ClassLoadInlineArrayExplicitSize => "a type it could not load",
        ExceptionStringID.MissingMethod => "a method it could not find",
        ExceptionStringID.MissingField => "a field it could not find",
        { } other => $"an error of the type system ({other})",
        null => stop.Code switch
        {
            VerifierError.StackUnderflow => "an instruction that takes more values than the stack holds",
            VerifierError.StackOverflow => "a stack deeper than the body's maxstack",
            VerifierError.PathStackDepth or VerifierError.PathStackUnexpected => "paths whose stacks differ",
            VerifierError.ExpectedTypeToken or VerifierError.ExpectedMethodToken or VerifierError.ExpectedFieldToken => "a token of a table the instruction cannot use",
            VerifierError.UnrecognizedArgumentNumber => "an argument the method does not have",
            VerifierError.UnrecognizedLocalNumber => "a local variable the method does not have",
            VerifierError.CodeSizeZero => "a body with no code",
            VerifierError.MethodEnd => "an instruction the end of the code cuts off",
            VerifierError.EHClauseOutOfRange => "an exception clause past the end of the code",
            VerifierError.Unverifiable => "calli, which it does not check",
            VerifierError.None => "an error it could not report",
            var code => code.ToString(),
        },
    };

    /// <summary>
    /// The names a problem quotes as ILVerify wrote them, with what each names: the type, member or assembly the type
    /// system could not load, or a type found or expected on the evaluation stack. Built-in types, which ILVerify writes as
    /// C# keywords such as <c>string</c> or by short names such as <c>Int32</c>, are left out.
    /// </summary>
    internal static IEnumerable<(SubjectKind Kind, string Name)> QuotedNames(ILProblem problem)
    {
        if (!Enum.TryParse(problem.Code, out ExceptionStringID loading))
        {
            return Quoted(problem.Found).Concat(Quoted(problem.Expected)).Where(static n => !IsKeyword(n)).Select(static n => (SubjectKind.Type, n));
        }

        string[] quoted = [.. Quoted(problem.Message)];
        return loading switch
        {
            ExceptionStringID.MissingField => quoted.Select(static n => (SubjectKind.Field, n)),
            ExceptionStringID.MissingMethod or >= ExceptionStringID.InvalidProgramSpecific and <= ExceptionStringID.InvalidProgramAsync => quoted.SelectMany(Signature),
            >= ExceptionStringID.ClassLoadGeneral and <= ExceptionStringID.ClassLoadInlineArrayExplicitSize =>
                quoted.Take(2).Select(static (n, i) => (i == 0 ? SubjectKind.Type : SubjectKind.Module, n)),
            _ => [],
        };

        // A method as the type system writes it: "ReturnType Namespace.Type.Name(ParameterType, ...)".
        static IEnumerable<(SubjectKind, string)> Signature(string text)
        {
            int open = text.IndexOf('(');
            string head = open < 0 ? text : text[..open];
            int space = head.LastIndexOf(' ');
            yield return (SubjectKind.Method, head[(space + 1)..]);
            IEnumerable<string> types = space < 0 ? [] : [head[..space]];
            if (open >= 0 && text.LastIndexOf(')') is var close && close > open)
            {
                types = types.Concat(TopLevel(text[(open + 1)..close]));
            }

            foreach (string type in types.Select(static t => t.Trim()).Where(static t => t.Length > 0 && !IsKeyword(t)))
            {
                yield return (SubjectKind.Type, type);
            }
        }

        // The parts of a list between its commas, other than those inside the brackets of a generic type's arguments.
        static IEnumerable<string> TopLevel(string list)
        {
            int depth = 0, start = 0;
            for (int i = 0; i < list.Length; i++)
            {
                depth += list[i] is '<' or '[' ? 1 : list[i] is '>' or ']' ? -1 : 0;
                if (list[i] == ',' && depth == 0)
                {
                    yield return list[start..i];
                    start = i + 1;
                }
            }

            yield return list[start..];
        }

        static IEnumerable<string> Quoted(string? text)
        {
            for (int open = text?.IndexOf('\'') ?? -1; open >= 0;)
            {
                int close = text!.IndexOf('\'', open + 1);
                if (close < 0)
                {
                    yield break;
                }

                if (close > open + 1)
                {
                    yield return text[(open + 1)..close];
                }

                open = text.IndexOf('\'', close + 1);
            }
        }

        static bool IsKeyword(string name) => name.All(char.IsAsciiLetterLower) || BuiltInTypes.Contains(name);
    }

    private static T? Argument<T>(VerificationResult result, string name) where T : struct =>
        result.ErrorArguments?.FirstOrDefault(a => a.Name == name)?.Value is T value ? value : null;

    private static string? Text(VerificationResult result, string name) =>
        result.ErrorArguments?.FirstOrDefault(a => a.Name == name)?.Value as string;

    private static string Count(int count, string what) => count == 1 ? $"1 {what}" : string.Create(CultureInfo.InvariantCulture, $"{count:N0} {what}s");

    private static byte[] Copy(MetadataReader metadata)
    {
        unsafe
        {
            return new ReadOnlySpan<byte>(metadata.MetadataPointer, metadata.MetadataLength).ToArray();
        }
    }

    // Answers ILVerify with the assemblies the process loaded, and the module being checked as itself.
    private sealed class Resolver(VerifierModules modules, ClrRuntime runtime, string? targetName, PEReader target) : IResolver
    {
        public HashSet<string> Missing { get; } = new(StringComparer.OrdinalIgnoreCase);

        public PEReader? ResolveAssembly(AssemblyNameInfo name)
        {
            if (targetName is not null && string.Equals(name.Name, targetName, StringComparison.OrdinalIgnoreCase))
            {
                return target;
            }

            PEReader? found = modules.Resolve(runtime, name);
            if (found is null)
            {
                Missing.Add(name.Name);
            }

            return found;
        }

        public PEReader? ResolveModule(AssemblyNameInfo referencingAssembly, string fileName) => null;
    }
}

/// <summary>
/// The assemblies a process loaded, as ILVerify reads them: each a PE file made of its metadata, as the dump or the same
/// build of its file has it, kept for the dump's session.
/// </summary>
internal sealed class VerifierModules(DumpSession session) : IDisposable
{
    private readonly Lock _lock = new();
    private readonly Dictionary<(ulong Runtime, string Name), PEReader?> _readers = [];
    private readonly Dictionary<ulong, string?> _names = [];

    /// <summary>The simple name of the assembly of <paramref name="module"/>, from its file name; null when the dump does not name it.</summary>
    public string? NameOf(ClrModule module)
    {
        lock (_lock)
        {
            if (!_names.TryGetValue(module.Address, out string? name))
            {
                name = (module.Name ?? module.AssemblyName) is { Length: > 0 } path ? Path.GetFileNameWithoutExtension(path) : null;
                _names[module.Address] = name;
            }

            return name;
        }
    }

    /// <summary>The assembly named <paramref name="name"/> that <paramref name="runtime"/> loaded, made into a PE file of its metadata; null when it loaded none or its metadata could not be read.</summary>
    public PEReader? Resolve(ClrRuntime runtime, AssemblyNameInfo name)
    {
        lock (_lock)
        {
            (ulong, string) key = (runtime.ClrInfo.ModuleInfo.ImageBase, name.Name);
            if (_readers.TryGetValue(key, out PEReader? reader))
            {
                return reader;
            }

            reader = null;
            foreach (ClrModule module in runtime.EnumerateModules())
            {
                if (module.IsDynamic || !string.Equals(NameOf(module), name.Name, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                var sources = new ModuleSources(session, module);
                (MetadataReaderProvider Provider, Modules.ModuleFileSource Source)? metadata = MethodBodyReader.NamesOf(session, sources, module, out _);
                if (metadata is not { } found)
                {
                    continue;
                }

                using (found.Provider)
                {
                    MetadataReader read = found.Provider.GetMetadataReader();
                    unsafe
                    {
                        byte[] bytes = new ReadOnlySpan<byte>(read.MetadataPointer, read.MetadataLength).ToArray();
                        reader = new PEReader(ImmutableCollectionsMarshal.AsImmutableArray(SyntheticImage.Build(bytes, read, default, [])));
                    }
                }

                break;
            }

            _readers[key] = reader;
            return reader;
        }
    }

    public void Dispose()
    {
        lock (_lock)
        {
            foreach (PEReader? reader in _readers.Values)
            {
                reader?.Dispose();
            }

            _readers.Clear();
        }
    }
}

/// <summary>
/// A PE file made for ILVerify of a module's metadata and, optionally, one method's body, which the metadata's row of
/// the method points at: the CLI header, the body, then the metadata, in one section.
/// </summary>
internal static class SyntheticImage
{
    private const int CliHeaderSize = 72;

    public static byte[] Build(byte[] metadata, MetadataReader reader, MethodDefinitionHandle method, byte[] body)
    {
        var builder = new Builder(metadata, reader, method, body);
        var blob = new BlobBuilder();
        builder.Serialize(blob);
        return blob.ToArray();
    }

    private sealed class Builder(byte[] metadata, MetadataReader reader, MethodDefinitionHandle method, byte[] body)
        : PEBuilder(PEHeaderBuilder.CreateLibraryHeader(), deterministicIdProvider: null)
    {
        private int _cliRva;

        protected override ImmutableArray<Section> CreateSections() =>
            [new Section(".text", SectionCharacteristics.ContainsCode | SectionCharacteristics.MemRead | SectionCharacteristics.MemExecute)];

        protected override BlobBuilder SerializeSection(string name, SectionLocation location)
        {
            int metadataOffset = (CliHeaderSize + body.Length + 3) & ~3;
            byte[] patched = metadata;
            if (!method.IsNil)
            {
                patched = (byte[])metadata.Clone();
                int row = MetadataTokens.GetRowNumber(method);
                int at = reader.GetTableMetadataOffset(TableIndex.MethodDef) + (row - 1) * reader.GetTableRowSize(TableIndex.MethodDef);
                BinaryPrimitives.WriteInt32LittleEndian(patched.AsSpan(at), location.RelativeVirtualAddress + CliHeaderSize);
            }

            _cliRva = location.RelativeVirtualAddress;
            var section = new BlobBuilder();
            section.WriteInt32(CliHeaderSize);
            section.WriteUInt16(2);
            section.WriteUInt16(5);
            section.WriteInt32(location.RelativeVirtualAddress + metadataOffset);
            section.WriteInt32(patched.Length);
            section.WriteInt32((int)CorFlags.ILOnly);
            section.WriteInt32(0);
            for (int i = 0; i < 6; i++)
            {
                section.WriteInt64(0);
            }

            section.WriteBytes(body);
            section.Align(4);
            section.WriteBytes(patched);
            return section;
        }

        protected override PEDirectoriesBuilder GetDirectories() => new() { CorHeaderTable = new DirectoryEntry(_cliRva, CliHeaderSize) };
    }
}
