// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Text.Json.Serialization;

namespace DumpMiner.Reproduce;

/// <summary>
/// What a rerun needs from a dump: the exception, its frames with the arguments the dump holds, and the objects and
/// static fields those reach. Written by the reading process, read by the rerun process; not a published format.
/// </summary>
internal sealed record FrameState
{
    /// <summary>The exception's class, as the runtime names it.</summary>
    public required string ExceptionType { get; init; }

    /// <summary>The message the exception stores (<c>_message</c>), without what its <c>Message</c> adds; null when it stores none.</summary>
    public string? ExceptionMessage { get; init; }

    /// <summary>The version of the runtime the dumped process ran; null when it is not known.</summary>
    public string? DumpRuntime { get; init; }

    /// <summary>The frames of the exception's stack trace, innermost first.</summary>
    public required IReadOnlyList<StateFrame> Frames { get; init; }

    /// <summary>The objects the arguments and static fields reach, by address in hexadecimal.</summary>
    public required IReadOnlyDictionary<string, StateObject> Objects { get; init; }

    /// <summary>The static fields of the program's own classes that hold a value.</summary>
    public required IReadOnlyList<StateStatic> Statics { get; init; }

    /// <summary>The program's assemblies, to load in this order of preference.</summary>
    public required IReadOnlyList<StateAssembly> Assemblies { get; init; }

    /// <summary>The program's assemblies the dumped process had loaded but whose build neither this machine nor the dump holds; never loaded from another build.</summary>
    public IReadOnlyList<string> Missing { get; init; } = [];
}

/// <summary>A frame of the exception's stack trace.</summary>
internal sealed record StateFrame
{
    /// <summary>The class that declares the method, as the runtime names it.</summary>
    public required string Type { get; init; }

    /// <summary>The method's name.</summary>
    public required string Method { get; init; }

    /// <summary>File name of the method's module.</summary>
    public string? Module { get; init; }

    /// <summary>The method's metadata token.</summary>
    public int Token { get; init; }

    /// <summary>Whether the method is static.</summary>
    public bool IsStatic { get; init; }

    /// <summary>Whether the method is the program's own: its module is not part of a shared framework.</summary>
    public bool IsProgram { get; init; }

    /// <summary>The IL offset the frame stands at; null when it is not known.</summary>
    public int? IlOffset { get; init; }

    /// <summary>Whether the frame's code is unoptimized, so that its IL offset is the one a rerun stops at.</summary>
    public bool Unoptimized { get; init; }

    /// <summary>The arguments, <c>this</c> first; null when the frame is not on the thread's stack, or the dump cannot say.</summary>
    public IReadOnlyList<StateArgument>? Arguments { get; init; }
}

/// <summary>An argument of a frame.</summary>
/// <param name="Name">The parameter's name, or <c>this</c>.</param>
/// <param name="Available">Whether the dump holds the value.</param>
/// <param name="Value">The value; null for a null reference, or when it is not available.</param>
/// <param name="Candidates">
/// Where the value is not available: addresses of objects of the parameter's class that may be it, found on the thread's
/// stack near the frame or, where the heap has few objects of the class, on the heap.
/// </param>
internal sealed record StateArgument(string Name, bool Available, StateValue? Value, IReadOnlyList<string>? Candidates = null);

/// <summary>A value: a reference to an object, a struct with its fields, or a primitive's bits. Null stands for a null reference.</summary>
internal sealed record StateValue
{
    /// <summary>The address of the object referenced, in hexadecimal.</summary>
    public string? Ref { get; init; }

    /// <summary>The struct's type, as the runtime names it.</summary>
    public string? Struct { get; init; }

    /// <summary>The struct's fields.</summary>
    public IReadOnlyDictionary<string, StateValue?>? Fields { get; init; }

    /// <summary>A primitive's bits, little-endian, zero-extended; its type says how to read them.</summary>
    public ulong Bits { get; init; }

    /// <summary>Why the value could not be read.</summary>
    public string? Unreadable { get; init; }

    public static StateValue? Reference(ulong address) => address == 0 ? null : new() { Ref = Hex(address) };

    public static string Hex(ulong address) => $"0x{address:x}";
}

/// <summary>An object of the heap.</summary>
internal sealed record StateObject
{
    /// <summary>The object's class, as the runtime names it.</summary>
    public required string Type { get; init; }

    /// <summary>A string's text.</summary>
    public string? Text { get; init; }

    /// <summary>For a <c>System.RuntimeType</c>, the class it stands for.</summary>
    public string? TypeOf { get; init; }

    /// <summary>An array's length.</summary>
    public int? Length { get; init; }

    /// <summary>An array's elements.</summary>
    public IReadOnlyList<StateValue?>? Elements { get; init; }

    /// <summary>The method a delegate calls.</summary>
    public StateMethod? Calls { get; init; }

    /// <summary>The object's fields; a field a base class declares too is keyed <c>Class::field</c>.</summary>
    public IReadOnlyDictionary<string, StateValue?>? Fields { get; init; }

    /// <summary>Why the object is not rebuilt.</summary>
    public string? Unsupported { get; init; }
}

/// <summary>A method a delegate calls.</summary>
internal sealed record StateMethod(string Type, string Name, int Token, bool IsStatic);

/// <summary>A static field and its value.</summary>
internal sealed record StateStatic(string Type, string Field, StateValue? Value);

/// <summary>An assembly of the program, and the file to load it from.</summary>
internal sealed record StateAssembly(string Name, string Path);

[JsonSourceGenerationOptions(
    PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    WriteIndented = false)]
[JsonSerializable(typeof(FrameState))]
[JsonSerializable(typeof(RerunAttempt))]
internal sealed partial class ReproduceJsonContext : JsonSerializerContext;
