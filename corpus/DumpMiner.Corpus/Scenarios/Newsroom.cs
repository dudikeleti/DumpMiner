// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Text;

namespace DumpMiner.Corpus.Scenarios.Newsroom;

/// <summary>A connection whose flag says it was disposed.</summary>
internal sealed class FeedConnection(int id) : IDisposable
{
    private bool _disposed;

    public int Id { get; } = id;

    public bool Disposed => _disposed;

    public void Dispose() => _disposed = true;
}

/// <summary>The flag as Visual Studio's dispose pattern names it, in a base type.</summary>
internal abstract class Resource(int id) : IDisposable
{
    private bool disposedValue;

    public int Id { get; } = id;

    public bool Disposed => disposedValue;

    public void Dispose() => disposedValue = true;
}

internal sealed class FontResource(int id) : Resource(id);

/// <summary>A flag kept as a number, as code that sets it with <c>Interlocked.Exchange</c> does.</summary>
internal sealed class Upload(int id) : IDisposable
{
    private int _disposed;

    public int Id { get; } = id;

    public bool Disposed => _disposed != 0;

    public void Dispose() => Interlocked.Exchange(ref _disposed, 1);
}

/// <summary>Near misses: fields of the usual name that are no flag.</summary>
internal sealed class DisposalLog(int id, object? marker)
{
    private readonly object? _disposed = marker;
    private static bool s_isDisposed = true;

    public int Id { get; } = id;

    public object? Marker => _disposed;

    public static bool Any => s_isDisposed;

    public static void Reset() => s_isDisposed = false;
}

/// <summary>Articles come in through its events.</summary>
internal sealed class Wire
{
    public static event EventHandler? Broadcast;

    public event EventHandler? Published;

    public event Action<string>? Corrected;

    /// <summary>A handler list that is no event: a callback field with several targets.</summary>
    public Action? OnIdle { get; set; }

    public static int BroadcastHandlers => Broadcast?.GetInvocationList().Length ?? 0;

    public int PublishedHandlers => Published?.GetInvocationList().Length ?? 0;

    public int CorrectedHandlers => Corrected?.GetInvocationList().Length ?? 0;
}

internal sealed class Reader(int id)
{
    public int Id { get; } = id;

    public int Seen { get; private set; }

    public void OnPublished(object? sender, EventArgs e) => Seen++;

    public void OnCorrected(string article) => Seen++;

    public void OnIdle() => Seen++;
}

/// <summary>What the program keeps, each group in a field of its own.</summary>
internal sealed class Desk
{
    public static Desk? Current { get; set; }

    public static readonly List<string> s_headlines = [];

    public List<FeedConnection> Connections = [];
    public Dictionary<int, Resource> Resources = [];
    public Upload[] Uploads = [];
    public List<DisposalLog> Logs = [];

    public Wire Reuters = new();
    public Wire Local = new();
    public List<Reader> Readers = [];

    public string? Lead;
    public string? LongRead;
    public Dictionary<string, string> Archive = [];
    public string[] Tags = [];
    public StringBuilder Draft = new();
    public char[] Typed = [];
}
