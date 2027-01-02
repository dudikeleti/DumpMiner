// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Globalization;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using System.Text.RegularExpressions;
using ICSharpCode.Decompiler;
using ICSharpCode.Decompiler.Disassembler;
using ICSharpCode.Decompiler.Metadata;

namespace DumpMiner.Tests.Corpus;

/// <summary>The places of a module's code that store to one field, as the text of another disassembler has them: which method, by its token, and the offset of the operation.</summary>
internal sealed partial class FieldStores
{
    /// <summary>The places that store to the field, or that clear it or pass it on as the last argument right after they took its address.</summary>
    public HashSet<(int Method, int Offset)> Certain { get; } = [];

    /// <summary>The places that store through an address or pass one on, in methods that took the field's address before.</summary>
    public HashSet<(int Method, int Offset)> Possible { get; } = [];

    /// <summary>The places by field, as <c>Namespace.Type`1/Nested.Name</c>, with <c>[Assembly]</c> before one of another module.</summary>
    public static Dictionary<string, FieldStores> Of(string fileName, byte[] image, CancellationToken cancellationToken)
    {
        using var file = new PEFile(fileName, new MemoryStream(image));
        MetadataReader reader = file.Metadata;
        Dictionary<string, FieldStores> fields = new(StringComparer.Ordinal);
        foreach (MethodDefinitionHandle method in reader.MethodDefinitions.Where(m => reader.GetMethodDefinition(m).RelativeVirtualAddress > 0))
        {
            var text = new PlainTextOutput();
            new ReflectionDisassembler(text, cancellationToken) { DetectControlStructure = false }.DisassembleMethod(file, method);
            int token = MetadataTokens.GetToken(method);
            HashSet<FieldStores> addressed = [];
            FieldStores? address = null;
            foreach (Match line in Operation().Matches(text.ToString()))
            {
                var place = (token, int.Parse(line.Groups["offset"].ValueSpan, NumberStyles.HexNumber, CultureInfo.InvariantCulture));
                (string code, string operand) = (line.Groups["code"].Value, line.Groups["operand"].Value);
                bool passes = code is "call" or "callvirt" or "newobj" && operand.Contains('&', StringComparison.Ordinal) && !OnlyReads().IsMatch(operand);
                if (code is "stfld" or "stsfld")
                {
                    Field(operand).Certain.Add(place);
                }
                else if (address is not null && (code == "initobj" || (passes && LastByReference().IsMatch(operand))))
                {
                    address.Certain.Add(place);
                }

                if (passes || code is "initobj" or "stobj" || code.StartsWith("stind", StringComparison.Ordinal))
                {
                    foreach (FieldStores field in addressed)
                    {
                        field.Possible.Add(place);
                    }
                }

                address = code is "ldflda" or "ldsflda" ? Field(operand) : null;
                if (address is not null)
                {
                    addressed.Add(address);
                }
            }
        }

        return fields;

        FieldStores Field(string operand)
        {
            string name = Name(operand);
            if (!fields.TryGetValue(name, out FieldStores? field))
            {
                fields.Add(name, field = new FieldStores());
            }

            return field;
        }
    }

    // The type of the field, a type and the field's name: "class Node class [Shop]Shop.Cache`1<!0>/Entry::'<Name>k__BackingField'".
    private static string Name(string operand)
    {
        int colons = operand.LastIndexOf("::", StringComparison.Ordinal);
        int start = colons;
        int end = colons;
        bool quoted = false;
        for (int depth = 0; start > 0 && (quoted || depth > 0 || operand[start - 1] != ' '); start--)
        {
            char c = operand[start - 1];
            quoted ^= c == '\'';
            depth += quoted ? 0 : c == '>' ? 1 : c == '<' ? -1 : 0;
            end = !quoted && c == '<' && depth == 0 ? start - 1 : end;
        }

        return $"{operand[start..end]}.{operand[(colons + 2)..]}".Replace("'", string.Empty, StringComparison.Ordinal);
    }

    [GeneratedRegex(@"^\s*IL_(?<offset>[0-9a-f]{4,}): (?<code>[\w.]+)(?: (?<operand>.*?))?\s*$", RegexOptions.Multiline)]
    private static partial Regex Operation();

    // Before .NET 9 their parameter is "ref" too.
    [GeneratedRegex(@"System\.Threading\.(Volatile|Interlocked)::Read\b")]
    private static partial Regex OnlyReads();

    // The last parameter is "ref" or "out", and not "in".
    [GeneratedRegex(@"&\s*\)\s*$")]
    private static partial Regex LastByReference();
}
