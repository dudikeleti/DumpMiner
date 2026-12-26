// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Reflection.Emit;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using DumpMiner.Code;
using DumpMiner.Dumps;
using Microsoft.Diagnostics.Runtime;

namespace DumpMiner.Analysis;

/// <summary>The event, semaphore or object of a field that one thread waits on until another one gives the signal.</summary>
/// <param name="Field">The field, as <c>Namespace.Type.Field</c>, or the property where code goes through that.</param>
/// <param name="GivenBy">The method that gives the signal.</param>
internal sealed record SignalField(string Field, string GivenBy);

/// <summary>
/// Tells from the program's IL which methods give the signal that a thread waits for. An event does not record who sets it,
/// but the code that does names its field. Code that neither the dump nor its files have tells nothing, and <see cref="MissingFile"/>
/// names its file.
/// </summary>
internal sealed class SignalCode(DumpSession session, ClrRuntime runtime)
{
    private const string Threading = "System.Threading.";

    // The calls between a method on a thread's stack and one that gives the signal: a helper's helper is far enough.
    private const int MaxCalls = 2;

    private static readonly HashSet<string> Waits = new(StringComparer.Ordinal) { "WaitOne", "Wait" };
    private static readonly HashSet<string> Gives = new(StringComparer.Ordinal) { "Set", "Signal", "Release", "Pulse", "PulseAll" };

    // The waits of code that takes turns; the one that is awaited takes no thread.
    private static readonly HashSet<string> Turns = new(StringComparer.Ordinal) { "WaitOne", "Wait", "WaitAsync" };

    // They end every wait when the program is done with the object, which no thread that is stuck comes to.
    private static readonly HashSet<string> Endings = new(StringComparer.Ordinal) { "Dispose", "DisposeAsync", "Finalize", "Close", "Stop", "StopAsync" };

    private readonly CodeReader _code = new(session, runtime);

    /// <summary>The file with a method's code, when neither the dump nor this machine has it; null otherwise.</summary>
    public string? MissingFile(ClrMethod method) => _code.Lacks(method) ? CodeTarget.FileName(method.Type.Module) : null;

    /// <summary>What a method waits on, when all its waits are on one field, and whether none has a timeout; null otherwise.</summary>
    public (CodeMember Field, bool ForGood)? WaitedOn(ClrMethod method)
    {
        if (_code.Method(method) is not { } code)
        {
            return null;
        }

        // The compiler can put a method that only waits into its caller.
        List<(CodeMember Field, bool ForGood, int At)> waits = [.. CallsOn(code, Waits)];
        if (waits.Count == 0)
        {
            waits = [.. Called(code).SelectMany(c => CallsOn(c, Waits))];
        }

        return waits.Count > 0 && waits.TrueForAll(w => Id(w.Field) == Id(waits[0].Field)) ? (waits[0].Field, waits.TrueForAll(static w => w.ForGood)) : null;
    }

    /// <summary>
    /// Whether a method takes turns at what it waits for: it gives that back itself, as code between <c>Wait</c> and
    /// <c>Release</c> does, and so does each other method that gives it. Where one gives it without a wait of its own, it
    /// announces something, such as an item to take or a place that is free again.
    /// </summary>
    public bool TakesTurns(ClrMethod method) =>
        _code.Method(method) is { } code && Waiting(code) is [_, ..] waiting && waiting.All(w => w.Fields.All(f =>
            f.Definition is (var module, var reader, _) && Givers(module, reader, f) is var givers && givers.Any(g => g.Token == w.Code.Token) &&
                givers.All(g => Endings.Contains(g.Member.Name) || Uses(g, Turns, f))));

    // The method, when it waits itself, else those it calls that do: the compiler can put a short one into its caller.
    private List<(ILMethod Code, CodeMember[] Fields)> Waiting(ILMethod code)
    {
        var own = Fields(code);
        return own.Fields.Length > 0 ? [own] : [.. Called(code).Select(Fields).Where(static w => w.Fields.Length > 0)];

        (ILMethod Code, CodeMember[] Fields) Fields(ILMethod of) => (of, [.. CallsOn(of, Waits).Select(static w => w.Field).DistinctBy(Id, StringComparer.Ordinal)]);
    }

    /// <summary>
    /// Who gives the signal: the thread, of those that can, whose stack leads to the code that does, when that code runs on
    /// no other thread, the module of the field has no other, and no other code calls it, such as the callback of a timer
    /// that isn't due yet. Null when something else can give it.
    /// </summary>
    /// <param name="field">The field.</param>
    /// <param name="waiter">The thread that waits for the signal.</param>
    /// <param name="waiting">The threads that cannot go on before that one does.</param>
    /// <param name="others">The other threads.</param>
    public (ThreadActivity Thread, SignalField Signal)? GivenBy(CodeMember field, ThreadActivity waiter, IReadOnlyList<ThreadActivity> waiting, IEnumerable<ThreadActivity> others)
    {
        if (field.Definition is not (var module, var reader, _))
        {
            return null;
        }

        Dictionary<int, ILMethod> giving = Givers(module, reader, field).DistinctBy(static m => m.Token).ToDictionary(static m => m.Token);
        if (giving.Count == 0 || others.Any(o => Reached(o).Any(giving.ContainsKey)))
        {
            return null;
        }

        (ThreadActivity Thread, int Method)? found = waiting
            .SelectMany(t => giving.Keys.Where(Reached(t).Contains).Select(m => ((ThreadActivity, int)?)(t, m)))
            .FirstOrDefault();
        ILookup<int, int?> stopped = StoppedAt(module, [waiter, .. waiting]);

        // A method that takes a semaphore before it gives it back does nothing to it while no thread runs it.
        return found is (var by, var given) && giving.Values.All(g => Endings.Contains(g.Member.Name) || Uses(g, Waits, field) || IsHeldUp(g, CallsOn(g, Gives).Where(c => Id(c.Field) == Id(field)).Select(static c => c.At), stopped, MaxCalls))
            ? (by, new SignalField(Id(field), Subject.Method(SourceName.Of(ClrTasks.WithoutTypeArguments(giving[given].Member.Type), giving[given].Member.Name)).Id))
            : null;

        // The methods of the module that a thread is in or that these call.
        HashSet<int> Reached(ThreadActivity thread)
        {
            HashSet<int> seen = [];
            foreach (ClrMethod method in thread.Frames.Select(static f => f.Method).OfType<ClrMethod>().Where(m => m.Type.Module.Address == module.Address))
            {
                if (_code.Method(method) is { } code)
                {
                    Reach(code, MaxCalls);
                }
            }

            return seen;

            void Reach(ILMethod code, int calls)
            {
                if (seen.Add(code.Token) && calls > 0)
                {
                    foreach (ILMethod called in Called(code))
                    {
                        Reach(called, calls - 1);
                    }
                }
            }
        }
    }

    // The methods of a module that some threads are in, with the operation that each has come to; null where the runtime
    // doesn't tell. The program's entry point runs once, so all that it does is up to its thread.
    private ILookup<int, int?> StoppedAt(ClrModule module, IEnumerable<ThreadActivity> threads)
    {
        return threads.SelectMany(static t => t.Frames.Select((frame, i) => (Frame: frame, Above: i == 0 ? null : t.Frames[i - 1])))
            .Where(f => f.Frame.Method?.Type.Module.Address == module.Address)
            .Select(f => (Code: _code.Method(f.Frame.Method!), f.Frame, f.Above))
            .Where(static f => f.Code is not null)
            .ToLookup(static f => f.Code!.Token, f => At(f.Code!, f.Frame, f.Above));

        int? At(ILMethod code, ClrStackFrame frame, ClrStackFrame? above) => ThreadTable.IsEntryPointName(code.Member.Name) ? 0
            : StackReport.IlOffset(frame.Method!, ThreadWalk.CodeAddress(frame, above, session.Dac), session).Offset is { } offset ? code.IndexOf(offset) : null;
    }

    // Whether some operations of a method run only once the threads that are stuck go on: one of them is in the method and
    // comes to them later, as any other thread would; or all that calls the method is held up in this way, and what is
    // started on a thread of its own is on one of them.
    private bool IsHeldUp(ILMethod method, IEnumerable<int> operations, ILookup<int, int?> stopped, int calls)
    {
        if (stopped.Contains(method.Token) && ILFlow.Of(_code, method) is { } flow && stopped[method.Token].Any(at => at is { } stop && operations.All(o => !flow.ComesBefore(o, stop))))
        {
            return true;
        }

        if (calls == 0 || UsesOf(method).ToArray() is not [_, ..] uses)
        {
            return false;
        }

        (ILMethod Caller, int At)[] called = [.. uses.Where(static u => IsCall(u.Caller.Operations[u.At]))];
        return uses.Except(called).All(u => stopped.Contains(method.Token) && StartsThread(u.Caller, u.At)) &&
            called.GroupBy(static u => (u.Caller.Module.Address, u.Caller.Token)).All(g => g.Key.Address == method.Module.Address && IsHeldUp(g.First().Caller, g.Select(static u => u.At), stopped, calls - 1));

        bool StartsThread(ILMethod caller, int at) => at + 1 < caller.Operations.Count && caller.Operations[at + 1] is var made && made.Code == OpCodes.Newobj &&
            _code.Member(caller, (int)made.Operand) is { Type: "System.Threading.ThreadStart" or "System.Threading.ParameterizedThreadStart" };
    }

    // The operations of the program that name a method: its calls, and those that make a delegate of it, which any thread
    // can run. A virtual method can also be meant by the name that a base class or an interface has for it.
    private IEnumerable<(ILMethod Caller, int At)> UsesOf(ILMethod method)
    {
        foreach (ClrModule module in runtime.EnumerateModules().Where(CodeReader.IsOfProgram))
        {
            if (_code.Reader(module) is not { } reader)
            {
                continue;
            }

            HashSet<int> named = [.. reader.MethodDefinitions.Where(h => reader.StringComparer.Equals(reader.GetMethodDefinition(h).Name, method.Member.Name)).Select(static h => MetadataTokens.GetToken(h))];
            named.UnionWith(reader.MemberReferences.Where(h => reader.StringComparer.Equals(reader.GetMemberReference(h).Name, method.Member.Name)).Select(static h => MetadataTokens.GetToken(h)));
            if (named.Count == 0)
            {
                continue;
            }

            foreach (ILMethod caller in reader.MethodDefinitions.Select(h => _code.Method(module, reader, h)).OfType<ILMethod>())
            {
                for (int i = 0; i < caller.Operations.Count; i++)
                {
                    if (caller.Operations[i] is { Code.OperandType: OperandType.InlineMethod, Operand: var operand } &&
                        (named.Contains((int)operand) || (MetadataTokens.EntityHandle((int)operand) is { Kind: HandleKind.MethodSpecification } generic && named.Contains(MetadataTokens.GetToken(reader.GetMethodSpecification((MethodSpecificationHandle)generic).Method)))) &&
                        _code.Member(caller, (int)operand) is { } member && (Is(member) || (method.Member.IsVirtual && member.IsVirtual && member.Parameters.Length == method.Member.Parameters.Length)))
                    {
                        yield return (caller, i);
                    }
                }
            }
        }

        bool Is(CodeMember member) => member.Definition is (var module, _, var handle) && module.Address == method.Module.Address && handle == method.Handle;
    }

    private static bool IsCall(ILOperation operation) => operation.Code == OpCodes.Call || operation.Code == OpCodes.Callvirt;

    // The field of an automatic property has a name that code cannot write, so the property stands for it.
    private static string Id(CodeMember member) => $"{ClrTasks.WithoutTypeArguments(member.Type)}.{member.PropertyName ?? member.Name}";

    // The methods that code calls in its own module.
    private IEnumerable<ILMethod> Called(ILMethod code) =>
        code.Operations.Where(IsCall).Select(static o => (int)o.Operand).Distinct()
            .Select(token => MetadataTokens.EntityHandle(token) is { Kind: HandleKind.MethodDefinition } handle ? _code.Method(code.Module, code.Reader, (MethodDefinitionHandle)handle)
                // A method of a generic type, or a generic method, is named with its type arguments.
                : _code.Member(code, token) is { } member ? _code.Method(member) : null)
            .OfType<ILMethod>().Where(m => m.Module.Address == code.Module.Address);

    // The calls of some methods of .NET's threading types on an object that a field has, and whether they have no timeout.
    private IEnumerable<(CodeMember Field, bool ForGood, int At)> CallsOn(ILMethod code, HashSet<string> methods)
    {
        int[] calls =
        [
            .. Enumerable.Range(0, code.Operations.Count).Where(i => IsCall(code.Operations[i]) &&
                _code.Member(code, (int)code.Operations[i].Operand) is { Type: var type, Name: var name } && methods.Contains(name) && type.StartsWith(Threading, StringComparison.Ordinal)),
        ];
        if (calls.Length == 0 || ILFlow.Of(_code, code) is not { } flow)
        {
            yield break;
        }

        foreach (int i in calls)
        {
            if (flow.CallAt(i) is { } call && FieldOf(flow, i, call.Argument(0)) is { } field)
            {
                yield return (field, call.Method.Parameters.Length == (call.Method.Type == "System.Threading.Monitor" ? 1 : 0), i);
            }
        }
    }

    private static CodeMember? FieldOf(ILFlow flow, int at, ILExpression? receiver) => receiver?.Unconverted switch
    {
        ILField field => field.Field,
        ILCall { Method: { PropertyName: not null } getter } => getter,
        ILLocal variable when flow.Values(variable, at) is [{ } only] && only.Unconverted is not ILLocal => FieldOf(flow, at, only),
        _ => null,
    };

    // The methods of a module that give the signal of a field.
    private List<ILMethod> Givers(ClrModule module, MetadataReader reader, CodeMember field) => [.. Calling(module, reader, Gives).Where(m => Uses(m, Gives, field))];

    private bool Uses(ILMethod code, HashSet<string> methods, CodeMember field) => CallsOn(code, methods).Any(c => Id(c.Field) == Id(field));

    // The methods of a module that call one of some methods of .NET's threading types.
    private IEnumerable<ILMethod> Calling(ClrModule module, MetadataReader reader, HashSet<string> methods)
    {
        HashSet<int> tokens =
        [
            .. reader.MemberReferences.Where(h => reader.GetMemberReference(h) is var reference && methods.Contains(reader.GetString(reference.Name)) && reference.Parent.Kind == HandleKind.TypeReference &&
                    reader.StringComparer.Equals(reader.GetTypeReference((TypeReferenceHandle)reference.Parent).Namespace, Threading[..^1]))
                .Select(static h => MetadataTokens.GetToken(h)),
        ];
        return tokens.Count == 0 ? []
            : reader.MethodDefinitions.Select(h => _code.Method(module, reader, h)).OfType<ILMethod>()
                .Where(m => m.Operations.Any(o => IsCall(o) && tokens.Contains((int)o.Operand)));
    }
}
