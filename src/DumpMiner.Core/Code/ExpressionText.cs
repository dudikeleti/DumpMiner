// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Globalization;
using System.Text.RegularExpressions;
using DumpMiner.Analysis;

namespace DumpMiner.Code;

/// <summary>Writes expressions much as the source has them, with the names that debug information gives the variables.</summary>
internal sealed partial class ExpressionText(SourceLines sources)
{
    // The deepest expression written.
    private const int MaxDepth = 24;

    // Most characters of a string literal in an expression: a key of a dictionary fits, a query of a database does not.
    private const int MaxLiteral = 60;

    /// <summary>What an expression is written as that has no name in the source.</summary>
    public const string Unnamed = "…";

    /// <summary>What a local variable is called that has no name in the debug information and more than one value.</summary>
    public const string Nameless = "a variable";

    /// <summary>The expression, much as the source writes it; what has no name there is written as <see cref="Unnamed"/> or <see cref="Nameless"/>.</summary>
    public string Of(CodePlace place) => Text(place, place.Expression, 0);

    /// <summary>The name that debug information gives a local variable of the program's own code; null when there is none.</summary>
    public string? LocalName(CodePlace place, ILLocal local)
    {
        if (place.Scope.Caller is not null || !place.Scope.IsProgram)
        {
            return null;
        }

        ILMethod method = place.Scope.Flow.Method;
        return sources.LocalNames(method.Module, method.Token, local.At >= 0 ? method.Operations[local.At].Offset : null)?.GetValueOrDefault(local.Index);
    }

    private string Text(CodePlace place, ILExpression expression, int depth)
    {
        if (depth > MaxDepth)
        {
            return Unnamed;
        }

        switch (expression)
        {
            case ILArgument argument:
                // A method that the compiler put there can have given its parameter another value than the one that was passed.
                return place.Scope.Passed(argument.Index) is { } passed && ExpressionReader.Sources(place.With(argument)) is [null]
                    ? Text(passed, passed.Expression, depth + 1)
                    : ILNames.Identifier(place.Scope.Flow.Method.ArgumentName(argument.Index));
            case ILLocal local:
                return LocalName(place.With(local), local) is { } declared ? ILNames.Identifier(declared) : (ExpressionReader.Sources(place.With(local)) is [{ } only] ? Text(only, only.Expression, depth + 1) : Nameless);
            case ILAddress { Of: var of }:
                return Text(place, of, depth + 1);
            case ILIndirect { Address: var address }:
                return Text(place, address, depth + 1);
            case ILConversion { Value: var value }:
                return Text(place, value, depth + 1);
            case ILField { Target: var target, Field: var field }:
                if (OfStateMachine(field) is { } variable)
                {
                    return variable.Groups["local"].Success ? ILNames.Identifier(variable.Groups["local"].Value)
                        : variable.Groups["argument"].Success ? ILNames.Identifier(variable.Groups["argument"].Value)
                        : Stored(place, (ILField)expression) is [{ } stored] ? Text(stored, stored.Expression, depth + 1)
                        : field.Name.EndsWith("this", StringComparison.Ordinal) ? "this"
                        : Unnamed;
                }

                string name = ILNames.Identifier(field.SourceName);
                string? holder = target is null ? ShortName(field.Type) : place.With(target).IsThis && place.Scope.Caller is null ? null
                    : field.OfClosure ? null
                    : Text(place, target, depth + 1) is not "null" and var held ? held : $"default({ShortName(field.Type)})";
                return holder is null ? name : $"{holder}.{name}";
            case ILElement { Array: var array, Indexes: var indexes }:
                return $"{Text(place, array, depth + 1)}[{string.Join(", ", indexes.Select(i => Text(place, i, depth + 1)))}]";
            case ILLength { Array: var measured }:
                return $"{Text(place, measured, depth + 1)}.Length";
            case ILCast { OrNull: true, Value: var value, Type: var type }:
                return $"({Text(place, value, depth + 1)} as {ShortName(type.Name)})";
            case ILCast { Value: var value }:
                return Text(place, value, depth + 1);
            case ILCall { Creates: true, Arguments: [_, ILFunction { Method: var function }] }:
                return function.Name.Contains('<', StringComparison.Ordinal) ? Unnamed : ILNames.Identifier(function.Name);
            case ILCall { Creates: true, Method: var constructor }:
                return $"new {ShortName(constructor.Type)}(…)";
            case ILCall { Arguments: [var converted] } call when ExpressionReader.IsConversion(call.Method):
                return Text(place, converted, depth + 1);
            case ILCall when Awaited(place.With(expression)) is { } awaited:
                return $"(await {Text(awaited, awaited.Expression, depth + 1)})";
            // The compiler reads an inline array by methods that it makes for that.
            case ILCall { Method: { Type: "<PrivateImplementationDetails>", Name: "InlineArrayAsSpan" or "InlineArrayAsReadOnlySpan" }, Arguments: [var buffer, ..] }:
                return Text(place, buffer, depth + 1);
            case ILCall { Method: { Type: "<PrivateImplementationDetails>", Name: "InlineArrayElementRef" or "InlineArrayElementRefReadOnly" }, Arguments: [var buffer, var position] }:
                return $"{Text(place, buffer, depth + 1)}[{Text(place, position, depth + 1)}]";
            case ILCall { Method: { Type: "<PrivateImplementationDetails>", Name: "InlineArrayFirstElementRef" or "InlineArrayFirstElementRefReadOnly" }, Arguments: [var buffer] }:
                return $"{Text(place, buffer, depth + 1)}[0]";
            case ILCall { Method: var method, Arguments: var arguments }:
                string on = method.IsStatic || arguments.IsEmpty ? ShortName(method.Type) : Text(place, arguments[0], depth + 1);
                IEnumerable<string> rest = arguments.Skip(method.IsStatic ? 0 : 1).Select(a => Text(place, a, depth + 1));
                return method.PropertyName switch
                {
                    null => $"{on}.{ILNames.Identifier(method.Name)}({string.Join(", ", rest)})",
                    "Item" or "Chars" => $"{on}[{string.Join(", ", rest)}]",
                    var property => on == "this" ? ILNames.Identifier(property) : $"{on}.{ILNames.Identifier(property)}",
                };
            case ILConstant { Value: null }:
                return "null";
            case ILConstant { Value: string text }:
                return ILNames.Quote(text, MaxLiteral);
            case ILConstant { Value: var number }:
                return Convert.ToString(number, CultureInfo.InvariantCulture)!;
            case ILArithmetic { Left: var left, Right: { } right, Operation: var operation } when Operator(operation.Name!) is { } sign:
                return $"({Text(place, left, depth + 1)} {sign} {Text(place, right, depth + 1)})";
            case ILChoice { Values: var values }:
                // A delegate made once and kept in a field is one of two values, and neither has a name in the source.
                string[] texts = [.. values.Select(v => Text(place, v, depth + 1)).Distinct()];
                return texts is [var same] ? same : texts.Contains(Unnamed) ? Unnamed : $"({string.Join(" or ", texts)})";
            default:
                return Unnamed;
        }
    }

    private static string? Operator(string name) => name.Split('.')[0] switch
    {
        "add" => "+",
        "sub" => "-",
        "mul" => "*",
        "div" => "/",
        "rem" => "%",
        "and" => "&",
        "or" => "|",
        "xor" => "^",
        "shl" => "<<",
        "shr" => ">>",
        _ => null,
    };

    /// <summary>The last part of a type's name, its own type parameters kept.</summary>
    public static string ShortName(string type)
    {
        int generic = type.IndexOf('<', StringComparison.Ordinal);
        int dot = type.LastIndexOf('.', generic < 0 ? type.Length - 1 : generic);
        return ILNames.Identifier(type[(dot + 1)..].Replace('+', '.'));
    }

    /// <summary>The task or the like whose result an expression waits for; null for any other expression.</summary>
    public static CodePlace? Awaited(CodePlace place)
    {
        if (place.Expression is not ILCall { Arguments: [var waited, ..], Method: var method }
            || !(method is { Name: "GetResult", Type: var awaiter } && awaiter.StartsWith("System.Runtime.CompilerServices.", StringComparison.Ordinal))
                && method is not ({ Name: "Await", Type: "System.Runtime.CompilerServices.AsyncHelpers" } or { Name: "get_Result", Type: "System.Threading.Tasks.Task<TResult>" or "System.Threading.Tasks.ValueTask<TResult>" }))
        {
            return null;
        }

        CodePlace at = place.With(waited);
        for (int step = 0; step < MaxDepth; step++)
        {
            switch (at.Expression)
            {
                case ILAddress { Of: var of }:
                    at = at.With(of);
                    continue;
                case ILCall { Method.Name: "GetAwaiter" or "ConfigureAwait" or "AsTask", Arguments: [var inner, ..] }:
                    at = at.With(inner);
                    continue;
                case ILLocal:
                    // The awaiter comes back from the state machine when the method went on after a wait.
                    CodePlace[] sources = [.. ExpressionReader.Sources(at).OfType<CodePlace>().Where(static s => s.Expression is not ILField { Field.Name: ['<', '>', 'u', ..] })];
                    if (sources is [var only])
                    {
                        at = only;
                        continue;
                    }

                    return at;
                default:
                    return at;
            }
        }

        return at;
    }

    /// <summary>What a method stored last to a field before it is read; null for a value from elsewhere.</summary>
    public static CodePlace?[] Stored(CodePlace place, ILField field) => [.. place.Scope.Flow.StoredLast(Math.Max(field.At, 0), field.Field).Select(v => (CodePlace?)place.With(v))];

    /// <summary>The variable of a method that stops and goes on that a field of its state machine is; null for any other field.</summary>
    public static Match? OfStateMachine(CodeMember field) => field.OfStateMachine && StateMachineField().Match(field.Name) is { Success: true } variable ? variable : null;

    // <name>5__2 is a local variable, <>3__name the argument as it was passed first, and a plain name an argument.
    [GeneratedRegex(@"^(<(?<local>[^<>]+)>5__\d+|<>3__(?<argument>.+)|(?<argument>[^<>]+)|<>.+)$", RegexOptions.ExplicitCapture)]
    private static partial Regex StateMachineField();
}
