// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using Microsoft.Diagnostics.Runtime;

namespace DumpMiner.Analysis;

/// <summary>Reads what ASP.NET Core's web server, Kestrel, knows of the requests it serves.</summary>
internal static class ClrWebServer
{
    // The base class of a connection of HTTP/1.1, which serves one request after another, and of a stream of HTTP/2 or HTTP/3.
    private const string Protocol = "Microsoft.AspNetCore.Server.Kestrel.Core.Internal.Http.HttpProtocol";

    /// <summary>The server's object for the request that an async call serves, when the call is one of the server's own methods for it; null for any other call.</summary>
    public static ClrObject? RequestOf(ClrObject call) =>
        call.Type?.DisplayName?.Contains(Protocol, StringComparison.Ordinal) == true && ClrTasks.StateMachineIn(call) is { } machine &&
        machine.Type.GetFieldByName(ClrClosures.This) is { IsObjectReference: true } self &&
        self.ReadObject(machine.Address, machine.Interior) is { IsValid: true, Type: { } type } request && ClrMapping.DerivesFrom(type, Protocol)
            ? request
            : null;

    /// <summary>The same for a method that runtime async suspended, as .NET 11 runs the server's own.</summary>
    public static ClrObject? RequestOf(SuspendedMethod method) =>
        method.Name?.StartsWith(Protocol, StringComparison.Ordinal) == true
            ? method.Continuation.EnumerateReferences(carefully: true).Where(static r => r is { IsValid: true, Type: { } type } && ClrMapping.DerivesFrom(type, Protocol)).Select(static r => (ClrObject?)r).FirstOrDefault()
            : null;

    /// <summary>Whether the client of a request has closed its connection, or reset its stream, which cancels <c>HttpContext.RequestAborted</c>.</summary>
    public static bool HasClientGone(ClrObject request) => request.TryReadField("_connectionAborted", out bool aborted) && aborted;
}
