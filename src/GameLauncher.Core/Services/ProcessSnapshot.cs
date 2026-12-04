using System.ComponentModel;
using System.Runtime.InteropServices;
using GameLauncher.Core.Models;

namespace GameLauncher.Core.Services;

/// <summary>
/// Momentaufnahme der Windows-Prozessliste. Sie enthält nur Namen und Nummern und öffnet keinen Prozess.
/// </summary>
public sealed class ProcessSnapshot
{
    private readonly ILookup<string, int> _idsByName;
    private readonly Func<int, string?> _pathOf;

    /// <param name="processes">Nummer und Dateiname, z. B. (4711, "Spiel.exe").</param>
    /// <param name="pathOf">Ermittelt den vollständigen Pfad oder null, wenn Windows ihn nicht herausgibt.</param>
    public ProcessSnapshot(IEnumerable<(int Id, string Name)> processes, Func<int, string?> pathOf)
    {
        _idsByName = processes.ToLookup(p => p.Name, p => p.Id, StringComparer.OrdinalIgnoreCase);
        _pathOf = pathOf;
    }

    public static ProcessSnapshot Capture() => new(NativeMethods.ListProcesses(), NativeMethods.GetProcessPath);

    /// <summary>Ob ein Prozess dieses Dateinamens läuft, z. B. "steam.exe".</summary>
    public bool Contains(string fileName) => _idsByName.Contains(fileName);

    public IEnumerable<int> IdsOf(string fileName) => _idsByName[fileName];

    /// <summary>
    /// Ob das Spiel läuft. Bei <see cref="Game.ProcessNames"/> genügt der Name. Bei den allgemeineren
    /// <see cref="Game.InstalledExecutables"/> muss die Datei zusätzlich im Spielordner liegen.
    /// </summary>
    public bool IsRunning(Game game) =>
        game.ProcessNames.Any(Contains)
        || game.InstalledExecutables.SelectMany(name => _idsByName[name]).Any(id => IsInside(game.InstallDirectory, id));

    /// <summary>
    /// Nummern der Prozesse, die zum Beenden des Spiels gehören. Strenger als <see cref="IsRunning"/>:
    /// Bei allgemeinen Dateinamen zählt nur, was nachweislich im Spielordner liegt.
    /// </summary>
    public IReadOnlyList<int> FindProcesses(Game game)
    {
        var names = game.InstalledExecutables.Count > 0 || !Directory.Exists(game.InstallDirectory)
            ? game.InstalledExecutables
            : GameExecutables.FindNames(game.InstallDirectory);
        return game.ProcessNames.SelectMany(IdsOf)
            .Concat(names.SelectMany(IdsOf).Where(id => _pathOf(id) is { } path && IsInside(game.InstallDirectory, path)))
            .Where(id => id != Environment.ProcessId)
            .Distinct()
            .ToList();
    }

    /// <summary>Geschützte Prozesse geben ihren Pfad nicht preis; dann entscheidet der Name.</summary>
    private bool IsInside(string directory, int processId) =>
        _pathOf(processId) is not { } path || IsInside(directory, path);

    private static bool IsInside(string directory, string path) =>
        path.StartsWith(Path.TrimEndingDirectorySeparator(directory) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);

    private static class NativeMethods
    {
        private const uint SnapProcess = 0x2;
        private const int MaxPath = 260;

        /// <summary>Geringstes Zugriffsrecht: erlaubt den Pfad, aber keinen Zugriff auf Speicher oder Ablauf.</summary>
        private const uint QueryLimitedInformation = 0x1000;

        private static readonly IntPtr InvalidHandle = new(-1);

        public static List<(int Id, string Name)> ListProcesses()
        {
            var snapshot = CreateToolhelp32Snapshot(SnapProcess, 0);
            if (snapshot == InvalidHandle)
            {
                throw new Win32Exception();
            }

            try
            {
                var result = new List<(int, string)>(400);
                var entry = new ProcessEntry { Size = (uint)Marshal.SizeOf<ProcessEntry>() };
                for (var more = Process32First(snapshot, ref entry); more; more = Process32Next(snapshot, ref entry))
                {
                    result.Add(((int)entry.ProcessId, entry.ExeFile));
                }

                return result;
            }
            finally
            {
                CloseHandle(snapshot);
            }
        }

        public static string? GetProcessPath(int processId)
        {
            var process = OpenProcess(QueryLimitedInformation, false, (uint)processId);
            if (process == IntPtr.Zero)
            {
                return null;
            }

            try
            {
                var buffer = new char[2048];
                var length = (uint)buffer.Length;
                return QueryFullProcessImageName(process, 0, buffer, ref length) ? new string(buffer, 0, (int)length) : null;
            }
            finally
            {
                CloseHandle(process);
            }
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct ProcessEntry
        {
            public uint Size;
            public uint Usage;
            public uint ProcessId;
            public IntPtr DefaultHeapId;
            public uint ModuleId;
            public uint Threads;
            public uint ParentProcessId;
            public int BasePriority;
            public uint Flags;

            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = MaxPath)]
            public string ExeFile;
        }

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern IntPtr CreateToolhelp32Snapshot(uint flags, uint processId);

        [DllImport("kernel32.dll", EntryPoint = "Process32FirstW", CharSet = CharSet.Unicode)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool Process32First(IntPtr snapshot, ref ProcessEntry entry);

        [DllImport("kernel32.dll", EntryPoint = "Process32NextW", CharSet = CharSet.Unicode)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool Process32Next(IntPtr snapshot, ref ProcessEntry entry);

        [DllImport("kernel32.dll")]
        private static extern IntPtr OpenProcess(uint access, [MarshalAs(UnmanagedType.Bool)] bool inherit, uint processId);

        [DllImport("kernel32.dll", EntryPoint = "QueryFullProcessImageNameW", CharSet = CharSet.Unicode)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool QueryFullProcessImageName(IntPtr process, uint flags, [Out] char[] path, ref uint length);

        [DllImport("kernel32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool CloseHandle(IntPtr handle);
    }
}
