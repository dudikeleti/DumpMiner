// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

namespace DumpMiner.Cli;

/// <summary>A file that <c>--output</c> names.</summary>
internal static class OutputFile
{
    // One second in all.
    private const int MaxTries = 11;

    /// <summary>
    /// Writes the text beside the target and moves it over, so a link at the output path is replaced, never the file it points
    /// to, which could be the dump itself. Returns why that failed; null when the file is written.
    /// </summary>
    public static string? Write(FileInfo output, string text) => Write(output, text, static (source, target) => File.Move(source, target, overwrite: true));

    internal static string? Write(FileInfo output, string text, Action<string, string> move)
    {
        string temporary = Path.Combine(output.DirectoryName ?? ".", $".{output.Name}.{Path.GetRandomFileName()}");
        try
        {
            File.WriteAllText(temporary, text + Environment.NewLine);
            Move(temporary, output.FullName, move);
            return null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            try
            {
                File.Delete(temporary);
            }
            catch (Exception cleanup) when (cleanup is IOException or UnauthorizedAccessException)
            {
                // The move failed and so did the cleanup; the first error is the one to report.
            }

            return ex.Message;
        }
    }

    // macOS sometimes says of a file that was just written that it isn't there, and finds it a moment later. The Go toolchain
    // tries again for the same reason (cmd/internal/robustio).
    private static void Move(string temporary, string target, Action<string, string> move)
    {
        for (int tries = 1; ; tries++)
        {
            try
            {
                move(temporary, target);
                return;
            }
            catch (FileNotFoundException ex)
            {
                // The exception of .NET names the target, which need not be there.
                if (!File.Exists(temporary))
                {
                    throw new IOException($"The text was written to {temporary} first, and that file is gone.", ex);
                }

                if (tries == MaxTries)
                {
                    throw new IOException($"The text was written to {temporary} first, and the system does not find that file to rename it.", ex);
                }

                Thread.Sleep(1 << (tries - 1));
            }
        }
    }
}
