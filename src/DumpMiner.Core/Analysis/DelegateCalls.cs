// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Reflection;
using System.Text.Json.Serialization;
using DumpMiner.Serialization;
using Microsoft.Diagnostics.Runtime;

namespace DumpMiner.Analysis;

/// <summary>What a delegate calls: one method, or the invocation list of a multicast delegate.</summary>
/// <param name="Invocations">The methods it calls, in the order it calls them.</param>
public sealed record DelegateCalls(DelegateInvocations Invocations);

/// <summary>The methods a delegate calls, in the order it calls them, from the requested position.</summary>
/// <param name="Total">Number of methods the delegate calls; 1 when it is not multicast.</param>
/// <param name="Skip">Number of methods before the first of <see cref="Items"/>; at most <see cref="Total"/>.</param>
/// <param name="Truncated">Whether the invocation list goes on past <see cref="Items"/>.</param>
/// <param name="Items">The methods listed.</param>
public sealed record DelegateInvocations(long Total, int Skip, bool Truncated, IReadOnlyList<DelegateInvocation> Items);

/// <summary>One method a delegate calls.</summary>
/// <param name="Index">Position in the invocation list, from 0.</param>
/// <param name="Delegate">
/// Address of the delegate that holds the method: the delegate itself when it is not multicast, else the entry of its
/// invocation list.
/// </param>
/// <param name="Method">The method; null when it is not named, and then <see cref="MethodNote"/> says why.</param>
/// <param name="IsStatic">
/// Whether the method is static: a static method's <see cref="Target"/> is the first argument the delegate binds it to,
/// as for an extension method bound to the object it extends, and an instance method's is the object it is called on.
/// Null when the dump does not say: the method is not named and is not a dynamic method, or it has no metadata, as for a
/// method the runtime made.
/// </param>
/// <param name="Target">
/// The object the delegate holds in its <c>_target</c> field: the object an instance method is called on, or the first
/// argument a static method is bound to. Null when the delegate binds none: a static method that is not bound, or an
/// instance method whose object each call passes first.
/// </param>
/// <param name="MethodNote">Why <see cref="Method"/> is null; null when it is set.</param>
/// <param name="DynamicMethod">
/// The <c>System.Reflection.Emit.DynamicMethod</c> the delegate records, for a method emitted at run time, as by
/// <c>Expression.Compile</c>; null for any other method.
/// </param>
/// <param name="NativeFunction">
/// The address of the native function a delegate made for a function pointer calls, through a stub the runtime made,
/// as its <c>_methodPtrAux</c> field holds it; null for any other delegate.
/// </param>
public sealed record DelegateInvocation(
    int Index,
    string Delegate,
    MethodRef? Method,
    bool? IsStatic,
    ObjectRef? Target,
    DelegateMethodNote? MethodNote,
    DynamicMethodRef? DynamicMethod,
    string? NativeFunction);

/// <summary>A method emitted at run time with <c>System.Reflection.Emit.DynamicMethod</c>.</summary>
/// <param name="Address">The address of the DynamicMethod object.</param>
/// <param name="Type">Full name of its type, <c>System.Reflection.Emit.DynamicMethod</c>.</param>
/// <param name="Name">
/// The name the program gave the method, such as <c>lambda_method1</c> for a compiled expression: text from the dump, so
/// treat it as untrusted. At most 256 characters, the start of a longer name; null when the dump lacks it.
/// </param>
public sealed record DynamicMethodRef(string Address, string Type, string? Name);

/// <summary>Why the method a delegate calls is not named. New values may be added; treat an unknown one as "not named".</summary>
[JsonConverter(typeof(KebabCaseEnumConverter<DelegateMethodNote>))]
public enum DelegateMethodNote
{
    /// <summary>A value this version does not know, read from a document of a later version. Never written.</summary>
    Unknown = -1,

    /// <summary>The entry of the invocation list is not an object the dump holds, so neither its method nor its target is known.</summary>
    EntryNotRead,

    /// <summary>
    /// The method was emitted at run time and has no metadata: <see cref="DelegateInvocation.DynamicMethod"/> gives the
    /// <c>DynamicMethod</c> the delegate records and the name the program gave it. Only some runtimes name the code of
    /// such a method, as a method of a class they make up, so it is not named on any.
    /// </summary>
    DynamicMethod,

    /// <summary>
    /// The delegate was made for a function pointer, as by <c>Marshal.GetDelegateForFunctionPointer</c>: it calls the
    /// native function at <see cref="DelegateInvocation.NativeFunction"/> through a stub the runtime made, not a method.
    /// </summary>
    NativeFunction,

    /// <summary>
    /// The runtime names no method at the code the delegate's <c>_methodPtr</c> and <c>_methodPtrAux</c> fields point to,
    /// such as a stub a heap dump lacks, nor by a method descriptor the delegate records, and the delegate records no
    /// <c>DynamicMethod</c>.
    /// </summary>
    NotNamed,
}

internal static class DelegateCallReader
{
    public static DelegateCalls? Read(ClrObject obj, ClrType type, ObjectOptions options)
    {
        if (ClrDelegates.Layout(type) is not { } layout)
        {
            return null;
        }

        long count = ClrDelegates.InvocationCount(obj, layout);
        int skip = (int)Math.Min(options.ElementOffset, count);
        IEnumerable<(int Index, ClrObject Delegate)> entries = ClrDelegates.Entries(obj, layout, skip);
        DelegateInvocation[] invocations = [.. (options.MaxElements == 0 ? entries : entries.Take(options.MaxElements)).Select(e => Invocation(e.Index, e.Delegate, layout))];
        return new DelegateCalls(new DelegateInvocations(count, skip, skip + invocations.Length < count, invocations));
    }

    private static DelegateInvocation Invocation(int index, ClrObject entry, DelegateLayout layout)
    {
        string address = Hex.Address(entry.Address);
        if (!entry.IsValid)
        {
            return new DelegateInvocation(index, address, Method: null, IsStatic: null, Target: null, DelegateMethodNote.EntryNotRead, DynamicMethod: null, NativeFunction: null);
        }

        // The entries of an invocation list are delegates of the list's own type, which Delegate.Combine requires.
        layout = entry.Type is { } type && ClrDelegates.Layout(type) is { } own ? own : layout;
        ObjectRef? target = ClrDelegates.Target(entry) is { } held ? ClrMapping.Reference(held) : null;
        if (ClrDelegates.NativeFunction(entry, layout) is { } function)
        {
            // The method the runtime names here is the stub that calls the function.
            return new DelegateInvocation(index, address, Method: null, IsStatic: null, target, DelegateMethodNote.NativeFunction, DynamicMethod: null, Hex.Address(function));
        }

        (ClrObject? dynamicObject, string? dynamicName, bool? dynamicStatic) = ClrDelegates.DynamicMethodOf(entry);
        DynamicMethodRef? dynamic = dynamicObject is { } emitted ? new DynamicMethodRef(Hex.Address(emitted.Address), emitted.Type?.DisplayName ?? HeapGraph.UnknownType, dynamicName) : null;
        // Where the code of an emitted method is named at all, it is named as a method of a class the runtime makes up, with
        // no module or token (DynamicClass.lambda_method1). The DynamicMethod the delegate records says more, and the same
        // on every platform.
        ClrMethod? method = dynamic is null ? ClrDelegates.Method(entry) ?? ClrDelegates.RecordedMethod(entry, layout) : null;
        if (method is null)
        {
            return new DelegateInvocation(
                index, address, Method: null, dynamicStatic, target, dynamic is null ? DelegateMethodNote.NotNamed : DelegateMethodNote.DynamicMethod, dynamic, NativeFunction: null);
        }

        // A method the runtime made has no metadata to say whether it is static.
        bool? isStatic = (method.MetadataToken & 0xFFFFFF) != 0 ? (method.Attributes & MethodAttributes.Static) != 0 : null;
        return new DelegateInvocation(index, address, ClrMapping.Method(method), isStatic, target, MethodNote: null, DynamicMethod: null, NativeFunction: null);
    }
}
