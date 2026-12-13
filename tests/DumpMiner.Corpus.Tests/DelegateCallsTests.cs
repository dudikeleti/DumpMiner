// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using DumpMiner.Analysis;
using DumpMiner.Dumps;
using Microsoft.Diagnostics.Runtime;

namespace DumpMiner.Tests.Corpus;

/// <summary>
/// The methods the object report reads for the delegates of every corpus dump, .NET 11's invocation lists included,
/// checked against the invocation lists read independently and against what the leak scenarios subscribed.
/// </summary>
public sealed class DelegateCallsTests
{
    public static TheoryData<string> Cases => CorpusCase.Ids();

    [Theory]
    [MemberData(nameof(Cases))]
    public void A_delegate_lists_every_method_it_calls_a_page_at_a_time(string id)
    {
        var corpusCase = CorpusCase.Load(id);
        using var session = DumpSession.Open(corpusCase.DumpPath, corpusCase.OpenOptions, TestContext.Current.CancellationToken);
        using OpenDump dump = corpusCase.Open();
        ClrObject[] delegates = [.. dump.AllObjects().Where(o => o is { IsValid: true, Type: { } type } && OpenDump.IsDelegate(type))];
        ClrObject[] multicast = [.. delegates.Where(d => OpenDump.InvocationCount(d) > 1).Take(3)];

        // Two of each delegate type, and multicast delegates, where the dump has them.
        foreach (ClrObject @delegate in delegates.GroupBy(d => d.Type!.MethodTable).SelectMany(g => g.Take(2)).Concat(multicast))
        {
            long count = OpenDump.InvocationCount(@delegate);
            DelegateCalls all = Read(session, @delegate.Address, new ObjectOptions { MaxElements = 0 }).Delegate!;
            Assert.Equal((count, false), (all.InvocationCount, all.Truncated));
            Assert.Equal(Enumerable.Range(0, (int)count), all.Invocations.Select(i => i.Index));
            if (count == 1)
            {
                Assert.Equal(Hex.Address(@delegate.Address), Assert.Single(all.Invocations).Delegate);
            }

            // Every invocation names its own delegate, and a target only when the delegate holds another object.
            foreach (DelegateInvocation invocation in all.Invocations)
            {
                ClrObject entry = session.Runtime!.Heap.GetObject(Convert.ToUInt64(invocation.Delegate, 16));
                ClrObject held = entry.ReadObjectField("_target");
                Assert.Equal(held.IsValid && held.Address != entry.Address ? Hex.Address(held.Address) : null, invocation.Target?.Address);
            }

            DelegateCalls page = Read(session, @delegate.Address, new ObjectOptions { ElementOffset = 1, MaxElements = 2 }).Delegate!;
            Assert.Equal(all.Invocations.Skip(1).Take(2), page.Invocations);
            Assert.Equal(count > 3, page.Truncated);
        }

        ClrObject other = dump.AllObjects().First(o => o is { IsValid: true, IsFree: false, Type: { IsArray: false, IsString: false } type } && !OpenDump.IsDelegate(type));
        Assert.Null(Read(session, other.Address, new ObjectOptions()).Delegate);
    }

    [Theory]
    [MemberData(nameof(Cases))]
    public void An_event_lists_the_method_of_each_subscriber_it_keeps(string id)
    {
        var corpusCase = CorpusCase.Load(id);
        Assert.SkipUnless(corpusCase.Scenario is "event-handler-leak" or "singleton-event-leak", $"{id} labels no event subscribers.");
        using var session = DumpSession.Open(corpusCase.DumpPath, corpusCase.OpenOptions, TestContext.Current.CancellationToken);
        using OpenDump dump = corpusCase.Open();
        string leakedType = corpusCase.Facts["leakedType"]!.GetValue<string>();
        int leaked = corpusCase.Facts["leakedCount"]!.GetValue<int>();
        string retainedBy = corpusCase.Facts["retainedBy"]!.GetValue<string>();
        ClrObject @event = corpusCase.Scenario == "event-handler-leak"
            ? dump.StaticObject(retainedBy)
            : dump.StaticObject(corpusCase.Facts["root"]!.GetValue<string>()).ReadObjectField(OpenDump.SplitMember(retainedBy).Member);

        DelegateCalls calls = Read(session, @event.Address, new ObjectOptions { MaxElements = 0 }).Delegate!;
        Assert.Equal(leaked, calls.InvocationCount);
        HashSet<string> subscribers = [.. dump.Objects(leakedType).Select(o => Hex.Address(o.Address))];
        Assert.Equal(subscribers, calls.Invocations.Select(i => i.Target!.Address).ToHashSet());
        Assert.All(calls.Invocations, i => Assert.Equal(leakedType, i.Target!.Type));
        // Each subscriber handles the event with a method of its own type, and all with the same one.
        MethodRef method = Assert.Single(calls.Invocations.Select(i => i.Method!).Distinct());
        Assert.StartsWith(leakedType + ".", method.Name, StringComparison.Ordinal);
        Assert.Equal(leakedType, session.Runtime!.GetMethodByHandle(Convert.ToUInt64(method.MethodDesc, 16))!.Type.Name);
    }

    private static ObjectReport Read(DumpSession session, ulong address, ObjectOptions options) =>
        ObjectReport.Read(session, address, options, TestContext.Current.CancellationToken);
}
