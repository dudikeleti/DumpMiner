// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using DumpMiner.Dumps;
using Microsoft.Diagnostics.Runtime;

namespace DumpMiner.Analysis;

/// <summary>Finds what a query can read of the objects of a type, for a <see cref="FieldListReport"/>.</summary>
internal sealed class FieldLister(DumpSession session, HeapGraph graph, FieldListOptions options, CancellationToken cancellationToken)
{
    /// <summary>Objects read of each type to learn what its references hold.</summary>
    private const int SampledPerType = 500;

    private const int MaxStructDepth = 3;
    private const int CancellationInterval = 1 << 12;

    private readonly ClrHeap _heap = session.Runtime!.Heap;
    private readonly ValueReader _reader = new(session, cancellationToken);
    private readonly Dictionary<string, Found> _fields = new(StringComparer.Ordinal);
    private readonly List<Found> _inOrder = [];
    private readonly SortedSet<string> _types = new(StringComparer.Ordinal);
    private readonly HashSet<ComputedValue> _computed = [];

    public IReadOnlyList<string> Types => [.. _types];

    public IReadOnlyList<string>? SimilarTypes =>
        _types.Count == 0 && options.Path is null && Analysis.SimilarTypes.To(options.Type, (graph.Census ?? []).Select(static t => t.Type.DisplayName ?? HeapGraph.UnknownType)) is { Count: > 0 } similar ? similar : null;

    public IReadOnlyList<QueryField> Fields => [.. _inOrder.Select(static f => f.Field with { Kinds = [.. f.Kinds.Order()] })];

    public IReadOnlyList<string> ComputedValues => [.. ValuePath.Computed.Where(c => _computed.Contains(c.Value)).Select(static c => c.Name)];

    public void List()
    {
        List<(ClrType Type, List<ulong> Objects)> sampled = Sample();
        if (options.Path is { } path)
        {
            sampled = Follow(sampled, path);
        }

        // A base type's fields come before those a derived type adds.
        string? seenAs = options.Path is null ? options.Type : null;
        string prefix = options.Path is null ? string.Empty : options.Path + ".";
        foreach ((ClrType type, List<ulong> objects) in sampled.OrderBy(static t => Depth(t.Type)).ThenBy(static t => t.Type.DisplayName, StringComparer.Ordinal))
        {
            cancellationToken.ThrowIfCancellationRequested();
            _types.Add(type.DisplayName ?? HeapGraph.UnknownType);
            AddComputed(type, objects);
            if (type is { IsArray: false, IsString: false })
            {
                AddFields(type, type, objects, string.Empty, prefix, seenAs, depth: 0, guards: 0);
            }
        }
    }

    // The types asked about that have live objects, with the first objects of each; the type alone when it has none.
    private List<(ClrType Type, List<ulong> Objects)> Sample()
    {
        Dictionary<ulong, (ClrType Type, List<ulong> Objects)> wanted = [];
        long left = 0;
        foreach (TypeTally tally in graph.Census ?? [])
        {
            if ((tally.Type.DisplayName ?? HeapGraph.UnknownType) == options.Type || (options.Derived && HeapQueryRun.IsA(tally.Type, options.Type)))
            {
                wanted.Add(tally.Type.MethodTable, (tally.Type, []));
                left += Math.Min(tally.Count, SampledPerType);
            }
        }

        if (wanted.Count == 0)
        {
            return _heap.GetTypeByName(options.Type) is { } unused ? [(unused, [])] : [];
        }

        IDataReader memory = _heap.Runtime.DataTarget.DataReader;
        int seen = 0;
        foreach (ulong address in graph.Marks.Reached())
        {
            if (++seen % CancellationInterval == 0)
            {
                cancellationToken.ThrowIfCancellationRequested();
            }

            if (memory.ReadPointer(address, out ulong methodTable) && wanted.TryGetValue(methodTable, out (ClrType Type, List<ulong> Objects) type) && type.Objects.Count < SampledPerType)
            {
                type.Objects.Add(address);
                if (--left == 0)
                {
                    break;
                }
            }
        }

        return [.. wanted.Values];
    }

    // The objects the path leads to, by type.
    private List<(ClrType Type, List<ulong> Objects)> Follow(List<(ClrType Type, List<ulong> Objects)> from, string path)
    {
        var compiled = new ValueReader.CompiledPath(ValuePath.Parse(path), options.Type);
        Dictionary<ulong, (ClrType Type, List<ulong> Objects)> reached = [];
        HeapValue other = default;
        foreach ((ClrType type, List<ulong> objects) in from)
        {
            foreach (ulong address in objects)
            {
                HeapValue value = _reader.Read(address, type, compiled);
                ClrType? target = value.Form switch
                {
                    ValueForm.Object => value.Type,
                    ValueForm.Text => _heap.GetObjectType(value.Address),
                    _ => null,
                };
                if (target is null)
                {
                    other = value.Form is ValueForm.Null or ValueForm.Absent or ValueForm.Unreadable ? other : value;
                    continue;
                }

                if (!reached.TryGetValue(target.MethodTable, out (ClrType Type, List<ulong> Objects) known))
                {
                    reached.Add(target.MethodTable, known = (target, []));
                }

                known.Objects.Add(value.Address);
            }
        }

        if (from.Count > 0 && from.Exists(static t => t.Objects.Count > 0) && compiled.IsMisnamed)
        {
            throw new ArgumentException(compiled.Why ?? $"No object of type {options.Type} has a field {path}. {ValueReader.FieldsOf(from[0].Type, path)}");
        }

        if (reached.Count == 0 && other.Form == ValueForm.Struct)
        {
            throw new ArgumentException($"{path} is a struct inside the object, so its fields are among those of the object that holds it, as {path}.{HeapGraph.FieldName(other.Type?.Fields.FirstOrDefault()?.Name)}.");
        }

        if (reached.Count == 0 && other.Form != default)
        {
            throw new ArgumentException($"{path} holds a value ({AnalysisJsonContext.Wire(ValueWriter.KindOf(other.Form))}), which has no fields.");
        }

        return [.. reached.Values];
    }

    private void AddComputed(ClrType type, List<ulong> objects)
    {
        foreach ((string name, ComputedValue function, _, _, _) in ValuePath.Computed)
        {
            // What an object is as a value says nothing when it is only itself.
            var path = new ValueReader.CompiledPath(new ValuePath(string.Empty, function), null);
            ulong sample = objects.FirstOrDefault();
            if (sample != 0 && _reader.Read(sample, type, path) is { Form: not (ValueForm.Absent or ValueForm.Object) })
            {
                _computed.Add(function);
            }
        }
    }

    private void AddFields(ClrType type, ClrType holder, List<ulong> objects, string within, string prefix, string? seenAs, int depth, int guards)
    {
        foreach (string name in holder.Fields.Select(static f => HeapGraph.FieldName(f.Name)).Distinct(StringComparer.Ordinal))
        {
            string path = within + name;
            ValueReader.FieldAccess access = _reader.Resolve(type, path, seenAs);
            if (access.Problem == ValueForm.Absent)
            {
                continue;
            }

            ClrType? inner = access is { Form: ValueForm.Struct, Type.Fields.Length: > 0 } && depth < MaxStructDepth ? access.Type : null;
            if (inner is not null && access.HasValue.Length == guards)
            {
                AddFields(type, inner, objects, path + ".", prefix, seenAs, depth + 1, guards);
                continue;
            }

            if (!_fields.TryGetValue(prefix + path, out Found? found))
            {
                ClrType? declared = access.Type ?? access.Field?.Type;
                found = new Found(new QueryField
                {
                    Name = prefix + path,
                    Kinds = [],
                    Type = access.Type is null && access.Form != ValueForm.Object ? NameOf(access) : ObjectReader.IsGeneric(access.Field?.ContainingType) || ObjectReader.IsGeneric(declared) ? null : declared!.DisplayName,
                    DeclaringType = access.Field?.ContainingType?.DisplayName,
                    Nullable = access.Form == ValueForm.Object || access.HasValue.Length > 0,
                    Members = access.Type is { IsEnum: true } enumType ? _reader.Objects.EnumOf(enumType) is { } values ? [.. values.Members.Values] : [] : null,
                });
                _fields.Add(prefix + path, found);
                _inOrder.Add(found);
            }

            if (access.Problem == ValueForm.Unreadable)
            {
                found.Kinds.Add(QueryValueKind.Unreadable);
            }
            else if (access.Form != ValueForm.Object)
            {
                found.Kinds.Add(ValueWriter.KindOf(access.Form));
            }
            else
            {
                AddKinds(type, objects, path, seenAs, access, found);
            }

            // A nullable struct is listed itself, as what can be null, and then its fields.
            if (inner is not null)
            {
                AddFields(type, inner, objects, path + ".", prefix, seenAs, depth + 1, access.HasValue.Length);
            }
        }
    }

    private void AddKinds(ClrType type, List<ulong> objects, string path, string? seenAs, ValueReader.FieldAccess access, Found found)
    {
        if (access.Field is { Type.IsString: true } or { ElementType: ClrElementType.String })
        {
            found.Kinds.Add(QueryValueKind.Text);
            return;
        }

        var compiled = new ValueReader.CompiledPath(new ValuePath(path, null), seenAs);
        foreach (ulong address in objects)
        {
            HeapValue value = _reader.Read(address, type, compiled);
            if (value.Form is not (ValueForm.Null or ValueForm.Absent))
            {
                found.Kinds.Add(ValueWriter.KindOf(value.Form));
            }
        }
    }

    // The type of a value whose form says what it is, which reads the same for every runtime.
    private static string? NameOf(ValueReader.FieldAccess access) => access.Form switch
    {
        ValueForm.Boolean => "System.Boolean",
        ValueForm.Character => "System.Char",
        ValueForm.Single => "System.Single",
        ValueForm.Double => "System.Double",
        ValueForm.Decimal => "System.Decimal",
        ValueForm.Guid => "System.Guid",
        ValueForm.DateTime => "System.DateTime",
        ValueForm.DateTimeOffset => "System.DateTimeOffset",
        ValueForm.Date => "System.DateOnly",
        ValueForm.TimeOfDay => "System.TimeOnly",
        ValueForm.Duration => "System.TimeSpan",
        ValueForm.Integer when access.Field?.ElementType == ClrElementType.NativeInt => "System.IntPtr",
        ValueForm.Integer when access.Field?.ElementType == ClrElementType.NativeUInt => "System.UIntPtr",
        ValueForm.Integer => (access.Size, access.Signed) switch
        {
            (1, true) => "System.SByte",
            (1, false) => "System.Byte",
            (2, true) => "System.Int16",
            (2, false) => "System.UInt16",
            (4, true) => "System.Int32",
            (4, false) => "System.UInt32",
            (_, true) => "System.Int64",
            _ => "System.UInt64",
        },
        _ => null,
    };

    private static int Depth(ClrType type)
    {
        int depth = 0;
        for (ClrType? current = type.BaseType; current is not null; current = current.BaseType)
        {
            depth++;
        }

        return depth;
    }

    private sealed class Found(QueryField field)
    {
        public QueryField Field { get; } = field;

        public HashSet<QueryValueKind> Kinds { get; } = [];
    }
}
