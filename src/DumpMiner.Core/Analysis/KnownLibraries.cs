// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Collections.Frozen;

namespace DumpMiner.Analysis;

/// <summary>
/// The files whose types and methods checks know by name, such as a lock's. Without such a file a check can miss its problem;
/// without another library of the program, such as one that parses its command line, it misses nothing.
/// </summary>
internal static class KnownLibraries
{
    // A rule names the libraries that only it knows (RuleDescriptor.Libraries); these are .NET's own, which the stacks, the
    // waits, the tasks and the heap are read with for every rule.
    private static readonly FrozenSet<string> s_ofDotNet = FrozenSet.Create(
        StringComparer.OrdinalIgnoreCase,
        "mscorlib.dll",
        "System.dll",
        "System.Collections.dll",
        "System.Collections.Concurrent.dll",
        "System.Collections.Immutable.dll",
        "System.Collections.NonGeneric.dll",
        "System.ComponentModel.TypeConverter.dll",
        "System.Console.dll",
        "System.Core.dll",
        "System.Data.Common.dll",
        "System.Data.dll",
        "System.Diagnostics.DiagnosticSource.dll",
        "System.Diagnostics.Process.dll",
        "System.IO.MemoryMappedFiles.dll",
        "System.IO.Pipes.dll",
        "System.Linq.dll",
        "System.Memory.dll",
        "System.Net.Http.dll",
        "System.Net.NameResolution.dll",
        "System.Net.Primitives.dll",
        "System.Net.Requests.dll",
        "System.Net.Security.dll",
        "System.Net.Sockets.dll",
        "System.Private.CoreLib.dll",
        "System.Private.Xml.dll",
        "System.Runtime.Numerics.dll",
        "System.Security.Cryptography.dll",
        "System.Text.RegularExpressions.dll",
        "System.Threading.dll",
        "System.Threading.Channels.dll",
        "System.Threading.Tasks.Dataflow.dll",
        "System.Threading.Tasks.Parallel.dll",
        "System.Windows.Forms.dll",
        "System.Xml.dll",
        "WindowsBase.dll");

    /// <summary>Whether <paramref name="rule"/> looks for a type or a method of <paramref name="file"/> by its name.</summary>
    public static bool Has(RuleDescriptor rule, string file) => s_ofDotNet.Contains(file) || rule.Libraries.Contains(file, StringComparer.OrdinalIgnoreCase);
}
