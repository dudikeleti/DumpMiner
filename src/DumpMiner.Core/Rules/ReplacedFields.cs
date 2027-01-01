// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Reflection.Emit;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using DumpMiner.Analysis;
using DumpMiner.Code;
using DumpMiner.Dumps;
using Microsoft.Diagnostics.Runtime;

namespace DumpMiner.Rules;

/// <summary>
/// Tells from the program's IL whether a field gets another object after the first one, as one of two generations of a
/// cache does: a collection in such a field does not hold everything that was ever added.
/// </summary>
internal sealed class ReplacedFields(DumpSession session, ClrRuntime runtime)
{
    private readonly CodeReader _code = new(session, runtime);

    /// <summary>
    /// A method that puts another object in a field, as a method subject names it; null when none does. A constructor or a
    /// method that it calls, a property's setter, and code that fills the field only when it is null give it its first object.
    /// </summary>
    /// <param name="declaring">The type with the field.</param>
    /// <param name="field">The field.</param>
    /// <param name="missing">The type's file, when no method was found and neither the dump nor this machine has all code of the type; null otherwise.</param>
    public string? ReplacedBy(ClrType declaring, string field, out string? missing)
    {
        try
        {
            return Replacing(declaring, field, out missing);
        }
        catch (Exception ex) when (DumpOrigin.IsDamage(ex))
        {
            // The dump has damaged metadata of the code.
            missing = CodeTarget.FileName(declaring.Module);
            return null;
        }
    }

    private string? Replacing(ClrType declaring, string field, out string? missing)
    {
        missing = null;
        MetadataReader? reader = _code.Reader(declaring.Module);
        MethodDefinitionHandle[]? defined = reader is not null && TokenLookup.Has(reader, declaring.MetadataToken)
            ? [.. MethodsOf(reader, (TypeDefinitionHandle)MetadataTokens.EntityHandle(declaring.MetadataToken))]
            : null;
        ILMethod[] methods = [.. (defined ?? []).Select(m => _code.Method(declaring.Module, reader!, m)).OfType<ILMethod>()];

        HashSet<int> starting = [];
        foreach (ILMethod constructor in methods.Where(static m => m.Member.Name is ".ctor" or ".cctor"))
        {
            starting.Add(constructor.Token);
            if (ILFlow.Of(_code, constructor) is { } flow)
            {
                starting.UnionWith(Enumerable.Range(0, constructor.Operations.Count).Select(flow.CallAt).OfType<ILCall>().Select(c => _code.Method(c.Method)?.Token ?? 0));
            }
        }

        foreach (ILMethod method in methods)
        {
            if (!starting.Contains(method.Token) && !method.Member.Name.StartsWith("set_", StringComparison.Ordinal) && Replaces(method, field))
            {
                return Subject.Method($"{ClrTasks.WithoutTypeArguments(method.Member.Type)}.{method.Member.Name}").Id;
            }
        }

        bool isLacking = defined is null || defined.Any(m => _code.Lacks(declaring.Module, reader!, m));
        missing = isLacking && CodeReader.IsOfProgram(declaring.Module) ? CodeTarget.FileName(declaring.Module) : null;
        return null;
    }

    // The methods of a type and of those that the compiler made for its lambdas and async methods.
    private static IEnumerable<MethodDefinitionHandle> MethodsOf(MetadataReader reader, TypeDefinitionHandle type)
    {
        TypeDefinition definition = reader.GetTypeDefinition(type);
        return definition.GetMethods().Concat(definition.GetNestedTypes()
            .Where(n => reader.StringComparer.StartsWith(reader.GetTypeDefinition(n).Name, "<")).SelectMany(n => MethodsOf(reader, n)));
    }

    private bool Replaces(ILMethod method, string field)
    {
        int[] uses =
        [
            .. Enumerable.Range(0, method.Operations.Count).Where(i => method.Operations[i] is { Code.OperandType: OperandType.InlineField } operation &&
                operation.Code != OpCodes.Ldfld && operation.Code != OpCodes.Ldsfld && _code.Member(method, (int)operation.Operand)?.Name == field),
        ];
        if (uses.Length == 0 || ILFlow.Of(_code, method) is not { } flow)
        {
            return false;
        }

        return uses.Any(i => (method.Operations[i].Code == OpCodes.Stfld || method.Operations[i].Code == OpCodes.Stsfld) && flow.Inputs(i) is [.., var value] && value.Unconverted is not ILConstant { Value: null } && !OnlyWhenNull(flow, i, field)) ||
            Enumerable.Range(uses[0], method.Operations.Count - uses[0]).Select(flow.CallAt).Any(c => c is { Method: { Type: "System.Threading.Interlocked", Name: "Exchange" } } && IsAddressOf(c.Argument(0), field));
    }

    // Code that makes the object when it is first needed tests the field, or a copy of it in a variable.
    private static bool OnlyWhenNull(ILFlow flow, int store, string field) =>
        flow.Conditions(store).Any(c => !c.IsSet && c.Value.Unconverted is ILField { Field.Name: var tested } && tested == field) ||
        flow.Conditions(store).Any(static c => !c.IsSet && c.Value.Unconverted is ILLocal);

    private static bool IsAddressOf(ILExpression? argument, string field) => argument is ILAddress { Of: ILField { Field.Name: var name } } && name == field;
}
