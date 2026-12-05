// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

namespace DumpMiner.Dumps;

/// <summary>
/// Identifies one build of a native module, such as the runtime library of a dumped process.
/// Two files with equal identities are the same build.
/// </summary>
/// <param name="BuildId">GNU build ID (ELF) or LC_UUID (Mach-O), as upper-case hex; <see langword="null"/> for PE files.</param>
/// <param name="TimeStamp">PE <c>TimeDateStamp</c>; 0 for ELF and Mach-O files.</param>
/// <param name="ImageSize">PE <c>SizeOfImage</c>; 0 for ELF and Mach-O files.</param>
public sealed record ModuleIdentity(string? BuildId, int TimeStamp, int ImageSize)
{
    /// <summary>Gets a value indicating whether the identity holds enough data to be compared.</summary>
    public bool IsKnown => !string.IsNullOrEmpty(BuildId) || (TimeStamp != 0 && ImageSize != 0);

    /// <summary>
    /// Returns <see langword="true"/> when both identities are known and describe the same build.
    /// An unknown identity never matches, so callers cannot mistake "not verifiable" for "verified".
    /// </summary>
    public bool Matches(ModuleIdentity? other)
    {
        if (other is null || !IsKnown || !other.IsKnown)
        {
            return false;
        }

        if (!string.IsNullOrEmpty(BuildId) || !string.IsNullOrEmpty(other.BuildId))
        {
            return string.Equals(BuildId, other.BuildId, StringComparison.OrdinalIgnoreCase);
        }

        return TimeStamp == other.TimeStamp && ImageSize == other.ImageSize;
    }
}
