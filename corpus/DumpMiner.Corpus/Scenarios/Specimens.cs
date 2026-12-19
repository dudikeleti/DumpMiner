// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Runtime.CompilerServices;

namespace DumpMiner.Corpus.Scenarios.Specimens;

/// <summary>An object nothing has locked or hashed.</summary>
internal sealed class Untouched
{
    public int Count = 1;
}

/// <summary>An object a thread holds without contention: a thin lock in its header.</summary>
internal sealed class ThinLocked
{
    public int Count = 2;
}

/// <summary>An object whose hash code was taken: the hash code in its header.</summary>
internal sealed class Hashed
{
    public int Count = 3;
}

/// <summary>An object hashed, then locked: both move into a sync block.</summary>
internal sealed class HashedThenLocked
{
    public int Count = 4;
}

/// <summary>An object one thread holds and another waits to take.</summary>
internal sealed class Contended
{
    public int Count = 5;
}

/// <summary>An object a thread waits on in Monitor.Wait.</summary>
internal sealed class Waited
{
    public int Count = 6;
}

/// <summary>An object with a finalizer that GC.SuppressFinalize turned off.</summary>
internal sealed class Suppressed
{
    public int Count = 7;

    ~Suppressed() => Count = 0;
}

/// <summary>Holds every specimen, and strings whose characters .NET Framework notes in their header.</summary>
internal sealed class Shelf
{
    public static Shelf? Current;

    public Untouched Untouched = new();
    public ThinLocked ThinLocked = new();
    public Hashed Hashed = new();
    public HashedThenLocked HashedThenLocked = new();
    public Contended Contended = new();
    public Waited Waited = new();
    public Suppressed Suppressed = new();

    // Made at run time so that each is an object of its own, not a literal another string could share.
    public string NotExamined = string.Concat("not ", "examined");
    public string Ascii = string.Concat("plain ", "ascii");
    public string HighChars = string.Concat("caf", "\u00e9");
    public string SpecialSort = string.Concat("co-", "op");

    public static Shelf Stock() => Current = new Shelf();

    /// <summary>
    /// On .NET Framework, asks the runtime whether each string but the first sorts fast (the internal
    /// <c>String.IsFastSort</c>), which notes the answer in the string's header; later runtimes keep no such note.
    /// </summary>
    public static void NoteCharacters(Shelf shelf)
    {
        var isFastSort = typeof(string).GetMethod("IsFastSort", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic, null, Type.EmptyTypes, null);
        if (isFastSort is null)
        {
            return;
        }

        foreach (string text in new[] { shelf.Ascii, shelf.HighChars, shelf.SpecialSort })
        {
            _ = isFastSort.Invoke(text, null);
        }
    }
}

/// <summary>Where the threads hold and wait.</summary>
internal static class Desk
{
    /// <summary>Enters <paramref name="target"/>'s monitor <paramref name="times"/> times, calls <paramref name="then"/>, and stays.</summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    public static void Hold(object target, int times, Action then)
    {
        if (times == 0)
        {
            then();
            Thread.Sleep(Timeout.Infinite);
            return;
        }

        lock (target)
        {
            Hold(target, times - 1, then);
        }
    }

    /// <summary>Waits in Monitor.Wait on <paramref name="target"/>, which nothing pulses.</summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    public static void Sleep(object target)
    {
        lock (target)
        {
            Monitor.Wait(target);
        }
    }
}
