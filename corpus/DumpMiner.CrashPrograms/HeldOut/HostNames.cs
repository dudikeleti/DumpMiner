// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Runtime.CompilerServices;
using DumpMiner.CrashContract;

namespace DumpMiner.CrashPrograms.HostNames;

/// <summary>A static method that returns null for a name it does not know, and callers that loop, switch and pass the result on.</summary>
public sealed class HostNamesProgram : UsageProgram
{
    private const string At = "DumpMiner.CrashPrograms.HostNames";

    private string _host;

    public override string Name => "host-names";

    public override string Title => "A host is not in the table, and the link is built from the address that the table does not have.";

    public override bool HeldOut => true;

    public override CrashLabel Label { get; } = new(CrashLabel.NullReference, At + ".Links.Build", MissingValue.Null,
        ValueSource.Return(At + ".Table.AddressOf").AsKey());

    public override IReadOnlyList<MemberUse> Uses =>
    [
        new(At + ".Links.Shout", static () => Links.Shout("none")),
        new(At + ".Links.Size", static () => Links.Size("none")),
        new(At + ".Links.First", static () => Links.First(["none", "web"]), static () => Links.First(["none"])),
        new(At + ".Links.Kind", static () => Links.Kind("none")),
        new(At + ".Links.IsLocal", static () => Links.IsLocal("none")),
        new(At + ".Links.IsShort", static () => Links.IsShort("none", 5), static () => Links.IsShort("none", 0)),
        new(At + ".Links.Dots", static () => Links.Dots("none")),
        new(At + ".Links.Or", static () => Links.Or("none", "web"), static () => Links.Or("none", "none")),
        new(At + ".Links.Quoted", static () => Links.Quoted("none")),
        new(At + ".Links.Retry", static () => Links.Retry("none", 2)),
    ];

    public override void Arrange() => _host = "none";

    public override void Repair() => _host = "web";

    public override void Run() => Links.Build(_host);
}

public static class Table
{
    [MethodImpl(MethodImplOptions.NoInlining)]
    public static string AddressOf(string host) => host switch
    {
        "web" => "10.0.0.1",
        "mail" => "10.0.0.2",
        _ => null,
    };
}

public static class Links
{
    [MethodImpl(MethodImplOptions.NoInlining)]
    public static string Build(string host) => "https://" + Table.AddressOf(host).Trim();

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static string Shout(string host)
    {
        string address = Table.AddressOf(host);
        string link = "https://" + address;
        return link + address.ToUpperInvariant();
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static int Size(string host)
    {
        string address = Table.AddressOf(host);
        if (string.IsNullOrEmpty(address))
        {
            return 0;
        }

        return address.Length;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static string First(string[] hosts)
    {
        string address;
        int i = 0;
        do
        {
            address = Table.AddressOf(hosts[i++]);
        }
        while (address == null && i < hosts.Length);

        return address.Trim();
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static string Kind(string host)
    {
        switch (Table.AddressOf(host))
        {
            case null:
                return "unknown";
            case { Length: > 8 } address:
                return address.Substring(8);
            default:
                return "short";
        }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static bool IsLocal(string host) => Table.AddressOf(host).StartsWith("10.", StringComparison.Ordinal);

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static bool IsShort(string host, int most)
    {
        string address = Table.AddressOf(host);
        return most > 0 && address.Length <= most;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static int Dots(string host)
    {
        int dots = 0;
        foreach (char c in Table.AddressOf(host))
        {
            dots += c == '.' ? 1 : 0;
        }

        return dots;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static int Or(string host, string other)
    {
        string address = Table.AddressOf(host) ?? Table.AddressOf(other);
        return address?.Length ?? 0;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static string Quoted(string host) => Quote(Table.AddressOf(host));

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static string Retry(string host, int times)
    {
        while (true)
        {
            string address = Table.AddressOf(host);
            if (address != null)
            {
                return address.Trim();
            }

            if (--times == 0)
            {
                return "";
            }
        }
    }

    private static string Quote(string text) => "'" + text?.Replace("'", "''", StringComparison.Ordinal) + "'";
}
