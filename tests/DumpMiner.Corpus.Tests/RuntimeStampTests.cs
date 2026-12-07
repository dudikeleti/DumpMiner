// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using DumpMiner.Dumps;
using Microsoft.Diagnostics.Runtime;

namespace DumpMiner.Tests.Corpus;

/// <summary>
/// The version stamp read from a dump decides whether a downloaded DAC is accepted, so it must be the stamp of the
/// runtime binary that wrote the dump. The corpus dumps were taken on this machine, so that binary is here.
/// </summary>
public sealed class RuntimeStampTests
{
    public static TheoryData<string> Cases => CorpusCase.Ids();

    [Theory]
    [MemberData(nameof(Cases))]
    public void A_stamp_found_in_the_dump_is_the_stamp_of_the_dumped_runtime_binary(string id)
    {
        var corpusCase = CorpusCase.Load(id);
        using var target = MachOThreadStates.LoadDump(corpusCase.DumpPath, new DataTargetOptions());
        ClrInfo clr = Assert.Single(target.ClrVersions);
        string? expected = RuntimeBuildStamp.TryRead(clr.ModuleInfo.FileName);
        if (expected is null)
        {
            Assert.Skip($"{clr.ModuleInfo.FileName} has no version stamp.");
            return;
        }

        string? found = DumpSession.ReadRuntimeStamp(target.DataReader, clr.ModuleInfo);

        TestContext.Current.SendDiagnosticMessage($"{id}: {found ?? "no stamp in the dump"}");
        if (found is not null || (OperatingSystem.IsLinux() && corpusCase.RuntimeMajorVersion >= 11))
        {
            Assert.Equal(expected, found);
        }
    }
}
