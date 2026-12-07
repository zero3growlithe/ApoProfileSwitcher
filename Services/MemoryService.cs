using System;
using System.Diagnostics;
using System.Runtime.InteropServices;

namespace ApoProfileSwitcher.Services;

/// <summary>
/// Keeps the resident set of this tray application small. A WPF process never hands pages back to
/// Windows on its own: after the windows are hidden the managed heap and the paged-in working set
/// stay where they peaked. Trimming is deliberately only done while nothing is on screen, because a
/// trim forces the next layout pass to page everything back in.
/// </summary>
public static class MemoryService
{
    private const double BytesPerMegabyte = 1024.0 * 1024.0;

    private static readonly object SyncRoot = new object();
    private static long lastTrimTimestamp;
    private const long MinimumTrimIntervalMilliseconds = 2000;

    /// <summary>Private working set of this process, as Task Manager's Memory column shows it.</summary>
    public static long WorkingSetBytes
    {
        get
        {
            try
            {
                using (Process process = Process.GetCurrentProcess())
                {
                    process.Refresh();
                    return process.WorkingSet64;
                }
            }
            catch (Exception)
            {
                return 0;
            }
        }
    }

    /// <summary>Bytes the garbage collector currently holds, without forcing a collection.</summary>
    public static long ManagedHeapBytes
    {
        get
        {
            try
            {
                return GC.GetTotalMemory(false);
            }
            catch (Exception)
            {
                return 0;
            }
        }
    }

    public static string DescribeBytes(long bytes)
    {
        if (bytes <= 0)
        {
            return "unknown";
        }
        return (bytes / BytesPerMegabyte).ToString("0.0") + " MB";
    }

    /// <summary>Collects, compacts, then asks Windows to page out what is no longer in use.</summary>
    public static bool TrimNow(string reason)
    {
        return TrimNow(reason, false);
    }

    /// <summary>As <see cref="TrimNow(string)"/>, but a forced trim ignores the debounce window.</summary>
    public static bool TrimNow(string reason, bool force)
    {
        lock (SyncRoot)
        {
            long sinceLastTrim = Environment.TickCount64 - lastTrimTimestamp;
            if (!force && lastTrimTimestamp != 0 && sinceLastTrim < MinimumTrimIntervalMilliseconds)
            {
                LogService.Info("memory trim skipped after " + reason + ": trimmed "
                    + (sinceLastTrim / 1000) + " s ago");
                return false;
            }

            long before = WorkingSetBytes;
            try
            {
                GC.Collect(GC.MaxGeneration, GCCollectionMode.Aggressive, true, true);
                GC.WaitForPendingFinalizers();
                GC.Collect(GC.MaxGeneration, GCCollectionMode.Aggressive, true, true);
            }
            catch (Exception exception)
            {
                LogService.Error("memory: the collection failed", exception);
            }

            bool trimmed = false;
            try
            {
                trimmed = EmptyWorkingSet(GetCurrentProcess());
            }
            catch (Exception exception)
            {
                LogService.Error("memory: the working set could not be trimmed", exception);
            }

            lastTrimTimestamp = Environment.TickCount64;
            long after = WorkingSetBytes;
            LogService.Info("memory trimmed after " + reason + ": " + DescribeBytes(before)
                + " -> " + DescribeBytes(after) + " (managed heap " + DescribeBytes(ManagedHeapBytes) + ")"
                + (trimmed ? string.Empty : ", EmptyWorkingSet refused"));
            return trimmed;
        }
    }

    [DllImport("psapi.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool EmptyWorkingSet(IntPtr processHandle);

    [DllImport("kernel32.dll")]
    private static extern IntPtr GetCurrentProcess();
}
