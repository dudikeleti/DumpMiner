// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using DumpMiner.Analysis;
using DumpMiner.Dumps;
using Microsoft.Diagnostics.Runtime;

namespace DumpMiner.Tests.Corpus;

/// <summary>What a call that waits awaits, as its state machine says.</summary>
public sealed class AwaiterTests
{
    public static TheoryData<string> Cases => CorpusCase.Ids();

    [Theory]
    [MemberData(nameof(Cases))]
    public void The_state_of_every_async_call_is_read(string id)
    {
        var corpusCase = CorpusCase.Load(id);
        using var session = DumpSession.Open(corpusCase.DumpPath, corpusCase.OpenOptions, TestContext.Current.CancellationToken);

        // The state machine of an async iterator is a class, and a call that ended no longer refers to it.
        Assert.Empty(session.Runtime!.Heap.EnumerateObjects()
            .Where(static o => o.Type?.DisplayName is { } name && ClrTasks.StateMachineType(name) is not null && ClrTasks.StateMachineState(o) is null
                && !(o.Type.GetFieldByName("StateMachine") is { IsObjectReference: true } machine && machine.ReadObject(o.Address, interior: false).IsNull))
            .Select(static o => o.Type!.DisplayName).Distinct());
    }

    // The runtime's data access library of .NET 10 for Windows gives no type for a struct over a primitive type, such as
    // the awaiter of a ValueTask<bool>, and ClrMD then gives the generic definition, which is larger. Here every dump is
    // read as if by that library, after it was read with the types that this one's library gives.
    [Theory]
    [MemberData(nameof(Cases))]
    public void A_call_awaits_the_same_where_only_the_generic_definition_describes_its_awaiters(string id)
    {
        var corpusCase = CorpusCase.Load(id);
        CancellationToken cancellationToken = TestContext.Current.CancellationToken;
        using var session = DumpSession.Open(corpusCase.DumpPath, corpusCase.OpenOptions, cancellationToken);
        ClrObject[] tasks = [.. session.Runtime!.Heap.EnumerateObjects().Where(static o => o.Type is { } type && ClrTasks.IsTask(type))];

        var (awaiters, sources, pending) = Read();
        int replaced = 0;
        HashSet<ClrType> seen = [];
        foreach (ClrObject task in tasks)
        {
            Replace(task.Type!);
            if (ClrTasks.StateMachineIn(task) is { } machine)
            {
                Replace(machine.Type);
            }
        }

        foreach (ClrObject source in sources)
        {
            Replace(source.Type!);
        }

        var (awaitersByDefinition, sourcesByDefinition, pendingByDefinition) = Read();
        Assert.Equal(awaiters, awaitersByDefinition);
        Assert.Equal(sources, sourcesByDefinition);
        // Whether a source that has completed did so can be unknown by the definition.
        Assert.Subset(pendingByDefinition, pending);
        // On Windows the library may have given the definitions itself, and runtime async leaves few state machines.
        Assert.True(
            replaced > 0 || corpusCase.Scenario is not ("async-dropped-feeds" or "async-live-feeds") || id.EndsWith("-runtime-async", StringComparison.Ordinal)
                || session.Runtime.DataTarget.DataReader.TargetPlatform == OSPlatform.Windows,
            $"No call of {id} has an awaiter over a primitive type.");

        (Dictionary<ulong, (string, ulong, ulong)> Awaiters, IReadOnlyList<ClrObject> Sources, HashSet<ulong> Pending) Read()
        {
            var waits = new ValueTaskWaits(tasks, new RuntimeAsyncCalls(session.Runtime, session), cancellationToken);
            return (
                tasks.Select(static t => (t.Address, Awaiter: ClrTasks.State(t) is { } state ? ClrTasks.CurrentAwaiter(t, state) : null)).Where(static t => t.Awaiter is not null)
                    .ToDictionary(static t => t.Address, static t => (t.Awaiter!.Value.Field, t.Awaiter.Value.Address, t.Awaiter.Value.Awaited.Address)),
                waits.Sources,
                [.. waits.Sources.Where(waits.IsPending).Select(static s => s.Address)]);
        }

        void Replace(ClrType type)
        {
            if (!seen.Add(type))
            {
                return;
            }

            foreach (ClrInstanceField field in type.Fields.Where(static f => f.ElementType == ClrElementType.Struct))
            {
                if (field.Type is not { Name: { } name, Module: { } module } given)
                {
                    continue;
                }

                if (IsOverPrimitive(name) && module.EnumerateTypeDefToMethodTableMap().FirstOrDefault(t => t.Token == given.MetadataToken).MethodTable is not 0 and var methodTable
                    && type.Heap.GetTypeByMethodTable(methodTable) is { } definition)
                {
                    TypeOf(field) = definition;
                    replaced++;
                }
            }
        }
    }

    private static bool IsOverPrimitive(string type) =>
        type.Split('<') is [_, var arguments, ..] && arguments.Split('>')[0] is "System.Boolean" or "System.Byte" or "System.Char" or "System.Int16" or "System.Int32" or "System.Int64" or "System.Double";

    // The type ClrMD keeps for a field once it is known.
    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "_type")]
    private static extern ref ClrType? TypeOf(ClrField field);
}
