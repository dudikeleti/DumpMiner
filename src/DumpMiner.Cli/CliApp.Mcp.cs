// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.CommandLine;
using DumpMiner.Analysis;
using DumpMiner.Engine;
using DumpMiner.Mcp;

namespace DumpMiner.Cli;

/// <summary>The <c>mcp</c> command, which serves DumpMiner to AI agents, and the <c>engine</c> command it starts per dump.</summary>
internal sealed partial class CliApp
{
    private const string EngineCommand = "engine";

    private Command CreateMcp(Option<bool> noVerifyOption, Option<Uri[]> symbolServerOption, Option<DirectoryInfo?> symbolCacheOption, Option<bool> offlineOption, Option<DirectoryInfo?> programOption)
    {
        var includePaths = new Option<bool>("--include-paths")
        {
            Description = "Keep file paths in results. By default the dump's, runtime's and DAC's paths become file names and other paths become <path>, because they can contain user and machine names.",
        };
        var includeExceptionMessages = new Option<bool>("--include-exception-messages")
        {
            Description = "Include exception messages in results. They are text from the process's memory and can contain personal data or secrets.",
        };
        var includeObjectContents = new Option<bool>("--include-object-contents")
        {
            Description = "Include the text of strings and the elements of arrays of numbers, characters and Booleans in get_object results. They are the process's data and can contain passwords, tokens and personal data.",
        };
        var writeFilesTo = new Option<DirectoryInfo?>("--write-files-to")
        {
            Description = "Let tools write files into this folder: extract_modules writes a dump's modules, each call into a new folder inside it, and save_object writes objects into a folder for each dump. Without it, no tool writes files.",
        };
        var allowReproduce = new Option<bool>("--allow-reproduce")
        {
            Description = "Offer reproduce_exception, which runs the program's code from a dump again in a sandbox (Linux: no network, no file writes outside an empty temporary folder, no other processes). Without it, no tool runs code from a dump.",
        };
        var maxOpenDumps = new Option<int>("--max-open-dumps")
        {
            Description = "Most dumps open at once, each in its own engine process; opening another closes the one used least recently.",
            DefaultValueFactory = _ => McpServerSettings.DefaultMaxOpenDumps,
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
            Description = "Most seconds a tool call may work on a dump before it is stopped, because the runtime's DAC can loop on a damaged dump. An analysis stopped this way returns the rules that finished.",
            DefaultValueFactory = _ => McpServerSettings.DefaultCallTimeLimitSeconds,
        };
        callTimeLimit.Validators.Add(result =>
        {
            if (result.GetValueOrDefault<int>() is < 1 or > 86_400)
            {
                result.AddError("--call-time-limit must be from 1 to 86400 seconds.");
            }
        });

        var command = new Command("mcp", "Serve DumpMiner to AI agents over the Model Context Protocol on standard input and output. Each open dump is analysed in its own engine process, so a dump that crashes the runtime's DAC does not stop the server.")
        {
            includePaths,
            includeExceptionMessages,
            includeObjectContents,
            writeFilesTo,
            allowReproduce,
            maxOpenDumps,
            callTimeLimit,
            noVerifyOption,
            symbolServerOption,
            symbolCacheOption,
            offlineOption,
            programOption,
        };
        command.SetAction(parse =>
        {
            // The folder is created now, so a folder that cannot be written to stops the server before an agent uses it.
            DirectoryInfo? filesFolder = parse.GetValue(writeFilesTo);
            if (filesFolder is not null)
            {
                try
                {
                    filesFolder.Create();
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    return Fail(ErrorCode.OutputNotWritable, $"Cannot write files into {filesFolder.FullName}: {ex.Message}", "Choose a folder you can write to.", json: false);
                }
            }

            TextWriter log = TextWriter.Synchronized(_error);
            var settings = new McpServerSettings
            {
                Engine = CurrentEngine(),
                Log = log.WriteLine,
                IncludePaths = parse.GetValue(includePaths),
                IncludeExceptionMessages = parse.GetValue(includeExceptionMessages),
                IncludeObjectContents = parse.GetValue(includeObjectContents),
                WriteFilesTo = filesFolder?.FullName,
                Rerun = parse.GetValue(allowReproduce) ? Self(RerunCommand) : null,
                MaxOpenDumps = parse.GetValue(maxOpenDumps),
                CallTimeLimit = TimeSpan.FromSeconds(parse.GetValue(callTimeLimit)),
                VerifyDacSignature = !parse.GetValue(noVerifyOption),
                SymbolServers = parse.GetValue(symbolServerOption) is { Length: > 0 } servers ? servers : null,
                SymbolCache = parse.GetValue(symbolCacheOption)?.FullName,
                Offline = parse.GetValue(offlineOption),
                ProgramFolder = parse.GetValue(programOption)?.FullName,
            };
            DumpMinerMcpServer.RunAsync(Console.OpenStandardInput(), Console.OpenStandardOutput(), settings, _cancellationToken).GetAwaiter().GetResult();
            return Success;
        });
        return command;
    }

    private Command CreateEngine()
    {
        var command = new Command(EngineCommand, "Run the analysis engine for one dump over JSON-RPC on standard input and output, for the MCP server and the desktop app (see docs/engine.md).")
        {
            Hidden = true,
        };
        command.SetAction(_ =>
        {
            EngineLifetime.EndWithParent();
            EngineServer.RunAsync(Console.OpenStandardInput(), Console.OpenStandardOutput(), TextWriter.Synchronized(_error), _environment, _runner, _cancellationToken).GetAwaiter().GetResult();
            return Success;
        });
        return command;
    }

    /// <summary>
    /// This executable with the engine command: <c>dumpminer engine</c>, or <c>dotnet dumpminer.dll engine</c> when
    /// the .NET host runs it. When another program hosts DumpMiner, as a test does, the <c>dumpminer</c> executable
    /// next to this assembly.
    /// </summary>
    internal static EngineLaunch CurrentEngine() => Self(EngineCommand);

    /// <summary>How to start this tool again with <paramref name="command"/>, as the running process was started.</summary>
    internal static EngineLaunch Self(string command)
    {
        string process = Environment.ProcessPath ?? throw new InvalidOperationException("The path of the running executable is unknown.");
        string assembly = typeof(CliApp).Assembly.Location;
        string name = Path.GetFileNameWithoutExtension(assembly);
        if (Path.GetFileNameWithoutExtension(process).Equals(name, StringComparison.OrdinalIgnoreCase))
        {
            return new EngineLaunch(process, [command]);
        }

        if (Path.GetFileNameWithoutExtension(process).Equals("dotnet", StringComparison.OrdinalIgnoreCase))
        {
            return new EngineLaunch(process, [assembly, command]);
        }

        string appHost = Path.Combine(Path.GetDirectoryName(assembly)!, OperatingSystem.IsWindows() ? $"{name}.exe" : name);
        return File.Exists(appHost)
            ? new EngineLaunch(appHost, [command])
            : throw new InvalidOperationException($"The {name} executable is not next to {assembly}, so it cannot be started again.");
    }
}
