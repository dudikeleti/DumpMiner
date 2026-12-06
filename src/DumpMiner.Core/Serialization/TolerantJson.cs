// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;
using DumpMiner.Analysis;

namespace DumpMiner.Serialization;

/// <summary>Options for DumpMiner documents written by another minor version of their format.</summary>
public static class TolerantJson
{
    /// <summary>
    /// Options that read documents of <paramref name="context"/>'s types the way the format's versioning rules ask:
    /// an unknown value of an open enum becomes its Unknown member, evidence of an unknown kind becomes
    /// <see cref="UnknownEvidence"/>, and unknown properties are skipped. Write with the context itself.
    /// </summary>
    public static JsonSerializerOptions For(JsonSerializerContext context)
    {
        var options = new JsonSerializerOptions(context.Options)
        {
            TypeInfoResolver = ((IJsonTypeInfoResolver)context).WithAddedModifier(static info =>
            {
                // TolerantEvidenceConverter picks the kind itself.
                if (info.Type == typeof(Evidence))
                {
                    info.PolymorphismOptions = null;
                }
            }),
        };
        options.Converters.Add(new OpenEnumConverterFactory());
        options.Converters.Add(new TolerantEvidenceConverter());
        options.MakeReadOnly();
        return options;
    }

    /// <summary>Options that write like <paramref name="context"/> but fail on the Unknown member of an open enum.</summary>
    internal static JsonSerializerOptions Checked(JsonSerializerContext context)
    {
        var options = new JsonSerializerOptions(context.Options) { TypeInfoResolver = context };
        options.Converters.Add(new OpenEnumConverterFactory());
        options.MakeReadOnly();
        return options;
    }
}
