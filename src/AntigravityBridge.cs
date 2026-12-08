using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Win32.SafeHandles;

namespace CodexUsage
{
    public sealed class AntigravityManualInput
    {
        public string Label { get; set; }
        public string Email { get; set; }
        public string PlanType { get; set; }
        public string Color { get; set; }
        public string Note { get; set; }
        public int? GeminiShortRemaining { get; set; }
        public long? GeminiShortResetAt { get; set; }
        public int? GeminiWeeklyRemaining { get; set; }
        public long? GeminiWeeklyResetAt { get; set; }
        public int? PartnerShortRemaining { get; set; }
        public long? PartnerShortResetAt { get; set; }
        public int? PartnerWeeklyRemaining { get; set; }
        public long? PartnerWeeklyResetAt { get; set; }
        public double? AiCreditsRemaining { get; set; }
        public bool UseG1Credits { get; set; }
        public string UpdateSource { get; set; }
        public string RawPasteExcerpt { get; set; }
    }

    public sealed class LiveAntigravityFetchResult
    {
        public string Email { get; set; }
        public string PlanType { get; set; }
        public string CliVersion { get; set; }
        public AccountUsageSnapshot Snapshot { get; set; }
    }

    public static class AntigravityBridge
    {
        public const string GoogleAiPlansUrl = "https://one.google.com/about/google-ai-plans/";
        public const string AntigravityUsageDocsUrl = "https://antigravity.google/docs/cli/commands/usage";

        private static readonly Regex PercentWithKindRegex = new Regex(
            @"(\d{1,3})\s*%\s*(remaining|left|available|used|consumed)?",
            RegexOptions.IgnoreCase | RegexOptions.Compiled);

        private static readonly Regex CreditsRegex = new Regex(
            @"(?:ai\s*credits?|credits?)\s*[:\-]?\s*\$?\s*(\d+(?:\.\d+)?)",
            RegexOptions.IgnoreCase | RegexOptions.Compiled);

        public static ResolvedBinary FindAgyCliExecutable(string customPath)
        {
            string trimmed = customPath != null ? customPath.Trim() : "";
            if (!string.IsNullOrEmpty(trimmed) && File.Exists(trimmed))
            {
                string fn = Path.GetFileName(trimmed).ToLowerInvariant();
                if (fn.StartsWith("agy"))
                    return new ResolvedBinary { Command = trimmed, PrefixArgs = "", DisplayPath = trimmed };
            }

            string localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            string userProfile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            string[] candidates = new[]
            {
                Path.Combine(localAppData, "agy", "bin", "agy.exe"),
                Path.Combine(userProfile, ".local", "bin", "agy.exe")
            };

            foreach (var cand in candidates)
            {
                if (File.Exists(cand))
                    return new ResolvedBinary { Command = cand, PrefixArgs = "", DisplayPath = cand };
            }

            try
            {
                var psi = new ProcessStartInfo("where.exe", "agy")
                {
                    UseShellExecute = false,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    CreateNoWindow = true
                };
                using (var proc = Process.Start(psi))
                {
                    string stdout = proc.StandardOutput.ReadToEnd();
                    proc.WaitForExit(3000);
                    string[] lines = stdout.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries);
                    foreach (var rawLine in lines)
                    {
                        string line = rawLine.Trim();
                        if (line.ToLowerInvariant().EndsWith(".exe") && File.Exists(line))
                            return new ResolvedBinary { Command = line, PrefixArgs = "", DisplayPath = line };
                    }
                }
            }
            catch { }

            return null;
        }

        public static ResolvedBinary FindAntigravityDesktopExecutable(string customPath)
        {
            string trimmed = customPath != null ? customPath.Trim() : "";
            if (!string.IsNullOrEmpty(trimmed) && File.Exists(trimmed))
            {
                string fn = Path.GetFileName(trimmed).ToLowerInvariant();
                if (!fn.StartsWith("agy"))
                    return new ResolvedBinary { Command = trimmed, PrefixArgs = "", DisplayPath = trimmed };
            }

            string localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            string[] candidates = new[]
            {
                Path.Combine(localAppData, "Programs", "antigravity", "Antigravity.exe"),
                Path.Combine(localAppData, "Programs", "Antigravity", "Antigravity.exe")
            };

            foreach (var cand in candidates)
            {
                if (File.Exists(cand))
                    return new ResolvedBinary { Command = cand, PrefixArgs = "", DisplayPath = cand };
            }

            return null;
        }

        public static ResolvedBinary FindAntigravityExecutable(string customPath)
        {
            return FindAntigravityDesktopExecutable(customPath) ?? FindAgyCliExecutable(customPath);
        }

        public static CodexBinaryInfo InspectAntigravityBinary(string customPath)
        {
            var cli = FindAgyCliExecutable(customPath);
            if (cli != null)
            {
                string ver = "agy CLI";
                try
                {
                    var psi = new ProcessStartInfo(cli.Command, "--version")
                    {
                        UseShellExecute = false,
                        RedirectStandardOutput = true,
                        RedirectStandardError = true,
                        CreateNoWindow = true
                    };
                    using (var proc = Process.Start(psi))
                    {
                        string stdout = proc.StandardOutput.ReadToEnd().Trim();
                        proc.WaitForExit(5000);
                        if (!string.IsNullOrEmpty(stdout))
                            ver = stdout.ToLowerInvariant().StartsWith("agy") ? stdout : ("agy " + stdout);
                    }
                }
                catch { }

                return new CodexBinaryInfo
                {
                    found = true,
                    path = cli.DisplayPath,
                    version = ver,
                    error = null
                };
            }

            var desktop = FindAntigravityDesktopExecutable(customPath);
            if (desktop != null)
            {
                return new CodexBinaryInfo
                {
                    found = false,
                    path = desktop.DisplayPath,
                    version = "Desktop only (install agy CLI for live sync)",
                    error = "Antigravity CLI (agy.exe) was not found. Install via PowerShell: irm https://antigravity.google/cli/install.ps1 | iex"
                };
            }

            return new CodexBinaryInfo
            {
                found = false,
                error = "Antigravity CLI (agy.exe) was not found. Install via PowerShell: irm https://antigravity.google/cli/install.ps1 | iex"
            };
        }

        public static void LaunchAntigravity(string customPath)
        {
            var resolved = FindAntigravityDesktopExecutable(customPath) ?? FindAgyCliExecutable(customPath);
            if (resolved == null)
                throw new InvalidOperationException("Antigravity was not found. Configure its path in Settings or install Antigravity.");

            bool isCli = Path.GetFileName(resolved.DisplayPath).ToLowerInvariant().StartsWith("agy");
            if (isCli)
            {
                Process.Start(new ProcessStartInfo("cmd.exe", "/k \"" + resolved.DisplayPath + "\"")
                {
                    UseShellExecute = true
                });
            }
            else
            {
                Process.Start(new ProcessStartInfo(resolved.Command) { UseShellExecute = true });
            }
        }

        public static bool IsLiveUpdateSource(string updateSource)
        {
            return string.Equals(updateSource, "agy_usage_json", StringComparison.OrdinalIgnoreCase) ||
                   string.Equals(updateSource, "agy_statusline_live", StringComparison.OrdinalIgnoreCase);
        }

        public static string NormalizeAntigravityPlanType(string raw)
        {
            if (string.IsNullOrWhiteSpace(raw)) return "unknown";
            string low = raw.Trim().ToLowerInvariant();
            if (low.Contains("ultra")) return "ai_ultra";
            if (low.Contains("pro") && low.Contains("trial")) return "ai_pro_trial";
            if (low.Contains("pro")) return "ai_pro";
            if (low.Contains("plus")) return "ai_plus";
            if (low.Contains("enterprise")) return "enterprise";
            if (low.Contains("free")) return "free";
            return low.Replace(' ', '_');
        }

        public static LiveAntigravityFetchResult ParseStatusLineJson(string json, long nowMs)
        {
            if (string.IsNullOrWhiteSpace(json))
                throw new InvalidOperationException("Antigravity statusLine produced an empty payload.");

            string trimmed = json.Trim().TrimStart('\uFEFF');
            var root = JsonUtil.DeserializeDict(trimmed);
            if (root == null)
                throw new InvalidOperationException("Invalid Antigravity statusLine JSON payload.");

            string email = JsonUtil.GetString(root, "email");
            string planTierRaw = JsonUtil.GetString(root, "plan_tier");
            string planType = NormalizeAntigravityPlanType(planTierRaw);
            string cliVer = JsonUtil.GetString(root, "version");
            long nowSec = nowMs / 1000;

            var quotaDict = JsonUtil.GetDict(root, "quota");
            if (quotaDict == null || quotaDict.Count == 0)
                throw new InvalidOperationException("Antigravity statusLine payload did not include quota buckets yet.");

            var entries = new List<KeyValuePair<string, Dictionary<string, object>>>();
            foreach (var kv in quotaDict)
            {
                var entry = kv.Value as Dictionary<string, object>;
                if (entry != null) entries.Add(new KeyValuePair<string, Dictionary<string, object>>(kv.Key, entry));
            }
            return BuildLiveResultFromBuckets(entries, email, planType, cliVer, "agy_statusline_live", nowMs);
        }

        public static LiveAntigravityFetchResult ParseUsageCommandJson(string json, long nowMs)
        {
            if (string.IsNullOrWhiteSpace(json))
                throw new InvalidOperationException("Antigravity usage command returned an empty response.");

            string trimmed = json.Trim().TrimStart('\uFEFF');
            var root = JsonUtil.DeserializeDict(trimmed);
            if (root == null)
                throw new InvalidOperationException("Invalid Antigravity usage JSON response.");

            string status = JsonUtil.GetString(root, "status");
            if (!string.IsNullOrEmpty(status) && !string.Equals(status, "SUCCESS", StringComparison.OrdinalIgnoreCase))
            {
                string errMsg = JsonUtil.GetString(root, "response") ?? JsonUtil.GetString(root, "error") ?? ("status=" + status);
                throw new InvalidOperationException("Antigravity usage failed: " + errMsg);
            }

            var cmd = JsonUtil.GetDict(root, "command");
            var data = JsonUtil.GetDict(cmd, "data") ?? JsonUtil.GetDict(root, "data");
            object groupsObj = null;
            if (data == null || !data.TryGetValue("groups", out groupsObj) || !(groupsObj is System.Collections.IEnumerable) || groupsObj is string)
                throw new InvalidOperationException("Antigravity usage JSON did not contain quota groups.");

            var entries = new List<KeyValuePair<string, Dictionary<string, object>>>();
            foreach (var grpObj in (System.Collections.IEnumerable)groupsObj)
            {
                var grp = grpObj as Dictionary<string, object>;
                if (grp == null) continue;
                object bucketsObj;
                if (!grp.TryGetValue("buckets", out bucketsObj) || !(bucketsObj is System.Collections.IEnumerable) || bucketsObj is string)
                    continue;
                foreach (var bObj in (System.Collections.IEnumerable)bucketsObj)
                {
                    var bucket = bObj as Dictionary<string, object>;
                    if (bucket == null) continue;
                    string id = JsonUtil.GetString(bucket, "id");
                    if (string.IsNullOrWhiteSpace(id)) id = JsonUtil.GetString(bucket, "name") ?? "quota";
                    entries.Add(new KeyValuePair<string, Dictionary<string, object>>(id, bucket));
                }
            }

            if (entries.Count == 0)
                throw new InvalidOperationException("Antigravity usage JSON contained no quota buckets.");

            return BuildLiveResultFromBuckets(
                entries,
                JsonUtil.GetString(root, "email"),
                NormalizeAntigravityPlanType(JsonUtil.GetString(root, "plan_tier")),
                JsonUtil.GetString(root, "version"),
                "agy_usage_json",
                nowMs);
        }

        private static LiveAntigravityFetchResult BuildLiveResultFromBuckets(
            IEnumerable<KeyValuePair<string, Dictionary<string, object>>> entries,
            string email,
            string planType,
            string cliVer,
            string updateSource,
            long nowMs)
        {
            long nowSec = nowMs / 1000;
            RateLimitWindow gShort = null;
            RateLimitWindow gWeekly = null;
            RateLimitWindow pShort = null;
            RateLimitWindow pWeekly = null;
            double? aiCredits = null;
            var extraById = new Dictionary<string, RateLimitSnapshot>();

            foreach (var kv in entries)
            {
                var entry = kv.Value;
                if (entry == null) continue;
                if (JsonUtil.GetBool(entry, "disabled")) continue;

                string keyLow = (kv.Key ?? "").ToLowerInvariant();
                string windowKind = (JsonUtil.GetString(entry, "window") ?? "").ToLowerInvariant();

                double? remAmt = TryReadDouble(entry, "remaining_amount");
                double? remFrac = TryReadDouble(entry, "remaining_fraction");

                if (remAmt.HasValue && !remFrac.HasValue)
                {
                    if (keyLow.Contains("credit") || !aiCredits.HasValue)
                        aiCredits = remAmt.Value;
                    continue;
                }

                if (!remFrac.HasValue) continue;

                double frac = Math.Max(0.0, Math.Min(1.0, remFrac.Value));
                int remainingPct = Scoring.ClampPercent(frac * 100.0);
                int usedPct = Scoring.ClampPercent(100 - remainingPct);

                long? resetAtSec = ParseQuotaResetSec(entry, nowSec);
                if (usedPct <= 0 && (!resetAtSec.HasValue || resetAtSec.Value <= nowSec))
                {
                    resetAtSec = null;
                }

                bool isWeekly = windowKind == "weekly" || keyLow.Contains("week") || keyLow.Contains("7d");
                bool isShort = windowKind == "5h" || keyLow.Contains("5h") || keyLow.Contains("hour") || keyLow.Contains("short");
                long durMins = isWeekly ? 10080 : (isShort ? 300 : 10080);

                var win = new RateLimitWindow
                {
                    usedPercent = usedPct,
                    windowDurationMins = durMins,
                    resetsAt = resetAtSec
                };

                if (keyLow.Contains("gemini"))
                {
                    if (isWeekly) gWeekly = win;
                    else gShort = win;
                }
                else if (keyLow.Contains("3p") || keyLow.Contains("partner") || keyLow.Contains("claude") || keyLow.Contains("gpt"))
                {
                    if (isWeekly) pWeekly = win;
                    else pShort = win;
                }
                else
                {
                    extraById[kv.Key] = new RateLimitSnapshot
                    {
                        limitId = kv.Key,
                        limitName = kv.Key,
                        primary = isWeekly ? null : win,
                        secondary = isWeekly ? win : null,
                        planType = planType
                    };
                }
            }

            CreditsSnapshot credits = null;
            if (aiCredits.HasValue && aiCredits.Value > 0)
            {
                credits = new CreditsSnapshot
                {
                    hasCredits = true,
                    unlimited = false,
                    balance = aiCredits.Value.ToString("0.##", CultureInfo.InvariantCulture)
                };
            }

            var geminiRl = new RateLimitSnapshot
            {
                limitId = "gemini",
                limitName = "Gemini Models",
                primary = gShort,
                secondary = gWeekly,
                credits = credits,
                planType = planType
            };

            var byId = new Dictionary<string, RateLimitSnapshot>();
            byId["gemini"] = geminiRl;
            if (pShort != null || pWeekly != null)
            {
                byId["partner"] = new RateLimitSnapshot
                {
                    limitId = "partner",
                    limitName = "Partner Models (Claude / GPT)",
                    primary = pShort,
                    secondary = pWeekly,
                    planType = planType
                };
            }
            foreach (var kv in extraById)
            {
                if (!byId.ContainsKey(kv.Key)) byId[kv.Key] = kv.Value;
            }

            var snap = new AccountUsageSnapshot
            {
                fetchedAt = nowMs,
                rateLimits = geminiRl,
                rateLimitsByLimitId = byId,
                antigravityUsage = new AntigravityUsageSnapshot
                {
                    aiCreditsRemaining = aiCredits,
                    updateSource = updateSource
                }
            };

            return new LiveAntigravityFetchResult
            {
                Email = email,
                PlanType = planType,
                CliVersion = cliVer,
                Snapshot = snap
            };
        }

        private static long? ParseQuotaResetSec(Dictionary<string, object> entry, long nowSec)
        {
            string resetTimeStr = JsonUtil.GetString(entry, "reset_time");
            long? parsedTs = GrokBridge.TryParseTimestampSec(resetTimeStr);
            if (parsedTs.HasValue && parsedTs.Value > 1000000000L)
                return parsedTs.Value;

            long? resetIn = JsonUtil.GetNullableLong(entry, "reset_in_seconds");
            if (resetIn.HasValue && resetIn.Value > 0)
                return nowSec + resetIn.Value;

            return null;
        }

        private static double? TryReadDouble(Dictionary<string, object> dict, string key)
        {
            if (dict == null) return null;
            object val;
            if (!dict.TryGetValue(key, out val) || val == null) return null;
            try { return Convert.ToDouble(val, CultureInfo.InvariantCulture); }
            catch { return null; }
        }

        private static bool TryFetchUsageSubcommand(ResolvedBinary agy, int timeoutMs, out LiveAntigravityFetchResult result, out string failureReason)
        {
            result = null;
            failureReason = null;
            try
            {
                var psi = new ProcessStartInfo(agy.Command, "usage --json")
                {
                    UseShellExecute = false,
                    RedirectStandardInput = true,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    CreateNoWindow = true,
                    StandardOutputEncoding = Encoding.UTF8,
                    StandardErrorEncoding = Encoding.UTF8
                };
                using (var proc = Process.Start(psi))
                {
                    if (proc == null) return false;
                    try { proc.StandardInput.Close(); } catch { }
                    var stdoutTask = proc.StandardOutput.ReadToEndAsync();
                    var stderrTask = proc.StandardError.ReadToEndAsync();
                    int waitMs = Math.Max(timeoutMs, 20000);
                    if (!proc.WaitForExit(waitMs))
                    {
                        try { proc.Kill(); } catch { }
                        failureReason = "Timed out waiting for 'agy usage --json'.";
                        return false;
                    }
                    string stdout = stdoutTask.GetAwaiter().GetResult();
                    string stderr = stderrTask.GetAwaiter().GetResult();
                    if (proc.ExitCode == 0 && !string.IsNullOrWhiteSpace(stdout))
                    {
                        result = ParseUsageCommandJson(stdout, JsonUtil.UnixNowMs());
                        return true;
                    }
                    string combined = (stderr + "\n" + stdout).Trim();
                    string low = combined.ToLowerInvariant();
                    if (low.Contains("unknown command") || low.Contains("unexpected argument") || low.Contains("unknown flag"))
                        return false;
                    failureReason = combined;
                }
            }
            catch (Exception ex)
            {
                failureReason = ex.Message;
            }
            return false;
        }

        public static Task<LiveAntigravityFetchResult> FetchAntigravityLiveAsync(string customPath, string tempBaseDir = null, int timeoutMs = 20000)
        {
            return Task.Run(delegate
            {
                var agy = FindAgyCliExecutable(customPath);
                if (agy == null)
                    throw new InvalidOperationException("Antigravity CLI (agy.exe) was not found. Install via PowerShell: irm https://antigravity.google/cli/install.ps1 | iex");

                LiveAntigravityFetchResult directResult;
                string usageErr;
                if (TryFetchUsageSubcommand(agy, timeoutMs, out directResult, out usageErr))
                    return directResult;

                string root = string.IsNullOrEmpty(tempBaseDir) ? Path.GetTempPath() : tempBaseDir;
                string workDir = Path.Combine(root, "agysl_" + Guid.NewGuid().ToString("N").Substring(0, 10));
                Directory.CreateDirectory(workDir);

                try
                {
                    string outJsonPath = Path.Combine(workDir, "statusline.json");
                    string capCmdPath = Path.Combine(workDir, "cap.cmd");
                    string settingsPath = Path.Combine(workDir, "settings.json");

                    string selfExe = null;
                    try { selfExe = Assembly.GetEntryAssembly() != null ? Assembly.GetEntryAssembly().Location : null; } catch { }
                    string selfName = !string.IsNullOrEmpty(selfExe) ? Path.GetFileName(selfExe) : "";
                    if (string.IsNullOrEmpty(selfExe) || !File.Exists(selfExe) ||
                        (!selfName.Equals("Quota Desk.exe", StringComparison.OrdinalIgnoreCase) &&
                         !selfName.Equals("Usage Checker.exe", StringComparison.OrdinalIgnoreCase) &&
                         !selfName.Equals("Usage-Checker.exe", StringComparison.OrdinalIgnoreCase)))
                    {
                        selfExe = null;
                    }

                    string capScript;
                    if (!string.IsNullOrEmpty(selfExe))
                    {
                        capScript = "@echo off\r\n\"" + selfExe + "\" --capture-stdin \"" + outJsonPath + "\"\r\n";
                    }
                    else
                    {
                        capScript = "@echo off\r\npowershell -NoProfile -Command \"$d=[Console]::In.ReadToEnd(); if($d){[IO.File]::WriteAllText('"
                            + outJsonPath.Replace("'", "''")
                            + "',$d,[Text.UTF8Encoding]::new($false))}; Write-Output ok\"\r\n";
                    }
                    File.WriteAllText(capCmdPath, capScript, Encoding.ASCII);

                    var statusLineObj = new Dictionary<string, object>();
                    statusLineObj["type"] = "command";
                    statusLineObj["command"] = capCmdPath;
                    statusLineObj["enabled"] = true;

                    var settingsObj = new Dictionary<string, object>();
                    settingsObj["statusLine"] = statusLineObj;
                    settingsObj["colorScheme"] = "dark";
                    settingsObj["altScreenMode"] = "never";
                    settingsObj["showTips"] = false;
                    settingsObj["showFeedbackSurvey"] = false;
                    File.WriteAllText(settingsPath, JsonUtil.Serialize(settingsObj), new UTF8Encoding(false));

                    string cmdLine = string.Format("\"{0}\" --settings \"{1}\"", agy.Command, settingsPath);
                    var capture = RunConPtyUntilQuota(cmdLine, workDir, outJsonPath, timeoutMs);

                    if (string.IsNullOrWhiteSpace(capture.Json))
                    {
                        if (capture.ExitedEarly)
                        {
                            string hint = string.IsNullOrWhiteSpace(capture.OutputTail)
                                ? "Make sure you are signed in to Antigravity (run 'agy' once to sign in)."
                                : ("Output: " + capture.OutputTail);
                            throw new InvalidOperationException("Antigravity CLI exited before reporting live quota. " + hint);
                        }
                        throw new TimeoutException("Timed out waiting for Antigravity CLI to emit live quota via statusLine. Ensure you are signed in to Antigravity.");
                    }

                    return ParseStatusLineJson(capture.Json, JsonUtil.UnixNowMs());
                }
                finally
                {
                    NativeDpapiVault.ShredAndRemoveDirectory(workDir);
                }
            });
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct COORD { public short X; public short Y; }

        [StructLayout(LayoutKind.Sequential)]
        private struct SECURITY_ATTRIBUTES { public int nLength; public IntPtr lpSecurityDescriptor; public bool bInheritHandle; }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct STARTUPINFO
        {
            public int cb;
            public string lpReserved; public string lpDesktop; public string lpTitle;
            public int dwX; public int dwY; public int dwXSize; public int dwYSize;
            public int dwXCountChars; public int dwYCountChars; public int dwFillAttribute;
            public int dwFlags; public short wShowWindow; public short cbReserved2;
            public IntPtr lpReserved2; public IntPtr hStdInput; public IntPtr hStdOutput; public IntPtr hStdError;
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct STARTUPINFOEX
        {
            public STARTUPINFO StartupInfo;
            public IntPtr lpAttributeList;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct PROCESS_INFORMATION
        {
            public IntPtr hProcess; public IntPtr hThread; public int dwProcessId; public int dwThreadId;
        }

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool CreatePipe(out SafeFileHandle hReadPipe, out SafeFileHandle hWritePipe, ref SECURITY_ATTRIBUTES lpPipeAttributes, int nSize);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern int CreatePseudoConsole(COORD size, SafeFileHandle hInput, SafeFileHandle hOutput, uint dwFlags, out IntPtr phPC);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern void ClosePseudoConsole(IntPtr hPC);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool InitializeProcThreadAttributeList(IntPtr lpAttributeList, int dwAttributeCount, int dwFlags, ref IntPtr lpSize);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool UpdateProcThreadAttribute(IntPtr lpAttributeList, uint dwFlags, IntPtr Attribute, IntPtr lpValue, IntPtr cbSize, IntPtr lpPreviousValue, IntPtr lpReturnSize);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern void DeleteProcThreadAttributeList(IntPtr lpAttributeList);

        [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        private static extern bool CreateProcessW(
            string lpApplicationName, string lpCommandLine, IntPtr lpProcessAttributes, IntPtr lpThreadAttributes,
            bool bInheritHandles, uint dwCreationFlags, IntPtr lpEnvironment, string lpCurrentDirectory,
            ref STARTUPINFOEX lpStartupInfo, out PROCESS_INFORMATION lpProcessInformation);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool TerminateProcess(IntPtr hProcess, uint uExitCode);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern uint WaitForSingleObject(IntPtr hHandle, uint dwMilliseconds);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool CloseHandle(IntPtr hObject);

        private sealed class ConPtyCaptureResult
        {
            public string Json;
            public bool ExitedEarly;
            public string OutputTail;
        }

        private static readonly Regex ConPtyAnsiRegex = new Regex(@"\x1B(?:\[[0-?]*[ -/]*[@-~]|\][^\x07\x1B]*(?:\x07|\x1B\\))", RegexOptions.Compiled);

        private static ConPtyCaptureResult RunConPtyUntilQuota(string cmdLine, string workDir, string outJsonPath, int timeoutMs)
        {
            var sa = new SECURITY_ATTRIBUTES { nLength = Marshal.SizeOf(typeof(SECURITY_ATTRIBUTES)), bInheritHandle = false };
            SafeFileHandle inRead, inWrite, outRead, outWrite;
            if (!CreatePipe(out inRead, out inWrite, ref sa, 0))
                throw new InvalidOperationException("Failed to create ConPTY input pipe.");
            if (!CreatePipe(out outRead, out outWrite, ref sa, 0))
            {
                inRead.Dispose(); inWrite.Dispose();
                throw new InvalidOperationException("Failed to create ConPTY output pipe.");
            }

            IntPtr hPC = IntPtr.Zero;
            IntPtr attrList = IntPtr.Zero;
            PROCESS_INFORMATION pi = new PROCESS_INFORMATION();
            bool started = false;
            FileStream inStream = null;
            Thread drainThread = null;
            var outputBuf = new StringBuilder();
            object outLock = new object();

            try
            {
                int hr = CreatePseudoConsole(new COORD { X = 120, Y = 36 }, inRead, outWrite, 0, out hPC);
                if (hr != 0)
                    throw new InvalidOperationException("Windows ConPTY unavailable (HRESULT 0x" + hr.ToString("X8") + ").");

                inRead.Dispose();
                outWrite.Dispose();

                IntPtr lpSize = IntPtr.Zero;
                InitializeProcThreadAttributeList(IntPtr.Zero, 1, 0, ref lpSize);
                attrList = Marshal.AllocHGlobal(lpSize);
                if (!InitializeProcThreadAttributeList(attrList, 1, 0, ref lpSize))
                    throw new InvalidOperationException("Failed to initialize ConPTY attribute list.");

                const int PROC_THREAD_ATTRIBUTE_PSEUDOCONSOLE = 0x00020016;
                if (!UpdateProcThreadAttribute(attrList, 0, (IntPtr)PROC_THREAD_ATTRIBUTE_PSEUDOCONSOLE, hPC, (IntPtr)IntPtr.Size, IntPtr.Zero, IntPtr.Zero))
                    throw new InvalidOperationException("Failed to attach ConPTY handle.");

                var si = new STARTUPINFOEX();
                si.StartupInfo.cb = Marshal.SizeOf(typeof(STARTUPINFOEX));
                si.StartupInfo.dwFlags = 0x00000100;
                si.StartupInfo.hStdInput = IntPtr.Zero;
                si.StartupInfo.hStdOutput = IntPtr.Zero;
                si.StartupInfo.hStdError = IntPtr.Zero;
                si.lpAttributeList = attrList;

                const uint EXTENDED_STARTUPINFO_PRESENT = 0x00080000;
                started = CreateProcessW(null, cmdLine, IntPtr.Zero, IntPtr.Zero, false, EXTENDED_STARTUPINFO_PRESENT, IntPtr.Zero, workDir, ref si, out pi);
                if (!started)
                    throw new InvalidOperationException("Failed to start agy.exe in ConPTY (Win32 error " + Marshal.GetLastWin32Error() + ").");

                inStream = new FileStream(inWrite, FileAccess.Write);
                var localInStream = inStream;
                drainThread = new Thread((ThreadStart)delegate
                {
                    try
                    {
                        using (var fs = new FileStream(outRead, FileAccess.Read))
                        {
                            byte[] buf = new byte[4096];
                            int n;
                            while ((n = fs.Read(buf, 0, buf.Length)) > 0)
                            {
                                string chunk = Encoding.UTF8.GetString(buf, 0, n);
                                if (chunk.Contains("\x1b[6n"))
                                {
                                    try
                                    {
                                        byte[] reply = Encoding.ASCII.GetBytes("\x1b[1;1R");
                                        localInStream.Write(reply, 0, reply.Length);
                                        localInStream.Flush();
                                    }
                                    catch { }
                                }
                                lock (outLock)
                                {
                                    if (outputBuf.Length < 4000) outputBuf.Append(chunk);
                                }
                            }
                        }
                    }
                    catch { }
                });
                drainThread.IsBackground = true;
                drainThread.Start();

                string best = null;
                bool exitedEarly = false;
                var sw = Stopwatch.StartNew();
                while (sw.ElapsedMilliseconds < timeoutMs)
                {
                    if (File.Exists(outJsonPath))
                    {
                        try
                        {
                            string txt = File.ReadAllText(outJsonPath, Encoding.UTF8);
                            if (!string.IsNullOrWhiteSpace(txt))
                            {
                                best = txt;
                                if (txt.Contains("\"quota\"") && (txt.Contains("remaining_fraction") || txt.Contains("remaining_amount")))
                                {
                                    Thread.Sleep(450);
                                    try { best = File.ReadAllText(outJsonPath, Encoding.UTF8); } catch { }
                                    break;
                                }
                            }
                        }
                        catch { }
                    }
                    if (WaitForSingleObject(pi.hProcess, 150) == 0)
                    {
                        exitedEarly = true;
                        break;
                    }
                }

                string cleanTail = "";
                if (string.IsNullOrWhiteSpace(best))
                {
                    string rawOut;
                    lock (outLock) { rawOut = outputBuf.ToString(); }
                    cleanTail = ExtractReadableConPtyTail(rawOut);
                }

                return new ConPtyCaptureResult
                {
                    Json = best,
                    ExitedEarly = exitedEarly,
                    OutputTail = cleanTail
                };
            }
            finally
            {
                if (started)
                {
                    try { TerminateProcess(pi.hProcess, 0); } catch { }
                    try { WaitForSingleObject(pi.hProcess, 800); } catch { }
                    try { CloseHandle(pi.hThread); } catch { }
                    try { CloseHandle(pi.hProcess); } catch { }
                }
                if (attrList != IntPtr.Zero)
                {
                    try { DeleteProcThreadAttributeList(attrList); } catch { }
                    Marshal.FreeHGlobal(attrList);
                }
                if (hPC != IntPtr.Zero)
                {
                    try { ClosePseudoConsole(hPC); } catch { }
                }
                if (drainThread != null)
                {
                    try { drainThread.Join(300); } catch { }
                }
                try { if (inStream != null) inStream.Dispose(); } catch { }
                try { inRead.Dispose(); } catch { }
                try { outWrite.Dispose(); } catch { }
                try { inWrite.Dispose(); } catch { }
                try { outRead.Dispose(); } catch { }
            }
        }

        private static string ExtractReadableConPtyTail(string raw)
        {
            if (string.IsNullOrWhiteSpace(raw)) return "";
            string stripped = ConPtyAnsiRegex.Replace(raw, " ");
            stripped = Regex.Replace(stripped, @"[\x00-\x08\x0B\x0C\x0E-\x1F]+", " ");
            string[] lines = stripped.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries);
            var kept = new List<string>();
            for (int i = lines.Length - 1; i >= 0 && kept.Count < 3; i--)
            {
                string ln = Regex.Replace(lines[i], @"\s+", " ").Trim();
                if (ln.Length >= 4) kept.Insert(0, ln);
            }
            string joined = string.Join(" | ", kept);
            return joined.Length > 220 ? joined.Substring(0, 220) : joined;
        }

        public static long? ParseRelativeDurationToResetSec(string text, long nowSec)
        {
            if (string.IsNullOrWhiteSpace(text)) return null;
            string s = text.Trim();

            var anchor = Regex.Match(s, @"(?:resets?|refresh(?:es)?)\s*(?:in\s*)?(.+)$", RegexOptions.IgnoreCase);
            if (anchor.Success)
            {
                s = anchor.Groups[1].Value.Trim().TrimEnd(')', ']');
            }
            else
            {
                var inAnchor = Regex.Match(s, @"\bin\s+(.+)$", RegexOptions.IgnoreCase);
                if (inAnchor.Success)
                {
                    s = inAnchor.Groups[1].Value.Trim().TrimEnd(')', ']');
                }
                else
                {
                    s = Regex.Replace(s, @"^\s*(?:5\s*-?\s*h(?:ours?)?|7\s*-?\s*d(?:ays?)?|weekly)\b\s*[:\-]?\s*", "", RegexOptions.IgnoreCase);
                }
            }

            DateTime dt;
            if ((s.Contains("-") || s.Contains("/") || s.Contains(":")) &&
                DateTime.TryParse(s, CultureInfo.CurrentCulture, DateTimeStyles.AssumeLocal, out dt))
            {
                long sec = (long)(dt.ToUniversalTime() - new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc)).TotalSeconds;
                if (sec > nowSec) return sec;
            }

            int days = 0, hours = 0, mins = 0;
            bool matchedAny = false;
            var dMatch = Regex.Match(s, @"(\d+)\s*d(?:ays?)?\b", RegexOptions.IgnoreCase);
            if (dMatch.Success) { int.TryParse(dMatch.Groups[1].Value, out days); matchedAny = true; }
            var hMatch = Regex.Match(s, @"(\d+)\s*h(?:ours?|rs?)?\b", RegexOptions.IgnoreCase);
            if (hMatch.Success) { int.TryParse(hMatch.Groups[1].Value, out hours); matchedAny = true; }
            var mMatch = Regex.Match(s, @"(\d+)\s*m(?:ins?|inutes?)?\b", RegexOptions.IgnoreCase);
            if (mMatch.Success) { int.TryParse(mMatch.Groups[1].Value, out mins); matchedAny = true; }

            if (!matchedAny) return null;
            long totalSec = (days * 86400L) + (hours * 3600L) + (mins * 60L);
            if (totalSec <= 0) return null;
            return nowSec + totalSec;
        }

        public static string FormatResetOffsetShort(long? resetsAtSec, long nowSec)
        {
            if (!resetsAtSec.HasValue || resetsAtSec.Value <= nowSec) return "";
            long diff = resetsAtSec.Value - nowSec;
            long days = diff / 86400;
            long hours = (diff % 86400) / 3600;
            long mins = (diff % 3600) / 60;
            var parts = new List<string>();
            if (days > 0) parts.Add(days + "d");
            if (hours > 0) parts.Add(hours + "h");
            if (mins > 0 && days == 0) parts.Add(mins + "m");
            return string.Join(" ", parts);
        }

        public static AntigravityManualInput ParseUsagePaste(string pastedText, long nowSec)
        {
            var result = new AntigravityManualInput
            {
                UpdateSource = "pasted_usage",
                RawPasteExcerpt = pastedText != null && pastedText.Length > 400 ? pastedText.Substring(0, 400) : (pastedText ?? "")
            };
            if (string.IsNullOrWhiteSpace(pastedText)) return result;

            string lowerAll = pastedText.ToLowerInvariant();
            if (lowerAll.Contains("ultra")) result.PlanType = "ai_ultra";
            else if (lowerAll.Contains("pro trial") || lowerAll.Contains("trial")) result.PlanType = "ai_pro_trial";
            else if (lowerAll.Contains("ai pro") || lowerAll.Contains("google ai pro")) result.PlanType = "ai_pro";
            else if (lowerAll.Contains("ai plus") || lowerAll.Contains("google ai plus")) result.PlanType = "ai_plus";
            else if (lowerAll.Contains("enterprise")) result.PlanType = "enterprise";
            else if (lowerAll.Contains("free")) result.PlanType = "free";

            var credMatch = CreditsRegex.Match(pastedText);
            if (credMatch.Success)
            {
                double cred;
                if (double.TryParse(credMatch.Groups[1].Value, NumberStyles.Any, CultureInfo.InvariantCulture, out cred))
                    result.AiCreditsRemaining = cred;
            }

            string currentGroup = "gemini";
            string[] lines = pastedText.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries);
            foreach (var rawLine in lines)
            {
                string line = rawLine.Trim();
                if (string.IsNullOrEmpty(line)) continue;
                string low = line.ToLowerInvariant();

                if (low.Contains("claude") || low.Contains("gpt") || low.Contains("partner") || low.Contains("third-party") || low.Contains("third party"))
                    currentGroup = "partner";
                else if (low.Contains("gemini") || low.Contains("neon") || low.Contains("hydrogen") || low.Contains("carbon") || low.Contains("flash"))
                    currentGroup = "gemini";

                var pm = PercentWithKindRegex.Match(line);
                if (!pm.Success) continue;

                int rawPct;
                if (!int.TryParse(pm.Groups[1].Value, out rawPct)) continue;
                rawPct = Scoring.ClampPercent(rawPct);

                string kind = pm.Groups[2].Success ? pm.Groups[2].Value.ToLowerInvariant() : "";
                bool isUsed = kind == "used" || kind == "consumed" || (string.IsNullOrEmpty(kind) && low.Contains("used"));
                int remainingPct = isUsed ? Scoring.ClampPercent(100 - rawPct) : rawPct;

                long? resetAt = ParseRelativeDurationToResetSec(line, nowSec);
                bool isWeekly = low.Contains("week") || low.Contains("7d") || low.Contains("7-day") ||
                                (resetAt.HasValue && (resetAt.Value - nowSec) > 86400);
                bool isShort = low.Contains("5h") || low.Contains("5-hour") || low.Contains("5 hour") || low.Contains("session");

                if (currentGroup == "partner")
                {
                    if (isWeekly || (!isShort && result.PartnerShortRemaining.HasValue && !result.PartnerWeeklyRemaining.HasValue))
                    {
                        result.PartnerWeeklyRemaining = remainingPct;
                        if (resetAt.HasValue) result.PartnerWeeklyResetAt = resetAt;
                    }
                    else
                    {
                        result.PartnerShortRemaining = remainingPct;
                        if (resetAt.HasValue) result.PartnerShortResetAt = resetAt;
                    }
                }
                else
                {
                    if (isWeekly || (!isShort && result.GeminiShortRemaining.HasValue && !result.GeminiWeeklyRemaining.HasValue))
                    {
                        result.GeminiWeeklyRemaining = remainingPct;
                        if (resetAt.HasValue) result.GeminiWeeklyResetAt = resetAt;
                    }
                    else
                    {
                        result.GeminiShortRemaining = remainingPct;
                        if (resetAt.HasValue) result.GeminiShortResetAt = resetAt;
                    }
                }
            }

            return result;
        }

        public static AccountUsageSnapshot BuildSnapshot(AntigravityManualInput input, long nowMs)
        {
            long nowSec = nowMs / 1000;
            RateLimitWindow gShort = null;
            if (input.GeminiShortRemaining.HasValue)
            {
                int rem = Scoring.ClampPercent(input.GeminiShortRemaining.Value);
                gShort = new RateLimitWindow
                {
                    usedPercent = 100 - rem,
                    windowDurationMins = 300,
                    resetsAt = input.GeminiShortResetAt ?? (rem < 100 ? (long?)(nowSec + 18000) : null)
                };
            }

            RateLimitWindow gWeekly = null;
            if (input.GeminiWeeklyRemaining.HasValue)
            {
                int rem = Scoring.ClampPercent(input.GeminiWeeklyRemaining.Value);
                gWeekly = new RateLimitWindow
                {
                    usedPercent = 100 - rem,
                    windowDurationMins = 10080,
                    resetsAt = input.GeminiWeeklyResetAt ?? (rem < 100 ? (long?)(nowSec + 604800) : null)
                };
            }

            CreditsSnapshot credits = null;
            if (input.AiCreditsRemaining.HasValue && input.AiCreditsRemaining.Value > 0)
            {
                credits = new CreditsSnapshot
                {
                    hasCredits = true,
                    unlimited = false,
                    balance = input.AiCreditsRemaining.Value.ToString("0.##", CultureInfo.InvariantCulture)
                };
            }

            var primaryRl = new RateLimitSnapshot
            {
                limitId = "gemini",
                limitName = "Gemini Models",
                primary = gShort,
                secondary = gWeekly,
                credits = credits,
                planType = string.IsNullOrWhiteSpace(input.PlanType) ? "ai_pro" : input.PlanType
            };

            var byId = new Dictionary<string, RateLimitSnapshot>();
            byId["gemini"] = primaryRl;

            if (input.PartnerShortRemaining.HasValue || input.PartnerWeeklyRemaining.HasValue)
            {
                RateLimitWindow pShort = null;
                if (input.PartnerShortRemaining.HasValue)
                {
                    int rem = Scoring.ClampPercent(input.PartnerShortRemaining.Value);
                    pShort = new RateLimitWindow
                    {
                        usedPercent = 100 - rem,
                        windowDurationMins = 300,
                        resetsAt = input.PartnerShortResetAt ?? (rem < 100 ? (long?)(nowSec + 18000) : null)
                    };
                }

                RateLimitWindow pWeekly = null;
                if (input.PartnerWeeklyRemaining.HasValue)
                {
                    int rem = Scoring.ClampPercent(input.PartnerWeeklyRemaining.Value);
                    pWeekly = new RateLimitWindow
                    {
                        usedPercent = 100 - rem,
                        windowDurationMins = 10080,
                        resetsAt = input.PartnerWeeklyResetAt ?? (rem < 100 ? (long?)(nowSec + 604800) : null)
                    };
                }

                byId["partner"] = new RateLimitSnapshot
                {
                    limitId = "partner",
                    limitName = "Partner Models (Claude / GPT)",
                    primary = pShort,
                    secondary = pWeekly,
                    planType = primaryRl.planType
                };
            }

            return new AccountUsageSnapshot
            {
                fetchedAt = nowMs,
                rateLimits = primaryRl,
                rateLimitsByLimitId = byId,
                antigravityUsage = new AntigravityUsageSnapshot
                {
                    aiCreditsRemaining = input.AiCreditsRemaining,
                    useG1Credits = input.UseG1Credits,
                    updateSource = string.IsNullOrEmpty(input.UpdateSource) ? "manual" : input.UpdateSource,
                    rawPasteExcerpt = input.RawPasteExcerpt
                }
            };
        }
    }
}
