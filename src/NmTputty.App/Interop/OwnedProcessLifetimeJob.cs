using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace NmTputty.App.Interop;

/// <summary>
/// Keeps an NMT-owned terminal tied to the manager process even when the
/// manager is terminated without running WPF shutdown. Explicit detach first
/// clears the job's kill-on-close policy so the terminal can survive normally.
/// </summary>
internal sealed class OwnedProcessLifetimeJob : IDisposable
{
    private const uint JobObjectLimitKillOnJobClose = 0x00002000;
    private readonly object _gate = new();
    private SafeFileHandle? _handle;

    private OwnedProcessLifetimeJob(SafeFileHandle handle)
    {
        _handle = handle;
    }

    public static OwnedProcessLifetimeJob Attach(Process process)
    {
        ArgumentNullException.ThrowIfNull(process);
        if (process.HasExited)
        {
            throw new InvalidOperationException(
                "The owned terminal exited before lifetime protection was applied.");
        }

        var handle = CreateJobObject(IntPtr.Zero, null);
        if (handle.IsInvalid)
        {
            throw new Win32Exception(
                Marshal.GetLastWin32Error(),
                "Could not create the owned-terminal lifetime job.");
        }

        var job = new OwnedProcessLifetimeJob(handle);
        try
        {
            job.SetKillOnClose(enabled: true);
            if (!AssignProcessToJobObject(handle, process.Handle))
            {
                throw new Win32Exception(
                    Marshal.GetLastWin32Error(),
                    "Could not protect the owned terminal process lifetime.");
            }

            return job;
        }
        catch
        {
            job.Dispose();
            throw;
        }
    }

    public void AllowProcessToSurviveClose()
    {
        lock (_gate)
        {
            var handle = _handle ??
                throw new ObjectDisposedException(
                    nameof(OwnedProcessLifetimeJob));
            SetKillOnClose(handle, enabled: false);
            _handle = null;
            handle.Dispose();
        }
    }

    public void Dispose()
    {
        lock (_gate)
        {
            var handle = _handle;
            _handle = null;
            handle?.Dispose();
        }
    }

    private void SetKillOnClose(bool enabled)
    {
        var handle = _handle ??
            throw new ObjectDisposedException(nameof(OwnedProcessLifetimeJob));
        SetKillOnClose(handle, enabled);
    }

    private static void SetKillOnClose(
        SafeFileHandle handle,
        bool enabled)
    {
        var limits = new JobObjectExtendedLimitInformation
        {
            BasicLimitInformation = new JobObjectBasicLimitInformation
            {
                LimitFlags = enabled ? JobObjectLimitKillOnJobClose : 0,
            },
        };
        if (!SetInformationJobObject(
                handle,
                JobObjectInfoType.ExtendedLimitInformation,
                ref limits,
                unchecked((uint)Marshal.SizeOf<JobObjectExtendedLimitInformation>())))
        {
            throw new Win32Exception(
                Marshal.GetLastWin32Error(),
                enabled
                    ? "Could not enable owned-terminal exit protection."
                    : "Could not release the detached terminal from exit protection.");
        }
    }

    private enum JobObjectInfoType
    {
        ExtendedLimitInformation = 9,
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct JobObjectBasicLimitInformation
    {
        public long PerProcessUserTimeLimit;
        public long PerJobUserTimeLimit;
        public uint LimitFlags;
        public UIntPtr MinimumWorkingSetSize;
        public UIntPtr MaximumWorkingSetSize;
        public uint ActiveProcessLimit;
        public UIntPtr Affinity;
        public uint PriorityClass;
        public uint SchedulingClass;
    }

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

    [StructLayout(LayoutKind.Sequential)]
    private struct JobObjectExtendedLimitInformation
    {
        public JobObjectBasicLimitInformation BasicLimitInformation;
        public IoCounters IoInfo;
        public UIntPtr ProcessMemoryLimit;
        public UIntPtr JobMemoryLimit;
        public UIntPtr PeakProcessMemoryUsed;
        public UIntPtr PeakJobMemoryUsed;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern SafeFileHandle CreateJobObject(
        IntPtr jobAttributes,
        string? name);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetInformationJobObject(
        SafeFileHandle job,
        JobObjectInfoType informationClass,
        ref JobObjectExtendedLimitInformation information,
        uint informationLength);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool AssignProcessToJobObject(
        SafeFileHandle job,
        IntPtr process);
}
