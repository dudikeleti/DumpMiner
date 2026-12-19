// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.InteropServices;

namespace DumpMiner.Corpus.Scenarios.Layouts;

/// <summary>
/// Sequential as C# declares it, with a byte, a reference and a short. A struct that holds a reference need not keep
/// its declared order in memory: .NET 10 and 11 place the reference first, then the short and the byte, then padding.
/// </summary>
internal struct Padded(byte flag, object? owner, short code)
{
    public byte Flag = flag;
    public object? Owner = owner;
    public short Code = code;
}

/// <summary>Explicit offsets: a long and the two ints that overlap it, a gap of two bytes, then a short.</summary>
[StructLayout(LayoutKind.Explicit)]
internal struct Overlay
{
    [FieldOffset(0)]
    public long Whole;

    [FieldOffset(0)]
    public int Low;

    [FieldOffset(4)]
    public int High;

    [FieldOffset(10)]
    public short Tail;
}

/// <summary>Packed to 1 byte: an int right after a byte, 7 bytes in all, which an array stores one after another.</summary>
[StructLayout(LayoutKind.Sequential, Pack = 1)]
internal struct Packed(byte kind, int value, short extra)
{
    public byte Kind = kind;
    public int Value = value;
    public short Extra = extra;
}

/// <summary>A struct of one byte, held inline by <see cref="Nested"/>.</summary>
internal struct Small(byte b)
{
    public byte B = b;
}

/// <summary>A reference and three numbers of different sizes, held inline by <see cref="Nested"/>.</summary>
internal struct Mixed(object? owner, long large, int middle, byte little)
{
    public object? Owner = owner;
    public long Large = large;
    public int Middle = middle;
    public byte Little = little;
}

/// <summary>A short and two structs held inline, one of them with a reference.</summary>
internal struct Nested(short s, Small inner, Mixed body)
{
    public short S = s;
    public Small Inner = inner;
    public Mixed Body = body;
}

/// <summary>An interface that <see cref="Circle"/> implements, so that its method table has an interface map.</summary>
internal interface IShape
{
    double Area();
}

/// <summary>A class that implements an interface.</summary>
internal sealed class Circle(double radius) : IShape
{
    public double Radius = radius;

    public double Area() => Math.PI * Radius * Radius;
}

/// <summary>A class with a finalizer, whose method table says its objects must be finalized.</summary>
internal sealed class Ticket(int id)
{
    public static int Finalized;

    public int Id = id;

    ~Ticket() => Interlocked.Increment(ref Finalized);
}

/// <summary>Holds each struct as a field and an array of each, nullable ints, and the classes above; <see cref="Boxes"/> holds a boxed copy of each struct.</summary>
internal sealed class Holder
{
    public static Holder? Current;

    /// <summary>A boxed copy of each struct.</summary>
    public static object[] Boxes = [];

    public Padded Padded = new(1, "padded", 2);
    public Overlay Overlay = new() { Whole = 0x0123456789ABCDEF, Tail = 7 };
    public Packed Packed = new(3, 4, 5);
    public Nested Nested = new(6, new Small(7), new Mixed("nested", 8, 9, 10));
    public int? Maybe = 42;

    public Padded[] PaddedArray = [new(11, "first", 12), new(13, "second", 14)];
    public Overlay[] OverlayArray = [new() { Whole = 15, Tail = 16 }, new() { Low = 17, High = 18, Tail = 19 }];
    public Packed[] PackedArray = [new(20, 21, 22), new(23, 24, 25), new(26, 27, 28)];
    public Small[] SmallArray = [new(29), new(30)];
    public Mixed[] MixedArray = [new("mixed", 31, 32, 33), new(null, 34, 35, 36)];
    public Nested[] NestedArray = [new(37, new Small(38), new Mixed("element", 39, 40, 41)), new(42, new Small(43), new Mixed(null, 44, 45, 46))];
    public int?[] MaybeArray = [47, null];

    public Ticket Ticket = new(48);
    public IShape Shape = new Circle(2);

    /// <summary>
    /// An object of a type an assembly that can be unloaded defines: its method table has the Collectible flag and lies
    /// in that assembly's own loader heaps, apart from the domain's.
    /// </summary>
    public object Collectible = Collectibles.Create();

    public Holder()
    {
        Boxes = [Padded, Overlay, Packed, new Small(49), Nested.Body, Nested];
    }
}

/// <summary>Defines a type in an assembly the runtime can unload (RunAndCollect) and makes one object of it.</summary>
internal static class Collectibles
{
    public const string TypeName = "DumpMiner.Corpus.Scenarios.Layouts.CollectibleThing";

    public static object Create()
    {
        var assembly = AssemblyBuilder.DefineDynamicAssembly(new AssemblyName("DumpMiner.Corpus.Collectible"), AssemblyBuilderAccess.RunAndCollect);
        var module = assembly.DefineDynamicModule("DumpMiner.Corpus.Collectible");
        var type = module.DefineType(TypeName, TypeAttributes.Public | TypeAttributes.Sealed);
        type.DefineField("Value", typeof(int), FieldAttributes.Public);
        type.DefineDefaultConstructor(MethodAttributes.Public);
        return Activator.CreateInstance(type.CreateTypeInfo()!.AsType())!;
    }
}
