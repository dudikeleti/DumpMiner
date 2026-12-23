// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Runtime.CompilerServices;
using DumpMiner.CrashContract;

namespace DumpMiner.CrashPrograms.OnCall;

/// <summary>A condition chooses which of two fields is used, and only the chosen one is null.</summary>
public sealed class OnCallContactProgram : CrashProgram
{
    private readonly List<ServiceSite> _sites = [];

    public override string Name => "on-call-contact";

    public override string Title => "An urgent alert goes to a site's pager, which this site does not have.";

    public override CrashLabel Label { get; } = new(CrashLabel.NullReference, "DumpMiner.CrashPrograms.OnCall.Alerts.NumberFor", MissingValue.Null,
        ValueSource.Field("DumpMiner.CrashPrograms.OnCall.ServiceSite.Pager").AsKey());

    public override void Arrange()
    {
        for (int i = 0; i < 20; i++)
        {
            _sites.Add(new ServiceSite { Name = "Site " + i, Office = new Phone { Number = "020-" + i }, Pager = i == 6 ? null : new Phone { Number = "06-" + i } });
        }
    }

    public override void Repair() => _sites[6].Pager = _sites[6].Office;

    public override void RepairDecoys() => _sites[6].Home = _sites[6].Office;

    public override void Run()
    {
        foreach (ServiceSite site in _sites)
        {
            Alerts.NumberFor(site, urgent: false);
            Alerts.NumberFor(site, urgent: true);
        }
    }
}

public sealed class Phone
{
    public string Number { get; set; }
}

public sealed class ServiceSite
{
    public string Name { get; set; }

    public Phone Home { get; set; }

    public Phone Office { get; set; }

    public Phone Pager { get; set; }
}

public static class Alerts
{
    [MethodImpl(MethodImplOptions.NoInlining)]
    public static string NumberFor(ServiceSite site, bool urgent) => site.Name + ": " + (urgent ? site.Pager : site.Office).Number;
}
