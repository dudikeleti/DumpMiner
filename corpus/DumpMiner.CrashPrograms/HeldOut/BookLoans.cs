// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Runtime.CompilerServices;
using DumpMiner.CrashContract;

namespace DumpMiner.CrashPrograms.BookLoans;

/// <summary>A property of a record that object initializers and <c>with</c> set, read in queries and patterns.</summary>
public sealed class BookLoansProgram : UsageProgram
{
    private const string At = "DumpMiner.CrashPrograms.BookLoans";

    private Loan _loan;

    public override string Name => "book-loans";

    public override string Title => "A book was returned by post, so that its loan has no reader, and the receipt prints the name of the reader.";

    public override bool HeldOut => true;

    public override CrashLabel Label { get; } = new(CrashLabel.NullReference, At + ".Receipts.Print", MissingValue.Null,
        ValueSource.Field(At + ".Loan.Reader").AsKey());

    public override IReadOnlyList<MemberUse> Uses =>
    [
        new(At + ".Receipts.Names", static () => Receipts.Names([Counter.Lend("Emma"), Counter.ByPost()])),
        new(At + ".Receipts.KnownNames", static () => Receipts.KnownNames([Counter.Lend("Emma"), Counter.ByPost()])),
        new(At + ".Receipts.FirstLetter", static () => Receipts.FirstLetter(Counter.ByPost())),
        new(At + ".Receipts.Same", static () => Receipts.Same(Counter.ByPost(), Counter.Lend("Emma")), static () => Receipts.Same(Counter.Lend("Emma"), Counter.ByPost())),
        new(At + ".Receipts.Required", static () => IgnoringRefusals(static () => Receipts.Required(Counter.ByPost()))),
        new(At + ".Receipts.Skipping", static () => Receipts.Skipping([Counter.ByPost(), Counter.Lend("Emma")])),
        new(At + ".Receipts.Longest", static () => Receipts.Longest([Counter.ByPost(), Counter.Lend("Emma")])),
        new(At + ".Receipts.Greeting", static () => Receipts.Greeting(Counter.ByPost(), true), static () => Receipts.Greeting(Counter.ByPost(), false)),
        new(At + ".Counter.Move", static () => Counter.Move(Counter.ByPost(), 4)),
        new(At + ".Loan..ctor", static () => _ = Counter.ByPost() with { Number = 3 }),
        new(At + ".Loan.Equals", static () => _ = Counter.ByPost().Equals(Counter.ByPost())),
        new(At + ".Loan.GetHashCode", static () => _ = Counter.ByPost().GetHashCode()),
        new(At + ".Loan.PrintMembers", static () => _ = Counter.ByPost().ToString()),
    ];

    public override IReadOnlyList<MemberChange> Sets =>
    [
        new(At + ".Counter.Lend", static () => Counter.Lend("Emma").Reader),
        new(At + ".Counter.Forget", static () => Counter.Forget(Counter.Lend("Emma")).Reader),
        new(At + ".Loan..ctor", static () => (Counter.Lend("Emma") with { Number = 3 }).Reader),
    ];

    public override IReadOnlyList<MemberChange> Makes =>
    [
        new(At + ".Counter.Lend", static () => Counter.Lend("Emma").Reader),
        new(At + ".Counter.ByPost", static () => Counter.ByPost().Reader),
        new(At + ".Loan.<Clone>$", static () => (Counter.Lend("Emma") with { Number = 3 }).Reader),
    ];

    public override void Arrange() => _loan = Counter.ByPost();

    public override void Repair() => typeof(Loan).GetProperty("Reader").SetValue(_loan, new Reader { Name = "Emma" });

    public override void RepairDecoys() => _loan.Shelf = "B2";

    public override void Run() => Receipts.Print(_loan);

    private static void IgnoringRefusals(Action run)
    {
        try
        {
            run();
        }
        catch (InvalidOperationException)
        {
        }
    }
}

public sealed class Reader
{
    public string Name { get; init; }
}

public sealed record Loan
{
    public int Number { get; init; }

    public Reader Reader { get; init; }

    public string Shelf { get; set; }
}

public static class Counter
{
    [MethodImpl(MethodImplOptions.NoInlining)]
    public static Loan Lend(string name) => new() { Number = 1, Reader = new Reader { Name = name } };

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static Loan ByPost() => new() { Number = 2 };

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static Loan Forget(Loan loan) => loan with { Reader = null };

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static string Move(Loan loan, int shelf)
    {
        loan.Shelf = "C" + shelf;
        return $"{loan.Reader?.Name}: {loan.Shelf}";
    }
}

public static class Receipts
{
    [MethodImpl(MethodImplOptions.NoInlining)]
    public static string Print(Loan loan) => loan.Reader.Name + (loan.Shelf ?? "");

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static string Names(Loan[] loans) => string.Join(", ", from loan in loans orderby loan.Number select loan.Reader.Name);

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static string KnownNames(Loan[] loans) => string.Join(", ", from loan in loans where loan.Reader != null select loan.Reader.Name);

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static char FirstLetter(Loan loan) => loan is { Reader.Name: [var first, ..] } ? first : '?';

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static bool Same(Loan left, Loan right) => left.Reader != null && left.Reader.Name == right.Reader.Name;

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static string Required(Loan loan)
    {
        Reader reader = loan.Reader ?? throw new InvalidOperationException("The loan has no reader.");
        return reader.Name;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static int Skipping(Loan[] loans)
    {
        int letters = 0;
        foreach (Loan loan in loans)
        {
            if (loan.Reader == null)
            {
                continue;
            }

            letters += loan.Reader.Name.Length;
        }

        return letters;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static int Longest(Loan[] loans)
    {
        int longest = 0;
        for (int i = loans.Length - 1; i >= 0; i--)
        {
            Reader reader = loans[i].Reader;
            longest = Math.Max(longest, reader.Name.Length);
        }

        return longest;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static string Greeting(Loan loan, bool formal)
    {
        string name = formal ? loan.Reader.Name : loan.Reader?.Name;
        return "Dear " + name;
    }
}
