using System.ComponentModel;
using System.Diagnostics;
using System.Runtime;
using System.Runtime.InteropServices;
using GameLauncher.Core.Services;

namespace GameLauncher.App.Services;

/// <summary>Eingriffe in Windows für den Spielmodus. Jeder ist rückgängig zu machen und erzwingt nichts.</summary>
public static class SystemTuning
{
    /// <summary>Der Energieplan "Höchstleistung", den Windows seit Vista mitbringt.</summary>
    public const string HighPerformance = "8c5e7fda-e8bf-4a96-9a85-a6e23a8c635c";

    public static string? GetPowerScheme()
    {
        try
        {
            if (PowerGetActiveScheme(IntPtr.Zero, out var pointer) != 0)
            {
                return null;
            }

            try
            {
                return Marshal.PtrToStructure<Guid>(pointer).ToString();
            }
            finally
            {
                LocalFree(pointer);
            }
        }
        catch (Exception e) when (e is DllNotFoundException or EntryPointNotFoundException)
        {
            return null;
        }
    }

    public static bool SetPowerScheme(string scheme)
    {
        if (!Guid.TryParse(scheme, out var guid))
        {
            return false;
        }

        try
        {
            var result = PowerSetActiveScheme(IntPtr.Zero, ref guid);
            if (result != 0)
            {
                Log.Info($"Energieplan {scheme} nicht verfügbar (Fehler {result})");
            }

            return result == 0;
        }
        catch (Exception e) when (e is DllNotFoundException or EntryPointNotFoundException)
        {
            return false;
        }
    }

    /// <summary>"Höher als normal", nicht "Hoch": So bleiben Ton, Maus und Windows selbst flüssig.</summary>
    public static void Prioritize(IReadOnlyCollection<int> processIds)
    {
        foreach (var id in processIds)
        {
            try
            {
                using var process = Process.GetProcessById(id);
                if (process.PriorityClass == ProcessPriorityClass.Normal)
                {
                    process.PriorityClass = ProcessPriorityClass.AboveNormal;
                }
            }
            catch (Exception e) when (e is ArgumentException or InvalidOperationException or Win32Exception)
            {
                // Beendet oder durch einen Anti-Cheat geschützt; dann bleibt es, wie es ist.
            }
        }
    }

    public static void SetLauncherBackground(bool background)
    {
        try
        {
            using var self = Process.GetCurrentProcess();
            self.PriorityClass = background ? ProcessPriorityClass.BelowNormal : ProcessPriorityClass.Normal;
            if (background)
            {
                // Cover und Hintergrundbilder werden beim Spielen nicht gebraucht. Den Arbeitsspeicher selbst räumt
                // der Launcher nicht aus: Nach dem Spiel müsste Windows ihn erst zurückholen, und die Rückkehr stockt.
                GCSettings.LargeObjectHeapCompactionMode = GCLargeObjectHeapCompactionMode.CompactOnce;
                GC.Collect(GC.MaxGeneration, GCCollectionMode.Aggressive, blocking: true, compacting: true);
            }
        }
        catch (Exception e) when (e is InvalidOperationException or Win32Exception)
        {
            Log.Info($"Priorität des Launchers nicht änderbar: {e.Message}");
        }
    }

    public static IReadOnlyList<RunningApp> FindApps(IReadOnlyCollection<string> names)
    {
        var apps = new List<RunningApp>();
        foreach (var name in names)
        {
            foreach (var process in Process.GetProcessesByName(name))
            {
                using (process)
                {
                    try
                    {
                        if (process.SessionId == Process.GetCurrentProcess().SessionId && process.MainModule?.FileName is { } path)
                        {
                            apps.Add(new RunningApp(process.Id, name, path));
                        }
                    }
                    catch (Exception e) when (e is InvalidOperationException or Win32Exception)
                    {
                        // Gehört einem anderen Benutzer oder ist geschützt; solche Programme fasst der Launcher nicht an.
                    }
                }
            }
        }

        return apps;
    }

    [DllImport("powrprof.dll")]
    private static extern uint PowerGetActiveScheme(IntPtr rootPowerKey, out IntPtr activePolicyGuid);

    [DllImport("powrprof.dll")]
    private static extern uint PowerSetActiveScheme(IntPtr rootPowerKey, ref Guid schemeGuid);

    [DllImport("kernel32.dll")]
    private static extern IntPtr LocalFree(IntPtr memory);
}

/// <summary>Auslastung des PCs für die Leistungsanzeige.</summary>
/// <param name="Cpu">Prozessor in Prozent.</param>
/// <param name="Gpu">Grafikkarte in Prozent, null, wenn Windows keine Messwerte liefert.</param>
public readonly record struct PerformanceSample(double Cpu, double? Gpu, double MemoryUsedGb, double MemoryTotalGb)
{
    /// <summary>Kurz für die Kopfzeile, z. B. "CPU 12 % · GPU 40 % · RAM 7,9/16 GB".</summary>
    public string Text
    {
        get
        {
            var culture = System.Globalization.CultureInfo.GetCultureInfo("de-DE");
            var gpu = Gpu is { } value ? $" · GPU {value:0} %" : "";
            return string.Format(culture, "CPU {0:0} %{1} · RAM {2:0.0}/{3:0} GB", Cpu, gpu, MemoryUsedGb, MemoryTotalGb);
        }
    }
}

/// <summary>
/// Misst Prozessor, Grafikkarte und Arbeitsspeicher. Die Prozent ergeben sich aus dem Abstand zweier Messungen,
/// die erste liefert deshalb noch 0. Die Grafikkarte kommt aus denselben Zählern wie im Task-Manager.
/// </summary>
public sealed class SystemMonitor : IDisposable
{
    private const string GpuCounter = @"\GPU Engine(*engtype_3D)\Utilization Percentage";

    private long _lastIdle;
    private long _lastTotal;
    private IntPtr _query;
    private IntPtr _gpu;
    private bool _gpuFailed;

    public PerformanceSample Sample()
    {
        var cpu = 0.0;
        if (GetSystemTimes(out var idle, out var kernel, out var user))
        {
            var total = kernel + user; // Die Kernelzeit enthält die Leerlaufzeit schon.
            if (_lastTotal != 0 && total > _lastTotal)
            {
                cpu = Math.Clamp(100.0 * (1 - ((double)(idle - _lastIdle) / (total - _lastTotal))), 0, 100);
            }

            _lastIdle = idle;
            _lastTotal = total;
        }

        var memory = new MemoryStatus { Length = (uint)Marshal.SizeOf<MemoryStatus>() };
        var (used, all) = GlobalMemoryStatusEx(ref memory)
            ? ((memory.TotalPhys - memory.AvailPhys) / 1073741824.0, memory.TotalPhys / 1073741824.0)
            : (0, 0);
        return new PerformanceSample(cpu, ReadGpu(), used, all);
    }

    public void Dispose()
    {
        if (_query != IntPtr.Zero)
        {
            _ = PdhCloseQuery(_query);
            _query = IntPtr.Zero;
        }
    }

    /// <summary>Summe aller 3D-Engines, wie die Spalte "GPU" im Task-Manager.</summary>
    private double? ReadGpu()
    {
        if (_gpuFailed)
        {
            return null;
        }

        try
        {
            if (_query == IntPtr.Zero)
            {
                if (PdhOpenQuery(null, IntPtr.Zero, out _query) != 0 || PdhAddEnglishCounter(_query, GpuCounter, IntPtr.Zero, out _gpu) != 0)
                {
                    _gpuFailed = true;
                    return null;
                }

                _ = PdhCollectQueryData(_query);
                return null;
            }

            if (PdhCollectQueryData(_query) != 0)
            {
                return null;
            }

            uint size = 0;
            const uint DoubleFormat = 0x00000200;
            var status = PdhGetFormattedCounterArray(_gpu, DoubleFormat, ref size, out var count, IntPtr.Zero);
            if (status != unchecked((int)0x800007D2) || size == 0) // PDH_MORE_DATA
            {
                return 0;
            }

            var buffer = Marshal.AllocHGlobal((int)size);
            try
            {
                if (PdhGetFormattedCounterArray(_gpu, DoubleFormat, ref size, out count, buffer) != 0)
                {
                    return null;
                }

                var sum = 0.0;
                var itemSize = Marshal.SizeOf<CounterItem>();
                for (var i = 0; i < count; i++)
                {
                    var item = Marshal.PtrToStructure<CounterItem>(buffer + (i * itemSize));
                    if (item.Status == 0)
                    {
                        sum += item.Value;
                    }
                }

                return Math.Clamp(sum, 0, 100);
            }
            finally
            {
                Marshal.FreeHGlobal(buffer);
            }
        }
        catch (Exception e) when (e is DllNotFoundException or EntryPointNotFoundException)
        {
            _gpuFailed = true;
            return null;
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MemoryStatus
    {
        public uint Length;
        public uint MemoryLoad;
        public ulong TotalPhys;
        public ulong AvailPhys;
        public ulong TotalPageFile;
        public ulong AvailPageFile;
        public ulong TotalVirtual;
        public ulong AvailVirtual;
        public ulong AvailExtendedVirtual;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct CounterItem
    {
        public IntPtr Name;
        public uint Status;
        public double Value;
    }

    [DllImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetSystemTimes(out long idle, out long kernel, out long user);

    [DllImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GlobalMemoryStatusEx(ref MemoryStatus status);

    [DllImport("pdh.dll", CharSet = CharSet.Unicode)]
    private static extern int PdhOpenQuery(string? dataSource, IntPtr userData, out IntPtr query);

    [DllImport("pdh.dll", CharSet = CharSet.Unicode)]
    private static extern int PdhAddEnglishCounter(IntPtr query, string path, IntPtr userData, out IntPtr counter);

    [DllImport("pdh.dll")]
    private static extern int PdhCollectQueryData(IntPtr query);

    [DllImport("pdh.dll", CharSet = CharSet.Unicode)]
    private static extern int PdhGetFormattedCounterArray(IntPtr counter, uint format, ref uint bufferSize, out uint itemCount, IntPtr items);

    [DllImport("pdh.dll")]
    private static extern int PdhCloseQuery(IntPtr query);
}
