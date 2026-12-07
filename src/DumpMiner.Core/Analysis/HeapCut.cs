// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Buffers;
using System.Diagnostics.CodeAnalysis;

namespace DumpMiner.Analysis;

/// <summary>What a <see cref="HeapCut"/> removes.</summary>
public enum HeapCutKind
{
    /// <summary>Every root with the name: what a static or thread-static field or a GC handle references stops being kept alive by it.</summary>
    Root,

    /// <summary>Every reference stored in an instance field of the live objects of a type.</summary>
    Field,

    /// <summary>Every reference into an owner's objects from outside the owner, which detaches the owner.</summary>
    Owner,
}

/// <summary>
/// References to remove from a heap to ask what the GC would then free: <c>root:&lt;name&gt;</c>,
/// <c>field:&lt;Type&gt;.&lt;field&gt;</c> or <c>owner:&lt;signature&gt;</c>. Every part is address-free, so a cut can be
/// taken from a retained report or a dump comparison and applied to another dump of the same program. Read one with
/// <see cref="TryParse"/>.
/// </summary>
public sealed record HeapCut
{
    private const string RootPrefix = "root:";
    private const string FieldPrefix = "field:";
    private const string OwnerPrefix = "owner:";

    private static readonly SearchValues<char> NotInFieldNames = SearchValues.Create(".,+[]` ");

    internal HeapCut(HeapCutKind kind, string target)
    {
        Kind = kind;
        Target = target;
    }

    /// <summary>What the cut removes.</summary>
    public HeapCutKind Kind { get; }

    /// <summary>The root's name as a retained report gives it, the field as <c>Namespace.Type.field</c>, or the owner's signature.</summary>
    public string Target { get; }

    /// <summary>The type and field of a <see cref="HeapCutKind.Field"/> cut.</summary>
    internal (string Type, string Field) FieldParts => Kind == HeapCutKind.Field && FieldDot(Target) is > 0 and var dot
        ? (Target[..dot], Target[(dot + 1)..])
        : throw new InvalidOperationException($"{this} is not a field cut.");

    /// <summary>The cut as text, in the form <see cref="TryParse"/> reads.</summary>
    public override string ToString() => Kind switch
    {
        HeapCutKind.Root => RootPrefix + Target,
        HeapCutKind.Field => FieldPrefix + Target,
        _ => OwnerPrefix + Target,
    };

    /// <summary>Reads a cut; <paramref name="error"/> says what is wrong when it cannot.</summary>
    public static bool TryParse(string text, [NotNullWhen(true)] out HeapCut? cut, [NotNullWhen(false)] out string? error)
    {
        ArgumentNullException.ThrowIfNull(text);
        cut = null;
        if (text.StartsWith(RootPrefix, StringComparison.Ordinal) && text.Length > RootPrefix.Length)
        {
            cut = new HeapCut(HeapCutKind.Root, text[RootPrefix.Length..]);
        }
        else if (text.StartsWith(FieldPrefix, StringComparison.Ordinal))
        {
            string target = text[FieldPrefix.Length..];
            int dot = FieldDot(target);
            if (dot <= 0 || dot == target.Length - 1 || target.AsSpan(dot + 1).ContainsAny(NotInFieldNames))
            {
                error = $"'{text}' names no field: write field:Namespace.Type.field.";
                return false;
            }

            cut = new HeapCut(HeapCutKind.Field, target);
        }
        else if (text.StartsWith(OwnerPrefix, StringComparison.Ordinal))
        {
            string signature = text[OwnerPrefix.Length..];
            if (signature.Length != 16 || !signature.All(char.IsAsciiHexDigitLower))
            {
                error = $"'{text}' is not an owner signature: write owner: and the 16 lowercase hex digits of a retained report's signature.";
                return false;
            }

            cut = new HeapCut(HeapCutKind.Owner, signature);
        }
        else
        {
            error = $"'{text}' is not a cut: write root:<name>, field:<Type>.<field> or owner:<signature>.";
            return false;
        }

        error = null;
        return true;
    }

    // The last dot outside angle brackets: type arguments have dots, and compiler-generated names have brackets.
    private static int FieldDot(string target)
    {
        int depth = 0;
        int dot = -1;
        for (int i = 0; i < target.Length; i++)
        {
            switch (target[i])
            {
                case '<':
                    depth++;
                    break;
                case '>' when depth > 0:
                    depth--;
                    break;
                case '.' when depth == 0:
                    dot = i;
                    break;
            }
        }

        return dot;
    }
}

/// <summary>Cuts that match no reference in the dump, as when a name or signature comes from another program.</summary>
/// <param name="cuts">The cuts.</param>
public sealed class UnmatchedCutException(IReadOnlyList<HeapCut> cuts)
    : ArgumentException($"No reference in the dump matches {string.Join(", ", cuts)}.")
{
    /// <summary>The cuts that matched nothing.</summary>
    public IReadOnlyList<HeapCut> Cuts { get; } = cuts;
}
