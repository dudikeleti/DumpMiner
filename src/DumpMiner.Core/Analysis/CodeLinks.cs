// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using ICSharpCode.Decompiler;
using ICSharpCode.Decompiler.CSharp;
using ICSharpCode.Decompiler.CSharp.OutputVisitor;
using ICSharpCode.Decompiler.CSharp.Syntax;
using ICSharpCode.Decompiler.Semantics;
using ICSharpCode.Decompiler.TypeSystem;
using Microsoft.Diagnostics.Runtime;

namespace DumpMiner.Analysis;

/// <summary>
/// Writes decompiled C# as <see cref="CSharpDecompiler.DecompileAsString(EntityHandle[])"/> does, and finds the names
/// in it that open a type's or a method's code in the same dump.
/// </summary>
internal sealed class CodeLinks(ClrRuntime runtime)
{
    // Modules by assembly name; null where two modules share the name, since a target can't tell them apart.
    private Dictionary<string, ClrModule?>? _modules;
    private readonly HashSet<string> _sharedFileNames = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<ulong, Dictionary<int, ulong>> _methodTables = [];

    /// <summary>The C#, with <c>\n</c> between lines, and the names in it that open code.</summary>
    public (string Code, IReadOnlyList<CodeLink> Links) Write(SyntaxTree tree, DecompilerSettings settings, CancellationToken cancellationToken)
    {
        var text = new StringWriter();
        CSharpFormattingOptions policy = settings.CSharpFormattingOptions;
        // The writer records where each name starts, as line and column, on the syntax tree.
        tree.AcceptVisitor(new CSharpOutputVisitor(TokenWriter.CreateWriterThatSetsLocationsInAST(text, policy.IndentationString), policy));
        string code = text.ToString().Replace("\r\n", "\n", StringComparison.Ordinal);
        List<int> lineStarts = [0];
        for (int i = 0; i < code.Length; i++)
        {
            if (code[i] == '\n')
            {
                lineStarts.Add(i + 1);
            }
        }

        List<CodeLink> links = [];
        foreach (Identifier identifier in tree.Descendants.OfType<Identifier>())
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (identifier.StartLocation.IsEmpty || identifier.StartLocation.Line > lineStarts.Count
                || identifier.Parent is null or EntityDeclaration || TargetOf(identifier.Parent) is not { } target)
            {
                continue;
            }

            int near = lineStarts[identifier.StartLocation.Line - 1] + identifier.StartLocation.Column - 1;
            if (Find(code, identifier.Name, near) is { } start)
            {
                links.Add(new CodeLink(start, identifier.Name.Length, target.Kind, target.Target));
            }
        }

        return (code, links);
    }

    // The writer can place a name's start a character or two early, before the brace of an interpolation hole or the
    // space of an operator, so the name is looked for from there, and only as a whole word.
    private static int? Find(string code, string name, int near)
    {
        for (int start = Math.Max(0, near); start <= near + 3 && start + name.Length <= code.Length; start++)
        {
            if (string.CompareOrdinal(code, start, name, 0, name.Length) == 0
                && (start == 0 || !IsNamePart(code[start - 1]))
                && (start + name.Length == code.Length || !IsNamePart(code[start + name.Length])))
            {
                return start;
            }
        }

        return null;
    }

    private static bool IsNamePart(char c) => char.IsLetterOrDigit(c) || c == '_';

    private (CodeLinkKind Kind, string Target)? TargetOf(AstNode node)
    {
        ISymbol? symbol = node switch
        {
            AstType when node.GetResolveResult() is TypeResolveResult { Type: var type } => type.GetDefinition(),
            MemberReferenceExpression or IdentifierExpression when node.Parent is InvocationExpression invocation && invocation.Target == node => invocation.GetSymbol(),
            _ => null,
        };
        switch (symbol)
        {
            case ITypeDefinition { MetadataToken.Kind: HandleKind.TypeDefinition } type when Module(type.ParentModule) is { } module:
                return (CodeLinkKind.Type, $"{NameOf(module)}!{type.ReflectionName}");
            case IMethod { IsLocalFunction: false, MemberDefinition: IMethod { MetadataToken.Kind: HandleKind.MethodDefinition } method } when Module(method.ParentModule) is { } module:
                int token = MetadataTokens.GetToken(method.MetadataToken);
                return (CodeLinkKind.Method, Loaded(module, method, token) is { } methodDesc ? Hex.Address(methodDesc) : $"{NameOf(module)}!{ILNames.Token(token)}");
            default:
                return null;
        }
    }

    // The dump's module a symbol of the decompiler comes from; null for one the dump lacks or can't name alone.
    private ClrModule? Module(IModule? module)
    {
        if (module?.AssemblyName is not { } name)
        {
            return null;
        }

        if (_modules is null)
        {
            _modules = new Dictionary<string, ClrModule?>(StringComparer.OrdinalIgnoreCase);
            HashSet<string> fileNames = new(StringComparer.OrdinalIgnoreCase);
            foreach (ClrModule each in runtime.EnumerateModules().Where(static m => !m.IsDynamic).DistinctBy(static m => m.ImageBase))
            {
                if (!fileNames.Add(CodeTarget.FileName(each)))
                {
                    _sharedFileNames.Add(CodeTarget.FileName(each));
                }

                if (DumpAssemblies.NameOf(each) is { } eachName)
                {
                    _modules[eachName] = _modules.ContainsKey(eachName) ? null : each;
                }
            }
        }

        return _modules.GetValueOrDefault(name);
    }

    // A module as a target names it: by its file name, as the rest of DumpMiner does, unless another module has that
    // file name too; its assembly name, which no other module has, then.
    private string NameOf(ClrModule module)
    {
        string fileName = CodeTarget.FileName(module);
        return _sharedFileNames.Contains(fileName) ? DumpAssemblies.NameOf(module) ?? fileName : fileName;
    }

    // The method's descriptor when the runtime loaded its type and made the method; null otherwise.
    private ulong? Loaded(ClrModule module, IMethod method, int token)
    {
        if (method.DeclaringTypeDefinition is not { } declaring)
        {
            return null;
        }

        if (!_methodTables.TryGetValue(module.ImageBase, out Dictionary<int, ulong>? byToken))
        {
            byToken = [];
            foreach ((ulong methodTable, int typeToken) in module.EnumerateTypeDefToMethodTableMap())
            {
                byToken.TryAdd(typeToken, methodTable);
            }

            _methodTables[module.ImageBase] = byToken;
        }

        return byToken.TryGetValue(MetadataTokens.GetToken(declaring.MetadataToken), out ulong table)
            && runtime.GetTypeByMethodTable(table)?.Methods.FirstOrDefault(m => m.MetadataToken == token) is { MethodDesc: not 0 } loaded
            ? loaded.MethodDesc
            : null;
    }
}
