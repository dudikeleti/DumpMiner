// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Reflection.Emit;
using DumpMiner.Analysis;
using DumpMiner.Dumps;
using DumpMiner.Rules;
using Microsoft.Diagnostics.Runtime;

namespace DumpMiner.Code;

/// <summary>An expression that the statement which failed needed to be a value, and what speaks for it being the one that was not.</summary>
/// <param name="Place">The expression.</param>
/// <param name="Frame">The position of the frame that ran the statement.</param>
/// <param name="Shape">Whether using it asks for the memory that the instruction asked for.</param>
/// <param name="Origin">Whether the instruction got its value from where the expression reads it.</param>
/// <param name="Missing">Whether the dump shows it null or zero; null when it does not show it.</param>
internal sealed record FaultingCandidate(CodePlace Place, int Frame, Agreement Shape, Agreement Origin, bool? Missing)
{
    /// <summary>The operation that needed the value; null when it is not known.</summary>
    public ScopedOperation? By { get; init; }

    /// <summary>
    /// Whether the code of a method that handed the object on can have failed for it, or not: the dump lacks some of the code that
    /// led to the instruction, and a method that gives something else on one way keeps the check of its object.
    /// </summary>
    public bool IsUnsure { get; init; }
}

/// <summary>
/// Finds which value was null or zero at the statement that threw an exception. Two readings of the crash have to agree:
/// the expressions of the statement's IL with what they hold in the dump, and the instruction that failed with where its
/// native code got the value.
/// </summary>
internal sealed class FaultingValueFinder
{
    private const string Monitor = "System.Threading.Monitor";

    // Where the elements of an array and the characters of a string start, after its length.
    private const int FirstElement = 2 * sizeof(ulong);
    private const int FirstCharacter = sizeof(ulong) + sizeof(int);
    private const int MaxCopies = 8;

    private readonly DumpSession _session;
    private readonly ClrRuntime _runtime;
    private readonly ExpressionReader _expressions;
    private readonly OriginMatcher _origins;
    private readonly OriginMatcher _possible;
    private readonly CrashStack _stack;
    private readonly CallSites _calls;
    private readonly ReturningCall _returning;
    private readonly bool _zero;

    // Whether the exception itself says that a value was refused.
    private bool _refused;

    // Whether the instruction can have got its value from each of several places.
    private bool _undecided;

    private FaultingValueFinder(DumpSession session, ClrRuntime runtime, CodeReader code, CrashStack stack, bool zero)
    {
        _session = session;
        _runtime = runtime;
        _stack = stack;
        _zero = zero;
        _expressions = new ExpressionReader(session, runtime, code, stack);
        _origins = new OriginMatcher(runtime, _expressions, session.AsyncMethods);
        _possible = new OriginMatcher(runtime, _expressions, session.AsyncMethods, fillsGaps: true);
        _calls = new CallSites(stack, _expressions, _origins);
        _returning = new ReturningCall(_expressions, _origins, _calls);
        _expressions.Changes.CalledBy = frame => stack.Frames.TakeWhile(f => !ReferenceEquals(f, frame));
        _expressions.Passed = _calls.Read;
    }

    /// <summary>The candidates that the last search weighed, in the order the statement uses them.</summary>
    public IReadOnlyList<FaultingCandidate> Candidates { get; private set; } = [];

    /// <summary>The candidate that is the value; null when none or more than one can be.</summary>
    public FaultingCandidate? Found { get; private set; }

    /// <summary>The value the failing instruction used, traced back through the native code; null when it was not read.</summary>
    public NativeValue? Native { get; private set; }

    /// <summary>
    /// The file with the code of the first method of the program that failed, or passed the value on, when neither the dump
    /// nor this machine has that code, so it was not searched; null when it was, or when the exception tells of no value.
    /// </summary>
    public string? MissingFile { get; private set; }

    public CrashStack Stack => _stack;

    public ExpressionReader Reader => _expressions;

    /// <summary>Searches for the value; null when the exception tells of none, or its stack is not known.</summary>
    public static FaultingValueFinder? Search(DumpSession session, ClrRuntime runtime, CodeReader code, ClrException exception, ClrThread? thread)
    {
        string? type = exception.Type?.Name;
        if (Environment.GetEnvironmentVariable("ONLY") is { Length: > 0 } only && !exception.StackTrace.Any(f => (f.Method?.Type?.Name + "." + f.Method?.Name).Contains(only, StringComparison.Ordinal))) return null;
        if (type is not ("System.NullReferenceException" or "System.DivideByZeroException" or "System.ArgumentNullException" or "System.InvalidOperationException")
            || CrashStack.Read(session, runtime, code, exception, thread) is not { } stack)
        {
            return null;
        }

        var finder = new FaultingValueFinder(session, runtime, code, stack, type == "System.DivideByZeroException");
        switch (type)
        {
            case "System.NullReferenceException":
                finder.Dereferenced();
                break;
            case "System.DivideByZeroException":
                finder.Divided();
                break;
            case "System.ArgumentNullException":
                // Read as an object: ClrMD can describe the field without its type, and ReadStringField then throws. A name
                // that the dump lacks, or has only the first characters of, is not the same as no name or another one.
                if (!exception.AsObject().TryReadObjectField("_paramName", out ClrObject parameter) || parameter is { IsNull: false, Type: not { IsString: true } })
                {
                    return null;
                }

                string? name = parameter.IsNull ? null : parameter.AsString();
                IMemoryReader memory = session.Target.DataReader;
                if (!parameter.IsNull && (!memory.Read(parameter.Address + (ulong)memory.PointerSize, out int length) || length != name?.Length))
                {
                    return null;
                }

                finder.Guarded(name);
                break;
            default:
                finder.Unwrapped();
                break;
        }

        if (finder.Found is null && (finder._refused || type is "System.NullReferenceException" or "System.DivideByZeroException")
            && stack.Frames.FirstOrDefault(static f => CodeReader.IsOfProgram(f.Method.Type.Module)) is { Method: var failed } && code.Lacks(failed))
        {
            finder.MissingFile = CodeTarget.FileName(failed.Type.Module);
        }

        return finder;
    }

    /// <summary>
    /// What was found, for a reader: the expression, the places that held the value, and what shows it, with where on the
    /// heap and from which member it came when that is known. Null when nothing was found.
    /// </summary>
    /// <param name="sources">The debug information of the dump's modules, for the names of variables.</param>
    public (FaultingValue Value, MissingPlace? Place, MissingOrigin? Origin)? Describe(SourceLines sources)
    {
        if (Found is not { } found)
        {
            return null;
        }

        _expressions.StartAgain();
        var tracer = new ValueTracer(_stack, _calls, _expressions, _origins, new ExpressionText(sources), sources, _session.Target.DataReader, _zero);
        ValueTrace trace = tracer.Trace(found.Place, found.Frame, Native);
        List<FaultingValueBasis> basis = [];
        if (found.Missing == true)
        {
            basis.Add(FaultingValueBasis.Read);
        }

        if (found.Origin >= Agreement.Fits)
        {
            basis.Add(FaultingValueBasis.Instruction);
        }

        if (_refused)
        {
            basis.Add(FaultingValueBasis.Exception);
        }

        var value = new FaultingValue
        {
            Missing = _zero ? MissingValue.Zero : MissingValue.Null,
            Expression = trace.Expression,
            Method = trace.Method,
            Source = trace.Source,
            Sources = trace.Sources,
            From = trace.From,
            Basis = basis.Count == 0 ? [FaultingValueBasis.OnlyCandidate] : basis,
            SetSince = _expressions.ReadNow(found.Place).IsMissing(_session.Target.DataReader, _zero) == false,
        };
        return (value, trace.Place, trace.Origin is { } origin ? new MissingOrigin(origin, Failed(found.Place, trace.Last)) : null);
    }

    // The statements that the frames can have stopped in on the value's way from where it was read to where it was used, with those of
    // the methods that the compiler put into them.
    private List<CodePart> Failed(CodePlace used, (CodePlace Place, int Frame) read)
    {
        List<CodePart> parts = [];
        foreach (CrashFrame frame in _stack.Frames.Take(read.Frame + 1))
        {
            if (frame.Flow is { Method: var method })
            {
                (int start, int end) = frame.Stopped ?? (0, method.Operations.Count);
                parts.Add(new CodePart(method, start, end));
            }
        }

        foreach (CodePlace place in (CodePlace[])[used, read.Place])
        {
            for (CodeScope? scope = place.Scope; scope?.Caller is not null; scope = scope.Caller)
            {
                parts.Add(new CodePart(scope.Flow.Method, 0, scope.Flow.Method.Operations.Count));
            }
        }

        return parts;
    }

    // An instruction read or wrote memory through a pointer that was null.
    private void Dereferenced()
    {
        int at = 0;
        Func<OpCode, bool>? only = null;
        (NativeValue Pointer, long? Displacement)? native = null;
        CrashFrame frame = _stack.Frames[0];
        if (_stack.Stop == CrashStop.Throw)
        {
            if (IsHelper(frame, "ThrowNullReferenceException"))
            {
                at = 1;
            }
            else if (frame is { NativeFlow: { } calling, Native: { } calls } && calls.Target(frame.Stop)?.Method?.Name.Contains("].", StringComparison.Ordinal) == true)
            {
                // The runtime's own method that reads or writes an element of an array with several dimensions.
                only = static code => code == OpCodes.Call;
                native = (calling.Register(calls.FirstArgument, frame.Stop), 0);
            }
            else
            {
                // Code that throws the exception itself says nothing of a value.
                return;
            }
        }
        else if (frame.Method.Type.Name == "System.Runtime.CompilerServices.CastHelpers")
        {
            // The runtime's own method for an operation of the caller, which passed the object on.
            (only, int argument) = frame.Method.Name switch
            {
                ['U', 'n', 'b', 'o', 'x', ..] => (static code => code == OpCodes.Unbox || code == OpCodes.Unbox_Any, 1),
                ['S', 't', 'e', 'l', 'e', 'm', ..] => (static code => code.Name!.StartsWith("stelem", StringComparison.Ordinal), 0),
                ['L', 'd', 'e', 'l', 'e', 'm', ..] => (static code => code.Name!.StartsWith("ldelem", StringComparison.Ordinal), 0),
                _ => ((Func<OpCode, bool>?)(static _ => false), 0),
            };
            at = 1;
            if (_stack[1] is { NativeFlow: { } flow, Native: { } code } caller && code.Argument(argument) is { } register)
            {
                native = (flow.Register(register, caller.Stop), 0);
            }
        }
        else
        {
            native = frame.NativeFlow?.NearNull();
            if (native is null && frame.NativeFlow is not null)
            {
                return;
            }
        }

        if (_stack[at] is not { } failing)
        {
            return;
        }

        Native = native?.Pointer.WhenMissing();
        bool throughCall = _stack.Stop == CrashStop.FaultInCall;
        bool returns = frame.Flow?.Method.Member is not ({ ReturnsNothing: true } or { ValueType.Kind: ClrElementType.Float or ClrElementType.Double });
        int size = at == 0 && frame.NativeFlow is { } stopped ? stopped.AccessSize(returns) : 0;

        // What the operations that were asked last need, the calls that handed the instruction's object on, and whether it told its own operation.
        List<FaultingCandidate> asked = [];
        HashSet<ScopedOperation> handing = [];
        bool isTold = false;
        List<FaultingCandidate> uses = Search(failing, at, native is not null, Uses);
        bool isLeftOver = Found is { Origin: not Agreement.Agrees, Missing: not true } && failing.IsOptimized && !isTold && !throughCall && only is null;

        // Whatever the method uses the pointer for: an argument that came in the register is null.
        if (Found is null && !throughCall && Native is { Kind: NativeValueKind.Passed, Register: { } passed } && failing.Flow is { } called)
        {
            var scope = new CodeScope(failing, called);
            for (int i = 0; i < called.Method.ArgumentCount && Found is null; i++)
            {
                var argument = new ILArgument(Math.Max(called.Method.IndexOf(0), 0), i);
                if (called.Method.Parameter(i)?.Type is null or { IsReference: true } or { Kind: ClrElementType.ByRef or ClrElementType.Pointer or ClrElementType.Var or ClrElementType.MVar }
                    && OriginMatcher.Register(scope, i) == passed && ExpressionReader.Sources(new CodePlace(scope, argument)) is [null])
                {
                    Found = Weigh(new CodePlace(scope, argument), at, Agreement.Unknown, Native);
                }
            }
        }

        // Where the code went on with the object that a method had been called on, also in a statement before this one, that call would
        // have failed for it. Where it can have gone on with another object as well, what the instruction got tells which it was. A
        // method that can give null needs its object first: the instruction then failed for that null, when it got one from there.
        if (Found is { By: { Inputs: [var used, ..] } user } last && last.Place.Is(user.Place(used)))
        {
            FaultingCandidate[] had = [.. _returning.FirstUses(user, Native).Select(u => Weigh(u.Object, last.Frame, Agreement.Agrees, Native, u.By.Index) with { By = u.By })
                .Where(static c => c.Origin != Agreement.Contradicts && c.Missing != false).OrderByDescending(static c => c.Origin)];
            Found = Distinct(had.Select(static c => c.By is { } by ? c with { Place = by.Place(by.Inputs[0]) } : c)) switch
            {
                [] => last,
                [var single] => single.Place.Is(last.Place) ? last : single,
                _ when Array.FindAll(had, static c => c.Place.Expression is ILConstant { Value: null }) is [_, ..] nulls =>
                    last.Origin == Agreement.Agrees && Array.TrueForAll(nulls, c => c.By?.Is(user) == true) ? last : null,
                var first => first.FindAll(static c => c.Origin == Agreement.Agrees) is [var agreed] ? agreed : null,
            };
        }

        // Where only that nothing else fits tells which value was missing, it must be known of each that it does not.
        if (isLeftOver && Found is { } left && asked.Exists(c => !_expressions.Simplify(c.Place).Is(_expressions.Simplify(left.Place)) && IsLost(c)))
        {
            Found = null;
        }

        // An object that is used twice was missing at the first use: what a method gives back of it only says it longer. Where the
        // code may have left that one out, it was needed at one of them, and only the way that they share is known.
        if (Found is { } found)
        {
            CodePlace same = _expressions.Simplify(found.Place);
            FaultingCandidate[] alike = [.. uses.Concat(Candidates).Where(c => c.Frame == found.Frame && _expressions.Simplify(c.Place).Is(same))];
            FaultingCandidate first = alike.FirstOrDefault(c => IsAlwaysBefore(c, found)) ?? found;
            FaultingCandidate[] others = [.. alike.Where(c => c.Shape != Agreement.Contradicts && c.Origin != Agreement.Contradicts && !IsAlwaysBefore(first, c))];
            Found = found with
            {
                Place = ExpressionReader.HandedOn(first.Place).Cast<CodePlace?>().FirstOrDefault(p => Array.TrueForAll(others, o => ExpressionReader.HandedOn(o.Place).Any(p!.Value.Is))) ?? same,
            };
        }

        (List<FaultingCandidate> Candidates, bool Told) Uses(IReadOnlyList<ScopedOperation> operations)
        {
            List<FaultingCandidate> candidates = [.. operations.Select(o => Candidate(o)).OfType<FaultingCandidate>()];
            Func<FaultingCandidate, bool?>? told = at != 0 || throughCall || frame.NativeFlow is not { } flow ? null : Told(flow, operations);
            isTold = false;
            if (told is not null)
            {
                bool?[] says = [.. candidates.Select(told)];
                isTold = says.Contains(true);
                candidates = [.. candidates.Zip(says, (c, isOne) => isOne is null && !isTold ? c : c with
                {
                    // The compiler can have put the method that a call by an object reaches there, when it knew the object's type.
                    Shape = isOne == true ? Agreement.Agrees : isOne is null && c.By is { } by && StatementOperations.MayHide([by], _expressions) ? Agreement.Unknown : Agreement.Contradicts,
                })];
            }

            if (failing.IsOptimized)
            {
                AddHandedOn(candidates);
            }

            asked = candidates;
            return (candidates, isTold);
        }

        // What an operation needs, if that can be what the instruction found missing.
        FaultingCandidate? Candidate(ScopedOperation operation, Agreement? known = null)
        {
            // What the framework gets by itself is there, or it would not work.
            if (only?.Invoke(operation.Code) == false || Pointer(operation) is not { } pointer || _expressions.IsOfFramework(operation.Place(pointer)))
            {
                return null;
            }

            Agreement shape = known ?? (IsSure(operation, pointer) ? Agreement.Contradicts
                : throughCall ? ThroughCall(operation, native?.Displacement)
                : only is not null ? Agreement.Agrees
                : native?.Displacement is { } displacement ? Shape(operation, displacement, size) : Agreement.Unknown);
            FaultingCandidate candidate = Weigh(operation, pointer, at, shape, Native);
            return candidate.Missing == true || !IsOwnState(operation, pointer) || candidate.Origin >= Told(operation) || (Native is not null && _possible.Match(candidate.Place, Native, operation.Index) >= Told(operation)) ? candidate : null;
        }

        // Whether the code found the object before it came to the operation.
        bool IsSure(ScopedOperation operation, ILExpression pointer) =>
            IsThere(operation.Scope, operation.Index, pointer) || (operation.Scope.Caller is null && failing.IsBeforeWait(operation.Index));

        IEnumerable<CodePlace> CallsBefore(FaultingCandidate user, IEnumerable<CodePlace> stored) =>
            _returning.CallsBefore(user.Place, user.By).Concat(stored.SelectMany(s => _returning.CallsBefore(s, new ScopedOperation(s.Scope, s.Expression.At))));

        // Whether a method handed the object of its call on, and the code does not show to what: any instruction after it can then be the
        // first to need the object. Another use that gets it from there shows it, and the instruction is not of that one.
        bool IsLost(FaultingCandidate candidate) => candidate is { Shape: Agreement.Contradicts, Origin: not Agreement.Contradicts, Missing: not false, By: { Call: { ByObject: true, Method.HandsOnTask: false } call } by }
            && !handing.Contains(by) && MayBeCounted(candidate, failing) && _expressions.HandsOnUnread(by.Place(call)) && !IsSure(by, call.Arguments[0])
            && !asked.Exists(c => !ReferenceEquals(c, candidate) && IsHandedOn(c.Place, candidate.Place)
                && CallsBefore(c, _expressions.Beginnings(c.Place).SelectMany(_origins.StoredBefore)).Any(l => by.Is(new ScopedOperation(l.Scope, l.Expression.At))));

        // Whether an expression can be the object that another one is, handed on or put where the code reads it.
        bool IsHandedOn(CodePlace place, CodePlace from)
        {
            CodePlace own = _expressions.Simplify(from);
            HashSet<CodePlace> seen = [];
            var open = new Stack<CodePlace>([place]);
            while (open.TryPop(out CodePlace at))
            {
                _expressions.Step();
                CodePlace simple = _expressions.Simplify(at);
                if (simple.Is(own))
                {
                    return true;
                }

                foreach (CodePlace before in seen.Add(simple) ? _expressions.HandedOnFrom(simple).Concat(_origins.StoredBefore(simple)) : [])
                {
                    open.Push(before);
                }
            }

            return false;
        }

        // The code after a method can be what needs the object first that the method handed on, also through several of them and in the
        // next statement: the instruction then fits the call that was made on it, though it reads for what the method gave.
        void AddHandedOn(List<FaultingCandidate> candidates)
        {
            var open = new Stack<FaultingCandidate>(candidates.Where(static c => c.Shape != Agreement.Contradicts));
            handing.Clear();
            while (open.TryPop(out FaultingCandidate? user))
            {
                // The method can also have put its object where the code reads it, and the code that in a variable.
                IReadOnlyList<CodePlace> read = _expressions.Beginnings(user.Place);
                CodePlace[] stored = [.. read.SelectMany(_origins.StoredBefore)];
                CodePlace used = (read, stored) is ([_], [var only]) ? only : user.Place;
                foreach (CodePlace call in CallsBefore(user, stored).Where(static c => c.Expression is ILCall { ByObject: true }))
                {
                    var operation = new ScopedOperation(call.Scope, call.Expression.At);
                    int listed = candidates.FindIndex(c => c.By?.Is(operation) == true);
                    if ((listed < 0 || candidates[listed].Shape == Agreement.Contradicts) && handing.Add(operation) && _expressions.HandsOnUnread(call)
                        && (listed < 0 ? Candidate(operation, Agreement.Fits) : candidates[listed] with { Shape = Agreement.Fits }) is { } handed && IsAlways(handed.Place, operation.Index, used) is not false and var isAlways)
                    {
                        if (isAlways is null || user.IsUnsure)
                        {
                            handed = handed with { Shape = Agreement.Agrees, IsUnsure = true };
                        }

                        if (listed < 0)
                        {
                            candidates.Insert(candidates.FindIndex(c => ReferenceEquals(c, user)), handed);
                        }
                        else
                        {
                            candidates[listed] = handed;
                        }

                        open.Push(handed);
                    }
                }
            }

            // Whether an expression can be what the instruction used on all ways that lead there. The compiler leaves no check to
            // code that uses the object on one of them only. Where the dump lacks what a way has, the methods in between can tell it;
            // null when they do not.
            bool? IsAlways(CodePlace place, int use, CodePlace used)
            {
                Agreement least = Native is { Kind: NativeValueKind.Choice, Choices: var ways } ? ways.Min(w => _possible.Match(place, w, use)) : Agreement.Fits;
                return least >= Agreement.Fits || (least == Agreement.Unknown && _expressions.IsAlways(used, place)) ? true : least == Agreement.Unknown ? null : false;
            }
        }
    }

    // Finds what was missing among what the operations need of the statement that the map gives the code of the frame at a position
    // to, or of others whose code can be in it, and returns the last candidates: "uses" gives those of some operations, and
    // whether the instruction itself told which of them it ran for.
    private List<FaultingCandidate> Search(CrashFrame failing, int at, bool hasNative, Func<IReadOnlyList<ScopedOperation>, (List<FaultingCandidate> Candidates, bool Told)> uses)
    {
        (List<FaultingCandidate> candidates, bool told) = uses(at == 0 ? _calls.Statement(failing) : _calls.Stopped(at));
        Decide(candidates, at, proven: told);
        if (Found is { Origin: Agreement.Agrees } agreed && hasNative && failing.IsOptimized && Elsewhere(agreed) is [_, ..] rivals)
        {
            Found = null;
            Decide([.. rivals.Append(agreed).OrderBy(static c => c.By?.Outermost.Index)], at, proven: told);
        }

        if (told && !_undecided && Found is not { Origin: Agreement.Agrees } && failing.IsOptimized && _calls.Method(failing) is { } whole)
        {
            // What the instruction says can be as true of another statement.
            FaultingCandidate[] others = [.. uses(whole).Candidates.Where(c => c.Shape == Agreement.Agrees && (Found is null ? c.Origin == Agreement.Agrees : c.By?.IsMisplaced == true))];
            if (others.Length > 0)
            {
                List<FaultingCandidate> alike = Found is { } named ? [.. others.Append(named).OrderBy(static c => c.By?.Outermost.Index)] : [.. others];
                Found = null;
                Decide(alike, at, proven: true);
            }
        }

        if (hasNative && !told && !_undecided && Found is not { Origin: Agreement.Agrees } && (Found is null || failing.IsOptimized) && _calls.Method(failing) is { } method)
        {
            // Optimized code can run a part of one statement within another, and the map then names the other one. What the
            // instruction agrees with anywhere in the method is more certain than what only fits it in that statement. It is
            // what was missing only if the map can have given its code to that one.
            FaultingCandidate? fits = Found;
            Found = null;
            (candidates, told) = uses(method);
            if (Environment.GetEnvironmentVariable("DMDBG4") is { } o5 && $"{failing.Method.Type.Name}.{failing.Method.Name}".EndsWith(o5)) { Console.Error.WriteLine($"whole told {told} fits {(fits is null ? "null" : Say(fits))} native {Show(Native)}"); foreach (var c in candidates) Console.Error.WriteLine($"  use {Say(c)} misplaced {(c.By?.IsMisplaced)}"); }
            static string Show(NativeValue? v) => v is null ? "null" : $"{v.Kind}(now {v.Now:x} reg {v.Register} disp {v.Displacement:x} base {Show(v.Base)} choices [{string.Join(" ; ", v.Choices.Select(Show))}])";
            Agreement least = failing.LacksMap ? Agreement.Unknown : Agreement.Fits;

            // Where the code itself puts null there, a method whose code is not read can be what does.
            bool putsNull = Native?.CodeNull is not null;
            List<FaultingCandidate> agreeing = [.. candidates.Where(c => told ? c.Shape != Agreement.Contradicts : c.Shape >= least && (c.Origin == Agreement.Agrees || (putsNull && c.Origin == Agreement.Unknown && _expressions.MayBeOfUnread(c.Place))))];
            Decide([.. agreeing.Where(c => MayBeCounted(c, failing))], at, proven: told);
            bool isCut = StatementOperations.LacksCalled(method, _expressions);
            if (Found is { } one && (isCut || MayBeAnother(one, candidates.Where(c => MayBeCounted(c, failing)))))
            {
                Found = null;
                _undecided = true;
            }

            Found ??= agreeing.Exists(static c => c.Shape != Agreement.Contradicts) || fits is null || isCut || HasRival(fits, candidates, failing) ? null : First(fits);
            Found ??= OnlyIn(method, candidates);
        }

        return candidates;

        // Where the code first needs the same value: it does not come past a call by an object that is missing.
        FaultingCandidate First(FaultingCandidate fits) => candidates.Where(c => c is { Shape: Agreement.Agrees, Missing: not false, By: { } by } && MayBeCounted(c, failing)
            && fits.By?.IsBeside(by) == false && Distinct([fits, c]).Count == 1).Prepend(fits).MinBy(static c => c.By?.Outermost.Index)!;

        // What else the instruction can be of: a value that another statement, of which the map can have given it to this one, got from
        // the same place. Of a statement that the method comes to only after this one the code before the instruction would tell, but not
        // that the value is of another call of the same method, nor of one that the compiler put the code of there as well.
        List<FaultingCandidate> Elsewhere(FaultingCandidate agreed)
        {
            bool tellsLater = failing.Native is { IsWhole: true } && Native?.OfCalls.Any(r => !_returning.Is(agreed.Place, r)) != true;
            return uses([.. (_calls.Method(failing) ?? []).Where(o => o.IsMisplaced)]).Candidates
                .FindAll(c => c.Shape != Agreement.Contradicts && c.Origin == Agreement.Agrees && (!tellsLater || IsLeftOut(agreed, c) || AreOfCalls(agreed.Place, c.Place)));
        }

        // Whether two values are not the same one, and each is what a call returned, or was read from that.
        bool AreOfCalls(CodePlace first, CodePlace second) => IsOfCall(first) && IsOfCall(second) && !_expressions.Simplify(first).Is(_expressions.Simplify(second));

        bool IsOfCall(CodePlace place) => _expressions.Simplify(place) is { Expression: var read } simple
            && (read is ILCall { Creates: false } || (read is ILField { Target: { } target } && IsOfCall(simple.With(target))));
    }

    // Whether the value that an operation needs is sure to be there: it was just made, or the way to the operation found that it
    // is not null, in its method or in one that passed it on. Another one was, then. What the code reads again can have
    // changed since, so that a test of what it read first does not say it.
    private bool IsThere(CodeScope scope, int at, ILExpression needed, int depth = 0)
    {
        ILExpression value = Computed(needed);
        if (Environment.GetEnvironmentVariable("DMDBG10") == scope.Flow.Method.Member.Name) { Console.Error.WriteLine($"  there {at} {value.GetType().Name} one {(value is ILArgument or ILLocal ? scope.Flow.HasOneValue(value) : null)} told {scope.Flow.IsAlwaysTold(at, (tested, isSet) => { Console.Error.WriteLine($"    test {tested.GetType().Name} {tested.At} {isSet}"); return isSet && ILExpression.Same(tested, value); })} depth {depth}"); }
        return depth < MaxCopies && (value switch
        {
            ILCall call => call.Creates || _expressions.GivesEnumerator(scope, call) || (_expressions.ReturnsItsObject(scope, call) && IsThere(scope, call.At, call.Arguments[0], depth)),
            ILArgument argument when scope.Caller is { } caller => (caller.Flow.CallAt(scope.CalledAt) is { Creates: true } && argument.Index == 0)
                || (scope.Flow.HasOneValue(argument) && scope.Passed(argument.Index) is { } passed && ReferenceEquals(passed.Scope, caller) && IsThere(caller, scope.CalledAt, passed.Expression, depth + 1)),
            ILLocal => ExpressionReader.Sources(new CodePlace(scope, value), (tested, isSet) => isSet && ILExpression.Same(tested, value)) is [_, ..] sources
                && sources.All(s => s is { Expression: var written } && IsThere(scope, written.At, written, depth + 1)),
            _ => false,
        } || scope.Flow.IsAlwaysTold(at, (tested, isSet) => (isSet ? tested : TextOf(tested)) is { } told && IsSame(Computed(told))));

        bool IsSame(ILExpression tested) => ILExpression.Same(tested, value) && (value is ILArgument or ILLocal ? scope.Flow.HasOneValue(value) : tested.At == value.At);

        // What a variable that is written in one place holds was computed there.
        ILExpression Computed(ILExpression expression)
        {
            expression = expression.Unconverted;
            for (int i = 0; i < MaxCopies && scope.Flow.OnlyValue(expression) is { } only; i++)
            {
                expression = only.Unconverted;
            }

            return expression;
        }

        // The text that a call found to be neither null nor empty.
        static ILExpression? TextOf(ILExpression tested) =>
            tested is ILCall { Method: { Type: "System.String", Name: "IsNullOrEmpty" or "IsNullOrWhiteSpace" }, Arguments: [var text] } ? text : null;
    }

    // What the instruction that failed says of the operation it ran for: the call whose object it checked or loaded, or the
    // type it checked an object to be of. Of each candidate, whether it is that one, or null when the instruction does not tell; null
    // when it says nothing at all.
    private Func<FaultingCandidate, bool?>? Told(NativeFlow flow, IReadOnlyList<ScopedOperation> operations)
    {
        if (flow.Prepared() is var (target, loaded))
        {
            if (!loaded)
            {
                return Calls(IsCalled);
            }

            // The object of the call is a field of the one that was null.
            CodePlace[] holders = [.. operations.Where(o => o.Scope.Flow.CallAt(o.Index) is { Creates: false, Method.IsStatic: false } call && _origins.IsMethod(target, call.Method, o.Scope))
                .SelectMany(o => _returning.FirstUses(o)).Select(u => _expressions.Simplify(u.Object)).Where(static p => p.Expression is ILField { Target: not null, Field.OfStruct: false })
                .Select(static p => p.With(((ILField)p.Expression).Target!))];
            return c => c.Shape == Agreement.Agrees && c.By is { Code: var code } && code == OpCodes.Ldfld && Array.Exists(holders, h => h.Is(_expressions.Simplify(c.Place))) ? true : null;
        }

        return flow.ComparedWith() is not { } compared || _runtime.GetTypeByMethodTable(compared) is not { } type ? null
            : type.IsValueType ? static c => c.By?.Code is { } code && (code == OpCodes.Unbox || code == OpCodes.Unbox_Any) ? true : null
            : Calls((_, call) => ExpressionReader.Declares(type, call.Method) == true);

        // The object that such a call is made by was needed before it where the method that gave it was called on it as well: a
        // check that comes right before the call can only be of the first of these.
        Func<FaultingCandidate, bool?> Calls(Func<CodeScope, ILCall, bool> isOne)
        {
            ScopedOperation[] calls = [.. operations.Where(o => o.Code == OpCodes.Callvirt && o.Scope.Flow.CallAt(o.Index) is { } call && isOne(o.Scope, call))];
            ScopedOperation[] first = [.. calls.SelectMany(o => _returning.FirstUses(o)).Select(static u => u.By)];
            return c => c.By is not { } by ? null : Array.Exists(first, by.Is) ? true : Array.Exists(calls, by.Is) ? false : null;
        }

        // The method itself, or one that the compiler put there, which calls it by its own object.
        bool IsCalled(CodeScope scope, ILCall call) => _origins.IsMethod(target, call.Method, scope) || (_expressions.Enter(scope, call) is { Flow: var flow } inner
            && Enumerable.Range(0, flow.Method.Operations.Count).Any(i => flow.CallAt(i) is { Creates: false, Method.IsStatic: false, Arguments: [ILArgument { Index: 0 }, ..] } next && IsCalled(inner, next)));
    }

    // A division had a zero divisor.
    private void Divided()
    {
        CrashFrame frame = _stack.Frames[0];
        List<FaultingCandidate> candidates = [];
        if (_stack.Stop == CrashStop.Fault || IsHelper(frame, "ThrowDivideByZeroException"))
        {
            int at = _stack.Stop == CrashStop.Fault ? 0 : 1;
            NativeValue? divisor = at == 0 ? frame.NativeFlow?.ZeroDivisor()?.WhenMissing() : null;
            if (_stack[at] is not { } failing || (at == 0 && frame.NativeFlow is not null && divisor is null))
            {
                return;
            }

            Native = divisor;
            Search(failing, at, divisor is not null, operations => ([.. operations.Where(static o => o.Code.Name is "div" or "div.un" or "rem" or "rem.un" && o.Inputs is [_, not ILConstant])
                .Select(o => Weigh(o, o.Inputs[1], at, Agreement.Agrees, divisor))], false));
            return;
        }

        // The library divides numbers that no instruction does, such as decimals, with methods of its own.
        if (CrashStack.IsProgram(frame) || Program() is not (> 0 and var program))
        {
            return;
        }

        foreach ((ScopedOperation operation, ILCall call) in _calls.Calls(program))
        {
            if (call.Method.Name is "op_Division" or "op_CheckedDivision" or "op_Modulus" or "Divide" or "Remainder" or "Mod" or "DivRem"
                && call.Method.Type.StartsWith("System.", StringComparison.Ordinal) && call.Method.Parameters.Length >= 2)
            {
                candidates.Add(Weigh(operation, call.Argument(call.Method.IsStatic ? 1 : 2)!, program, Agreement.Agrees, null));
            }
        }

        Decide(candidates, program, proven: true);
    }

    // A method refused a null argument, and the exception names the parameter, though not always: the compiler's lock does not.
    private void Guarded(string? parameter)
    {
        _refused = true;
        int program = Program();
        int last = program < 0 ? _stack.Frames.Count - 1 : program;
        bool known = false;
        bool isHidden = false;
        for (int i = 0; i <= Math.Min(last + 3, _stack.Frames.Count - 1) && Found is null; i++)
        {
            // The name is of the first method that has such a parameter. Those that called it can have one too, which is the same
            // value only where the method called has it as well. The program's own check can name a parameter of the method that
            // called it, which is one of the program too.
            if (known && (i > last || !HasParameter(_stack.Frames[i - 1].Flow, parameter)))
            {
                return;
            }

            if (i > last && !CrashStack.IsProgram(_stack.Frames[i]))
            {
                continue;
            }

            // The code that throws, or calls what throws, runs where a value was found to be null.
            CrashFrame frame = _stack.Frames[i];
            NativeValue? tested = frame.NativeFlow?.FoundZero().FirstOrDefault()?.WhenMissing();
            bool? decided = string.IsNullOrEmpty(parameter) ? true : Named(parameter, i, tested);
            isHidden |= decided is null;
            known |= HasParameter(frame.Flow, parameter) || _calls.Stopped(i).Any(o => HasParameter(o.Scope.Flow, parameter));
            if (Found is null && i <= last)
            {
                // Up to .NET 9 the runtime itself takes a lock, and its exception names no parameter: a lock has only one.
                bool lockOfNull = parameter is null && i == program && _stack[i - 1] is { Method.Type.Name: Monitor };
                List<(ScopedOperation By, ILExpression Passed)> refused = [];
                foreach ((ScopedOperation operation, ILCall call) in _calls.Calls(i))
                {
                    if ((lockOfNull ? LockedBy(call) : Refused(call, parameter, byProgram: i == program && operation.Scope.IsProgram)) is { } passed && !_expressions.IsNumber(operation.Place(passed))
                        && (lockOfNull || MayUse(operation.Scope, call, a => ReferenceEquals(a, passed))))
                    {
                        refused.Add((operation, passed));
                    }
                }

                known |= refused.Count > 0;
                Native = tested ??= refused is [var (by, first), ..] ? _calls.Given(i, by, first)?.WhenMissing() : null;
                Decide([.. refused.Select(r => Weigh(r.By, r.Passed, i, Agreement.Agrees, tested))], i, proven: true, named: !string.IsNullOrEmpty(parameter));
            }

            // What a run that no frame shows was passed is not what the frame's caller passed to the first one, unless that is missing too.
            if (isHidden && Found is { Missing: not true })
            {
                Found = null;
                Native = null;
                return;
            }

            // A method of the framework that has no such parameter and is not told a name ran one that has, which its code does not tell.
            Native = Found is null ? null : Native ?? tested;
            if (Found is null && (decided == false || (!known && i < last && !IsTold(frame) && _calls.MayHide(frame))))
            {
                return;
            }
        }

        static bool IsTold(CrashFrame frame) => frame.Method.Name?.StartsWith("Throw", StringComparison.Ordinal) == true || frame.Method.Type.Name?.Contains("+<", StringComparison.Ordinal) == true
            || frame.Flow?.Method.Member.Parameters.Any(static p => p.Type.Kind == ClrElementType.String) == true;

        static bool HasParameter(ILFlow? flow, string? parameter) => flow is not null && parameter is not null && IndexOf(flow.Method.Member, parameter) is not null;
    }

    // The parameters of that name of a frame's method and of those whose code can be in it. False when what is known of them
    // does not tell which one was refused; null when it can have been that of a run that the frame does not show.
    private bool? Named(string parameter, int at, NativeValue? tested)
    {
        CrashFrame frame = _stack.Frames[at];
        bool shared = _calls.IsShared(at);
        List<FaultingCandidate> candidates = [];
        List<FaultingCandidate> unread = [];
        foreach (IGrouping<CodeScope, ScopedOperation> operations in _calls.Stopped(at).GroupBy(static o => o.Scope))
        {
            CodeScope scope = operations.Key;
            if (IndexOf(scope.Flow.Method.Member, parameter) is not { } index || !CanRefuse(scope, index))
            {
                continue;
            }

            foreach (int use in scope.Caller is not null ? [0] : frame.LacksMap || shared ? operations.Select(static o => o.Index) : [operations.First().Index])
            {
                var argument = new ILArgument(use, index);
                var place = new CodePlace(scope, argument);
                if (_expressions.IsNumber(place))
                {
                    // A number is never null, also where the parameter can be of any type.
                    continue;
                }

                FaultingCandidate candidate = Weigh(place, at, Agreement.Agrees, tested);
                if (candidate.Missing == true || candidate.Origin == Agreement.Agrees || (candidate.Missing is null && Refuses(operations, argument)))
                {
                    candidates.Add(candidate);
                }
                else if (candidate is { Missing: null, Origin: not Agreement.Contradicts } && operations.Any(o => Checks(o, argument)))
                {
                    unread.Add(candidate);
                }
            }
        }

        Decide(candidates, at, proven: true, named: true);
        if (Found is { } found && (found.Origin != Agreement.Agrees || tested is { Kind: NativeValueKind.Constant }) && Distinct([found, .. unread]).Count > 1)
        {
            // One that is null now may not have been the first to be.
            Found = null;
            Native = null;
            return false;
        }

        return Found is not null || !shared || !candidates.Exists(static c => c.Missing != false && c.Origin != Agreement.Contradicts) ? true : null;

        // Whether the method threw, or called what throws, where the argument was found to be null.
        bool Refuses(IGrouping<CodeScope, ScopedOperation> operations, ILArgument argument)
        {
            ScopedOperation[] thrown = at == 0 ? [.. operations.Where(static o => o.Code == OpCodes.Throw)] : shared ? [.. operations] : [];
            return thrown.Length > 0 && (at == 0 && frame.LacksMap ? Array.TrueForAll(thrown, o => Checks(o, argument)) : Array.Exists(thrown, o => Checks(o, argument)));
        }

        bool Checks(ScopedOperation operation, ILArgument argument) => operation.Scope.Flow.RunsWhenNull(operation.Index, argument)
            || (at != 0 && operation.Scope.Flow.CallAt(operation.Index) is { } call && Refused(call, parameter, byProgram: false) is { } value && ILExpression.Same(value, argument));
    }

    // Whether a method can refuse a parameter that is null. Another one can have a parameter of that name as well and only test it,
    // or only keep it, as a dictionary does with a value.
    private bool CanRefuse(CodeScope scope, int parameter) =>
        Enumerable.Range(0, scope.Flow.Method.Operations.Count).Any(i => scope.Flow.Method.Operations[i].Code == OpCodes.Throw || scope.Flow.CallAt(i) is not null)
        && Uses(scope, parameter);

    // Whether a method does more with a parameter than to keep it, or to give it back.
    private bool Uses(CodeScope scope, int parameter)
    {
        ILFlow flow = scope.Flow;
        return Enumerable.Range(0, flow.Method.Operations.Count).Any(i => flow.CallAt(i) is { } call ? MayUse(scope, call, IsOfParameter) : !IsKept(i) && flow.Inputs(i).Any(IsOfParameter));

        // What a call returns is something else; the call itself is looked at where it is.
        bool IsOfParameter(ILExpression expression) => expression is ILArgument { Index: var index } ? index == parameter : expression is not ILCall && expression.Parts.Any(IsOfParameter);

        // The method that makes a state machine only gives it what its body checks.
        bool IsKept(int at) => flow.Method.Operations[at].Code?.Name is { } name
            && (name is "ret" or "stsfld" || (name == "stfld" && flow.FieldAt(at) is { OfStateMachine: false }) || name.StartsWith("stelem", StringComparison.Ordinal));
    }

    // Whether the method that a call runs uses what it is passed: its code is not read, or does.
    private bool MayUse(CodeScope scope, ILCall call, Func<ILExpression, bool> isPassed) =>
        Enumerable.Range(0, call.Arguments.Length).Where(i => isPassed(call.Arguments[i])).ToArray() is [_, ..] passed
        && (_expressions.Enter(scope, call) is not { } entered || Array.Exists(passed, i => Uses(entered, call.Creates ? i + 1 : i)));

    private static ILExpression? LockedBy(ILCall call) => call.Method.Type == Monitor ? call.Argument(0) : null;

    // The argument of a call that the method called refuses when it is null, with an exception that names the parameter so.
    private static ILExpression? Refused(ILCall call, string? parameter, bool byProgram)
    {
        bool ofLibrary = call.Method.Type.StartsWith("System.", StringComparison.Ordinal);
        if (ofLibrary && call.Method is { IsStatic: true } && call.Method.Name.StartsWith("ThrowIfNull", StringComparison.Ordinal))
        {
            return call.Arguments is [var value, ILConstant { Value: var name }, ..] && (string?)name == parameter ? value : null;
        }

        if (!byProgram || string.IsNullOrEmpty(parameter))
        {
            return null;
        }

        if (ofLibrary)
        {
            // A method of the library names its own parameter.
            return IndexOf(call.Method, parameter) is { } position ? call.Argument(position) : null;
        }

        // A guard of the program's own is told the name with the value.
        return !call.Creates && call.Arguments.Any(a => a is ILConstant { Value: string told } && told == parameter)
            ? call.Arguments.FirstOrDefault(a => a.Unconverted is ILField { Field.SourceName: var field } && field == parameter)
            : null;
    }

    private string Say(FaultingCandidate c) { string text; try { text = ExpressionWriterText(c); } catch (Exception e) { text = e.GetType().Name; } return $"{text} {c.Place.Expression.GetType().Name}@{c.Place.Expression.At} by {c.By?.Index} {c.By?.Code} in {c.By?.Scope.Flow.Method.Member.Name} outer {c.By?.Outermost.Index} shape {c.Shape} origin {c.Origin} missing {c.Missing}"; }
    private string ExpressionWriterText(FaultingCandidate c) => _expressions.Simplify(c.Place) is var p ? TextOfPlace(p.Expression, 0) : "";
    private static string TextOfPlace(ILExpression e, int d) => d > 6 ? ".." : e switch { ILField f => (f.Target is null ? "" : TextOfPlace(f.Target, d + 1) + ".") + f.Field.Name, ILCall c => c.Method.Name + "(" + string.Join(",", c.Arguments.Select(a => TextOfPlace(a, d + 1))) + ")", ILArgument a => "arg" + a.Index, ILLocal l => "loc" + l.Index, ILConstant k => "const", ILConversion v => TextOfPlace(v.Value, d + 1), ILCast v => TextOfPlace(v.Value, d + 1), _ => e.GetType().Name };

    // Whether a method needs another value that can as well be the one that the instruction needed. To one that is null now, that
    // is another one that can have been null, whose code the map can have given to the same statement and that does not come after
    // it. To others, it is one that can have come from where the instruction's did.
    private bool HasRival(FaultingCandidate fits, List<FaultingCandidate> uses, CrashFrame failing)
    {
        if (fits.Missing != true)
        {
            return Distinct([fits, .. uses.Where(c => c is { Shape: not Agreement.Contradicts, Missing: not false }
                && ((fits.Shape != Agreement.Agrees && c.Origin == Agreement.Fits) || (c.By?.IsMisplaced == true && MayFit(c))))]).Count > 1;
        }

        // What a method reads of its object is not known where its code is not read, nor is that it does not.
        return Distinct([fits, .. uses.Where(c => c.Shape != Agreement.Contradicts && c.Origin >= fits.Origin
            && c.Missing != false && c.By?.IsMisplaced == true && IsLeftOut(fits, c))]).Count > 1;
    }

    // Whether a value that the instruction agrees with can as well be one that it only fits: the same field of another object, unless
    // the code always comes to one that is still missing first, or what the same operation needs in another run of the method. Where
    // a method that calls itself last only goes back to its start, all runs share their instructions.
    private bool MayBeAnother(FaultingCandidate found, IEnumerable<FaultingCandidate> uses) =>
        uses.Any(c => c is { Shape: not Agreement.Contradicts, Origin: Agreement.Fits, Missing: not false } && (IsOfOtherRun(c.By, found.By) || (IsOfSame(c.Place, found.Place) && !(found.Missing == true && IsAlwaysBefore(found, c)))));

    private static bool IsOfOtherRun(ScopedOperation? one, ScopedOperation? other) =>
        one is { } first && other is { } second && first.Index == second.Index && ReferenceEquals(first.Scope.Flow, second.Scope.Flow) && !first.Scope.Is(second.Scope);

    private bool IsOfSame(CodePlace first, CodePlace second) => _expressions.LastRead(first).Any(f => _expressions.LastRead(second).Any(s => (f, s) switch
    {
        (ILField one, ILField other) => one.Field.Is(other.Field),
        (ILElement, ILElement) => true,
        _ => false,
    }));

    // Whether the instruction can have got its value from a candidate for all that is known.
    private bool MayFit(FaultingCandidate candidate) => Native is { } native && _possible.Match(candidate.Place, native, candidate.By?.Index) != Agreement.Contradicts;

    // Whether code of .NET needs what an object of its own keeps for that code alone. It is there, unless something speaks for it.
    private static bool IsOwnState(ScopedOperation operation, ILExpression needed)
    {
        CodePlace? from = operation.Place(needed);
        for (int i = 0; i < MaxCopies && from is { Scope: { IsProgram: false } scope } at; i++)
        {
            ILExpression value = at.Expression.Unconverted;
            if (value is ILField { Target: not null, Field.IsHidden: true })
            {
                return true;
            }

            from = scope.Flow.OnlyValue(value) is { } only ? at.With(only) : value is ILArgument argument ? scope.Passed(argument.Index) : null;
        }

        return false;
    }

    // How sure it must be that a value came from such an object. Where the method of .NET itself stopped, its object is what the
    // instruction is most likely of; the code that it gave to another method is used there with objects that are all right.
    private static Agreement Told(ScopedOperation operation) => operation.Scope.Caller is null ? Agreement.Fits : Agreement.Agrees;

    // Whether the map gives the code that needs a value to the statement a frame stopped in, or can have done so.
    private static bool MayBeCounted(FaultingCandidate candidate, CrashFrame failing) =>
        failing.LacksMap || failing.Stopped is not (var start, var end) || (candidate.By?.Outermost is (_, var index) && index >= start && index < end) || candidate.By?.IsMisplaced == true;

    // The one candidate that a whole method has: nothing else in it, or in what the compiler can have put there, fits.
    private FaultingCandidate? OnlyIn(IReadOnlyList<ScopedOperation> method, List<FaultingCandidate> uses) =>
        Distinct(uses.Where(static c => c.Shape != Agreement.Contradicts && c.Origin != Agreement.Contradicts && c.Missing != false)) is [{ Shape: Agreement.Agrees } only]
            && !StatementOperations.LacksCalled(method, _expressions) && !StatementOperations.MayHide(method, _expressions)
                ? only
                : null;

    // The value of a T? that has none was asked for.
    private void Unwrapped()
    {
        const string Getter = "get_Value";
        if (_stack.Stop != CrashStop.Throw || !_stack.Frames[0].Method.Name!.EndsWith("InvalidOperation_NoValue", StringComparison.Ordinal))
        {
            return;
        }

        int at = 1;
        while (_stack[at] is { } helper && helper.Method.Type.Name?.StartsWith("System.Nullable<", StringComparison.Ordinal) == true)
        {
            at++;
        }

        if (_stack[at] is null)
        {
            return;
        }

        _refused = true;

        // The getter gets the address of the T?; what the compiler put into the method, or converts it, does not.
        NativeValue? address = _stack.Frames[at - 1].Method.Name == Getter && _stack.Frames[at] is { NativeFlow: { } flow, Native: { } native, Stop: var stop } ? flow.Register(native.FirstArgument, stop) : null;
        List<FaultingCandidate> candidates = [];
        foreach ((ScopedOperation operation, ILCall call) in _calls.Calls(at))
        {
            if (call.Method is { Type: "System.Nullable<T>", Name: Getter or "op_Explicit" } && call.Argument(0) is { } wrapped)
            {
                FaultingCandidate candidate = Weigh(operation, wrapped is ILAddress { Of: var of } ? of : wrapped, at, Agreement.Agrees, null);
                candidates.Add(address is null ? candidate : candidate with { Origin = _origins.MatchAddress(candidate.Place, address) });
            }
        }

        Decide(candidates, at, proven: true);
    }

    private FaultingCandidate Weigh(ScopedOperation by, ILExpression needed, int frame, Agreement shape, NativeValue? native) =>
        Weigh(by.Place(needed), frame, shape, native, by.Index) with { By = by };

    private FaultingCandidate Weigh(CodePlace place, int frame, Agreement shape, NativeValue? native, int? use = null) =>
        new(place, frame, shape, native is null ? Agreement.Unknown : Origin(place, native, use), _expressions.Read(place).IsMissing(_session.Target.DataReader, _zero));

    // Whether the missing value came from the place. Of x ?? y it did not when it came from x, which the code had found to be there.
    // A way that the dump's code does not show can have brought y.
    private Agreement Origin(CodePlace place, NativeValue missing, int? use)
    {
        Agreement found = Match(place);
        if (found < Agreement.Fits || missing.Choices.Any(static c => c.Kind == NativeValueKind.Unknown))
        {
            return found;
        }

        ILookup<bool, CodePlace> ways = _expressions.Ways(place).ToLookup(static w => w.IsRuledOut, static w => w.Value);
        return ways[true].Any(w => Match(w) >= Agreement.Fits) && ways[false].All(w => Match(w) == Agreement.Contradicts) ? Agreement.Contradicts : found;

        Agreement Match(CodePlace from) => _origins.Match(from, missing, use);
    }

    // Proven: the exception itself says that one of them was missing. Named: it names the parameter that they were passed as.
    private void Decide(List<FaultingCandidate> candidates, int at, bool proven, bool named = false)
    {
        if (Environment.GetEnvironmentVariable("DMDBG4") is { } o4 && _stack.Frames.Any(q => $"{q.Method.Type.Name}.{q.Method.Name}".EndsWith(o4))) { var f4 = _stack.Frames[at]; Console.Error.WriteLine($"at {at} of {string.Join(" < ", _stack.Frames.Select(q => (q.Method.Name == "MoveNext" ? q.Method.Type.Name!.Split((char)43).Last() + "." : "") + q.Method.Name))} stop {_stack.Stop} proven {proven} lacks {f4.LacksMap} shared {_calls.IsShared(at)} statement {f4.Statement} stopped {f4.Stopped} native {f4.NativeFlow is not null} at {f4.Stop} of {f4.Native?.Instructions.Count} value {Sh(Native, 0)}"); static string Sh(NativeValue? v, int d) => v is null ? "-" : d > 5 ? ".." : $"{v.Kind}({v.Now:x} r{v.Register} +{v.Displacement:x} {(v.Slot is null ? "" : "slot")} {v.Target?.Method?.Name} {(v.Base is null ? "" : Sh(v.Base, d + 1))}{(v.Index is null ? "" : " idx")}{string.Join(" | ", v.Choices.Select(q => Sh(q, d + 1)))})"; for (int i = Math.Max(0, f4.Stop - 45); f4.Native is not null && i < Math.Min(f4.Stop + 4, f4.Native.Instructions.Count); i++) Console.Error.WriteLine($"  {(i == f4.Stop ? ">" : " ")} {f4.Native.Instructions[i].IP:x} {f4.Native.Instructions[i]}"); foreach (var c in candidates) Console.Error.WriteLine($"  cand {Say(c)} misplaced {(c.By?.IsMisplaced)}"); }
        if (_calls.IsShared(at))
        {
            DecideShared(candidates, at, named);
            return;
        }

        _undecided = false;
        CrashFrame failing = _stack.Frames[at];
        Candidates = [.. Candidates, .. candidates];

        // A value that is there now was missing then only if the program wrote it since; the instruction must say so.
        List<FaultingCandidate> fitting = [.. candidates.Where(static c => c.Shape != Agreement.Contradicts && c.Origin != Agreement.Contradicts && (c.Missing != false || c.Origin == Agreement.Agrees))];
        List<FaultingCandidate> possible = [.. fitting.Where(c => !(c.Origin == Agreement.Agrees && Native?.OfCall is { } returned && _returning.IsAnother(c.Place, returned)))];
        List<FaultingCandidate> distinct = Distinct(possible);
        if (OfCall(WithoutCopies(Distinct(possible.Where(static c => c.Origin == Agreement.Agrees)))) is [_, ..] certain)
        {
            // Of the places the instruction fits, those that do not read a value now are the ones it can have read null from. Null
            // itself, put there by the code on one of the ways, is what any method that is not read can have returned as well.
            // Where the code itself puts null on one of the ways, only an expression that is null there, and known to have the values of
            // the others, tells more.
            NativeValue? none = Native?.CodeNull;
            Found = none is not null && distinct.Exists(c => c.Origin == Agreement.Unknown && _expressions.MayBeOfUnread(c.Place)) && !certain.Exists(c => IsNone(c) && HasOthers(c)) ? null
                : certain is [var one] ? (none is null || one.Missing == true || (_origins.Match(one.Place, none) != Agreement.Contradicts && !IsLoaded(one.Place)) ? one : null)
                : certain.Where(static c => c.Missing != false).ToList() is [{ Missing: true } still, .. var others] && (others.Count == 0 || IsFirst(still, others)) ? still
                : none is not null && certain.Where(IsNone).ToList() is [var whole] ? whole
                : null;
            _undecided = Found is null;
            bool IsNone(FaultingCandidate candidate) => _origins.Match(candidate.Place, none!) == Agreement.Agrees;
            bool HasOthers(FaultingCandidate candidate) => Native!.Choices.RemoveAll(static c => c.Kind == NativeValueKind.Unknown || c.CodeNull is not null) is [_, ..] others
                && others.All(o => _origins.Match(candidate.Place, o) > Agreement.Unknown);

            // Whether the code gets a value by a load alone, whichever way it comes.
            bool IsLoaded(CodePlace place) => _expressions.Simplify(place).Expression is ILField { Field.OfStruct: false } or ILElement;

            // That a variable has the object which held the value does not say that no other one had it as well. The same field
            // of an object that is not known can be what was missing, unless the code first came to one that is still missing.
            // Nor does that a method returned the value say which call of it did, where one that the code does not show may call it.
            // That one can also be what put null there, also where the value of another way is that of the expression: it can
            // get the same object. When the dump shows that object missing, the code did not come past the operation that needs it.
            if (Found is { } agreeing && (IsOpen(agreeing) || MayBeAnother(agreeing, possible)
                || (failing.IsOptimized && (Native?.OfCalls.Any(r => _returning.MayBeAnother(failing, agreeing.Place, r)) == true
                    || (none is not null && _returning.MayBeFromHidden(failing, agreeing.Place, agreeing.By, agreeing.Missing == true))))))
            {
                Found = null;
                _undecided = true;
            }

            return;
        }

        if (possible.Count < fitting.Count)
        {
            // The method returned the value to a call that the code does not show: no other expression is what that one returned.
            Found = null;
        }
        else if (distinct is [var only])
        {
            // Where the instruction says what it needed, a call that can run a method which is not known needed its object before.
            Found = only.Missing == true || (proven ? only.Shape == Agreement.Agrees : only.Origin == Agreement.Fits || (only.Shape == Agreement.Agrees && !failing.IsOptimized)) ? only : null;
        }
        else if (distinct is [{ Missing: true } first, .. var later] && IsFirst(first, later))
        {
            Found = first;
        }
        else if (Distinct(possible.Where(c => c.Shape == Agreement.Agrees || MayFit(c) || MayReturn(c))) is [{ Shape: Agreement.Agrees, Origin: Agreement.Fits } fits])
        {
            // Only this one is needed as the instruction needed it, and only this one is as far into an object as where that got its value.
            Found = fits;
        }

        if (Found is { Origin: not Agreement.Agrees } likely && Native is not null && failing.IsOptimized && (likely.Missing == true
            ? !proven && likely.By is { } by && _returning.MayBeElsewhere(failing, by)
            : (likely.Origin == Agreement.Fits || proven) && (proven ? _returning.MayBeHidden(failing, likely.By?.Call?.Method) : _returning.MayBeFromHidden(failing, likely.Place, likely.By))))
        {
            // What only fits can be of a method that the compiler put there and the code does not name, and so can the call that
            // the instruction names.
            Found = null;
        }

        // The call that refused what it was passed can be one that the known call came to.
        if (proven && Found is { Origin: not Agreement.Agrees, Missing: not true, By: { } refused } && _calls.MayComeFromHidden(at, refused))
        {
            Found = null;
        }

        // A method that got the value, and that the compiler can have put here, may have failed before it returned.
        if (Found is { Origin: not Agreement.Agrees } last && Native is { } got && failing.IsOptimized && _returning.MayBeWithin(last.Place, got))
        {
            Found = null;
        }

        if (Found is { } found && IsOpen(found))
        {
            Found = null;
        }

        // Whether the statement always gets to the first one before the others.
        bool IsFirst(FaultingCandidate first, List<FaultingCandidate> later) =>
            !failing.LacksMap && IsReached(first, _calls.Statement(failing)) && later.All(l => IsKept(first, l) && !IsLeftOut(first, l));

        // Where a call that is not known gave the instruction its value, each call can be the one, and not only those by an object.
        // Where a check of a type did, each that the compiler can have put the code of here, which is not read, can have made it.
        bool MayReturn(FaultingCandidate candidate) => Native is not null && (Native is { Kind: NativeValueKind.Choice, Choices: var ways } ? ways : [Native]).Any(w =>
            w is { Kind: NativeValueKind.Returned, LooksUp: false, Target: null or { Method: null, Helper: null } } ? _expressions.Simplify(candidate.Place).Expression is ILCall
                : w is { Kind: NativeValueKind.Returned, Target: var target } && OriginMatcher.IsCastHelper(target) && _expressions.MayBeOfUnread(candidate.Place));
    }

    // Whether what a candidate needed can as well be there, and something that was got from it be what is missing.
    private static bool IsOpen(FaultingCandidate candidate) => candidate is { IsUnsure: true, Missing: not true };

    // The call that threw stands for several of the method, so the statement it is mapped to says nothing. A way to it that
    // found another value than the one there now is not the one taken, and what the last way left found is what was missing.
    private void DecideShared(List<FaultingCandidate> candidates, int at, bool named)
    {
        CrashFrame failing = _stack.Frames[at];
        NativeValue[] ways = [.. failing.NativeFlow?.Ways().Where(static w => w.Now is null or 0) ?? []];
        candidates = [.. candidates.Select(c =>
        {
            Agreement[] found = [.. ways.Select(w => _origins.Match(c.Place, w, c.By?.Index))];
            NativeValue[] agreeing = [.. ways.Where((_, i) => found[i] == Agreement.Agrees)];
            return c with { Origin = found.DefaultIfEmpty(Agreement.Unknown).Max(), Missing = c.Missing ?? (agreeing.Length > 0 && Array.TrueForAll(agreeing, static w => w.Now == 0) ? true : null) };
        })];
        Candidates = [.. Candidates, .. candidates];
        List<FaultingCandidate> distinct = Distinct(candidates.Where(static c => c.Shape != Agreement.Contradicts && c.Origin != Agreement.Contradicts && c.Missing != false));
        if (distinct is [var only])
        {
            // The parameter that an exception names is one of what the program called, so only the program's own calls can hide it.
            bool isCertain = ways is [var one] && only.Origin == Agreement.Agrees && !(failing.IsOptimized && one.OfCalls.Any(r => _returning.MayBeAnother(failing, only.Place, r)));
            Found = only.Missing == true || (!only.IsUnsure && (isCertain || !_calls.MayHide(failing, byProgram: named))) ? only : null;
        }
        else if (distinct is [{ Missing: true } first, .. var later] && _calls.Method(failing) is { } method && IsReached(first, method) && later.All(l => IsKept(first, l)))
        {
            Found = first;
        }

        Native = Found is { } missing && ways.Where(w => _origins.Match(missing.Place, w) == Agreement.Agrees).ToList() is [var way] ? way : null;
    }

    // Candidates that read the same place are one, and so is a field of a struct variable with the only value stored in it.
    private List<FaultingCandidate> Distinct(IEnumerable<FaultingCandidate> candidates)
    {
        List<(CodePlace Simple, FaultingCandidate Candidate)> distinct = [];
        foreach (FaultingCandidate candidate in candidates)
        {
            CodePlace simple = _expressions.Simplify(candidate.Place);
            if (_expressions.StoresOf(simple) is [var stored])
            {
                simple = _expressions.Simplify(stored);
            }

            if (!distinct.Any(d => d.Simple.Is(simple)))
            {
                distinct.Add((simple, candidate));
            }
        }

        return [.. distinct.Select(static d => d.Candidate)];
    }

    // What a method returned is one of its arguments when the instruction's value came from where the argument did. But where that
    // is null which the code itself put there, a method that can also return null of its own can have put it there.
    private List<FaultingCandidate> WithoutCopies(List<FaultingCandidate> agreeing)
    {
        CodePlace[] places = [.. agreeing.Select(c => _expressions.Simplify(c.Place))];

        // Of a part of the code, that can be on a way that is not there.
        NativeValue? none = Native?.Choices.Any(static c => c.Kind == NativeValueKind.Unknown) == true ? NativeValue.Null : Native?.CodeNull;
        return [.. agreeing.Where((_, i) => places[i].Expression is not ILCall call || Native?.OfCalls.Any(r => _returning.MayMake(places[i], call, r)) == true
            || (none is not null && MayMakeNull(places[i].Scope, call)) || !call.Arguments.Any(a => places.Any(p => p.Is(_expressions.Simplify(places[i].With(a))))))];

        bool MayMakeNull(CodeScope scope, ILCall call) => _expressions.Enter(scope, call) is { } callee
            ? ExpressionReader.Returned(callee).Any(r => r.Expression is not ILArgument && _origins.Match(r, none) == Agreement.Agrees)
            : _expressions.IsUnread(call.Method);
    }

    // Of several calls of the method that returned the value, the one that passes what the native call got.
    private List<FaultingCandidate> OfCall(List<FaultingCandidate> agreeing) => agreeing.Count > 1 && Native?.OfCall is { } returned
        && agreeing.Where(c => _returning.Is(c.Place, returned)).ToList() is [var only] ? [only] : agreeing;

    // Whether the operations always get to where a candidate is needed: none before that goes on elsewhere. Of several
    // values that are missing, the first one needed is then the one that failed.
    private static bool IsReached(FaultingCandidate candidate, IReadOnlyList<ScopedOperation> operations)
    {
        foreach (ScopedOperation operation in operations)
        {
            if (operation == candidate.By)
            {
                return true;
            }

            if (!operation.Operation.Targets.IsEmpty && RunsFor(operation.Scope))
            {
                return false;
            }
        }

        return candidate.By is null;

        // Wherever a method that was called before goes, it returns.
        bool RunsFor(CodeScope scope)
        {
            CodeScope? at = candidate.Place.Scope;
            while (at is not null && at != scope)
            {
                at = at.Caller;
            }

            return at is not null;
        }
    }

    // Whether every way to where a candidate is needed passes where another one is, also through the methods called on it.
    private static bool IsAlwaysBefore(FaultingCandidate candidate, FaultingCandidate later)
    {
        if (candidate.By is not { } by || later.By is not { } last)
        {
            return false;
        }

        (CodeScope scope, int index) = by;
        int? end;
        while ((end = IndexIn(scope)) is null)
        {
            if (scope.Caller is not { } caller || !scope.Flow.Returns.All(r => scope.Flow.IsPassedBefore(index, r)))
            {
                return false;
            }

            (scope, index) = (caller, scope.CalledAt);
        }

        return index == end || scope.Flow.IsPassedBefore(index, end.Value);

        // Where a run of a method needs the later one, or calls the method that does.
        int? IndexIn(CodeScope run)
        {
            (CodeScope at, int needed) = last;
            while (!at.Is(run))
            {
                if (at.Caller is not { } caller)
                {
                    return null;
                }

                (at, needed) = (caller, at.CalledAt);
            }

            return needed;
        }
    }

    // Whether the method can come to where another candidate is needed without passing where this one is: a test that found this
    // one to be null can go on in the middle of the statement, or in the middle of a method that the statement calls.
    private static bool IsLeftOut(FaultingCandidate candidate, FaultingCandidate later) =>
        candidate.By?.Outermost is (var flow, var at) && later.By?.Outermost is (var other, var index) && ReferenceEquals(flow, other) && at != index && !IsAlwaysBefore(candidate, later);

    // Whether what a candidate was read as is of the value that it had, and not of the one that another candidate got later in
    // the same variable: the compiler uses one for several values, and what the dump has of it is the last.
    private bool IsKept(FaultingCandidate candidate, FaultingCandidate later)
    {
        if (candidate.Place is not { Scope: { Caller: null, Frame: var frame, Flow: var flow }, Expression: var read } place || later.By?.Outermost is not (var at, var index) || at != flow)
        {
            return true;
        }

        return read.Variables.All(v => frame.Variable(v).Kind == DumpValueKind.Unknown || Written(v, index).SetEquals(Written(v, Math.Max(v.At, 0))))
            || (read is ILLocal && ExpressionReader.Sources(place) is [{ } only] && _expressions.Read(only).IsMissing(_session.Target.DataReader, _zero) == true);

        HashSet<int?> Written(ILExpression variable, int where) => [.. flow.Values(variable, where).Select(static w => w?.At)];
    }

    // The pointer an operation reads or writes memory through; null for one that does not.
    private static ILExpression? Pointer(ScopedOperation operation)
    {
        OpCode code = operation.Code;
        if (operation.Inputs is not [var first, ..])
        {
            return null;
        }

        if (code == OpCodes.Ldfld || code == OpCodes.Ldflda || code == OpCodes.Stfld)
        {
            // Of a struct, the field is read from its value or by its address, which is never null.
            return FieldOf(operation) is { OfStruct: false } && first is not ILAddress ? first : null;
        }

        if (code == OpCodes.Unbox_Any && CodeReader.IsReferenceParameter(operation.Scope.Flow.Method, (int)operation.Operation.Operand))
        {
            // Null is of every such type.
            return null;
        }

        if (code == OpCodes.Callvirt)
        {
            // With a type parameter's prefix, the object is behind the address of the variable that holds it, or of a copy that the
            // compiler makes when the type is one of references.
            return first switch
            {
                ILAddress { Of: var of } => IsReference(operation, of) ? of : null,
                ILChoice { Values: var ways } choice when ways.All(w => w is ILAddress { Of: var of } && IsReference(operation, of)) => choice with { Values = [.. ways.Select(static w => ((ILAddress)w).Of)] },
                _ => first,
            };
        }

        return code == OpCodes.Ldlen || code == OpCodes.Ldelema || code == OpCodes.Ldvirtftn || code == OpCodes.Unbox || code == OpCodes.Unbox_Any
            || code.Name!.StartsWith("ldelem", StringComparison.Ordinal) || code.Name.StartsWith("stelem", StringComparison.Ordinal)
            || (code == OpCodes.Call && operation.Scope.Flow.CallAt(operation.Index)?.Method.OfArray == true)
                ? first
                : null;
    }

    private static bool IsReference(ScopedOperation operation, ILExpression variable)
    {
        ILMethod method = operation.Scope.Flow.Method;
        DeclaredType? type = variable switch
        {
            ILLocal local when local.Index < method.Locals.Length => method.Locals[local.Index],
            ILArgument argument => method.Parameter(argument.Index)?.Type,
            ILField field => field.Field.ValueType,
            _ => null,
        };
        return type?.Kind is ClrElementType.Var or ClrElementType.MVar;
    }

    // Whether the value of the field that an operation names can have fields of its own.
    private static bool CanBeStruct(ScopedOperation operation) => FieldOf(operation)!.ValueType.Kind switch
    {
        ClrElementType.Struct or ClrElementType.GenericInstantiation => true,
        ClrElementType.Var => !ExpressionReader.IsOverReferences(operation.Place(operation.Inputs[0])),
        _ => false,
    };

    private static CodeMember? FieldOf(ScopedOperation operation) => operation.Scope.Flow.FieldAt(operation.Index);

    // Whether the operation asks for memory as far from its pointer as the instruction did, and for as many bytes. How long a
    // string or an array is takes four, and what refers to an object eight. The compiler can read a part of any other field,
    // or several at once.
    private Agreement Shape(ScopedOperation operation, long displacement, int size = 0)
    {
        OpCode code = operation.Code;
        if (code == OpCodes.Ldfld || code == OpCodes.Stfld || code == OpCodes.Ldflda)
        {
            CodeMember field = FieldOf(operation)!;
            bool isPart = displacement != 0 && (field is { Type: "System.String", Name: "_stringLength" } ? size > sizeof(int) : size is > 0 and < sizeof(ulong) && field.ValueType.IsReference);
            if (_expressions.OffsetOf(operation.Place(operation.Inputs[0]), new ILField(operation.Index, operation.Inputs[0], field)) is not { } offset)
            {
                return isPart ? Agreement.Contradicts : Agreement.Unknown;
            }

            long start = offset + sizeof(ulong);
            return displacement == start ? isPart ? Agreement.Contradicts : Agreement.Agrees
                : displacement == 0 || (displacement > start && CanBeStruct(operation)) ? Agreement.Unknown
                : Agreement.Contradicts;
        }

        if (code == OpCodes.Callvirt || code == OpCodes.Ldvirtftn)
        {
            ILCall? call = operation.Scope.Flow.CallAt(operation.Index);
            CodeMember? called = call?.Method;
            return displacement == 0 || ReadsAt(called, displacement, size) ? Agreement.Agrees
                // A method of a string reads its length first, or its first character.
                : called is { Type: "System.String" } ? called.Name != "get_Length" && (displacement <= FirstCharacter || called.Name == "GetPinnableReference") ? Agreement.Unknown : Agreement.Contradicts
                : called is null or { Name: "Invoke" } or { Type: "System.Array" } ? Agreement.Unknown
                // Where the compiler guessed which method the object runs, the code compares the object's type first.
                : !operation.Scope.Frame.IsOptimized || called is { MayInline: false, IsVirtual: false } || (call!.IsOpen && _expressions.IsGuessed(operation.Scope, call)) ? Agreement.Contradicts
                : _expressions.Enter(operation.Scope, call) is null ? Agreement.Unknown
                // The first field that the method called reads, when the compiler put its code here, is a candidate of its own.
                : Agreement.Contradicts;
        }

        if (code == OpCodes.Unbox || code == OpCodes.Unbox_Any)
        {
            return displacement == 0 ? Agreement.Agrees : Agreement.Contradicts;
        }

        if (operation.Scope.Flow.CallAt(operation.Index)?.Method is { OfArray: true } element)
        {
            // Before an element of an array with several dimensions is read, how long each is and where it starts are.
            int dimensions = element.Parameters.Length - (element.Name == "Set" ? 1 : 0);
            return displacement == 0 ? Agreement.Unknown : displacement < FirstElement + (dimensions * 2 * sizeof(int)) ? Agreement.Agrees : Agreement.Unknown;
        }

        // An array: its length is read before an element is.
        return displacement == sizeof(ulong) ? size > sizeof(int) ? Agreement.Contradicts : Agreement.Agrees : displacement == 0 || (displacement > sizeof(ulong) && code != OpCodes.Ldlen) ? Agreement.Unknown : Agreement.Contradicts;
    }

    // Whether the code of a call reads there of its object: how long a string or an array is, or what a delegate calls.
    private bool ReadsAt(CodeMember? called, long displacement, int size) => called switch
    {
        { Type: "System.String", Name: "get_Length" or "get_Chars" } or { Type: "System.Array", Name: "get_Length" } => displacement == sizeof(ulong) && size <= sizeof(int),
        { CallsDelegate: true } => size is 0 or sizeof(ulong) && (displacement == _origins.DelegateTarget || displacement == ClrDelegates.MethodOffset),
        _ => false,
    };

    // The same of what the method called. A stub is refused only the object of the call; a helper, the place of a field in an
    // object, which it stores a reference in or copies a struct from: anything else the method reads itself.
    private Agreement ThroughCall(ScopedOperation operation, long? displacement)
    {
        OpCode code = operation.Code;
        bool passes = code == OpCodes.Callvirt || code == OpCodes.Stfld || code == OpCodes.Ldflda || (code == OpCodes.Ldfld && CanBeStruct(operation));
        return !passes ? Agreement.Contradicts
            : displacement is null ? Agreement.Unknown
            : displacement == 0 ? code == OpCodes.Callvirt ? Agreement.Agrees : Agreement.Contradicts
            : Shape(operation, displacement.Value);
    }

    // The position of the innermost frame of the program's own code; -1 when there is none.
    private int Program()
    {
        for (int i = 0; i < _stack.Frames.Count; i++)
        {
            if (CrashStack.IsProgram(_stack.Frames[i]))
            {
                return i;
            }
        }

        return -1;
    }

    // The argument, counting this, that a method names so.
    private static int? IndexOf(CodeMember method, string parameter) =>
        method.Parameters.Index().Where(p => p.Item.Name == parameter).Select(p => (int?)(p.Index + (method.IsStatic ? 0 : 1))).FirstOrDefault();

    private static bool IsHelper(CrashFrame frame, string method) => frame.Method.Name == method && frame.Method.Type.Name == "Internal.Runtime.CompilerHelpers.ThrowHelpers";
}
