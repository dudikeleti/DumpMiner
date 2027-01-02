// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Globalization;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using DumpMiner.Analysis;
using DumpMiner.Dumps;
using Microsoft.Diagnostics.Runtime;

namespace DumpMiner.Tests.Corpus;

/// <summary>
/// The slots of a type's method table. Most lead to a stub, which jumps to the method's code or has it compiled first, and the
/// runtime's library names no method there before .NET 9.
/// </summary>
public sealed class RuntimeTypeTests
{
    public static TheoryData<string> Cases => CorpusCase.Ids();

    [Theory]
    [MemberData(nameof(Cases))]
    public void Each_slot_of_a_type_names_the_method_that_a_call_gets_to(string id)
    {
        CorpusCase corpusCase = CorpusCase.Load(id);
        using var session = DumpSession.Open(corpusCase.DumpPath, corpusCase.OpenOptions, TestContext.Current.CancellationToken);
        ClrRuntime runtime = session.Runtime!;
        ClrType text = runtime.Heap.StringType;

        RuntimeType type = RuntimeReport.ReadType(session, text.Name!, TestContext.Current.CancellationToken).Type!;
        if (session.Dac is null)
        {
            // DumpMiner does not use the library of .NET Framework, which lists the slots.
            Assert.Null(type.Slots);
            return;
        }

        // A dump can leave out the stubs, as some of Windows do, and keep a method's code without the record that says whose it is:
        // one of .NET 8 on Windows has the code around where each thread stopped, which can reach into the method before.
        bool lacksRecords = runtime.DataTarget.DataReader.TargetPlatform == OSPlatform.Windows && corpusCase.RuntimeMajorVersion <= 10;
        RuntimeSlot[] called = [.. type.Slots!.Where(s => s.Entry is not null && runtime.DataTarget.DataReader.Read(Address(s.Entry), out byte _)
            && !(lacksRecords && ClrCode.IsCompiledCaller(runtime, Address(s.Entry)) && session.Dac.CodeHeaderAt(Address(s.Entry)) is null))];
        Assert.SkipWhen(called.Length == 0, $"{id} lacks the code that the slots lead to.");
        Assert.All(called, slot =>
        {
            // ClrMD lists no method whose code it does not find, as it does for most of them on macOS.
            if (slot.MethodDesc is not null && runtime.GetMethodByHandle(Address(slot.MethodDesc)) is { } method)
            {
                Assert.Equal(method.Signature, slot.Method);
                Assert.True(method.Type == text || method.Type == text.BaseType, $"Slot {slot.Slot} at {slot.Entry} leads to {slot.Method}.");
            }
            else
            {
                Assert.Matches($@"^{Regex.Escape(text.Name!)}\.|^{Regex.Escape(text.BaseType!.Name!)}\.", slot.Method);
            }
        });
    }

    private static ulong Address(string text) => ulong.Parse(text.AsSpan(2), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture);
}
