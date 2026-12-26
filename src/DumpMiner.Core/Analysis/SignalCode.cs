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
        List<(CodeMember Field, bool ForGood)> waits = [.. CallsOn(code, Waits)];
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
    /// no other thread and the module of the field has no other. Null when something else can give it.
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

        HashSet<int> stuck = Reached(waiter);
        (ThreadActivity Thread, int Method)? found = null;
        foreach (ThreadActivity thread in waiting)
        {
            HashSet<int> reached = Reached(thread);
            stuck.UnionWith(reached);
            found ??= giving.Keys.Where(reached.Contains).Select(m => ((ThreadActivity, int)?)(thread, m)).FirstOrDefault();
        }

        // A method that takes a semaphore before it gives it back does nothing to it while no thread runs it.
        return found is (var by, var given) && giving.Values.All(g => stuck.Contains(g.Token) || Endings.Contains(g.Member.Name) || Uses(g, Waits, field))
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

    // The field of an automatic property has a name that code cannot write, so the property stands for it.
    private static string Id(CodeMember member) => $"{ClrTasks.WithoutTypeArguments(member.Type)}.{member.PropertyName ?? member.Name}";

    // The methods that code calls in its own module.
    private IEnumerable<ILMethod> Called(ILMethod code) =>
        code.Operations.Where(static o => o.Code == OpCodes.Call || o.Code == OpCodes.Callvirt).Select(static o => (int)o.Operand).Distinct()
            .Select(token => MetadataTokens.EntityHandle(token) is { Kind: HandleKind.MethodDefinition } handle ? _code.Method(code.Module, code.Reader, (MethodDefinitionHandle)handle)
                // A method of a generic type, or a generic method, is named with its type arguments.
                : _code.Member(code, token) is { } member ? _code.Method(member) : null)
            .OfType<ILMethod>().Where(m => m.Module.Address == code.Module.Address);

    // The calls of some methods of .NET's threading types on an object that a field has, and whether they have no timeout.
    private IEnumerable<(CodeMember Field, bool ForGood)> CallsOn(ILMethod code, HashSet<string> methods)
    {
        int[] calls =
        [
            .. Enumerable.Range(0, code.Operations.Count).Where(i => (code.Operations[i].Code == OpCodes.Call || code.Operations[i].Code == OpCodes.Callvirt) &&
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
                yield return (field, call.Method.Parameters.Length == (call.Method.Type == "System.Threading.Monitor" ? 1 : 0));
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
                .Where(m => m.Operations.Any(o => (o.Code == OpCodes.Call || o.Code == OpCodes.Callvirt) && tokens.Contains((int)o.Operand)));
    }
}
