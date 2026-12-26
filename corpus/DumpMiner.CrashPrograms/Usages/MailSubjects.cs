// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Runtime.CompilerServices;
using DumpMiner.CrashContract;

namespace DumpMiner.CrashPrograms.MailSubjects;

/// <summary>A text that some code checks with the framework's own methods, and some uses as it is.</summary>
public sealed class MailSubjectsProgram : UsageProgram
{
    private const string At = "DumpMiner.CrashPrograms.MailSubjects";

    private Mail _mail;

    public override string Name => "mail-subjects";

    public override string Title => "A mail came without a subject, and the list of mails pads it.";

    public override CrashLabel Label { get; } = new(CrashLabel.NullReference, At + ".Inbox.Short", MissingValue.Null,
        ValueSource.Field(At + ".Mail.Subject").AsKey());

    public override IReadOnlyList<MemberUse> Uses =>
    [
        new(At + ".Inbox.IfNotEmpty", static () => Inbox.IfNotEmpty(Bare())),
        new(At + ".Inbox.IfNotBlank", static () => Inbox.IfNotBlank(Bare())),
        new(At + ".Inbox.IfTheSame", static () => Inbox.IfTheSame(Bare(), "Hello")),
        new(At + ".Inbox.IfLong", static () => Inbox.IfLong(Bare())),
        new(At + ".Inbox.Concatenated", static () => Inbox.Concatenated(Bare())),
        new(At + ".Inbox.Joined", static () => Inbox.Joined(Bare())),
        new(At + ".Inbox.Trimmed", static () => Inbox.Trimmed(Bare())),
        new(At + ".Inbox.SenderNotEmpty", static () => Inbox.SenderNotEmpty(Bare())),
        new(At + ".Inbox.Initials", static () => Inbox.Initials(Bare())),
        new(At + ".Inbox.IsReply", static () => Inbox.IsReply(Bare())),
        new(At + ".Inbox.ByKind", static () => Inbox.ByKind(Bare())),
    ];

    public override IReadOnlyList<MemberChange> Sets => [new(At + ".Server.Receive", static () => Server.Receive("Subject: Hi").Subject)];

    public override IReadOnlyList<MemberChange> Makes => [new(At + ".Server.Receive", static () => Server.Receive("Subject: Hi").Subject)];

    public override void Arrange() => _mail = Bare();

    public override void Repair() => _mail.Subject = "Hello";

    public override void RepairDecoys() => _mail.Sender = "ann@example.com";

    public override void Run() => Inbox.Short(_mail);

    private static Mail Bare() => Server.Receive("From: ann@example.com");
}

public sealed class Mail
{
    public string Sender { get; set; }

    public string Subject { get; set; }
}

public static class Server
{
    [MethodImpl(MethodImplOptions.NoInlining)]
    public static Mail Receive(string header)
    {
        var mail = new Mail();
        string[] parts = header.Split(": ");
        switch (parts[0])
        {
            case "Subject":
                mail.Subject = parts[1];
                break;
            case "From":
                mail.Sender = parts[1];
                break;
        }

        return mail;
    }
}

public static class Inbox
{
    [MethodImpl(MethodImplOptions.NoInlining)]
    public static string Short(Mail mail) => mail.Subject.PadRight(12) + mail.Sender;

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static string IfNotEmpty(Mail mail) => string.IsNullOrEmpty(mail.Subject) ? "(none)" : mail.Subject.ToUpperInvariant();

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static string IfNotBlank(Mail mail)
    {
        if (!string.IsNullOrWhiteSpace(mail.Subject))
        {
            return mail.Subject.Trim();
        }

        return "";
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static int IfTheSame(Mail mail, string subject) => mail.Subject == subject ? mail.Subject.Length : 0;

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static string IfLong(Mail mail) => mail.Subject is { Length: > 40 } ? mail.Subject.Substring(0, 40) : mail.Subject;

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static string Concatenated(Mail mail) => "Re: " + mail.Subject;

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static string Joined(Mail mail) => string.Join(", ", mail.Sender, mail.Subject);

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static string Trimmed(Mail mail)
    {
        string subject = mail.Subject.Trim();
        return subject.Length == 0 ? "(none)" : subject;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static string SenderNotEmpty(Mail mail) => string.IsNullOrEmpty(mail.Sender) ? "" : mail.Subject.ToLowerInvariant();

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static char Initials(Mail mail) => mail.Subject[0];

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static bool IsReply(Mail mail) => mail.Subject.StartsWith("Re:", StringComparison.Ordinal);

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static int ByKind(Mail mail) => mail.Subject switch
    {
        "Invoice" => 1,
        "Offer" => 2,
        _ => 0,
    };
}
