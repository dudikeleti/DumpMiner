// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Runtime.CompilerServices;
using DumpMiner.CrashContract;

namespace DumpMiner.CrashPrograms.RepairJobs;

/// <summary>Objects that are used by the method that made them, before or after they get the value.</summary>
public sealed class RepairJobsProgram : UsageProgram
{
    private const string At = "DumpMiner.CrashPrograms.RepairJobs";

    private Job _job;

    public override string Name => "repair-jobs";

    public override string Title => "A repair was opened without a mechanic, and starting it calls one.";

    public override CrashLabel Label { get; } = new(CrashLabel.NullReference, At + ".Workshop.Start", MissingValue.Null,
        ValueSource.Field(At + ".Job.Mechanic").AsKey());

    public override IReadOnlyList<MemberUse> Uses =>
    [
        new(At + ".Workshop.Finish", static () => Workshop.Finish(Jobs.Open("a"))),
        new(At + ".Workshop.IsStaffed", static () => Workshop.IsStaffed(Jobs.Open("a"))),
        new(At + ".Jobs.OpenLike", static () => Jobs.OpenLike("a", Jobs.Open("b"))),
        new(At + ".Jobs.OpenStrict", static () => Jobs.OpenStrict("a", null)),
        new(At + ".Jobs.OpenAndCall", static () => Jobs.OpenAndCall("a")),
    ];

    public override IReadOnlyList<MemberChange> Sets =>
    [
        new(At + ".Job..ctor", static () => Jobs.OpenFor("a", new Mechanic("Ann")).Mechanic),
        new(At + ".Jobs.OpenLike", static () => Jobs.OpenLike("a", Staffed()).Mechanic),
        new(At + ".Jobs.OpenStaffed", static () => Jobs.OpenStaffed("a").Mechanic),
        new(At + ".Jobs.OpenOrFindOne", static () => Jobs.OpenOrFindOne("a").Mechanic),
        new(At + ".Workshop.Assign", static () => { Job job = Jobs.Open("a"); Workshop.Assign(job); return job.Mechanic; }),
    ];

    public override IReadOnlyList<MemberChange> Makes =>
    [
        new(At + ".Jobs.Open", static () => Jobs.Open("a").Mechanic),
        new(At + ".Jobs.OpenFor", static () => Jobs.OpenFor("a", new Mechanic("Ann")).Mechanic),
        new(At + ".Jobs.OpenAndStart", static () => Started(static () => Jobs.OpenAndStart("a"))),
        new(At + ".Jobs.OpenAndCall", static () => Started(static () => Jobs.OpenAndCall("a"))),
        new(At + ".Jobs.OpenLike", static () => Jobs.OpenLike("a", Staffed()).Mechanic),
        new(At + ".Jobs.OpenAfter", static () => Jobs.OpenAfter("a", Staffed()).Mechanic),
        new(At + ".Jobs.OpenStrict", static () => Jobs.OpenStrict("a", new Mechanic("Ann")).Mechanic),
        new(At + ".Jobs.OpenStaffed", static () => Jobs.OpenStaffed("a").Mechanic),
        new(At + ".Jobs.OpenAssigned", static () => Jobs.OpenAssigned("a").Mechanic),
        new(At + ".Jobs.OpenOrFindOne", static () => Jobs.OpenOrFindOne("a").Mechanic),
    ];

    public override void Arrange() => _job = Jobs.Open("brakes");

    public override void Repair() => _job.Mechanic = new Mechanic("Ann");

    public override void RepairDecoys() => _job.Bay = "2";

    public override void Run() => Workshop.Start(_job);

    private static Job Staffed() => Jobs.OpenFor("b", new Mechanic("Ann"));

    // The job that a method opened, or nothing when starting it failed for its missing mechanic.
    private static Job Started(Func<Job> open)
    {
        try
        {
            return open();
        }
        catch (NullReferenceException)
        {
            return null;
        }
    }
}

public sealed class Mechanic(string name)
{
    public string Name { get; } = name;

    public int Calls { get; private set; }

    [MethodImpl(MethodImplOptions.NoInlining)]
    public void Call() => Calls++;
}

public sealed class Job
{
    public Job(string name, Mechanic mechanic)
    {
        Name = name;
        Mechanic = mechanic;
    }

    public Job(string name)
        : this(name, null)
    {
    }

    public string Name { get; }

    public string Bay { get; set; }

    public Mechanic Mechanic { get; set; }
}

public static class Workshop
{
    [MethodImpl(MethodImplOptions.NoInlining)]
    public static void Start(Job job)
    {
        job.Mechanic.Call();
        job.Bay ??= "1";
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static string Finish(Job job) => job.Mechanic.Name + " finished " + job.Name;

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static bool IsStaffed(Job job) => job.Mechanic != null;

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static void Assign(Job job) => job.Mechanic = new Mechanic("Bob");
}

public static class Jobs
{
    [MethodImpl(MethodImplOptions.NoInlining)]
    public static Job Open(string name) => new(name);

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static Job OpenFor(string name, Mechanic mechanic) => new(name, mechanic);

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static Job OpenAndStart(string name)
    {
        var job = new Job(name, null);
        Workshop.Start(job);
        return job;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static Job OpenAndCall(string name)
    {
        var job = new Job(name) { Bay = "3" };
        job.Mechanic.Call();
        return job;
    }

    // The new job has no mechanic yet when the other one's is asked for, and has one at the end.
    [MethodImpl(MethodImplOptions.NoInlining)]
    public static Job OpenLike(string name, Job other)
    {
        var job = new Job(name);
        string mechanic = other.Mechanic.Name;
        job.Mechanic = new Mechanic(mechanic);
        return job;
    }

    // The same, where a method that is called asks for the other's.
    [MethodImpl(MethodImplOptions.NoInlining)]
    public static Job OpenAfter(string name, Job other)
    {
        var job = new Job(name, null);
        Workshop.Start(other);
        Workshop.Assign(job);
        return job;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static Job OpenStrict(string name, Mechanic mechanic)
    {
        var job = new Job(name, mechanic);
        return job.Mechanic == null ? throw new ArgumentException("A job needs a mechanic.", nameof(mechanic)) : job;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static Job OpenStaffed(string name)
    {
        var job = new Job(name, null);
        if (!Workshop.IsStaffed(job))
        {
            job.Mechanic = new Mechanic("Bob");
        }

        Workshop.Start(job);
        return job;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static Job OpenAssigned(string name)
    {
        var job = new Job(name);
        Workshop.Assign(job);
        Workshop.Start(job);
        return job;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static Job OpenOrFindOne(string name)
    {
        var job = new Job(name, null);
        try
        {
            Workshop.Start(job);
        }
        catch (NullReferenceException)
        {
            job.Mechanic = new Mechanic("Bob");
        }

        return job;
    }
}
