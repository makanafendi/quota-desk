using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;

[assembly: AssemblyTitle("Quota Desk")]
[assembly: AssemblyDescription("Quota Desk")]
[assembly: AssemblyProduct("Quota Desk")]
[assembly: AssemblyVersion("1.2.1.0")]
[assembly: AssemblyFileVersion("1.2.1.0")]

namespace CodexUsage
{
    public static class Program
    {
        private const string MutexName = "Local\\UsageCheckerNativeSingleInstanceMutex";
        public const string AppUserModelId = "UsageChecker.App";
        private static Mutex _singleInstanceMutex;

        public static void ReleaseSingleInstanceMutex()
        {
            var m = _singleInstanceMutex;
            if (m == null) return;
            _singleInstanceMutex = null;
            try { m.ReleaseMutex(); } catch { }
            try { m.Dispose(); } catch { }
        }

        [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
        private static extern int SetCurrentProcessExplicitAppUserModelID(string AppID);

        private delegate bool EnumWindowsProc(IntPtr hWnd, IntPtr lParam);

        [DllImport("user32.dll")]
        private static extern bool EnumWindows(EnumWindowsProc lpEnumFunc, IntPtr lParam);

        [DllImport("user32.dll")]
        private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint lpdwProcessId);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern int GetWindowText(IntPtr hWnd, StringBuilder lpString, int nMaxCount);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern int GetClassName(IntPtr hWnd, StringBuilder lpClassName, int nMaxCount);

        [DllImport("user32.dll")]
        private static extern bool IsWindowVisible(IntPtr hWnd);

        [DllImport("user32.dll")]
        private static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);

        [DllImport("user32.dll")]
        private static extern bool IsIconic(IntPtr hWnd);

        [DllImport("user32.dll")]
        private static extern bool SetForegroundWindow(IntPtr hWnd);

        private static void BringExistingInstanceToFront()
        {
            try
            {
                var peerPids = new HashSet<uint>();
                using (var current = Process.GetCurrentProcess())
                {
                    Process[] procs = Process.GetProcessesByName(current.ProcessName);
                    foreach (var p in procs)
                    {
                        try
                        {
                            if (p.Id != current.Id)
                                peerPids.Add((uint)p.Id);
                        }
                        catch { }
                        finally { p.Dispose(); }
                    }
                }
                if (peerPids.Count == 0) return;

                IntPtr exactMatch = IntPtr.Zero;
                IntPtr fallbackWpf = IntPtr.Zero;
                EnumWindows(delegate (IntPtr hWnd, IntPtr lParam)
                {
                    uint pid;
                    GetWindowThreadProcessId(hWnd, out pid);
                    if (!peerPids.Contains(pid)) return true;

                    var titleBuf = new StringBuilder(256);
                    GetWindowText(hWnd, titleBuf, titleBuf.Capacity);
                    string title = titleBuf.ToString();

                    if (string.Equals(title, "Quota Desk", StringComparison.Ordinal) ||
                        string.Equals(title, "Usage Checker", StringComparison.Ordinal))
                    {
                        exactMatch = hWnd;
                        return false;
                    }

                    if (fallbackWpf == IntPtr.Zero && IsWindowVisible(hWnd) && !string.IsNullOrEmpty(title))
                    {
                        var clsBuf = new StringBuilder(256);
                        GetClassName(hWnd, clsBuf, clsBuf.Capacity);
                        if (clsBuf.ToString().StartsWith("HwndWrapper[", StringComparison.Ordinal))
                            fallbackWpf = hWnd;
                    }
                    return true;
                }, IntPtr.Zero);

                IntPtr target = exactMatch != IntPtr.Zero ? exactMatch : fallbackWpf;
                if (target != IntPtr.Zero)
                {
                    ShowWindow(target, IsIconic(target) ? 9 : 5);
                    SetForegroundWindow(target);
                }
            }
            catch { }
        }

        [STAThread]
        public static int Main(string[] args)
        {
            if (args != null && args.Length >= 2 && string.Equals(args[0], "--capture-stdin", StringComparison.Ordinal))
            {
                try
                {
                    string outPath = args[1];
                    using (var stdin = Console.OpenStandardInput())
                    using (var reader = new StreamReader(stdin, new System.Text.UTF8Encoding(false)))
                    {
                        string data = reader.ReadToEnd();
                        if (!string.IsNullOrWhiteSpace(data))
                            ActiveAuth.AtomicWriteFile(outPath, data);
                    }
                    try
                    {
                        using (var stdout = Console.OpenStandardOutput())
                        {
                            byte[] ok = System.Text.Encoding.ASCII.GetBytes("ok\n");
                            stdout.Write(ok, 0, ok.Length);
                            stdout.Flush();
                        }
                    }
                    catch { }
                    return 0;
                }
                catch
                {
                    return 1;
                }
            }

            try { SetCurrentProcessExplicitAppUserModelID(AppUserModelId); } catch { }
            try { ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12; } catch { }

            bool waitForMutex = false;
            if (args != null)
            {
                for (int i = 0; i < args.Length; i++)
                {
                    if (string.Equals(args[i], "--wait-mutex", StringComparison.Ordinal))
                        waitForMutex = true;
                }
            }

            string overrideDir = Environment.GetEnvironmentVariable("CODEX_USAGE_DATA_DIR");
            bool skipInitialRefresh = string.Equals(
                Environment.GetEnvironmentVariable("CODEX_USAGE_SKIP_LAUNCH_REFRESH"),
                "1",
                StringComparison.Ordinal);

            bool useSingleInstance = string.IsNullOrEmpty(overrideDir);

            if (useSingleInstance)
            {
                bool createdNew;
                var m = new Mutex(true, MutexName, out createdNew);
                if (!createdNew && waitForMutex)
                {
                    try
                    {
                        if (m.WaitOne(5000)) createdNew = true;
                    }
                    catch (AbandonedMutexException)
                    {
                        createdNew = true;
                    }
                }
                if (!createdNew)
                {
                    BringExistingInstanceToFront();
                    m.Dispose();
                    return 0;
                }
                _singleInstanceMutex = m;
                AppUpdater.BeforeRestartCallback = ReleaseSingleInstanceMutex;

                var sweepTask = Task.Run(delegate
                {
                    NativeDpapiVault.CleanupOrphanedTempHomes();
                    AppUpdater.CleanupOldUpdateArtifacts();
                });
                GC.KeepAlive(sweepTask);
            }

            try
            {
                string dataDir = !string.IsNullOrEmpty(overrideDir)
                    ? overrideDir
                    : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "codex-usage");
                Directory.CreateDirectory(dataDir);

                string statePath = Path.Combine(dataDir, "state.json");
                string vaultPath = Path.Combine(dataDir, "vault-native.json");
                string backupDir = Path.Combine(dataDir, "backups");

                var vault = new NativeDpapiVault(vaultPath);
                string codexAuthPath = string.IsNullOrEmpty(overrideDir) ? null : Path.Combine(overrideDir, "codex-auth.json");
                string grokAuthPath = string.IsNullOrEmpty(overrideDir) ? null : Path.Combine(overrideDir, "grok-auth.json");
                string claudeCredPath = string.IsNullOrEmpty(overrideDir) ? null : Path.Combine(overrideDir, "claude-credentials.json");
                var service = new AccountService(statePath, vault, backupDir, codexAuthPath, null, grokAuthPath, null, claudeCredPath);
                service.Load();

                var app = new Application();
                app.ShutdownMode = ShutdownMode.OnMainWindowClose;
                app.DispatcherUnhandledException += delegate (object s, System.Windows.Threading.DispatcherUnhandledExceptionEventArgs e)
                {
                    MessageBox.Show(
                        "An unexpected error occurred:\n\n" + e.Exception.Message,
                        "Quota Desk",
                        MessageBoxButton.OK,
                        MessageBoxImage.Error);
                    e.Handled = true;
                };

                var win = new MainWindow(service, skipInitialRefresh);
                app.MainWindow = win;
                app.Run(win);
                return 0;
            }
            catch (Exception ex)
            {
                MessageBox.Show(
                    "Quota Desk failed to start:\n\n" + ex.Message,
                    "Quota Desk",
                    MessageBoxButton.OK,
                    MessageBoxImage.Error);
                return 1;
            }
            finally
            {
                ReleaseSingleInstanceMutex();
            }
        }
    }
}
