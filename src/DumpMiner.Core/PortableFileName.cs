// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Buffers;

namespace DumpMiner;

/// <summary>File names that are valid on every operating system DumpMiner runs on.</summary>
internal static class PortableFileName
{
    private const int MaxLength = 255;
    private static readonly SearchValues<char> Forbidden = SearchValues.Create("/\\:*?\"<>|");

    /// <summary>Returns whether <paramref name="name"/> is a valid file name on Windows, Linux and macOS.</summary>
    public static bool IsValid(ReadOnlySpan<char> name) =>
        name.Length is > 0 and <= MaxLength
        && name[^1] is not ('.' or ' ')
        && !name.ContainsAny(Forbidden)
        && !name.ContainsAnyInRange('\0', '\u001F')
        && !IsReservedOnWindows(name);

    /// <summary>
    /// Returns <paramref name="name"/> made valid: forbidden and control characters become <c>_</c>, trailing dots and
    /// spaces go, and a device name such as <c>CON</c> gets a leading <c>_</c>. An empty or overlong result becomes
    /// <paramref name="fallback"/>.
    /// </summary>
    public static string MakeValid(string name, string fallback)
    {
        if (IsValid(name))
        {
            return name;
        }

        string replaced = string.Create(name.Length, name, static (span, source) =>
        {
            for (int i = 0; i < source.Length; i++)
            {
                span[i] = source[i] < ' ' || Forbidden.Contains(source[i]) ? '_' : source[i];
            }
        }).TrimEnd('.', ' ');
        if (IsReservedOnWindows(replaced))
        {
            replaced = $"_{replaced}";
        }

        return replaced.Length is > 0 and <= MaxLength ? replaced : fallback;
    }

    /// <summary>Returns whether the part of <paramref name="name"/> before its first dot is a Windows device name.</summary>
    private static bool IsReservedOnWindows(ReadOnlySpan<char> name)
    {
        ReadOnlySpan<char> stem = name.IndexOf('.') is >= 0 and var dot ? name[..dot] : name;
        return stem.Equals("CON", StringComparison.OrdinalIgnoreCase) || stem.Equals("PRN", StringComparison.OrdinalIgnoreCase)
            || stem.Equals("AUX", StringComparison.OrdinalIgnoreCase) || stem.Equals("NUL", StringComparison.OrdinalIgnoreCase)
            || stem.Equals("CONIN$", StringComparison.OrdinalIgnoreCase) || stem.Equals("CONOUT$", StringComparison.OrdinalIgnoreCase)
            || (stem.Length == 4 && (stem.StartsWith("COM", StringComparison.OrdinalIgnoreCase) || stem.StartsWith("LPT", StringComparison.OrdinalIgnoreCase)) && char.IsAsciiDigit(stem[3]));
    }
}
