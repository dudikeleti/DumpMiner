// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Runtime.CompilerServices;
using DumpMiner.CrashContract;

namespace DumpMiner.CrashPrograms.PatientDoctors;

/// <summary>A property in the middle of a chain, checked or not at each step of it.</summary>
public sealed class PatientDoctorsProgram : UsageProgram
{
    private const string At = "DumpMiner.CrashPrograms.PatientDoctors";

    private Visit _visit;

    public override string Name => "patient-doctors";

    public override string Title => "A new patient has no doctor yet, and the visit's letter is addressed to the doctor's clinic.";

    public override bool HeldOut => true;

    public override CrashLabel Label { get; } = new(CrashLabel.NullReference, At + ".Letters.Address", MissingValue.Null,
        ValueSource.Field(At + ".Patient.Doctor").AsKey());

    public override IReadOnlyList<MemberUse> Uses =>
    [
        new(At + ".Letters.Copy", static () => Letters.Copy(New())),
        new(At + ".Letters.CityOrNone", static () => Letters.CityOrNone(New())),
        new(At + ".Letters.PatientChecked", static () => Letters.PatientChecked(New())),
        new(At + ".Letters.ClinicChecked", static () => Letters.ClinicChecked(New())),
        new(At + ".Letters.WholeChain", static () => Letters.WholeChain(New())),
        new(At + ".Letters.Walk", static () => Letters.Walk([New(), New()])),
        new(At + ".Letters.Finally", static () => Letters.Finally(New())),
        new(At + ".Letters.Together", static () => Letters.Together(New())),
        new(At + ".Reception.Transfer", static () => Reception.Transfer(New().Patient, New().Patient)),
        new(At + ".Reception.IsKnown", static () => Reception.IsKnown(New().Patient)),
    ];

    public override IReadOnlyList<MemberChange> Sets =>
    [
        new(At + ".Reception.Assign", static () => { Patient patient = New().Patient; Reception.Assign(patient, "Ada"); return patient.Doctor; }),
        new(At + ".Reception.Transfer", static () => { Patient patient = New().Patient; Reception.Transfer(patient, New().Patient); return patient.Doctor; }),
    ];

    public override IReadOnlyList<MemberChange> Makes => [new(At + ".Reception.Register", static () => Reception.Register("Eve").Patient.Doctor)];

    public override void Arrange() => _visit = New();

    public override void Repair() => _visit.Patient.Doctor = new Doctor { Name = "Ada" };

    public override void RepairDecoys() => _visit.Patient.Phone = "555-0199";

    public override void Run() => Letters.Address(_visit);

    private static Visit New() => Reception.Register("Eve");
}

public sealed class Clinic
{
    public string City { get; init; } = "Utrecht";
}

public sealed class Doctor
{
    public string Name { get; init; }

    public Clinic Clinic { get; init; } = new();
}

public sealed class Patient
{
    public string Name { get; init; }

    public string Phone { get; set; }

    public Doctor Doctor { get; set; }
}

public sealed class Visit
{
    public Patient Patient { get; init; }

    public int Room { get; init; }
}

public static class Reception
{
    [MethodImpl(MethodImplOptions.NoInlining)]
    public static Visit Register(string name)
    {
        var patient = new Patient { Name = name };
        return new Visit { Patient = patient, Room = 4 };
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static void Assign(Patient patient, string doctor) => patient.Doctor = new Doctor { Name = doctor };

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static void Transfer(Patient patient, Patient from) => patient.Doctor = from.Doctor;

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static bool IsKnown(Patient patient) => patient.Doctor != null || patient.Phone != null;
}

public static class Letters
{
    [MethodImpl(MethodImplOptions.NoInlining)]
    public static string Address(Visit visit) => visit.Patient.Name + ", " + visit.Patient.Doctor.Clinic.City;

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static string Copy(Visit visit)
    {
        Patient patient = visit.Patient;
        Doctor doctor = patient.Doctor;
        return patient.Name + " to " + doctor.Name;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static string CityOrNone(Visit visit) => visit.Patient.Doctor?.Clinic.City ?? "none";

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static string PatientChecked(Visit visit) => visit.Patient != null ? visit.Patient.Doctor.Name : "";

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static string ClinicChecked(Visit visit) => visit.Patient.Doctor.Clinic is { } clinic ? clinic.City : "";

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static bool WholeChain(Visit visit) => visit is { Patient.Doctor.Clinic.City.Length: > 3 };

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static string Walk(IReadOnlyList<Visit> visits)
    {
        string names = "";
        for (int i = visits.Count - 1; i >= 0; i--)
        {
            if (visits[i].Patient.Doctor is not Doctor doctor)
            {
                continue;
            }

            names += doctor.Name;
        }

        return names;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static string Finally(Visit visit)
    {
        string text = "";
        try
        {
            text = visit.Patient.Doctor.Name;
        }
        finally
        {
            Console.Out.Write("");
        }

        return text;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static string Together(Visit visit)
    {
        (Doctor doctor, int room) = (visit.Patient.Doctor, visit.Room);
        if (room == 0 || doctor == null)
        {
            return "waiting";
        }

        return doctor.Name + room;
    }
}
