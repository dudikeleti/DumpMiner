// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

namespace DumpMiner.Corpus.Scenarios.Shapes;

/// <summary>A struct of two numbers, stored inline in an array of them.</summary>
internal struct Point(int x, int y)
{
    public int X = x;
    public int Y = y;
}

/// <summary>Arrays and strings of each shape the runtime lays out differently, held by one static field.</summary>
internal sealed class Cabinet
{
    public static Cabinet? Current;

    /// <summary>Two dimensions, 2 by 3, whose indexes start at 5 and 10.</summary>
    public readonly int[,] Grid = (int[,])Array.CreateInstance(typeof(int), [2, 3], [5, 10]);

    /// <summary>One dimension whose index starts at 7: a <c>long[*]</c>, not a <c>long[]</c>.</summary>
    public readonly Array Shifted = Array.CreateInstance(typeof(long), [4], [7]);

    public readonly byte[,,] Cube = new byte[2, 2, 2];
    public readonly int[][] Jagged = [[1], [2, 3]];
    public readonly Point[] Points = [new(1, 2), new(3, 4)];
    public readonly object?[] Mixed = ["one", 2, null];
    public readonly string[] Words = ["alpha", "beta"];
    public readonly char[] Letters = ['x', 'y', 'z'];

    /// <summary>29 bytes on 64-bit, which the heap rounds up to 32.</summary>
    public readonly byte[] Odd = [1, 2, 3, 4, 5];

    /// <summary>A character outside the Basic Multilingual Plane takes two UTF-16 code units, a surrogate pair.</summary>
    public readonly string Smile = "a\U0001F600b";

    public readonly string Nothing = new(' ', 0);

    /// <summary>What the GC handles refer to.</summary>
    public readonly Tag Strong = new(1);
    public readonly byte[] Buffer = new byte[16];
    public readonly Tag Weak = new(2);
    public readonly Tag Tracked = new(3);
    public readonly Tag Key = new(4);

    public Cabinet()
    {
        for (int i = 0; i < 2; i++)
        {
            for (int j = 0; j < 3; j++)
            {
                Grid[5 + i, 10 + j] = (10 * i) + j;
            }
        }

        for (int i = 0; i < 4; i++)
        {
            Shifted.SetValue(70L + i, 7 + i);
        }

        Cube[1, 1, 1] = 7;
    }
}

/// <summary>An object a GC handle refers to.</summary>
internal sealed class Tag(int id)
{
    public int Id = id;
}

/// <summary>What a dependent handle keeps alive while its key lives.</summary>
internal sealed class Attached(int id)
{
    public int Id = id;
}

/// <summary>An object, and a static field, of a class with fields of types that the process never loads: one of its own assembly, and one of another.</summary>
internal sealed class Unfilled
{
    public static Unfilled Current { get; } = new();

    public static NeverLoaded? Shared { get; set; }

    public NeverLoaded? Own { get; set; }

    public System.Net.Mail.Attachment? Elsewhere { get; set; }
}

/// <summary>Nothing makes one, or runs code that names it.</summary>
internal sealed class NeverLoaded;
