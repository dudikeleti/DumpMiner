// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Diagnostics;
using System.Text;

namespace DumpMiner.Corpus;

/// <summary>What a process writes to its error stream, readable while the process still runs.</summary>
internal sealed class ErrorOutput
{
    private readonly StringBuilder _text = new();
    private readonly Task _end;

    public ErrorOutput(Process process) => _end = ReadAsync(process.StandardError);

    /// <summary>All of it, once the process has ended.</summary>
    public string All => Within(Timeout.InfiniteTimeSpan);

    /// <summary>What there is when the process ends or the time is over, whichever comes first.</summary>
    public string Within(TimeSpan time)
    {
        _end.Wait(time);
        lock (_text)
        {
            return _text.ToString().Trim();
        }
    }

    private async Task ReadAsync(StreamReader reader)
    {
        char[] buffer = new char[1024];
        while (await reader.ReadAsync(buffer).ConfigureAwait(false) is > 0 and int count)
        {
            lock (_text)
            {
                _text.Append(buffer, 0, count);
            }
        }
    }
}
