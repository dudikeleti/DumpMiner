// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using System.Reflection;
using System.Runtime.CompilerServices;

namespace DumpMiner.Corpus.Scenarios.DeedArchive;

/// <summary>What the archive knows of a deed. It keeps the response, to read the deed itself when somebody asks for it.</summary>
internal sealed class Deed(int number, HttpResponseMessage response)
{
    public int Number { get; } = number;

    public DateTimeOffset? LastChange { get; } = response.Content.Headers.LastModified;

    public Task<string> ReadAsync() => response.Content.ReadAsStringAsync();
}

/// <summary>Asks the store about deeds, over the few connections that it may have.</summary>
internal sealed class DeedCatalog(HttpClient store)
{
    private readonly ConcurrentDictionary<int, Deed> _known = [];

    public int Known => _known.Count;

    /// <summary>Looks at the headers of the answer only, and keeps its connection, which is the defect.</summary>
    public async Task LookUpAsync(Uri deeds, int number)
    {
        HttpResponseMessage response = await store.GetAsync(new Uri(deeds, Path(number)), HttpCompletionOption.ResponseHeadersRead).ConfigureAwait(false);
        _known[number] = new Deed(number, response);
    }

    /// <summary>Reads the whole deed, and gives the connection back.</summary>
    public async Task<int> MeasureAsync(Uri deeds, int number)
    {
        using HttpResponseMessage response = await store.GetAsync(new Uri(deeds, Path(number)), HttpCompletionOption.ResponseHeadersRead).ConfigureAwait(false);
        string text = await response.Content.ReadAsStringAsync().ConfigureAwait(false);
        return text.Length;
    }

    private static string Path(int number) => string.Create(CultureInfo.InvariantCulture, $"stream/{number}");
}

/// <summary>Other programs that the archive starts.</summary>
internal static class Tools
{
    /// <summary>Waits for the program to end and reads what it wrote after that, which is the defect.</summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    public static async Task<string> ListAsync(Process program)
    {
        await program.WaitForExitAsync().ConfigureAwait(false);
        return await program.StandardOutput.ReadToEndAsync().ConfigureAwait(false);
    }

    /// <summary>The same without async.</summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    public static string Check(Process program)
    {
        program.WaitForExit();
        return program.StandardOutput.ReadToEnd();
    }

    /// <summary>Reads what the program writes while it waits for it to end.</summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    public static async Task<int> CountAsync(Process program)
    {
        int lines = 0;
        program.OutputDataReceived += (_, line) => lines += line.Data is null ? 0 : 1;
        program.BeginOutputReadLine();
        await program.WaitForExitAsync().ConfigureAwait(false);
        return lines;
    }

    /// <summary>
    /// This program again, which writes the given number of lines and then waits for its input to end, as it does when the
    /// process that started it is gone.
    /// </summary>
    public static Process Start(int lines)
    {
        string host = Environment.ProcessPath!;
        var start = new ProcessStartInfo(host) { RedirectStandardInput = true, RedirectStandardOutput = true, UseShellExecute = false };
        if (System.IO.Path.GetFileNameWithoutExtension(host) == "dotnet")
        {
            start.ArgumentList.Add(Assembly.GetEntryAssembly()!.Location);
        }

        start.ArgumentList.Add("lines");
        start.ArgumentList.Add(lines.ToString(CultureInfo.InvariantCulture));
        return Process.Start(start)!;
    }

    /// <summary>What the started program does.</summary>
    public static int Write(int lines)
    {
        try
        {
            for (int i = 0; i < lines; i++)
            {
                Console.Out.WriteLine(string.Create(CultureInfo.InvariantCulture, $"deed {i:D8} is in box {i % 97:D4} of the archive"));
            }

            Console.Out.Flush();
            _ = Console.In.ReadToEnd();
        }
        catch (IOException)
        {
            // Nobody listens any more.
        }

        return 0;
    }
}
