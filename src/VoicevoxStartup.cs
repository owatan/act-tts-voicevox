using System;
using System.Diagnostics;
using System.IO;
using System.Threading;

namespace ActVoicevox
{
    internal static class VoicevoxStartup
    {
        internal static string FindExecutable()
        {
            foreach (string root in new[] {
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs"),
                Environment.GetEnvironmentVariable("ProgramW6432"),
                Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
                Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86) })
            {
                if (string.IsNullOrEmpty(root)) continue;
                string path = Path.Combine(root, "VOICEVOX", "VOICEVOX.exe");
                if (File.Exists(path)) return path;
            }
            return "";
        }

        private static bool IsRunning()
        {
            var processes = Process.GetProcessesByName("VOICEVOX");
            foreach (var process in processes) process.Dispose();
            return processes.Length != 0;
        }

        private static void Launch(string path)
        {
            if (string.IsNullOrWhiteSpace(path)) path = FindExecutable();
            if (!Path.IsPathRooted(path) || !string.Equals(Path.GetFileName(path), "VOICEVOX.exe",
                StringComparison.OrdinalIgnoreCase) || !File.Exists(path))
                throw new FileNotFoundException("「参照」で VOICEVOX.exe を指定してください。");
            var info = new ProcessStartInfo(path) { WorkingDirectory = Path.GetDirectoryName(path),
                UseShellExecute = false };
            using (Process.Start(info)) { } // The editor may have unsaved work. Never stop it with ACT.
        }

        internal static void Start(Settings settings, CancellationToken stop)
        {
            var probe = new Engine(settings);
            EnsureReady(() => probe.IsReady(stop), IsRunning, () => Launch(settings.VoicevoxPath), stop);
        }

        internal static void EnsureReady(Func<bool> ready, Func<bool> running, Action launch, CancellationToken stop)
        {
            stop.ThrowIfCancellationRequested();
            if (ready()) return;
            stop.ThrowIfCancellationRequested();
            if (!running()) launch();
            var elapsed = Stopwatch.StartNew();
            while (elapsed.Elapsed < TimeSpan.FromSeconds(60))
            {
                if (stop.WaitHandle.WaitOne(500)) stop.ThrowIfCancellationRequested();
                if (ready()) return;
            }
            throw new TimeoutException("VOICEVOX の起動と接続先ポートを確認してください。");
        }
    }
}
