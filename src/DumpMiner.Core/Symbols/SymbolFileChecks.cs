// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Runtime.InteropServices;
using DumpMiner.Dumps;

namespace DumpMiner.Symbols;

/// <summary>Checks for files fetched from symbol servers.</summary>
internal static class SymbolFileChecks
{
    /// <summary>Accepts a module file that is complete and matches every given condition.</summary>
    /// <param name="format">Required file format.</param>
    /// <param name="architecture">Required architecture, or <see langword="null"/> for any.</param>
    /// <param name="build">Required build identity, or <see langword="null"/> for any.</param>
    public static SymbolFileCheck Module(ModuleFormat format, Architecture? architecture = null, ModuleIdentity? build = null) =>
        path => Check(path, format, architecture, build);

    private static string? Check(string path, ModuleFormat format, Architecture? architecture, ModuleIdentity? expected) =>
        ModuleIdentityReader.TryReadInfo(path) switch
        {
            null => "not a module file.",
            { Format: var actual } when actual != format => $"a {actual} file, expected {format}.",
            { Architecture: var actual } when architecture is not null && actual != architecture => $"built for {actual?.ToString() ?? "an unknown architecture"}, expected {architecture}.",
            { IsComplete: false } => "the file is truncated.",
            { Identity: var actual } when expected is not null && !expected.Matches(actual) => $"build {Describe(actual)}, expected {Describe(expected)}.",
            _ => null,
        };

    private static string Describe(ModuleIdentity? identity) => identity switch
    {
        null => "unknown",
        { BuildId: { Length: > 0 } buildId } => buildId,
        _ => $"timestamp {identity.TimeStamp:x8} size {identity.ImageSize:x}",
    };
}
