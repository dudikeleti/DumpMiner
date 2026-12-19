// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using DumpMiner.Analysis;
using Microsoft.Diagnostics.Runtime;

namespace DumpMiner.Tests.Corpus;

/// <summary>
/// The methods of code addresses in stub precode heaps, where ClrMD's own lookup asks the DAC for a code header and the
/// DAC of .NET 10 and 11 crashes the process on a return buffer stub.
/// </summary>
public sealed class StubPrecodeTests
{
    public static TheoryData<string> Cases => CorpusCase.Ids();

    /// <summary>
    /// Every stub whose method desc the runtime names, mostly P/Invoke and QCall stubs, names the method ClrMD names. The
    /// stubs are found by probing every 4 bytes of the stub heaps; ClrMD is asked only about stubs whose secret parameter
    /// is a method desc the runtime names, because a return buffer stub would end the test process.
    /// </summary>
    [Theory]
    [MemberData(nameof(Cases))]
    public void A_stub_names_the_method_clrmd_names(string id)
    {
        var corpusCase = CorpusCase.Load(id);
        Assert.SkipUnless(corpusCase.Scenario == "idle", "The idle scenario's stubs are enough.");
        Assert.SkipWhen(corpusCase.IsNetFramework, ".NET Framework has no stub precode heaps.");
        using OpenDump dump = corpusCase.Open();
        ClrRuntime runtime = dump.Runtime;
        IDataReader reader = runtime.DataTarget.DataReader;

        int readable = 0, stubs = 0, withData = 0, compared = 0;
        byte[] code = new byte[8];
        foreach (MemoryRange heap in StubHeaps(runtime))
        {
            for (ulong address = heap.Start; address + (ulong)code.Length <= heap.End; address += 4)
            {
                if (reader.Read(address, code) != code.Length)
                {
                    continue;
                }

                readable++;
                if (ClrCode.DataSlot(reader.Architecture, address, code) is not { } slot)
                {
                    continue;
                }

                stubs++;
                if (!InDump(reader, slot))
                {
                    continue;
                }

                withData++;
                if (runtime.GetMethodByHandle(reader.ReadPointer(slot)) is not { } method)
                {
                    continue;
                }

                Assert.Equal(runtime.GetMethodByInstructionPointer(address)?.MethodDesc, method.MethodDesc);
                Assert.Equal(method.MethodDesc, ClrCode.MethodAt(runtime, address)?.MethodDesc);
                compared++;
            }
        }

        // A dump can leave out the code of stubs: a Windows heap dump of .NET 10 keeps the code of far fewer than Linux.
        // The stubs are found by their code only, as asking ClrMD about any other address could end the test process.
        Assert.SkipWhen(readable == 0, $"{id} keeps the code of no stub.");
        Assert.True(stubs > 0, $"No code that {id} keeps of its stub heaps reads as a stub precode.");
        // It can keep the code of stubs and leave out their data, the interleaving page after it.
        Assert.SkipWhen(withData == 0, $"{id} keeps the data of none of its {stubs} stubs.");
        Assert.True(compared > 0, $"None of the {withData} stubs whose data {id} keeps names a method.");
    }

    /// <summary>
    /// ASP.NET Core compiles the call of an async controller action into a dynamic method closed over its first argument
    /// that returns a struct, so the delegate it keeps calls a return buffer stub, the stub ClrMD's lookup crashes on. The
    /// stub's method desc is the one the dynamic method's own handle holds, and the delegate's method is the one the
    /// runtime names for it.
    /// </summary>
    [Theory]
    [MemberData(nameof(Cases))]
    public void A_return_buffer_stub_keeps_the_method_desc_of_the_method_it_calls(string id)
    {
        var corpusCase = CorpusCase.Load(id);
        Assert.SkipUnless(corpusCase.Scenario == "aspnetcore-slow-dependency", "Only the asynchronous action compiles a delegate that calls a stub.");
        using OpenDump dump = corpusCase.Open();
        ClrRuntime runtime = dump.Runtime;
        MemoryRange[] stubHeaps = [.. StubHeaps(runtime)];

        ClrObject[] executors = [.. dump.Objects("Microsoft.Extensions.Internal.ObjectMethodExecutor+MethodExecutorAsync")];
        Assert.NotEmpty(executors);
        IDataReader reader = runtime.DataTarget.DataReader;
        List<string> unread = [];
        foreach (ClrObject executor in executors)
        {
            ulong code = executor.ReadField<ulong>("_methodPtr");
            ClrObject dynamicMethod = executor.ReadObjectField(dump.RuntimeMajorVersion >= 11 ? "_helperObject" : "_methodBase");
            Assert.Equal("System.Reflection.Emit.DynamicMethod", dynamicMethod.Type?.DisplayName);
            ulong methodDesc = dynamicMethod.ReadObjectField("_methodHandle").ReadField<ulong>("m_value");

            // Whatever the dump keeps, the delegate names the dynamic method or none.
            ClrMethod? named = ClrDelegates.Method(executor);
            Assert.True(named is null || named.MethodDesc == methodDesc, $"The delegate at {executor.Address:X} names {named?.Signature}.");

            // A heap dump can leave out both the stub's code and its data; of a macOS dump, ClrMD lists no stub heap that
            // holds the stub.
            bool listed = stubHeaps.Any(h => h.Contains(code));
            if (!listed || !(InDump(reader, code) || InDump(reader, code + 0x4000)))
            {
                unread.Add($"{code:X}: in a listed stub heap {(listed ? "yes" : "no")}, code {(InDump(reader, code) ? "in the dump" : "not")}, data {(InDump(reader, code + 0x4000) ? "in the dump" : "not")}");
                continue;
            }

            Assert.Equal(methodDesc, ClrCode.StubMethodDesc(reader, reader.Architecture, code));
            Assert.Equal(runtime.GetMethodByHandle(methodDesc)?.MethodDesc, named?.MethodDesc);
        }

        Assert.SkipWhen(unread.Count == executors.Length, $"{id} keeps no stub of the executors to read: {string.Join("; ", unread)}.");
    }

    private static bool InDump(IDataReader reader, ulong address) => reader.Read(address, new byte[8]) == 8;

    private static IEnumerable<MemoryRange> StubHeaps(ClrRuntime runtime) =>
        runtime.EnumerateClrNativeHeaps().Where(h => h.Kind == NativeHeapKind.NewStubPrecodeHeap).Select(h => h.MemoryRange).Distinct();
}
