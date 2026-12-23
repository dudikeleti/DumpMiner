// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Collections.Immutable;
using System.Reflection.Emit;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using DumpMiner.Analysis;
using Microsoft.Diagnostics.Runtime;
using OperandType = System.Reflection.Emit.OperandType;

namespace DumpMiner.Code;

/// <summary>
/// What each operation of a method's IL takes from the evaluation stack, as expressions, and which operations wrote the
/// value a variable has at a place in the method.
/// </summary>
internal sealed class ILFlow
{
    // A method with more operations is generated code, whose statements nobody reads.
    private const int MaxOperations = 20_000;

    private readonly CodeReader _reader;
    private readonly ImmutableArray<ILExpression>[] _inputs;
    private readonly List<int>[] _before;

    private ILFlow(CodeReader reader, ILMethod method)
    {
        _reader = reader;
        Method = method;
        _inputs = new ImmutableArray<ILExpression>[method.Operations.Count];
        _before = new List<int>[method.Operations.Count];
        Link();
        Run();
    }

    public ILMethod Method { get; }

    /// <summary>The flow of a method; null for one too long to follow.</summary>
    public static ILFlow? Of(CodeReader reader, ILMethod method) => method.Operations.Count <= MaxOperations ? new ILFlow(reader, method) : null;

    /// <summary>What the operation at a position takes from the stack, first pushed first; empty for one that no path reaches.</summary>
    public ImmutableArray<ILExpression> Inputs(int index) => _inputs[index].IsDefault ? [] : _inputs[index];

    /// <summary>The call an operation makes; null for any other operation.</summary>
    public ILCall? CallAt(int index) => Method.Operations[index] is { Code: { } code } operation && !_inputs[index].IsDefault
        && (code == OpCodes.Call || code == OpCodes.Callvirt || code == OpCodes.Newobj) && _reader.Member(Method, (int)operation.Operand) is { } member
            ? new ILCall(index, member, _inputs[index]) { Creates = code == OpCodes.Newobj, ByObject = code == OpCodes.Callvirt }
            : null;

    /// <summary>The field an operation reads, writes or takes the address of; null for any other operation.</summary>
    public CodeMember? FieldAt(int index) => Method.Operations[index] is { Code.OperandType: OperandType.InlineField } operation ? _reader.Member(Method, (int)operation.Operand) : null;

    /// <summary>Whether control can reach <paramref name="to"/> from the operation at <paramref name="from"/> without passing it again.</summary>
    public bool Reaches(int from, int to)
    {
        HashSet<int> seen = [];
        Stack<int> open = new([to]);
        while (open.TryPop(out int at))
        {
            foreach (int before in _before[at])
            {
                if (before == from)
                {
                    return true;
                }

                if (seen.Add(before))
                {
                    open.Push(before);
                }
            }
        }

        return false;
    }

    /// <summary>Whether control gets to an operation only when a value was found to be null.</summary>
    public bool RunsWhenNull(int index, ILExpression value)
    {
        for (int at = index, steps = 0; steps <= Method.Operations.Count && _before[at] is [var before]; at = before, steps++)
        {
            if (Method.Operations[before] is not { Code: { FlowControl: FlowControl.Cond_Branch } code } || Inputs(before) is not [var tested])
            {
                continue;
            }

            bool whenTrue = code.Name!.StartsWith("brtrue", StringComparison.Ordinal) != (at == before + 1);
            if (ILExpression.Same(tested.Unconverted, value))
            {
                return !whenTrue;
            }

            bool? equal = tested switch
            {
                ILArithmetic { Operation.Name: "ceq", Left: var left, Right: ILConstant { Value: null } } when ILExpression.Same(left.Unconverted, value) => true,
                ILArithmetic { Operation.Name: "cgt.un", Left: var left, Right: ILConstant { Value: null } } when ILExpression.Same(left.Unconverted, value) => false,
                _ => null,
            };
            if (equal is { } isNull)
            {
                return isNull == whenTrue;
            }
        }

        return false;
    }

    /// <summary>
    /// The values that a local variable or an argument can have where the operation at <paramref name="index"/> starts: one for
    /// each operation that wrote it last on some path, and null for the value the method started with.
    /// </summary>
    public IReadOnlyList<ILExpression?> Values(ILExpression variable, int index)
    {
        List<ILExpression?> values = [];
        HashSet<int> seen = [];
        Stack<int> open = new([index]);
        bool fromStart = false;
        while (open.TryPop(out int at))
        {
            if (at == 0)
            {
                fromStart = true;
            }

            foreach (int before in _before[at])
            {
                if (!seen.Add(before))
                {
                    continue;
                }

                (bool written, ILExpression? value, bool certain) = Write(before, variable);
                if (written)
                {
                    values.Add(value);
                }

                if (!written || !certain)
                {
                    open.Push(before);
                }
            }
        }

        if (fromStart)
        {
            values.Add(null);
        }

        return values;
    }

    /// <summary>The values that the method stores where one of its arguments points to.</summary>
    public IEnumerable<ILExpression> StoredThrough(int argument)
    {
        for (int i = 0; i < Method.Operations.Count; i++)
        {
            if (Method.Operations[i].Code is not { } code || _inputs[i] is not { IsDefaultOrEmpty: false } inputs || inputs[0] is not ILArgument { Index: var index } || index != argument)
            {
                continue;
            }

            if (code == OpCodes.Initobj)
            {
                yield return new ILConstant(i, null);
            }
            else if (inputs.Length == 2 && (code == OpCodes.Stobj || code.Name!.StartsWith("stind", StringComparison.Ordinal)))
            {
                yield return inputs[1];
            }
        }
    }

    /// <summary>The objects whose field the method writes, each with the value it stores there.</summary>
    public IEnumerable<(ILExpression Holder, ILExpression Value)> StoredIn(CodeMember field)
    {
        for (int i = 0; i < Method.Operations.Count; i++)
        {
            if (Method.Operations[i].Code == OpCodes.Stfld && Inputs(i) is [var holder, var value] && FieldAt(i)?.Is(field) == true)
            {
                yield return (holder, value);
            }
        }
    }

    /// <summary>The values that the method stores in a field of an object it reaches as <paramref name="target"/>, wherever it does.</summary>
    public IEnumerable<ILExpression> Stored(ILExpression? target, CodeMember field)
    {
        for (int i = 0; i < Method.Operations.Count; i++)
        {
            if (Method.Operations[i].Code is { } code && (code == OpCodes.Stfld || code == OpCodes.Stsfld) && !_inputs[i].IsDefaultOrEmpty
                && _reader.Member(Method, (int)Method.Operations[i].Operand)?.Is(field) == true && (code == OpCodes.Stsfld || ILExpression.Same(_inputs[i][0], target)))
            {
                yield return _inputs[i][^1];
            }
        }
    }

    // What an operation writes to a variable, if it does, and whether it always does.
    private (bool Written, ILExpression? Value, bool Certain) Write(int index, ILExpression variable)
    {
        if (Method.Operations[index].Code is not { } code || _inputs[index].IsDefaultOrEmpty)
        {
            return default;
        }

        ImmutableArray<ILExpression> inputs = _inputs[index];
        if ((variable is ILLocal { Index: var local } && Kind(code) == VariableUse.StoreLocal && Variable(index) == local)
            || (variable is ILArgument { Index: var argument } && Kind(code) == VariableUse.StoreArgument && Variable(index) == argument))
        {
            return (true, inputs[0], true);
        }

        for (int i = 0; i < inputs.Length; i++)
        {
            if (inputs[i] is not ILAddress { Of: var of } || !ILExpression.Same(of, variable))
            {
                continue;
            }

            if (CallAt(index) is { } call)
            {
                int parameter = call.Method.IsStatic || call.Creates ? i : i - 1;
                if (parameter < 0)
                {
                    // A struct's constructor called on the variable makes its value; other methods of a struct may change it.
                    return call.Method.IsConstructor ? (true, call with { Creates = true, Arguments = call.Arguments.RemoveAt(0) }, true) : default;
                }

                return call.Method.Parameters[parameter] is { IsRef: true } passed ? (true, new ILWritten(index, call, i), passed.IsOut) : default;
            }

            if (i == 0 && code == OpCodes.Initobj)
            {
                return (true, new ILConstant(index, null), true);
            }

            if (i == 0 && inputs.Length == 2 && (code == OpCodes.Stobj || code.Name!.StartsWith("stind", StringComparison.Ordinal)))
            {
                return (true, inputs[1], true);
            }
        }

        return default;
    }

    private void Link()
    {
        IReadOnlyList<ILOperation> operations = Method.Operations;
        for (int i = 0; i < operations.Count; i++)
        {
            _before[i] = [];
        }

        for (int i = 0; i < operations.Count; i++)
        {
            if (i + 1 < operations.Count && !EndsPath(operations[i].Code))
            {
                _before[i + 1].Add(i);
            }

            foreach (int target in operations[i].Targets)
            {
                if (Method.IndexOf(target) is >= 0 and var index && operations[index].Offset == target)
                {
                    _before[index].Add(i);
                }
            }
        }

        // Any operation of a protected region may throw, and its handler goes on with the variables as they were then.
        foreach (ExceptionRegion region in Method.Regions)
        {
            int start = Method.IndexOf(region.TryOffset);
            int end = Method.IndexOf(region.TryOffset + region.TryLength - 1);
            foreach (int entry in region.Kind == ExceptionRegionKind.Filter ? (ReadOnlySpan<int>)[region.FilterOffset, region.HandlerOffset] : [region.HandlerOffset])
            {
                if (Method.IndexOf(entry) is >= 0 and var handler && start >= 0)
                {
                    for (int i = start; i <= end; i++)
                    {
                        _before[handler].Add(i);
                    }
                }
            }
        }
    }

    private static bool EndsPath(OpCode? code) => code is null
        || code.Value.FlowControl is FlowControl.Return or FlowControl.Throw || code == OpCodes.Br || code == OpCodes.Br_S || code == OpCodes.Leave || code == OpCodes.Leave_S;

    // One pass over the operations in order is enough: a branch back finds an empty stack (ECMA-335 III.1.7.5), and code
    // that only a later branch reaches starts with one.
    private void Run()
    {
        IReadOnlyList<ILOperation> operations = Method.Operations;
        Dictionary<int, ImmutableStack<ILExpression>> entries = [];
        foreach (ExceptionRegion region in Method.Regions)
        {
            if (region.Kind is ExceptionRegionKind.Catch or ExceptionRegionKind.Filter)
            {
                entries[region.HandlerOffset] = [new ILOther(Method.IndexOf(region.HandlerOffset))];
            }

            if (region.Kind == ExceptionRegionKind.Filter)
            {
                entries[region.FilterOffset] = [new ILOther(Method.IndexOf(region.FilterOffset))];
            }
        }

        ImmutableStack<ILExpression>? stack = [];
        for (int i = 0; i < operations.Count; i++)
        {
            ILOperation operation = operations[i];
            if (entries.TryGetValue(operation.Offset, out ImmutableStack<ILExpression>? entry))
            {
                stack = stack is null ? entry : Merge(i, stack, entry);
            }

            stack ??= [];
            if (operation.Code is not { } code)
            {
                stack = null;
                continue;
            }

            CodeMember? member = code.OperandType is OperandType.InlineField or OperandType.InlineMethod ? _reader.Member(Method, (int)operation.Operand) : null;
            int takes = Takes(code, operation, member);
            var inputs = new ILExpression[takes];
            for (int input = takes - 1; input >= 0; input--)
            {
                // Code that does not verify, or a member that is not found, can leave the stack short.
                inputs[input] = stack.IsEmpty ? new ILOther(i) : stack.Peek();
                stack = stack.IsEmpty ? stack : stack.Pop();
            }

            _inputs[i] = [.. inputs];
            foreach (ILExpression pushed in Pushes(i, code, operation, member, _inputs[i]))
            {
                stack = stack.Push(pushed);
            }

            foreach (int target in operation.Targets)
            {
                ImmutableStack<ILExpression> passed = code == OpCodes.Leave || code == OpCodes.Leave_S ? [] : stack;
                if (target > operation.Offset)
                {
                    entries[target] = entries.TryGetValue(target, out ImmutableStack<ILExpression>? other) ? Merge(Method.IndexOf(target), other, passed) : passed;
                }
            }

            if (EndsPath(code))
            {
                stack = null;
            }
        }
    }

    private static ImmutableStack<ILExpression> Merge(int at, ImmutableStack<ILExpression> left, ImmutableStack<ILExpression> right)
    {
        ILExpression[] first = [.. left.Reverse()];
        ILExpression[] second = [.. right.Reverse()];
        ImmutableStack<ILExpression> merged = [];
        for (int i = 0; i < Math.Min(first.Length, second.Length); i++)
        {
            merged = merged.Push(ILExpression.Same(first[i], second[i])
                ? first[i]
                : new ILChoice(at, [.. Values(first[i]), .. Values(second[i]).Where(v => !Values(first[i]).Any(f => ILExpression.Same(f, v)))]));
        }

        return merged;

        static ImmutableArray<ILExpression> Values(ILExpression value) => value is ILChoice choice ? choice.Values : [value];
    }

    private int Takes(OpCode code, ILOperation operation, CodeMember? member)
    {
        if (code == OpCodes.Ret)
        {
            return Method.Member.ReturnsNothing ? 0 : 1;
        }

        if (code == OpCodes.Calli)
        {
            return CallSite(operation) is (var parameters, _) ? parameters + 1 : 1;
        }

        if (code.StackBehaviourPop == StackBehaviour.Varpop)
        {
            return member is null ? 0 : member.Parameters.Length + (code == OpCodes.Newobj || member.IsStatic ? 0 : 1);
        }

        return code.StackBehaviourPop switch
        {
            StackBehaviour.Pop0 => 0,
            StackBehaviour.Pop1 or StackBehaviour.Popi or StackBehaviour.Popref => 1,
            StackBehaviour.Popref_popi_popi or StackBehaviour.Popref_popi_popi8 or StackBehaviour.Popref_popi_popr4 or StackBehaviour.Popref_popi_popr8
                or StackBehaviour.Popref_popi_popref or StackBehaviour.Popref_popi_pop1 or StackBehaviour.Popi_popi_popi => 3,
            _ => 2,
        };
    }

    private (int Parameters, bool Returns)? CallSite(ILOperation operation)
    {
        try
        {
            EntityHandle handle = MetadataTokens.EntityHandle((int)operation.Operand);
            if (handle.Kind != HandleKind.StandaloneSignature || !TokenLookup.Has(Method.Reader, (int)operation.Operand))
            {
                return null;
            }

            MethodSignature<DeclaredType> signature = Method.Reader.GetStandaloneSignature((StandaloneSignatureHandle)handle)
                .DecodeMethodSignature(new DeclaredTypes(Method.Reader, Method.Reader.GetMethodDefinition(Method.Handle), Method.Module), null);
            return (signature.ParameterTypes.Length + (signature.Header.IsInstance ? 1 : 0), signature.ReturnType.Kind != ClrElementType.Void);
        }
        catch (BadImageFormatException)
        {
            return null;
        }
    }

    private ImmutableArray<ILExpression> Pushes(int at, OpCode code, ILOperation operation, CodeMember? member, ImmutableArray<ILExpression> inputs)
    {
        if (code == OpCodes.Dup)
        {
            return [inputs[0], inputs[0]];
        }

        if (code == OpCodes.Calli)
        {
            return CallSite(operation) is { Returns: true } ? [new ILOther(at)] : [];
        }

        if (code == OpCodes.Newobj)
        {
            return [member is null ? new ILOther(at) : new ILCall(at, member, inputs) { Creates = true }];
        }

        if (code == OpCodes.Call || code == OpCodes.Callvirt)
        {
            return member is null or { ReturnsNothing: true } ? []
                : member.OfArray && member.Name == "Get" ? [new ILElement(at, inputs[0], inputs[1..])]
                : member.OfArray && member.Name == "Address" ? [new ILAddress(at, new ILElement(at, inputs[0], inputs[1..]))]
                : [new ILCall(at, member, inputs) { ByObject = code == OpCodes.Callvirt }];
        }

        if (code.StackBehaviourPush == StackBehaviour.Push0)
        {
            return [];
        }

        return [Pushed(at, code, operation, member, inputs)];
    }

    private ILExpression Pushed(int at, OpCode code, ILOperation operation, CodeMember? member, ImmutableArray<ILExpression> inputs)
    {
        switch (Kind(code))
        {
            case VariableUse.LoadArgument:
                return new ILArgument(at, Variable(at));
            case VariableUse.LoadLocal:
                return new ILLocal(at, Variable(at));
            case VariableUse.ArgumentAddress:
                return new ILAddress(at, new ILArgument(at, Variable(at)));
            case VariableUse.LocalAddress:
                return new ILAddress(at, new ILLocal(at, Variable(at)));
        }

        string name = code.Name!;
        if (name.StartsWith("ldc.i4", StringComparison.Ordinal))
        {
            return new ILConstant(at, code.OperandType != OperandType.InlineNone ? operation.Operand : code == OpCodes.Ldc_I4_M1 ? -1L : code.Value - (long)OpCodes.Ldc_I4_0.Value);
        }

        if (member is not null && (code == OpCodes.Ldftn || code == OpCodes.Ldvirtftn))
        {
            return new ILFunction(at, member);
        }

        if (member is { IsField: true })
        {
            ILField field = new(at, code == OpCodes.Ldsfld || code == OpCodes.Ldsflda ? null : Pointed(inputs[0]), member);
            return code == OpCodes.Ldfld || code == OpCodes.Ldsfld ? field : new ILAddress(at, field);
        }

        if (code == OpCodes.Ldnull || code == OpCodes.Ldc_I8 || code == OpCodes.Ldc_R4 || code == OpCodes.Ldc_R8 || code == OpCodes.Ldstr)
        {
            return new ILConstant(at, code == OpCodes.Ldnull ? null
                : code == OpCodes.Ldc_I8 ? operation.Operand
                : code == OpCodes.Ldc_R4 ? (double)BitConverter.Int32BitsToSingle((int)operation.Operand)
                : code == OpCodes.Ldc_R8 ? BitConverter.Int64BitsToDouble(operation.Operand)
                : TokenLookup.Has(Method.Reader, (int)operation.Operand)
                    ? Method.Reader.GetUserString(MetadataTokens.UserStringHandle((int)operation.Operand & 0xFFFFFF))
                    : string.Empty);
        }

        if (code == OpCodes.Isinst || code == OpCodes.Castclass)
        {
            return Cast(at, inputs[0], (int)operation.Operand, code == OpCodes.Isinst);
        }

        if (code == OpCodes.Unbox_Any)
        {
            // Of a class it is a cast; of a struct it reads the value in the box.
            return _reader.Type(Method, (int)operation.Operand) is { Kind: ClrElementType.Class } ? Cast(at, inputs[0], (int)operation.Operand, orNull: false) : new ILConversion(at, inputs[0]);
        }

        if (code == OpCodes.Unbox)
        {
            return new ILAddress(at, new ILConversion(at, inputs[0]));
        }

        if (code == OpCodes.Box || name.StartsWith("conv.", StringComparison.Ordinal))
        {
            return new ILConversion(at, inputs[0]) { Boxes = code == OpCodes.Box };
        }

        if (code == OpCodes.Ldlen)
        {
            return new ILLength(at, inputs[0]);
        }

        if (code == OpCodes.Ldelema)
        {
            return new ILAddress(at, new ILElement(at, inputs[0], [inputs[1]]));
        }

        if (name.StartsWith("ldelem", StringComparison.Ordinal))
        {
            return new ILElement(at, inputs[0], [inputs[1]]);
        }

        if (code == OpCodes.Ldobj || name.StartsWith("ldind", StringComparison.Ordinal))
        {
            return inputs[0] is ILAddress { Of: var of } ? of : new ILIndirect(at, inputs[0]);
        }

        return code.StackBehaviourPop switch
        {
            StackBehaviour.Pop1_pop1 => new ILArithmetic(at, code, inputs[0], inputs[1]),
            StackBehaviour.Pop1 when code == OpCodes.Neg || code == OpCodes.Not => new ILArithmetic(at, code, inputs[0], null),
            _ => new ILOther(at),
        };
    }

    private ILExpression Cast(int at, ILExpression value, int token, bool orNull) => _reader.Type(Method, token) is { } type
        ? new ILCast(at, value, type, orNull) { ToPlainClass = _reader.IsPlainClass(Method, token) }
        : new ILOther(at);

    // A field reached through the address of a struct is a field of the struct itself.
    private static ILExpression Pointed(ILExpression target) => target is ILAddress { Of: var of } ? of : target;

    // The variable an operation loads or stores: in its operand, or in the operation code itself.
    private int Variable(int index)
    {
        OpCode code = Method.Operations[index].Code!.Value;
        return code.OperandType == OperandType.InlineNone ? code.Name![^1] - '0' : (int)Method.Operations[index].Operand;
    }

    private static VariableUse Kind(OpCode code) => code.Name! switch
    {
        ['l', 'd', 'a', 'r', 'g', 'a', ..] => VariableUse.ArgumentAddress,
        ['l', 'd', 'l', 'o', 'c', 'a', ..] => VariableUse.LocalAddress,
        ['l', 'd', 'a', 'r', 'g', ..] => VariableUse.LoadArgument,
        ['l', 'd', 'l', 'o', 'c', ..] => VariableUse.LoadLocal,
        ['s', 't', 'a', 'r', 'g', ..] => VariableUse.StoreArgument,
        ['s', 't', 'l', 'o', 'c', ..] => VariableUse.StoreLocal,
        _ => VariableUse.None,
    };

    private enum VariableUse
    {
        None,
        LoadArgument,
        LoadLocal,
        ArgumentAddress,
        LocalAddress,
        StoreArgument,
        StoreLocal,
    }
}
