// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using Microsoft.Diagnostics.Runtime;

namespace DumpMiner.Analysis;

/// <summary>Reads <c>System.Diagnostics.Process</c>, with which a program starts another and waits for it to end.</summary>
internal static class ClrProcesses
{
    public const string ProcessType = "System.Diagnostics.Process";

    private const string CompletionSourceType = "System.Threading.Tasks.TaskCompletionSource";

    // StreamReadMode.Undefined: nothing has asked for the stream, nor for the events that read it.
    private const int NotRead = 0;

    /// <summary>
    /// What a process that has not ended writes and nothing reads: the streams that the program asked to get through a pipe
    /// and then never asked for.
    /// </summary>
    public static IReadOnlyList<string> UnreadOutput(ClrObject process) =>
        process.TryReadField("_exited", out bool exited) && !exited
            ? [.. Unread(process, "_standardOutput", "_outputStreamReadMode", "standard output"), .. Unread(process, "_standardError", "_errorStreamReadMode", "standard error")]
            : [];

    /// <summary>The name of the file that the process was started with; null when it cannot be read.</summary>
    public static string? FileName(ClrObject process) =>
        process.TryReadObjectField("_startInfo", out ClrObject info) && info.IsValid && info.TryReadObjectField("_fileName", out ClrObject name) && name.IsValid ? name.AsString() : null;

    /// <summary>
    /// The tasks that the end of a process completes: those of the completion sources that a handler of its <c>Exited</c>
    /// event has, as the one that <c>WaitForExitAsync</c> adds.
    /// </summary>
    public static IEnumerable<ulong> TasksOfTheEnd(ClrObject process)
    {
        if (!process.TryReadObjectField("_onExited", out ClrObject handlers) || !handlers.IsValid || handlers.Type is not { } type || ClrDelegates.Layout(type) is not { } layout)
        {
            yield break;
        }

        foreach (ClrObject handler in ClrDelegates.Invocations(handlers, layout))
        {
            if (ClrDelegates.Target(handler) is not { } target)
            {
                continue;
            }

            foreach (ClrObject source in target.EnumerateReferences(carefully: true).Prepend(target))
            {
                if (source.Type?.DisplayName?.StartsWith(CompletionSourceType, StringComparison.Ordinal) == true && source.TryReadObjectField("_task", out ClrObject task) && task.IsValid)
                {
                    yield return task.Address;
                }
            }
        }
    }

    private static IEnumerable<string> Unread(ClrObject process, string reader, string mode, string name) =>
        process.TryReadObjectField(reader, out ClrObject stream) && stream.IsValid && process.TryReadField(mode, out int read) && read == NotRead ? [name] : [];
}
