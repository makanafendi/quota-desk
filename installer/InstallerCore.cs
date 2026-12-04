using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
using System.Text;
using System.Threading;
using Microsoft.Win32;

namespace CodexUsage
{
    public sealed class InstallOptions
    {
        public string InstallDir { get; set; }
        public string StartMenuDir { get; set; }
        public string DesktopDir { get; set; }
        public string UserDataDir { get; set; }
        public string UninstallRegistrySubKey { get; set; }
        public string RunRegistrySubKey { get; set; }
        public string RunValueName { get; set; }
        public bool CreateStartMenuShortcut { get; set; }
        public bool CreateDesktopShortcut { get; set; }
        public bool StartWithWindows { get; set; }
        public bool RemoveUserDataOnUninstall { get; set; }
        public bool LaunchAfterInstall { get; set; }
        public string SelfExePath { get; set; }
        public byte[] PayloadBytesOverride { get; set; }
        public bool SkipProcessTermination { get; set; }

        public InstallOptions()
        {
            string localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            string appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
            string desktop = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);

            InstallDir = Path.Combine(localAppData, "Programs", "Quota Desk");
            StartMenuDir = Path.Combine(appData, "Microsoft", "Windows", "Start Menu", "Programs");
            DesktopDir = desktop;
            UserDataDir = Path.Combine(appData, "codex-usage");
            UninstallRegistrySubKey = @"Software\Microsoft\Windows\CurrentVersion\Uninstall\UsageChecker";
            RunRegistrySubKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
            RunValueName = "Quota Desk";
            CreateStartMenuShortcut = true;
            CreateDesktopShortcut = true;
            StartWithWindows = false;
            RemoveUserDataOnUninstall = false;
            LaunchAfterInstall = true;
        }
    }

    public sealed class InstallStatus
    {
        public bool IsInstalled { get; set; }
        public string InstalledDir { get; set; }
        public string InstalledExePath { get; set; }
        public string InstalledVersion { get; set; }
        public bool HasStartMenuShortcut { get; set; }
        public bool HasDesktopShortcut { get; set; }
        public bool HasStartWithWindows { get; set; }
        public bool HasUserData { get; set; }
    }

    public sealed class UninstallResult
    {
        public bool RemovedUserData { get; set; }
        public bool NeedsDeferredSelfCleanup { get; set; }
        public string SelfExePath { get; set; }
        public string InstallDir { get; set; }
    }

    public static class InstallerCore
    {
        public const string AppDisplayName = "Quota Desk";
        public const string AppExeName = "Quota Desk.exe";
        public const string SetupExeName = "Quota Desk Setup.exe";
        public const string ShortcutFileName = "Quota Desk.lnk";
        public const string AppVersion = AppRelease.Version;
        public const string Publisher = "Quota Desk";
        public const string AppUserModelId = "UsageChecker.App";
        public const string PayloadResourceName = "UsageChecker.Payload.exe";
        private const string ShortcutDescription = "Monitor Codex, Cursor, Claude, and Antigravity quotas";

        private static readonly string[] LegacyProcessNames = { "Usage Checker", "Usage-Checker" };
        private static readonly string[] LegacyExeNames = { "Usage Checker.exe", "Usage-Checker.exe", "Codex-Usage.exe" };
        private static readonly string[] LegacySetupNames = { "Usage Checker Setup.exe" };
        private static readonly string[] LegacyShortcutNames = { "Usage Checker.lnk" };
        private static readonly string[] LegacyRunValueNames = { "Usage Checker" };
        private static readonly string[] LegacyWindowTitles = { "Usage Checker" };

        private delegate bool EnumWindowsProc(IntPtr hWnd, IntPtr lParam);

        [DllImport("user32.dll")]
        private static extern bool EnumWindows(EnumWindowsProc lpEnumFunc, IntPtr lParam);

        [DllImport("user32.dll")]
        private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint lpdwProcessId);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern int GetWindowText(IntPtr hWnd, StringBuilder lpString, int nMaxCount);

        [DllImport("user32.dll")]
        private static extern bool PostMessage(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);

        public static byte[] LoadEmbeddedPayloadBytes()
        {
            var asm = Assembly.GetExecutingAssembly();
            using (var stream = asm.GetManifestResourceStream(PayloadResourceName))
            {
                if (stream == null)
                    throw new InvalidOperationException("Embedded Quota Desk payload was not found inside this setup executable.");
                using (var ms = new MemoryStream())
                {
                    stream.CopyTo(ms);
                    return ms.ToArray();
                }
            }
        }

        public static InstallStatus DetectInstallState(InstallOptions opts)
        {
            if (opts == null) opts = new InstallOptions();
            string detectedDir = opts.InstallDir;
            string detectedVer = null;
            bool regPresent = false;

            try
            {
                using (var key = Registry.CurrentUser.OpenSubKey(opts.UninstallRegistrySubKey, false))
                {
                    if (key != null)
                    {
                        regPresent = true;
                        string regLoc = key.GetValue("InstallLocation") as string;
                        if (!string.IsNullOrWhiteSpace(regLoc))
                            detectedDir = regLoc.Trim().TrimEnd('\\');
                        detectedVer = key.GetValue("DisplayVersion") as string;
                    }
                }
            }
            catch { }

            string exePath = null;
            bool exeExists = false;
            if (!string.IsNullOrEmpty(detectedDir))
            {
                exePath = Path.Combine(detectedDir, AppExeName);
                exeExists = File.Exists(exePath);
                if (!exeExists)
                {
                    foreach (string legacyName in LegacyExeNames)
                    {
                        string candidate = Path.Combine(detectedDir, legacyName);
                        if (!File.Exists(candidate)) continue;
                        exePath = candidate;
                        exeExists = true;
                        break;
                    }
                }
            }
            if (exeExists && string.IsNullOrEmpty(detectedVer))
            {
                try
                {
                    var vi = FileVersionInfo.GetVersionInfo(exePath);
                    if (!string.IsNullOrWhiteSpace(vi.ProductVersion))
                        detectedVer = vi.ProductVersion;
                }
                catch { }
            }

            bool hasStartMenu = ShortcutExists(opts.StartMenuDir, ShortcutFileName);
            bool hasDesktop = ShortcutExists(opts.DesktopDir, ShortcutFileName);

            bool hasRun = false;
            try
            {
                using (var runKey = Registry.CurrentUser.OpenSubKey(opts.RunRegistrySubKey, false))
                {
                    if (runKey != null)
                    {
                        string val = runKey.GetValue(opts.RunValueName) as string;
                        hasRun = !string.IsNullOrWhiteSpace(val);
                        if (!hasRun)
                        {
                            foreach (string legacyName in LegacyRunValueNames)
                            {
                                string legacyVal = runKey.GetValue(legacyName) as string;
                                if (string.IsNullOrWhiteSpace(legacyVal)) continue;
                                hasRun = true;
                                break;
                            }
                        }
                    }
                }
            }
            catch { }

            bool hasData = !string.IsNullOrEmpty(opts.UserDataDir) && Directory.Exists(opts.UserDataDir);

            return new InstallStatus
            {
                IsInstalled = exeExists || regPresent,
                InstalledDir = detectedDir,
                InstalledExePath = exePath,
                InstalledVersion = !string.IsNullOrEmpty(detectedVer) ? detectedVer : AppVersion,
                HasStartMenuShortcut = hasStartMenu,
                HasDesktopShortcut = hasDesktop,
                HasStartWithWindows = hasRun,
                HasUserData = hasData
            };
        }

        public static void StopRunningUsageChecker()
        {
            var names = new List<string> { "Quota Desk" };
            names.AddRange(LegacyProcessNames);
            int myPid = 0;
            try { myPid = Process.GetCurrentProcess().Id; } catch { }

            var running = new List<Process>();
            foreach (var procName in names)
            {
                try
                {
                    foreach (var p in Process.GetProcessesByName(procName))
                    {
                        if (p.Id == myPid) { p.Dispose(); continue; }
                        running.Add(p);
                    }
                }
                catch { }
            }

            if (running.Count == 0) return;

            var pidSet = new HashSet<uint>();
            foreach (var p in running)
            {
                try { pidSet.Add((uint)p.Id); } catch { }
            }

            try
            {
                EnumWindows(delegate (IntPtr hWnd, IntPtr lParam)
                {
                    uint pid;
                    GetWindowThreadProcessId(hWnd, out pid);
                    if (!pidSet.Contains(pid)) return true;
                    var sb = new StringBuilder(128);
                    GetWindowText(hWnd, sb, sb.Capacity);
                    string windowTitle = sb.ToString();
                    if (string.Equals(windowTitle, AppDisplayName, StringComparison.Ordinal) || IsLegacyWindowTitle(windowTitle))
                    {
                        PostMessage(hWnd, 0x0010, IntPtr.Zero, IntPtr.Zero);
                    }
                    return true;
                }, IntPtr.Zero);
            }
            catch { }

            foreach (var p in running)
            {
                try
                {
                    if (!p.WaitForExit(2200))
                    {
                        try { p.Kill(); } catch { }
                        try { p.WaitForExit(1500); } catch { }
                    }
                }
                catch { }
                finally { p.Dispose(); }
            }
            Thread.Sleep(200);
        }

        public static string InstallOrRepair(InstallOptions opts, Action<int, string> onProgress = null)
        {
            if (opts == null) throw new ArgumentNullException("opts");
            if (string.IsNullOrWhiteSpace(opts.InstallDir))
                throw new InvalidOperationException("Install directory cannot be empty.");

            string installDir = Path.GetFullPath(opts.InstallDir.Trim());
            string targetExe = Path.Combine(installDir, AppExeName);
            string targetSetup = Path.Combine(installDir, SetupExeName);

            Notify(onProgress, 10, "Checking running instances…");
            if (!opts.SkipProcessTermination)
                StopRunningUsageChecker();

            Notify(onProgress, 25, "Preparing install folder…");
            Directory.CreateDirectory(installDir);

            Notify(onProgress, 45, "Installing Quota Desk.exe…");
            byte[] payload = opts.PayloadBytesOverride ?? LoadEmbeddedPayloadBytes();
            AtomicWriteBytes(targetExe, payload);

            string selfExe = opts.SelfExePath;
            if (string.IsNullOrEmpty(selfExe))
            {
                try { selfExe = Assembly.GetEntryAssembly() != null ? Assembly.GetEntryAssembly().Location : null; } catch { }
            }
            if (!string.IsNullOrEmpty(selfExe) && File.Exists(selfExe) &&
                !PathsEqual(selfExe, targetSetup))
            {
                Notify(onProgress, 60, "Registering Repair & Uninstall helper…");
                byte[] selfBytes = File.ReadAllBytes(selfExe);
                AtomicWriteBytes(targetSetup, selfBytes);
            }

            Notify(onProgress, 75, "Creating shortcuts…");
            if (!string.IsNullOrEmpty(opts.StartMenuDir))
            {
                string startLnk = Path.Combine(opts.StartMenuDir, ShortcutFileName);
                if (opts.CreateStartMenuShortcut)
                {
                    Directory.CreateDirectory(opts.StartMenuDir);
                    ShellShortcutHelper.CreateShortcut(startLnk, targetExe, installDir, ShortcutDescription, AppUserModelId);
                }
                else
                {
                    TryDeleteFile(startLnk);
                }
            }

            if (!string.IsNullOrEmpty(opts.DesktopDir))
            {
                string deskLnk = Path.Combine(opts.DesktopDir, ShortcutFileName);
                if (opts.CreateDesktopShortcut)
                {
                    Directory.CreateDirectory(opts.DesktopDir);
                    ShellShortcutHelper.CreateShortcut(deskLnk, targetExe, installDir, ShortcutDescription, AppUserModelId);
                }
                else
                {
                    TryDeleteFile(deskLnk);
                }
            }

            RemoveLegacyProductFiles(installDir, opts.StartMenuDir, opts.DesktopDir);

            Notify(onProgress, 88, "Updating Windows Installed Apps & startup…");
            WriteStartWithWindows(opts, targetExe, opts.StartWithWindows);
            WriteUninstallRegistration(opts, installDir, targetExe, File.Exists(targetSetup) ? targetSetup : (selfExe ?? targetSetup), payload.Length);

            Notify(onProgress, 100, "Done!");
            return targetExe;
        }

        public static UninstallResult Uninstall(InstallOptions opts, Action<int, string> onProgress = null)
        {
            if (opts == null) throw new ArgumentNullException("opts");
            var detected = DetectInstallState(opts);
            string installDir = !string.IsNullOrWhiteSpace(detected.InstalledDir)
                ? Path.GetFullPath(detected.InstalledDir.Trim())
                : Path.GetFullPath(opts.InstallDir.Trim());

            Notify(onProgress, 15, "Closing Quota Desk…");
            if (!opts.SkipProcessTermination)
                StopRunningUsageChecker();

            Notify(onProgress, 35, "Removing shortcuts and startup entry…");
            if (!string.IsNullOrEmpty(opts.StartMenuDir))
                TryDeleteFile(Path.Combine(opts.StartMenuDir, ShortcutFileName));
            if (!string.IsNullOrEmpty(opts.DesktopDir))
                TryDeleteFile(Path.Combine(opts.DesktopDir, ShortcutFileName));
            RemoveLegacyProductFiles(installDir, opts.StartMenuDir, opts.DesktopDir);
            WriteStartWithWindows(opts, null, false);

            Notify(onProgress, 55, "Removing Windows Installed Apps entry…");
            try
            {
                Registry.CurrentUser.DeleteSubKeyTree(opts.UninstallRegistrySubKey, false);
            }
            catch { }

            Notify(onProgress, 75, "Removing application files…");
            TryDeleteFile(Path.Combine(installDir, AppExeName));
            RemoveLegacyProductFiles(installDir, null, null);

            string selfExe = opts.SelfExePath;
            if (string.IsNullOrEmpty(selfExe))
            {
                try { selfExe = Assembly.GetEntryAssembly() != null ? Assembly.GetEntryAssembly().Location : null; } catch { }
            }

            bool runningFromInstallDir = !string.IsNullOrEmpty(selfExe) && IsPathInsideDirectory(selfExe, installDir);
            bool needsDeferred = false;

            if (!runningFromInstallDir)
            {
                TryDeleteFile(Path.Combine(installDir, SetupExeName));
                TryDeleteEmptyDirectory(installDir);
            }
            else
            {
                needsDeferred = true;
            }

            bool removedData = false;
            if (opts.RemoveUserDataOnUninstall && !string.IsNullOrEmpty(opts.UserDataDir) && Directory.Exists(opts.UserDataDir))
            {
                Notify(onProgress, 90, "Removing saved accounts and local vault…");
                ShredDirectorySafe(opts.UserDataDir);
                removedData = !Directory.Exists(opts.UserDataDir);
            }

            Notify(onProgress, 100, "Uninstall complete.");
            return new UninstallResult
            {
                RemovedUserData = removedData,
                NeedsDeferredSelfCleanup = needsDeferred,
                SelfExePath = selfExe,
                InstallDir = installDir
            };
        }

        public static void ScheduleDeferredSelfCleanup(string selfExePath, string installDir)
        {
            if (string.IsNullOrWhiteSpace(selfExePath) || string.IsNullOrWhiteSpace(installDir)) return;
            try
            {
                string safeSelf = selfExePath.Replace("\"", "");
                string safeDir = installDir.TrimEnd('\\').Replace("\"", "");
                string cmdArgs = string.Format(
                    "/d /c ping 127.0.0.1 -n 3 > nul & del /f /q \"{0}\" > nul 2>&1 & rd \"{1}\" > nul 2>&1",
                    safeSelf, safeDir);
                var psi = new ProcessStartInfo(Environment.GetEnvironmentVariable("ComSpec") ?? "cmd.exe", cmdArgs)
                {
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    WindowStyle = ProcessWindowStyle.Hidden
                };
                Process.Start(psi);
            }
            catch { }
        }

        private static void WriteStartWithWindows(InstallOptions opts, string targetExe, bool enable)
        {
            if (string.IsNullOrEmpty(opts.RunRegistrySubKey) || string.IsNullOrEmpty(opts.RunValueName)) return;
            try
            {
                using (var key = Registry.CurrentUser.CreateSubKey(opts.RunRegistrySubKey))
                {
                    if (key == null) return;
                    foreach (string legacyName in LegacyRunValueNames)
                        key.DeleteValue(legacyName, false);
                    if (enable && !string.IsNullOrEmpty(targetExe))
                        key.SetValue(opts.RunValueName, "\"" + targetExe + "\"", RegistryValueKind.String);
                    else
                        key.DeleteValue(opts.RunValueName, false);
                }
            }
            catch { }
        }

        private static void WriteUninstallRegistration(
            InstallOptions opts,
            string installDir,
            string targetExe,
            string setupExe,
            long payloadBytes)
        {
            if (string.IsNullOrEmpty(opts.UninstallRegistrySubKey)) return;
            using (var key = Registry.CurrentUser.CreateSubKey(opts.UninstallRegistrySubKey))
            {
                if (key == null)
                    throw new InvalidOperationException("Failed to register Quota Desk in Windows Installed Apps.");

                long totalKb = Math.Max(512, (payloadBytes * 2) / 1024);
                key.SetValue("DisplayName", AppDisplayName, RegistryValueKind.String);
                key.SetValue("DisplayVersion", AppVersion, RegistryValueKind.String);
                key.SetValue("Publisher", Publisher, RegistryValueKind.String);
                key.SetValue("DisplayIcon", targetExe + ",0", RegistryValueKind.String);
                key.SetValue("InstallLocation", installDir, RegistryValueKind.String);
                key.SetValue("InstallDate", DateTime.Now.ToString("yyyyMMdd"), RegistryValueKind.String);
                key.SetValue("UninstallString", "\"" + setupExe + "\" --uninstall", RegistryValueKind.String);
                key.SetValue("QuietUninstallString", "\"" + setupExe + "\" --uninstall --silent", RegistryValueKind.String);
                key.SetValue("ModifyPath", "\"" + setupExe + "\" --repair", RegistryValueKind.String);
                key.SetValue("EstimatedSize", (int)totalKb, RegistryValueKind.DWord);
                key.SetValue("NoModify", 0, RegistryValueKind.DWord);
                key.SetValue("NoRepair", 0, RegistryValueKind.DWord);
            }
        }

        private static void AtomicWriteBytes(string targetPath, byte[] data)
        {
            string dir = Path.GetDirectoryName(targetPath);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            string tmp = targetPath + ".tmp." + Guid.NewGuid().ToString("N").Substring(0, 8);
            File.WriteAllBytes(tmp, data);

            Exception lastErr = null;
            for (int attempt = 0; attempt < 6; attempt++)
            {
                try
                {
                    if (File.Exists(targetPath))
                        File.Replace(tmp, targetPath, null);
                    else
                        File.Move(tmp, targetPath);
                    return;
                }
                catch (Exception ex)
                {
                    lastErr = ex;
                    Thread.Sleep(150 * (attempt + 1));
                }
            }
            TryDeleteFile(tmp);
            throw lastErr;
        }

        private static bool ShortcutExists(string dir, string fileName)
        {
            if (string.IsNullOrEmpty(dir)) return false;
            if (File.Exists(Path.Combine(dir, fileName))) return true;
            foreach (string legacyName in LegacyShortcutNames)
            {
                if (File.Exists(Path.Combine(dir, legacyName))) return true;
            }
            return false;
        }

        private static bool IsLegacyWindowTitle(string title)
        {
            if (string.IsNullOrEmpty(title)) return false;
            foreach (string legacyTitle in LegacyWindowTitles)
            {
                if (string.Equals(title, legacyTitle, StringComparison.Ordinal)) return true;
            }
            return false;
        }

        private static void RemoveLegacyProductFiles(string installDir, string startMenuDir, string desktopDir)
        {
            if (!string.IsNullOrEmpty(installDir))
            {
                foreach (string name in LegacyExeNames)
                    TryDeleteFile(Path.Combine(installDir, name));
                foreach (string name in LegacySetupNames)
                    TryDeleteFile(Path.Combine(installDir, name));
            }
            if (!string.IsNullOrEmpty(startMenuDir))
            {
                foreach (string name in LegacyShortcutNames)
                    TryDeleteFile(Path.Combine(startMenuDir, name));
            }
            if (!string.IsNullOrEmpty(desktopDir))
            {
                foreach (string name in LegacyShortcutNames)
                    TryDeleteFile(Path.Combine(desktopDir, name));
            }
        }

        private static void TryDeleteFile(string path)
        {
            if (string.IsNullOrEmpty(path) || !File.Exists(path)) return;
            for (int i = 0; i < 4; i++)
            {
                try { File.Delete(path); return; }
                catch { Thread.Sleep(100 * (i + 1)); }
            }
        }

        private static void TryDeleteEmptyDirectory(string dirPath)
        {
            if (string.IsNullOrEmpty(dirPath) || !Directory.Exists(dirPath)) return;
            for (int i = 0; i < 4; i++)
            {
                try
                {
                    if (Directory.Exists(dirPath))
                        Directory.Delete(dirPath, false);
                    return;
                }
                catch { Thread.Sleep(120 * (i + 1)); }
            }
        }

        private static void TryDeleteDirectoryRecursive(string dirPath)
        {
            if (string.IsNullOrEmpty(dirPath) || !Directory.Exists(dirPath)) return;
            for (int i = 0; i < 4; i++)
            {
                try
                {
                    if (Directory.Exists(dirPath))
                        Directory.Delete(dirPath, true);
                    return;
                }
                catch { Thread.Sleep(120 * (i + 1)); }
            }
        }

        private static void ShredDirectorySafe(string dirPath)
        {
            if (string.IsNullOrEmpty(dirPath) || !Directory.Exists(dirPath)) return;
            try
            {
                foreach (var file in Directory.GetFiles(dirPath, "*", SearchOption.AllDirectories))
                {
                    try
                    {
                        var fi = new FileInfo(file);
                        if (fi.Length > 0 && fi.Length <= 8 * 1024 * 1024)
                            File.WriteAllBytes(file, new byte[fi.Length]);
                        File.Delete(file);
                    }
                    catch { }
                }
            }
            catch { }
            TryDeleteDirectoryRecursive(dirPath);
        }

        private static bool PathsEqual(string a, string b)
        {
            try
            {
                return string.Equals(
                    Path.GetFullPath(a).TrimEnd('\\'),
                    Path.GetFullPath(b).TrimEnd('\\'),
                    StringComparison.OrdinalIgnoreCase);
            }
            catch { return false; }
        }

        private static bool IsPathInsideDirectory(string filePath, string dirPath)
        {
            try
            {
                string fullFile = Path.GetFullPath(filePath);
                string fullDir = Path.GetFullPath(dirPath).TrimEnd('\\') + "\\";
                return fullFile.StartsWith(fullDir, StringComparison.OrdinalIgnoreCase);
            }
            catch { return false; }
        }

        private static void Notify(Action<int, string> onProgress, int pct, string msg)
        {
            if (onProgress == null) return;
            try { onProgress(pct, msg); } catch { }
        }
    }

    public static class ShellShortcutHelper
    {
        private static readonly Guid CLSID_ShellLink = new Guid("00021401-0000-0000-C000-000000000046");
        private static readonly Guid FMTID_AppUserModel = new Guid("9F4C2855-9F79-4B39-A8D0-E1D42DE1D5F3");

        [StructLayout(LayoutKind.Sequential, Pack = 4)]
        private struct PROPERTYKEY
        {
            public Guid fmtid;
            public uint pid;
        }

        [StructLayout(LayoutKind.Explicit)]
        private struct PROPVARIANT
        {
            [FieldOffset(0)] public ushort vt;
            [FieldOffset(8)] public IntPtr ptrVal;
            [FieldOffset(16)] public ulong padding;
        }

        [DllImport("ole32.dll")]
        private static extern int PropVariantClear(ref PROPVARIANT pvar);

        [ComImport]
        [Guid("000214F9-0000-0000-C000-000000000046")]
        [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IShellLinkW
        {
            void GetPath([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszFile, int cchMaxPath, IntPtr pfd, uint fFlags);
            void GetIDList(out IntPtr ppidl);
            void SetIDList(IntPtr pidl);
            void GetDescription([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszName, int cchMaxName);
            void SetDescription([MarshalAs(UnmanagedType.LPWStr)] string pszName);
            void GetWorkingDirectory([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszDir, int cchMaxPath);
            void SetWorkingDirectory([MarshalAs(UnmanagedType.LPWStr)] string pszDir);
            void GetArguments([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszArgs, int cchMaxPath);
            void SetArguments([MarshalAs(UnmanagedType.LPWStr)] string pszArgs);
            void GetHotkey(out short pwHotkey);
            void SetHotkey(short wHotkey);
            void GetShowCmd(out int piShowCmd);
            void SetShowCmd(int iShowCmd);
            void GetIconLocation([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszIconPath, int cchIconPath, out int piIcon);
            void SetIconLocation([MarshalAs(UnmanagedType.LPWStr)] string pszIconPath, int iIcon);
            void SetRelativePath([MarshalAs(UnmanagedType.LPWStr)] string pszPathRel, uint dwReserved);
            void Resolve(IntPtr hwnd, uint fFlags);
            void SetPath([MarshalAs(UnmanagedType.LPWStr)] string pszFile);
        }

        [ComImport]
        [Guid("886D8EEB-8CF2-4446-8D02-CDBA1DBDCF99")]
        [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IPropertyStore
        {
            int GetCount(out uint cProps);
            int GetAt(uint iProp, out PROPERTYKEY pkey);
            int GetValue(ref PROPERTYKEY key, out PROPVARIANT pv);
            int SetValue(ref PROPERTYKEY key, ref PROPVARIANT pv);
            int Commit();
        }

        private static void RunOnSta(Action action)
        {
            if (Thread.CurrentThread.GetApartmentState() == ApartmentState.STA)
            {
                action();
                return;
            }
            Exception captured = null;
            var t = new Thread((ThreadStart)delegate
            {
                try { action(); }
                catch (Exception ex) { captured = ex; }
            });
            t.SetApartmentState(ApartmentState.STA);
            t.Start();
            t.Join();
            if (captured != null) throw captured;
        }

        public static void CreateShortcut(
            string shortcutPath,
            string targetExePath,
            string workingDirectory,
            string description,
            string appUserModelId)
        {
            RunOnSta(delegate
            {
                Type shellType = Type.GetTypeFromCLSID(CLSID_ShellLink);
                object linkObj = Activator.CreateInstance(shellType);
                try
                {
                    var link = (IShellLinkW)linkObj;
                    link.SetPath(targetExePath);
                    if (!string.IsNullOrEmpty(workingDirectory))
                        link.SetWorkingDirectory(workingDirectory);
                    if (!string.IsNullOrEmpty(description))
                        link.SetDescription(description);
                    link.SetIconLocation(targetExePath, 0);

                    if (!string.IsNullOrEmpty(appUserModelId))
                    {
                        var propStore = (IPropertyStore)linkObj;
                        var key = new PROPERTYKEY { fmtid = FMTID_AppUserModel, pid = 5 };
                        var pv = new PROPVARIANT
                        {
                            vt = 31,
                            ptrVal = Marshal.StringToCoTaskMemUni(appUserModelId)
                        };
                        try
                        {
                            propStore.SetValue(ref key, ref pv);
                            propStore.Commit();
                        }
                        finally
                        {
                            PropVariantClear(ref pv);
                        }
                    }

                    var persist = (IPersistFile)linkObj;
                    persist.Save(shortcutPath, true);
                }
                finally
                {
                    Marshal.FinalReleaseComObject(linkObj);
                }
            });
        }

        public static string ReadShortcutTargetPath(string shortcutPath)
        {
            if (string.IsNullOrEmpty(shortcutPath) || !File.Exists(shortcutPath)) return null;
            string result = null;
            RunOnSta(delegate
            {
                Type shellType = Type.GetTypeFromCLSID(CLSID_ShellLink);
                object linkObj = Activator.CreateInstance(shellType);
                try
                {
                    var persist = (IPersistFile)linkObj;
                    persist.Load(shortcutPath, 0);
                    var link = (IShellLinkW)linkObj;
                    var sb = new StringBuilder(1024);
                    link.GetPath(sb, sb.Capacity, IntPtr.Zero, 0);
                    result = sb.ToString();
                }
                finally
                {
                    Marshal.FinalReleaseComObject(linkObj);
                }
            });
            return result;
        }

        public static string ReadShortcutAppUserModelId(string shortcutPath)
        {
            if (string.IsNullOrEmpty(shortcutPath) || !File.Exists(shortcutPath)) return null;
            string result = null;
            RunOnSta(delegate
            {
                Type shellType = Type.GetTypeFromCLSID(CLSID_ShellLink);
                object linkObj = Activator.CreateInstance(shellType);
                try
                {
                    var persist = (IPersistFile)linkObj;
                    persist.Load(shortcutPath, 0);
                    var propStore = (IPropertyStore)linkObj;
                    var key = new PROPERTYKEY { fmtid = FMTID_AppUserModel, pid = 5 };
                    PROPVARIANT pv;
                    int hr = propStore.GetValue(ref key, out pv);
                    try
                    {
                        if (hr == 0 && pv.vt == 31 && pv.ptrVal != IntPtr.Zero)
                            result = Marshal.PtrToStringUni(pv.ptrVal);
                    }
                    finally
                    {
                        PropVariantClear(ref pv);
                    }
                }
                finally
                {
                    Marshal.FinalReleaseComObject(linkObj);
                }
            });
            return result;
        }
    }
}
