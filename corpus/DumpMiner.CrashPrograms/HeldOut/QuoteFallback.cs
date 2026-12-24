// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Runtime.CompilerServices;
using DumpMiner.CrashContract;

namespace DumpMiner.CrashPrograms.Quotes;

/// <summary>The crash is inside a <c>catch</c> block, while another exception is being handled.</summary>
public sealed class QuoteFallbackProgram : CrashProgram
{
    private QuoteService _service;

    public override string Name => "quote-fallback";

    public override string Title => "The quote service timed out, and the fallback that the catch block turns to was never set.";

    public override bool HeldOut => true;

    public override CrashLabel Label { get; } = new(CrashLabel.NullReference, "DumpMiner.CrashPrograms.Quotes.QuoteService.Quote", MissingValue.Null,
        ValueSource.Field("DumpMiner.CrashPrograms.Quotes.QuoteService.Fallback").AsKey());

    public override void Arrange() => _service = new QuoteService(new SlowSource());

    public override void Repair() => _service.Fallback = new LastKnownSource();

    public override void RepairDecoys() => _service.LastError = new TimeoutException("earlier");

    public override void Run() => _service.Quote("ASML");
}

public abstract class QuoteSource
{
    public abstract decimal Read(string symbol);
}

public sealed class SlowSource : QuoteSource
{
    [MethodImpl(MethodImplOptions.NoInlining)]
    public override decimal Read(string symbol) => throw new TimeoutException("No quote for " + symbol);
}

public sealed class LastKnownSource : QuoteSource
{
    public override decimal Read(string symbol) => symbol.Length;
}

public sealed class QuoteService(QuoteSource source)
{
    public QuoteSource Fallback { get; set; }

    public Exception LastError { get; set; }

    [MethodImpl(MethodImplOptions.NoInlining)]
    public decimal Quote(string symbol)
    {
        try
        {
            return source.Read(symbol);
        }
        catch (TimeoutException)
        {
            return Fallback.Read(symbol);
        }
    }
}
