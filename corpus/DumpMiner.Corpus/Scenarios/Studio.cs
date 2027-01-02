// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Collections.Concurrent;
using System.Runtime.CompilerServices;

namespace DumpMiner.Corpus.Scenarios.Studio;

/// <summary>A clip that a studio fetches. Its time-out aborts it, if it has not come by then.</summary>
internal sealed class Clip
{
    public const int BufferSize = 80_000;

    public static readonly List<Clip> Running = [];

    private readonly byte[] _buffer = new byte[BufferSize];
    private readonly CancellationTokenSource _timeOut = new(TimeSpan.FromHours(6));

    private Clip() => _timeOut.Token.Register(Abort);

    /// <summary>Starts to fetch a clip.</summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    public static void Fetch() => Running.Add(new Clip());

    /// <summary>The clip has come. Nothing disposes the time-out, which is the defect.</summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    public static void Complete(int index) => Running.RemoveAt(index);

    private void Abort() => _buffer[0]++;
}

/// <summary>A connection to one camera, which a thread of its own listens to for as long as the session is open.</summary>
internal sealed class CameraSession
{
    private const int StackSize = 256 * 1024;

    private static int s_listening;

    private readonly BlockingCollection<string> _events = [];
    private int _frames;

    public CameraSession(int camera)
    {
        Camera = camera;
        ScenarioContext.StartThread($"Camera {camera}", Listen, StackSize);
    }

    /// <summary>How many sessions have listened.</summary>
    public static int Listening => Volatile.Read(ref s_listening);

    public int Camera { get; }

    public void Close() => _events.CompleteAdding();

    [MethodImpl(MethodImplOptions.NoInlining)]
    private void Listen()
    {
        Interlocked.Increment(ref s_listening);
        foreach (string text in _events.GetConsumingEnumerable())
        {
            _frames += text.Length;
        }
    }
}

/// <summary>The session of each camera now.</summary>
internal static class ControlRoom
{
    public static readonly Dictionary<int, CameraSession> Sessions = [];

    /// <summary>Connects to a camera. The session it had before is not closed, which is the defect when there is one.</summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    public static void Connect(int camera) => Sessions[camera] = new CameraSession(camera);
}
