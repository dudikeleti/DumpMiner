// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Runtime.CompilerServices;
using DumpMiner.CrashContract;

namespace DumpMiner.CrashPrograms.Plugins;

/// <summary>A base constructor calls a virtual method that uses a field the derived constructor has not set yet.</summary>
public sealed class AuditPluginProgram : CrashProgram
{
    private PluginSettings _settings;

    public override string Name => "audit-plugin";

    public override string Title => "A plugin's base class asks for its title while it is constructed, before the plugin has set the prefix of the title.";

    public override bool HeldOut => true;

    public override CrashLabel Label { get; } = new(CrashLabel.NullReference, "DumpMiner.CrashPrograms.Plugins.AuditPlugin.Title", MissingValue.Null,
        ValueSource.Field("DumpMiner.CrashPrograms.Plugins.AuditPlugin._prefix").AsKey());

    public override void Arrange() => _settings = new PluginSettings { Prefix = "audit" };

    // The value is right, only too late: the plugin asks for its title once it has set the prefix.
    public override void Repair() => _settings.TitleLater = true;

    public override bool RepairWritesTheValue => false;

    public override void RepairDecoys() => _settings.Suffix = "!";

    public override void Run() => _ = new AuditPlugin(_settings).Label;
}

public sealed class PluginSettings
{
    public string Prefix { get; set; }

    public string Suffix { get; set; }

    public bool TitleLater { get; set; }
}

public abstract class Plugin
{
    protected Plugin(PluginSettings settings)
    {
        Settings = settings;
        if (!settings.TitleLater)
        {
            Label = Title();
        }
    }

    public string Label { get; protected set; }

    protected PluginSettings Settings { get; }

    protected abstract string Title();
}

public sealed class AuditPlugin : Plugin
{
    private readonly string _prefix;

    [MethodImpl(MethodImplOptions.NoInlining)]
    public AuditPlugin(PluginSettings settings)
        : base(settings)
    {
        _prefix = settings.Prefix;
        Label ??= Title();
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    protected override string Title() => _prefix.ToUpperInvariant() + Settings.Suffix;
}
