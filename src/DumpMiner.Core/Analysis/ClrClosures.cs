// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using Microsoft.Diagnostics.Runtime;

namespace DumpMiner.Analysis;

/// <summary>Reads the objects the C# compiler makes for lambdas that capture variables.</summary>
internal static class ClrClosures
{
    /// <summary>The field in which a lambda's class keeps the object whose method the lambda is in.</summary>
    public const string This = "<>4__this";

    // The class of such a lambda; its fields hold what the lambda captured.
    private const string ClosureClass = "+<>c__DisplayClass";

    // That of the lambdas that capture nothing; those of a generic method have one of their own, <>c__3<T>.
    private const string SharedClass = "+<>c", SharedClassOfMethod = "+<>c__";

    /// <summary>Whether the type is the class of a lambda that captures variables, one object of which is made each time the lambda is.</summary>
    public static bool IsClosure(ClrType type) => MetadataNames.MissingFileOf(type) is null
        ? type.DisplayName is { } name && name.IndexOf(ClosureClass, StringComparison.Ordinal) is >= 0 and var at && !name.AsSpan(at + ClosureClass.Length).TrimStart("0123456789_").StartsWith('+')
        : MetadataNames.LambdaClassOf(type) == LambdaClass.Capturing;

    /// <summary>
    /// Whether an object that a lambda or a frame of one refers to is such a class too, one with the variables of a block around
    /// the lambda's. No method runs on those, so without its name a private class for values looks the same.
    /// </summary>
    public static bool HoldsVariables(ClrType type) => IsClosure(type) || (MetadataNames.MissingFileOf(type) is not null && MetadataNames.LambdaClassOf(type) == LambdaClass.Variables);

    /// <summary>Whether the type is the class of the lambdas that capture nothing, whose one object they all share.</summary>
    public static bool IsShared(ClrType type) => MetadataNames.MissingFileOf(type) is null
        ? type.DisplayName is { } name && (name.EndsWith(SharedClass, StringComparison.Ordinal)
            || (name.IndexOf(SharedClassOfMethod, StringComparison.Ordinal) is >= 0 and var at && at + SharedClassOfMethod.Length < name.Length && char.IsAsciiDigit(name[at + SharedClassOfMethod.Length])))
        : MetadataNames.LambdaClassOf(type) == LambdaClass.Shared;

    /// <summary>Whether the compiler made the type of a method that has no name: for lambdas, or for the calls of an async method.</summary>
    public static bool IsMadeForUnnamed(ClrMethod method) => MetadataNames.MissingFileOf(method) is not null
        && (MetadataNames.LambdaClassOf(method.Type) is LambdaClass.Capturing or LambdaClass.Shared || IsStateMachine(method.Type));

    /// <summary>Whether objects of a type run an async method or an async iterator.</summary>
    public static bool IsStateMachine(ClrType type) => MetadataNames.Implements(type, "System.Runtime.CompilerServices.IAsyncStateMachine");
}
