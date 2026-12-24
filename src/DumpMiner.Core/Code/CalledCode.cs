// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Reflection;
using System.Reflection.Emit;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using DumpMiner.Analysis;
using Microsoft.Diagnostics.Runtime;
using OperandType = System.Reflection.Emit.OperandType;

namespace DumpMiner.Code;

/// <summary>What the methods that code calls do, as far as following a member through the code needs to know it.</summary>
/// <param name="code">Reads the code of the dump.</param>
/// <param name="target">The member.</param>
/// <param name="scan">The methods that name the member.</param>
/// <param name="modules">The program's modules.</param>
internal sealed class CalledCode(CodeReader code, MemberTarget target, MemberScan scan, IReadOnlyList<ClrModule> modules)
{
    // How many calls away from the member's own code a method can still be known to reach it.
    private const int MaxCalls = 3;

    private readonly HashSet<(ulong, EntityHandle)> _naming = [.. scan.Methods.Where(static m => m.Uses).Select(static m => (m.Module.Address, (EntityHandle)m.Method))];
    private readonly Dictionary<(ulong, EntityHandle, bool Sets), (int Calls, bool Reaches)> _reaching = [];
    private readonly Dictionary<(ulong, EntityHandle), bool> _returning = [];
    private readonly Dictionary<ILMethod, ILFlow?> _flows = [];
    private Dictionary<(string Name, int Parameters), List<CodeMember>>? _virtual;

    /// <summary>Whether a call of a method can read or set the member, itself or through the methods that it calls.</summary>
    public bool Reaches(CodeMember method) => Reaches(method, sets: false, MaxCalls);

    /// <summary>
    /// Whether a call of a method can set the member once the method has returned: an iterator runs when it is enumerated,
    /// and an async method goes on after what it waits for.
    /// </summary>
    public bool SetsLater(CodeMember method) => method.Definition is (var module, var reader, { Kind: HandleKind.MethodDefinition } handle)
        && (StateMachine(module, reader, (MethodDefinitionHandle)handle) is not null || code.Method(method) is { IsRuntimeAsync: true })
        && Reaches(method, sets: true, MaxCalls);

    /// <summary>Whether the code of a method can come to an end: a method that only throws cannot.</summary>
    public bool Returns(CodeMember method) => method.IsVirtual || Returns(method, MaxCalls);

    /// <summary>The method that a call runs: the one it names, or the only one that implements it; null when there are several, or its code is not known.</summary>
    /// <param name="method">The method that the call names.</param>
    /// <param name="byObject">Whether the object decides which override runs.</param>
    public ILFlow? Body(CodeMember method, bool byObject)
    {
        if (byObject && method.IsVirtual)
        {
            if (method.Definition is not (var module, _, _) || !MemberScan.IsProgram(module))
            {
                return null;
            }

            List<CodeMember> others = Overrides(method);
            method = others.Count == 0 ? method : others is [var only] && code.Method(method) is null ? only : method with { Definition = null };
        }

        return code.Method(method) is { } body ? Flow(body) : null;
    }

    public ILFlow? Flow(ILMethod method)
    {
        if (!_flows.TryGetValue(method, out ILFlow? flow))
        {
            flow = ILFlow.Of(code, method);
            _flows.Add(method, flow);
        }

        return flow;
    }

    // Whether a call of a method can come to code that names the member, or with sets, to code that stores to it.
    private bool Reaches(CodeMember method, bool sets, int calls)
    {
        if (method.IsField || method.Definition is not (var module, var reader, var handle))
        {
            return false;
        }

        bool names = _naming.Contains((module.Address, handle));
        if (sets ? target.Access(method, OpCodes.Call) == MemberAccess.Write || (names && Stores(method)) : names || target.IsReached(method))
        {
            return true;
        }

        // The framework knows nothing of the program's members.
        if (calls == 0 || !MemberScan.IsProgram(module))
        {
            return false;
        }

        var key = (module.Address, handle, sets);
        if (_reaching.TryGetValue(key, out (int Calls, bool Reaches) known) && (known.Reaches || known.Calls >= calls))
        {
            return known.Reaches;
        }

        _reaching[key] = (calls, false);
        bool reaches = (method.IsVirtual && Overrides(method).Exists(o => Reaches(o, sets, calls)))
            || (code.Method(method) is { } body && Calls(body).Any(c => Reaches(c, sets, calls - 1)))
            || (StateMachine(module, reader, (MethodDefinitionHandle)handle) is { } machine && Reaches(machine, sets, calls));
        _reaching[key] = (calls, reaches);
        return reaches;
    }

    private bool Stores(CodeMember method) => code.Method(method) is { } body && body.Operations.Any(o =>
        o.Code is { OperandType: OperandType.InlineField } operation && code.Member(body, (int)o.Operand) is { } named && target.Access(named, operation) is MemberAccess.Write or MemberAccess.Address);

    // The methods that a method calls, makes delegates of, or constructs objects with.
    private IEnumerable<CodeMember> Calls(ILMethod body) => body.Operations.Where(static o => o.Code is { OperandType: OperandType.InlineMethod })
        .Select(o => code.Member(body, (int)o.Operand)).OfType<CodeMember>();

    /// <summary>The method that runs the code of an iterator or an async method: the compiler moves it to a type of its own.</summary>
    private CodeMember? StateMachine(ClrModule module, MetadataReader reader, MethodDefinitionHandle method)
    {
        MethodDefinition definition = reader.GetMethodDefinition(method);
        string prefix = $"<{reader.GetString(definition.Name)}>d";
        foreach (TypeDefinitionHandle nested in reader.GetTypeDefinition(definition.GetDeclaringType()).GetNestedTypes())
        {
            if (reader.StringComparer.StartsWith(reader.GetTypeDefinition(nested).Name, prefix))
            {
                foreach (MethodDefinitionHandle part in reader.GetTypeDefinition(nested).GetMethods())
                {
                    if (reader.StringComparer.Equals(reader.GetMethodDefinition(part).Name, "MoveNext"))
                    {
                        return code.Defined(module, reader, part);
                    }
                }
            }
        }

        return null;
    }

    // The virtual methods of the program that a call of a method can run instead of it: those of its name with as many parameters.
    private List<CodeMember> Overrides(CodeMember method)
    {
        if (_virtual is null)
        {
            _virtual = [];
            foreach (ClrModule module in modules)
            {
                if (code.Reader(module) is not { } reader)
                {
                    continue;
                }

                foreach (MethodDefinitionHandle handle in reader.MethodDefinitions)
                {
                    MethodDefinition definition = reader.GetMethodDefinition(handle);
                    if ((definition.Attributes & (MethodAttributes.Virtual | MethodAttributes.Abstract)) == MethodAttributes.Virtual && code.Defined(module, reader, handle) is { } member)
                    {
                        string name = member.Name[(member.Name.LastIndexOf('.') + 1)..];
                        if (!_virtual.TryGetValue((name, member.Parameters.Length), out List<CodeMember>? same))
                        {
                            _virtual.Add((name, member.Parameters.Length), same = []);
                        }

                        same.Add(member);
                    }
                }
            }
        }

        return _virtual.TryGetValue((method.Name, method.Parameters.Length), out List<CodeMember>? found) ? [.. found.Where(o => !o.Is(method))] : [];
    }

    private bool Returns(CodeMember method, int calls)
    {
        if (method.Definition is not (var module, _, var handle) || calls == 0 || (!MemberScan.IsProgram(module) && !method.Name.Contains("Throw", StringComparison.Ordinal)))
        {
            return true;
        }

        var key = (module.Address, handle);
        if (_returning.TryGetValue(key, out bool known))
        {
            return known;
        }

        // Of methods that call each other, none is known to only throw.
        _returning[key] = true;
        return _returning[key] = code.Method(method) is not { } body || CanEnd(body, calls);
    }

    private bool CanEnd(ILMethod body, int calls)
    {
        HashSet<int> seen = [];
        Stack<int> open = new([0]);
        while (open.TryPop(out int at))
        {
            if (at < 0 || at >= body.Operations.Count || !seen.Add(at) || body.Operations[at].Code is not { } operation)
            {
                continue;
            }

            if (operation == OpCodes.Ret)
            {
                return true;
            }

            foreach (int to in body.Operations[at].Targets)
            {
                open.Push(body.IndexOf(to));
            }

            bool ends = operation.FlowControl is FlowControl.Throw or FlowControl.Return or FlowControl.Branch
                || (operation == OpCodes.Call && code.Member(body, (int)body.Operations[at].Operand) is { IsVirtual: false } called && !Returns(called, calls - 1));
            if (!ends)
            {
                open.Push(at + 1);
            }
        }

        // A handler goes on after what its block threw.
        return body.Regions.Any(static r => r.Kind is ExceptionRegionKind.Catch or ExceptionRegionKind.Filter);
    }
}
