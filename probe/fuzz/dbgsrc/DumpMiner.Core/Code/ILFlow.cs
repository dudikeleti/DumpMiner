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
    private const int MaxTests = 4;

    // What reads a field and gives it back.
    private const int MaxGetter = 4;

    private readonly CodeReader _reader;
    private readonly ImmutableArray<ILExpression>[] _inputs;
    private readonly bool[] _leaves;
    private readonly List<int>[] _before;
    private int[]? _meetings;
    private (int Branch, int After, ILExpression Value, bool IsSet)[]? _tests;
    private int[]? _returns;
    private bool[]? _throws;
    private (List<int>[] Before, List<int>[] After)? _ways;
    private bool[][]? _live;

    private ILFlow(CodeReader reader, ILMethod method)
    {
        _reader = reader;
        Method = method;
        _inputs = new ImmutableArray<ILExpression>[method.Operations.Count];
        _leaves = new bool[method.Operations.Count];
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
            ? Call(index, code, member, _inputs[index])
            : null;

    /// <summary>The field an operation reads, writes or takes the address of; null for any other operation.</summary>
    public CodeMember? FieldAt(int index) => Method.Operations[index] is { Code.OperandType: OperandType.InlineField } operation ? _reader.Member(Method, (int)operation.Operand) : null;

    /// <summary>
    /// The position of the first branch after a position, when a statement is not over there: values that it needs later are on the
    /// evaluation stack. The JIT computes them before it tests anything, and its map from machine code to IL gives only the test
    /// to the statement, so that what they were computed with looks like a part of the code before. Null where there is no such branch.
    /// </summary>
    public int? OpenBranch(int start)
    {
        for (int i = start; i < _leaves.Length && (i == start || (HasStack(i) && !IsMeeting(i))); i++)
        {
            if (Method.Operations[i] is { Code: { } code, Targets.IsEmpty: false })
            {
                return _leaves[i] && code.FlowControl == FlowControl.Cond_Branch ? i : null;
            }
        }

        return null;
    }

    /// <summary>
    /// Whether an operation is of a statement with such a branch (<see cref="OpenBranch"/>): the map gives none of its code but the
    /// test to the statement, and leaves the rest to whatever machine code is before it.
    /// </summary>
    public bool IsOfOpenStatement(int index) => OpenBranch(StatementStart(index)) is not null;

    /// <summary>The first operation of the statement that an operation is of: nothing is on the evaluation stack there.</summary>
    public int StatementStart(int index)
    {
        while (HasStack(index))
        {
            index--;
        }

        return index;
    }

    /// <summary>Whether what the statement of an operation computes goes to a variable.</summary>
    public bool IsStored(int index)
    {
        while (index + 1 < _leaves.Length && HasStack(index + 1))
        {
            index++;
        }

        return Method.Operations[index].Code?.Name is ['s', 't', 'l', 'o', 'c', ..] or ['s', 't', 'a', 'r', 'g', ..];
    }

    /// <summary>The first operation of the code that an operation is in, which runs from there to it without a branch.</summary>
    public int BlockStart(int index)
    {
        while (OnlyBefore(index) == index - 1 && index > 0 && Method.Operations[index - 1].Targets.IsEmpty)
        {
            index--;
        }

        return index;
    }

    /// <summary>
    /// Whether an operation is of a test that only chooses a value, and the code at another one gives one of those values. The JIT
    /// makes one statement of the test and the values then, without a branch: that of one of the values, to which its map
    /// gives the code of the test as well (optIfConvert).
    /// </summary>
    public bool IsTestOfValue(int operation, int start)
    {
        int value = BlockStart(start);
        return operation < value && TestFrom(operation) is { } test && Values(test, 0)?.Contains(value) == true;

        // Where the values start that a test chooses from, those of the tests that it leads to among them; null when it decides more.
        List<int>? Values(int branch, int tests)
        {
            List<int> found = [];
            foreach (int next in After(branch).Where(a => a != MeetingAfter(branch)))
            {
                if ((IsValue(next) ? [next] : tests < MaxTests && TestFrom(next) is { } further ? Values(further, tests + 1) : null) is not { } values)
                {
                    return null;
                }

                found.AddRange(values);
            }

            return found;
        }

        // The branch at the end of the test that an operation is of.
        int? TestFrom(int at)
        {
            while (Method.Operations[at].Targets.IsEmpty)
            {
                at++;
                if (at == _leaves.Length || !HasStack(at) || IsMeeting(at))
                {
                    return null;
                }
            }

            return Method.Operations[at].Code is { FlowControl: FlowControl.Cond_Branch } code && code != OpCodes.Switch ? at : null;
        }
    }

    // Whether the code from an operation to where ways meet or part does no more than to compute a value, with one field at most.
    private bool IsValue(int start)
    {
        int fields = 0;
        for (int i = start; ; i++)
        {
            ILOperation operation = Method.Operations[i];
            if (EndsPath(operation.Code))
            {
                return operation.Code is { FlowControl: not FlowControl.Throw };
            }

            bool isField = operation.Code == OpCodes.Ldfld || (CallAt(i) is { Creates: false, Method: { MayInline: true } called }
                && (_reader.Method(called) is { Operations.Count: var count } ? count <= MaxGetter : called.PropertyName is not null));
            if (isField ? ++fields > 1 : !operation.Targets.IsEmpty || operation.Code is not { StackBehaviourPop: StackBehaviour.Pop0 or StackBehaviour.Pop1 or StackBehaviour.Pop1_pop1 } code
                || code == OpCodes.Box || code == OpCodes.Stsfld)
            {
                return false;
            }

            if (IsMeeting(i + 1))
            {
                return true;
            }
        }
    }

    // Whether something is on the evaluation stack before an operation.
    private bool HasStack(int index) => _leaves[index] || !Inputs(index).IsEmpty;

    /// <summary>Whether control does not always come to an operation from the same one: where ways through the method start, meet or go around.</summary>
    public bool IsMeeting(int index) => OnlyBefore(index) < 0;

    /// <summary>
    /// The operations that end the method, but for those that only a call to a method that always throws leads to: such code
    /// is there for the compiler's sake.
    /// </summary>
    public IReadOnlyList<int> Returns => _returns ??= [.. Enumerable.Range(0, Method.Operations.Count).Where(i => Method.Operations[i].Code == OpCodes.Ret && Comes(i, true, static (_, _) => true))];

    /// <summary>
    /// The first operation that every way on from a branch comes to; -1 when they end without one. What an exception does
    /// is left out.
    /// </summary>
    public int MeetingAfter(int branch) => (_meetings ??= Meetings())[branch];

    /// <summary>
    /// Which variables an operation, or one that runs after it, still reads the value of: the arguments, and the local
    /// variables after them.
    /// </summary>
    public ReadOnlySpan<bool> LiveAt(int index) => (_live ??= Live())[index];

    /// <summary>Whether an argument or a local variable is read at an operation, or after it before it gets another value.</summary>
    public bool IsLiveAt(int index, ILExpression variable) => LiveAt(index)[variable is ILArgument { Index: var argument } ? argument : Method.ArgumentCount + ((ILLocal)variable).Index];

    /// <summary>Whether control can reach <paramref name="to"/> from the operation at <paramref name="from"/> without passing it again, nor <paramref name="without"/>.</summary>
    public bool Reaches(int from, int to, int without = -1)
    {
        HashSet<int> seen = [without];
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

    /// <summary>
    /// Whether control can go from the operation at <paramref name="from"/> on to the statement of the one at <paramref name="to"/>
    /// through nothing that is sure to need machine code of its own, nor through <paramref name="without"/>.
    /// </summary>
    public bool RunsOnTo(int from, int to, int without)
    {
        int start = StatementStart(to);
        HashSet<int> seen = [without];
        Stack<int> open = new(start == without ? [] : [start]);
        while (open.TryPop(out int at))
        {
            foreach (int before in _before[at])
            {
                if (seen.Add(before) && !NeedsCode(before))
                {
                    if (before == from)
                    {
                        return true;
                    }

                    open.Push(before);
                }
            }
        }

        return false;

        // A write to an object, a test, or a call that the JIT cannot put into the method. What anything else computes can turn out
        // to be there already, or not to be needed.
        bool NeedsCode(int index) => Method.Operations[index].Code is not { } code
            || (code.FlowControl == FlowControl.Call ? CallAt(index) is not { Creates: false, Method.MayInline: true } : code.FlowControl is not (FlowControl.Next or FlowControl.Branch or FlowControl.Meta))
            || code.Name is ['s', 't', 'f' or 's' or 'e' or 'i' or 'o', ..] or "cpobj" or "cpblk" or "initblk";
    }

    /// <summary>Whether every way to <paramref name="to"/> passes the operation at <paramref name="at"/> before.</summary>
    public bool IsPassedBefore(int at, int to) => at == 0 || !Reaches(0, to, without: at);

    /// <summary>
    /// The operations that can run after one and before the method stopped, but for ways that come to the first again.
    /// </summary>
    /// <param name="from">The position of the first operation; -1 for the start of the method.</param>
    /// <param name="stopped">The operations that the method can have stopped at; null when nothing tells.</param>
    /// <param name="inCall">Whether it stopped in a method that it called.</param>
    public IEnumerable<int> Between(int from, (int Start, int End)? stopped, bool inCall = false)
    {
        int count = Method.Operations.Count;
        (List<int>[] before, List<int>[] after) = _ways ??= Ways();
        bool[] later = Closure(from < 0 ? [0] : after[from], after);
        IEnumerable<int> follow = Enumerable.Range(0, count).Where(i => later[i]);
        if (stopped is not (var start, var end))
        {
            return follow;
        }

        int[] stops = [.. Enumerable.Range(start, end - start).Where(i => later[i] && i != from && MayStop(Method.Operations[i].Code))];
        bool[] earlier = Closure(stops.SelectMany(i => before[i]), before);
        return follow.Where(i => earlier[i]);

        bool MayStop(OpCode? code) => code is { FlowControl: FlowControl.Call or FlowControl.Throw }
            || (!inCall && code?.Name is { } name && (name.Contains("fld", StringComparison.Ordinal) || name.Contains("ind", StringComparison.Ordinal) || name.Contains("elem", StringComparison.Ordinal)
                || name.Contains("obj", StringComparison.Ordinal) || name.StartsWith("div", StringComparison.Ordinal) || name.StartsWith("rem", StringComparison.Ordinal) || name is "ldlen" or "ldvirtftn" or "unbox" or "unbox.any" or "castclass"));

        bool[] Closure(IEnumerable<int> starts, List<int>[] next)
        {
            bool[] reached = new bool[count];
            Stack<int> open = new(starts);
            while (open.TryPop(out int at))
            {
                if (at != from && !reached[at])
                {
                    reached[at] = true;
                    next[at].ForEach(open.Push);
                }
            }

            return reached;
        }

        // The operations before and after each one, those of finally blocks on the way as well.
        (List<int>[], List<int>[]) Ways()
        {
            List<int>[] before = [.. _before.Select(static b => b.ToList())];
            List<int>[] after = [.. Enumerable.Range(0, count).Select(static _ => new List<int>())];
            foreach ((int to, List<int> ends) in AfterFinally())
            {
                before[to].AddRange(ends);
            }

            for (int i = 0; i < count; i++)
            {
                before[i].ForEach(b => after[b].Add(i));
            }

            return (before, after);
        }
    }

    /// <summary>
    /// Whether control can come to <paramref name="to"/> from the start of the method without passing <paramref name="at"/>.
    /// An operation in a catch block counts as one that it can come to, and no other effect of an exception is followed.
    /// </summary>
    public bool ComesBefore(int to, int at) => at != 0 && (HandlersOf(to).Any(static r => IsCatch(r)) || Comes(to, false, (_, after) => after != at));

    /// <summary>Whether every way from the start of the method to an operation goes on from a branch that tells something of a value it tests.</summary>
    /// <param name="index">The operation.</param>
    /// <param name="tells">Whether a value tells it, by whether the branch found it to be something other than null, false or zero.</param>
    public bool IsAlwaysTold(int index, Func<ILExpression, bool, bool> tells)
    {
        _tests ??= [.. from branch in Enumerable.Range(0, Method.Operations.Count)
                       where Method.Operations[branch].Code is { FlowControl: FlowControl.Cond_Branch }
                       from after in After(branch)
                       let told = Tested(branch, after)
                       where told is not null
                       select (branch, after, told.Value.Value, told.Value.IsSet)];
        return Array.Exists(_tests, t => tells(t.Value, t.IsSet) && !Comes(index, true, (from, after) => from != t.Branch || after != t.After));
    }

    // Whether an operation calls a method that never returns. The framework also has methods that only throw because the
    // runtime puts code of its own in their place, so there the name has to say it as well.
    private bool Throws(int index) { if (Method.Member.Name == Environment.GetEnvironmentVariable("DMDBG10") && CallAt(index) is { } x) { Console.Error.WriteLine($"  throws? {index} {x.Method} def {x.Method.Definition is not null} virt {x.Method.IsVirtual} code {Method.Operations[index].Code} ret {(x.Method.Definition is null ? null : _reader.Method(x.Method)?.CanReturn)}"); } return Throws1(index); }

    private bool Throws1(int index) => Method.Operations[index].Code == OpCodes.Call && CallAt(index) is { Method: { IsVirtual: false, Definition: (var module, _, _) } called }
        && (CodeReader.IsOfProgram(module) || called.Name.Contains("Throw", StringComparison.Ordinal)) && _reader.Method(called) is { CanReturn: false };

    private IEnumerable<ExceptionRegion> HandlersOf(int index) => Method.Regions.Where(r => IsIn(index, r.HandlerOffset, r.HandlerLength));

    private bool IsIn(int index, int start, int length) => Method.Operations[index].Offset is var offset && offset >= start && offset < start + length;

    private static bool IsCatch(ExceptionRegion region) => region.Kind is ExceptionRegionKind.Catch or ExceptionRegionKind.Filter;

    // Whether control can come to an operation from the start of the method by the steps that are allowed, from one operation
    // to another. With exceptions, any operation of a protected region can lead to the block that catches one. That a finally
    // block runs for an exception matters only to what is in it: the code after it does not run then.
    private bool Comes(int to, bool withExceptions, Func<int, int, bool> allows)
    {
        ExceptionRegion[] caught = withExceptions ? [.. Method.Regions.Where(IsCatch).Union(HandlersOf(to))] : [];
        Dictionary<int, List<int>> afterFinally = AfterFinally();
        HashSet<int> seen = [0];
        Stack<int> open = new([0]);
        while (open.TryPop(out int from))
        {
            if (from == to)
            {
                return true;
            }

            foreach (int after in Next(from).Concat(caught.Where(r => IsIn(from, r.TryOffset, r.TryLength)).SelectMany(EntriesOf)))
            {
                if (allows(from, after) && seen.Add(after))
                {
                    open.Push(after);
                }
            }
        }

        return false;

        // What leaves a protected region runs its finally block first.
        IEnumerable<int> Next(int index)
        {
            ILOperation operation = Method.Operations[index];
            return operation.Code == OpCodes.Endfinally ? afterFinally.Where(a => a.Value.Contains(index)).Select(static a => a.Key)
                : operation.Code == OpCodes.Leave || operation.Code == OpCodes.Leave_S ? [Method.IndexOf(Leaves(operation).Select(static r => r.HandlerOffset).FirstOrDefault(operation.Targets[0]))]
                : (_throws ??= [.. Enumerable.Range(0, Method.Operations.Count).Select(Throws)])[index] ? []
                : After(index);
        }
    }

    /// <summary>Whether control gets to an operation only when a value was found to be null.</summary>
    public bool RunsWhenNull(int index, ILExpression value) =>
        Conditions(index).Where(c => ILExpression.Same(c.Value, value)).Select(static c => !c.IsSet).FirstOrDefault();

    /// <summary>
    /// What the method found out on the only way that leads to an operation, the last first: values that it tested, and
    /// whether each was something other than null, false or zero.
    /// </summary>
    /// <param name="index">The operation.</param>
    /// <param name="from">The operation that control came from; -1 when it is not known.</param>
    public IEnumerable<(ILExpression Value, bool IsSet)> Conditions(int index, int from = -1)
    {
        for (int at = index, steps = 0; steps <= Method.Operations.Count; steps++)
        {
            int before = steps == 0 && from >= 0 ? from : OnlyBefore(at);
            if (before < 0)
            {
                yield break;
            }

            if (Tested(before, at) is { } tested)
            {
                yield return tested;
            }

            at = before;
        }
    }

    // The one operation that control comes to another from; -1 for the method's first, which the caller comes to as well.
    private int OnlyBefore(int index) => index > 0 && _before[index] is [var only] ? only : -1;

    // What a branch tells of the value or the comparison that it tests when control goes on to an operation.
    private (ILExpression Value, bool IsSet)? Tested(int branch, int to)
    {
        if (Method.Operations[branch] is not { Code: { FlowControl: FlowControl.Cond_Branch } code, Targets: [var target] } || Method.IndexOf(target) == branch + 1)
        {
            return null;
        }

        string name = code.Name!.Split('.')[0];
        (OpCode? compares, bool whenTrue) = name switch
        {
            "brtrue" => ((OpCode?)null, true),
            "brfalse" => (null, false),
            "beq" => (OpCodes.Ceq, true),
            "bne" => (OpCodes.Ceq, false),
            "blt" => (OpCodes.Clt, true),
            "bge" => (OpCodes.Clt, false),
            "bgt" => (OpCodes.Cgt, true),
            "ble" => (OpCodes.Cgt, false),
            _ => (null, false),
        };
        if (code.Name.Contains(".un", StringComparison.Ordinal) && name != "bne")
        {
            // Numbers without a sign, and fractions that are none, compare another way.
            return null;
        }

        ILExpression? value = (Inputs(branch), compares) switch
        {
            ([var single], null) => single,
            ([var first, var second], { } compared) => new ILArithmetic(branch, compared, first, second),
            _ => null,
        };
        if (value is null)
        {
            return null;
        }

        bool set = whenTrue != (to == branch + 1);
        while (value.Unconverted is ILArithmetic { Operation.Name: "ceq" or "cgt.un", Left: var left, Right: ILConstant { Value: null or 0L } } comparison)
        {
            set ^= comparison.Operation.Name == "ceq";
            value = left;
        }

        return (value.Unconverted, set);
    }

    /// <summary>
    /// The values that a local variable or an argument can have where the operation at <paramref name="index"/> starts: one for
    /// each operation that wrote it last on some path, and null for the value the method started with.
    /// </summary>
    /// <param name="variable">The variable.</param>
    /// <param name="index">The operation.</param>
    /// <param name="impossible">Whether a value that a branch tested cannot have been, or not have been, null, false or zero there: then the branch went another way.</param>
    public IReadOnlyList<ILExpression?> Values(ILExpression variable, int index, Func<ILExpression, bool, bool>? impossible = null)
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
                if ((impossible is not null && Tested(before, at) is (var tested, var set) && impossible(tested, set)) || !seen.Add(before))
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

    /// <summary>
    /// Whether a variable has had one value since it had any: an argument that nothing writes, or a local variable that one
    /// operation writes, once.
    /// </summary>
    public bool HasOneValue(ILExpression variable)
    {
        int[] writes = [.. Enumerable.Range(0, Method.Operations.Count).Where(i => Write(i, variable).Written)];
        return variable is ILArgument ? writes is [] : variable is ILLocal && writes is [var only] && !Reaches(only, only);
    }

    /// <summary>Whether the method makes a value of a variable from the one it had, as in <c>node = node.Next</c>.</summary>
    public bool StepsOn(ILExpression variable) => Enumerable.Range(0, Method.Operations.Count)
        .Any(i => Write(i, variable).Value?.Variables.Any(v => ILExpression.Same(v, variable)) == true);

    /// <summary>
    /// Whether a handler can read a variable that the method writes once at most. The JIT keeps such a one on the stack, and in a
    /// register as long as it needs that for nothing else.
    /// </summary>
    public bool IsKeptForHandlers(ILExpression variable) => Enumerable.Range(0, Method.Operations.Count).Count(i => Writes(i, variable)) <= (variable is ILArgument ? 0 : 1)
        && Method.Regions.SelectMany(EntriesOf).Any(i => IsLiveAt(i, variable));

    /// <summary>Whether an operation writes a variable.</summary>
    public bool Writes(int index, ILExpression variable) => Write(index, variable).Written;

    /// <summary>Whether the method takes the address of a variable, so that other code can write it.</summary>
    public bool IsAddressed(ILExpression variable) => Enumerable.Range(0, Method.Operations.Count).Any(i => Method.Operations[i].Code is { } code
        && (variable is ILLocal { Index: var local } ? Kind(code) == VariableUse.LocalAddress && Variable(i) == local
            : variable is ILArgument { Index: var argument } && Kind(code) == VariableUse.ArgumentAddress && Variable(i) == argument));

    /// <summary>The value of a local variable that only one operation writes; null for any other variable.</summary>
    public ILExpression? OnlyValue(ILExpression variable) => variable is ILLocal
        ? Enumerable.Range(0, Method.Operations.Count).Select(i => Write(i, variable)).Where(static w => w.Written).Take(2).ToList() is [var only] ? only.Value : null
        : null;

    /// <summary>The values that the method, or one that it passes the reference on to, stores where one of its arguments points to.</summary>
    public IEnumerable<ILExpression> StoredThrough(int argument)
    {
        for (int i = 0; i < Method.Operations.Count; i++)
        {
            if (Method.Operations[i].Code is not { } code || _inputs[i] is not { IsDefaultOrEmpty: false } inputs)
            {
                continue;
            }

            if (CallAt(i) is { } call)
            {
                for (int input = 0; input < inputs.Length; input++)
                {
                    if (IsReference(inputs[input]) && PassedAs(call, input) is { IsRef: true })
                    {
                        yield return new ILWritten(i, call, input);
                    }
                }
            }
            else if (code == OpCodes.Initobj && IsReference(inputs[0]))
            {
                yield return new ILConstant(i, null);
            }
            else if (inputs.Length == 2 && (code == OpCodes.Stobj || code.Name!.StartsWith("stind", StringComparison.Ordinal)) && IsReference(inputs[0]))
            {
                yield return inputs[1];
            }
        }

        // A method such as Unsafe.As gives back the reference that it got.
        bool IsReference(ILExpression expression) => expression is ILArgument { Index: var index } ? index == argument : expression is ILCall { Creates: false, Arguments: var given } && given.Any(IsReference);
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

    /// <summary>
    /// The values that a field of the state machine can have where an operation starts, in a method that stops and goes on:
    /// those that it stored there last, in the same run or before it stopped.
    /// </summary>
    public IReadOnlyList<ILExpression> StoredLast(int index, CodeMember field)
    {
        int[] stops = [.. Enumerable.Range(0, Method.Operations.Count).Where(i =>
            CallAt(i)?.Method.Name is "AwaitUnsafeOnCompleted" or "AwaitOnCompleted" || (Method.Operations[i].Code == OpCodes.Stfld && FieldAt(i)?.Name == "<>2__current"))];
        List<ILExpression> values = [];
        HashSet<int> seen = [];
        Stack<int> open = new([index]);
        while (open.TryPop(out int at))
        {
            // The method goes on at its start.
            foreach (int before in at == 0 ? [.. _before[at], .. stops] : _before[at])
            {
                if (!seen.Add(before))
                {
                    continue;
                }

                if (Method.Operations[before].Code == OpCodes.Stfld && Inputs(before) is [ILArgument { Index: 0 }, var value] && FieldAt(before)?.Is(field) == true)
                {
                    values.Add(value);
                }
                else
                {
                    open.Push(before);
                }
            }
        }

        return values;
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
                // A struct's constructor called on the variable makes its value; other methods of a struct may change it.
                return PassedAs(call, i) is not { } passed ? call.Making is { } made ? (true, made, true) : default
                    : passed.IsRef ? (true, new ILWritten(index, call, i), passed.IsOut) : default;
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

    // The parameter that an input of a call is for; null for the object that the method is called on.
    private static CodeParameter? PassedAs(ILCall call, int input) =>
        (call.Method.IsStatic || call.Creates ? input : input - 1) is >= 0 and var parameter ? call.Method.Parameters[parameter] : null;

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
            foreach (int entry in EntriesOf(region))
            {
                if (entry >= 0 && start >= 0)
                {
                    for (int i = start; i <= end; i++)
                    {
                        _before[entry].Add(i);
                    }
                }
            }
        }
    }

    // The first operation of a region's handler, and of the filter that decides whether it runs.
    private int[] EntriesOf(ExceptionRegion region) => region.Kind == ExceptionRegionKind.Filter ? [Method.IndexOf(region.FilterOffset), Method.IndexOf(region.HandlerOffset)] : [Method.IndexOf(region.HandlerOffset)];

    private bool[][] Live()
    {
        int count = Method.Operations.Count;
        int variables = Method.ArgumentCount + Method.Locals.Length;
        var live = new bool[count][];
        for (int i = 0; i < count; i++)
        {
            live[i] = new bool[variables];
        }

        // The variable that an operation stores to, or -1, and those that it gives a whole new value by their addresses.
        int[] stores = new int[count];
        Array.Fill(stores, -1);
        var fills = new List<int>?[count];
        HashSet<int> addresses = [];
        HashSet<int> followed = [];

        // What reads through an address that goes elsewhere is not known.
        HashSet<int> always = [];
        for (int i = 0; i < count; i++)
        {
            switch (Use(i))
            {
                case (VariableUse.LoadArgument or VariableUse.LoadLocal, var variable):
                    live[i][variable] = true;
                    break;
                case (VariableUse.StoreArgument or VariableUse.StoreLocal, var variable):
                    stores[i] = variable;
                    break;
                case (VariableUse.ArgumentAddress or VariableUse.LocalAddress, _):
                    addresses.Add(i);
                    break;
            }
        }

        for (int i = 0; i < count; i++)
        {
            ImmutableArray<ILExpression> inputs = _inputs[i].IsDefault ? [] : _inputs[i];
            for (int j = 0; j < inputs.Length; j++)
            {
                if (inputs[j] is not ILAddress { At: var address } || !addresses.Contains(address))
                {
                    continue;
                }

                int variable = Use(address).Variable;
                if (!followed.Add(address) || Through(i, j) is not { } writes)
                {
                    always.Add(variable);
                }
                else if (writes)
                {
                    (fills[i] ??= []).Add(variable);
                }
                else
                {
                    live[i][variable] = true;
                }
            }
        }

        always.UnionWith(addresses.Except(followed).Select(a => Use(a).Variable));
        foreach (bool[] at in live)
        {
            foreach (int variable in always)
            {
                at[variable] = true;
            }
        }

        Dictionary<int, List<int>> blocks = AfterFinally();
        HashSet<int> handlers = [.. Method.Regions.SelectMany(EntriesOf)];
        Stack<int> open = new(Enumerable.Range(0, count));
        while (open.TryPop(out int at))
        {
            foreach (int before in blocks.TryGetValue(at, out List<int>? ends) ? _before[at].Concat(ends) : _before[at])
            {
                // An operation that throws may not have written yet.
                List<int>? filled = handlers.Contains(at) ? null : fills[before];
                bool changed = false;
                for (int v = 0; v < variables; v++)
                {
                    if (live[at][v] && !live[before][v] && v != stores[before] && filled?.Contains(v) != true)
                    {
                        live[before][v] = changed = true;
                    }
                }

                if (changed)
                {
                    open.Push(before);
                }
            }
        }

        return live;

        (VariableUse Kind, int Variable) Use(int index)
        {
            if (Method.Operations[index].Code is not { } code || Kind(code) is not (not VariableUse.None and var kind))
            {
                return default;
            }

            int variable = Variable(index) + (kind is VariableUse.LoadLocal or VariableUse.LocalAddress or VariableUse.StoreLocal ? Method.ArgumentCount : 0);
            return variable < variables ? (kind, variable) : default;
        }

        // Whether an operation gives the variable, whose address is one of its inputs, a whole new value, or only reads or
        // changes it; null when it keeps the address.
        bool? Through(int index, int input)
        {
            if (CallAt(index) is { } call)
            {
                return PassedAs(call, input) is not { } passed ? call.Method.IsConstructor : passed.IsRef ? passed.IsOut : null;
            }

            return Method.Operations[index].Code switch
            {
                { } code when code == OpCodes.Initobj || (input == 0 && (code == OpCodes.Stobj || code.Name!.StartsWith("stind", StringComparison.Ordinal))) => true,
                { } code when code == OpCodes.Ldobj || code == OpCodes.Ldfld || code == OpCodes.Ldflda || (input == 0 && code == OpCodes.Stfld) || code.Name!.StartsWith("ldind", StringComparison.Ordinal) => false,
                _ => null,
            };
        }
    }

    // Where control goes on after a finally block, with the ends of the blocks that it comes from: at the next such block that
    // the code leaves, and at last where it wanted to go.
    private Dictionary<int, List<int>> AfterFinally()
    {
        Dictionary<int, List<int>> from = [];
        foreach (ILOperation leave in Method.Operations.Where(static o => o.Code == OpCodes.Leave || o.Code == OpCodes.Leave_S))
        {
            ExceptionRegion[] left = [.. Leaves(leave)];
            for (int i = 0; i < left.Length; i++)
            {
                ExceptionRegion block = left[i];
                int to = Method.IndexOf(i + 1 < left.Length ? left[i + 1].HandlerOffset : leave.Targets[0]);
                if (!from.TryGetValue(to, out List<int>? ends))
                {
                    from.Add(to, ends = []);
                }

                ends.AddRange(Enumerable.Range(0, Method.Operations.Count).Where(o => Method.Operations[o] is { Code: { } code, Offset: var offset } && code == OpCodes.Endfinally
                    && offset >= block.HandlerOffset && offset < block.HandlerOffset + block.HandlerLength));
            }
        }

        return from;
    }

    // The regions whose finally blocks run when the code leaves them here, from the innermost to the outermost.
    private IEnumerable<ExceptionRegion> Leaves(ILOperation leave)
    {
        return Method.Regions.Where(r => r.Kind == ExceptionRegionKind.Finally && IsIn(leave.Offset, r) && !IsIn(leave.Targets[0], r));

        static bool IsIn(int offset, ExceptionRegion region) => offset >= region.TryOffset && offset < region.TryOffset + region.TryLength;
    }

    // The operations that control goes to from one, exceptions aside.
    private List<int> After(int index)
    {
        List<int> after = index + 1 < Method.Operations.Count && !EndsPath(Method.Operations[index].Code) ? [index + 1] : [];
        after.AddRange(Method.Operations[index].Targets.Select(Method.IndexOf).Where(static t => t >= 0));
        return after;
    }

    // The nearest operation after each one that lies on every way to an end of the method: the dominators of the graph with
    // its edges turned around, as Cooper, Harvey and Kennedy compute them.
    private int[] Meetings()
    {
        int count = Method.Operations.Count;
        List<int>[] after = new List<int>[count + 1];
        List<int>[] before = new List<int>[count + 1];
        for (int i = 0; i <= count; i++)
        {
            before[i] = [];
        }

        for (int i = 0; i < count; i++)
        {
            after[i] = After(i) is { Count: > 0 } next ? next : [count];
            after[i].ForEach(a => before[a].Add(i));
        }

        // From the end of the method backwards, each operation after all that lead to it.
        int[] order = new int[count + 1];
        Array.Fill(order, -1);
        List<int> ordered = [];
        Stack<(int At, int Next)> open = new([(count, 0)]);
        HashSet<int> seen = [count];
        while (open.TryPop(out (int At, int Next) top))
        {
            if (top.Next == before[top.At].Count)
            {
                order[top.At] = ordered.Count;
                ordered.Add(top.At);
                continue;
            }

            open.Push((top.At, top.Next + 1));
            if (seen.Add(before[top.At][top.Next]))
            {
                open.Push((before[top.At][top.Next], 0));
            }
        }

        int[] meeting = new int[count + 1];
        Array.Fill(meeting, -1);
        meeting[count] = count;
        for (bool changed = true; changed;)
        {
            changed = false;
            foreach (int at in ordered.AsEnumerable().Reverse().Skip(1))
            {
                int common = -1;
                foreach (int next in after[at].Where(a => meeting[a] >= 0))
                {
                    common = common < 0 ? next : Common(common, next);
                }

                changed |= meeting[at] != common;
                meeting[at] = common;
            }
        }

        return [.. meeting.Select(m => m == count ? -1 : m)];

        int Common(int left, int right)
        {
            while (left != right)
            {
                while (order[left] < order[right])
                {
                    left = meeting[left];
                }

                while (order[right] < order[left])
                {
                    right = meeting[right];
                }
            }

            return left;
        }
    }

    private static bool EndsPath(OpCode? code) => code is null
        || code.Value.FlowControl is FlowControl.Return or FlowControl.Throw || code == OpCodes.Br || code == OpCodes.Br_S || code == OpCodes.Leave || code == OpCodes.Leave_S;

    // One pass over the operations in order is enough: a branch back finds an empty stack (ECMA-335 III.1.7.5), and code
    // that only a later branch reaches starts with one.
    private void Run()
    {
        IReadOnlyList<ILOperation> operations = Method.Operations;
        Dictionary<int, StackEntry> entries = [];
        foreach (ExceptionRegion region in Method.Regions)
        {
            if (region.Kind is ExceptionRegionKind.Catch or ExceptionRegionKind.Filter)
            {
                entries[region.HandlerOffset] = new([new ILOther(Method.IndexOf(region.HandlerOffset))], -1);
            }

            if (region.Kind == ExceptionRegionKind.Filter)
            {
                entries[region.FilterOffset] = new([new ILOther(Method.IndexOf(region.FilterOffset))], -1);
            }
        }

        ImmutableStack<ILExpression>? stack = [];
        for (int i = 0; i < operations.Count; i++)
        {
            ILOperation operation = operations[i];
            if (entries.TryGetValue(operation.Offset, out StackEntry entry))
            {
                stack = stack is null ? entry.Stack : Merge(i, new(stack, i - 1), entry).Stack;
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
            _leaves[i] = !stack.IsEmpty;
            foreach (ILExpression pushed in Pushes(i, code, operation, member, _inputs[i]))
            {
                stack = stack.Push(pushed);
            }

            foreach (int target in operation.Targets)
            {
                ImmutableStack<ILExpression> passed = code == OpCodes.Leave || code == OpCodes.Leave_S ? [] : stack;
                if (target > operation.Offset)
                {
                    entries[target] = entries.TryGetValue(target, out StackEntry other) ? Merge(Method.IndexOf(target), other, new(passed, i)) : new(passed, i);
                }
            }

            if (EndsPath(code))
            {
                stack = null;
            }
        }
    }

    private static StackEntry Merge(int at, StackEntry left, StackEntry right)
    {
        ILExpression[] first = [.. left.Stack.Reverse()];
        ILExpression[] second = [.. right.Stack.Reverse()];
        ImmutableStack<ILExpression> merged = [];
        for (int i = 0; i < Math.Min(first.Length, second.Length); i++)
        {
            if (ILExpression.Same(first[i], second[i]))
            {
                merged = merged.Push(first[i]);
                continue;
            }

            List<(ILExpression Value, int From)> values = [.. Values(first[i], left.From)];
            foreach ((ILExpression value, int from) in Values(second[i], right.From))
            {
                int same = values.FindIndex(v => ILExpression.Same(v.Value, value));
                if (same < 0)
                {
                    values.Add((value, from));
                }
                else
                {
                    values[same] = (value, -1);
                }
            }

            merged = merged.Push(new ILChoice(at, [.. values.Select(static v => v.Value)], [.. values.Select(static v => v.From)]));
        }

        return new(merged, -1);

        // The ways to an earlier meeting of ways say nothing of the way from there.
        IEnumerable<(ILExpression, int)> Values(ILExpression value, int from) => value is not ILChoice choice ? [(value, from)]
            : choice.At == at ? choice.Values.Zip(choice.From)
            : choice.Values.Select(static v => (v, -1));
    }

    // The evaluation stack where control comes to an operation, and the operation it came from; -1 for several.
    private readonly record struct StackEntry(ImmutableStack<ILExpression> Stack, int From);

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

    // A call by the address of a struct has a prefix that names the struct, and then no object decides which method runs.
    private ILCall Call(int at, OpCode code, CodeMember member, ImmutableArray<ILExpression> inputs) =>
        code == OpCodes.Callvirt && at > 0 && Method.Operations[at - 1] is { Code: { } prefix, Operand: var type } && prefix == OpCodes.Constrained
            && _reader.OfStruct(Method, (int)type, (int)Method.Operations[at].Operand) is { } own
                ? new(at, own, inputs)
                : new(at, member, inputs) { Creates = code == OpCodes.Newobj, ByObject = code == OpCodes.Callvirt };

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
            return [member is null ? new ILOther(at) : Call(at, code, member, inputs)];
        }

        if (code == OpCodes.Call || code == OpCodes.Callvirt)
        {
            return member is null or { ReturnsNothing: true } ? []
                : member.OfArray && member.Name == "Get" ? [new ILElement(at, inputs[0], inputs[1..])]
                : member.OfArray && member.Name == "Address" ? [new ILAddress(at, new ILElement(at, inputs[0], inputs[1..]))]
                : [Call(at, code, member, inputs)];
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
            return new ILFunction(at, member, code == OpCodes.Ldvirtftn);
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
            // Of a class it is a cast; of a struct it reads the value in the box. A type parameter can stand for either.
            ClrElementType? kind = _reader.Type(Method, (int)operation.Operand)?.Kind;
            return kind == ClrElementType.Class ? Cast(at, inputs[0], (int)operation.Operand, orNull: false)
                : new ILConversion(at, inputs[0]) { Unboxes = kind is not (null or ClrElementType.Var or ClrElementType.MVar) };
        }

        if (code == OpCodes.Unbox)
        {
            return new ILAddress(at, new ILConversion(at, inputs[0]) { Unboxes = true });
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
        ? new ILCast(at, value, type, orNull) { ToPlainClass = _reader.IsPlainInterface(Method, token) == false, ToPlainInterface = _reader.IsPlainInterface(Method, token) == true }
        : new ILOther(at);

    // A field reached through the address of a struct is a field of the struct itself.
    private static ILExpression Pointed(ILExpression target) => target is ILAddress { Of: var of } ? of : target;

    /// <summary>The variable that an operation loads, stores or takes the address of: in its operand, or in the operation code itself.</summary>
    public int Variable(int index)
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
