// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Buffers.Binary;
using System.Reflection;
using System.Reflection.Emit;
using System.Text.RegularExpressions;

namespace DumpMiner.CrashContract;

/// <summary>
/// Finds the properties that only read a field. An analysis that cannot read a property's code can say no more than that
/// the property returned the null, which is true of the field too.
/// </summary>
/// <param name="program">The programs, whose properties are searched for one that reads a field of theirs.</param>
public sealed partial class FieldGetters(Assembly program)
{
    private const BindingFlags Declared = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.Instance | BindingFlags.DeclaredOnly;

    private readonly ILookup<FieldInfo, string> _ofProgram = Of(program.GetTypes());

    /// <summary>
    /// The getters, as <c>Namespace.Type.get_Name</c>, that only read the field a label names, and what they override or
    /// implement.
    /// </summary>
    /// <param name="field">The field, or a property that only reads it, as <c>Namespace.Type.Name</c>.</param>
    public IReadOnlyList<string> Of(string field)
    {
        int dot = field.LastIndexOf('.');
        string typeName = TypeArguments().Replace(field[..dot], static m => $"`{m.Value.Count(static c => c == ',') + 1}");
        string name = field[(dot + 1)..];
        if ((program.GetType(typeName) ?? typeof(object).Assembly.GetType(typeName)) is not { } type)
        {
            return [];
        }

        FieldInfo? read = type.GetField(name, Declared) ?? type.GetField($"<{name}>k__BackingField", Declared) ?? type.GetField($"<{name}>P", Declared)
            ?? (type.GetProperty(name, Declared)?.GetMethod is { } getter ? Read(getter) : null);
        return read is null ? [] : [.. type.Assembly == program ? _ofProgram[read] : Of([type])[read]];
    }

    /// <summary>A method, the ones it overrides, and those of the interfaces that it implements: code can call it as any of them.</summary>
    public static IEnumerable<MethodInfo> CalledAs(MethodInfo method)
    {
        yield return method;
        for (Type? type = method.IsVirtual ? method.DeclaringType!.BaseType : null; type is not null; type = type.BaseType)
        {
            if (type.GetMethods(Declared).FirstOrDefault(m => m.GetBaseDefinition() == method.GetBaseDefinition()) is { } overridden)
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

    private static ILookup<FieldInfo, string> Of(IEnumerable<Type> types) =>
        (from type in types
         from property in type.GetProperties(Declared)
         let getter = property.GetMethod
         where getter is not null
         let read = Read(getter)
         where read is not null
         from called in CalledAs(getter)
         select (Field: read, Name: $"{Name(called.DeclaringType!)}.{called.Name}")).ToLookup(static r => r.Field, static r => r.Name);

    // The field whose value a getter returns, when it does nothing else, or returns what such a getter of its type does.
    private static FieldInfo? Read(MethodInfo getter)
    {
        byte[] il = getter.GetMethodBody()?.GetILAsByteArray() ?? [];
        MemberInfo? read = null;
        for (int i = 0; i < il.Length;)
        {
            byte code = il[i++];
            if (code == OpCodes.Ldfld.Value || code == OpCodes.Ldsfld.Value || code == OpCodes.Call.Value || code == OpCodes.Callvirt.Value)
            {
                if (read is not null)
                {
                    return null;
                }

                read = getter.Module.ResolveMember(BinaryPrimitives.ReadInt32LittleEndian(il.AsSpan(i)), getter.DeclaringType!.GetGenericArguments(), null);
                i += sizeof(int);
            }
            else if (code == OpCodes.Br_S.Value)
            {
                i++;
            }
            else if (code != OpCodes.Nop.Value && code != OpCodes.Ldarg_0.Value && code != OpCodes.Stloc_0.Value && code != OpCodes.Ldloc_0.Value && code != OpCodes.Ret.Value)
            {
                return null;
            }
        }

        // Of an instantiation of a generic type, the field of its definition.
        return read switch
        {
            FieldInfo field => (FieldInfo?)field.Module.ResolveField(field.MetadataToken),
            MethodInfo { IsSpecialName: true } other when other.GetParameters().Length == 0 && other.Name.StartsWith("get_", StringComparison.Ordinal) =>
                Read((MethodInfo)other.Module.ResolveMethod(other.MetadataToken)!),
            _ => null,
        };
    }

    // The name of a type as an analysis report writes it: List<T>+Enumerator.
    private static string Name(Type type)
    {
        string name = type.Name.Split('`')[0];
        string[] parameters = [.. type.GetGenericArguments().Skip(type.DeclaringType?.GetGenericArguments().Length ?? 0).Select(static p => p.Name)];
        return $"{(type.DeclaringType is { } outer ? Name(outer) + "+" : type.Namespace + ".")}{name}{(parameters.Length == 0 ? "" : $"<{string.Join(", ", parameters)}>")}";
    }

    [GeneratedRegex("<[^<>]*>")]
    private static partial Regex TypeArguments();
}
