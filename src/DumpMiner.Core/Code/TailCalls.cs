// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Globalization;
using System.Reflection;
using System.Reflection.Emit;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using DumpMiner.Analysis;
using Microsoft.Diagnostics.Runtime;

namespace DumpMiner.Code;

/// <summary>
/// Tells which methods can have run and left the stack before the one that is on it. Optimized code that ends with a call
/// jumps to the called method, which then seems to be called by the frame below, though that passed what it did to another
/// method, or to another run of the same one.
/// </summary>
internal sealed class TailCalls(CodeReader code, ClrRuntime runtime, IReadOnlyList<CrashFrame> frames, Func<ILMethod, ILFlow?> flowOf)
{
    // A search that comes to more methods than these gives up, and takes it that the method can be reached.
    private const int MaxMethods = 100;
    private const int MaxDepth = 4;

    // As many as the bits of a number: those after them count as something else.
    private const int MaxArguments = 64;

    private readonly Dictionary<((ulong Module, int Token) From, (ulong Module, int Token) To, int? Argument), bool> _found = [];

    // The methods on the stack whose machine code never jumps to another method.
    private readonly Lazy<HashSet<(ulong, int)>> _staying = new(
        () => [.. frames.GroupBy(static f => Key(f.Method)).Where(static g => g.All(static f => f.Native is { MayJumpOut: false })).Select(static g => g.Key)], LazyThreadSafetyMode.None);

    // Those that the stack has twice in a row: they do call themselves.
    private readonly Lazy<HashSet<(ulong, int)>> _recursing = new(
        () => [.. frames.Zip(frames.Skip(1)).Where(static f => Key(f.First.Method) == Key(f.Second.Method)).Select(static f => Key(f.First.Method))], LazyThreadSafetyMode.None);

    /// <summary>
    /// Whether a method, or one that it ended with a call of, can have ended with a call that runs <paramref name="to"/> with
    /// something else as one of the arguments than it got as that itself; also when that is not known.
    /// </summary>
    /// <param name="from">The method that ran first.</param>
    /// <param name="to">The method that may have run after it.</param>
    /// <param name="argument">The argument, counting <c>this</c>; null for any call that runs the method.</param>
    public bool MayReach(CodeMember from, ClrMethod to, int? argument) => code.Method(from) is not { } body ? from.HasCode : MayReach(body, to, argument);

    private bool MayReach(ILMethod from, ClrMethod to, int? argument)
    {
        var key = (Key(from), Key(to), argument);
        if (!_found.TryGetValue(key, out bool found))
        {
            _found[key] = found = Search(from, Key(to), argument);
        }

        return found;
    }

    private bool Search(ILMethod from, (ulong, int) to, int? argument)
    {
        // A method with which of its arguments are what the first one got.
        HashSet<((ulong, int), ulong)> seen = [];
        Stack<(ILMethod Method, ulong Same)> open = new();
        Add(from, argument is { } index && index < MaxArguments ? 1UL << index : 0);
        while (open.TryPop(out var at))
        {
            if (seen.Count > MaxMethods)
            {
                return true;
            }

            (ILMethod method, ulong same) = at;
            bool stays = _staying.Value.Contains(Key(method));
            foreach (int last in LastCalls(method))
            {
                ILOperation operation = method.Operations[last];
                CodeMember? called = operation.Code == OpCodes.Calli ? null : code.Member(method, (int)operation.Operand);
                if (stays)
                {
                    // It still can start again in place of a call of itself, with other arguments.
                    if (called is not null && IsItself(method, called) && !_recursing.Value.Contains(Key(method)))
                    {
                        if (Key(method) == to && !IsSame(method, last, same))
                        {
                            return true;
                        }

                        Add(method, Passed(method, last, same));
                    }

                    continue;
                }

                // What a method that the runtime suspends ends with can go on elsewhere.
                if (method.IsRuntimeAsync || called is null || (operation.Code == OpCodes.Callvirt ? code.Overrides(called) : [called]) is not { } targets)
                {
                    return true;
                }

                foreach (CodeMember target in targets)
                {
                    if (target.Definition is not (var module, _, var handle) || (Key(module, handle) == to && !IsSame(method, last, same)))
                    {
                        return true;
                    }

                    if (code.Method(target) is { } body)
                    {
                        Add(body, Passed(method, last, same));
                    }
                    else if (target.HasCode)
                    {
                        return true;
                    }
                }
            }
        }

        return false;

        void Add(ILMethod method, ulong same)
        {
            if (seen.Add((Key(method), same)))
            {
                open.Push((method, same));
            }
        }

        bool IsSame(ILMethod method, int call, ulong same) => argument is { } index && index < MaxArguments && (Passed(method, call, same) & (1UL << index)) != 0;
    }

    /// <summary>
    /// Whether a call by machine code can lead to the stub by which the runtime finds the method of an interface for an object,
    /// with no frame in between: the call itself, or one that the method called may have ended with.
    /// </summary>
    /// <param name="runtime">The runtime in the dump.</param>
    /// <param name="code">Reads the methods.</param>
    /// <param name="native">The machine code that has the call.</param>
    /// <param name="call">The position of the call there.</param>
    public static bool MayEndInStub(ClrRuntime runtime, CodeReader code, NativeCode native, int call)
    {
        CallTarget? target = native.Target(call);
        return target?.Method is { MethodDesc: { } descriptor }
            ? runtime.GetMethodByHandle(ulong.Parse(descriptor.AsSpan(2), NumberStyles.HexNumber, CultureInfo.InvariantCulture)) is not { } called || code.Method(called) is not { } body || MayEnd(body, 0)
            : target?.Helper is null;

        bool MayEnd(ILMethod at, int depth) => LastCalls(at).Any(i => depth == MaxDepth || at.Operations[i] is not { Code: { } operation, Operand: var member } || operation == OpCodes.Calli
            || code.Member(at, (int)member) is not { } next || (operation == OpCodes.Callvirt && next.IsVirtual)
            || (code.Method(next) is { } body ? Key(body) != Key(at) && MayEnd(body, depth + 1) : next.HasCode));
    }

    // Whether a call in a method can run the method itself: an override of what the call names has that one's name.
    private static bool IsItself(ILMethod method, CodeMember called) => called.Name == method.Member.Name && called.Parameters.Length == method.Member.Parameters.Length
        && (called.IsVirtual || called.Definition is not (var module, _, var handle) || Key(module, handle) == Key(method));

    // Which arguments of a call are what the method got as those that are given; none where the code does not tell.
    private ulong Passed(ILMethod method, int call, ulong same)
    {
        if (same == 0 || flowOf(method) is not { } flow || flow.CallAt(call) is not { } made)
        {
            return 0;
        }

        ulong passed = 0;
        for (int i = 0; i < Math.Min(made.Arguments.Length, MaxArguments); i++)
        {
            if (made.Arguments[i] is ILArgument { Index: < MaxArguments and var index } given && (same & (1UL << index)) != 0 && flow.Values(given, Math.Max(given.At, 0)) is [null])
            {
                passed |= 1UL << i;
            }
        }

        return passed;
    }

    /// <summary>
    /// Whether a delegate that keeps an object, and whose method the runtime does not name, can only have run a method of the
    /// object by calling it: no other method that the delegate can stand for may have ended with a call that runs that one.
    /// </summary>
    /// <param name="target">The type of the object.</param>
    /// <param name="invoke">The method of the delegate's type that calls what the delegate stands for.</param>
    /// <param name="method">The method.</param>
    public bool RunsOnly(ClrType target, CodeMember invoke, ClrMethod method)
    {
        return Types().Any(t => t.Module.Address == method.Type.Module.Address && t.MetadataToken == method.Type.MetadataToken)
            && code.Method(method) is { Member.IsStatic: false } own && IsFor(own.Member)
            && Types().All(t => code.Reader(t.Module) is { } reader && TokenLookup.Has(reader, t.MetadataToken)
                && reader.GetTypeDefinition((TypeDefinitionHandle)MetadataTokens.EntityHandle(t.MetadataToken)).GetMethods().All(m => IsHarmless(t.Module, reader, m)))
            && runtime.EnumerateModules().Where(CodeReader.IsOfProgram).All(m => code.Reader(m) is { } reader && ByNoObject(reader).All(h => IsHarmless(m, reader, h)));

        // What every object has of System.Object runs none of the program's methods but by overriding it.
        IEnumerable<ClrType> Types()
        {
            for (ClrType? type = target; type?.BaseType is { } above; type = above)
            {
                yield return type;
            }
        }

        bool IsFor(CodeMember member) => member.Parameters.Length == invoke.Parameters.Length + (member.IsStatic ? 1 : 0) && member.ReturnsNothing == invoke.ReturnsNothing;

        bool IsHarmless(ClrModule module, MetadataReader reader, MethodDefinitionHandle handle) => Key(module, handle) == Key(method)
            || (code.Defined(module, reader, handle) is { } member && (!IsFor(member) || !MayReach(member, method, argument: null)));
    }

    // The methods that a delegate can run with the object as an argument, extensions, and those that interfaces have for all objects.
    private static IEnumerable<MethodDefinitionHandle> ByNoObject(MetadataReader reader) => reader.MethodDefinitions.Where(h => reader.GetMethodDefinition(h) is var method
        && ((method.Attributes & MethodAttributes.Static) != 0
            ? method.GetCustomAttributes().Any(a => AutoAccessor.IsNamed(reader, a, "System.Runtime.CompilerServices", "ExtensionAttribute"))
            : method.RelativeVirtualAddress != 0 && (reader.GetTypeDefinition(method.GetDeclaringType()).Attributes & TypeAttributes.Interface) != 0));

    /// <summary>
    /// The calls that the compiler can put a jump in place of. The runtime does not let it do that in a method that is never to
    /// be put into others, so that stack traces show it, unless the code asks for it.
    /// </summary>
    public static IEnumerable<int> LastCalls(ILMethod method) => Enumerable.Range(0, Math.Max(0, method.Operations.Count - 1))
        .Where(i => method.Operations[i + 1].Code == OpCodes.Ret && (method.Operations[i].Code == OpCodes.Call || method.Operations[i].Code == OpCodes.Callvirt || method.Operations[i].Code == OpCodes.Calli)
            && (method.Member.MayInline || (i > 0 && method.Operations[i - 1].Code == OpCodes.Tailcall)));

    private static (ulong, int) Key(ILMethod method) => (method.Module.Address, method.Token);

    private static (ulong, int) Key(ClrMethod method) => (method.Type.Module.Address, method.MetadataToken);

    private static (ulong, int) Key(ClrModule module, EntityHandle handle) => (module.Address, MetadataTokens.GetToken(handle));
}
