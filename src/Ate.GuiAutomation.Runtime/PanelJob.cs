using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace Ate.GuiAutomation.Runtime;

// Only the launcher retains a job handle. Its death closes the handle, retiring the panel in the kernel.
internal static class PanelJob
{
    [StructLayout(LayoutKind.Sequential)]
    private struct BasicLimits
    {
        internal long ProcessTime, JobTime;
        internal uint Flags;
        internal nuint MinSet, MaxSet;
        internal uint ProcessCount;
        internal nuint Affinity;
        internal uint Priority, Scheduling;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ExtendedLimits
    {
        internal BasicLimits Basic;
        internal ulong ReadOps, WriteOps, OtherOps, ReadBytes, WriteBytes, OtherBytes;
        internal nuint ProcessMemory, JobMemory, PeakProcessMemory, PeakJobMemory;
    }

    [DllImport("kernel32.dll", EntryPoint = "CreateJobObjectW", SetLastError = true)]
    private static extern SafeFileHandle CreateJob(nint attributes, nint name);
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool SetInformationJobObject(SafeFileHandle job, int informationClass,
        in ExtendedLimits information, uint length);
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool AssignProcessToJobObject(SafeFileHandle job, SafeProcessHandle process);

    internal static SafeFileHandle Create()
    {
        const uint killOnClose = 0x2000, activeProcessLimit = 0x8;
        var job = CreateJob(0, 0);
        var limits = new ExtendedLimits { Basic = new() { Flags = killOnClose | activeProcessLimit, ProcessCount = 1 } };
        if (!job.IsInvalid && SetInformationJobObject(job, 9, in limits, (uint)Marshal.SizeOf<ExtendedLimits>())) return job;
        var error = new Win32Exception(Marshal.GetLastWin32Error());
        job.Dispose();
        throw error;
    }

    internal static void Assign(SafeFileHandle job, Process application)
    {
        if (!AssignProcessToJobObject(job, application.SafeHandle))
            throw new Win32Exception(Marshal.GetLastWin32Error());
    }
}
