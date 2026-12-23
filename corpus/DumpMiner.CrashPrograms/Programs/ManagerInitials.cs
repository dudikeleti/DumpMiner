// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Runtime.CompilerServices;
using DumpMiner.CrashContract;

namespace DumpMiner.CrashPrograms.Staff;

/// <summary>An extension method is called on null, and crashes on its first line.</summary>
public sealed class ManagerInitialsProgram : CrashProgram
{
    private const string Method = "DumpMiner.CrashPrograms.Staff.EmployeeExtensions.Initials";

    private readonly List<Employee> _staff = [];

    public override string Name => "manager-initials";

    public override string Title => "The director has no manager, and the staff list prints the initials of everybody's manager.";

    public override CrashLabel Label { get; } = new(CrashLabel.NullReference, Method, MissingValue.Null,
        ValueSource.Argument("employee", Method).AsKey(),
        ValueSource.Field("DumpMiner.CrashPrograms.Staff.Employee.Manager"));

    public override void Arrange()
    {
        var director = new Employee("Ada", "Vermeer", manager: null);
        for (int i = 0; i < 30; i++)
        {
            _staff.Add(new Employee("First" + i, "Last" + i, i < 5 ? director : _staff[i % 5]));
        }

        _staff.Add(director);
    }

    public override void Repair() => _staff[^1].Manager = _staff[^1];

    public override void RepairDecoys() => _staff[^1].Nickname = "Ada";

    public override void Run()
    {
        foreach (Employee employee in _staff)
        {
            StaffList.Line(employee);
        }
    }
}

public sealed class Employee(string first, string last, Employee manager)
{
    public string First { get; } = first;

    public string Last { get; } = last;

    public string Nickname { get; set; }

    public Employee Manager { get; set; } = manager;
}

public static class EmployeeExtensions
{
    [MethodImpl(MethodImplOptions.NoInlining)]
    public static string Initials(this Employee employee) => employee.First[0] + "." + employee.Last[0] + ".";
}

public static class StaffList
{
    [MethodImpl(MethodImplOptions.NoInlining)]
    public static string Line(Employee employee) => employee.Initials() + " reports to " + employee.Manager.Initials();
}
