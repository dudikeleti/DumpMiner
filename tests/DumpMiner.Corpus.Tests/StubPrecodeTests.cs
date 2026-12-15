// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using DumpMiner.Analysis;
using Microsoft.Diagnostics.Runtime;

namespace DumpMiner.Tests.Corpus;

/// <summary>
/// The methods of code addresses in stub precode heaps, where ClrMD's own lookup asks the DAC for a code header and the
/// DAC of .NET 10 and 11 crashes the process on the stub of a dynamic method.
/// </summary>
public sealed class StubPrecodeTests
{
    public static TheoryData<string> Cases => CorpusCase.Ids();

    /// <summary>
    /// Every stub whose method desc the runtime names, mostly P/Invoke and QCall stubs, names the method ClrMD names. The
    /// stubs are found by probing every 4 bytes of the stub heaps; ClrMD is asked only about stubs the runtime names a
    /// method for, because a dynamic method's stub would end the test process.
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

        int compared = 0;
        byte[] code = new byte[7];
        foreach (MemoryRange heap in StubHeaps(runtime))
        {
            for (ulong address = heap.Start; address + (ulong)code.Length <= heap.End; address += 4)
            {
                if (reader.Read(address, code) != code.Length
                    || ClrCode.MethodDescSlot(reader.Architecture, address, code) is not { } slot
                    || runtime.GetMethodByHandle(reader.ReadPointer(slot)) is not { } method)
                {
                    continue;
                }

                Assert.Equal(runtime.GetMethodByInstructionPointer(address)?.MethodDesc, method.MethodDesc);
                Assert.Equal(method.MethodDesc, ClrCode.MethodAt(runtime, address)?.MethodDesc);
                compared++;
            }
        }

        Assert.True(compared >= 50, $"Only {compared} stubs name a method.");
    }

    /// <summary>
    /// ASP.NET Core compiles the call of an async controller action from an expression, and the delegate it keeps calls
    /// the dynamic method's stub precode. The delegate names no method, and the object report reads it.
    /// </summary>
    [Theory]
    [MemberData(nameof(Cases))]
    public void A_delegate_to_a_dynamic_method_names_no_method(string id)
    {
        var corpusCase = CorpusCase.Load(id);
        Assert.SkipUnless(corpusCase.Scenario == "aspnetcore-slow-dependency", "Only the asynchronous action compiles a delegate that calls a stub.");
        using OpenDump dump = corpusCase.Open();
        ClrRuntime runtime = dump.Runtime;
        MemoryRange[] stubHeaps = [.. StubHeaps(runtime)];

        ClrObject[] executors = [.. dump.Objects("Microsoft.Extensions.Internal.ObjectMethodExecutor+MethodExecutorAsync")];
        Assert.NotEmpty(executors);
        foreach (ClrObject executor in executors)
        {
            ulong code = executor.ReadField<ulong>("_methodPtr");
            Assert.Contains(stubHeaps, h => h.Contains(code));
            ClrObject dynamicMethod = executor.ReadObjectField(dump.RuntimeMajorVersion >= 11 ? "_helperObject" : "_methodBase");
            Assert.Equal("System.Reflection.Emit.DynamicMethod", dynamicMethod.Type?.Name);
            Assert.Null(ClrDelegates.Method(executor));
            Assert.Null(ClrCode.MethodAt(runtime, code));
        }
    }

    private static IEnumerable<MemoryRange> StubHeaps(ClrRuntime runtime) =>
        runtime.EnumerateClrNativeHeaps().Where(h => h.Kind == NativeHeapKind.NewStubPrecodeHeap).Select(h => h.MemoryRange).Distinct();
}
