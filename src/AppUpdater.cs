using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Reflection;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Win32;

namespace CodexUsage
{
    public enum UpdateStage
    {
        Idle = 0,
        Checking = 1,
        Available = 2,
        Downloading = 3,
        Installing = 4,
        ReadyToRestart = 5,
        Error = 6
    }

    public sealed class UpdateState
    {
        public UpdateStage Stage { get; set; }
        public string LatestVersion { get; set; }
        public string AssetUrl { get; set; }
        public int DownloadPercent { get; set; }
        public string SetupPath { get; set; }
        public string TargetExePath { get; set; }
        public string ErrorMessage { get; set; }

        public UpdateState()
        {
            Stage = UpdateStage.Idle;
            DownloadPercent = -1;
        }

        public UpdateState Clone()
        {
            return new UpdateState
            {
                Stage = Stage,
                LatestVersion = LatestVersion,
                AssetUrl = AssetUrl,
                DownloadPercent = DownloadPercent,
                SetupPath = SetupPath,
                TargetExePath = TargetExePath,
                ErrorMessage = ErrorMessage
            };
        }
    }

    public static class AppUpdater
    {
        private const string InnoUninstallKey = @"Software\Microsoft\Windows\CurrentVersion\Uninstall\{8B3F2D4E-9A1C-4E6B-B8E1-7C3F9D2A1E44}_is1";
        private const string LegacyUninstallKey = @"Software\Microsoft\Windows\CurrentVersion\Uninstall\UsageChecker";
        private static readonly HttpClient Http = CreateClient();
        private static readonly object StateLock = new object();
        private static UpdateState _current = new UpdateState();
        private static bool _operationBusy;

        public static event Action<UpdateState> StateChanged;
        public static Action BeforeRestartCallback;

        private static HttpClient CreateClient()
        {
            try { ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12; } catch { }
            var client = new HttpClient();
            client.Timeout = TimeSpan.FromMinutes(5);
            client.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent", "QuotaDesk");
            client.DefaultRequestHeaders.TryAddWithoutValidation("Accept", "application/vnd.github+json");
            return client;
        }

        public static UpdateState GetCurrentState()
        {
            lock (StateLock)
            {
                return _current.Clone();
            }
        }

        public static void SetStateForTesting(UpdateState state)
        {
            PublishState(state != null ? state.Clone() : new UpdateState());
        }

        private static void PublishState(UpdateState next)
        {
            UpdateState snapshot;
            lock (StateLock)
            {
                _current = next ?? new UpdateState();
                snapshot = _current.Clone();
            }
            var handler = StateChanged;
            if (handler != null)
            {
                try { handler(snapshot); } catch { }
            }
        }

        public static string NormalizeVersionText(string tag)
        {
            if (string.IsNullOrWhiteSpace(tag)) return "";
            string text = tag.Trim();
            if (text.StartsWith("v", StringComparison.OrdinalIgnoreCase))
                text = text.Substring(1);
            int cut = text.IndexOfAny(new[] { '-', '+' });
            if (cut > 0) text = text.Substring(0, cut);
            return text.Trim();
        }

        public static bool TryParseReleaseVersion(string tag, out Version version)
        {
            version = null;
            string text = NormalizeVersionText(tag);
            if (string.IsNullOrEmpty(text)) return false;
            return Version.TryParse(text, out version);
        }

        public static bool IsNewerRelease(string current, string tag)
        {
            Version currentVersion;
            Version nextVersion;
            if (!TryParseReleaseVersion(current, out currentVersion)) return false;
            if (!TryParseReleaseVersion(tag, out nextVersion)) return false;
            return nextVersion > currentVersion;
        }

        public static string ReadTagName(string releaseJson)
        {
            var root = JsonUtil.DeserializeDict(releaseJson);
            return root == null ? null : JsonUtil.GetString(root, "tag_name");
        }

        public static string PickSetupAssetUrl(string releaseJson)
        {
            var root = JsonUtil.DeserializeDict(releaseJson);
            if (root == null) return null;
            object assetsObj;
            if (!root.TryGetValue("assets", out assetsObj) || assetsObj == null) return null;
            var list = assetsObj as IEnumerable;
            if (list == null || assetsObj is string) return null;

            string fallback = null;
            foreach (var item in list)
            {
                var asset = item as Dictionary<string, object>;
                if (asset == null) continue;
                string name = JsonUtil.GetString(asset, "name") ?? "";
                string url = JsonUtil.GetString(asset, "browser_download_url");
                if (string.IsNullOrEmpty(url)) continue;
                if (!name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) continue;
                if (name.IndexOf("setup", StringComparison.OrdinalIgnoreCase) >= 0)
                    return url;
                if (fallback == null) fallback = url;
            }
            return fallback;
        }

        public static string BuildSilentUpdateArgs()
        {
            return "/VERYSILENT /SUPPRESSMSGBOXES /NORESTART /CLOSEAPPLICATIONS /LAUNCHAFTERUPDATE=1";
        }

        public static string BuildBackgroundInstallArgs(string installDir)
        {
            if (string.IsNullOrWhiteSpace(installDir))
                return "/VERYSILENT /SUPPRESSMSGBOXES /NORESTART /NOCLOSEAPPLICATIONS";
            string cleanDir = installDir.Trim().TrimEnd('\\');
            return "/VERYSILENT /SUPPRESSMSGBOXES /NORESTART /NOCLOSEAPPLICATIONS /DIR=\"" + cleanDir + "\"";
        }

        public static string BuildRestartArgs()
        {
            return "--wait-mutex";
        }

        public static string ResolveSelfExePath()
        {
            try
            {
                var asm = Assembly.GetEntryAssembly();
                if (asm == null) return null;
                string loc = asm.Location;
                if (string.IsNullOrEmpty(loc) || !File.Exists(loc)) return null;
                string name = Path.GetFileName(loc);
                if (string.Equals(name, "Quota Desk.exe", StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(name, "Usage Checker.exe", StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(name, "Usage-Checker.exe", StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(name, "Codex-Usage.exe", StringComparison.OrdinalIgnoreCase))
                {
                    return loc;
                }
            }
            catch { }
            return null;
        }

        private static string ReadRegistryInstallLocation(string subKey)
        {
            try
            {
                using (var key = Registry.CurrentUser.OpenSubKey(subKey, false))
                {
                    if (key == null) return null;
                    object val = key.GetValue("InstallLocation") ?? key.GetValue("Inno Setup: App Path");
                    string s = val as string;
                    return string.IsNullOrWhiteSpace(s) ? null : s.Trim().Trim('"').TrimEnd('\\');
                }
            }
            catch
            {
                return null;
            }
        }

        private static bool PathsEqual(string a, string b)
        {
            if (string.IsNullOrWhiteSpace(a) || string.IsNullOrWhiteSpace(b)) return false;
            try
            {
                string pa = Path.GetFullPath(a.Trim()).TrimEnd('\\');
                string pb = Path.GetFullPath(b.Trim()).TrimEnd('\\');
                return string.Equals(pa, pb, StringComparison.OrdinalIgnoreCase);
            }
            catch
            {
                return false;
            }
        }

        public static bool IsInstalledDirectory(string dirPath)
        {
            if (string.IsNullOrWhiteSpace(dirPath)) return false;
            string localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            string[] knownDirs = new[]
            {
                Path.Combine(localAppData, "Programs", "Quota Desk"),
                Path.Combine(localAppData, "Programs", "Usage Checker"),
                ReadRegistryInstallLocation(InnoUninstallKey),
                ReadRegistryInstallLocation(LegacyUninstallKey)
            };
            for (int i = 0; i < knownDirs.Length; i++)
            {
                if (PathsEqual(dirPath, knownDirs[i]))
                    return true;
            }
            try
            {
                if (File.Exists(Path.Combine(dirPath, "unins000.exe")))
                    return true;
            }
            catch { }
            return false;
        }

        public static string ResolveInstallTarget(string selfExePath, out bool replaceInPlace)
        {
            replaceInPlace = false;
            if (!string.IsNullOrEmpty(selfExePath))
            {
                string selfDir = Path.GetDirectoryName(selfExePath);
                if (IsInstalledDirectory(selfDir))
                {
                    replaceInPlace = true;
                    return selfDir;
                }
            }

            string fromReg = ReadRegistryInstallLocation(InnoUninstallKey) ?? ReadRegistryInstallLocation(LegacyUninstallKey);
            if (!string.IsNullOrEmpty(fromReg))
                return fromReg;

            string localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            return Path.Combine(localAppData, "Programs", "Quota Desk");
        }

        public static bool StageSelfBinaryForInstall(string selfExePath, out string backupOldPath)
        {
            backupOldPath = null;
            if (string.IsNullOrEmpty(selfExePath) || !File.Exists(selfExePath))
                return false;

            string baseOld = selfExePath + ".old";
            string candidate = baseOld;
            try
            {
                if (File.Exists(baseOld))
                {
                    try { File.Delete(baseOld); }
                    catch
                    {
                        candidate = selfExePath + ".old." + Process.GetCurrentProcess().Id;
                        if (File.Exists(candidate))
                            candidate = selfExePath + ".old." + Guid.NewGuid().ToString("N").Substring(0, 6);
                    }
                }
                File.Move(selfExePath, candidate);
                backupOldPath = candidate;
                return true;
            }
            catch
            {
                backupOldPath = null;
                return false;
            }
        }

        public static void RollbackStagedSelfBinary(string selfExePath, string backupOldPath)
        {
            try
            {
                if (!string.IsNullOrEmpty(backupOldPath) && File.Exists(backupOldPath) && !File.Exists(selfExePath))
                    File.Move(backupOldPath, selfExePath);
            }
            catch { }
        }

        public static void CleanupOldUpdateArtifacts(string appDirOverride = null, string updateDirOverride = null)
        {
            try
            {
                string appDir = appDirOverride;
                if (string.IsNullOrEmpty(appDir))
                {
                    string self = ResolveSelfExePath();
                    if (!string.IsNullOrEmpty(self)) appDir = Path.GetDirectoryName(self);
                }
                if (!string.IsNullOrEmpty(appDir) && Directory.Exists(appDir))
                {
                    string[] olds = Directory.GetFiles(appDir, "*.exe.old*");
                    for (int i = 0; i < olds.Length; i++)
                    {
                        try { File.Delete(olds[i]); } catch { }
                    }
                }
            }
            catch { }

            try
            {
                string uDir = string.IsNullOrEmpty(updateDirOverride) ? UpdateDirectory() : updateDirOverride;
                if (!string.IsNullOrEmpty(uDir) && Directory.Exists(uDir))
                {
                    string[] temps = Directory.GetFiles(uDir, "*.download");
                    for (int i = 0; i < temps.Length; i++)
                    {
                        try { File.Delete(temps[i]); } catch { }
                    }
                    string marker = Path.Combine(uDir, "Quota Desk Setup.tag");
                    if (File.Exists(marker))
                    {
                        string tag = File.ReadAllText(marker, Encoding.UTF8).Trim();
                        if (!IsNewerRelease(AppRelease.Version, tag))
                        {
                            try { File.Delete(Path.Combine(uDir, "Quota Desk Setup.exe")); } catch { }
                            try { File.Delete(marker); } catch { }
                        }
                    }
                    string legacySetup = Path.Combine(uDir, "UsageCheckerSetup.exe");
                    string legacyTag = Path.Combine(uDir, "UsageCheckerSetup.tag");
                    if (File.Exists(legacySetup)) { try { File.Delete(legacySetup); } catch { } }
                    if (File.Exists(legacyTag)) { try { File.Delete(legacyTag); } catch { } }
                }
            }
            catch { }
        }

        public static async Task<UpdateState> CheckForUpdatesAsync(bool force = false, string apiUrlOverride = null)
        {
            lock (StateLock)
            {
                if (_operationBusy) return _current.Clone();
                if (!force && (_current.Stage == UpdateStage.Downloading ||
                              _current.Stage == UpdateStage.Installing ||
                              _current.Stage == UpdateStage.ReadyToRestart))
                {
                    return _current.Clone();
                }
                if (_current.Stage == UpdateStage.ReadyToRestart)
                    return _current.Clone();
                _operationBusy = true;
            }

            try
            {
                var prev = GetCurrentState();
                PublishState(new UpdateState
                {
                    Stage = UpdateStage.Checking,
                    LatestVersion = prev.LatestVersion,
                    AssetUrl = prev.AssetUrl,
                    SetupPath = prev.SetupPath,
                    TargetExePath = prev.TargetExePath
                });

                string api = string.IsNullOrEmpty(apiUrlOverride)
                    ? ("https://api.github.com/repos/" + AppRelease.GitHubOwner + "/" + AppRelease.GitHubRepo + "/releases/latest")
                    : apiUrlOverride;

                string json;
                using (var cts = new CancellationTokenSource(TimeSpan.FromSeconds(15)))
                {
                    using (var resp = await Http.GetAsync(api, cts.Token).ConfigureAwait(false))
                    {
                        if (!resp.IsSuccessStatusCode)
                        {
                            var nextErr = force
                                ? new UpdateState { Stage = UpdateStage.Error, ErrorMessage = "Update check failed (HTTP " + (int)resp.StatusCode + ")." }
                                : new UpdateState();
                            PublishState(nextErr);
                            return nextErr;
                        }
                        json = await resp.Content.ReadAsStringAsync().ConfigureAwait(false);
                    }
                }

                string tag = ReadTagName(json);
                string url = PickSetupAssetUrl(json);
                if (!IsNewerRelease(AppRelease.Version, tag) || string.IsNullOrEmpty(url))
                {
                    var upToDate = new UpdateState { Stage = UpdateStage.Idle };
                    PublishState(upToDate);
                    return upToDate;
                }

                string ver = NormalizeVersionText(tag);
                var avail = new UpdateState
                {
                    Stage = UpdateStage.Available,
                    LatestVersion = ver,
                    AssetUrl = url,
                    DownloadPercent = -1
                };
                PublishState(avail);
                return avail;
            }
            catch (Exception ex)
            {
                var next = force
                    ? new UpdateState { Stage = UpdateStage.Error, ErrorMessage = ex.Message }
                    : new UpdateState { Stage = UpdateStage.Idle };
                PublishState(next);
                return next;
            }
            finally
            {
                lock (StateLock) { _operationBusy = false; }
            }
        }

        public static async Task<bool> DownloadFileWithProgressAsync(string url, string destPath, Action<int> onPercent)
        {
            string dir = Path.GetDirectoryName(destPath);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            string temp = destPath + ".download";

            try
            {
                using (var cts = new CancellationTokenSource(TimeSpan.FromMinutes(5)))
                using (var response = await Http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, cts.Token).ConfigureAwait(false))
                {
                    if (!response.IsSuccessStatusCode) return false;
                    long totalBytes = response.Content.Headers.ContentLength.HasValue
                        ? response.Content.Headers.ContentLength.Value
                        : -1;

                    long totalRead = 0;
                    int lastPct = -2;
                    long lastTick = Environment.TickCount;
                    byte[] buffer = new byte[81920];

                    using (var input = await response.Content.ReadAsStreamAsync().ConfigureAwait(false))
                    using (var output = new FileStream(temp, FileMode.Create, FileAccess.Write, FileShare.None, buffer.Length, true))
                    {
                        while (true)
                        {
                            int n = await input.ReadAsync(buffer, 0, buffer.Length, cts.Token).ConfigureAwait(false);
                            if (n <= 0) break;
                            await output.WriteAsync(buffer, 0, n, cts.Token).ConfigureAwait(false);
                            totalRead += n;

                            if (onPercent != null)
                            {
                                int pct = totalBytes > 0
                                    ? (int)Math.Max(0, Math.Min(100, (totalRead * 100L) / totalBytes))
                                    : -1;
                                long nowTick = Environment.TickCount;
                                if (pct != lastPct && (pct == 100 || pct < 0 || Math.Abs(pct - lastPct) >= 2 || unchecked(nowTick - lastTick) >= 150))
                                {
                                    lastPct = pct;
                                    lastTick = nowTick;
                                    try { onPercent(pct); } catch { }
                                }
                            }
                        }
                    }
                }

                if (File.Exists(destPath)) File.Delete(destPath);
                File.Move(temp, destPath);
                if (onPercent != null)
                {
                    try { onPercent(100); } catch { }
                }
                return true;
            }
            catch
            {
                try { if (File.Exists(temp)) File.Delete(temp); } catch { }
                throw;
            }
        }

        public static async Task<UpdateState> DownloadAndInstallAsync(
            string updateDirOverride = null,
            Func<string, string, Task<int>> installerRunnerOverride = null)
        {
            UpdateState snapshot;
            lock (StateLock)
            {
                if (_operationBusy) return _current.Clone();
                if (_current.Stage == UpdateStage.ReadyToRestart) return _current.Clone();
                _operationBusy = true;
                snapshot = _current.Clone();
            }

            string stagedSelf = null;
            string stagedBackup = null;

            try
            {
                if (string.IsNullOrEmpty(snapshot.AssetUrl) || string.IsNullOrEmpty(snapshot.LatestVersion))
                {
                    lock (StateLock) { _operationBusy = false; }
                    snapshot = await CheckForUpdatesAsync(true).ConfigureAwait(false);
                    if (snapshot.Stage != UpdateStage.Available) return snapshot;
                    lock (StateLock)
                    {
                        if (_operationBusy) return _current.Clone();
                        _operationBusy = true;
                    }
                }

                string ver = snapshot.LatestVersion;
                string url = snapshot.AssetUrl;
                string uDir = string.IsNullOrEmpty(updateDirOverride) ? UpdateDirectory() : updateDirOverride;
                Directory.CreateDirectory(uDir);
                string setupPath = Path.Combine(uDir, "Quota Desk Setup.exe");
                string markerPath = Path.Combine(uDir, "Quota Desk Setup.tag");

                if (!IsReadyFile(setupPath, markerPath, ver))
                {
                    PublishState(new UpdateState
                    {
                        Stage = UpdateStage.Downloading,
                        LatestVersion = ver,
                        AssetUrl = url,
                        DownloadPercent = 0,
                        SetupPath = setupPath
                    });

                    bool ok = await DownloadFileWithProgressAsync(url, setupPath, delegate (int pct)
                    {
                        PublishState(new UpdateState
                        {
                            Stage = UpdateStage.Downloading,
                            LatestVersion = ver,
                            AssetUrl = url,
                            DownloadPercent = pct,
                            SetupPath = setupPath
                        });
                    }).ConfigureAwait(false);

                    if (!ok || !File.Exists(setupPath))
                    {
                        var failDl = new UpdateState
                        {
                            Stage = UpdateStage.Error,
                            LatestVersion = ver,
                            AssetUrl = url,
                            ErrorMessage = "Failed to download the update package."
                        };
                        PublishState(failDl);
                        return failDl;
                    }

                    File.WriteAllText(markerPath, ver, Encoding.UTF8);
                }

                PublishState(new UpdateState
                {
                    Stage = UpdateStage.Installing,
                    LatestVersion = ver,
                    AssetUrl = url,
                    DownloadPercent = 100,
                    SetupPath = setupPath
                });

                string selfExe = ResolveSelfExePath();
                bool replaceInPlace;
                string installDir = ResolveInstallTarget(selfExe, out replaceInPlace);
                string targetExe = Path.Combine(installDir, "Quota Desk.exe");

                if (replaceInPlace && !string.IsNullOrEmpty(selfExe) && installerRunnerOverride == null)
                {
                    if (!StageSelfBinaryForInstall(selfExe, out stagedBackup))
                    {
                        var lockErr = new UpdateState
                        {
                            Stage = UpdateStage.Error,
                            LatestVersion = ver,
                            AssetUrl = url,
                            SetupPath = setupPath,
                            ErrorMessage = "Could not stage the running executable for background install."
                        };
                        PublishState(lockErr);
                        return lockErr;
                    }
                    stagedSelf = selfExe;
                    targetExe = selfExe;
                }

                int exitCode = installerRunnerOverride != null
                    ? await installerRunnerOverride(setupPath, installDir).ConfigureAwait(false)
                    : await RunSilentInstallerProcessAsync(setupPath, installDir).ConfigureAwait(false);

                if (exitCode != 0 || (installerRunnerOverride == null && !File.Exists(targetExe)))
                {
                    if (!string.IsNullOrEmpty(stagedSelf) && !string.IsNullOrEmpty(stagedBackup))
                        RollbackStagedSelfBinary(stagedSelf, stagedBackup);

                    var instErr = new UpdateState
                    {
                        Stage = UpdateStage.Error,
                        LatestVersion = ver,
                        AssetUrl = url,
                        SetupPath = setupPath,
                        ErrorMessage = exitCode != 0
                            ? ("Background install exited with code " + exitCode + ".")
                            : "Updated executable was not found after install."
                    };
                    PublishState(instErr);
                    return instErr;
                }

                var ready = new UpdateState
                {
                    Stage = UpdateStage.ReadyToRestart,
                    LatestVersion = ver,
                    AssetUrl = url,
                    DownloadPercent = 100,
                    SetupPath = setupPath,
                    TargetExePath = targetExe
                };
                PublishState(ready);
                return ready;
            }
            catch (Exception ex)
            {
                if (!string.IsNullOrEmpty(stagedSelf) && !string.IsNullOrEmpty(stagedBackup))
                    RollbackStagedSelfBinary(stagedSelf, stagedBackup);

                var err = new UpdateState
                {
                    Stage = UpdateStage.Error,
                    LatestVersion = snapshot != null ? snapshot.LatestVersion : null,
                    AssetUrl = snapshot != null ? snapshot.AssetUrl : null,
                    SetupPath = snapshot != null ? snapshot.SetupPath : null,
                    ErrorMessage = ex.Message
                };
                PublishState(err);
                return err;
            }
            finally
            {
                lock (StateLock) { _operationBusy = false; }
            }
        }

        private static Task<int> RunSilentInstallerProcessAsync(string setupPath, string installDir)
        {
            return Task.Run(delegate
            {
                string args = BuildBackgroundInstallArgs(installDir);
                Process proc = null;
                try
                {
                    proc = Process.Start(new ProcessStartInfo(setupPath, args)
                    {
                        UseShellExecute = false,
                        CreateNoWindow = true
                    });
                }
                catch
                {
                    proc = Process.Start(new ProcessStartInfo(setupPath, args)
                    {
                        UseShellExecute = true
                    });
                }

                if (proc == null) return -1;
                using (proc)
                {
                    if (!proc.WaitForExit(120000))
                    {
                        try { proc.Kill(); } catch { }
                        return -2;
                    }
                    return proc.ExitCode;
                }
            });
        }

        public static void RestartToUpdate(string targetExeOverride = null)
        {
            var st = GetCurrentState();
            string targetExe = !string.IsNullOrEmpty(targetExeOverride) ? targetExeOverride : st.TargetExePath;
            if (!string.IsNullOrEmpty(targetExe) && File.Exists(targetExe))
            {
                var before = BeforeRestartCallback;
                if (before != null)
                {
                    try { before(); } catch { }
                }
                Process.Start(new ProcessStartInfo(targetExe, BuildRestartArgs())
                {
                    UseShellExecute = true,
                    WorkingDirectory = Path.GetDirectoryName(targetExe)
                });
                return;
            }

            if (!string.IsNullOrEmpty(st.SetupPath) && File.Exists(st.SetupPath))
            {
                StartInstaller(st.SetupPath);
                return;
            }

            throw new FileNotFoundException("Updated Quota Desk executable could not be found.");
        }

        public static void StartInstaller(string setupPath)
        {
            if (string.IsNullOrWhiteSpace(setupPath) || !File.Exists(setupPath))
                throw new FileNotFoundException("The downloaded update could not be found.");
            Process.Start(new ProcessStartInfo(setupPath, BuildSilentUpdateArgs())
            {
                UseShellExecute = true
            });
        }

        private static string UpdateDirectory()
        {
            return Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "UsageChecker",
                "updates");
        }

        private static bool IsReadyFile(string dest, string marker, string tagOrVersion)
        {
            if (!File.Exists(dest) || !File.Exists(marker)) return false;
            if (new FileInfo(dest).Length < 65536) return false;
            string saved = NormalizeVersionText(File.ReadAllText(marker, Encoding.UTF8));
            return string.Equals(saved, NormalizeVersionText(tagOrVersion), StringComparison.OrdinalIgnoreCase);
        }
    }
}
