// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Globalization;
using System.Reflection.Metadata.Ecma335;
using System.Text.RegularExpressions;
using DumpMiner.Analysis;
using DumpMiner.Rules;
using Microsoft.Diagnostics.Runtime;

namespace DumpMiner.Code;

/// <summary>Where a null or a zero was, for a reader.</summary>
internal sealed record ValueTrace
{
    public required string Expression { get; init; }

    public required string Method { get; init; }

    public required SourceLocation? Source { get; init; }

    public required IReadOnlyList<ValueSource> Sources { get; init; }

    public required string? From { get; init; }
}

/// <summary>Follows a null or a zero from the expression a statement used back to the place it came from, and names the places.</summary>
internal sealed partial class ValueTracer(CrashStack stack, CallSites calls, ExpressionReader expressions, OriginMatcher origins, SourceLines sources, IDataReader memory, bool zero)
{
    private const int MaxSteps = 24;

    // The names the compiler gives the types it makes for captured variables and for methods that stop and go on.
    private const string ClosureType = "<>c__DisplayClass";

    // Whether the last step reached where the value came from.
    private bool _ends;

    /// <summary>The places that held the value, the one used first.</summary>
    /// <param name="place">The expression.</param>
    /// <param name="frame">The position of the frame that ran it.</param>
    /// <param name="native">The value the failing instruction used; null when it was not read.</param>
    public ValueTrace Trace(CodePlace place, int frame, NativeValue? native)
    {
        List<ValueSource> found = [];
        CodePlace last = place;
        CodePlace? shown = null;
        (CodePlace Place, int Frame, NativeValue? Native)? at = (place, frame, native);
        for (int step = 0; at is { } here && step < MaxSteps; step++)
        {
            last = here.Place;

            // A reader knows the program's own code: a value that the library refused is shown as the program passed it.
            // What a method knows as this, its caller has a name for.
            if (shown is null && here.Place.Expression is not (ILChoice or ILConversion or ILAddress or ILIndirect) && !IsThis(here.Place) && IsProgram(here.Place.Scope))
            {
                shown = here.Place;
            }

            _ends = false;
            at = Step(here.Place, here.Frame, here.Native, found);
        }

        CodePlace used = shown ?? place;
        return new ValueTrace
        {
            Expression = Text(used, used.Expression, 0),
            Method = MethodName(used.Scope),
            Source = Location(used),
            Sources = found,
            From = _ends ? null : From(last),
        };
    }

    // What a variable whose origin is not known was written from.
    private string? From(CodePlace place)
    {
        CodePlace? written = place.Expression is ILLocal or ILArgument ? ExpressionReader.Sources(place) is [{ } only] ? only : null
            : place.Expression is ILCast or ILChoice ? place
            : null;
        string? text = written is { } from ? Text(from, from.Expression, 0) : null;
        return text is ['(', .. var inner, ')'] ? inner : text;
    }

    private SourceLocation? Location(CodePlace place)
    {
        ILMethod method = place.Scope.Flow.Method;
        return place.Expression.At is >= 0 and var at && at < method.Operations.Count
            ? sources.Find(method.Module, MetadataTokens.GetToken(method.Handle), method.Operations[at].Offset).Location
            : null;
    }

    private (CodePlace, int, NativeValue?)? Step(CodePlace place, int frame, NativeValue? native, List<ValueSource> found)
    {
        switch (place.Expression)
        {
            case ILConversion { Value: var value }:
                return (place.With(value), frame, native);
            case ILAddress { Of: var of }:
                return (place.With(of), frame, native);
            case ILIndirect { Address: var address }:
                return (place.With(address), frame, null);
            case ILCall { Arguments: [var converted] } call when ExpressionReader.IsConversion(call.Method):
                return (place.With(converted), frame, native);
            case ILChoice { Values: var values }:
                return Pick([.. values.Select(v => (CodePlace?)place.With(v))], native) is { } chosen ? (chosen, frame, native) : null;
            case ILArgument argument:
                return Argument(place, argument, frame, native, found);
            case ILLocal local:
                if (LocalName(place, local) is { } name)
                {
                    found.Add(new ValueSource { Kind = ValueSourceKind.Local, Name = name, Method = MethodName(place.Scope) });
                }

                return Pick(ExpressionReader.Sources(place), native) is { } written ? (written, frame, native) : null;
            case ILField field:
                return Field(place, field, null, frame, native, found);
            case ILElement element:
                found.Add(new ValueSource { Kind = ValueSourceKind.Element, Name = ElementName(place, element, native) });
                _ends = true;
                return null;
            case ILLength { Array: var array }:
                found.Add(new ValueSource { Kind = ValueSourceKind.Field, Name = "System.Array.Length", Holder = Holder(place.With(array)) });
                _ends = true;
                return null;
            case ILCall { Creates: false } call:
                return Returned(place, call, frame, native, found);
            case ILWritten { Call: var writer }:
                found.Add(new ValueSource { Kind = ValueSourceKind.Return, Name = MethodName(writer.Method) });
                _ends = true;
                return null;
            case ILCast { OrNull: true, Value: var value, Type: var type }:
                switch (expressions.Read(place.With(value)).IsMissing(memory, zero: false) ?? WasMissing(place.With(value), native))
                {
                    case true:
                        return (place.With(value), frame, native);
                    case false:
                        found.Add(new ValueSource { Kind = ValueSourceKind.Cast, Name = type.Name });
                        _ends = true;
                        return null;
                    default:
                        return null;
                }

            case ILCast { Value: var value }:
                return (place.With(value), frame, native);
            default:
                return null;
        }
    }

    // Whether the native code that tests an object for its type had a null there; null when the dump does not tell.
    private bool? WasMissing(CodePlace tested, NativeValue? native) => native is { Kind: NativeValueKind.Choice, Choices: var choices }
        ? choices.Where(c => c.Kind == NativeValueKind.Loaded && c.Now is not null && origins.Match(tested, c) >= Agreement.Fits).Select(static c => (bool?)(c.Now == 0)).FirstOrDefault()
        : null;

    private (CodePlace, int, NativeValue?)? Argument(CodePlace place, ILArgument argument, int frame, NativeValue? native, List<ValueSource> found)
    {
        ILMethod method = place.Scope.Flow.Method;
        IReadOnlyList<CodePlace?> written = ExpressionReader.Sources(place);
        PassedValue? passed = place.Scope.Caller is not null
            ? place.Scope.Passed(argument.Index) is { } inline ? new PassedValue(inline, frame, native) : null
            : calls.Passed(frame, argument.Index);

        // Of the library's methods, only the parameter that the program itself passed the value to means something to a reader.
        if (method.Parameter(argument.Index) is { Name: { Length: > 0 } name } && (IsProgram(place.Scope) || (passed is { } from && IsProgram(from.Place.Scope))))
        {
            found.Add(new ValueSource { Kind = ValueSourceKind.Argument, Name = name, Method = MethodName(place.Scope) });
        }

        return written is not [null] ? Pick(written, native) is { } chosen ? (chosen, frame, native) : null
            : passed is not { } given ? null
            : (given.Place, given.Frame, given.Native);
    }

    private (CodePlace, int, NativeValue?)? Returned(CodePlace place, ILCall call, int frame, NativeValue? native, List<ValueSource> found)
    {
        CodePlace simple = expressions.Simplify(place);
        if (simple.Expression is ILCall)
        {
            found.Add(new ValueSource { Kind = ValueSourceKind.Return, Name = MethodName(call.Method) });
            _ends = true;
            return null;
        }

        // A property or an indexer is only another name of what it reads; a method that returned the value held it too.
        if (call.Method.PropertyName is null)
        {
            found.Add(new ValueSource { Kind = ValueSourceKind.Return, Name = MethodName(call.Method) });
        }

        return simple.Expression is ILField field ? Field(simple, field, call.Method, frame, native, found) : (simple, frame, native);
    }

    private (CodePlace, int, NativeValue?)? Field(CodePlace place, ILField field, CodeMember? through, int frame, NativeValue? native, List<ValueSource> found)
    {
        string type = field.Field.Type[(field.Field.Type.LastIndexOf('+') + 1)..];
        if (type.StartsWith(ClosureType, StringComparison.Ordinal))
        {
            return Captured(place, field, frame, found);
        }

        if (type.StartsWith('<') && StateMachineField().Match(field.Field.Name) is { Success: true } variable)
        {
            // The variables of a method that stops and goes on are fields of its state machine.
            string method = MethodName(place.Scope);
            if (variable.Groups["local"].Success)
            {
                found.Add(new ValueSource { Kind = ValueSourceKind.Local, Name = variable.Groups["local"].Value, Method = method });
            }
            else if (variable.Groups["argument"].Success)
            {
                found.Add(new ValueSource { Kind = ValueSourceKind.Argument, Name = variable.Groups["argument"].Value, Method = method });
            }

            CodePlace?[] stored = [.. place.Scope.Flow.Stored(field.Target, field.Field).Select(v => (CodePlace?)place.With(v))];
            return Pick(stored, native) is { } written ? (written, frame, native) : null;
        }

        if (ElementOf(place, field) is { } element)
        {
            found.Add(new ValueSource { Kind = ValueSourceKind.Element, Name = element });
            _ends = true;
            return null;
        }

        string? property = through?.PropertyName is { } name && through.Type == field.Field.Type && name != field.Field.SourceName ? name : null;
        found.Add(new ValueSource
        {
            Kind = field.Target is null ? ValueSourceKind.Static : ValueSourceKind.Field,
            Name = $"{field.Field.Type}.{field.Field.SourceName}",
            Property = property,
            Holder = field.Target is { } target ? Holder(place.With(target)) : null,
        });
        _ends = true;
        return null;
    }

    // A captured variable is a field of an object that the method which declares the variable made.
    private (CodePlace, int, NativeValue?)? Captured(CodePlace place, ILField field, int frame, List<ValueSource> found)
    {
        found.Add(new ValueSource { Kind = ValueSourceKind.Captured, Name = field.Field.SourceName });
        ulong? closure = field.Target is { } target ? expressions.Read(place.With(target)).Object : null;
        List<(CodePlace Place, int Frame)> stored = [];
        for (int i = frame; i < stack.Frames.Count; i++)
        {
            if (stack.Frames[i].Flow is not { } flow)
            {
                continue;
            }

            var scope = new CodeScope(stack.Frames[i], flow);
            foreach ((ILExpression holder, ILExpression value) in flow.StoredIn(field.Field))
            {
                if (closure is not { } known || expressions.Read(new CodePlace(scope, holder)).Object is not { } other || known == other)
                {
                    stored.Add((new CodePlace(scope, value), i));
                }
            }
        }

        return stored is [var only] ? (only.Place, only.Frame, null) : null;
    }

    // The one of several places that the value came from: where the instruction got it, or the only one without a value.
    private CodePlace? Pick(IReadOnlyList<CodePlace?> places, NativeValue? native)
    {
        if (places is [var single])
        {
            return single;
        }

        List<CodePlace> possible = [.. places.OfType<CodePlace>()];
        if (native is not null)
        {
            possible = [.. possible.Where(p => origins.Match(p, native) != Agreement.Contradicts)];
            if (possible.Where(p => origins.Match(p, native) == Agreement.Agrees).ToList() is [var agrees])
            {
                return agrees;
            }
        }

        // A null in a variable that nothing wrote yet cannot be told from one that was written.
        return places.Contains(null) ? null : possible.Where(p => expressions.Read(p).IsMissing(memory, zero) != false).ToList() is [var missing] ? missing : null;
    }

    private string ElementName(CodePlace place, ILElement element, NativeValue? native)
    {
        IEnumerable<string> indexes = element.Indexes.Select((index, i) => expressions.Read(place.With(index)) is { Kind: DumpValueKind.Number } read
            ? read.AsNumber.ToString(CultureInfo.InvariantCulture)
            : i == 0 && element.Indexes.Length == 1 && IndexOf(place.With(element.Array), native) is { } traced ? traced.ToString(CultureInfo.InvariantCulture) : "?");
        return $"{CollectionName(place.With(element.Array))}[{string.Join(", ", indexes)}]";
    }

    // The index of the element that an instruction loaded, by its address.
    private long? IndexOf(CodePlace array, NativeValue? native)
    {
        while (native is { Kind: NativeValueKind.Choice })
        {
            native = native.Choices.FirstOrDefault(c => c.Kind == NativeValueKind.Loaded && c.Index is not null);
        }

        if (native is not { Kind: NativeValueKind.Loaded, Base.Now: { } start } || (native.Index is not null && native.Index.Now is null))
        {
            return null;
        }

        ulong address = start + (ulong)native.Displacement + ((native.Index?.Now ?? 0) * (ulong)native.Scale);
        ulong? known = expressions.Read(array).Object ?? start;
        return known is { } at && expressions.TypeAt(at) is { IsArray: true, ComponentSize: > 0 } type && address >= type.GetArrayElementAddress(at, 0)
            ? (long)(address - type.GetArrayElementAddress(at, 0)) / type.ComponentSize
            : null;
    }

    // An enumerator of a collection holds the element it stands at; the reader knows the collection.
    private string? ElementOf(CodePlace place, ILField field)
    {
        if (field.Field.PropertyName is null && !field.Field.Name.Contains("current", StringComparison.OrdinalIgnoreCase)
            || !field.Field.Type.StartsWith("System.", StringComparison.Ordinal) || !field.Field.Type.EndsWith("Enumerator", StringComparison.Ordinal) || field.Target is not { } enumerator)
        {
            return null;
        }

        CodePlace at = place.With(enumerator);
        for (int step = 0; step < MaxSteps && at.Expression is ILLocal or ILConversion; step++)
        {
            if (at.Expression is ILConversion { Value: var value })
            {
                at = at.With(value);
            }
            else if (ExpressionReader.Sources(at) is [{ } only])
            {
                at = only;
            }
            else
            {
                return null;
            }
        }

        if (at.Expression is not ILCall { Method.Name: "GetEnumerator" or "System.Collections.Generic.IEnumerable<T>.GetEnumerator", Arguments: [var collection] })
        {
            return null;
        }

        // The enumerator's index is already at the next element.
        DumpValue next = expressions.Read(place.With(enumerator)) is var holder ? expressions.Member(holder, "_index") : default;
        return $"{CollectionName(at.With(collection))}[{(next.Kind == DumpValueKind.Number ? (next.AsNumber - 1).ToString(CultureInfo.InvariantCulture) : "?")}]";
    }

    // What the reader knows a collection by: the field that holds it, else the variable or the method it came from.
    private string CollectionName(CodePlace place)
    {
        CodePlace at = place;
        for (int step = 0; step < MaxSteps; step++)
        {
            at = expressions.Simplify(at);
            switch (at.Expression)
            {
                case ILField { Target: { } target, Field: { IsField: true } inside } when inside.Type.StartsWith("System.Collections.", StringComparison.Ordinal):
                    at = at.With(target);
                    continue;
                case ILField { Field: var field }:
                    return $"{field.Type}.{field.SourceName}";
                case ILAddress { Of: var of }:
                    at = at.With(of);
                    continue;
                case ILConversion { Value: var value }:
                    at = at.With(value);
                    continue;
                case ILCast { Value: var value }:
                    at = at.With(value);
                    continue;
                case ILLocal or ILArgument when ExpressionReader.Sources(at) is [{ } only]:
                    at = only;
                    continue;
                case ILArgument argument when at.Scope.Caller is null && stack.Frames.Index().FirstOrDefault(f => ReferenceEquals(f.Item, at.Scope.Frame)) is var here
                    && calls.Passed(here.Index, argument.Index) is { } passed:
                    at = passed.Place;
                    continue;
                case ILCall { Creates: false, Method: var method }:
                    return $"{MethodName(method)}()";
                default:
                    return Text(at, at.Expression, 0);
            }
        }

        return Text(at, at.Expression, 0);
    }

    private ObjectRef? Holder(CodePlace place) => expressions.Read(place).Object is { } address && expressions.TypeAt(address) is { } type
        ? new ObjectRef { Address = Hex.Address(address), Type = type.DisplayName ?? HeapGraph.UnknownType }
        : null;

    private string? LocalName(CodePlace place, ILLocal local)
    {
        if (place.Scope.Caller is not null || !IsProgram(place.Scope))
        {
            return null;
        }

        ILFlow flow = place.Scope.Flow;
        return sources.LocalNames(place.Scope.Frame.Method, local.At >= 0 ? flow.Method.Operations[local.At].Offset : null)?.GetValueOrDefault(local.Index);
    }

    private static bool IsThis(CodePlace place) => place.Expression is ILArgument { Index: 0 } && !place.Scope.Flow.Method.Member.IsStatic;

    private static bool IsProgram(CodeScope scope) => scope.Caller is null
        ? CrashStack.IsProgram(scope.Frame)
        : RuleSupport.IsProgramFrame(scope.Flow.Method.Member.ToString(), ClrMapping.FileName(scope.Flow.Method.Module.Name));

    private static string MethodName(CodeScope scope) => MethodName(scope.Flow.Method.Member);

    // The definition's name, the same for every instantiation; of a method that stops and goes on, the source's own.
    private static string MethodName(CodeMember method) => Subject.Method(method.ToString()).Id;

    private string Text(CodePlace place, ILExpression expression, int depth)
    {
        if (depth > MaxSteps)
        {
            return "…";
        }

        switch (expression)
        {
            case ILArgument argument:
                return place.Scope.Passed(argument.Index) is { } passed ? Text(passed, passed.Expression, depth + 1) : place.Scope.Flow.Method.ArgumentName(argument.Index);
            case ILLocal local:
                return LocalName(place.With(local), local) ?? (ExpressionReader.Sources(place.With(local)) is [{ } only] ? Text(only, only.Expression, depth + 1) : "a variable");
            case ILAddress { Of: var of }:
                return Text(place, of, depth + 1);
            case ILIndirect { Address: var address }:
                return Text(place, address, depth + 1);
            case ILConversion { Value: var value }:
                return Text(place, value, depth + 1);
            case ILField { Target: var target, Field: var field }:
                string name = StateMachineField().Match(field.Name) is { Success: true } variable && field.Type.Contains("+<", StringComparison.Ordinal)
                    ? variable.Groups["local"].Success ? variable.Groups["local"].Value : variable.Groups["argument"].Value
                    : field.SourceName;
                string? holder = target is null ? ShortName(field.Type) : IsThis(place.With(target)) && place.Scope.Caller is null ? null
                    : field.Type.Contains(ClosureType, StringComparison.Ordinal) ? null : Text(place, target, depth + 1);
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
                return function.Name.Contains('<', StringComparison.Ordinal) ? "…" : function.Name;
            case ILCall { Creates: true, Method: var constructor }:
                return $"new {ShortName(constructor.Type)}(…)";
            case ILCall { Arguments: [var converted] } call when ExpressionReader.IsConversion(call.Method):
                return Text(place, converted, depth + 1);
            case ILCall { Method: var method, Arguments: var arguments }:
                string on = method.IsStatic || arguments.IsEmpty ? ShortName(method.Type) : Text(place, arguments[0], depth + 1);
                IEnumerable<string> rest = arguments.Skip(method.IsStatic ? 0 : 1).Select(a => Text(place, a, depth + 1));
                return method.PropertyName switch
                {
                    null => $"{on}.{method.Name}({string.Join(", ", rest)})",
                    "Item" or "Chars" => $"{on}[{string.Join(", ", rest)}]",
                    var property => on == "this" ? property : $"{on}.{property}",
                };
            case ILConstant { Value: null }:
                return "null";
            case ILConstant { Value: string text }:
                return $"\"{ObjectReader.Sanitize(text)}\"";
            case ILConstant { Value: var number }:
                return Convert.ToString(number, CultureInfo.InvariantCulture)!;
            case ILArithmetic { Left: var left, Right: { } right, Operation: var operation } when Operator(operation.Name!) is { } sign:
                return $"({Text(place, left, depth + 1)} {sign} {Text(place, right, depth + 1)})";
            case ILChoice { Values: var values }:
                // A delegate made once and kept in a field is one of two values, and neither has a name in the source.
                string[] texts = [.. values.Select(v => Text(place, v, depth + 1)).Distinct()];
                return texts is [var same] ? same : texts.Contains("…") ? "…" : $"({string.Join(" or ", texts)})";
            default:
                return "…";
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

    // The last part of a type's name, its own type parameters kept.
    private static string ShortName(string type)
    {
        int generic = type.IndexOf('<', StringComparison.Ordinal);
        int dot = type.LastIndexOf('.', generic < 0 ? type.Length - 1 : generic);
        return type[(dot + 1)..].Replace('+', '.');
    }

    // <name>5__2 is a local variable, <>3__name the argument as it was passed first, and a plain name an argument.
    [GeneratedRegex(@"^(<(?<local>[^<>]+)>5__\d+|<>3__(?<argument>.+)|(?<argument>[^<>]+)|<>.+)$", RegexOptions.ExplicitCapture)]
    private static partial Regex StateMachineField();
}
