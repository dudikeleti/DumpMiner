// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Buffers.Binary;
using System.Reflection;
using System.Reflection.Emit;
using DumpMiner.CrashContract;

namespace DumpMiner.CrashPrograms.Tests;

/// <summary>
/// Reads the code of the crash programs through reflection, without DumpMiner, for the methods that read, set or make what
/// a label names. A lambda, a local function, an iterator and an async method count as the method they are written in.
/// </summary>
internal sealed class MemberCode
{
    private const BindingFlags Declared = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.Instance | BindingFlags.DeclaredOnly;

    private static readonly Dictionary<short, OpCode> OpCodesByValue = typeof(OpCodes).GetFields(BindingFlags.Public | BindingFlags.Static)
        .Select(static f => (OpCode)f.GetValue(null)!).ToDictionary(static c => c.Value);

    private static ReadOnlySpan<byte> InitObj => [0xFE, 0x15];

    private MemberCode(IEnumerable<string> uses, IEnumerable<string> sets, IEnumerable<string> makes)
    {
        Uses = [.. uses.Distinct().Order(StringComparer.Ordinal)];
        Sets = [.. sets.Distinct().Order(StringComparer.Ordinal)];
        Makes = [.. makes.Distinct().Order(StringComparer.Ordinal)];
    }

    /// <summary>The methods that read the field, itself or through its property; or that call the method.</summary>
    public IReadOnlyList<string> Uses { get; }

    /// <summary>The methods that write the field, itself or through its property or event, or take its address.</summary>
    public IReadOnlyList<string> Sets { get; }

    /// <summary>The methods that make an object of the class that declares the field, or of one derived from it.</summary>
    public IReadOnlyList<string> Makes { get; }

    public static MemberCode Of(UsageProgram program)
    {
        ValueSource key = program.Label.Sources.Single(static s => s.Key);
        Type[] types = [.. program.GetType().Assembly.GetTypes().Where(t => t.Namespace == program.GetType().Namespace && !IsPartOf(t, program.GetType()))];
        string typeName = SourceMethod.WithoutTypeArguments(key.Name[..key.Name.LastIndexOf('.')]);
        string name = key.Name[(key.Name.LastIndexOf('.') + 1)..];
        Type declaring = types.Single(t => SourceMethod.WithoutTypeArguments(t.FullName!) == typeName);
        List<(MethodBase Method, OpCode Code, MemberInfo Member)> all = [.. types.SelectMany(static t => (MethodBase[])[.. t.GetMethods(Declared), .. t.GetConstructors(Declared)]).SelectMany(Members)];

        if (key.Kind == SourceKind.Return)
        {
            HashSet<MemberInfo> called = [.. types.Where(t => declaring.IsAssignableFrom(t) || t.IsAssignableFrom(declaring)).SelectMany(t => t.GetMember(name, MemberTypes.Method, Declared))];
            return new MemberCode(all.Where(a => called.Contains(a.Member)).Select(static a => Name(a.Method)), [], []);
        }

        FieldInfo field = declaring.GetField(name, Declared) ?? declaring.GetField($"<{name}>k__BackingField", Declared) ?? FieldOf(declaring.GetProperty(name, Declared)!);
        HashSet<MemberInfo> getter = Accessor("get_", OpCodes.Ldfld, OpCodes.Ldsfld);
        HashSet<MemberInfo> setter = Accessor("set_", OpCodes.Stfld, OpCodes.Stsfld);
        (MethodBase Method, OpCode Code, MemberInfo Member)[] places = [.. all.Where(a => !getter.Contains(a.Method) && !setter.Contains(a.Method))];
        return new MemberCode(
            Methods(a => a.Member == field ? a.Code == OpCodes.Ldfld || a.Code == OpCodes.Ldsfld || IsReadThroughAddress(a) : getter.Contains(a.Member)),
            Methods(a => a.Member == field ? a.Code != OpCodes.Ldfld && a.Code != OpCodes.Ldsfld && !IsReadThroughAddress(a) : setter.Contains(a.Member)),
            field.IsStatic || declaring.IsValueType ? [] : Methods(a => a.Code == OpCodes.Newobj && Definition(a.Member.DeclaringType!) is var made && IsOrDerives(made, declaring)));

        IEnumerable<string> Methods(Func<(MethodBase Method, OpCode Code, MemberInfo Member), bool> which) => places.Where(which).Select(static p => Name(p.Method));

        // The accessor that does nothing but read or write the field, so that its calls are what counts, and what it implements.
        HashSet<MemberInfo> Accessor(string prefix, params OpCode[] codes) => [.. all.Where(a => a.Member == field && a.Method.Name.StartsWith(prefix, StringComparison.Ordinal) && codes.Contains(a.Code)
            && ((MethodInfo)a.Method).ReturnType is var returned && (returned == field.FieldType || returned == typeof(void)) && a.Method.GetMethodBody()!.GetILAsByteArray()!.Length <= 12 && Members(a.Method).Count() == 1).SelectMany(static a => Implemented((MethodInfo)a.Method))];
    }

    /// <summary>A method, the ones it overrides, and those of the interfaces that it implements: code can call it as any of them.</summary>
    private static IEnumerable<MemberInfo> Implemented(MethodInfo method)
    {
        yield return method;
        for (Type? type = method.IsVirtual ? method.DeclaringType!.BaseType : null; type is not null; type = type.BaseType)
        {
            if (type.GetMethods(Declared).FirstOrDefault(m => m != method && m.GetBaseDefinition() == method.GetBaseDefinition()) is { } overridden)
            {
                yield return overridden;
            }
        }

        foreach (InterfaceMapping map in method.DeclaringType!.IsValueType || method.IsStatic ? [] : method.DeclaringType.GetInterfaces().Select(method.DeclaringType.GetInterfaceMap))
        {
            if (Array.IndexOf(map.TargetMethods, method) is >= 0 and var at)
            {
                yield return map.InterfaceMethods[at];
            }
        }
    }

    // Reading a field of a struct in place, or calling a method on it, takes the address of the struct first.
    private static bool IsReadThroughAddress((MethodBase Method, OpCode Code, MemberInfo Member) place) =>
        place.Member is FieldInfo { FieldType: var type } && type.IsValueType && place.Code != OpCodes.Stfld && place.Code != OpCodes.Stsfld;

    private static bool IsPartOf(Type type, Type outer) => type == outer || (type.DeclaringType is { } parent && IsPartOf(parent, outer));

    private static bool IsOrDerives(Type type, Type from)
    {
        for (Type? t = type; t is not null; t = t.BaseType is { } b ? Definition(b) : null)
        {
            if (t == from)
            {
                return true;
            }
        }

        return false;
    }

    private static Type Definition(Type type) => type.IsGenericType ? type.GetGenericTypeDefinition() : type;

    private static FieldInfo FieldOf(PropertyInfo property) => (FieldInfo)Members(property.GetMethod!).Single().Member;

    private static string Name(MethodBase method) => SourceMethod.Of(method.DeclaringType!.FullName!, method.Name);

    /// <summary>Each instruction of a method that names a field or a method, with the definition of what it names.</summary>
    /// <remarks>Taking a field's address only to clear the field is a write to it.</remarks>
    private static IEnumerable<(MethodBase Method, OpCode Code, MemberInfo Member)> Members(MethodBase method)
    {
        byte[] il = method.GetMethodBody()?.GetILAsByteArray() ?? [];
        for (int at = 0; at < il.Length;)
        {
            short value = il[at] == 0xFE ? (short)(0xFE00 | il[at + 1]) : il[at];
            OpCode code = OpCodesByValue[value];
            at += code.Size;
            if (code.OperandType == OperandType.InlineField && il.AsSpan(at + 4).StartsWith(InitObj))
            {
                code = code == OpCodes.Ldsflda ? OpCodes.Stsfld : OpCodes.Stfld;
            }

            if (code.OperandType is OperandType.InlineField or OperandType.InlineMethod or OperandType.InlineTok
                && method.Module.ResolveMember(BinaryPrimitives.ReadInt32LittleEndian(il.AsSpan(at)), Arguments(method.DeclaringType), method is MethodInfo ? method.GetGenericArguments() : null) is { } member
                && member is FieldInfo or MethodBase && member.Module.Assembly == method.Module.Assembly)
            {
                yield return (method, code, member.Module.ResolveMember(member.MetadataToken)!);
            }

            at += code.OperandType switch
            {
                OperandType.InlineNone => 0,
                OperandType.ShortInlineBrTarget or OperandType.ShortInlineI or OperandType.ShortInlineVar => 1,
                OperandType.InlineVar => 2,
                OperandType.InlineI8 or OperandType.InlineR => 8,
                OperandType.InlineSwitch => 4 + (4 * BinaryPrimitives.ReadInt32LittleEndian(il.AsSpan(at))),
                _ => 4,
            };
        }
    }

    private static Type[]? Arguments(Type? type) => type?.GetGenericArguments();
}
