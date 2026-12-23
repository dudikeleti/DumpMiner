// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Diagnostics.CodeAnalysis;
using System.Runtime.CompilerServices;
using DumpMiner.CrashContract;

namespace DumpMiner.CrashPrograms.Tenants;

/// <summary>The program's own guard, which throws through a helper: two methods below the one that passed the null.</summary>
public sealed class TenantGuardProgram : CrashProgram
{
    private const string Method = "DumpMiner.CrashPrograms.Tenants.JobQueue.Enqueue";

    private readonly JobQueue _queue = new();
    private readonly List<JobRequest> _requests = [];

    public override string Name => "tenant-guard";

    public override string Title => "A request without a tenant is queued, and the queue's guard rejects it.";

    public override bool HeldOut => true;

    public override CrashLabel Label { get; } = new(CrashLabel.ArgumentNull, Method, MissingValue.Null,
        ValueSource.Argument("value", "DumpMiner.CrashPrograms.Tenants.Guard.NotNull"),
        ValueSource.Argument("tenant", Method).AsKey(),
        ValueSource.Field("DumpMiner.CrashPrograms.Tenants.JobRequest.Tenant"));

    public override void Arrange()
    {
        for (int i = 0; i < 26; i++)
        {
            _requests.Add(new JobRequest { Kind = "export", Tenant = i == 25 ? null : new Tenant { Id = i } });
        }
    }

    public override void Repair() => _requests[25].Tenant = _requests[0].Tenant;

    public override void RepairDecoys() => _requests[25].Note = "from the console";

    public override void Run()
    {
        foreach (JobRequest request in _requests)
        {
            JobIntake.Accept(_queue, request);
        }
    }
}

public sealed class Tenant
{
    public int Id { get; set; }
}

public sealed class JobRequest
{
    public string Kind { get; set; }

    public string Note { get; set; }

    public Tenant Tenant { get; set; }
}

public static class Guard
{
    [MethodImpl(MethodImplOptions.NoInlining)]
    public static T NotNull<T>(T value, string name)
        where T : class
    {
        if (value is null)
        {
            Fail(name);
        }

        return value;
    }

    [DoesNotReturn]
    private static void Fail(string name) => throw new ArgumentNullException(name);
}

public sealed class JobQueue
{
    private int _queued;

    [MethodImpl(MethodImplOptions.NoInlining)]
    public void Enqueue(string kind, Tenant tenant)
    {
        Guard.NotNull(kind, nameof(kind));
        _queued += Guard.NotNull(tenant, nameof(tenant)).Id;
    }
}

public static class JobIntake
{
    [MethodImpl(MethodImplOptions.NoInlining)]
    public static void Accept(JobQueue queue, JobRequest request)
    {
        queue.Enqueue(request.Kind, request.Tenant);
        request.Note ??= "queued";
    }
}
