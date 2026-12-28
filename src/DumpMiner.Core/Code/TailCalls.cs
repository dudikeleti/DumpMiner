// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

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
internal sealed class TailCalls(CodeReader code, ClrRuntime runtime, IReadOnlyList<CrashFrame> frames)
{
    // A search that comes to more methods than these gives up, and takes it that the method can be reached.
    private const int MaxMethods = 100;

    private readonly Dictionary<((ulong Module, int Token) From, (ulong Module, int Token) To), bool> _found = [];

    // The methods on the stack whose machine code never jumps to another method.
    private readonly Lazy<HashSet<(ulong, int)>> _staying = new(
        () => [.. frames.GroupBy(static f => Key(f.Method)).Where(static g => g.All(static f => f.Native is { MayJumpOut: false })).Select(static g => g.Key)], LazyThreadSafetyMode.None);

    // Those that the stack has twice in a row: they do call themselves.
    private readonly Lazy<HashSet<(ulong, int)>> _recursing = new(
        () => [.. frames.Zip(frames.Skip(1)).Where(static f => Key(f.First.Method) == Key(f.Second.Method)).Select(static f => Key(f.First.Method))], LazyThreadSafetyMode.None);

    /// <summary>Whether a method, or one that it ended with a call of, can have ended with a call that runs <paramref name="to"/>; also when that is not known.</summary>
    public bool MayReach(CodeMember from, ClrMethod to) => code.Method(from) is not { } body ? from.HasCode : MayReach(body, to);

    private bool MayReach(ILMethod from, ClrMethod to)
    {
        var key = (Key(from), Key(to));
        if (!_found.TryGetValue(key, out bool found))
        {
            _found[key] = found = Search(from, Key(to));
        }

        return found;
    }

    private bool Search(ILMethod from, (ulong, int) to)
    {
        HashSet<(ulong, int)> seen = [Key(from)];
        Stack<ILMethod> open = new([from]);
        while (open.TryPop(out ILMethod? method))
        {
            if (seen.Count > MaxMethods)
            {
                return true;
            }

            bool stays = _staying.Value.Contains(Key(method));
            foreach (ILOperation last in LastCalls(method))
            {
                if (stays)
                {
                    // It still can start again in place of a call of itself, with other arguments.
                    if (Key(method) == to && !_recursing.Value.Contains(to) && code.Member(method, (int)last.Operand) is { } itself
                        && itself.Name == method.Member.Name && itself.Parameters.Length == method.Member.Parameters.Length)
                    {
                        return true;
                    }

                    continue;
                }

                // What a method that the runtime suspends ends with can go on elsewhere.
                if (method.IsRuntimeAsync || last.Code == OpCodes.Calli || code.Member(method, (int)last.Operand) is not { } called
                    || (last.Code == OpCodes.Callvirt ? code.Overrides(called) : [called]) is not { } targets)
                {
                    return true;
                }

                foreach (CodeMember target in targets)
                {
                    if (target.Definition is not (var module, _, var handle) || Key(module, handle) == to)
                    {
                        return true;
                    }

                    if (code.Method(target) is not { } body)
                    {
                        if (target.HasCode)
                        {
                            return true;
                        }
                    }
                    else if (seen.Add(Key(body)))
                    {
                        open.Push(body);
                    }
                }
            }
        }

        return false;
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
            || (code.Defined(module, reader, handle) is { } member && (!IsFor(member) || !MayReach(member, method)));
    }

    // The methods that a delegate can run with the object as an argument, extensions, and those that interfaces have for all objects.
    private static IEnumerable<MethodDefinitionHandle> ByNoObject(MetadataReader reader) => reader.MethodDefinitions.Where(h => reader.GetMethodDefinition(h) is var method
        && ((method.Attributes & MethodAttributes.Static) != 0
            ? method.GetCustomAttributes().Any(a => AutoAccessor.IsNamed(reader, a, "System.Runtime.CompilerServices", "ExtensionAttribute"))
            : method.RelativeVirtualAddress != 0 && (reader.GetTypeDefinition(method.GetDeclaringType()).Attributes & TypeAttributes.Interface) != 0));

    // The calls that the compiler can put a jump in place of. The runtime does not let it do that in a method that is never to be
    // put into others, so that stack traces show it, unless the code asks for it.
    private static IEnumerable<ILOperation> LastCalls(ILMethod method) => Enumerable.Range(0, Math.Max(0, method.Operations.Count - 1))
        .Where(i => method.Operations[i + 1].Code == OpCodes.Ret && (method.Operations[i].Code == OpCodes.Call || method.Operations[i].Code == OpCodes.Callvirt || method.Operations[i].Code == OpCodes.Calli)
            && (method.Member.MayInline || (i > 0 && method.Operations[i - 1].Code == OpCodes.Tailcall)))
        .Select(i => method.Operations[i]);

    private static (ulong, int) Key(ILMethod method) => (method.Module.Address, method.Token);

    private static (ulong, int) Key(ClrMethod method) => (method.Type.Module.Address, method.MetadataToken);

    private static (ulong, int) Key(ClrModule module, EntityHandle handle) => (module.Address, MetadataTokens.GetToken(handle));
}
