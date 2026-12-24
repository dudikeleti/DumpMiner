// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Runtime.CompilerServices;
using DumpMiner.CrashContract;

namespace DumpMiner.CrashPrograms.Jobs;

/// <summary>An iterator method crashes between two of its results.</summary>
public sealed class NightlyJobsProgram : CrashProgram
{
    private readonly List<Job> _jobs = [];

    public override string Name => "nightly-jobs";

    public override string Title => "A job that only runs by hand has no schedule, and the list of nightly jobs reads every schedule.";

    public override bool HeldOut => true;

    public override CrashLabel Label { get; } = new(CrashLabel.NullReference, "DumpMiner.CrashPrograms.Jobs.JobList.Nightly", MissingValue.Null,
        ValueSource.Field("DumpMiner.CrashPrograms.Jobs.Job.Schedule").AsKey());

    public override void Arrange()
    {
        for (int i = 0; i < 22; i++)
        {
            _jobs.Add(new Job { Name = "Job " + i, Schedule = i == 14 ? null : new Schedule { Hour = i } });
        }
    }

    public override void Repair() => _jobs[14].Schedule = new Schedule { Hour = 2 };

    public override void RepairDecoys() => _jobs[14].LastResult = "ok";

    public override void Run()
    {
        int nightly = 0;
        foreach (string name in JobList.Nightly(_jobs, before: 6))
        {
            nightly += name.Length;
        }
    }
}

public sealed class Schedule
{
    public int Hour { get; set; }
}

public sealed class Job
{
    public string Name { get; set; }

    public string LastResult { get; set; }

    public Schedule Schedule { get; set; }
}

public static class JobList
{
    [MethodImpl(MethodImplOptions.NoInlining)]
    public static IEnumerable<string> Nightly(IEnumerable<Job> jobs, int before)
    {
        foreach (Job job in jobs)
        {
            if (job.Schedule.Hour < before)
            {
                yield return job.Name;
            }
        }
    }
}
