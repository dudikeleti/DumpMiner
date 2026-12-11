// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.Diagnostics;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace DumpMiner.Engine;

/// <summary>
/// Keeps an engine from outliving the process that started it. A host that is killed cannot end its engines, and an
/// engine that is busy, or stuck in the runtime's DAC, does not notice that its input ended. On Windows the starting
/// process puts each engine in a job object that ends the engine when the starting process ends, however it ends. On
/// Linux and macOS the engine checks whether its parent process has changed, which happens when the parent ends.
/// </summary>
public static partial class EngineLifetime
{
    /// <summary>How often an engine on Linux or macOS checks that the process that started it still runs.</summary>
    private static readonly TimeSpan ParentCheckInterval = TimeSpan.FromMilliseconds(500);

    private static readonly Lazy<SafeJobHandle> Job = new(CreateJob);

    /// <summary>
    /// Ends this process as soon as the process that started it ends, on Linux and macOS; on Windows the starting
    /// process does it with a job object. The engine command calls this: nothing would read what the engine writes once
    /// its host is gone.
    /// </summary>
    public static void EndWithParent()
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        // The process this one belongs to now. A parent that ended before this line leaves the engine to end when its
        // input ends, which it then does at once, because the parent sent no requests.
        int parent = GetParentProcessId();
        var watch = new Thread(() =>
        {
            // A dedicated thread: rules can keep every thread-pool thread busy, and the DAC can hold one forever.
            while (GetParentProcessId() == parent)
            {
                Thread.Sleep(ParentCheckInterval);
            }

            // The process was handed to another parent, such as init, because its own ended. Killed, not failed fast: a
            // failure would leave a core dump or a crash report on systems that keep them.
            using Process self = Process.GetCurrentProcess();
            self.Kill();
        })
        {
            IsBackground = true,
            Name = "DumpMiner parent watch",
        };
        watch.Start();
    }

    /// <summary>
    /// On Windows, ends <paramref name="engine"/> when this process ends, however it ends. Elsewhere the engine does it
    /// itself (<see cref="EndWithParent"/>).
    /// </summary>
    /// <param name="engine">An engine this process started.</param>
    /// <param name="log">Receives a line when the engine could not be tied to this process.</param>
    internal static void TieToThisProcess(Process engine, Action<string> log)
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        // An engine that is not tied to this process still ends when its input ends, unless the DAC holds it.
        if (Job.Value.IsInvalid || !AssignProcessToJobObject(Job.Value, engine.SafeHandle))
        {
            log($"The analysis engine (process {engine.Id}) may outlive this process: it could not join a job object (Windows error {Marshal.GetLastPInvokeError()}).");
        }
    }

    // One job for every engine this process starts. Its handle is never closed: it closes when this process ends, and the
    // job then ends the engines in it.
    private static SafeJobHandle CreateJob()
    {
        SafeJobHandle job = CreateJobObjectW(0, 0);
        if (job.IsInvalid)
        {
            return job;
        }

        var limits = new JobObjectExtendedLimitInformation { LimitFlags = JobObjectLimitKillOnJobClose };
        if (!SetInformationJobObject(job, JobObjectExtendedLimitInformationClass, ref limits, (uint)Marshal.SizeOf<JobObjectExtendedLimitInformation>()))
        {
            job.Dispose();
            return new SafeJobHandle();
        }

        return job;
    }

    private const int JobObjectExtendedLimitInformationClass = 9;
    private const uint JobObjectLimitKillOnJobClose = 0x2000;

    [LibraryImport("libc", EntryPoint = "getppid")]
    private static partial int GetParentProcessId();

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static partial SafeJobHandle CreateJobObjectW(nint jobAttributes, nint name);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool SetInformationJobObject(SafeJobHandle job, int informationClass, ref JobObjectExtendedLimitInformation information, uint length);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool AssignProcessToJobObject(SafeJobHandle job, SafeProcessHandle process);

    [LibraryImport("kernel32.dll")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool CloseHandle(nint handle);

    /// <summary>JOBOBJECT_EXTENDED_LIMIT_INFORMATION, with its JOBOBJECT_BASIC_LIMIT_INFORMATION and IO_COUNTERS inline.</summary>
    [StructLayout(LayoutKind.Sequential)]
    private struct JobObjectExtendedLimitInformation
    {
        public long PerProcessUserTimeLimit;
        public long PerJobUserTimeLimit;
        public uint LimitFlags;
        public nuint MinimumWorkingSetSize;
        public nuint MaximumWorkingSetSize;
        public uint ActiveProcessLimit;
        public nuint Affinity;
        public uint PriorityClass;
        public uint SchedulingClass;
        public ulong ReadOperationCount;
        public ulong WriteOperationCount;
        public ulong OtherOperationCount;
        public ulong ReadTransferCount;
        public ulong WriteTransferCount;
        public ulong OtherTransferCount;
        public nuint ProcessMemoryLimit;
        public nuint JobMemoryLimit;
        public nuint PeakProcessMemoryUsed;
        public nuint PeakJobMemoryUsed;
    }

    private sealed class SafeJobHandle : SafeHandleZeroOrMinusOneIsInvalid
    {
        public SafeJobHandle()
            : base(ownsHandle: true)
        {
        }

        protected override bool ReleaseHandle() => CloseHandle(handle);
    }
}
