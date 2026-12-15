// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace DumpMiner.Corpus.Scenarios.Freight;

internal sealed record ShipmentRecord(string Id, byte[] Label)
{
    public const int LabelSize = 128;
}

internal static class ShipmentLog
{
    // The defect: every shipment the service has handled is kept forever.
    private static readonly List<ShipmentRecord> Records = [];

    public static void Reserve(int capacity) => Records.EnsureCapacity(capacity);

    public static void Add(ShipmentRecord record) => Records.Add(record);

    /// <summary>The address of the array that holds the records: the first record's slot follows its method table and length.</summary>
    public static unsafe nint ItemsAddress() =>
        (nint)Unsafe.AsPointer(ref MemoryMarshal.GetReference(CollectionsMarshal.AsSpan(Records))) - (2 * nint.Size);
}

/// <summary>A reader of the log that its caller dropped without closing it, so its finalizer closes it.</summary>
internal sealed class ShipmentCursor
{
    /// <summary>The managed ID of the thread that ran the finalizer; 0 until it ran.</summary>
    public static int FinalizerThreadId { get; private set; }

    ~ShipmentCursor()
    {
        // Closing hands the log's buffer to native code, which keeps it for the thread that closed it.
        LabelPrinter.Remember(ShipmentLog.ItemsAddress());
        FinalizerThreadId = Environment.CurrentManagedThreadId;
    }
}

/// <summary>
/// Native code that keeps the last buffer each thread handed it in the thread's native thread-local storage, as a native
/// library keeps state per thread. The GNU C library keeps the values of a process's first 32 keys in the thread's
/// descriptor, at the top of the thread's stack.
/// </summary>
internal static partial class LabelPrinter
{
    private const uint KeysInDescriptor = 32;
    private const string CLibrary = "libc.so.6";

    private static uint s_key = uint.MaxValue;

    /// <summary>Creates the key the buffers are kept under.</summary>
    /// <exception cref="InvalidOperationException">No key could be created whose values the thread descriptor holds.</exception>
    public static void Start()
    {
        int error = CreateKey(out uint key, destructor: 0);
        s_key = error == 0 && key < KeysInDescriptor
            ? key
            : throw new InvalidOperationException($"pthread_key_create returned {error} and key {key}; the thread descriptor holds only the first {KeysInDescriptor}.");
    }

    public static void Remember(nint buffer)
    {
        if (SetValue(s_key, buffer) is not 0 and var error)
        {
            throw new InvalidOperationException($"pthread_setspecific returned {error}.");
        }
    }

    [LibraryImport(CLibrary, EntryPoint = "pthread_key_create")]
    private static partial int CreateKey(out uint key, nint destructor);

    [LibraryImport(CLibrary, EntryPoint = "pthread_setspecific")]
    private static partial int SetValue(uint key, nint value);
}
