// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Runtime.CompilerServices;
using DumpMiner.CrashContract;

namespace DumpMiner.CrashPrograms.ChatRooms;

/// <summary>A field that a lazy getter, a reset and async code share.</summary>
public sealed class ChatRoomsProgram : UsageProgram
{
    private const string At = "DumpMiner.CrashPrograms.ChatRooms";

    private ChatRoom _room;

    public override string Name => "chat-rooms";

    public override string Title => "The connection of a chat room was dropped, and a message is written to it.";

    public override CrashLabel Label { get; } = new(CrashLabel.NullReference, At + ".ChatRoom.Say", MissingValue.Null,
        ValueSource.Field(At + ".ChatRoom._connection").AsKey());

    public override IReadOnlyList<MemberUse> Uses =>
    [
        new(At + ".ChatRoom.get_Connection", static () => _ = Dropped().Connection),
        new(At + ".ChatRoom.SayIfOnline", static () => Dropped().SayIfOnline("hi")),
        new(At + ".ChatRoom.SayAgain", static () => Dropped().SayAgain("hi")),
        new(At + ".ChatRoom.Drop", static () => Dropped().Drop()),
        new(At + ".ChatRoom.SayLaterAsync", static () => Dropped().SayLaterAsync("hi").GetAwaiter().GetResult()),
        new(At + ".ChatRoom.SayAllAsync", static () => Dropped().SayAllAsync(["a", "b"]).GetAwaiter().GetResult()),
        new(At + ".ChatRoom.History", static () => _ = Dropped().History().ToArray()),
        new(At + ".ChatRoom.Pending", static () => Dropped().Pending(["a", "b"])),
        new(At + ".ChatRoom.get_Online", static () => _ = Dropped().Online),
        new(At + ".ChatRoom.GreetAsync", static () => Dropped().GreetAsync().GetAwaiter().GetResult()),
    ];

    public override IReadOnlyList<MemberChange> Sets =>
    [
        new(At + ".ChatRoom.get_Connection", static () => { ChatRoom room = Dropped(); _ = room.Connection; return room.Online ? room : null; }),
        new(At + ".ChatRoom.Drop", static () => Dropped().Online ? "on" : null),
        new(At + ".ChatRoom.ConnectAsync", static () => { ChatRoom room = Dropped(); room.ConnectAsync().GetAwaiter().GetResult(); return room.Online ? room : null; }),
    ];

    public override IReadOnlyList<MemberChange> Makes =>
    [
        new(At + ".Lobby.Open", static () => Lobby.Open("all").Online ? "on" : null),
        new(At + ".Lobby.OpenConnectedAsync", static () => Lobby.OpenConnectedAsync("all").GetAwaiter().GetResult().Online ? "on" : null),
        new(At + ".Lobby.OpenGreetedAsync", static () => Lobby.OpenGreetedAsync("all").GetAwaiter().GetResult().Online ? "on" : null),
    ];

    public override void Arrange() => _room = Dropped();

    public override void Repair() => _ = _room.Connection;

    public override void RepairDecoys() => _room.Topic = "News";

    public override void Run() => _room.Say("hello");

    private static ChatRoom Dropped()
    {
        ChatRoom room = Lobby.Open("all");
        _ = room.Connection;
        room.Drop();
        return room;
    }
}

public sealed class Connection
{
    public int Sent { get; private set; }

    public List<string> Log { get; } = [];

    [MethodImpl(MethodImplOptions.NoInlining)]
    public void Send(string text)
    {
        Sent += text.Length;
        Log.Clear();
    }
}

public static class Lobby
{
    [MethodImpl(MethodImplOptions.NoInlining)]
    public static ChatRoom Open(string name) => new(name);

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static async Task<ChatRoom> OpenConnectedAsync(string name)
    {
        var room = new ChatRoom(name);
        await room.ConnectAsync();
        return room;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static async Task<ChatRoom> OpenGreetedAsync(string name)
    {
        var room = new ChatRoom(name);
        await room.GreetAsync();
        return room;
    }
}

public sealed class ChatRoom(string name)
{
    private Connection _connection;

    public string Topic { get; set; } = "General";

    public Connection Connection => _connection ??= new Connection();

    public bool Online => _connection != null;

    [MethodImpl(MethodImplOptions.NoInlining)]
    public void Say(string text) => _connection.Send(name + ": " + text);

    [MethodImpl(MethodImplOptions.NoInlining)]
    public void SayIfOnline(string text)
    {
        if (!Online)
        {
            return;
        }

        _connection.Send(text);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    public void SayAgain(string text)
    {
        for (int i = 0; i < 2; i++)
        {
            _connection.Send(text + i);
        }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    public void Drop()
    {
        if (_connection is { Sent: > 0 } used)
        {
            used.Log.Clear();
        }

        _connection = null;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    public async Task ConnectAsync()
    {
        await Task.Yield();
        _connection = new Connection();
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    public async Task GreetAsync()
    {
        await Task.Yield();
        Topic = Online ? "Hello" : "Welcome";
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    public async Task SayLaterAsync(string text)
    {
        await Task.Delay(1);
        _connection.Send(text);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    public async Task SayAllAsync(string[] texts)
    {
        foreach (string text in texts)
        {
            _connection?.Send(text);
            await Task.Yield();
        }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    public IEnumerable<string> History()
    {
        for (int i = 0; i < 3; i++)
        {
            yield return Topic + _connection.Log.Count;
        }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    public int Pending(string[] texts) => texts.Count(t => t.Length > _connection.Sent);
}
