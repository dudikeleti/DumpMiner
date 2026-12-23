// Copyright (c) Dudi Keleti and DumpMiner contributors.
// SPDX-License-Identifier: Apache-2.0

using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using DumpMiner.Engine;
using Microsoft.Win32.SafeHandles;

namespace DumpMiner.Reproduce;

// The Windows sandbox: a new app container profile for each run, with no capabilities, so the process has no network
// (loopback included), cannot open the user's files, registry keys or other processes, and reads only what every app
// container may (the Windows and program files folders) and the folders it is granted for the run. A job object ends the
// process at the time limit or when this process ends, limits its memory and allows it no other process, nor does the
// process creation policy. The grants are taken back and the profile deleted after the run.
internal sealed partial class Sandbox
{
    private const long ProcessMemoryLimitBytes = 4L << 30;

    // Every app container's group: ALL APPLICATION PACKAGES.
    private const string EveryAppContainer = "S-1-15-2-1";

    [SupportedOSPlatform("windows")]
    private static (int ExitCode, string Output) StartInAppContainer(EngineLaunch launch, IReadOnlyList<string> arguments, string work, List<string> read, Dictionary<string, string> environment, TimeSpan timeLimit, CancellationToken cancellationToken)
    {
        string profile = $"DumpMiner.Rerun.{Guid.NewGuid():N}";
        int result = CreateAppContainerProfile(profile, "DumpMiner rerun", "Runs code from a memory dump apart from the machine.", 0, 0, out nint sid);
        if (result < 0)
        {
            throw new IOException($"Windows refused a new app container profile (HRESULT 0x{result:X8}).");
        }

        List<Action> revoke = [];
        try
        {
            var container = new SecurityIdentifier(sid);
            Grant(new DirectoryInfo(work), container, FileSystemRights.Modify | FileSystemRights.Synchronize, revoke);
            AllowLowIntegrityWrites(work);
            foreach (string path in read)
            {
                FileSystemInfo target = Directory.Exists(path) ? new DirectoryInfo(path) : new FileInfo(path);
                try
                {
                    if (!ReadableByEveryAppContainer(target))
                    {
                        Grant(target, container, FileSystemRights.ReadAndExecute | FileSystemRights.Synchronize, revoke);
                    }
                }
                catch (UnauthorizedAccessException)
                {
                    // Not this user's to share, such as a folder of an administrator's: the run reads it only if every
                    // app container may.
                }
            }

            return RunInContainer(sid, [launch.FileName, .. launch.Arguments, .. arguments], work, environment, timeLimit, cancellationToken);
        }
        finally
        {
            foreach (Action undo in revoke)
            {
                undo();
            }

            FreeSid(sid);
            _ = DeleteAppContainerProfile(profile);
        }
    }

    // Whether an allow entry for every app container grants reading the folder or file itself, as the program files
    // folders' entries do; their inherit-only entries for what is inside use generic rights, which are left aside.
    [SupportedOSPlatform("windows")]
    private static bool ReadableByEveryAppContainer(FileSystemInfo target)
    {
        FileSystemSecurity security = target is DirectoryInfo folder ? folder.GetAccessControl() : ((FileInfo)target).GetAccessControl();
        return security.GetAccessRules(includeExplicit: true, includeInherited: true, typeof(SecurityIdentifier))
            .OfType<FileSystemAccessRule>()
            .Any(rule => rule.AccessControlType == AccessControlType.Allow
                && rule.IdentityReference.Value == EveryAppContainer
                && (rule.PropagationFlags & PropagationFlags.InheritOnly) == 0
                && (rule.FileSystemRights & FileSystemRights.ReadAndExecute) == FileSystemRights.ReadAndExecute);
    }

    [SupportedOSPlatform("windows")]
    private static void Grant(FileSystemInfo target, SecurityIdentifier container, FileSystemRights rights, List<Action> revoke)
    {
        InheritanceFlags inheritance = target is DirectoryInfo ? InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit : InheritanceFlags.None;
        var rule = new FileSystemAccessRule(container, rights, inheritance, PropagationFlags.None, AccessControlType.Allow);
        switch (target)
        {
            case DirectoryInfo folder:
                ChangeAccess(() =>
                {
                    DirectorySecurity now = folder.GetAccessControl();
                    now.AddAccessRule(rule);
                    folder.SetAccessControl(now);
                });
                revoke.Add(() => Undo(() =>
                {
                    DirectorySecurity now = folder.GetAccessControl();
                    now.RemoveAccessRuleSpecific(rule);
                    folder.SetAccessControl(now);
                }));
                break;
            case FileInfo file:
                ChangeAccess(() =>
                {
                    FileSecurity now = file.GetAccessControl();
                    now.AddAccessRule(rule);
                    file.SetAccessControl(now);
                });
                revoke.Add(() => Undo(() =>
                {
                    FileSecurity now = file.GetAccessControl();
                    now.RemoveAccessRuleSpecific(rule);
                    file.SetAccessControl(now);
                }));
                break;
        }

        // A grant that cannot be taken back names a container that no longer exists once its profile is deleted.
        static void Undo(Action action)
        {
            try
            {
                ChangeAccess(action);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
            }
        }
    }

    // An access list is read, changed and written back whole, so two runs that share a folder, such as the program's or
    // DumpMiner's own, could each write back a list without the other's entry. They take turns, in every process of the
    // user.
    [SupportedOSPlatform("windows")]
    private static void ChangeAccess(Action change)
    {
        using var turn = new Mutex(initiallyOwned: false, "DumpMiner.Sandbox.Access", new NamedWaitHandleOptions { CurrentSessionOnly = false });
        try
        {
            turn.WaitOne();
        }
        catch (AbandonedMutexException)
        {
            // A process ended in its turn, which passes the turn on.
        }

        try
        {
            change();
        }
        finally
        {
            turn.ReleaseMutex();
        }
    }

    // An app container runs at low integrity, which may write nothing of a higher integrity level, as every file of the
    // user is: the work folder and what is made in it get the low level.
    [SupportedOSPlatform("windows")]
    private static void AllowLowIntegrityWrites(string folder)
    {
        if (!ConvertStringSecurityDescriptorToSecurityDescriptorW("S:(ML;OICI;NW;;;LW)", 1, out nint descriptor, 0))
        {
            throw new Win32Exception(Marshal.GetLastPInvokeError(), "The low integrity label could not be made.");
        }

        try
        {
            if (!GetSecurityDescriptorSacl(descriptor, out bool present, out nint sacl, out _) || !present)
            {
                throw new Win32Exception(Marshal.GetLastPInvokeError(), "The low integrity label could not be read.");
            }

            uint error = SetNamedSecurityInfoW(folder, FileObject, LabelSecurityInformation, 0, 0, 0, sacl);
            if (error != 0)
            {
                throw new Win32Exception((int)error, $"{folder} could not get the low integrity label.");
            }
        }
        finally
        {
            _ = LocalFree(descriptor);
        }
    }

    [SupportedOSPlatform("windows")]
    private static unsafe (int ExitCode, string Output) RunInContainer(nint sid, IReadOnlyList<string> command, string work, Dictionary<string, string> environment, TimeSpan timeLimit, CancellationToken cancellationToken)
    {
        using SafeJobHandle job = CreateJobObjectW(0, 0);
        if (job.IsInvalid)
        {
            throw new Win32Exception(Marshal.GetLastPInvokeError(), "A job object for the sandbox could not be made.");
        }

        var limits = new JobObjectExtendedLimitInformation
        {
            LimitFlags = JobLimitKillOnJobClose | JobLimitActiveProcess | JobLimitProcessMemory | JobLimitDieOnUnhandledException,
            ActiveProcessLimit = 1,
            ProcessMemoryLimit = unchecked((nuint)ProcessMemoryLimitBytes),
        };
        uint restrictions = 0xFF;
        if (!SetInformationJobObject(job, JobObjectExtendedLimitInformationClass, &limits, (uint)sizeof(JobObjectExtendedLimitInformation))
            || !SetInformationJobObject(job, JobObjectBasicUIRestrictionsClass, &restrictions, sizeof(uint)))
        {
            throw new Win32Exception(Marshal.GetLastPInvokeError(), "The sandbox's job object could not be limited.");
        }

        // The process gets the read end of an empty pipe as its input and one pipe for its output and errors; no other handle.
        var inheritable = new SecurityAttributes { Length = sizeof(SecurityAttributes), InheritHandle = 1 };
        if (!CreatePipe(out SafeFileHandle inputRead, out SafeFileHandle inputWrite, &inheritable, 0))
        {
            throw new Win32Exception(Marshal.GetLastPInvokeError(), "A pipe for the sandbox could not be made.");
        }

        using (inputRead)
        using (inputWrite)
        {
            if (!CreatePipe(out SafeFileHandle outputRead, out SafeFileHandle outputWrite, &inheritable, 0))
            {
                throw new Win32Exception(Marshal.GetLastPInvokeError(), "A pipe for the sandbox could not be made.");
            }

            using (outputRead)
            {
                _ = SetHandleInformation(inputWrite, HandleFlagInherit, 0);
                _ = SetHandleInformation(outputRead, HandleFlagInherit, 0);
                ProcessInformation process;
                using (outputWrite)
                {
                    process = Create(sid, command, work, environment, inputRead.DangerousGetHandle(), outputWrite.DangerousGetHandle());
                }

                inputWrite.Dispose();
                using var processHandle = new SafeProcessHandle(process.Process, ownsHandle: true);
                try
                {
                    if (!AssignProcessToJobObject(job, process.Process))
                    {
                        _ = TerminateProcess(process.Process, 1);
                        throw new Win32Exception(Marshal.GetLastPInvokeError(), "The sandboxed process could not join its job object.");
                    }

                    _ = ResumeThread(process.Thread);
                }
                finally
                {
                    _ = CloseHandle(process.Thread);
                }

                var output = new BoundedText(MaxOutputChars);
                var stream = new FileStream(outputRead, FileAccess.Read, 1, isAsync: false);
                Task reading = Task.Run(() =>
                {
                    using var reader = new StreamReader(stream, Encoding.UTF8);
                    while (reader.ReadLine() is { } line)
                    {
                        output.Add(line);
                    }
                }, CancellationToken.None);

                using var exited = new ProcessWait(process.Process);
                int signalled = WaitHandle.WaitAny([exited, cancellationToken.WaitHandle], timeLimit);
                if (signalled != 0)
                {
                    _ = TerminateJobObject(job, 1);
                    _ = WaitForSingleObject(process.Process, 10_000);
                }

                // The pipe closes when the process and every holder of its write end have ended.
                reading.Wait(TimeSpan.FromSeconds(10), CancellationToken.None);
                cancellationToken.ThrowIfCancellationRequested();
                if (signalled != 0)
                {
                    return (-1, output.ToString());
                }

                return GetExitCodeProcess(process.Process, out uint exitCode) ? ((int)exitCode, output.ToString()) : (-1, output.ToString());
            }
        }
    }

    // Starts the command suspended in the app container with only the two pipe handles, and no child processes allowed.
    [SupportedOSPlatform("windows")]
    private static unsafe ProcessInformation Create(nint sid, IReadOnlyList<string> command, string work, Dictionary<string, string> environment, nint input, nint output)
    {
        nint size = 0;
        _ = InitializeProcThreadAttributeList(0, 3, 0, ref size);
        nint attributes = Marshal.AllocHGlobal(size);
        try
        {
            if (!InitializeProcThreadAttributeList(attributes, 3, 0, ref size))
            {
                throw new Win32Exception(Marshal.GetLastPInvokeError(), "The sandbox's process attributes could not be made.");
            }

            try
            {
                var capabilities = new SecurityCapabilities { AppContainerSid = sid };
                nint* handles = stackalloc nint[2] { input, output };
                uint childPolicy = ProcessCreationChildProcessRestricted;
                if (!UpdateProcThreadAttribute(attributes, 0, ProcThreadAttributeSecurityCapabilities, &capabilities, sizeof(SecurityCapabilities), 0, 0)
                    || !UpdateProcThreadAttribute(attributes, 0, ProcThreadAttributeHandleList, handles, 2 * sizeof(nint), 0, 0)
                    || !UpdateProcThreadAttribute(attributes, 0, ProcThreadAttributeChildProcessPolicy, &childPolicy, sizeof(uint), 0, 0))
                {
                    throw new Win32Exception(Marshal.GetLastPInvokeError(), "The sandbox's process attributes could not be set.");
                }

                var startup = new StartupInfoEx
                {
                    StartupInfo = new StartupInfo
                    {
                        Size = sizeof(StartupInfoEx),
                        Flags = StartfUseStdHandles,
                        StdInput = input,
                        StdOutput = output,
                        StdError = output,
                    },
                    AttributeList = attributes,
                };

                char[] commandLine = [.. CommandLine(command), '\0'];
                char[] block = [.. EnvironmentBlock(environment)];
                fixed (char* line = commandLine)
                fixed (char* variables = block)
                {
                    if (!CreateProcessW(
                        command[0],
                        line,
                        0,
                        0,
                        inheritHandles: true,
                        ExtendedStartupInfoPresent | CreateSuspended | CreateUnicodeEnvironment | DetachedProcess,
                        variables,
                        work,
                        &startup,
                        out ProcessInformation process))
                    {
                        throw new Win32Exception(Marshal.GetLastPInvokeError(), $"{command[0]} could not be started in the app container.");
                    }

                    return process;
                }
            }
            finally
            {
                DeleteProcThreadAttributeList(attributes);
            }
        }
        finally
        {
            Marshal.FreeHGlobal(attributes);
        }
    }

    /// <summary>The command line that gives a Windows program <paramref name="command"/> as its arguments, as the C runtime parses it.</summary>
    internal static string CommandLine(IReadOnlyList<string> command)
    {
        var line = new StringBuilder();
        foreach (string argument in command)
        {
            if (line.Length > 0)
            {
                line.Append(' ');
            }

            if (argument.Length > 0 && !argument.Any(c => c is ' ' or '\t' or '"'))
            {
                line.Append(argument);
                continue;
            }

            line.Append('"');
            for (int i = 0; i < argument.Length;)
            {
                int backslashes = 0;
                while (i < argument.Length && argument[i] == '\\')
                {
                    backslashes++;
                    i++;
                }

                if (i == argument.Length)
                {
                    line.Append('\\', backslashes * 2);
                }
                else if (argument[i] == '"')
                {
                    line.Append('\\', (backslashes * 2) + 1).Append('"');
                    i++;
                }
                else
                {
                    line.Append('\\', backslashes).Append(argument[i]);
                    i++;
                }
            }

            line.Append('"');
        }

        return line.ToString();
    }

    // name=value pairs, each ended by a null character, sorted by name as Windows expects, and a null character after.
    private static string EnvironmentBlock(Dictionary<string, string> environment)
    {
        var block = new StringBuilder();
        foreach ((string name, string value) in environment.OrderBy(v => v.Key, StringComparer.OrdinalIgnoreCase))
        {
            block.Append(name).Append('=').Append(value).Append('\0');
        }

        return block.Append('\0').ToString();
    }

    private const int JobObjectBasicUIRestrictionsClass = 4;
    private const int JobObjectExtendedLimitInformationClass = 9;
    private const uint JobLimitActiveProcess = 0x8;
    private const uint JobLimitProcessMemory = 0x100;
    private const uint JobLimitDieOnUnhandledException = 0x400;
    private const uint JobLimitKillOnJobClose = 0x2000;
    private const uint HandleFlagInherit = 0x1;
    private const uint ExtendedStartupInfoPresent = 0x80000;
    private const uint CreateSuspended = 0x4;
    private const uint CreateUnicodeEnvironment = 0x400;
    private const uint DetachedProcess = 0x8;
    private const int StartfUseStdHandles = 0x100;
    private const nint ProcThreadAttributeHandleList = 0x20002;
    private const nint ProcThreadAttributeSecurityCapabilities = 0x20009;
    private const nint ProcThreadAttributeChildProcessPolicy = 0x2000E;
    private const uint ProcessCreationChildProcessRestricted = 0x1;

    private const int FileObject = 1;
    private const uint LabelSecurityInformation = 0x10;

    [LibraryImport("advapi32.dll", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool ConvertStringSecurityDescriptorToSecurityDescriptorW(string descriptor, uint revision, out nint securityDescriptor, nint size);

    [LibraryImport("advapi32.dll", SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetSecurityDescriptorSacl(nint descriptor, [MarshalAs(UnmanagedType.Bool)] out bool present, out nint sacl, [MarshalAs(UnmanagedType.Bool)] out bool defaulted);

    [LibraryImport("advapi32.dll", StringMarshalling = StringMarshalling.Utf16)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static partial uint SetNamedSecurityInfoW(string name, int objectType, uint securityInformation, nint owner, nint group, nint dacl, nint sacl);

    [LibraryImport("kernel32.dll")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static partial nint LocalFree(nint memory);

    [LibraryImport("userenv.dll", StringMarshalling = StringMarshalling.Utf16)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static partial int CreateAppContainerProfile(string name, string displayName, string description, nint capabilities, uint capabilityCount, out nint sid);

    [LibraryImport("userenv.dll", StringMarshalling = StringMarshalling.Utf16)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static partial int DeleteAppContainerProfile(string name);

    [LibraryImport("advapi32.dll")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static partial nint FreeSid(nint sid);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static partial SafeJobHandle CreateJobObjectW(nint attributes, nint name);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static unsafe partial bool SetInformationJobObject(SafeJobHandle job, int informationClass, void* information, uint length);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool AssignProcessToJobObject(SafeJobHandle job, nint process);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool TerminateJobObject(SafeJobHandle job, uint exitCode);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool TerminateProcess(nint process, uint exitCode);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static unsafe partial bool CreatePipe(out SafeFileHandle read, out SafeFileHandle write, SecurityAttributes* attributes, uint size);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool SetHandleInformation(SafeFileHandle handle, uint mask, uint flags);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool InitializeProcThreadAttributeList(nint list, int count, int flags, ref nint size);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static unsafe partial bool UpdateProcThreadAttribute(nint list, uint flags, nint attribute, void* value, nint size, nint previousValue, nint returnSize);

    [LibraryImport("kernel32.dll")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static partial void DeleteProcThreadAttributeList(nint list);

    [LibraryImport("kernel32.dll", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static unsafe partial bool CreateProcessW(
        string applicationName,
        char* commandLine,
        nint processAttributes,
        nint threadAttributes,
        [MarshalAs(UnmanagedType.Bool)] bool inheritHandles,
        uint creationFlags,
        char* environment,
        string currentDirectory,
        StartupInfoEx* startupInfo,
        out ProcessInformation processInformation);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static partial uint ResumeThread(nint thread);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static partial uint WaitForSingleObject(nint handle, uint milliseconds);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetExitCodeProcess(nint process, out uint exitCode);

    [LibraryImport("kernel32.dll")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool CloseHandle(nint handle);

    [StructLayout(LayoutKind.Sequential)]
    private struct SecurityAttributes
    {
        public int Length;
        public nint SecurityDescriptor;
        public int InheritHandle;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct SecurityCapabilities
    {
        public nint AppContainerSid;
        public nint Capabilities;
        public uint CapabilityCount;
        public uint Reserved;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct StartupInfo
    {
        public int Size;
        public nint Reserved;
        public nint Desktop;
        public nint Title;
        public int X;
        public int Y;
        public int XSize;
        public int YSize;
        public int XCountChars;
        public int YCountChars;
        public int FillAttribute;
        public int Flags;
        public short ShowWindow;
        public short Reserved2Size;
        public nint Reserved2;
        public nint StdInput;
        public nint StdOutput;
        public nint StdError;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct StartupInfoEx
    {
        public StartupInfo StartupInfo;
        public nint AttributeList;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ProcessInformation
    {
        public nint Process;
        public nint Thread;
        public int ProcessId;
        public int ThreadId;
    }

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

    // Waits for a process this class holds the handle of.
    private sealed class ProcessWait : WaitHandle
    {
        public ProcessWait(nint process) => SafeWaitHandle = new SafeWaitHandle(process, ownsHandle: false);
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
