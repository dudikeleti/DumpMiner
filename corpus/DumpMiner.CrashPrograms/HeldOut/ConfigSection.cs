// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Runtime.CompilerServices;
using DumpMiner.CrashContract;

namespace DumpMiner.CrashPrograms.Configuration;

/// <summary>A chain of calls to one method, the second of which returned null.</summary>
public sealed class ConfigSectionProgram : CrashProgram
{
    private ConfigNode _root;

    public override string Name => "config-section";

    public override string Title => "The mail section of the configuration has no part for the server, and its value is read in one chain of calls.";

    public override bool HeldOut => true;

    public override CrashLabel Label { get; } = new(CrashLabel.NullReference, "DumpMiner.CrashPrograms.Configuration.MailConfig.Server", MissingValue.Null,
        ValueSource.Return("DumpMiner.CrashPrograms.Configuration.ConfigNode.Section").AsKey());

    public override void Arrange()
    {
        _root = new ConfigNode { Key = "" };
        _root.Add("mail").Add("sender").Value = "shop@example.org";
        _root.Add("server").Value = "decoy";
    }

    public override void Repair() => _root.Section("mail").Add("server").Value = "localhost";

    public override void Run() => MailConfig.Server(_root);
}

public sealed class ConfigNode
{
    private readonly List<ConfigNode> _children = [];

    public string Key { get; init; }

    public string Value { get; set; }

    public ConfigNode Add(string key)
    {
        var child = new ConfigNode { Key = key };
        _children.Add(child);
        return child;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    public ConfigNode Section(string key) => _children.Find(c => c.Key == key);
}

public static class MailConfig
{
    [MethodImpl(MethodImplOptions.NoInlining)]
    public static string Server(ConfigNode root) => "smtp://" + root.Section("mail").Section("server").Value;
}
