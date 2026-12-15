// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.CommandLine;
using DumpMiner.Desktop;

namespace DumpMiner.Cli;

/// <summary>The <c>host</c> command, which the desktop app's shell starts to serve its page.</summary>
internal sealed partial class CliApp
{
    private Command CreateHost(Option<bool> noVerifyOption, Option<Uri[]> symbolServerOption, Option<DirectoryInfo?> symbolCacheOption, Option<bool> offlineOption)
    {
        var maxOpenDumps = new Option<int>("--max-open-dumps")
        {
            Description = "Most dumps open at once, each in its own engine process; opening another closes the one used least recently.",
            DefaultValueFactory = _ => HostSettings.DefaultMaxOpenDumps,
        };
        maxOpenDumps.Validators.Add(result =>
        {
            if (result.GetValueOrDefault<int>() is < 1 or > 64)
            {
                result.AddError("--max-open-dumps must be from 1 to 64.");
            }
        });

        var callTimeLimit = new Option<int>("--call-time-limit")
        {
            Description = "Most seconds a request may work on a dump before it is stopped, because the runtime's DAC can loop on a damaged dump. An analysis stopped this way returns the rules that finished.",
            DefaultValueFactory = _ => HostSettings.DefaultCallTimeLimitSeconds,
        };
        callTimeLimit.Validators.Add(result =>
        {
            if (result.GetValueOrDefault<int>() is < 1 or > 86_400)
            {
                result.AddError("--call-time-limit must be from 1 to 86400 seconds.");
            }
        });

        var command = new Command("host", "Serve the desktop app's page over JSON-RPC on standard input and output, with one engine process per open dump (see docs/desktop.md).")
        {
            maxOpenDumps,
            callTimeLimit,
            noVerifyOption,
            symbolServerOption,
            symbolCacheOption,
            offlineOption,
        };
        command.Hidden = true;
        command.SetAction(parse =>
        {
            TextWriter log = TextWriter.Synchronized(_error);
            string? shellToken = _environment(HostProtocol.ShellTokenVariable);
            Environment.SetEnvironmentVariable(HostProtocol.ShellTokenVariable, null);
            var settings = new HostSettings
            {
                ShellToken = shellToken,
                LogFile = _environment(HostProtocol.ShellLogVariable) is { Length: > 0 } logFile ? logFile : null,
                Engine = CurrentEngine(),
                Rerun = Self(RerunCommand),
                Log = log.WriteLine,
                MaxOpenDumps = parse.GetValue(maxOpenDumps),
                CallTimeLimit = TimeSpan.FromSeconds(parse.GetValue(callTimeLimit)),
                VerifyDacSignature = !parse.GetValue(noVerifyOption),
                SymbolServers = parse.GetValue(symbolServerOption) is { Length: > 0 } servers ? servers : null,
                SymbolCache = parse.GetValue(symbolCacheOption)?.FullName,
                Offline = parse.GetValue(offlineOption),
            };
            HostServer.RunAsync(Console.OpenStandardInput(), Console.OpenStandardOutput(), settings, _runner, _cancellationToken).GetAwaiter().GetResult();
            return Success;
        });
        return command;
    }
}
