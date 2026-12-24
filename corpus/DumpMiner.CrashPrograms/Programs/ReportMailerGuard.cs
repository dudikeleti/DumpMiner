// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Runtime.CompilerServices;
using DumpMiner.CrashContract;

namespace DumpMiner.CrashPrograms.Mailing;

/// <summary>A constructor rejects a null argument with <c>?? throw</c>, and the argument came from the settings.</summary>
public sealed class ReportMailerGuardProgram : CrashProgram
{
    private const string Method = "DumpMiner.CrashPrograms.Mailing.ReportMailer..ctor";

    private MailSettings _settings;

    public override string Name => "report-mailer-guard";

    public override string Title => "The mail settings name no transport, and the mailer's constructor asks for one.";

    public override CrashLabel Label { get; } = new(CrashLabel.ArgumentNull, Method, MissingValue.Null,
        ValueSource.Argument("transport", Method).AsKey(),
        ValueSource.Field("DumpMiner.CrashPrograms.Mailing.MailSettings.Transport"));

    public override void Arrange() => _settings = new MailSettings { Sender = "reports@example.org" };

    public override void Repair() => _settings.Transport = new MailTransport { Host = "localhost" };

    public override void RepairDecoys() => _settings.ReplyTo = "nobody@example.org";

    public override void Run() => Mailers.Create(_settings);
}

public sealed class MailTransport
{
    public string Host { get; set; }
}

public sealed class MailSettings
{
    public string Sender { get; set; }

    public string ReplyTo { get; set; }

    public MailTransport Transport { get; set; }
}

public static class Mailers
{
    [MethodImpl(MethodImplOptions.NoInlining)]
    public static ReportMailer Create(MailSettings settings) => new(settings.Sender, settings.Transport);
}

public sealed class ReportMailer
{
    private readonly string _sender;
    private readonly MailTransport _transport;

    [MethodImpl(MethodImplOptions.NoInlining)]
    public ReportMailer(string sender, MailTransport transport)
    {
        _sender = sender ?? throw new ArgumentNullException(nameof(sender));
        _transport = transport ?? throw new ArgumentNullException(nameof(transport));
    }

    public string Describe() => _sender + " through " + _transport.Host;
}
