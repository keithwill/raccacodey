using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace Raccacodey.Agent.Commands;

/// <summary>A process and everything it starts, also what has lost its parent since. On Windows this is a
/// job object. Elsewhere, and if there can't be one, it is only the process tree.</summary>
internal sealed class ProcessGroup : IDisposable
{
    private readonly Process _process;
    private readonly JobHandle? _job;

    private ProcessGroup(Process process, JobHandle? job)
    {
        _process = process;
        _job = job;
    }

    /// <summary>Call it right after the process has started, because what it starts before isn't in the
    /// job. The process isn't disposed with the group, and has to outlive it.</summary>
    /// <param name="endsWithApp">Windows ends everything in the group when the group is disposed, or when the
    /// app ends in any way. Otherwise, what is running then goes on.</param>
    public static ProcessGroup Attach(Process process, bool endsWithApp) =>
        new(process, OperatingSystem.IsWindows() ? CreateJob(process, endsWithApp) : null);

    /// <summary>Whether anything in the group is running, or null if that can't be known.</summary>
    public bool? HasRunning =>
        _job is not null
        && QueryInformationJobObject(
            _job, JobObjectBasicAccountingInformation, out var accounting, Marshal.SizeOf<BasicAccounting>(), 0)
            ? accounting.ActiveProcesses > 0
            : null;

    /// <summary>Ends everything in the group. It can take a moment until all of it is gone. Without a job, a
    /// process whose parent has already ended isn't found, and goes on.</summary>
    public void Kill()
    {
        // Also with a job, for what the process started before it was in it. It has to come first, because
        // the tree can't be followed once the processes in between are gone.
        try
        {
            _process.Kill(entireProcessTree: true);
        }
        catch (Exception ex) when (ex is InvalidOperationException or Win32Exception or AggregateException)
        {
            // It has just ended, or a part of it can't be killed.
        }

        if (_job is not null) TerminateJobObject(_job, 1);
    }

    public void Dispose() => _job?.Dispose();

    /// <summary>Null if it fails, as it does when the process has already ended.</summary>
    private static JobHandle? CreateJob(Process process, bool endsWithApp)
    {
        // Without security attributes, no process inherits the handle. One that did would keep the job open.
        var job = CreateJobObject(0, null);
        if (!job.IsInvalid
            && (!endsWithApp || SetKillOnClose(job))
            && AssignProcessToJobObject(job, process.SafeHandle))
            return job;

        job.Dispose();
        return null;
    }

    private static bool SetKillOnClose(JobHandle job)
    {
        var limits = new ExtendedLimits { Basic = { LimitFlags = JobObjectLimitKillOnJobClose } };
        return SetInformationJobObject(
            job, JobObjectExtendedLimitInformation, in limits, Marshal.SizeOf<ExtendedLimits>());
    }

    private const int JobObjectBasicAccountingInformation = 1;
    private const int JobObjectExtendedLimitInformation = 9;
    private const uint JobObjectLimitKillOnJobClose = 0x2000;

    [DllImport("kernel32.dll", EntryPoint = "CreateJobObjectW", CharSet = CharSet.Unicode)]
    private static extern JobHandle CreateJobObject(nint securityAttributes, string? name);

    [DllImport("kernel32.dll")]
    private static extern bool AssignProcessToJobObject(JobHandle job, SafeProcessHandle process);

    [DllImport("kernel32.dll")]
    private static extern bool SetInformationJobObject(
        JobHandle job, int informationClass, in ExtendedLimits information, int length);

    [DllImport("kernel32.dll")]
    private static extern bool QueryInformationJobObject(
        JobHandle job, int informationClass, out BasicAccounting information, int length, nint returnLength);

    [DllImport("kernel32.dll")]
    private static extern bool TerminateJobObject(JobHandle job, uint exitCode);

    [DllImport("kernel32.dll")]
    private static extern bool CloseHandle(nint handle);

    private sealed class JobHandle() : SafeHandleZeroOrMinusOneIsInvalid(ownsHandle: true)
    {
        protected override bool ReleaseHandle() => CloseHandle(handle);
    }

    /// <summary>JOBOBJECT_BASIC_ACCOUNTING_INFORMATION.</summary>
    [StructLayout(LayoutKind.Sequential)]
    private struct BasicAccounting
    {
        public long TotalUserTime;
        public long TotalKernelTime;
        public long ThisPeriodTotalUserTime;
        public long ThisPeriodTotalKernelTime;
        public uint TotalPageFaultCount;
        public uint TotalProcesses;
        public uint ActiveProcesses;
        public uint TotalTerminatedProcesses;
    }

    /// <summary>JOBOBJECT_EXTENDED_LIMIT_INFORMATION.</summary>
    [StructLayout(LayoutKind.Sequential)]
    private struct ExtendedLimits
    {
        public BasicLimits Basic;
        public IoCounters Io;
        public nuint ProcessMemoryLimit;
        public nuint JobMemoryLimit;
        public nuint PeakProcessMemoryUsed;
        public nuint PeakJobMemoryUsed;
    }

    /// <summary>JOBOBJECT_BASIC_LIMIT_INFORMATION.</summary>
    [StructLayout(LayoutKind.Sequential)]
    private struct BasicLimits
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
    }

    /// <summary>IO_COUNTERS.</summary>
    [StructLayout(LayoutKind.Sequential)]
    private struct IoCounters
    {
        public ulong ReadOperationCount;
        public ulong WriteOperationCount;
        public ulong OtherOperationCount;
        public ulong ReadTransferCount;
        public ulong WriteTransferCount;
        public ulong OtherTransferCount;
    }
}
