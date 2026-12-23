// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Collections.Immutable;
using System.Reflection.Emit;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using DumpMiner.Analysis;
using DumpMiner.Dumps;
using Microsoft.Diagnostics.Runtime;

namespace DumpMiner.Code;

/// <summary>Reads what expressions of a method's code hold in the dump, looking through the properties and variables they go by.</summary>
internal sealed class ExpressionReader(DumpSession session, ClrRuntime runtime, CodeReader code)
{
    private const int MaxDepth = 10;

    // A longer method does more than give back a value it finds.
    private const int MaxGetterOperations = 64;

    private readonly IDataReader _memory = session.Target.DataReader;
    private readonly FieldSignatures _signatures = new(session);
    private readonly Dictionary<ILMethod, ILFlow?> _flows = [];
    private readonly Dictionary<ulong, ClrObject?> _objects = [];
    private readonly Dictionary<(CrashFrame Frame, int Index), ulong> _learned = [];

    /// <summary>
    /// Finds what the caller of a frame passed as an argument, for one that the frame no longer keeps; null when nothing
    /// looks for it.
    /// </summary>
    public Func<CrashFrame, int, CodePlace?>? Calls { get; set; }

    /// <summary>Keeps what the native code shows an argument of a frame was, for when the library does not read it.</summary>
    public void Learn(CrashFrame frame, int argument, ulong value) => _learned[(frame, argument)] = value;

    /// <summary>
    /// The place an expression reads its value from, written with the variables of the frame: through conversions, the
    /// arguments of called methods, and properties that only give back a field or an element.
    /// </summary>
    public CodePlace Simplify(CodePlace place) => Simplify(place, 0);

    /// <summary>The run of the method a call reaches, by the object it is called on; null when its IL is not read or the method is not known.</summary>
    public CodeScope? Enter(CodeScope caller, ILCall call)
    {
        if (caller.Depth >= MaxDepth)
        {
            return null;
        }

        ImmutableArray<CodePlace?> arguments = [.. call.Creates ? [null] : (ReadOnlySpan<CodePlace?>)[], .. call.Arguments.Select(a => (CodePlace?)new CodePlace(caller, a))];
        CodeMember? method = Reached(caller, call);
        if (call is { ByObject: true, Method.Name: "Invoke" } && MadeOf(new CodePlace(caller, call.Arguments[0]), 0) is (var function, var target))
        {
            method = function;
            arguments = function.IsStatic ? arguments.RemoveAt(0) : arguments.SetItem(0, target);
        }

        if (method is null || code.Method(method) is not { } body || body.ArgumentCount != arguments.Length)
        {
            return null;
        }

        if (!_flows.TryGetValue(body, out ILFlow? flow))
        {
            flow = ILFlow.Of(code, body);
            _flows.Add(body, flow);
        }

        return flow is null ? null : new CodeScope(caller, flow, arguments);
    }

    /// <summary>The expressions a method returns, one for each place it returns at.</summary>
    public static IEnumerable<CodePlace> Returned(CodeScope scope)
    {
        for (int i = 0; i < scope.Flow.Method.Operations.Count; i++)
        {
            if (scope.Flow.Method.Operations[i].Code == OpCodes.Ret && scope.Flow.Inputs(i) is [var value])
            {
                yield return new CodePlace(scope, value);
            }
        }
    }

    /// <summary>
    /// The expressions that the value of a variable or an argument came from, one for each that wrote it last; null for the
    /// value it had when the method started. Empty for any other expression.
    /// </summary>
    public static IReadOnlyList<CodePlace?> Sources(CodePlace place) => place.Expression is ILLocal or ILArgument
        ? [.. place.Scope.Flow.Values(place.Expression, Math.Max(place.Expression.At, 0)).Select(v => v is null ? (CodePlace?)null : place.With(v))]
        : [];

    /// <summary>What an expression holds in the dump, which may have been written since it was computed.</summary>
    public DumpValue Read(CodePlace place) => Read(place, 0);

    /// <summary>The type of the object at an address; null when no object starts there.</summary>
    public ClrType? TypeAt(ulong address) => ObjectAt(address)?.Type;

    /// <summary>What a field of a struct or an object holds, by the field's name.</summary>
    public DumpValue Member(DumpValue holder, string name)
    {
        ClrType? type = holder.Object is { } address ? TypeAt(address) : holder is { Kind: DumpValueKind.Struct, Type: var given } ? given : null;
        ClrInstanceField? field = type?.Fields.FirstOrDefault(f => f.Name == name);
        return field is null ? DumpValue.Unknown
            : Value(holder.Kind == DumpValueKind.Struct ? holder.Bits + (ulong)field.Offset : field.GetAddress(holder.Bits), field.ElementType, StructOf(field));
    }

    /// <summary>The field of a type, or of one it derives from, that a member names; null when the runtime does not list it.</summary>
    public static ClrInstanceField? Field(ClrType? type, CodeMember field)
    {
        for (; type is not null; type = type.BaseType)
        {
            if (field.Definition is ({ } module, { } reader, { Kind: HandleKind.FieldDefinition } handle)
                && type.Module?.Address == module.Address
                && type.MetadataToken == MetadataTokens.GetToken(reader.GetFieldDefinition((FieldDefinitionHandle)handle).GetDeclaringType()))
            {
                int token = MetadataTokens.GetToken(handle);
                return type.Fields.FirstOrDefault(f => f.Token == token);
            }
        }

        return null;
    }

    /// <summary>How far the field an expression reads is from the start of the object or struct that holds it; null when the runtime does not say.</summary>
    public int? OffsetOf(CodePlace place, ILField field)
    {
        ClrType? holder = field.Target is { } target ? Read(place.With(target)) switch
        {
            { Object: { } at } => TypeAt(at),
            { Kind: DumpValueKind.Struct, Type: { } type } => type,
            _ => null,
        } : null;
        return (Field(holder, field.Field) ?? Field(code.DeclaringType(field.Field), field.Field))?.Offset;
    }

    /// <summary>Where a static field is; null when the runtime has not made it, and for a field of each thread its own.</summary>
    public ulong? AddressOf(CodeMember field)
    {
        if (field is not { IsField: true, IsStatic: true, Definition: (_, _, var handle) } || code.DeclaringType(field) is not { } type)
        {
            return null;
        }

        int token = MetadataTokens.GetToken(handle);
        ClrStaticField? found = type.StaticFields.FirstOrDefault(f => f.Token == token);
        return runtime.AppDomains.Select(d => found?.GetAddress(d) ?? 0).FirstOrDefault(static a => a != 0) is not 0 and var address ? address : null;
    }

    // The method and the object that a delegate was made of, when the code that made it is in sight. Of a delegate that is
    // made once and kept, one of the values is the one that makes it.
    private static (CodeMember Method, CodePlace Target)? MadeOf(CodePlace place, int depth)
    {
        if (depth > MaxDepth)
        {
            return null;
        }

        return place.Expression switch
        {
            ILCall { Creates: true, Arguments: [var target, ILFunction { Method: var method }] } => (method, place.With(target)),
            ILChoice { Values: var values } => values.Select(v => MadeOf(place.With(v), depth + 1)).FirstOrDefault(static m => m is not null),
            ILArgument argument when place.Scope.Passed(argument.Index) is { } passed && Sources(place) is [null] => MadeOf(passed, depth + 1),
            ILLocal when Sources(place) is [{ } only] => MadeOf(only, depth + 1),
            ILConversion { Value: var value } => MadeOf(place.With(value), depth + 1),
            _ => null,
        };
    }

    private CodePlace Simplify(CodePlace place, int depth)
    {
        if (depth > MaxDepth)
        {
            return place;
        }

        switch (place.Expression)
        {
            case ILConversion { Value: var value, Boxes: false }:
                return Simplify(place.With(value), depth + 1);
            case ILArgument argument when place.Scope.Passed(argument.Index) is { } passed && Sources(place) is [null]:
                return Simplify(passed, depth + 1);
            case ILLocal when place.Scope.Caller is not null && Sources(place) is [{ } only]:
                return Simplify(only, depth + 1);
            case ILIndirect { Address: var address } when Simplify(place.With(address), depth + 1) is { Expression: ILAddress { Of: var of } } pointed:
                return pointed.With(of);
            case ILAddress { Of: var of } address:
                CodePlace held = Simplify(place.With(of), depth + 1);
                return held.With(address with { Of = held.Expression });
            case ILField { Target: { } target } field:
                CodePlace holder = Simplify(place.With(target), depth + 1);
                return holder.With(field with { Target = holder.Expression is ILAddress { Of: var pointedTo } ? pointedTo : holder.Expression });
            case ILElement element when Together(place, [element.Array, .. element.Indexes], depth) is (var scope, [var array, .. var indexes]):
                return new CodePlace(scope, element with { Array = array, Indexes = [.. indexes] });
            case ILLength length:
                CodePlace measured = Simplify(place.With(length.Array), depth + 1);
                return measured.With(length with { Array = measured.Expression });
            case ILCast cast:
                CodePlace inner = Simplify(place.With(cast.Value), depth + 1);
                return inner.With(cast with { Value = inner.Expression });
            case ILCall call:
                CodePlace? given = GivenBack(place, call, depth);
                return given ?? (Together(place, call.Arguments, depth) is var (from, arguments) ? new CodePlace(from, call with { Arguments = [.. arguments] }) : place);
            default:
                return place;
        }
    }

    // Several expressions of one place simplified: null when they no longer belong to one run of a method.
    private (CodeScope Scope, ILExpression[] Expressions)? Together(CodePlace place, ImmutableArray<ILExpression> expressions, int depth)
    {
        CodePlace[] simple = [.. expressions.Select(e => Simplify(place.With(e), depth + 1))];
        CodeScope[] scopes = [.. simple.Where(static s => s.Expression is not ILConstant).Select(static s => s.Scope).Distinct()];
        return scopes.Length > 1 ? null : (scopes is [var only] ? only : place.Scope, [.. simple.Select(static s => s.Expression)]);
    }

    // The field, the element or the argument that the method called only gives back, in the caller's terms.
    private CodePlace? GivenBack(CodePlace place, ILCall call, int depth)
    {
        if (call is { Creates: false, Method: var method } && IsConversion(method) && call.Arguments is [var converted])
        {
            return Simplify(place.With(converted), depth + 1);
        }

        if (call.Creates || call.Method.ReturnsNothing || Enter(place.Scope, call) is not { } callee || !OnlyReads(callee.Flow))
        {
            return null;
        }

        CodePlace? only = null;
        foreach (CodePlace returned in Returned(callee))
        {
            CodePlace simple = Simplify(returned, depth + 1);
            if (simple.Expression is ILField { Target: null })
            {
                // A static field is the same wherever it is read.
                simple = simple with { Scope = place.Scope };
            }

            if (ReferenceEquals(simple.Scope, callee) || simple.Expression is not (ILField or ILElement or ILArgument or ILLocal) || (only is { } other && !other.Is(simple)))
            {
                return null;
            }

            only = simple;
        }

        return only;
    }

    private static bool OnlyReads(ILFlow flow) => flow.Method.Operations.Count <= MaxGetterOperations && flow.Method.Operations.All(static o =>
        o.Code is { } code && code != OpCodes.Stfld && code != OpCodes.Stsfld && code != OpCodes.Stobj && code != OpCodes.Starg && code != OpCodes.Starg_S
        && code != OpCodes.Initobj && code != OpCodes.Calli && !code.Name!.StartsWith("stind", StringComparison.Ordinal) && !code.Name.StartsWith("stelem", StringComparison.Ordinal));

    /// <summary>
    /// Whether a call only gives back its argument in another form: a conversion between numbers whose types are structs of
    /// the library, or the cast that nothing checks, whose IL the compiler replaces.
    /// </summary>
    public static bool IsConversion(CodeMember method) => method.Name is "op_Implicit" or "op_Explicit"
        ? method.Type is "System.Decimal" or "System.Int128" or "System.UInt128" or "System.Half" or "System.Numerics.BigInteger"
        : method is { Name: "As", Type: "System.Runtime.CompilerServices.Unsafe" };

    // A method that never returns null, though its IL does not show it.
    private static bool AlwaysReturns(CodeMember method) => method is { Name: "GetType", Type: "System.Object" } or { Name: "GetTypeFromHandle", Type: "System.Type" }
        or { Name: "FastAllocateString", Type: "System.String" };

    // The method that runs when the call is made: an override of the one it names, by the object.
    private CodeMember? Reached(CodeScope caller, ILCall call)
    {
        if (!call.Method.IsVirtual || !call.ByObject)
        {
            return call.Method;
        }

        DumpValue target = call.Arguments.IsEmpty ? default : Read(new CodePlace(caller, call.Arguments[0]), caller.Depth);
        return target.Object is { } address && TypeAt(address) is { } type ? code.Override(call.Method, type) : null;
    }

    private DumpValue Read(CodePlace place, int depth)
    {
        if (depth > MaxDepth)
        {
            return DumpValue.Unknown;
        }

        switch (place.Expression)
        {
            case ILConstant { Value: null }:
                return DumpValue.Null;
            case ILConstant { Value: long number }:
                return DumpValue.Number(number);
            case ILConstant { Value: string }:
                return DumpValue.Something;
            case ILArgument or ILLocal:
                return Variable(place, depth);
            case ILAddress { Of: var of }:
                // The address of a struct is read as the struct.
                return Read(place.With(of), depth + 1);
            case ILIndirect { Address: var address }:
                return Read(place.With(address), depth + 1) is { Kind: DumpValueKind.Struct } pointed ? pointed : DumpValue.Unknown;
            case ILField { Target: null, Field: var field }:
                return AddressOf(field) is { } at ? Value(at, field.ValueType.Kind, null) : DumpValue.Unknown;
            case ILField { Target: { } target, Field: var field }:
                return Field(Read(place.With(target), depth + 1), field);
            case ILElement { Array: var array, Indexes: [var index] }:
                return Element(Read(place.With(array), depth + 1), Read(place.With(index), depth + 1));
            case ILLength { Array: var measured }:
                return Read(place.With(measured), depth + 1).Object is { } length && ObjectAt(length) is { IsArray: true } counted
                    ? DumpValue.Number(counted.AsArray().Length) : DumpValue.Unknown;
            case ILCast { Value: var value } cast:
                return Cast(Read(place.With(value), depth + 1), cast);
            case ILConversion { Value: var converted, Boxes: var boxes }:
                DumpValue from = Read(place.With(converted), depth + 1);
                return boxes && (from.Kind == DumpValueKind.Number || (from.Kind == DumpValueKind.Struct && !IsNullable(from.Type))) ? DumpValue.Something : from;
            case ILArithmetic { Left: var left, Right: { } right, Operation: var operation }:
                return Compute(operation, Read(place.With(left), depth + 1), Read(place.With(right), depth + 1));
            case ILChoice { Values: var values }:
                DumpValue[] all = [.. values.Select(v => Read(place.With(v), depth + 1)).Distinct()];
                return all is [var same] ? same : DumpValue.Unknown;
            case ILCall { Creates: true, Method.OfStruct: false }:
                return DumpValue.Something;
            case ILCall { Method: var made } when AlwaysReturns(made):
                return DumpValue.Something;
            case ILCall { Creates: false } call:
                return Call(place, call, depth);
            default:
                return DumpValue.Unknown;
        }
    }

    // A variable as the library reads it where the frame stopped; one it does not read, by the expression that wrote it.
    private DumpValue Variable(CodePlace place, int depth)
    {
        if (place.Scope.Caller is null && place.Scope.Frame.Variable(place.Expression) is { Kind: not DumpValueKind.Unknown } read)
        {
            return read;
        }

        if (place is { Scope.Caller: null, Expression: ILArgument { Index: var learned } } && _learned.TryGetValue((place.Scope.Frame, learned), out ulong value))
        {
            return DumpValue.Reference(value);
        }

        return Sources(place) switch
        {
            [{ } only] => Read(only, depth + 1),
            [null] when place.Expression is ILArgument argument
                && (place.Scope.Caller is null ? Calls?.Invoke(place.Scope.Frame, argument.Index) : place.Scope.Passed(argument.Index)) is { } passed => Read(passed, depth + 1),
            _ => DumpValue.Unknown,
        };
    }

    private DumpValue Call(CodePlace place, ILCall call, int depth)
    {
        if (IsConversion(call.Method) && call.Arguments is [var number])
        {
            return Read(place.With(number), depth + 1);
        }

        if (Enter(place.Scope, call) is not { } callee || !OnlyReads(callee.Flow))
        {
            return DumpValue.Unknown;
        }

        DumpValue[] returned = [.. Returned(callee).Select(r => Read(r, depth + 1)).Distinct()];
        return returned is [var only] ? only : DumpValue.Unknown;
    }

    // A variable or a register can hold any number, which must not be taken for an object.
    private ClrObject? ObjectAt(ulong address)
    {
        if (!_objects.TryGetValue(address, out ClrObject? found))
        {
            found = ObjectReader.At(runtime.Heap, address)?.Object;
            _objects.Add(address, found);
        }

        return found;
    }

    private ClrType? StructOf(ClrField field) => field.ElementType == ClrElementType.Struct ? _signatures.TypeOf(field) : null;

    private DumpValue Field(DumpValue holder, CodeMember field)
    {
        if (holder.Object is { } address)
        {
            return Field(TypeAt(address), field) is { } found ? Value(found.GetAddress(address), found.ElementType, StructOf(found)) : DumpValue.Unknown;
        }

        return holder is { Kind: DumpValueKind.Struct, Bits: var at } && Field(holder.Type ?? code.DeclaringType(field), field) is { } inner
            ? Value(at + (ulong)inner.Offset, inner.ElementType, StructOf(inner))
            : DumpValue.Unknown;
    }

    private DumpValue Element(DumpValue array, DumpValue index)
    {
        if (array.Object is not { } address || index.Kind != DumpValueKind.Number || ObjectAt(address) is not { IsArray: true } found)
        {
            return DumpValue.Unknown;
        }

        ClrArray elements = found.AsArray();
        return elements.Rank == 1 && index.AsNumber is >= 0 and var at && at < elements.Length && found.Type?.ComponentType is { } type
            ? Value(found.Type.GetArrayElementAddress(address, (int)at), type.ElementType, type)
            : DumpValue.Unknown;
    }

    // What memory of a type holds; for a struct, where it is.
    private DumpValue Value(ulong address, ClrElementType kind, ClrType? type)
    {
        if (address == 0)
        {
            return DumpValue.Unknown;
        }

        if (ObjectReader.IsReference(kind))
        {
            return _memory.ReadPointer(address, out ulong reference) ? DumpValue.Reference(reference) : DumpValue.Unknown;
        }

        if (kind == ClrElementType.Struct)
        {
            return new DumpValue(DumpValueKind.Struct, address, type);
        }

        Span<byte> bytes = stackalloc byte[sizeof(ulong)];
        return kind switch
        {
            ClrElementType.Boolean or ClrElementType.UInt8 => Bits(1, bytes) ? DumpValue.Number(bytes[0]) : DumpValue.Unknown,
            ClrElementType.Int8 => Bits(1, bytes) ? DumpValue.Number((sbyte)bytes[0]) : DumpValue.Unknown,
            ClrElementType.Char or ClrElementType.UInt16 => Bits(2, bytes) ? DumpValue.Number(BitConverter.ToUInt16(bytes)) : DumpValue.Unknown,
            ClrElementType.Int16 => Bits(2, bytes) ? DumpValue.Number(BitConverter.ToInt16(bytes)) : DumpValue.Unknown,
            ClrElementType.UInt32 => Bits(4, bytes) ? DumpValue.Number(BitConverter.ToUInt32(bytes)) : DumpValue.Unknown,
            ClrElementType.Int32 => Bits(4, bytes) ? DumpValue.Number(BitConverter.ToInt32(bytes)) : DumpValue.Unknown,
            ClrElementType.Int64 or ClrElementType.UInt64 => Bits(8, bytes) ? DumpValue.Number(BitConverter.ToInt64(bytes)) : DumpValue.Unknown,
            ClrElementType.NativeInt or ClrElementType.NativeUInt => _memory.ReadPointer(address, out ulong native) ? DumpValue.Number((long)native) : DumpValue.Unknown,
            _ => DumpValue.Unknown,
        };

        bool Bits(int size, Span<byte> into) => _memory.Read(address, into[..size]) == size;
    }

    private DumpValue Cast(DumpValue value, ILCast cast)
    {
        if (!cast.OrNull || value.Object is not { } address)
        {
            return value;
        }

        // Only the type itself and those it derives from are compared: whether it implements an interface is not read.
        for (ClrType? type = TypeAt(address); type is not null; type = type.BaseType)
        {
            if (type.Name == cast.Type.Name)
            {
                return value;
            }
        }

        return cast.ToPlainClass ? DumpValue.Null : DumpValue.Unknown;
    }

    private static DumpValue Compute(OpCode operation, DumpValue left, DumpValue right)
    {
        if (left.Kind != DumpValueKind.Number || right.Kind != DumpValueKind.Number)
        {
            return DumpValue.Unknown;
        }

        (long a, long b) = (left.AsNumber, right.AsNumber);
        return unchecked(operation.Name switch
        {
            "add" or "add.ovf" or "add.ovf.un" => DumpValue.Number(a + b),
            "sub" or "sub.ovf" or "sub.ovf.un" => DumpValue.Number(a - b),
            "mul" or "mul.ovf" or "mul.ovf.un" => DumpValue.Number(a * b),
            "div" when b is not (0 or -1) => DumpValue.Number(a / b),
            "rem" when b is not (0 or -1) => DumpValue.Number(a % b),
            "and" => DumpValue.Number(a & b),
            "or" => DumpValue.Number(a | b),
            _ => DumpValue.Unknown,
        });
    }

    private static bool IsNullable(ClrType? type) => type?.Name?.StartsWith("System.Nullable<", StringComparison.Ordinal) == true;
}
