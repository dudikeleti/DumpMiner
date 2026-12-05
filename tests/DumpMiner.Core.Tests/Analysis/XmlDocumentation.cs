// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Reflection;
using System.Text.RegularExpressions;
using System.Xml.Linq;

namespace DumpMiner.Tests.Analysis;

/// <summary>Reads summaries from an assembly's XML documentation file.</summary>
internal sealed partial class XmlDocumentation
{
    private readonly Dictionary<string, XElement> _members;

    private XmlDocumentation(Dictionary<string, XElement> members) => _members = members;

    public static XmlDocumentation For(Assembly assembly)
    {
        string path = Path.ChangeExtension(assembly.Location, ".xml");
        var members = XDocument.Load(path).Descendants("member")
            .ToDictionary(m => (string)m.Attribute("name")!, StringComparer.Ordinal);
        return new XmlDocumentation(members);
    }

    public string? Type(Type type) => Summary($"T:{type.FullName}");

    public string? Member(MemberInfo member) => member switch
    {
        PropertyInfo p => Summary($"P:{p.DeclaringType!.FullName}.{p.Name}") ?? RecordParameter(p),
        FieldInfo f => Summary($"F:{f.DeclaringType!.FullName}.{f.Name}"),
        _ => null,
    };

    // Positional records document their properties as <param> tags on the type.
    private string? RecordParameter(PropertyInfo property) =>
        _members.GetValueOrDefault($"T:{property.DeclaringType!.FullName}")?
            .Elements("param")
            .FirstOrDefault(p => (string?)p.Attribute("name") == property.Name) is { } param
            ? Text(param)
            : null;

    private string? Summary(string id) => _members.GetValueOrDefault(id)?.Element("summary") is { } summary ? Text(summary) : null;

    private static string Text(XElement element)
    {
        string text = string.Concat(element.Nodes().Select(node => node switch
        {
            XText t => t.Value,
            XElement { Name.LocalName: "see" or "seealso" } see => (string?)see.Attribute("langword") ?? ShortName((string?)see.Attribute("cref")),
            XElement e => e.Value,
            _ => string.Empty,
        }));
        return Whitespace().Replace(text, " ").Trim();
    }

    private static string ShortName(string? cref) => cref is null ? string.Empty : cref[(cref.LastIndexOf('.') + 1)..];

    [GeneratedRegex(@"\s+")]
    private static partial Regex Whitespace();
}
