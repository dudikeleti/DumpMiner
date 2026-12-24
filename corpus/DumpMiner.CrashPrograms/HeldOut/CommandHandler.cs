// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Runtime.CompilerServices;
using DumpMiner.CrashContract;

namespace DumpMiner.CrashPrograms.Commands;

/// <summary>A dictionary holds null under a key, and the delegate read from it is called.</summary>
public sealed class CommandHandlerProgram : CrashProgram
{
    private readonly Dispatcher _dispatcher = new();

    public override string Name => "command-handler";

    public override string Title => "A command was switched off by storing null for its handler, and is dispatched all the same.";

    public override bool HeldOut => true;

    public override CrashLabel Label { get; } = new(CrashLabel.NullReference, "DumpMiner.CrashPrograms.Commands.Dispatcher.Dispatch", MissingValue.Null,
        ValueSource.Element("DumpMiner.CrashPrograms.Commands.Dispatcher._handlers[\"stop\"]")
            .Or(ValueSource.Return("System.Collections.Generic.Dictionary<TKey, TValue>.get_Item")).AsKey());

    public override void Arrange()
    {
        _dispatcher.On("start", static s => s.Length);
        _dispatcher.On("pause", static s => s.Length + 1);
        _dispatcher.On("stop", null);
    }

    public override void Repair() => _dispatcher.On("stop", static s => 0);

    public override void RepairDecoys() => _dispatcher.Name = "main";

    public override void Run()
    {
        _dispatcher.Dispatch("start", "now");
        _dispatcher.Dispatch("stop", "now");
    }
}

public sealed class Dispatcher
{
    private readonly Dictionary<string, Func<string, int>> _handlers = [];
    private int _handled;

    public string Name { get; set; }

    public void On(string command, Func<string, int> handler) => _handlers[command] = handler;

    [MethodImpl(MethodImplOptions.NoInlining)]
    public int Dispatch(string command, string text)
    {
        _handled += _handlers[command](text);
        return _handled;
    }
}
