// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Runtime.CompilerServices;
using DumpMiner.CrashContract;

namespace DumpMiner.CrashPrograms.Mailings;

/// <summary>The missing value is an argument, which has nothing to be compared with, although many objects are near.</summary>
public sealed class UnknownRecipientProgram : ComparedProgram
{
    private readonly List<Mailing> _mailings = [];
    private Recipient _recipient;

    public override string Name => "unknown-recipient";

    public override string Title => "A mailing is sent to nobody, because the caller passed no recipient.";

    public override bool HeldOut => true;

    public override CrashLabel Label { get; } = new(CrashLabel.NullReference, "DumpMiner.CrashPrograms.Mailings.Sender.Send", MissingValue.Null,
        ValueSource.Argument("recipient", "DumpMiner.CrashPrograms.Mailings.Sender.Send").AsKey(),
        ValueSource.Field("DumpMiner.CrashPrograms.Mailings.UnknownRecipientProgram._recipient"));

    public override IReadOnlyList<object> Objects => [];

    public override void Arrange()
    {
        for (int i = 0; i < 260; i++)
        {
            _mailings.Add(new Mailing { Subject = $"News {i}", Sent = i % 3 == 0 });
        }
    }

    public override void Repair() => _recipient = new Recipient { Address = "reader@example.org" };

    public override void Run() => Sender.Send(_mailings[9], _recipient);
}

public sealed class Recipient
{
    public string Address { get; init; }
}

public sealed class Mailing
{
    public string Subject { get; init; }

    public bool Sent { get; init; }
}

public static class Sender
{
    [MethodImpl(MethodImplOptions.NoInlining)]
    public static int Send(Mailing mailing, Recipient recipient) => mailing.Subject.Length + recipient.Address.Length;
}
