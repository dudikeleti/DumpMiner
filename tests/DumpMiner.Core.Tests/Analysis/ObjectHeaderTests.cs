// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using DumpMiner.Analysis;

namespace DumpMiner.Tests.Analysis;

public sealed class ObjectHeaderTests
{
    // Header words seen in .NET 10 and 11 dumps and a probe program: a hash code, a sync block index, a thin lock taken
    // three times by managed thread 5, SuppressFinalize on an otherwise empty header, and nothing.
    [Theory]
    [InlineData(0x0d1c7a8cu, HeaderContent.HashCode, 0x011c7a8cu)]
    [InlineData(0x08000002u, HeaderContent.SyncBlock, 2u)]
    [InlineData(0x00020005u, HeaderContent.ThinLock, 0u)]
    [InlineData(0x40000000u, HeaderContent.Empty, 0u)]
    [InlineData(0x00000000u, HeaderContent.Empty, 0u)]
    public void Header_words_decode_as_the_runtime_lays_them_out(uint value, HeaderContent content, uint payload) =>
        Assert.Equal((content, payload), ObjectHeaders.Decode(value, ThinLockLayout.Wide));

    // From .NET 7.0.11 and 8.0 rc.1, syncblk.h: thread ID in bits 0-15 (SBLK_MASK_LOCK_THREADID 0x0000FFFF), recursion level in bits 16-21
    // (SBLK_MASK_LOCK_RECLEVEL 0x003F0000, SBLK_RECLEVEL_SHIFT 16).
    [Theory]
    [InlineData(0x00000005u, 5, 1)]
    [InlineData(0x00020005u, 5, 3)]
    [InlineData(0x00000805u, 0x805, 1)]
    [InlineData(0x003FFFFFu, 0xFFFF, 64)]
    public void A_wide_thin_lock_holds_the_managed_thread_ID_and_the_extra_acquisitions(uint value, int threadId, int acquisitions) =>
        Assert.Equal((threadId, acquisitions), ObjectHeaders.ThinLockOf(value, ThinLockLayout.Wide));

    // .NET Framework and .NET up to 7.0.10, syncblk.h: thread ID in bits 0-9 (SBLK_MASK_LOCK_THREADID 0x000003FF),
    // recursion level in bits 10-15 (SBLK_MASK_LOCK_RECLEVEL 0x0000FC00, SBLK_RECLEVEL_SHIFT 10); .NET Framework and .NET
    // Core up to 2.2 keep an app domain index in bits 16-26, which is not part of the lock.
    [Theory]
    [InlineData(0x00000005u, 5, 1)]
    [InlineData(0x00000805u, 5, 3)]
    [InlineData(0x0000FFFFu, 0x3FF, 64)]
    [InlineData(0x00030005u, 5, 1)]
    public void A_narrow_thin_lock_holds_the_managed_thread_ID_and_the_extra_acquisitions(uint value, int threadId, int acquisitions) =>
        Assert.Equal((threadId, acquisitions), ObjectHeaders.ThinLockOf(value, ThinLockLayout.Narrow));

    [Fact]
    public void A_narrow_header_with_only_an_app_domain_index_holds_no_lock() =>
        Assert.Equal((HeaderContent.Empty, 0u), ObjectHeaders.Decode(0x00030000u, ThinLockLayout.Narrow));

    // syncblk.h has SBLK_MASK_LOCK_THREADID 0x000003FF up to v7.0.10 and in v8.0.0-preview.1 to preview.7, 0x0000FFFF
    // from v7.0.11 and v8.0.0-rc.1. A file version's build is the patch times 100 plus the year: 7.0.1023 is 7.0.10.
    [Theory]
    [InlineData(true, null, "4.8.9300.0", false)]
    [InlineData(false, "3.1.32", null, false)]
    [InlineData(false, null, "4.700.22.55902", false)]
    [InlineData(false, "6.0.36", null, false)]
    [InlineData(false, null, "6.0.3624.51421", false)]
    [InlineData(false, "7.0.0", null, false)]
    [InlineData(false, "7.0.10", null, false)]
    [InlineData(false, null, "7.0.1023.36312", false)]
    [InlineData(false, "7.0.11", null, true)]
    [InlineData(false, null, "7.0.1123.42427", true)]
    [InlineData(false, "7.0.20", null, true)]
    [InlineData(false, "8.0.0-preview.7.23375.6", null, false)]
    [InlineData(false, "8.0.0-rc.1.23419.4", null, true)]
    [InlineData(false, "8.0.0", null, true)]
    [InlineData(false, "10.0.16", "0.0", true)]
    [InlineData(false, "11.0.0-rc.2.25502.107", null, true)]
    [InlineData(false, null, "10.0.1526.53008", true)]
    [InlineData(false, null, "0.0", true)]
    [InlineData(false, null, null, true)]
    public void The_thin_lock_layout_follows_the_runtime_version(bool framework, string? productVersion, string? fileVersion, bool wide) =>
        Assert.Equal(
            wide ? ThinLockLayout.Wide : ThinLockLayout.Narrow,
            ObjectHeaders.ThinLockLayoutOf(framework, productVersion, fileVersion is null ? null : Version.Parse(fileVersion)));

    // .NET Framework and .NET Core up to 3.1, object.h: a string's bits 31-30 are STRING_STATE_UNDETERMINED (00),
    // STRING_STATE_HIGH_CHARS (01, 0x40000000), STRING_STATE_FAST_OPS (10, 0x80000000) or STRING_STATE_SPECIAL_SORT (11,
    // 0xC0000000), whatever the rest of the word holds.
    [Theory]
    [InlineData(0x00000000u, StringCharsState.Undetermined)]
    [InlineData(0x0d1c7a8cu, StringCharsState.Undetermined)]
    [InlineData(0x40000000u, StringCharsState.HighChars)]
    [InlineData(0x80000000u, StringCharsState.FastOps)]
    [InlineData(0x8c1c7a8cu, StringCharsState.FastOps)]
    [InlineData(0xC0000005u, StringCharsState.SpecialSort)]
    public void A_string_header_notes_its_characters_in_its_two_highest_bits(uint value, StringCharsState state) =>
        Assert.Equal(state, ObjectHeaders.StringCharsOf(value));

    // syncblk.h defines SBLK_MASK_APPDOMAININDEX in .NET Framework and dotnet/coreclr up to 2.2 (file versions 4.6.x);
    // 3.0 (file versions 4.700.x) dropped it.
    [Theory]
    [InlineData(true, null, "4.8.9300.0", true)]
    [InlineData(false, "2.1.30", null, true)]
    [InlineData(false, null, "4.6.26515.07", true)]
    [InlineData(false, "3.0.3", null, false)]
    [InlineData(false, null, "4.700.22.55902", false)]
    [InlineData(false, "7.0.5", null, false)]
    [InlineData(false, null, "0.0", false)]
    [InlineData(false, null, null, false)]
    public void Only_Framework_and_Core_up_to_2_2_keep_an_app_domain_index(bool framework, string? productVersion, string? fileVersion, bool keeps) =>
        Assert.Equal(keeps, ObjectHeaders.KeepsAppDomainIndex(framework, productVersion, fileVersion is null ? null : Version.Parse(fileVersion)));

    // syncblk.h defines BIT_SBLK_STRING_HIGH_CHAR_MASK in .NET Framework and dotnet/coreclr up to 3.1 (file versions
    // 4.x); dotnet/runtime 5.0 makes bit 31 BIT_SBLK_UNUSED.
    [Theory]
    [InlineData(true, null, "4.8.9300.0", true)]
    [InlineData(false, "2.1.30", null, true)]
    [InlineData(false, "3.1.32", null, true)]
    [InlineData(false, null, "4.700.22.55902", true)]
    [InlineData(false, "5.0.17", null, false)]
    [InlineData(false, null, "6.0.3624.51421", false)]
    [InlineData(false, "10.0.16", "0.0", false)]
    [InlineData(false, null, "0.0", false)]
    [InlineData(false, null, null, false)]
    public void Only_runtimes_up_to_Core_3_1_note_a_string_s_characters(bool framework, string? productVersion, string? fileVersion, bool keeps) =>
        Assert.Equal(keeps, ObjectHeaders.KeepsStringChars(framework, productVersion, fileVersion is null ? null : Version.Parse(fileVersion)));
}
