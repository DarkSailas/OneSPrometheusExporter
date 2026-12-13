using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;

namespace OneSPrometheusExporter.Core;

public sealed class SystemHardwareCollector
{
    private static readonly Lock SyncLock = new();
    private static ulong _prevIdleTime;
    private static ulong _prevKernelTime;
    private static ulong _prevUserTime;
    private static bool _hasPrevTimes;

    [StructLayout(LayoutKind.Sequential)]
    private struct SystemTime
    {
        public uint LowDateTime;
        public uint HighDateTime;

        public readonly ulong ToUInt64() => ((ulong)HighDateTime << 32) | LowDateTime;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetSystemTimes(out SystemTime idleTime, out SystemTime kernelTime, out SystemTime userTime);

    public static double GetCpuUtilizationPercent()
    {
        if (!RuntimeInformation.IsOSPlatform(OSPlatform.Windows))
        {
            return 0.0;
        }

        lock (SyncLock)
        {
            if (!GetSystemTimes(out var idleTime, out var kernelTime, out var userTime))
            {
                return 0.0;
            }

            var currentIdle = idleTime.ToUInt64();
            var currentKernel = kernelTime.ToUInt64();
            var currentUser = userTime.ToUInt64();

            if (!_hasPrevTimes)
            {
                _prevIdleTime = currentIdle;
                _prevKernelTime = currentKernel;
                _prevUserTime = currentUser;
                _hasPrevTimes = true;
                return 0.0;
            }

            var usr = currentUser - _prevUserTime;
            var ker = currentKernel - _prevKernelTime;
            var idl = currentIdle - _prevIdleTime;

            var sys = usr + ker;

            _prevIdleTime = currentIdle;
            _prevKernelTime = currentKernel;
            _prevUserTime = currentUser;

            if (sys == 0) return 0.0;

            var percent = (double)(sys - idl) / sys * 100.0;
            return Math.Clamp(percent, 0.0, 100.0);
        }
    }

    public readonly record struct DiskMetric(string Device, long TotalBytes, long FreeBytes, double UsedPercent);

    public static List<DiskMetric> GetDiskMetrics()
    {
        var result = new List<DiskMetric>();
        try
        {
            foreach (var d in DriveInfo.GetDrives())
            {
                if (d.IsReady && (d.DriveType == DriveType.Fixed || d.DriveType == DriveType.Network))
                {
                    var name = d.Name.TrimEnd('\\', '/');
                    var total = d.TotalSize;
                    var free = d.TotalFreeSpace;
                    var usedPercent = total > 0 ? (double)(total - free) / total * 100.0 : 0.0;
                    result.Add(new DiskMetric(name, total, free, Math.Clamp(usedPercent, 0.0, 100.0)));
                }
            }
        }
        catch
        {
            // Ignore if drive enumeration fails
        }
        return result;
    }

    public readonly record struct ProcessMetric(string ProcessName, int Pid, long WorkingSetBytes, int ThreadCount);

    public static List<ProcessMetric> GetOneSProcesses()
    {
        var result = new List<ProcessMetric>();
        var names = new[] { "rphost", "ragent", "rmngr" };

        foreach (var name in names)
        {
            try
            {
                var procs = Process.GetProcessesByName(name);
                foreach (var p in procs)
                {
                    try
                    {
                        result.Add(new ProcessMetric(p.ProcessName, p.Id, p.WorkingSet64, p.Threads.Count));
                    }
                    catch
                    {
                        // Process might have terminated
                    }
                    finally
                    {
                        p.Dispose();
                    }
                }
            }
            catch
            {
                // Ignore process enumeration errors
            }
        }
        return result;
    }
}
