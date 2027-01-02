// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Text.Json.Nodes;
using DumpMiner.Analysis;
using DumpMiner.Dumps;
using Microsoft.Diagnostics.Runtime;

namespace DumpMiner.Tests.Corpus;

/// <summary>
/// The methods the object report reads for the delegates of every corpus dump, .NET 11's invocation lists included,
/// checked against the invocation lists read independently, against what the leak scenarios subscribed, and against the
/// method, target and kind of each delegate the delegate-kinds scenario made.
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
            DelegateInvocations all = Read(session, @delegate.Address, new ObjectOptions { MaxElements = 0 }).Delegate!.Invocations;
            Assert.Equal((count, 0, false), (all.Total, all.Skip, all.Truncated));
            Assert.Equal(Enumerable.Range(0, (int)count), all.Items.Select(i => i.Index));
            if (count == 1)
            {
                Assert.Equal(Hex.Address(@delegate.Address), Assert.Single(all.Items).Delegate);
            }

            // Every invocation names its own delegate, and a target only when the delegate holds another object. A
            // method that is not named comes with the reason, and the DynamicMethod or the native function it calls.
            foreach (DelegateInvocation invocation in all.Items)
            {
                ClrObject entry = session.Runtime!.Heap.GetObject(Convert.ToUInt64(invocation.Delegate, 16));
                ClrObject held = entry.ReadObjectField("_target");
                Assert.Equal(held.IsValid && held.Address != entry.Address ? Hex.Address(held.Address) : null, invocation.Target?.Address);
                Assert.Equal(invocation.Method is null, invocation.MethodNote is not null);
                Assert.Equal(invocation.MethodNote == DelegateMethodNote.NativeFunction, invocation.NativeFunction is not null);
                Assert.True(invocation.MethodNote != DelegateMethodNote.DynamicMethod || invocation.DynamicMethod is not null, $"{invocation.Delegate} gives no DynamicMethod.");
            }

            DelegateInvocations page = Read(session, @delegate.Address, new ObjectOptions { ElementOffset = 1, MaxElements = 2 }).Delegate!.Invocations;
            Assert.Equal(all.Items.Skip(1).Take(2), page.Items);
            Assert.Equal((count, (int)Math.Min(1, count), count > 3), (page.Total, page.Skip, page.Truncated));
        }

        ClrObject other = dump.AllObjects().First(o => o is { IsValid: true, IsFree: false, Type: { IsArray: false, IsString: false } type } && !OpenDump.IsDelegate(type));
        Assert.Null(Read(session, other.Address, new ObjectOptions()).Delegate);
    }

    [Theory]
    [MemberData(nameof(Cases))]
    public void An_event_lists_the_method_of_each_subscriber_it_keeps(string id)
    {
        var corpusCase = CorpusCase.Load(id);
        Assert.SkipUnless(corpusCase.Scenario is "event-handler-leak" or "event-handler-leak-server-gc" or "singleton-event-leak", $"{id} labels no event subscribers.");
        using var session = DumpSession.Open(corpusCase.DumpPath, corpusCase.OpenOptions, TestContext.Current.CancellationToken);
        using OpenDump dump = corpusCase.Open();
        string leakedType = corpusCase.Facts["leakedType"]!.GetValue<string>();
        int leaked = corpusCase.Facts["leakedCount"]!.GetValue<int>();
        string retainedBy = corpusCase.Facts["retainedBy"]!.GetValue<string>();
        ClrObject @event = corpusCase.Scenario != "singleton-event-leak"
            ? dump.StaticObject(retainedBy)
            : dump.StaticObject(corpusCase.Facts["root"]!.GetValue<string>()).ReadObjectField(OpenDump.SplitMember(retainedBy).Member);

        DelegateInvocations calls = Read(session, @event.Address, new ObjectOptions { MaxElements = 0 }).Delegate!.Invocations;
        Assert.Equal(leaked, calls.Total);
        HashSet<string> subscribers = [.. dump.Objects(leakedType).Select(o => Hex.Address(o.Address))];
        Assert.Equal(subscribers, calls.Items.Select(i => i.Target!.Address).ToHashSet());
        Assert.All(calls.Items, i => Assert.Equal(leakedType, i.Target!.Type));
        // Each subscriber handles the event with a method of its own type, and all with the same one.
        MethodRef method = Assert.Single(calls.Items.Select(i => i.Method!).Distinct());
        Assert.StartsWith(leakedType + ".", method.Name, StringComparison.Ordinal);
        Assert.Equal(leakedType, session.Runtime!.GetMethodByHandle(Convert.ToUInt64(method.MethodDesc, 16))!.Type.DisplayName);
    }

    [Theory]
    [MemberData(nameof(Cases))]
    public void A_delegate_of_each_kind_names_its_method_whether_it_is_static_and_its_target(string id)
    {
        var corpusCase = CorpusCase.Load(id);
        Assert.SkipUnless(corpusCase.Scenario == "delegate-kinds", $"{id} labels no delegates of each kind.");
        using var session = DumpSession.Open(corpusCase.DumpPath, corpusCase.OpenOptions, TestContext.Current.CancellationToken);
        using OpenDump dump = corpusCase.Open();
        List<string> lacking = [];

        foreach (JsonNode? held in corpusCase.Facts["delegates"]!.AsArray())
        {
            string field = held!["field"]!.GetValue<string>();
            JsonArray calls = held["calls"]!.AsArray();
            DelegateInvocations read = Read(session, dump.StaticObject(field).Address, new ObjectOptions { MaxElements = 0 }).Delegate!.Invocations;
            Assert.Equal(calls.Count, read.Total);
            foreach ((JsonNode? call, DelegateInvocation invocation) in calls.Zip(read.Items))
            {
                string? method = call!["method"]?.GetValue<string>();
                (bool?, string?) expected = (call["isStatic"]?.GetValue<bool>(), call["targetType"]?.GetValue<string>());

                // A heap dump of Windows can lack the data of the precode a delegate calls through, and the method descs
                // of shared generic code, as of PriceRule<__Canon, __Canon>: then nothing in the dump names the method.
                if (invocation.MethodNote == DelegateMethodNote.NotNamed && StubDataMissing(session, invocation))
                {
                    Assert.Equal((null, expected.Item2), (invocation.IsStatic, invocation.Target?.Type));
                    lacking.Add($"{field}, call {invocation.Index}");
                    continue;
                }

                if (expected != (invocation.IsStatic, invocation.Target?.Type))
                {
                    Assert.Fail($"{field}, call {invocation.Index}: expected {expected}, read {Describe(session, invocation)}");
                }
                if (call["nativeFunction"]?.GetValue<string>() is { } function)
                {
                    Assert.Equal((null, DelegateMethodNote.NativeFunction, function), (invocation.Method, invocation.MethodNote, invocation.NativeFunction));
                }
                else if (call["dynamic"]!.GetValue<bool>())
                {
                    // A method emitted at run time is reported by the DynamicMethod the delegate records, on every platform.
                    Assert.Equal((null, DelegateMethodNote.DynamicMethod), (invocation.Method, invocation.MethodNote));
                    Assert.Equal(("System.Reflection.Emit.DynamicMethod", method), (invocation.DynamicMethod!.Type, invocation.DynamicMethod.Name));
                    Assert.Equal("System.Reflection.Emit.DynamicMethod", session.Runtime!.Heap.GetObject(Convert.ToUInt64(invocation.DynamicMethod.Address, 16)).Type?.DisplayName);
                }
                else
                {
                    MethodRef named = invocation.Method ?? throw new InvalidOperationException($"{field}: {method} is not named: {invocation.MethodNote}.");
                    Assert.Equal((call["token"]!.GetValue<string>(), call["module"]!.GetValue<string>()), (named.MetadataToken, named.Module));
                    // A generic method's name ends with its type arguments, as Take[[System.Int32, System.Private.CoreLib]].
                    Assert.EndsWith("." + method, named.Name.Split("[[")[0], StringComparison.Ordinal);
                    Assert.Equal((null, null, null), (invocation.MethodNote, invocation.DynamicMethod, invocation.NativeFunction));
                }
            }
        }

        Assert.True(lacking.Count == 0 || corpusCase.Labels["dump"]!["os"]!.GetValue<string>() == "windows", $"The dump lacks the stub of {string.Join("; ", lacking)}.");
    }

    // The data of a fixup or stub precode, which names its method desc, is one page of 16 KiB after its code on x64 and Arm64.
    private static bool StubDataMissing(DumpSession session, DelegateInvocation invocation)
    {
        ClrObject entry = session.Runtime!.Heap.GetObject(Convert.ToUInt64(invocation.Delegate, 16));
        ulong code = entry.ReadField<ulong>("_methodPtrAux") is var aux and not 0 ? aux : entry.ReadField<ulong>("_methodPtr");
        Span<byte> data = stackalloc byte[sizeof(ulong)];
        return session.Runtime.DataTarget.DataReader.Read(code + 0x4000, data) != data.Length;
    }

    // What a failure on a platform this test does not run on locally needs: what was read, and what the runtime names at
    // the code the delegate points to.
    private static string Describe(DumpSession session, DelegateInvocation invocation)
    {
        ClrObject entry = session.Runtime!.Heap.GetObject(Convert.ToUInt64(invocation.Delegate, 16));
        return $"isStatic {invocation.IsStatic?.ToString() ?? "null"}, target {invocation.Target?.Type}, method {invocation.Method}, note {invocation.MethodNote}, "
            + $"{Pointer("_methodPtr")}, {Pointer("_methodPtrAux")}";

        string Pointer(string name)
        {
            ulong value = entry.ReadField<ulong>(name);
            return $"{name} {Hex.Address(value)} = {session.Runtime.GetMethodByInstructionPointer(value)?.Signature ?? "no method"}";
        }
    }

    private static ObjectReport Read(DumpSession session, ulong address, ObjectOptions options) =>
        ObjectReport.Read(session, address, options, TestContext.Current.CancellationToken);
}
