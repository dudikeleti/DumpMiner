// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Reflection.Emit;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using DumpMiner.Analysis;
using DumpMiner.Dumps;
using Microsoft.Diagnostics.Runtime;

namespace DumpMiner.Code;

/// <summary>A place that gives a field its value.</summary>
/// <param name="Flow">The method.</param>
/// <param name="At">The operation.</param>
/// <param name="Value">What it stores; null when it hands out the field's address, for others to store.</param>
/// <param name="Clears">Whether it stores null or zero.</param>
internal sealed record MemberStore(ILFlow Flow, int At, ILExpression? Value, bool Clears);

/// <summary>A place that makes an object which has the field.</summary>
/// <param name="Flow">The method.</param>
/// <param name="At">The operation.</param>
/// <param name="Leaves">Whether some way through the method leaves the object without a value in the field.</param>
/// <param name="Sets">Whether some way gives it one, or may.</param>
internal sealed record MemberMake(ILFlow Flow, int At, bool Leaves, bool Sets);

/// <summary>A place that needs the member's value and does not check for one.</summary>
/// <param name="Flow">The method.</param>
/// <param name="Use">The place.</param>
internal sealed record MemberNeed(ILFlow Flow, UncheckedUse Use);

/// <summary>The code that sets a member, makes objects without it, and uses it without a check, in the modules of a dump.</summary>
internal sealed class MemberUsages
{
    private readonly CodeReader _code;
    private readonly MemberTarget _target;
    private readonly CalledCode _called;
    private readonly MemberScan _scan;

    private MemberUsages(CodeReader code, MemberTarget target, MemberScan scan, IReadOnlyList<ClrModule> modules)
    {
        _code = code;
        _target = target;
        _scan = scan;
        _called = new CalledCode(code, target, scan, modules);
    }

    /// <summary>The member.</summary>
    public MemberTarget Target => _target;

    /// <summary>The places that store to the field, or hand out its address.</summary>
    public List<MemberStore> Stores { get; } = [];

    /// <summary>The places that make an object which has the field.</summary>
    public List<MemberMake> Makes { get; } = [];

    /// <summary>The places that use the value without a check.</summary>
    public List<MemberNeed> Uses { get; } = [];

    /// <summary>How many methods read the member.</summary>
    public int Readers { get; private set; }

    /// <summary>Those of them that have too many ways through them to follow, or no code to read.</summary>
    public List<CodeMember> Skipped { get; } = [];

    /// <summary>The modules that could name the member and whose code is not there to read.</summary>
    public IReadOnlyList<string> Unread => _scan.Unread;

    /// <summary>How many modules were searched.</summary>
    public int Modules => _scan.Modules;

    /// <summary>Searches the code of a dump for a member.</summary>
    /// <param name="session">The open dump.</param>
    /// <param name="runtime">Its runtime.</param>
    /// <param name="code">Reads its code.</param>
    /// <param name="target">The member.</param>
    /// <param name="cancellationToken">Cancels the search.</param>
    public static MemberUsages Find(DumpSession session, ClrRuntime runtime, CodeReader code, MemberTarget target, CancellationToken cancellationToken)
    {
        MemberScan scan = MemberScan.Run(session, runtime, code, target, cancellationToken);
        var usages = new MemberUsages(code, target, scan, [.. runtime.EnumerateModules().Where(static m => !m.IsDynamic && MemberScan.IsProgram(m)).DistinctBy(static m => m.Address)]);
        usages.Search(cancellationToken);
        return usages;
    }

    private void Search(CancellationToken cancellationToken)
    {
        List<(MemberMethod Method, ILFlow Flow, bool Reads, bool Stores, MemberPathsResult? Paths)> followed = [];
        foreach (MemberMethod method in _scan.Methods)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (_code.Method(method.Module, method.Reader, method.Method) is not { } body || _called.Flow(body) is not { } flow)
            {
                Skip(method);
                continue;
            }

            int before = Stores.Count;
            (bool reads, bool stores) = Places(flow);
            Readers += reads ? 1 : 0;
            MemberPathsResult? paths = (reads && _target.CanBeMissing) || method.Makes ? MemberPaths.Follow(_code, _called, _target, _scan, flow, Stores.Skip(before).Where(static s => s.Clears).Select(static s => s.At).ToHashSet()) : null;
            if (paths is null && reads && _target.CanBeMissing)
            {
                Skip(method);
            }

            followed.Add((method, flow, reads, stores, paths));
            foreach ((int at, (bool left, bool set)) in paths?.Made.OrderBy(static m => m.Key) ?? Enumerable.Empty<KeyValuePair<int, (bool, bool)>>())
            {
                Makes.Add(new MemberMake(flow, at, left, set));
            }
        }

        // The compiler moves lambdas, iterators and the like to methods of their own. A check in one part of what the source
        // has as one method can be there for the use in another.
        foreach (var source in followed.GroupBy(static f => (f.Method.Module.Address, SourceName.Of(f.Flow.Method.Member))))
        {
            foreach ((MemberMethod method, ILFlow flow, bool reads, _, MemberPathsResult? paths) in source)
            {
                if (reads && paths is { Uses.Count: > 0 } && !source.Any(o => o.Flow != flow && (o.Stores || o.Paths?.Checks != false)) && !IsCheckedByHelper(method, source.Key.Item2))
                {
                    Uses.AddRange(paths.Uses.Select(u => new MemberNeed(flow, u)));
                }
            }
        }
    }

    private void Skip(MemberMethod method)
    {
        if (method.Uses && _code.Defined(method.Module, method.Reader, method.Method) is { } member)
        {
            Skipped.Add(member);
        }
    }

    // Whether another part of the source's method reaches the member through a method that it calls, as p => p.HasCustomer does.
    private bool IsCheckedByHelper(MemberMethod method, string source)
    {
        MetadataReader reader = method.Reader;
        TypeDefinitionHandle type = reader.GetMethodDefinition(method.Method).GetDeclaringType();
        while (reader.GetString(reader.GetTypeDefinition(type).Name).StartsWith('<') && reader.GetTypeDefinition(type).GetDeclaringType() is { IsNil: false } outer)
        {
            type = outer;
        }

        return Parts(type).Any(m => m != method.Method && !_scan.Methods.Exists(o => o.Module.Address == method.Module.Address && o.Method == m)
            && _code.Defined(method.Module, reader, m) is { } part && part.Name.StartsWith('<') && SourceName.Of(part) == source && _called.Reaches(part));

        IEnumerable<MethodDefinitionHandle> Parts(TypeDefinitionHandle of) => reader.GetTypeDefinition(of).GetMethods()
            .Concat(reader.GetTypeDefinition(of).GetNestedTypes().Where(n => reader.GetString(reader.GetTypeDefinition(n).Name).StartsWith('<')).SelectMany(Parts));
    }

    // The places of a method that store to the field, and whether it reads it.
    private (bool Reads, bool Stores) Places(ILFlow flow)
    {
        (bool reads, bool stores) = (false, false);
        for (int i = 0; i < flow.Method.Operations.Count; i++)
        {
            if (flow.Method.Operations[i].Code is not { OperandType: System.Reflection.Emit.OperandType.InlineField or System.Reflection.Emit.OperandType.InlineMethod } operation
                || _code.Member(flow.Method, (int)flow.Method.Operations[i].Operand) is not { } named)
            {
                continue;
            }

            switch (_target.Access(named, operation))
            {
                case MemberAccess.Read:
                    reads = true;
                    break;
                case MemberAccess.Write:
                    ILExpression? value = flow.Inputs(i) is [.., var last] ? last : null;
                    Stores.Add(new MemberStore(flow, i, value, value is not null && IsNothing(flow, value)));
                    stores = true;
                    break;
                case MemberAccess.Address:
                    if (StoreThrough(flow, i) is { } store)
                    {
                        Stores.Add(store);
                        stores = true;
                    }
                    else
                    {
                        reads = true;
                    }

                    break;
            }
        }

        return (reads, stores);
    }

    // What happens through the address of the field that an operation takes; null when it only reads there.
    private static MemberStore? StoreThrough(ILFlow flow, int address)
    {
        for (int i = address + 1; i < flow.Method.Operations.Count; i++)
        {
            int input = -1;
            for (int j = 0; j < flow.Inputs(i).Length && input < 0; j++)
            {
                input = flow.Inputs(i)[j] is ILAddress { At: var at } && at == address ? j : -1;
            }

            if (input < 0 || flow.Method.Operations[i].Code is not { } code)
            {
                continue;
            }

            if (code == OpCodes.Initobj)
            {
                return new MemberStore(flow, i, null, Clears: true);
            }

            if (code == OpCodes.Stobj || code.Name!.StartsWith("stind", StringComparison.Ordinal))
            {
                return new MemberStore(flow, i, flow.Inputs(i)[1], IsNothing(flow, flow.Inputs(i)[1]));
            }

            if (flow.CallAt(i) is { } call && input - (call.Method.IsStatic || call.Creates ? 0 : 1) is >= 0 and var parameter && call.Method.Parameters[parameter].IsRef
                && call.Method is not { Type: "System.Threading.Volatile", Name: "Read" })
            {
                return new MemberStore(flow, i, null, Clears: false);
            }

            return null;
        }

        return null;
    }

    private static bool IsNothing(ILFlow flow, ILExpression value) => value.Unconverted switch
    {
        ILConstant { Value: null or 0L } => true,
        ILLocal local => flow.Values(local, Math.Max(local.At, 0)) is [ILConstant { Value: null or 0L }],
        _ => false,
    };
}
