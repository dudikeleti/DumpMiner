// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Collections.Immutable;
using System.Reflection.Emit;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using System.Runtime.CompilerServices;
using DumpMiner.Analysis;
using DumpMiner.Dumps;
using Microsoft.Diagnostics.Runtime;

namespace DumpMiner.Code;

/// <summary>Reads what expressions of a method's code hold in the dump, looking through the properties and variables they go by.</summary>
internal sealed class ExpressionReader(DumpSession session, ClrRuntime runtime, CodeReader code, CrashStack? stack = null)
{
    private const int MaxDepth = 10;

    // A longer method does more than give back a value it finds.
    private const int MaxGetterOperations = 64;

    // Through how many variables, methods and choices a value is followed to where it was read.
    private const int MaxReturns = 4;

    // Six times the most that a search took in the code of .NET, ASP.NET Core and Entity Framework.
    private const int MaxSteps = 500_000;

    // What the size of a boxed struct has besides the struct: the object's header and its type.
    private const int ObjectOverhead = 2 * sizeof(ulong);

    private readonly IDataReader _memory = session.Target.DataReader;
    private readonly FieldSignatures _signatures = new(session);
    private readonly Dictionary<ILMethod, ILFlow?> _flows = [];
    private readonly Dictionary<ulong, ClrObject?> _objects = [];
    private readonly Dictionary<CrashFrame, IReadOnlyList<ScopedOperation>?> _operations = [];
    private readonly Dictionary<CrashFrame, bool> _mayThrow = [];
    private readonly Dictionary<ILFlow, List<(CodeScope, ILCall)>> _again = [];

    // Whether an object may compare by a delegate, which the program's code can have made.
    private readonly Lazy<bool> _makesComparisons = new(() => code.IsLoaded("System.Collections.Generic", "DelegateEqualityComparer`1")
        || code.IsLoaded("System.Collections.Generic", "ComparisonComparer`1"));

    // Whether a pass that made a place simpler ended before it was done.
    private bool _isCut;

    /// <summary>How many expressions the search looked at so far.</summary>
    public int Steps { get; private set; }

    /// <summary>
    /// Reads what the caller of a frame passed as an argument, for one that the frame no longer keeps, with what reads an
    /// expression of the caller; null when nothing looks for it.
    /// </summary>
    public Func<CrashFrame, int, Func<CodePlace, DumpValue>, DumpValue>? Passed { get; set; }

    /// <summary>Whether what memory holds now is being read, also where it can have changed since the code read it.</summary>
    public bool IsNow { get; private set; }

    /// <summary>Tells what the program can have changed since the code read it.</summary>
    public LaterChanges Changes => field ??= new LaterChanges(code, FlowOf, Read);

    /// <summary>Counts one more expression that the search looks at.</summary>
    /// <exception cref="SearchTooLongException">There were too many, or they lead too deep into each other.</exception>
    public void Step()
    {
        if (++Steps > MaxSteps || !RuntimeHelpers.TryEnsureSufficientExecutionStack())
        {
            throw new SearchTooLongException();
        }
    }

    /// <summary>Counts the expressions from here on, for what is told of a value that a long search found.</summary>
    public void StartAgain() => Steps = 0;

    /// <summary>
    /// The place an expression reads its value from, written with the variables of the frame: through conversions, the
    /// arguments of called methods, and properties that only give back a field or an element.
    /// </summary>
    public CodePlace Simplify(CodePlace place)
    {
        // One pass goes only so deep, and what it leaves as it is would look like another place than the same one reached in fewer steps.
        for (int pass = 0; pass < MaxDepth; pass++)
        {
            _isCut = false;
            CodePlace simple = Simplify(place, 0);
            if (!_isCut || (ReferenceEquals(simple.Scope, place.Scope) && ILExpression.Same(simple.Expression, place.Expression)))
            {
                return simple;
            }

            place = simple;
        }

        return place;
    }

    /// <summary>An expression, and where it is a parameter of a called method, what the callers passed as that, the innermost first.</summary>
    public static IEnumerable<CodePlace> HandedOn(CodePlace place)
    {
        CodePlace? at = place;
        while (at is { } one)
        {
            yield return one;
            at = one.Expression switch
            {
                ILConversion { Value: var value } => one.With(value),
                ILArgument { Index: var index } when Sources(one) is [null] => one.Scope.Passed(index),
                _ => null,
            };
        }
    }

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

        // What a method that calls itself gives back depends on how deep it is: a few of its runs do not tell.
        if (method is null || code.Method(method) is not { } body || body.ArgumentCount != arguments.Length || caller.IsIn(body))
        {
            return null;
        }

        return FlowOf(body) is { } flow ? new CodeScope(caller, call.At, flow, arguments) : null;
    }

    /// <summary>Whether a call by an object or a delegate runs a method; null when what it runs is not known.</summary>
    public bool? Runs(CodeScope caller, ILCall call, ClrMethod method)
    {
        if (!call.ByObject || call.Arguments.IsEmpty)
        {
            return call.Method.Is(method);
        }

        if (!call.Method.CallsDelegate)
        {
            return Reached(caller, call)?.Is(method);
        }

        var by = new CodePlace(caller, call.Arguments[0]);
        return MadeOf(by, 0)?.Method.Is(method) ?? (Delegate(by) is { } made ? Runs(made, call.Method, method) : null);
    }

    /// <summary>
    /// Whether the run of a method that a call seems to have led to can be a later one, that got something else as one of its
    /// arguments, counting <c>this</c>: the method that the call ran can have ended with a call, which optimized code makes
    /// with a jump.
    /// </summary>
    public bool MayPassOn(CodeScope caller, ILCall call, ClrMethod method, int argument)
    {
        IEnumerable<CodeMember>? first = Runs(caller, call, method) == true ? code.Method(method) is { } body ? [body.Member] : null
            : !call.ByObject ? [call.Method]
            : !call.Method.CallsDelegate && Reached(caller, call) is { } reached ? [reached]
            : code.Overrides(call.Method);
        return first?.Any(f => TailCalls.MayReach(f, method, argument)) != false;
    }

    /// <summary>
    /// What an argument of a frame's method can be once the method called itself last: optimized code then only goes back to its
    /// start, so that the same instructions run for all of them. The other arguments that became this one, and the expressions.
    /// </summary>
    public (IReadOnlySet<int> Arguments, IReadOnlyList<CodePlace> Written) Later(CodeScope scope, int index)
    {
        HashSet<int> arguments = [index];
        List<CodePlace> written = [];
        Queue<int> open = new([index]);
        while (open.TryDequeue(out int at))
        {
            foreach ((CodeScope by, ILCall call) in Again(scope))
            {
                if (call.Argument(at) is not { } given)
                {
                    continue;
                }

                CodePlace last = HandedOn(new CodePlace(by, given)).Last();
                if (last is { Scope.Caller: null, Expression: ILArgument { Index: var other } } && Sources(last) is [null])
                {
                    if (arguments.Add(other))
                    {
                        open.Enqueue(other);
                    }
                }
                else if (!written.Exists(last.Is))
                {
                    written.Add(last);
                }
            }
        }

        return (arguments, written);
    }

    // The calls that a frame's method can start again by: its own last ones, and those of the methods that the compiler puts there for them.
    private List<(CodeScope Scope, ILCall Call)> Again(CodeScope scope)
    {
        if (!_again.TryGetValue(scope.Flow, out List<(CodeScope, ILCall)>? again))
        {
            _again[scope.Flow] = again = [];
            Add(scope);
        }

        return again;

        void Add(CodeScope at)
        {
            foreach (int last in TailCalls.LastCalls(at.Flow.Method))
            {
                if (at.Flow.CallAt(last) is not { } call)
                {
                    continue;
                }

                // Each run can have another object, so that of the last one does not tell which method a call by an object ran before.
                if ((call.ByObject && call.Method.IsVirtual ? scope.Flow.Method.IsCalled(call.Method.Name) && call.Method.Parameters.Length == scope.Flow.Method.Member.Parameters.Length
                    : call.Method.Definition is (var module, _, var handle) && module.Address == scope.Flow.Method.Module.Address && handle == scope.Flow.Method.Handle))
                {
                    again.Add((at, call));
                }
                else if (call.Method.MayInline && Enter(at, call) is { } callee)
                {
                    Add(callee);
                }
            }
        }
    }

    // Where the runtime names no method for a delegate, as in a heap dump of .NET 10 from Windows, the program's code can leave only one.
    private bool? Runs(ClrObject @delegate, CodeMember invoke, ClrMethod method) => ClrDelegates.Method(@delegate) is { } known ? IsSame(known, method)
        : ClrDelegates.Target(@delegate)?.Type is { } target && TailCalls.RunsOnly(target, invoke, method) ? true : null;

    /// <summary>The object that a delegate keeps, by which a call of it runs a method; null when the delegate is not read or does not run that method alone.</summary>
    public ulong? KeptFor(CodeScope caller, ILCall call, ClrMethod method) => call.Argument(0) is { } by && Delegate(new CodePlace(caller, by)) is { } made
        && Runs(made, call.Method, method) == true ? ClrDelegates.Target(made)?.Address : null;

    // A delegate in the dump that runs one method.
    private IEnumerable<ClrMethod> _frames18 => runtime.Threads.SelectMany(static t => t.EnumerateStackTrace()).Select(static f => f.Method).OfType<ClrMethod>().Where(static m => m.Type.Name?.Contains("RouteStopProgram") == true).DistinctBy(static m => m.MethodDesc);

    private ClrObject? Delegate(CodePlace place)
    {
        if (Environment.GetEnvironmentVariable("DMDBG18") is { } o18 && place.Scope.HasFrame && place.Scope.Frame.Method.Name?.Contains(o18) == true)
        {
            var r18 = Read(place, place.Scope.Depth);
            Console.Error.WriteLine($"  delegate {place.Expression.GetType().Name} read {r18.Kind} {r18.Bits:x} change {(place.Expression is ILField ? Changes.Since(place).ToString() : "-")} now {IsNow}");
            if (place.Expression is ILField { Target: { } t18 } f18)
            {
                var o = Read(place.With(t18), 0); var v = place.Scope.Frame.Variable(t18);
                Console.Error.WriteLine($"    of {t18.GetType().Name} read {o.Kind} {o.Bits:x} frame {v.Kind} {v.Bits:x} written {Changes.IsWritten(place.With(t18))} held {Held(place, 0).Kind} type {(o.Object is { } at18 ? TypeAt(at18)?.Name : "-")} field {(o.Object is { } at19 ? Field(TypeAt(at19), f18.Field)?.Name : "-")}");
            }
            if (r18.Object is { } a18) { var y18 = TypeAt(a18); var l18 = y18 is null ? null : ClrDelegates.Layout(y18); Console.Error.WriteLine($"    type {y18?.Name} layout {l18 is not null} count {(l18 is { } z18 ? ClrDelegates.InvocationCount(runtime.Heap.GetObject(a18, y18), z18) : null)} method {ClrDelegates.Method(runtime.Heap.GetObject(a18, y18))?.Name} at {string.Join(",", ClrDelegates.CodeAddresses(runtime.Heap.GetObject(a18, y18)).Select(x => x.ToString("x")))} heap {string.Join(",", ClrDelegates.CodeAddresses(runtime.Heap.GetObject(a18, y18)).Select(x => $"{session.Dac?.MethodDescAt(x, out _):x}/{ClrCode.InPrecodeHeap(runtime, x)}/{ClrCode.InStubHeap(runtime, x)}/{runtime.DataTarget.DataReader.ReadPointer(x):x}/{runtime.DataTarget.DataReader.ReadPointer(x + 0x4000):x}/{runtime.DataTarget.DataReader.ReadPointer(x + 0x4008):x}/{runtime.DataTarget.DataReader.ReadPointer(x + 0x4010):x}"))} frames {string.Join(" ", _frames18.Select(f => $"{f.Name}:{f.MethodDesc:x}[{string.Join(" ", Enumerable.Range(0, 5).Select(n => runtime.DataTarget.DataReader.ReadPointer(f.MethodDesc + (ulong)(8 * n)) is var w ? $"{w:x}>{runtime.DataTarget.DataReader.ReadPointer(w):x}" : ""))}]:{f.NativeCode:x}"))} slots {(ClrDelegates.Target(runtime.Heap.GetObject(a18, y18))?.Type is { } t28 ? string.Join(",", (session.Dac?.SlotsOf(t28.MethodTable, t28.Methods.Length) ?? []).Select(z => $"{z.Name}:{z.Entry:x}:{z.MethodDesc:x}")) : "-")}"); }
        }

        return Delegate18(place);
    }

    private ClrObject? Delegate18(CodePlace place) => Read(place, place.Scope.Depth).Object is { } address && TypeAt(address) is { } type && ClrDelegates.Layout(type) is { } layout
        && runtime.Heap.GetObject(address, type) is var made && ClrDelegates.InvocationCount(made, layout) == 1 ? made : null;

    private static bool IsSame(ClrMethod one, ClrMethod other) => one.MetadataToken == other.MetadataToken && one.Type.Module.Address == other.Type.Module.Address;

    private TailCalls TailCalls => field ??= new(code, runtime, stack?.Frames ?? [], FlowOf);

    private ILFlow? FlowOf(ILMethod body)
    {
        if (!_flows.TryGetValue(body, out ILFlow? flow))
        {
            flow = ILFlow.Of(code, body);
            _flows.Add(body, flow);
        }

        return flow;
    }

    /// <summary>The field of its object that a method gives back, as the getter of a property does; null when it does anything else.</summary>
    public CodeMember? GivenBackBy(ClrMethod method)
    {
        if (code.Method(method) is not { ArgumentCount: 1 } body || FlowOf(body) is not { Returns: [var end] } flow || !OnlyReads(flow) || flow.Inputs(end) is not [var given])
        {
            return null;
        }

        // Unoptimized code puts it in a variable first.
        return (given is ILLocal && flow.Values(given, end) is [{ } only] ? only : given) is ILField { Target: ILArgument { Index: 0 }, Field: var field } ? field : null;
    }

    /// <summary>
    /// The expressions a method returns, one for each place it returns at; none for a method that the runtime suspends,
    /// whose caller gets a task instead.
    /// </summary>
    public static IEnumerable<CodePlace> Returned(CodeScope scope) => scope.Flow.Method.IsRuntimeAsync ? [] : Results(scope);

    /// <summary>The expressions that a method called, or one that it passes the address on to, puts in the variable whose address it is passed.</summary>
    public static IEnumerable<CodePlace> Written(CodeScope called, ILWritten written) =>
        called.Flow.StoredThrough(written.Call.Creates ? written.Argument + 1 : written.Argument).Select(s => new CodePlace(called, s));

    /// <summary>The expressions a method returns: for one that the runtime suspends, the result of its task.</summary>
    public static IEnumerable<CodePlace> Results(CodeScope scope)
    {
        foreach (int end in scope.Flow.Returns)
        {
            if (scope.Flow.Inputs(end) is [var value])
            {
                yield return new CodePlace(scope, value);
            }
        }
    }

    /// <summary>
    /// Whether an expression is the object that the method which has it was called on, or one that this method was called by. The
    /// object was there then: the call fails without one.
    /// </summary>
    public bool WasCalledOn(CodePlace place)
    {
        CodePlace simple = Simplify(place);
        for (CodeScope scope = place.Scope; scope.Caller is { } caller; scope = caller)
        {
            if (caller.Flow.CallAt(scope.CalledAt) is { ByObject: true, Method.CallsDelegate: false } && scope.Passed(0) is { } passed && Simplify(passed).Is(simple))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// Whether a method that is called can give its object back, or put it somewhere, without having read from it. Whoever gets
    /// the object can be the first to need it then. False for a method that does nothing else, whose call is the same expression.
    /// </summary>
    public bool HandsOnUnread(CodePlace call) => call.Expression is ILCall made && Enter(call.Scope, made) is { } called && HandsOnUnread(called)
        && called.Passed(0) is { } passed && !Simplify(call).Is(Simplify(passed));

    private bool HandsOnUnread(CodeScope called)
    {
        ILFlow flow = called.Flow;
        int[]? reads = null;
        return Enumerable.Range(0, flow.Method.Operations.Count).Any(i => HandsOn(i) && !Reads().Any(r => r < i && flow.IsPassedBefore(r, i)));

        bool HandsOn(int index)
        {
            if (flow.Method.Operations[index].Code is not { } code || flow.Inputs(index) is not { IsDefaultOrEmpty: false } inputs)
            {
                return false;
            }

            return flow.CallAt(index) is { } call
                ? inputs.Skip(call is { Creates: false, Method.IsStatic: false } ? 1 : 0).Any(v => CanBeOwn(called, v, 0)) || (EnterOwn(called, index) is { } inner && HandsOnUnread(inner))
                : code == OpCodes.Ret ? CanBeOwn(called, inputs[0], 0)
                : (code == OpCodes.Stfld || code == OpCodes.Stsfld || code == OpCodes.Stobj || code == OpCodes.Stind_Ref || code == OpCodes.Stelem || code == OpCodes.Stelem_Ref) && CanBeOwn(called, inputs[^1], 0);
        }

        int[] Reads() => reads ??= [.. Enumerable.Range(0, flow.Method.Operations.Count).Where(i => ReadsOwn(called, i))];
    }

    /// <summary>Whether an expression is the same object as another one on all ways through the methods that handed it on.</summary>
    public bool IsAlways(CodePlace place, CodePlace other) => IsAlways(place, Simplify(other), 0);

    private bool IsAlways(CodePlace place, CodePlace other, int depth)
    {
        Step();
        CodePlace simple = Simplify(place);
        return simple.Is(other) || (depth < MaxDepth && HandedOnFrom(simple) is { Count: > 0 } from && from.All(f => IsAlways(f, other, depth + 1)));
    }

    /// <summary>
    /// What an expression has its value from that the code only handed on, one for each way it can have come: through a variable, a
    /// cast, a struct, or a method that gave it back. Empty where it was made or read, and where that is not known.
    /// </summary>
    public IReadOnlyList<CodePlace> HandedOnFrom(CodePlace place) => StoresOf(place) ?? place.Expression switch
    {
        ILCast { Value: var value } => [place.With(value)],
        ILConversion { Value: var value } => [place.With(value)],
        ILChoice { Values: var values } => [.. values.Select(place.With)],
        ILCall { Creates: false } call when Enter(place.Scope, call) is { } called => [.. Returned(called)],
        ILWritten { Call: var writer } written when Enter(place.Scope, writer) is { } called => [.. Written(called, written)],
        ILLocal when Sources(place).OfType<CodePlace>().ToList() is var sources && sources.Count == Sources(place).Count => sources,
        _ => [],
    };

    /// <summary>
    /// What a variable has its value from in the end, one for each way it can have come: where the code made it or read it, before it
    /// only handed it on. Any other expression is that itself.
    /// </summary>
    public IReadOnlyList<CodePlace> Beginnings(CodePlace place)
    {
        if (Simplify(place) is not { Expression: ILLocal } variable)
        {
            return [place];
        }

        List<CodePlace> beginnings = [];
        HashSet<CodePlace> seen = [];
        var open = new Stack<CodePlace>([variable]);
        while (open.TryPop(out CodePlace at))
        {
            Step();
            CodePlace simple = Simplify(at);
            if (!seen.Add(simple))
            {
                continue;
            }

            if (HandedOnFrom(simple) is not { Count: > 0 } from)
            {
                beginnings.Add(simple);
                continue;
            }

            foreach (CodePlace one in from)
            {
                open.Push(one);
            }
        }

        return beginnings;
    }

    /// <summary>
    /// What the task was made with whose result an expression takes, one for each way it can have come. Optimized code needs no such
    /// task, and goes on with the value itself. Null for any other expression, and where the code does not show each of them.
    /// </summary>
    /// <param name="place">The expression.</param>
    /// <param name="staysCall">Tells which calls the compiler left as calls, so that what they did was done before the result was there.</param>
    public IReadOnlyList<CodePlace>? GivenToTask(CodePlace place, Func<ILCall, CodeScope, bool> staysCall)
    {
        return place.Expression is ILCall { Method.TakesResult: true, Arguments: [var task, ..] } ? Given(place.With(task), 0) : null;

        IReadOnlyList<CodePlace>? Given(CodePlace task, int depth)
        {
            Step();
            return depth > MaxDepth ? null : ((task.Expression as ILWritten)?.Call.Making ?? task.Expression) switch
            {
                ILCall { Method.MakesTask: true, Arguments: [var value] } => [task.With(value)],
                ILCall { Method.HandsOnTask: true, Arguments: [var same, ..] } => Given(task.With(same), depth + 1),
                ILAddress { Of: var of } => Given(task.With(of), depth + 1),
                ILCall { Creates: false } call => staysCall(call, task.Scope) || Enter(task.Scope, call) is not { } called ? null
                    : called.Flow.Method.IsRuntimeAsync ? [.. Results(called)]
                    : OfEach(Returned(called)),

                // The awaiter comes back from the state machine only where the method went on after a wait, which a task with a result never needs.
                ILLocal or ILArgument => OfEach(Sources(task).Where(static s => s?.Expression is not ILField { Field.Name: ['<', '>', 'u', ..] })
                    .Select(s => s ?? (task.Expression is ILArgument given ? task.Scope.Passed(given.Index) : null))),
                _ => null,
            };

            IReadOnlyList<CodePlace>? OfEach<T>(IEnumerable<T> tasks)
            {
                List<CodePlace> all = [];
                foreach (T one in tasks)
                {
                    if (one is not CodePlace known || Given(known, depth + 1) is not { } values)
                    {
                        return null;
                    }

                    all.AddRange(values);
                }

                return all.Count > 0 ? all : null;
            }
        }
    }

    /// <summary>Whether a value can be of a method whose code is not read, and that the compiler can have put into the one that called it.</summary>
    public bool MayBeOfUnread(CodePlace place)
    {
        HashSet<CodePlace> seen = [];
        return IsOfUnread(place);

        bool IsOfUnread(CodePlace at)
        {
            Step();
            CodePlace simple = Simplify(at);
            return seen.Add(simple) && (((simple.Expression as ILWritten)?.Call ?? simple.Expression) is ILCall { Creates: false, Method: { MayInline: true } or { IsIntrinsic: true } } call && Enter(simple.Scope, call) is null
                || (simple.Expression is not ILConversion { Boxes: true } && HandedOnFrom(simple).Any(IsOfUnread)));
        }
    }

    /// <summary>Whether each branch of a method that gives back one of several values goes by what the compiler cannot have known.</summary>
    public bool IsDecidedAsItRuns(CodeScope called) => Returned(called).Skip(1).Any()
        && Enumerable.Range(0, called.Flow.Method.Operations.Count).Where(i => called.Flow.Method.Operations[i].Code?.FlowControl == FlowControl.Cond_Branch).ToList() is { Count: > 0 } branches
        && branches.TrueForAll(i => called.Flow.Inputs(i).Any(v => IsReadAsItRuns(new(called, v), 0)));

    // Whether a value comes from an object that the code did not make, or from the caller of the frame's method. The compiler does
    // not follow objects that the code makes through this many others.
    private bool IsReadAsItRuns(CodePlace place, int depth)
    {
        Step();
        return depth >= MaxDepth || place.Expression switch
        {
            ILField { Target: { } target } => IsReadAsItRuns(place.With(target), depth + 1),
            ILElement { Array: var array } => IsReadAsItRuns(place.With(array), depth + 1),
            ILLength { Array: var array } => IsReadAsItRuns(place.With(array), depth + 1),
            ILConversion { Value: var value } => IsReadAsItRuns(place.With(value), depth + 1),
            ILArithmetic { Left: var left, Right: var right } => IsReadAsItRuns(place.With(left), depth + 1) || (right is not null && IsReadAsItRuns(place.With(right), depth + 1)),
            // Nothing is read of an object that a method did not give back.
            ILCall { Creates: false, Method: var method } => !method.MayInline || (HandedOnFrom(place) is { Count: > 0 } from
                && from.All(f => f.Expression is ILConstant { Value: null } || IsReadAsItRuns(f, depth + 1))),
            ILLocal or ILArgument => Sources(place) is { Count: > 0 } sources && sources.All(s => s is { } written ? IsReadAsItRuns(written, depth + 1)
                : place.Expression is ILArgument { Index: var index } && (place.Scope.Passed(index) is { } passed ? IsReadAsItRuns(passed, depth + 1) : place.Scope.Caller is null)),
            _ => false,
        };
    }

    // Whether an operation of a method reads a field of the method's object, itself or by another method of the object.
    private bool ReadsOwn(CodeScope called, int index) => called.Flow.Method.Operations[index].Code is { } code
        && (code == OpCodes.Ldfld || code == OpCodes.Stfld ? called.Flow.Inputs(index) is [var target, ..] && IsOwn(target)
            : EnterOwn(called, index) is { Flow: var flow } inner && flow.Returns.All(end => Enumerable.Range(0, end).Any(i => flow.IsPassedBefore(i, end) && ReadsOwn(inner, i))));

    // The run of a method that another one calls on its own object; null for any other operation, and where that method is not read.
    private CodeScope? EnterOwn(CodeScope called, int index) =>
        called.Flow.CallAt(index) is { Creates: false, Method.IsStatic: false, Arguments: [var target, ..] } own && IsOwn(target) ? Enter(called, own) : null;

    // Whether a value in a method can be the object that the method runs on.
    private static bool CanBeOwn(CodeScope called, ILExpression value, int depth) => depth < MaxDepth && value.Unconverted switch
    {
        ILCast { Value: var cast } => CanBeOwn(called, cast, depth + 1),
        ILChoice { Values: var values } => values.Any(v => CanBeOwn(called, v, depth + 1)),
        ILLocal local => Sources(new CodePlace(called, local)).Any(s => s is { Expression: var written } && CanBeOwn(called, written, depth + 1)),
        var own => IsOwn(own),
    };

    private static bool IsOwn(ILExpression expression) => expression is ILArgument { Index: 0 };

    /// <summary>The fields and the elements of arrays that a value can have been read from last, whatever variables and methods it came through since.</summary>
    public IEnumerable<ILExpression> LastRead(CodePlace place) => LastRead(place, 0);

    private IEnumerable<ILExpression> LastRead(CodePlace place, int depth)
    {
        Step();
        CodePlace from = Simplify(place);
        return depth > MaxReturns ? [] : from.Expression switch
        {
            ILField or ILElement => [from.Expression],
            ILConversion { Value: var value } => LastRead(from.With(value), depth + 1),
            ILCast { Value: var value } => LastRead(from.With(value), depth + 1),
            ILChoice { Values: var values } => values.SelectMany(v => LastRead(from.With(v), depth + 1)),
            ILCall { Creates: false } call when Enter(from.Scope, call) is { } callee => Returned(callee).SelectMany(r => LastRead(r, depth + 1)),
            ILLocal or ILArgument => Sources(from).OfType<CodePlace>().SelectMany(s => LastRead(s, depth + 1)),
            _ => [],
        };
    }

    /// <summary>
    /// The expressions that the value of a variable or an argument came from, one for each that wrote it last; null for the
    /// value it had when the method started. Empty for any other expression.
    /// </summary>
    /// <param name="place">The variable or argument.</param>
    /// <param name="impossible">Tells the ways that the method cannot have taken, as <see cref="ILFlow.Values"/> asks for.</param>
    public static IReadOnlyList<CodePlace?> Sources(CodePlace place, Func<ILExpression, bool, bool>? impossible = null) => place.Expression is ILLocal or ILArgument
        ? [.. place.Scope.Flow.Values(place.Expression, Math.Max(place.Expression.At, 0), impossible).Select(v => v is null ? (CodePlace?)null : place.With(v))]
        : [];

    /// <summary>What a variable or an argument that is null or zero can have come from, as <see cref="Sources"/> gives it.</summary>
    public IReadOnlyList<CodePlace?> SourcesOfMissing(CodePlace variable) =>
        Sources(variable, (tested, set) => (set && ILExpression.Same(tested, variable.Expression)) || IsImpossible(variable.With(tested), set));

    /// <summary>
    /// The values that an expression can be, and of each whether the code shows that it was not null or zero there: of
    /// <c>x ?? y</c> it can be x, but not when it is null.
    /// </summary>
    public IEnumerable<(CodePlace Value, bool IsRuledOut)> Ways(CodePlace place) => Ways(place, 0);

    private IEnumerable<(CodePlace Value, bool IsRuledOut)> Ways(CodePlace place, int depth)
    {
        return depth > MaxDepth ? [(place, false)] : place.Expression switch
        {
            ILChoice choice => choice.Values.Zip(choice.From).SelectMany(v => Way(place.With(v.First), IsRuledOut(place.With(v.First), choice.At, v.Second))),
            ILCast { OrNull: false, Value: var value } => Ways(place.With(value), depth + 1),
            ILLocal or ILArgument when Sources(place) is not [] and var all && SourcesOfMissing(place) is var possible =>
                all.SelectMany(s => Way(s ?? Passed() ?? place, !possible.Contains(s) || (s is { Expression.At: >= 0 and var at } written && IsRuledOut(written, at, -1)))),
            _ => [(place, false)],
        };

        IEnumerable<(CodePlace, bool)> Way(CodePlace value, bool isRuledOut) => isRuledOut || value == place ? [(value, isRuledOut)] : Ways(value, depth + 1);

        CodePlace? Passed() => place.Expression is ILArgument { Index: var index } ? place.Scope.Passed(index) : null;
    }

    /// <summary>
    /// Whether the method went another way than the one a value came by, or found on that way that the value was not missing.
    /// </summary>
    /// <param name="value">The value.</param>
    /// <param name="at">Where the ways meet, or what wrote it.</param>
    /// <param name="from">The operation that the way came from; -1 for the only one.</param>
    public bool IsRuledOut(CodePlace value, int at, int from)
    {
        ILFlow flow = value.Scope.Flow;
        ILExpression expression = value.Expression.Unconverted;
        return flow.Conditions(at, from).Any(c => IsImpossible(value.With(c.Value), c.IsSet)
            || (c.IsSet && ILExpression.Same(c.Value, expression) && (c.Value.At == expression.At || flow.HasOneValue(expression))));
    }

    // Whether what a branch tested shows in the dump the other way. Only variables that had one value can still tell.
    private bool IsImpossible(CodePlace tested, bool set)
    {
        return IsStable(tested.Expression) && Read(tested) is { Kind: not (DumpValueKind.Unknown or DumpValueKind.Struct) } now
            && (now.Kind == DumpValueKind.Something || now.Bits != 0) != set;

        bool IsStable(ILExpression expression) => expression switch
        {
            ILConstant => true,
            ILArgument or ILLocal => tested.Scope.Flow.HasOneValue(expression),
            ILConversion { Value: var value } => IsStable(value),
            ILArithmetic { Left: var left, Right: { } right } => IsStable(left) && IsStable(right),
            _ => false,
        };
    }

    /// <summary>
    /// Whether an expression is the same value whichever way the code came to it: nothing in it chooses between values, so that
    /// a way that the dump does not show brought no other one.
    /// </summary>
    public bool IsOneValue(CodePlace place) => IsOneValue(place, 0);

    private bool IsOneValue(CodePlace place, int depth)
    {
        if (depth > MaxDepth)
        {
            return false;
        }

        return place.Expression switch
        {
            ILArgument or ILLocal => Sources(place) is [var only] && (only ?? Passed()) is { } from ? IsOneValue(from, depth + 1) : IsOwnArgument(),
            ILField { Target: var target } => target is null || IsOneValue(place.With(target), depth + 1),
            ILCall { Creates: true } or ILConstant => true,
            ILOther { At: >= 0 and var made } => place.Scope.Flow.Method.Operations[made].Code == OpCodes.Newarr,

            // The compiler can put the method here, and with it the ways that lead to what it returns.
            ILCall call => Enter(place.Scope, call) is { } callee ? Returned(callee).ToArray() is [var returned] && IsOneValue(returned, depth + 1) : call is { IsOpen: false, Method.MayInline: false },
            _ => false,
        };

        CodePlace? Passed() => place.Expression is ILArgument { Index: var index } ? place.Scope.Passed(index) : null;

        bool IsOwnArgument() => place is { Expression: ILArgument, Scope.Caller: null } && Sources(place) is [null];
    }

    /// <summary>
    /// The values that a field of a struct in a local variable can have: those that the struct's constructor and the methods
    /// called on the variable store there. Null when code that is not read may store others.
    /// </summary>
    public IReadOnlyList<CodePlace>? StoresOf(CodePlace place) => place.Expression is ILField { Field.OfStruct: true, Target: { } target } field ? StoresOf(place.With(target), field.Field, 0) : null;

    private List<CodePlace>? StoresOf(CodePlace holder, CodeMember field, int depth)
    {
        switch (holder.Expression)
        {
            case ILAddress { Of: var of } when depth < MaxDepth:
                return StoresOf(holder.With(of), field, depth + 1);
            case ILArgument argument when depth < MaxDepth && holder.Scope.Passed(argument.Index) is { } passed && Sources(holder) is [null]:
                return StoresOf(passed, field, depth + 1);
            case ILCall { Creates: true } made when depth < MaxDepth:
                return Enter(holder.Scope, made) is { } constructor ? Written(constructor) : null;
            case ILCall { Creates: false } call when depth < MaxDepth && Enter(holder.Scope, call) is { } maker:
                return Returned(maker).ToList() is [var only] ? StoresOf(only, field, depth + 1) : null;
            case ILLocal when depth < MaxDepth:
                List<CodePlace> stores = [];
                foreach (CodePlace? source in Sources(holder))
                {
                    if (source is not { } written || StoresOf(written, field, depth + 1) is not { } from)
                    {
                        return null;
                    }

                    stores.AddRange(from);
                }

                ILFlow flow = holder.Scope.Flow;
                for (int i = 0; i < flow.Method.Operations.Count; i++)
                {
                    if (flow.Reaches(i, Math.Max(holder.Expression.At, 0)) && flow.CallAt(i) is { Creates: false, Method: { IsStatic: false, IsConstructor: false }, Arguments: [ILAddress { Of: var on }, ..] } changing && ILExpression.Same(on, holder.Expression))
                    {
                        if (Enter(holder.Scope, changing) is not { } method)
                        {
                            return null;
                        }

                        stores.AddRange(Written(method));
                    }
                }

                return stores;
            default:
                return null;
        }

        List<CodePlace> Written(CodeScope method) =>
            [.. method.Flow.StoredIn(field).Where(static s => s.Holder is ILArgument { Index: 0 }).Select(s => new CodePlace(method, s.Value))];
    }

    /// <summary>What an expression held when the code computed it, as the dump still shows it: unknown when the program can have written it since.</summary>
    public DumpValue Read(CodePlace place) => Read(place, 0);

    /// <summary>What the places that an expression reads hold in the dump, which may have been written since it was computed.</summary>
    public DumpValue ReadNow(CodePlace place)
    {
        IsNow = true;
        try
        {
            return Read(place, 0);
        }
        finally
        {
            IsNow = false;
        }
    }

    /// <summary>The type of the object at an address; null when no object starts there.</summary>
    public ClrType? TypeAt(ulong address) => ObjectAt(address)?.Type;

    /// <summary>The array that an address is in; null when it is in no array.</summary>
    public ClrArray? ArrayAround(ulong address) => ObjectReader.Around(runtime.Heap, address) is { IsArray: true } found ? found.AsArray() : null;

    /// <summary>
    /// The one element without a value among those that a collection uses of its array; null when there are more, and when
    /// it is not known how many elements it uses.
    /// </summary>
    /// <param name="array">The array.</param>
    /// <param name="holder">The object the array was loaded from; null when it is not known.</param>
    public int? OnlyMissing(ulong array, ulong? holder)
    {
        if (ObjectAt(array) is not { IsArray: true, Type.ComponentType.IsObjectReference: true } found || found.AsArray() is not { Rank: 1 } elements
            || holder is not { } owner || ObjectAt(owner) is not { Type: { Name: { } type } } from)
        {
            return null;
        }

        // A list keeps more places than it uses; what other collections of the library do is not known here.
        int used = type.StartsWith("System.Collections.Generic.List<", StringComparison.Ordinal) ? from.ReadField<int>("_size")
            : type.StartsWith("System.Collections.", StringComparison.Ordinal) ? 0
            : elements.Length;
        int? only = null;
        for (int i = 0; i < Math.Min(used, elements.Length); i++)
        {
            // An element that the dump lacks can be the one as well.
            if (!_memory.ReadPointer(array + found.Type.ElementsOffset + ((ulong)i * (ulong)_memory.PointerSize), out ulong element) || (element == 0 && only is not null))
            {
                return null;
            }

            only = element == 0 ? i : only;
        }

        return only;
    }

    /// <summary>What another field of the struct or the object that holds a field holds, by its name.</summary>
    public DumpValue Beside(CodePlace target, CodeMember field, string name)
    {
        DumpValue holder = Read(target);
        ClrType? type = holder.Object is { } address ? TypeAt(address) : holder is { Kind: DumpValueKind.Struct, Type: var given } ? given ?? LayoutOf(target, field) : null;
        ClrInstanceField? found = type?.Fields.FirstOrDefault(f => f.Name == name);
        return found is null ? DumpValue.Unknown
            : Value(holder.Kind == DumpValueKind.Struct ? holder.Bits + (ulong)found.Offset : found.GetAddress(holder.Bits), FieldSignatures.KindOf(found), StructOf(found), holder.IsStale);
    }

    /// <summary>The type that declares a member; null when the runtime does not list it.</summary>
    public ClrType? DeclaringType(CodeMember member) => code.DeclaringType(member);

    /// <summary>The field of a type, or of one it derives from, that a member names; null when the runtime does not list it.</summary>
    public static ClrInstanceField? Field(ClrType? type, CodeMember field)
    {
        int token = field.Definition is (_, _, { Kind: HandleKind.FieldDefinition } handle) ? MetadataTokens.GetToken(handle) : 0;
        return token == 0 ? null : Declaring(type, field)?.Fields.FirstOrDefault(f => f.Token == token);
    }

    /// <summary>Whether a type, or one it derives from, is the one that declares a member; null when the member's is not known.</summary>
    public static bool? Declares(ClrType type, CodeMember member) => member.Definition is (not null, not null, _) ? Declaring(type, member) is not null : null;

    private static ClrType? Declaring(ClrType? type, CodeMember member)
    {
        if (member.Definition is not ({ } module, { } reader, var handle))
        {
            return null;
        }

        TypeDefinitionHandle declaring = handle.Kind switch
        {
            HandleKind.FieldDefinition => reader.GetFieldDefinition((FieldDefinitionHandle)handle).GetDeclaringType(),
            HandleKind.MethodDefinition => reader.GetMethodDefinition((MethodDefinitionHandle)handle).GetDeclaringType(),
            _ => default,
        };
        int token = declaring.IsNil ? 0 : MetadataTokens.GetToken(declaring);
        while (type is not null && (type.Module?.Address != module.Address || type.MetadataToken != token))
        {
            type = type.BaseType;
        }

        return type;
    }

    /// <summary>How far the field an expression reads is from the start of the object or struct that holds it; null when the runtime does not say.</summary>
    public int? OffsetOf(CodePlace place, ILField field)
    {
        ClrType? holder = field.Target is { } target ? Read(place.With(target)) switch
        {
            { Object: { } at } => TypeAt(at),
            { Kind: DumpValueKind.Struct, Type: { } type } => type,
            _ => target is ILElement { Array: var array } && Read(place.With(array)).Object is { } elements ? TypeAt(elements)?.ComponentType : null,
        } : null;
        return (Field(holder, field.Field) ?? (field.Target is { } from ? Field(LayoutOf(place.With(from), field.Field), field.Field) : null))?.Offset;
    }

    /// <summary>
    /// How far into an object a field is by the type that the object at an address has; null when that one does not have the
    /// field, or the runtime does not say.
    /// </summary>
    public int? OffsetIn(ulong? address, CodeMember field) => address is { } at ? Field(TypeAt(at), field)?.Offset : null;

    /// <summary>How many bytes the struct has that holds the field an expression reads; null when the runtime does not say.</summary>
    public int? SizeOf(CodePlace place, ILField field) => field is { Field.OfStruct: true, Target: { } target } && LayoutOf(place.With(target), field.Field) is { StaticSize: > ObjectOverhead and var size } ? size - ObjectOverhead : null;

    // The type to take a field's place from when the object or struct that holds it is not read: the definition, when every
    // instantiation that can be there has its layout.
    private ClrType? LayoutOf(CodePlace holder, CodeMember field) =>
        code.HasOneLayout(field) || IsOverReferences(holder) ? code.DeclaringType(field) : null;

    /// <summary>Whether the code declares an expression as an instantiation over reference types alone.</summary>
    public static bool IsOverReferences(CodePlace place) => IsOverReferences(place, 0);

    private static bool IsOverReferences(CodePlace place, int depth) => DeclaredTypeOf(place) is { } type && depth < MaxDepth
        && (type.OverReferences || (type.OverParameters && place.Expression switch
        {
            // Its type parameters are those of what holds it.
            ILField { Target: { } target } => IsOverReferences(place.With(target), depth + 1),
            ILCall { Method: { IsStatic: false }, Creates: false, Arguments: [var on, ..] } => IsOverReferences(place.With(on), depth + 1),
            ILArgument argument when place.Scope.Passed(argument.Index) is { } passed => IsOverReferences(passed, depth + 1),
            ILAddress { Of: var of } => IsOverReferences(place.With(of), depth + 1),
            ILElement when place.Scope is { Flow.Method.Member.IsStatic: false } scope && type.Arguments.All(static a => a.Kind != ClrElementType.MVar) && scope.Passed(0) is { } holder => IsOverReferences(holder, depth + 1),
            _ => false,
        }));

    /// <summary>The class that the code declares an object as, by the name the runtime has for it; null when it does not say, or names a type parameter.</summary>
    public static string? DeclaredClass(CodePlace place) => DeclaredTypeOf(place) switch
    {
        { Kind: ClrElementType.Class, NamesParameter: false, Name: var name } => name,
        null when place is { Expression: ILArgument { Index: 0 }, Scope: { Caller: null, Flow.Method.Member: { IsStatic: false, Type: var type } } } && !type.Contains('<') => type,
        _ => null,
    };

    /// <summary>Whether the code declares an expression, or what it is passed on from, as a number, a character or a <c>bool</c>.</summary>
    public bool IsNumber(CodePlace place) => DeclaredTypeOf(place) is { IsNumber: true } || DeclaredTypeOf(Simplify(place)) is { IsNumber: true };

    // What the code declares the type of an expression as; null for one whose type it does not say.
    private static DeclaredType? DeclaredTypeOf(CodePlace place) => place.Expression switch
    {
        ILLocal { Index: var slot } when slot < place.Scope.Flow.Method.Locals.Length => place.Scope.Flow.Method.Locals[slot],
        ILArgument argument => place.Scope.Flow.Method.Parameter(argument.Index)?.Type ?? (place.Scope.Passed(argument.Index) is { } passed ? DeclaredTypeOf(passed) : null),
        ILField { Field.NamedType: var type } => type,
        ILCall { Creates: false, Method.NamedType: var type } => type,
        ILElement { Array: var array } => DeclaredTypeOf(place.With(array))?.Element,
        ILAddress { Of: var of } => DeclaredTypeOf(place.With(of)),
        ILConversion { Value: var value } => DeclaredTypeOf(place.With(value)),
        _ => null,
    };

    /// <summary>Where a static field is; null when the runtime has not made it, and for a field of each thread its own.</summary>
    public ulong? AddressOf(CodeMember field) => StaticField(field)?.Address;

    private (ClrStaticField Field, ulong Address)? StaticField(CodeMember field)
    {
        if (field is not { IsField: true, IsStatic: true, Definition: (_, _, var handle) } || code.DeclaringType(field) is not { } type || !StaticStorage.Of(runtime).IsKnown(type))
        {
            return null;
        }

        int token = MetadataTokens.GetToken(handle);
        ClrStaticField? found = type.StaticFields.FirstOrDefault(f => f.Token == token);
        return found is not null && runtime.AppDomains.Select(d => found.GetAddress(d)).FirstOrDefault(static a => a != 0) is not 0 and var address ? (found, address) : null;
    }

    // The runtime keeps a static struct in an object of its own.
    private DumpValue Static(ClrStaticField field, ulong address) => FieldSignatures.KindOf(field) is var kind && kind == ClrElementType.Struct && field.Type is not { IsEnum: true }
        ? _memory.ReadPointer(address, out ulong holder) && holder != 0 ? Value(holder + (ulong)_memory.PointerSize, kind, TypeAt(holder) ?? StructOf(field)) : DumpValue.Unknown
        : Value(address, kind, null);

    // The method and the object that a delegate was made of, when the code that made it is in sight.
    private (CodeMember Method, CodePlace Target)? MadeOf(CodePlace place, int depth)
    {
        if (depth > MaxDepth)
        {
            return null;
        }

        return place.Expression switch
        {
            ILCall { Creates: true, Arguments: [var target, ILFunction { Method: var method, ByObject: var byObject }] } =>
                (byObject ? Reached(method, place.With(target)) : method) is { } runs ? (runs, place.With(target)) : null,
            ILChoice { Values: var values } => MadeOfOne(values),
            ILArgument argument when place.Scope.Passed(argument.Index) is { } passed && Sources(place) is [null] => MadeOf(passed, depth + 1),
            ILLocal when Sources(place) is [{ } only] => MadeOf(only, depth + 1),
            ILConversion { Value: var value } => MadeOf(place.With(value), depth + 1),
            _ => null,
        };

        // One that is made once and kept is what the compiler's own field has, or what the code makes when that is empty.
        (CodeMember, CodePlace)? MadeOfOne(ImmutableArray<ILExpression> values)
        {
            (CodeMember Method, CodePlace Target)? one = null;
            foreach (ILExpression value in values.Where(static v => v is not ILField { Field.KeepsDelegate: true }))
            {
                if (MadeOf(place.With(value), depth + 1) is not { } made || (one is { } other && !(other.Method.Is(made.Method) && other.Target.Is(made.Target))))
                {
                    return null;
                }

                one ??= made;
            }

            return one;
        }
    }

    /// <summary>
    /// Whether code of the framework got a value by itself, from its own static state and its own methods, and from nothing
    /// that the program gave it but constants and types: such as the culture that it writes a number for. The object that stands
    /// for a type always is there, and so is the task that an awaiter keeps: the awaiter was made by a call on it.
    /// </summary>
    public bool IsOfFramework(CodePlace place) => IsOfFramework(place, 0);

    private bool IsOfFramework(CodePlace place, int depth)
    {
        Step();
        if (place.Expression is ILCall { Method: var called }
            && called is { Name: "GetType", Type: "System.Object" } or { Name: "GetTypeFromHandle", Type: "System.Type" }
                or { Name: "ConfigureAwait" or "GetAwaiter", Type: "System.Threading.Tasks.Task" or "System.Threading.Tasks.Task<TResult>" })
        {
            return true;
        }

        return depth <= MaxDepth && (place.Expression is ILConstant { Value: not null } || (place.Scope.Caller is not null && !CodeReader.IsOfProgram(place.Scope.Flow.Method.Module))) && place.Expression switch
        {
            ILConstant => true,
            ILArgument or ILLocal => Sources(place) is [_, ..] sources && sources.All(s => (s ?? (place.Expression is ILArgument given ? place.Scope.Passed(given.Index) : null)) is { } source && IsOfFramework(source, depth + 1)),
            ILField { Target: null, Field: var field } => Declares(field),
            ILField { Target: { } target } => Is(target),
            ILCall { Method: var method, Arguments: var arguments } => Declares(method) && arguments.All(Is),
            ILChoice { Values: var values } => values.All(Is),
            ILConversion { Value: var value } => Is(value),
            ILCast { Value: var value } => Is(value),
            ILAddress { Of: var of } => Is(of),
            ILOther { At: >= 0 and var at } => place.Scope.Flow.Method.Operations[at].Code == OpCodes.Ldtoken,
            _ => false,
        };

        bool Is(ILExpression expression) => IsOfFramework(place.With(expression), depth + 1);

        static bool Declares(CodeMember member) => member.Definition is (var module, _, _) && !CodeReader.IsOfProgram(module);
    }

    private CodePlace Simplify(CodePlace place, int depth)
    {
        Step();
        if (depth > MaxDepth)
        {
            _isCut = true;
            return place;
        }

        switch (place.Expression)
        {
            case ILConversion { Value: var value, Boxes: false } conversion:
                CodePlace converted = Simplify(place.With(value), depth + 1);
                return conversion.Unboxes ? converted.With(conversion with { Value = converted.Expression }) : converted;
            case ILArgument argument when place.Scope.Passed(argument.Index) is { } passed && Sources(place) is [null]:
                return Simplify(passed, depth + 1);
            case ILLocal when place.Scope.Caller is not null && Sources(place) is [{ } only]:
                return Simplify(only, depth + 1);
            case ILIndirect { Address: var address } when Simplify(place.With(address), depth + 1) is { Expression: ILAddress { Of: var of } } pointed:
                return pointed.With(of);
            case ILAddress { Of: var of } address:
                CodePlace held = Simplify(place.With(of), depth + 1);
                return held.With(address with { At = PositionIn(held.Scope, place), Of = held.Expression });
            // What a state machine's field holds is found in the code of the state machine alone.
            case ILField { Target: { } target, Field.OfStateMachine: false } field:
                CodePlace holder = Simplify(place.With(target), depth + 1);
                return holder.With(field with { At = PositionIn(holder.Scope, place), Target = holder.Expression is ILAddress { Of: var pointedTo } ? pointedTo : holder.Expression });
            case ILElement element when Together(place, [element.Array, .. element.Indexes], depth) is (var scope, [var array, .. var indexes]):
                return new CodePlace(scope, element with { At = PositionIn(scope, place), Array = array, Indexes = [.. indexes] });
            case ILLength length:
                CodePlace measured = Simplify(place.With(length.Array), depth + 1);
                return measured.With(length with { At = PositionIn(measured.Scope, place), Array = measured.Expression });
            case ILCast cast:
                CodePlace inner = Simplify(place.With(cast.Value), depth + 1);
                return inner.With(cast with { At = PositionIn(inner.Scope, place), Value = inner.Expression });
            case ILCall call:
                CodePlace? given = GivenBack(place, call, depth);
                return given ?? (Together(place, call.Arguments, depth) is var (from, arguments) ? new CodePlace(from, call with { At = PositionIn(from, place), Arguments = [.. arguments] }) : place);
            default:
                return place;
        }
    }

    // Where the code of a run comes to an expression: at the call that leads to it, when that is in a method called.
    private static int PositionIn(CodeScope scope, CodePlace place)
    {
        int at = place.Expression.At;
        for (CodeScope from = place.Scope; !ReferenceEquals(from, scope) && from.Caller is { } caller; from = caller)
        {
            at = from.CalledAt;
        }

        return at;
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

        if (call is { Method.IsPlainRead: true, Arguments: [var reference] })
        {
            return Simplify(place.With(reference), depth + 1) is { Expression: ILAddress { Of: var of } } pointed ? pointed.With(of) : null;
        }

        if (call.Creates || call.Method.ReturnsNothing || Enter(place.Scope, call) is not { } callee || !OnlyReads(callee.Flow))
        {
            return null;
        }

        CodePlace? only = null;
        foreach (CodePlace returned in Returned(callee))
        {
            CodePlace simple = Simplify(returned, depth + 1);
            if (simple.Expression is ILField { Target: null } shared)
            {
                // A static field is the same wherever it is read.
                simple = place.With(shared with { At = PositionIn(place.Scope, simple) });
            }

            if (ReferenceEquals(simple.Scope, callee) || (simple.Expression is not (ILField or ILElement or ILArgument or ILLocal) && returned.Expression.Unconverted is not ILArgument)
                || (only is { } other && !other.Is(simple)))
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
        or { Name: "FastAllocateString", Type: "System.String" }
        or { Name: "MemberwiseClone", Type: "System.Object" } or { Name: "AllocateUninitializedClone", Type: "System.Runtime.CompilerServices.RuntimeHelpers" };

    /// <summary>Whether a call gives back the object that it was made by, as the methods of a builder do.</summary>
    public bool ReturnsItsObject(CodeScope scope, ILCall call)
    {
        return !call.Creates && !call.Method.ReturnsNothing && Enter(scope, call) is { } callee && Returned(callee).ToList() is [_, ..] returned && returned.TrueForAll(IsItsObject);

        bool IsItsObject(CodePlace value) => value.IsThis ? value.Scope.Flow.HasOneValue(value.Expression)
            : value.Expression is ILCall { Arguments: [var on, ..] } next && ReturnsItsObject(value.Scope, next) && IsItsObject(value.With(on));
    }

    // The method that runs when the call is made: an override of the one it names, by the object, or by what the code declares
    // the object as when it is not there or not read.
    private CodeMember? Reached(CodeScope caller, ILCall call) => !call.ByObject ? call.Method
        : call.Argument(0) is { } by ? Reached(call.Method, new CodePlace(caller, by))
        : call.Method.IsVirtual ? null : call.Method;

    private CodeMember? Reached(CodeMember called, CodePlace by) => !called.IsVirtual ? called
        : Read(by, by.Scope.Depth).Object is { } address && TypeAt(address) is { } type ? code.Override(called, type)
        : by.Expression is ILCall { Creates: true, Method: var constructor } ? code.OverrideInNew(called, constructor)
        : DeclaredTypeOf(by) is { } declared ? code.Override(called, Named(declared, by.Scope))
        : null;

    /// <summary>Whether the compiler may have put a method into its callers whose IL neither the dump nor this machine has.</summary>
    public bool IsUnread(CodeMember called) => called.MayInline && code.Lacks(called);

    /// <summary>
    /// Whether the compiler may have put another run of a method into the code of one that the method already is in. It does
    /// where the calls that lead to the two are not of one kind: what the code calls by its name, and what it chose by the object.
    /// </summary>
    public bool IsAgain(CodeScope caller, ILCall call)
    {
        if (!call.Method.MayInline || Reached(caller, call) is not { } method || code.Method(method) is not { } body || !caller.IsIn(body))
        {
            return false;
        }

        // A method that always calls itself never returns: the compiler has code of its own for that one.
        if (ReferenceEquals(caller.Flow.Method, body) && caller.Flow.Returns.All(r => caller.Flow.IsPassedBefore(call.At, r)))
        {
            return false;
        }

        for (CodeScope at = caller; at.Caller is { } outer; at = outer)
        {
            if (ReferenceEquals(at.Flow.Method, body) && !method.IsGeneric && outer.Flow.CallAt(at.CalledAt)?.IsOpen == call.IsOpen)
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>Whether a call by an object may run a method that a class of the program has of its own.</summary>
    public bool MayOverride(CodeMember called) => called.IsVirtual && code.MayOverride(called);

    /// <summary>Whether a call can run a method of the program: one that it names, or one that a delegate or an object of a class of the program leads to.</summary>
    public bool MayCallProgram(ILCall call) =>
        call.Method is not { CallsDelegate: false, Definition: (var module, _, _) } called || CodeReader.IsOfProgram(module) || (call.ByObject && MayOverride(called));

    /// <summary>
    /// Whether a call compares strings or numbers by .NET's own code, which works whatever the values are: no class of the
    /// program has a comparison of its own, and no comparison was made of a method of the program.
    /// </summary>
    public bool IsComparisonOfFramework(CodeScope scope, ILCall call) => call.Method is { IsComparison: true, OfType: [_, ..] types }
        && types.All(t => code.IsOfFramework(Named(t, scope))) && !code.MayOverride(call.Method) && !_makesComparisons.Value;

    /// <summary>Whether a call is by a value of a type of .NET's own, which runs none of the program's code: a number that is formatted, for one.</summary>
    public string By18(ScopedOperation o) { var a = o.Call?.Argument(0); var v = a is ILAddress { Of: var z } ? z : a is ILConversion { Value: var y } ? y : a; if (v is null) return "-"; var t = DeclaredTypeOf(new CodePlace(o.Scope, v)); var c = o.Scope.Caller?.Flow.CallAt(o.Scope.CalledAt)?.Method; return $"{a!.GetType().Name} {v.GetType().Name}@{v.At} type {t?.Kind} {t?.Parameter} guessed {IsGuessed(o.Scope, o.Call!)} may {MayGuess(o.Scope, o.Call!.Method)} lacks {o.Scope.Frame.LacksProfile} tier {code.Compiled.Tier(o.Scope.Frame.Method, o.Scope.Frame.Address).Tier} guesses {(o.Scope.Frame.NativeFlow?.Guesses is { } g ? string.Join(",", g.Select(x => x is { } y1 ? $"{y1:x}:{runtime.GetTypeByMethodTable(y1)?.Name}" : "?")) : "null")}"; }

    public bool IsByValueOfFramework(CodeScope scope, ILCall call)
    {
        return Is(call.Argument(0));

        bool Is(ILExpression? by) => by switch
        {
            ILAddress { Of: var value } => IsOfFramework(value),
            ILConversion { Boxes: true, Value: var value } => IsOfFramework(value),
            ILCast { Value: var value } => Is(value),
            ILChoice { Values: var values } => values.All(Is),
            _ => false,
        };

        bool IsOfFramework(ILExpression value) => DeclaredTypeOf(new CodePlace(scope, value)) is { } type && code.IsOfFramework(Named(type, scope));
    }

    /// <summary>Whether a call asks a collection of .NET's own for the object that goes through it, which it always gives.</summary>
    public bool GivesEnumerator(CodeScope scope, ILCall call) => call is { ByObject: true, Method: { Name: "GetEnumerator", Type: "System.Collections.Generic.IEnumerable<T>" or "System.Collections.IEnumerable" }, Arguments: [var by] }
        && Simplify(new CodePlace(scope, by)) is var collection && DeclaredTypeOf(collection) is { } type && code.IsCollection(Named(type, collection.Scope));

    /// <summary>Whether a call goes through the items of a collection of .NET's own, which runs none of the program's code and works whatever they are.</summary>
    public bool IsOfEnumerator(CodeScope scope, ILCall call) => GivesEnumerator(scope, call)
        || (call is { ByObject: true, Arguments: [var by] } && Simplify(new CodePlace(scope, by)) is { Expression: ILCall given, Scope: var giving } && GivesEnumerator(giving, given));

    /// <summary>
    /// Whether the compiler could only guess which method a call by an object or a delegate reaches: the method was given the
    /// object, or has it from one that it was given, so that it can be of any type that is declared so.
    /// </summary>
    public bool IsGuessed(CodeScope scope, ILCall call) => call is { ByObject: true, Creates: false, Arguments: [var by, ..] } && IsGiven(new CodePlace(scope, by), call.Method, 0);

    /// <summary>
    /// Whether the compiler can have guessed which method a call by an object or a delegate reaches, and put its code there: it
    /// guesses by what the call reached before, and the code then compares that with what it reaches now.
    /// </summary>
    public bool MayGuess(CodeScope scope, CodeMember called) => !(scope is { Caller: null, IsProgram: true, Frame.LacksProfile: true }) && (scope.Frame.NativeFlow?.Guesses is not { } guesses
        // For a delegate the code compares the address that it calls, and no type.
        || guesses.Any(g => !called.CallsDelegate || g is not { } address || runtime.GetTypeByMethodTable(address) is null));

    private bool IsGiven(CodePlace place, CodeMember? called, int depth)
    {
        Step();
        place = Simplify(place);
        return depth <= MaxDepth && place.Expression switch
        {
            ILArgument or ILLocal => Sources(place) is [_, ..] sources && sources.All(s => s is { } source ? IsGiven(source, called, depth + 1) : place is { Expression: ILArgument, Scope.Caller: null } && IsOpen()),
            ILChoice { Values: var values } => values.All(v => IsGiven(place.With(v), called, depth + 1)),
            ILField { Target: { } target } => IsOpen() && IsGiven(place.With(target), null, depth + 1),
            ILElement { Array: var array } => IsOpen() && IsGiven(place.With(array), null, depth + 1),
            ILCall { ByObject: true, Creates: false, Arguments: [var by, ..], Method: var made } => IsOpen() && IsGiven(place.With(by), made, depth + 1),
            _ => false,
        };

        bool IsOpen() => called is null || (DeclaredTypeOf(place) is { } type && code.IsOpen(Named(type, place.Scope), called));
    }

    /// <summary>The operations of the whole method of a frame; null when its IL is not read.</summary>
    public IReadOnlyList<ScopedOperation>? Operations(CrashFrame frame)
    {
        if (!_operations.TryGetValue(frame, out IReadOnlyList<ScopedOperation>? found))
        {
            found = StatementOperations.OfMethod(frame, this);
            _operations.Add(frame, found);
        }

        return found;
    }

    /// <summary>Whether the native code of a frame has, or may have, a call that only throws.</summary>
    public bool MayThrow(CrashFrame frame)
    {
        if (!_mayThrow.TryGetValue(frame, out bool mayThrow))
        {
            _mayThrow[frame] = mayThrow = StatementOperations.MayThrow(Operations(frame), this);
        }

        return mayThrow;
    }

    // What a type parameter stands for, where the code that called its method names that.
    internal static DeclaredType Named(DeclaredType type, CodeScope scope)
    {
        for (CodeScope at = scope; type is { Kind: ClrElementType.Var or ClrElementType.MVar, Parameter: { } position } && at.Caller is { } caller; at = caller)
        {
            if (caller.Flow.CallAt(at.CalledAt)?.Method is not { } called || !called.Is(at.Flow.Method.Member)
                || (type.Kind == ClrElementType.Var ? called.OfType : called.OfMethod) is not { IsEmpty: false } named || position >= named.Length)
            {
                break;
            }

            type = named[position];
        }

        return type;
    }

    private DumpValue Read(CodePlace place, int depth)
    {
        Step();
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
                DumpValue pointed = Read(place.With(address), depth + 1);
                return place.Scope.Flow.Method.Operations[place.Expression.At].Code == OpCodes.Ldind_Ref
                    ? pointed.Kind switch
                    {
                        // The address of a variable that refers to an object is read as that object.
                        DumpValueKind.Reference or DumpValueKind.Something => pointed,
                        DumpValueKind.Struct => Value(pointed.Bits, ClrElementType.Class, null, pointed.IsStale),
                        _ => DumpValue.Unknown,
                    }
                    : pointed.Kind == DumpValueKind.Struct ? pointed : DumpValue.Unknown;
            case ILField or ILElement:
                LaterChange change = IsNow ? LaterChange.None : Changes.Since(place);
                DumpValue held = change == LaterChange.Any ? DumpValue.Unknown : Held(place, depth);
                return change == LaterChange.None || held is { Kind: DumpValueKind.Reference or DumpValueKind.Number, Bits: 0 } ? held : DumpValue.Unknown;
            case ILLength { Array: var measured }:
                return Read(place.With(measured), depth + 1).Object is { } counted && ObjectAt(counted) is { IsArray: true } && _memory.Read(counted + (ulong)_memory.PointerSize, out int length)
                    ? DumpValue.Number(length) : DumpValue.Unknown;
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
            case ILOther { At: >= 0 and var made } when place.Scope.Flow.Method.Operations[made].Code == OpCodes.Newarr:
                return DumpValue.Something;
            case ILCall { Method: var made } when AlwaysReturns(made):
                return DumpValue.Something;
            case ILCall { Creates: false } call:
                return Call(place, call, depth);
            default:
                return DumpValue.Unknown;
        }
    }

    // What a field or an element holds in the dump.
    private DumpValue Held(CodePlace place, int depth) => place.Expression switch
    {
        ILField { Target: null, Field: var field } => StaticField(field) is { Field: var found, Address: var at } ? Static(found, at) : DumpValue.Unknown,
        ILField { Target: { } target, Field: var field } => Field(Read(place.With(target), depth + 1), field, place.With(target)),
        ILElement { Array: var array, Indexes: [var index] } => Element(Read(place.With(array), depth + 1), Read(place.With(index), depth + 1)),
        _ => DumpValue.Unknown,
    };

    // A variable as the library reads it where the frame stopped; one that it does not read, or whose object it does not
    // tell, by the expression that wrote it.
    private DumpValue Variable(CodePlace place, int depth)
    {
        DumpValue read = place.Scope is { Caller: null, HasFrame: true } && (IsNow || !Changes.IsWritten(place)) ? place.Scope.Frame.Variable(place.Expression) : DumpValue.Unknown;
        if (read.Kind is not (DumpValueKind.Unknown or DumpValueKind.Something))
        {
            return read;
        }

        DumpValue written = Sources(place) switch
        {
            [{ } only] => Read(only, depth + 1),
            [null] when !place.Scope.HasFrame && place is { Scope: { Caller: null } start, Expression: ILArgument first } => start.Given(first.Index) is { } given ? DumpValue.Reference(given) : DumpValue.Unknown,
            // The library names no place for an argument the code no longer uses, though a register may still hold it.
            [null] when place is { Scope: { Caller: null } scope, Expression: ILArgument kept } && OriginMatcher.Register(scope, kept.Index) is { } register
                && scope.Frame.Passed(register, kept) is { Kind: not DumpValueKind.Unknown } value => value,
            [null] when place.Expression is ILArgument inlined && place.Scope.Passed(inlined.Index) is { } passed => Read(passed, depth + 1),
            [null] when place is { Scope: { Caller: null } scope, Expression: ILArgument argument } && Passed is { } passed => passed(scope.Frame, argument.Index, p => Read(p, depth + 1)),
            _ => DumpValue.Unknown,
        };
        return read.Kind == DumpValueKind.Something && written.Object is null ? read : written;
    }

    private DumpValue Call(CodePlace place, ILCall call, int depth)
    {
        if (IsConversion(call.Method) && call.Arguments is [var number])
        {
            return Read(place.With(number), depth + 1);
        }

        if (call is { Method.IsPlainRead: true, Arguments: [ILAddress { Of: var of }] })
        {
            return Read(place.With(of), depth + 1);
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

    private DumpValue Field(DumpValue holder, CodeMember field, CodePlace from)
    {
        if (holder.Object is { } address)
        {
            return Field(TypeAt(address), field) is { } found ? Value(found.GetAddress(address), FieldSignatures.KindOf(found), StructOf(found)) : DumpValue.Unknown;
        }

        return holder is { Kind: DumpValueKind.Struct, Bits: var at } && Field(holder.Type ?? LayoutOf(from, field), field) is { } inner
            ? Value(at + (ulong)inner.Offset, FieldSignatures.KindOf(inner), StructOf(inner), holder.IsStale)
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
            ? Value(address + found.Type.ElementsOffset + ((ulong)at * (ulong)found.Type.ComponentSize), type.ElementType, type)
            : DumpValue.Unknown;
    }

    // What memory of a type holds; for a struct, where it is.
    private DumpValue Value(ulong address, ClrElementType kind, ClrType? type, bool isStale = false)
    {
        if (address == 0)
        {
            return DumpValue.Unknown;
        }

        if (ObjectReader.IsReference(kind))
        {
            return !_memory.ReadPointer(address, out ulong reference) ? DumpValue.Unknown : reference != 0 && isStale ? DumpValue.Something : DumpValue.Reference(reference);
        }

        if (kind == ClrElementType.Struct)
        {
            return new DumpValue(DumpValueKind.Struct, address, type, isStale);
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
            // Something can be of another type.
            return cast.OrNull && value.Kind == DumpValueKind.Something ? DumpValue.Unknown : value;
        }

        ClrType? actual = TypeAt(address);
        ClrType? last = null;
        for (ClrType? type = actual; type is not null; type = type.BaseType)
        {
            if (type.Name == cast.Type.Name)
            {
                return value;
            }

            last = type;
        }

        // An instantiation may convert to another one, which its name does not tell, and the dump can lack a base class.
        return actual is null || last is not { Name: "System.Object" } ? DumpValue.Unknown
            : cast.ToPlainClass ? DumpValue.Null
            : cast.ToPlainInterface && actual.EnumerateInterfaces().ToList() is { Count: > 0 } implemented ? implemented.Any(i => i.Name == cast.Type.Name) ? value : DumpValue.Null
            : DumpValue.Unknown;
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
            "ceq" => DumpValue.Number(a == b ? 1 : 0),
            "clt" => DumpValue.Number(a < b ? 1 : 0),
            "cgt" => DumpValue.Number(a > b ? 1 : 0),
            _ => DumpValue.Unknown,
        });
    }

    private static bool IsNullable(ClrType? type) => type?.Name?.StartsWith("System.Nullable<", StringComparison.Ordinal) == true;
}
