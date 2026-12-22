// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

namespace DumpMiner.Corpus.Scenarios.Clinic;

/// <summary>Holds the samples a laboratory works on, in trays: a type nested in a generic type, with async methods.</summary>
internal static class SampleRack<TSample>
    where TSample : class
{
    /// <summary>The trays the laboratory still works on, which it answers when it is done.</summary>
    public static readonly List<Tray> Open = [];

    /// <summary>A tray of samples. The defect: a tray that nobody put in <see cref="Open"/> is never answered.</summary>
    public sealed class Tray
    {
        private readonly TaskCompletionSource<TSample> _analysed = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public async Task<TSample> CollectAsync() => await _analysed.Task.ConfigureAwait(false);

        public async Task<string> PeekAsync()
        {
            TSample sample = await _analysed.Task.ConfigureAwait(false);
            return $"{sample} is ready";
        }
    }
}

/// <summary>Fills prescriptions, each named by a key.</summary>
internal interface IPrescriptions<TKey>
{
    Task<string> FillAsync(TKey prescription);
}

/// <summary>
/// Fills prescriptions through an async method that implements a generic interface explicitly. The defect: it asks the
/// wholesaler for what is not in stock and forgets the order.
/// </summary>
internal sealed class Pharmacy : IPrescriptions<int>
{
    async Task<string> IPrescriptions<int>.FillAsync(int prescription)
    {
        var delivered = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        string medicine = await delivered.Task.ConfigureAwait(false);
        return $"{prescription}: {medicine}";
    }
}

/// <summary>Admits patients once a bed is free. The defect: nothing tells it when one is.</summary>
internal class Intake
{
    private readonly TaskCompletionSource<int> _bed = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public virtual async Task<int> AdmitAsync(string patient)
    {
        int bed = await _bed.Task.ConfigureAwait(false);
        return bed;
    }
}

/// <summary>Admits patients for surgery: overrides an async method and awaits the one it overrides.</summary>
internal sealed class SurgicalIntake : Intake
{
    public override async Task<int> AdmitAsync(string patient)
    {
        int bed = await base.AdmitAsync(patient).ConfigureAwait(false);
        return bed + 100;
    }
}

/// <summary>A round of a ward, whose notes are saved when it is disposed. The defect: nothing says that they are saved.</summary>
internal sealed class WardRound : IAsyncDisposable
{
    private readonly TaskCompletionSource _saved = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public int Patients { get; set; }

    public async ValueTask DisposeAsync()
    {
        await _saved.Task.ConfigureAwait(false);
        Patients = 0;
    }

    /// <summary>Visits a ward: the call waits at the end of <c>await using</c>.</summary>
    public static async Task<int> VisitAsync(int patients)
    {
        await using var round = new WardRound { Patients = patients };
        return round.Patients;
    }
}

/// <summary>Moves records to and from the archive, through a continuation of the archive's answer.</summary>
internal static class Archive
{
    /// <summary>The records that the archive still has to send.</summary>
    public static readonly Dictionary<string, TaskCompletionSource<byte[]>> Expected = [];

    /// <summary>The defect: the source of the answer is dropped.</summary>
    public static async Task<int> StoreAsync(string record)
    {
        var stored = new TaskCompletionSource<string>(record, TaskCreationOptions.RunContinuationsAsynchronously);
        return await stored.Task.ContinueWith(static t => t.Result.Length, TaskScheduler.Default).ConfigureAwait(false);
    }

    public static async Task<int> RestoreAsync(string record)
    {
        var sent = new TaskCompletionSource<byte[]>(TaskCreationOptions.RunContinuationsAsynchronously);
        Expected[record] = sent;
        return await sent.Task.ContinueWith(static t => t.Result.Length, TaskScheduler.Default).ConfigureAwait(false);
    }
}

/// <summary>Invites and reminds patients, several at a time.</summary>
internal static class Screening
{
    private static int s_asked;

    public static int Asked => Volatile.Read(ref s_asked);

    public static async Task InviteAllAsync(int patients) =>
        await Parallel.ForEachAsync(Enumerable.Range(0, patients), AllAtOnce(patients), static (patient, _) => new ValueTask(InviteAsync(patient))).ConfigureAwait(false);

    public static async Task RemindAllAsync(int patients) =>
        await Parallel.ForEachAsync(Enumerable.Range(0, patients), AllAtOnce(patients), static (patient, _) => new ValueTask(RemindAsync(patient))).ConfigureAwait(false);

    private static ParallelOptions AllAtOnce(int patients) => new() { MaxDegreeOfParallelism = patients };

    /// <summary>The defect: the patient's answer is never delivered.</summary>
    private static async Task InviteAsync(int patient)
    {
        var answer = new TaskCompletionSource<bool>(patient, TaskCreationOptions.RunContinuationsAsynchronously);
        Interlocked.Increment(ref s_asked);
        await answer.Task.ConfigureAwait(false);
    }

    private static async Task RemindAsync(int patient)
    {
        Interlocked.Increment(ref s_asked);
        await Task.Delay(TimeSpan.FromHours(1) + TimeSpan.FromSeconds(patient)).ConfigureAwait(false);
    }
}

/// <summary>Asks a specialist, but only waits so long for the answer.</summary>
internal static class Consult
{
    public static async Task<bool> OpinionWithinAsync(TimeSpan time)
    {
        using var answered = new CancellationTokenSource();
        Task<string> opinion = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously).Task;
        bool inTime = await Task.WhenAny(opinion, Task.Delay(time, answered.Token)).ConfigureAwait(false) == opinion;
        await answered.CancelAsync().ConfigureAwait(false);
        return inTime;
    }
}

/// <summary>Reads scans that a thread of the scanner delivers.</summary>
internal static class Imaging
{
    public static async Task<int> ScanAsync(Task<int> slices) => await slices.ConfigureAwait(false) * 2;
}

/// <summary>A cabinet of medicines, restocked and closed by one call at a time.</summary>
internal sealed class Cabinet : IAsyncDisposable
{
    private readonly SemaphoreSlim _key = new(1, 1);
    private int _boxes;

    public static Cabinet Instance { get; } = new();

    public async Task RestockAsync(TimeSpan time)
    {
        await _key.WaitAsync().ConfigureAwait(false);
        try
        {
            await Task.Delay(time).ConfigureAwait(false);
            _boxes++;
        }
        finally
        {
            _key.Release();
        }
    }

    public async ValueTask DisposeAsync()
    {
        await _key.WaitAsync().ConfigureAwait(false);
        try
        {
            _boxes = 0;
        }
        finally
        {
            _key.Release();
        }
    }
}
