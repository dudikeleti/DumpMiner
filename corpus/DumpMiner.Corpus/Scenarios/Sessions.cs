// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Runtime.InteropServices;

namespace DumpMiner.Corpus.Scenarios.Sessions;

internal sealed class SessionState(string id)
{
    public const int PayloadSize = 2048;

    public string Id { get; } = id;

    public byte[] Payload { get; } = new byte[PayloadSize];
}

internal static class SessionCache
{
    // The defect: every request brings a new session ID, and nothing ever expires a session.
    private static readonly Dictionary<string, SessionState> Sessions = new(StringComparer.Ordinal);

    public static SessionState GetOrAdd(string id)
    {
        ref var state = ref CollectionsMarshal.GetValueRefOrAddDefault(Sessions, id, out _);
        return state ??= new SessionState(id);
    }
}
