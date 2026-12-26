// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Globalization;
using System.Runtime.CompilerServices;
using System.Xml.Linq;

namespace DumpMiner.Corpus.Scenarios.Surveys;

/// <summary>A place that a surveyor measured.</summary>
internal readonly record struct Fix(float X, float Y);

/// <summary>The points of the survey that runs.</summary>
internal static class Field
{
    public static List<Fix> Points { get; } = [];
}

/// <summary>A file of measurements that somebody uploads.</summary>
internal sealed class Upload(string name, int size)
{
    /// <summary>The upload that the current request is about, for whatever it calls.</summary>
    public static AsyncLocal<Upload?> Current { get; } = new();

    public string Name { get; } = name;

    public byte[] Content { get; } = new byte[size];

    /// <summary>Takes an upload in. The first one starts the clean-up of old files, which goes on for ever.</summary>
    // The defect: the clean-up starts with the context of the request, which carries the upload along.
    [MethodImpl(MethodImplOptions.NoInlining)]
    public static async Task TakeInAsync(string name, int size)
    {
        Current.Value = new Upload(name, size);
        await Task.Yield();
        CleanUp.Running ??= CleanUp.RunAsync();
    }

    /// <summary>Takes an upload in and passes it on to an archive that does not answer yet.</summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    public static async Task ArchiveAsync(string name, int size, Task archive)
    {
        var upload = new Upload(name, size);
        Current.Value = upload;
        await archive.ConfigureAwait(false);
        GC.KeepAlive(upload.Content);
    }
}

/// <summary>Deletes old files.</summary>
internal static class CleanUp
{
    public static Task? Running { get; set; }

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static async Task RunAsync()
    {
        while (true)
        {
            await Task.Delay(TimeSpan.FromHours(1)).ConfigureAwait(false);
            GC.KeepAlive(Directory.GetCurrentDirectory());
        }
    }
}

/// <summary>Measurements that are stored together.</summary>
internal sealed class Batch(int number, int size)
{
    public int Number { get; } = number;

    public double[] Heights { get; } = new double[size / sizeof(double)];
}

/// <summary>A batch could not be stored.</summary>
internal sealed class StoreFailedException(string message, Batch batch) : Exception(message)
{
    public Batch Batch { get; } = batch;
}

/// <summary>Stores batches.</summary>
internal sealed class Store
{
    /// <summary>What went wrong last, for the status page.</summary>
    public Exception? LastError { get; private set; }

    /// <summary>The batch that is to be stored again.</summary>
    public Batch? Again { get; set; }

    public static Store Main { get; } = new();

    [MethodImpl(MethodImplOptions.NoInlining)]
    public void Save(Batch batch)
    {
        try
        {
            throw new StoreFailedException(string.Create(CultureInfo.InvariantCulture, $"Batch {batch.Number} has a height below the sea."), batch);
        }
        catch (StoreFailedException e)
        {
            // The defect: the status page shows the message, and the exception keeps the batch.
            LastError = e;
        }
    }
}

/// <summary>The map sheet that is worked on.</summary>
internal sealed class Sheet
{
    public static Sheet Current { get; } = new();

    /// <summary>The element with the sheet's title.</summary>
    public XElement? Title { get; private set; }

    /// <summary>The whole sheet, where it is still needed.</summary>
    public XDocument? Document { get; private set; }

    // The defect, unless the document is needed: an element leads to its parent, and so to all of the document.
    [MethodImpl(MethodImplOptions.NoInlining)]
    public void Open(int parcels, bool keepDocument)
    {
        var document = new XDocument(new XElement(
            "sheet",
            new XElement("title", "Harbour, north side"),
            new XElement("parcels", Enumerable.Range(0, parcels).Select(static i => new XElement("parcel", new XAttribute("number", i), i * 1.5)))));
        Title = document.Root!.Element("title");
        Document = keepDocument ? document : null;
    }
}
