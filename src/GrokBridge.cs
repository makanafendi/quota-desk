using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Management;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace CodexUsage
{
    public sealed class ParsedGrokAuthMetadata
    {
        public string EntryKey { get; set; }
        public string OAuthClientId { get; set; }
        public string AuthMode { get; set; }
        public string AccessToken { get; set; }
        public string RefreshToken { get; set; }
        public string IdToken { get; set; }
        public string Email { get; set; }
        public string DisplayName { get; set; }
        public string UserSub { get; set; }
        public string AccountId { get; set; }
        public string PlanType { get; set; }
        public long? ExpiresAtSec { get; set; }
        public string LastRefresh { get; set; }
        public bool HasTokens { get; set; }
    }

    public sealed class ActiveGrokReadResult
    {
        public ActiveGrokStatus Status { get; set; }
        public string RawText { get; set; }
        public ParsedGrokAuthMetadata Metadata { get; set; }
    }

    public sealed class LiveGrokFetchResult
    {
        public string Email { get; set; }
        public string DisplayName { get; set; }
        public string UserSub { get; set; }
        public string AccountId { get; set; }
        public string PlanType { get; set; }
        public bool RequiresAuth { get; set; }
        public string UpdatedAuthJson { get; set; }
        public bool AuthJsonChanged { get; set; }
        public AccountUsageSnapshot Snapshot { get; set; }
    }

    public sealed class StartedGrokLogin
    {
        public string LoginId { get; set; }
        public string Mode { get; set; }
        public string AuthUrl { get; set; }
        public string VerificationUrl { get; set; }
        public string UserCode { get; set; }
        public Task<LoginCompletionOutcome> Completion { get; set; }
        public Func<Task> CancelAsync { get; set; }
        public Action Close { get; set; }
    }

    public static class GrokBridge
    {
        public const string GrokOAuthClientId = "b1a00492-073a-47ea-816f-4c329264a828";
        public const string GrokTokenEndpoint = "https://auth.x.ai/oauth2/token";
        public const string GrokUserInfoEndpoint = "https://auth.x.ai/oauth2/userinfo";
        public const string GrokBillingEndpoint = "https://cli-chat-proxy.grok.com/v1/billing?format=credits";
        public const string GrokDashboardUrl = "https://grok.com/dashboard";

        private static readonly Regex AnsiEscapeRegex = new Regex(@"\x1B\[[0-?]*[ -/]*[@-~]", RegexOptions.Compiled);
        private static readonly Regex UrlRegex = new Regex(@"https?://[^\s\)\]>""']+", RegexOptions.IgnoreCase | RegexOptions.Compiled);
        private static readonly Regex DeviceCodeRegex = new Regex(@"\b([A-Z0-9]{4}-[A-Z0-9]{4})\b", RegexOptions.Compiled);
        private static readonly Regex UserCodeQueryRegex = new Regex(@"user_code=([A-Za-z0-9\-]+)", RegexOptions.IgnoreCase | RegexOptions.Compiled);
        private static readonly Regex GrokBackupFilenameRegex = new Regex(
            @"^grok-auth-backup-(\d+)-([a-z0-9_-]+)\.json$",
            RegexOptions.IgnoreCase | RegexOptions.Compiled);

        private static readonly HttpClient SharedHttp = CreateHttpClient();

        private static HttpClient CreateHttpClient()
        {
            try
            {
                ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12;
                if (ServicePointManager.DefaultConnectionLimit < 12)
                    ServicePointManager.DefaultConnectionLimit = 12;
            }
            catch { }

            var client = new HttpClient();
            client.Timeout = TimeSpan.FromSeconds(22);
            return client;
        }

        public static string GetDefaultGrokAuthPath()
        {
            string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            return Path.Combine(home, ".grok", "auth.json");
        }

        public static string NormalizeGrokPlanType(string raw, bool isUnified = false)
        {
            if (string.IsNullOrWhiteSpace(raw))
                return isUnified ? "x_subscription" : "unknown";

            string trimmed = raw.Trim();
            int numericEnum;
            if (int.TryParse(trimmed, NumberStyles.Integer, CultureInfo.InvariantCulture, out numericEnum))
                return isUnified ? "x_subscription" : "unknown";

            string norm = trimmed.ToLowerInvariant().Replace(' ', '_').Replace('-', '_');
            if (norm.Contains("ultra")) return "ultra";
            if (norm.Contains("super")) return "super";
            if (norm.Contains("premium")) return "premium";
            if (norm.Contains("plus")) return "plus";
            if (norm.Contains("enterprise")) return "enterprise";
            if (norm.Contains("business")) return "business";
            if (norm.Contains("team")) return "team";
            if (norm.Contains("pro")) return "pro";
            if (norm.Contains("free")) return "free";
            if (norm.Contains("unified") || norm.Contains("x_sub")) return "x_subscription";
            return norm;
        }

        public static ResolvedBinary FindGrokExecutable(string customPath)
        {
            string trimmed = customPath != null ? customPath.Trim() : "";
            if (!string.IsNullOrEmpty(trimmed) && File.Exists(trimmed))
            {
                string lower = trimmed.ToLowerInvariant();
                if (lower.EndsWith(".cmd") || lower.EndsWith(".bat"))
                {
                    return new ResolvedBinary
                    {
                        Command = Environment.GetEnvironmentVariable("ComSpec") ?? "cmd.exe",
                        PrefixArgs = "/d /s /c \"" + trimmed + "\"",
                        DisplayPath = trimmed
                    };
                }
                return new ResolvedBinary { Command = trimmed, PrefixArgs = "", DisplayPath = trimmed };
            }

            string userProfile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            string localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            string[] candidates = new[]
            {
                Path.Combine(userProfile, ".grok", "bin", "grok.exe"),
                Path.Combine(localAppData, "grok", "grok.exe"),
                Path.Combine(localAppData, "Programs", "grok", "grok.exe")
            };

            foreach (var cand in candidates)
            {
                if (File.Exists(cand))
                    return new ResolvedBinary { Command = cand, PrefixArgs = "", DisplayPath = cand };
            }

            try
            {
                var psi = new ProcessStartInfo("where.exe", "grok")
                {
                    UseShellExecute = false,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    CreateNoWindow = true
                };
                using (var proc = Process.Start(psi))
                {
                    string stdout = proc.StandardOutput.ReadToEnd();
                    proc.WaitForExit(4000);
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

        public static CodexBinaryInfo InspectGrokBinary(string customPath)
        {
            var resolved = FindGrokExecutable(customPath);
            if (resolved == null)
            {
                return new CodexBinaryInfo
                {
                    found = false,
                    error = "Grok CLI (grok.exe) was not found. Install via PowerShell: irm https://x.ai/cli/install.ps1 | iex"
                };
            }

            try
            {
                string args = string.IsNullOrEmpty(resolved.PrefixArgs) ? "--version" : (resolved.PrefixArgs + " --version");
                var psi = new ProcessStartInfo(resolved.Command, args)
                {
                    UseShellExecute = false,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    CreateNoWindow = true
                };
                using (var proc = Process.Start(psi))
                {
                    string stdout = proc.StandardOutput.ReadToEnd().Trim();
                    proc.WaitForExit(6000);
                    return new CodexBinaryInfo
                    {
                        found = true,
                        path = resolved.DisplayPath,
                        version = string.IsNullOrEmpty(stdout) ? "installed" : stdout,
                        error = null
                    };
                }
            }
            catch (Exception ex)
            {
                return new CodexBinaryInfo
                {
                    found = false,
                    path = resolved.DisplayPath,
                    error = "Failed to execute Grok CLI: " + ex.Message
                };
            }
        }

        public static ResolvedBinary FindCursorExecutable(string customPath)
        {
            string trimmed = customPath != null ? customPath.Trim() : "";
            if (!string.IsNullOrEmpty(trimmed) && File.Exists(trimmed))
            {
                string lower = trimmed.ToLowerInvariant();
                if (lower.EndsWith(".cmd") || lower.EndsWith(".bat"))
                {
                    return new ResolvedBinary
                    {
                        Command = Environment.GetEnvironmentVariable("ComSpec") ?? "cmd.exe",
                        PrefixArgs = "/d /s /c \"" + trimmed + "\"",
                        DisplayPath = trimmed
                    };
                }
                return new ResolvedBinary { Command = trimmed, PrefixArgs = "", DisplayPath = trimmed };
            }

            string localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            string progFiles = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
            string[] candidates = new[]
            {
                Path.Combine(localAppData, "Programs", "cursor", "Cursor.exe"),
                Path.Combine(progFiles, "cursor", "Cursor.exe"),
                Path.Combine(localAppData, "Programs", "cursor", "resources", "app", "bin", "cursor.cmd")
            };

            foreach (var cand in candidates)
            {
                if (File.Exists(cand))
                {
                    if (cand.ToLowerInvariant().EndsWith(".cmd"))
                    {
                        return new ResolvedBinary
                        {
                            Command = Environment.GetEnvironmentVariable("ComSpec") ?? "cmd.exe",
                            PrefixArgs = "/d /s /c \"" + cand + "\"",
                            DisplayPath = cand
                        };
                    }
                    return new ResolvedBinary { Command = cand, PrefixArgs = "", DisplayPath = cand };
                }
            }

            return null;
        }

        public static CodexBinaryInfo InspectCursorBinary(string customPath)
        {
            var resolved = FindCursorExecutable(customPath);
            if (resolved == null)
            {
                return new CodexBinaryInfo
                {
                    found = false,
                    error = "Cursor editor was not found. Install Cursor or set Cursor.exe path in Settings."
                };
            }

            string version = "installed";
            try
            {
                string dir = Path.GetDirectoryName(resolved.DisplayPath);
                if (!string.IsNullOrEmpty(dir))
                {
                    string pkg = Path.Combine(dir, "resources", "app", "package.json");
                    if (!File.Exists(pkg))
                    {
                        var parent = Directory.GetParent(dir);
                        if (parent != null) pkg = Path.Combine(parent.FullName, "package.json");
                    }
                    if (File.Exists(pkg))
                    {
                        var parsed = JsonUtil.DeserializeDict(File.ReadAllText(pkg, Encoding.UTF8));
                        string v = JsonUtil.GetString(parsed, "version");
                        if (!string.IsNullOrEmpty(v)) version = "Cursor " + v;
                    }
                }
            }
            catch { }

            return new CodexBinaryInfo
            {
                found = true,
                path = resolved.DisplayPath,
                version = version,
                error = null
            };
        }

        public static string GetDefaultCursorProfileDir(string dataDir, string accountId, string label)
        {
            string safe = Regex.Replace((label ?? accountId ?? "profile").ToLowerInvariant(), @"[^a-z0-9_-]+", "-").Trim('-');
            if (string.IsNullOrEmpty(safe)) safe = "profile";
            if (safe.Length > 28) safe = safe.Substring(0, 28);
            string shortId = (!string.IsNullOrEmpty(accountId) && accountId.Length >= 8)
                ? accountId.Substring(0, 8)
                : "acct";
            return Path.Combine(dataDir, "cursor-profiles", safe + "-" + shortId);
        }

        public static string BuildCursorLaunchArguments(string profileDir)
        {
            string extDir = Path.Combine(profileDir, "extensions");
            return "--user-data-dir " + QuoteProcessArg(profileDir)
                + " --extensions-dir " + QuoteProcessArg(extDir)
                + " --new-window";
        }

        public static string QuoteProcessArg(string value)
        {
            if (string.IsNullOrEmpty(value)) return "\"\"";
            if (value.IndexOfAny(new[] { ' ', '\t', '"' }) < 0) return value;
            return "\"" + value.Replace("\"", "\\\"") + "\"";
        }

        public static string LaunchCursorProfile(string customCursorPath, string profileDir)
        {
            var binary = FindCursorExecutable(customCursorPath);
            if (binary == null)
                throw new InvalidOperationException("Cursor editor was not found. Install Cursor or configure Cursor.exe in Settings.");

            if (string.IsNullOrWhiteSpace(profileDir))
                throw new InvalidOperationException("Profile directory cannot be empty.");

            Directory.CreateDirectory(profileDir);
            Directory.CreateDirectory(Path.Combine(profileDir, "extensions"));

            if (FocusCursorProfileWindow(profileDir))
                return profileDir;

            string exe = ResolveCursorExe(binary);
            if (string.IsNullOrEmpty(exe) || !File.Exists(exe))
                throw new InvalidOperationException("Cursor editor was not found. Install Cursor or configure Cursor.exe in Settings.");

            var psi = new ProcessStartInfo(exe, BuildCursorLaunchArguments(profileDir))
            {
                UseShellExecute = false,
                WorkingDirectory = profileDir
            };
            try
            {
                psi.EnvironmentVariables.Remove("VSCODE_IPC_HOOK");
                psi.EnvironmentVariables.Remove("VSCODE_IPC_HOOK_CLI");
                psi.EnvironmentVariables.Remove("ELECTRON_RUN_AS_NODE");
            }
            catch { }

            using (Process.Start(psi)) { }
            return profileDir;
        }

        public static bool FocusCursorProfileWindow(string profileDir)
        {
            if (string.IsNullOrWhiteSpace(profileDir)) return false;
            var pids = FindCursorPidsForProfile(profileDir);
            if (pids.Count == 0) return false;

            IntPtr found = IntPtr.Zero;
            uint foundPid = 0;
            EnumWindows(delegate (IntPtr hwnd, IntPtr lParam)
            {
                uint pid;
                GetWindowThreadProcessId(hwnd, out pid);
                if (!pids.Contains(pid) || !IsWindowVisible(hwnd)) return true;
                found = hwnd;
                foundPid = pid;
                return false;
            }, IntPtr.Zero);

            if (found == IntPtr.Zero) return false;
            if (foundPid != 0) AllowSetForegroundWindow(foundPid);
            ShowWindow(found, IsIconic(found) ? 9 : 5);
            SetForegroundWindow(found);
            return true;
        }

        private static string ResolveCursorExe(ResolvedBinary binary)
        {
            string display = binary.DisplayPath ?? "";
            if (display.EndsWith(".cmd", StringComparison.OrdinalIgnoreCase) ||
                display.EndsWith(".bat", StringComparison.OrdinalIgnoreCase))
            {
                string exe = Path.GetFullPath(Path.Combine(
                    Path.GetDirectoryName(display) ?? "", "..", "..", "..", "Cursor.exe"));
                if (File.Exists(exe)) return exe;
            }
            if (!string.IsNullOrEmpty(binary.Command) &&
                binary.Command.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) &&
                File.Exists(binary.Command))
                return binary.Command;
            return File.Exists(display) ? display : binary.Command;
        }

        private static List<uint> FindCursorPidsForProfile(string profileDir)
        {
            var list = new List<uint>();
            string marker = profileDir.Trim().TrimEnd('\\');
            try
            {
                using (var searcher = new ManagementObjectSearcher(
                    "SELECT ProcessId, CommandLine FROM Win32_Process WHERE Name = 'Cursor.exe'"))
                using (var results = searcher.Get())
                {
                    foreach (ManagementObject mo in results)
                    {
                        using (mo)
                        {
                            string cmd = mo["CommandLine"] as string;
                            if (string.IsNullOrEmpty(cmd) ||
                                cmd.IndexOf(marker, StringComparison.OrdinalIgnoreCase) < 0)
                                continue;
                            object pidObj = mo["ProcessId"];
                            if (pidObj == null) continue;
                            list.Add(Convert.ToUInt32(pidObj, CultureInfo.InvariantCulture));
                        }
                    }
                }
            }
            catch { }
            return list;
        }

        private delegate bool EnumWindowsProc(IntPtr hwnd, IntPtr lParam);

        [DllImport("user32.dll")]
        private static extern bool EnumWindows(EnumWindowsProc lpEnumFunc, IntPtr lParam);

        [DllImport("user32.dll")]
        private static extern uint GetWindowThreadProcessId(IntPtr hwnd, out uint processId);

        [DllImport("user32.dll")]
        private static extern bool IsWindowVisible(IntPtr hwnd);

        [DllImport("user32.dll")]
        private static extern bool IsIconic(IntPtr hwnd);

        [DllImport("user32.dll")]
        private static extern bool ShowWindow(IntPtr hwnd, int command);

        [DllImport("user32.dll")]
        private static extern bool SetForegroundWindow(IntPtr hwnd);

        [DllImport("user32.dll")]
        private static extern bool AllowSetForegroundWindow(uint processId);

        private static bool DictHasTokenKeys(Dictionary<string, object> d)
        {
            if (d == null) return false;
            string[] tokenKeys = new[]
            {
                "access_token", "accessToken", "key", "token", "oauth_token", "oauthToken",
                "refresh_token", "refreshToken", "id_token", "idToken", "bearer_token"
            };
            foreach (var k in tokenKeys)
            {
                string v = JsonUtil.GetString(d, k);
                if (!string.IsNullOrWhiteSpace(v)) return true;
            }
            return false;
        }

        private static Tuple<string, Dictionary<string, object>> FindCredentialEntry(Dictionary<string, object> root, int maxDepth = 4)
        {
            if (root == null) return Tuple.Create((string)null, (Dictionary<string, object>)null);
            if (DictHasTokenKeys(root))
                return Tuple.Create((string)null, root);

            foreach (var known in new[] { "tokens", "oauth", "credentials", "session", "auth" })
            {
                var sub = JsonUtil.GetDict(root, known);
                if (DictHasTokenKeys(sub))
                    return Tuple.Create(known, sub);
            }

            var candidates = new List<Tuple<int, string, Dictionary<string, object>>>();
            CollectCredentialEntries(root, "", 0, maxDepth, candidates);
            if (candidates.Count == 0)
                return Tuple.Create((string)null, (Dictionary<string, object>)null);

            candidates.Sort(delegate (Tuple<int, string, Dictionary<string, object>> a, Tuple<int, string, Dictionary<string, object>> b)
            {
                return b.Item1.CompareTo(a.Item1);
            });
            return Tuple.Create(candidates[0].Item2, candidates[0].Item3);
        }

        private static void CollectCredentialEntries(
            Dictionary<string, object> dict,
            string pathPrefix,
            int depth,
            int maxDepth,
            List<Tuple<int, string, Dictionary<string, object>>> outList)
        {
            if (dict == null || depth > maxDepth) return;
            foreach (var kv in dict)
            {
                var child = kv.Value as Dictionary<string, object>;
                if (child == null) continue;
                string keyPath = string.IsNullOrEmpty(pathPrefix) ? kv.Key : (pathPrefix + "/" + kv.Key);
                if (DictHasTokenKeys(child))
                {
                    int score = 10;
                    string lk = (kv.Key ?? "").ToLowerInvariant();
                    if (lk.Contains("auth.x.ai")) score += 50;
                    else if (lk.Contains("x.ai") || lk.Contains("grok")) score += 30;
                    if (!string.IsNullOrWhiteSpace(JsonUtil.GetString(child, "refresh_token")) ||
                        !string.IsNullOrWhiteSpace(JsonUtil.GetString(child, "refreshToken")))
                        score += 20;
                    if (!string.IsNullOrWhiteSpace(JsonUtil.GetString(child, "key")) ||
                        !string.IsNullOrWhiteSpace(JsonUtil.GetString(child, "access_token")))
                        score += 10;
                    outList.Add(Tuple.Create(score, keyPath, child));
                }
                else if (depth < maxDepth)
                {
                    CollectCredentialEntries(child, keyPath, depth + 1, maxDepth, outList);
                }
            }
        }

        private static string ExtractClientIdFromEntryKey(string entryKey)
        {
            if (string.IsNullOrWhiteSpace(entryKey)) return null;
            int sep = entryKey.IndexOf("::", StringComparison.Ordinal);
            if (sep >= 0 && sep + 2 < entryKey.Length)
            {
                string tail = entryKey.Substring(sep + 2).Trim();
                int slash = tail.IndexOf('/');
                if (slash >= 0) tail = tail.Substring(0, slash);
                if (!string.IsNullOrEmpty(tail) && tail.Length >= 8)
                    return tail;
            }
            return null;
        }

        public static ParsedGrokAuthMetadata ParseGrokAuthJson(string authJsonText)
        {
            Dictionary<string, object> parsed;
            try
            {
                parsed = JsonUtil.DeserializeDict(authJsonText);
                if (parsed == null) throw new InvalidOperationException("Grok auth.json must contain a JSON object.");
            }
            catch (Exception ex)
            {
                throw new InvalidOperationException("Invalid Grok auth.json format: " + ex.Message, ex);
            }

            var found = FindCredentialEntry(parsed);
            string entryKey = found.Item1;
            var entry = found.Item2;
            var tokens = entry
                ?? JsonUtil.GetDict(parsed, "tokens")
                ?? JsonUtil.GetDict(parsed, "oauth")
                ?? JsonUtil.GetDict(parsed, "credentials");

            string accessToken = FirstNonEmpty(
                JsonUtil.GetString(tokens, "access_token"),
                JsonUtil.GetString(tokens, "accessToken"),
                JsonUtil.GetString(tokens, "key"),
                JsonUtil.GetString(tokens, "token"),
                JsonUtil.GetString(tokens, "oauth_token"),
                JsonUtil.GetString(tokens, "oauthToken"),
                JsonUtil.GetString(tokens, "bearer_token"),
                JsonUtil.GetString(parsed, "access_token"),
                JsonUtil.GetString(parsed, "accessToken"),
                JsonUtil.GetString(parsed, "key"),
                JsonUtil.GetString(parsed, "token"),
                JsonUtil.GetString(parsed, "oauth_token"));

            string refreshToken = FirstNonEmpty(
                JsonUtil.GetString(tokens, "refresh_token"),
                JsonUtil.GetString(tokens, "refreshToken"),
                JsonUtil.GetString(parsed, "refresh_token"),
                JsonUtil.GetString(parsed, "refreshToken"));

            string idToken = FirstNonEmpty(
                JsonUtil.GetString(tokens, "id_token"),
                JsonUtil.GetString(tokens, "idToken"),
                JsonUtil.GetString(parsed, "id_token"),
                JsonUtil.GetString(parsed, "idToken"));

            var idPayload = ActiveAuth.DecodeJwtPayload(idToken);
            var accessPayload = ActiveAuth.DecodeJwtPayload(accessToken);

            string firstName = FirstNonEmpty(
                JsonUtil.GetString(tokens, "first_name"), JsonUtil.GetString(tokens, "firstName"),
                JsonUtil.GetString(parsed, "first_name"), JsonUtil.GetString(parsed, "firstName"));
            string lastName = FirstNonEmpty(
                JsonUtil.GetString(tokens, "last_name"), JsonUtil.GetString(tokens, "lastName"),
                JsonUtil.GetString(parsed, "last_name"), JsonUtil.GetString(parsed, "lastName"));
            string combinedName = string.Join(" ", new[] { firstName, lastName }.Where(s => !string.IsNullOrWhiteSpace(s)));

            string email = FirstNonEmpty(
                JsonUtil.GetString(tokens, "email"),
                JsonUtil.GetString(parsed, "email"),
                JsonUtil.GetString(idPayload, "email"),
                JsonUtil.GetString(accessPayload, "email"));

            string displayName = FirstNonEmpty(
                JsonUtil.GetString(tokens, "name"),
                JsonUtil.GetString(tokens, "display_name"),
                JsonUtil.GetString(parsed, "name"),
                JsonUtil.GetString(parsed, "display_name"),
                combinedName,
                JsonUtil.GetString(idPayload, "name"),
                JsonUtil.GetString(accessPayload, "name"));

            string userSub = FirstNonEmpty(
                JsonUtil.GetString(tokens, "user_id"),
                JsonUtil.GetString(tokens, "userId"),
                JsonUtil.GetString(tokens, "sub"),
                JsonUtil.GetString(parsed, "user_id"),
                JsonUtil.GetString(parsed, "userId"),
                JsonUtil.GetString(parsed, "sub"),
                JsonUtil.GetString(idPayload, "sub"),
                JsonUtil.GetString(accessPayload, "sub"));

            string accountId = FirstNonEmpty(
                JsonUtil.GetString(tokens, "team_id"),
                JsonUtil.GetString(tokens, "teamId"),
                JsonUtil.GetString(tokens, "workspace_id"),
                JsonUtil.GetString(tokens, "workspaceId"),
                JsonUtil.GetString(tokens, "account_id"),
                JsonUtil.GetString(parsed, "team_id"),
                JsonUtil.GetString(parsed, "teamId"),
                JsonUtil.GetString(parsed, "workspace_id"),
                JsonUtil.GetString(parsed, "workspaceId"),
                JsonUtil.GetString(parsed, "account_id"),
                JsonUtil.GetString(accessPayload, "team_id"),
                userSub);

            string planRaw = FirstNonEmpty(
                JsonUtil.GetString(tokens, "plan"),
                JsonUtil.GetString(tokens, "planType"),
                JsonUtil.GetString(tokens, "plan_type"),
                JsonUtil.GetString(tokens, "plan_hint"),
                JsonUtil.GetString(tokens, "plan-hint"),
                JsonUtil.GetString(tokens, "tier"),
                JsonUtil.GetString(parsed, "plan"),
                JsonUtil.GetString(parsed, "planType"),
                JsonUtil.GetString(parsed, "plan_type"),
                JsonUtil.GetString(parsed, "plan_hint"),
                JsonUtil.GetString(parsed, "plan-hint"),
                JsonUtil.GetString(parsed, "tier"),
                JsonUtil.GetString(accessPayload, "tier"),
                JsonUtil.GetString(accessPayload, "plan"));

            long? expiresAtSec = ExtractExpirySec(parsed, tokens, accessPayload);

            string lastRefresh = FirstNonEmpty(
                JsonUtil.GetString(tokens, "last_refresh"),
                JsonUtil.GetString(tokens, "lastRefresh"),
                JsonUtil.GetString(tokens, "updated_at"),
                JsonUtil.GetString(tokens, "updatedAt"),
                JsonUtil.GetString(tokens, "create_time"),
                JsonUtil.GetString(tokens, "created_at"),
                JsonUtil.GetString(parsed, "last_refresh"),
                JsonUtil.GetString(parsed, "lastRefresh"),
                JsonUtil.GetString(parsed, "updated_at"),
                JsonUtil.GetString(parsed, "create_time"));

            string authMode = FirstNonEmpty(
                JsonUtil.GetString(tokens, "auth_mode"),
                JsonUtil.GetString(parsed, "auth_mode"));

            return new ParsedGrokAuthMetadata
            {
                EntryKey = entryKey,
                OAuthClientId = ExtractClientIdFromEntryKey(entryKey) ?? GrokOAuthClientId,
                AuthMode = authMode,
                AccessToken = accessToken,
                RefreshToken = refreshToken,
                IdToken = idToken,
                Email = email,
                DisplayName = displayName,
                UserSub = userSub,
                AccountId = accountId,
                PlanType = NormalizeGrokPlanType(planRaw, false),
                ExpiresAtSec = expiresAtSec,
                LastRefresh = lastRefresh,
                HasTokens = !string.IsNullOrEmpty(accessToken) || !string.IsNullOrEmpty(refreshToken)
            };
        }

        private static long? ExtractExpirySec(
            Dictionary<string, object> root,
            Dictionary<string, object> tokens,
            Dictionary<string, object> accessPayload)
        {
            object[] candidates = new object[]
            {
                GetRaw(root, "expires_at"),
                GetRaw(root, "expiresAt"),
                GetRaw(tokens, "expires_at"),
                GetRaw(tokens, "expiresAt"),
                GetRaw(accessPayload, "exp")
            };

            foreach (var raw in candidates)
            {
                long? ts = TryParseTimestampSec(raw);
                if (ts.HasValue && ts.Value > 0) return ts.Value;
            }
            return null;
        }

        private static object GetRaw(Dictionary<string, object> dict, string key)
        {
            if (dict == null) return null;
            object val;
            return dict.TryGetValue(key, out val) ? val : null;
        }

        public static long? TryParseTimestampSec(object raw)
        {
            if (raw == null) return null;
            if (raw is int || raw is long || raw is double || raw is decimal || raw is float)
            {
                double d = Convert.ToDouble(raw, CultureInfo.InvariantCulture);
                if (d <= 0) return null;
                if (d > 1000000000000.0) d /= 1000.0;
                return (long)Math.Floor(d);
            }
            string s = Convert.ToString(raw, CultureInfo.InvariantCulture);
            if (string.IsNullOrWhiteSpace(s)) return null;
            s = s.Trim();
            double num;
            if (double.TryParse(s, NumberStyles.Any, CultureInfo.InvariantCulture, out num) && num > 0)
            {
                if (num > 1000000000000.0) num /= 1000.0;
                return (long)Math.Floor(num);
            }
            DateTime dt;
            if (DateTime.TryParse(s, CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out dt))
            {
                return (long)(dt.ToUniversalTime() - new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc)).TotalSeconds;
            }
            return null;
        }

        private static string FirstNonEmpty(params string[] values)
        {
            foreach (var v in values)
            {
                if (!string.IsNullOrWhiteSpace(v)) return v.Trim();
            }
            return null;
        }

        public static bool DoesGrokAuthMatchAccount(ParsedGrokAuthMetadata meta, AccountRecord account)
        {
            if (meta == null || account == null) return false;
            if (Providers.Normalize(account.provider) != Providers.Grok) return false;

            if (!string.IsNullOrEmpty(meta.AccountId) && !string.IsNullOrEmpty(account.providerAccountId))
            {
                if (!string.Equals(meta.AccountId, account.providerAccountId, StringComparison.Ordinal))
                    return false;
                if (!string.IsNullOrEmpty(meta.Email) && !string.IsNullOrEmpty(account.email))
                    return string.Equals(meta.Email, account.email, StringComparison.OrdinalIgnoreCase);
                return true;
            }

            if (!string.IsNullOrEmpty(meta.UserSub) && !string.IsNullOrEmpty(account.userSub))
            {
                return string.Equals(meta.UserSub, account.userSub, StringComparison.Ordinal);
            }

            if (!string.IsNullOrEmpty(meta.Email) && !string.IsNullOrEmpty(account.email))
            {
                return string.Equals(meta.Email, account.email, StringComparison.OrdinalIgnoreCase);
            }
            return false;
        }

        public static ActiveGrokReadResult ReadActiveGrokAuth(string grokAuthPath, List<AccountRecord> accounts)
        {
            if (string.IsNullOrEmpty(grokAuthPath) || !File.Exists(grokAuthPath))
            {
                return new ActiveGrokReadResult
                {
                    RawText = null,
                    Metadata = null,
                    Status = new ActiveGrokStatus { exists = false }
                };
            }

            try
            {
                string raw = File.ReadAllText(grokAuthPath, Encoding.UTF8);
                var meta = ParseGrokAuthJson(raw);
                AccountRecord matched = null;
                if (accounts != null)
                {
                    foreach (var acc in accounts)
                    {
                        if (DoesGrokAuthMatchAccount(meta, acc))
                        {
                            matched = acc;
                            break;
                        }
                    }
                }

                return new ActiveGrokReadResult
                {
                    RawText = raw,
                    Metadata = meta,
                    Status = new ActiveGrokStatus
                    {
                        exists = true,
                        matchedAccountId = matched != null ? matched.id : null,
                        email = meta.Email,
                        accountId = meta.AccountId,
                        planType = meta.PlanType,
                        lastRefresh = meta.LastRefresh
                    }
                };
            }
            catch
            {
                return new ActiveGrokReadResult
                {
                    RawText = null,
                    Metadata = null,
                    Status = new ActiveGrokStatus { exists = true }
                };
            }
        }

        public static List<BackupInfo> ListGrokBackups(string backupDir)
        {
            var list = new List<BackupInfo>();
            if (string.IsNullOrEmpty(backupDir) || !Directory.Exists(backupDir)) return list;

            foreach (var fullPath in Directory.GetFiles(backupDir, "grok-auth-backup-*.json"))
            {
                string filename = Path.GetFileName(fullPath);
                try
                {
                    string content = File.ReadAllText(fullPath, Encoding.UTF8);
                    var meta = ParseGrokAuthJson(content);
                    var m = GrokBackupFilenameRegex.Match(filename);
                    long createdAt = 0;
                    string reason = "backup";
                    if (m.Success)
                    {
                        long.TryParse(m.Groups[1].Value, out createdAt);
                        reason = m.Groups[2].Value;
                    }
                    if (createdAt <= 0)
                    {
                        createdAt = (long)(File.GetLastWriteTimeUtc(fullPath) - new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc)).TotalMilliseconds;
                    }
                    list.Add(new BackupInfo
                    {
                        filename = filename,
                        createdAt = createdAt,
                        email = meta.Email,
                        chatgptAccountId = meta.AccountId,
                        reason = reason,
                        provider = Providers.Grok
                    });
                }
                catch { }
            }

            list.Sort(delegate (BackupInfo a, BackupInfo b) { return b.createdAt.CompareTo(a.createdAt); });
            return list;
        }

        public static BackupInfo CreateGrokBackup(string grokAuthPath, string backupDir, string reason, int maxRolling = 15)
        {
            if (string.IsNullOrEmpty(grokAuthPath) || !File.Exists(grokAuthPath)) return null;
            string rawText = File.ReadAllText(grokAuthPath, Encoding.UTF8);
            Directory.CreateDirectory(backupDir);

            var existing = ListGrokBackups(backupDir);
            bool hasInitial = existing.Any(b => string.Equals(b.reason, "initial", StringComparison.OrdinalIgnoreCase));
            string effectiveReason = (!hasInitial && string.Equals(reason, "pre-switch", StringComparison.OrdinalIgnoreCase))
                ? "initial"
                : reason;

            long createdAt = JsonUtil.UnixNowMs();
            string filename = string.Format("grok-auth-backup-{0}-{1}.json", createdAt, effectiveReason);
            string targetPath = Path.Combine(backupDir, filename);
            ActiveAuth.AtomicWriteFile(targetPath, rawText);

            ParsedGrokAuthMetadata meta = null;
            try { meta = ParseGrokAuthJson(rawText); } catch { }

            var updated = ListGrokBackups(backupDir);
            var rolling = updated.Where(b => !string.Equals(b.reason, "initial", StringComparison.OrdinalIgnoreCase)).ToList();
            if (rolling.Count > maxRolling)
            {
                for (int i = maxRolling; i < rolling.Count; i++)
                {
                    try { File.Delete(Path.Combine(backupDir, rolling[i].filename)); } catch { }
                }
            }

            return new BackupInfo
            {
                filename = filename,
                createdAt = createdAt,
                email = meta != null ? meta.Email : null,
                chatgptAccountId = meta != null ? meta.AccountId : null,
                reason = effectiveReason,
                provider = Providers.Grok
            };
        }

        public static void RestoreGrokBackupFile(string backupDir, string filename, string grokAuthPath)
        {
            if (string.IsNullOrWhiteSpace(filename))
                throw new InvalidOperationException("Invalid Grok backup filename.");
            string safeName = Path.GetFileName(filename);
            if (!string.Equals(safeName, filename, StringComparison.Ordinal) || !GrokBackupFilenameRegex.IsMatch(safeName))
                throw new InvalidOperationException("Invalid Grok backup filename.");

            string sourcePath = Path.Combine(backupDir, safeName);
            string content = File.ReadAllText(sourcePath, Encoding.UTF8);
            ParseGrokAuthJson(content);
            CreateGrokBackup(grokAuthPath, backupDir, "pre-restore");
            ActiveAuth.AtomicWriteFile(grokAuthPath, content);
        }

        public static async Task<StartedGrokLogin> StartGrokLoginSessionAsync(
            ResolvedBinary binary,
            string grokHomeDir,
            string mode)
        {
            bool isDevice = string.Equals(mode, "grokDeviceCode", StringComparison.OrdinalIgnoreCase);
            string loginArg = isDevice ? "login --device-auth" : "login --oauth";
            string args = string.IsNullOrEmpty(binary.PrefixArgs) ? loginArg : (binary.PrefixArgs + " " + loginArg);

            var psi = new ProcessStartInfo(binary.Command, args)
            {
                UseShellExecute = false,
                RedirectStandardInput = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true,
                StandardOutputEncoding = Encoding.UTF8,
                StandardErrorEncoding = Encoding.UTF8
            };
            psi.EnvironmentVariables["GROK_HOME"] = grokHomeDir;
            psi.EnvironmentVariables["NO_COLOR"] = "1";
            psi.EnvironmentVariables["BROWSER"] = "none";
            if (psi.EnvironmentVariables.ContainsKey("XAI_API_KEY"))
                psi.EnvironmentVariables.Remove("XAI_API_KEY");
            if (psi.EnvironmentVariables.ContainsKey("GROK_CODE_XAI_API_KEY"))
                psi.EnvironmentVariables.Remove("GROK_CODE_XAI_API_KEY");

            var proc = new Process { StartInfo = psi, EnableRaisingEvents = true };
            var readyTcs = new TaskCompletionSource<bool>();
            var doneTcs = new TaskCompletionSource<LoginCompletionOutcome>();
            var logTail = new StringBuilder();
            string foundUrl = null;
            string foundCode = null;
            int closed = 0;

            Action<string> processLine = delegate (string rawLine)
            {
                if (string.IsNullOrWhiteSpace(rawLine)) return;
                string clean = AnsiEscapeRegex.Replace(rawLine, "").Trim();
                if (string.IsNullOrEmpty(clean)) return;

                lock (logTail)
                {
                    logTail.AppendLine(clean);
                    if (logTail.Length > 3000) logTail.Remove(0, logTail.Length - 3000);
                }

                var um = UrlRegex.Match(clean);
                if (um.Success && string.IsNullOrEmpty(foundUrl))
                {
                    foundUrl = um.Value.TrimEnd('.', ',', ';');
                    var qm = UserCodeQueryRegex.Match(foundUrl);
                    if (qm.Success && string.IsNullOrEmpty(foundCode))
                        foundCode = qm.Groups[1].Value;
                }

                if (isDevice && string.IsNullOrEmpty(foundCode))
                {
                    var cm = DeviceCodeRegex.Match(clean);
                    if (cm.Success) foundCode = cm.Groups[1].Value;
                }

                if (isDevice)
                {
                    if (!string.IsNullOrEmpty(foundUrl) && !string.IsNullOrEmpty(foundCode))
                        readyTcs.TrySetResult(true);
                }
                else
                {
                    if (!string.IsNullOrEmpty(foundUrl))
                        readyTcs.TrySetResult(true);
                }
            };

            proc.OutputDataReceived += delegate (object s, DataReceivedEventArgs e) { processLine(e.Data); };
            proc.ErrorDataReceived += delegate (object s, DataReceivedEventArgs e) { processLine(e.Data); };
            proc.Exited += delegate
            {
                int code = -1;
                try { code = proc.ExitCode; } catch { }
                string tail;
                lock (logTail) { tail = logTail.ToString().Trim(); }

                if (code == 0)
                {
                    readyTcs.TrySetResult(true);
                    doneTcs.TrySetResult(new LoginCompletionOutcome { Success = true });
                }
                else
                {
                    string err = string.IsNullOrEmpty(tail)
                        ? string.Format("Grok sign-in exited with code {0}.", code)
                        : tail;
                    readyTcs.TrySetException(new InvalidOperationException(err));
                    doneTcs.TrySetResult(new LoginCompletionOutcome { Success = false, Error = err });
                }
            };

            if (!proc.Start())
            {
                proc.Dispose();
                throw new InvalidOperationException("Failed to start Grok CLI login process.");
            }

            proc.BeginOutputReadLine();
            proc.BeginErrorReadLine();

            Action killProc = delegate
            {
                if (Interlocked.Exchange(ref closed, 1) != 0) return;
                try { if (!proc.HasExited) proc.Kill(); } catch { }
                try { proc.WaitForExit(400); } catch { }
                try { proc.Dispose(); } catch { }
            };

            bool timedOut = false;
            using (var readyCts = new CancellationTokenSource())
            {
                var timeoutTask = Task.Delay(15000, readyCts.Token);
                var winner = await Task.WhenAny(readyTcs.Task, timeoutTask).ConfigureAwait(false);
                if (winner == timeoutTask)
                    timedOut = true;
                else
                    readyCts.Cancel();
            }
            if (timedOut)
            {
                if (string.IsNullOrEmpty(foundUrl) && string.IsNullOrEmpty(foundCode))
                {
                    string tail;
                    lock (logTail) { tail = logTail.ToString().Trim(); }
                    killProc();
                    throw new TimeoutException(string.IsNullOrEmpty(tail)
                        ? "Timed out waiting for Grok CLI to emit a sign-in URL."
                        : ("Grok CLI sign-in timed out: " + tail));
                }
            }
            else if (readyTcs.Task.IsFaulted)
            {
                killProc();
                throw readyTcs.Task.Exception.InnerException ?? readyTcs.Task.Exception;
            }

            var authTimeout = new Timer(delegate
            {
                doneTcs.TrySetResult(new LoginCompletionOutcome
                {
                    Success = false,
                    Error = "Grok sign-in timed out after 10 minutes."
                });
                killProc();
            }, null, TimeSpan.FromMinutes(10), Timeout.InfiniteTimeSpan);

            var ignoredCont = doneTcs.Task.ContinueWith(delegate { authTimeout.Dispose(); });
            GC.KeepAlive(ignoredCont);

            return new StartedGrokLogin
            {
                LoginId = Guid.NewGuid().ToString("N"),
                Mode = mode,
                AuthUrl = isDevice ? null : foundUrl,
                VerificationUrl = isDevice ? foundUrl : null,
                UserCode = isDevice ? foundCode : null,
                Completion = doneTcs.Task,
                CancelAsync = delegate
                {
                    doneTcs.TrySetResult(new LoginCompletionOutcome { Success = false, Error = "Cancelled" });
                    killProc();
                    return Task.FromResult(true);
                },
                Close = killProc
            };
        }

        public static async Task<LiveGrokFetchResult> FetchGrokAccountLiveAsync(string authJsonText)
        {
            var meta = ParseGrokAuthJson(authJsonText);
            if (!meta.HasTokens)
            {
                return new LiveGrokFetchResult
                {
                    Email = meta.Email,
                    DisplayName = meta.DisplayName,
                    UserSub = meta.UserSub,
                    AccountId = meta.AccountId,
                    PlanType = meta.PlanType,
                    RequiresAuth = true,
                    Snapshot = new AccountUsageSnapshot { fetchedAt = JsonUtil.UnixNowMs() }
                };
            }

            string workingAuthJson = authJsonText;
            bool authChanged = false;
            string accessToken = meta.AccessToken;
            string refreshToken = meta.RefreshToken;
            long nowSec = JsonUtil.UnixNowSec();

            if ((string.IsNullOrEmpty(accessToken) || (meta.ExpiresAtSec.HasValue && meta.ExpiresAtSec.Value <= nowSec + 90))
                && !string.IsNullOrEmpty(refreshToken))
            {
                var refreshed = await TryRefreshTokenAsync(refreshToken, workingAuthJson, meta.OAuthClientId).ConfigureAwait(false);
                if (refreshed != null)
                {
                    workingAuthJson = refreshed;
                    authChanged = true;
                    meta = ParseGrokAuthJson(workingAuthJson);
                    accessToken = meta.AccessToken;
                    refreshToken = meta.RefreshToken;
                }
            }

            if (string.IsNullOrEmpty(accessToken))
            {
                return new LiveGrokFetchResult
                {
                    Email = meta.Email,
                    DisplayName = meta.DisplayName,
                    UserSub = meta.UserSub,
                    AccountId = meta.AccountId,
                    PlanType = meta.PlanType,
                    RequiresAuth = true,
                    Snapshot = new AccountUsageSnapshot { fetchedAt = JsonUtil.UnixNowMs() }
                };
            }

            HttpStatusCode statusCode;
            string billingBody;
            var firstResp = await RequestBillingAsync(accessToken).ConfigureAwait(false);
            statusCode = firstResp.Item1;
            billingBody = firstResp.Item2;

            if ((statusCode == HttpStatusCode.Unauthorized || statusCode == HttpStatusCode.Forbidden)
                && !string.IsNullOrEmpty(refreshToken))
            {
                var refreshed = await TryRefreshTokenAsync(refreshToken, workingAuthJson, meta.OAuthClientId).ConfigureAwait(false);
                if (refreshed != null)
                {
                    workingAuthJson = refreshed;
                    authChanged = true;
                    meta = ParseGrokAuthJson(workingAuthJson);
                    accessToken = meta.AccessToken;
                    var retryResp = await RequestBillingAsync(accessToken).ConfigureAwait(false);
                    statusCode = retryResp.Item1;
                    billingBody = retryResp.Item2;
                }
            }

            if (statusCode == HttpStatusCode.Unauthorized || statusCode == HttpStatusCode.Forbidden)
            {
                return new LiveGrokFetchResult
                {
                    Email = meta.Email,
                    DisplayName = meta.DisplayName,
                    UserSub = meta.UserSub,
                    AccountId = meta.AccountId,
                    PlanType = meta.PlanType,
                    RequiresAuth = true,
                    UpdatedAuthJson = authChanged ? workingAuthJson : null,
                    AuthJsonChanged = authChanged,
                    Snapshot = new AccountUsageSnapshot { fetchedAt = JsonUtil.UnixNowMs() }
                };
            }

            if ((int)statusCode < 200 || (int)statusCode >= 300)
            {
                string snippet = !string.IsNullOrEmpty(billingBody) && billingBody.Length > 200
                    ? billingBody.Substring(0, 200)
                    : (billingBody ?? "");
                throw new InvalidOperationException(string.Format("Grok billing API returned HTTP {0}: {1}", (int)statusCode, snippet));
            }

            string email = meta.Email;
            string displayName = meta.DisplayName;
            string userSub = meta.UserSub;

            if (string.IsNullOrEmpty(email) || string.IsNullOrEmpty(displayName))
            {
                var ui = await TryFetchUserInfoAsync(accessToken).ConfigureAwait(false);
                if (ui != null)
                {
                    if (string.IsNullOrEmpty(email) && !string.IsNullOrEmpty(ui.Item1)) email = ui.Item1;
                    if (string.IsNullOrEmpty(displayName) && !string.IsNullOrEmpty(ui.Item2)) displayName = ui.Item2;
                    if (string.IsNullOrEmpty(userSub) && !string.IsNullOrEmpty(ui.Item3)) userSub = ui.Item3;
                }
            }

            var parsedBilling = ParseGrokBillingSnapshot(billingBody, JsonUtil.UnixNowMs(), meta.PlanType);

            return new LiveGrokFetchResult
            {
                Email = email,
                DisplayName = displayName,
                UserSub = userSub,
                AccountId = meta.AccountId,
                PlanType = parsedBilling.Item2,
                RequiresAuth = false,
                UpdatedAuthJson = authChanged ? workingAuthJson : null,
                AuthJsonChanged = authChanged,
                Snapshot = parsedBilling.Item1
            };
        }

        private static async Task<Tuple<HttpStatusCode, string>> RequestBillingAsync(string accessToken)
        {
            using (var req = new HttpRequestMessage(HttpMethod.Get, GrokBillingEndpoint))
            {
                req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
                req.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
                req.Headers.TryAddWithoutValidation("x-xai-token-auth", "xai-grok-cli");
                req.Headers.TryAddWithoutValidation("User-Agent", "grok-cli/1.0.97");

                using (var resp = await SharedHttp.SendAsync(req).ConfigureAwait(false))
                {
                    string body = await resp.Content.ReadAsStringAsync().ConfigureAwait(false);
                    return Tuple.Create(resp.StatusCode, body);
                }
            }
        }

        private static async Task<Tuple<string, string, string>> TryFetchUserInfoAsync(string accessToken)
        {
            try
            {
                using (var req = new HttpRequestMessage(HttpMethod.Get, GrokUserInfoEndpoint))
                {
                    req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
                    req.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
                    using (var resp = await SharedHttp.SendAsync(req).ConfigureAwait(false))
                    {
                        if (!resp.IsSuccessStatusCode) return null;
                        string body = await resp.Content.ReadAsStringAsync().ConfigureAwait(false);
                        var dict = JsonUtil.DeserializeDict(body);
                        return Tuple.Create(
                            JsonUtil.GetString(dict, "email"),
                            JsonUtil.GetString(dict, "name"),
                            JsonUtil.GetString(dict, "sub"));
                    }
                }
            }
            catch
            {
                return null;
            }
        }

        public static string MergeRefreshedTokenIntoAuthJson(
            string existingAuthJson,
            string newAccess,
            string newRefresh,
            string newId,
            long? expiresInSec)
        {
            Dictionary<string, object> merged;
            try { merged = JsonUtil.DeserializeDict(existingAuthJson) ?? new Dictionary<string, object>(); }
            catch { merged = new Dictionary<string, object>(); }

            var found = FindCredentialEntry(merged);
            var target = found.Item2 ?? merged;

            if (target.ContainsKey("key") && !target.ContainsKey("access_token"))
                target["key"] = newAccess;
            else
                target["access_token"] = newAccess;

            if (!string.IsNullOrEmpty(newRefresh))
            {
                if (target.ContainsKey("refreshToken") && !target.ContainsKey("refresh_token"))
                    target["refreshToken"] = newRefresh;
                else
                    target["refresh_token"] = newRefresh;
            }
            if (!string.IsNullOrEmpty(newId))
                target["id_token"] = newId;

            if (expiresInSec.HasValue && expiresInSec.Value > 0)
            {
                long expSec = JsonUtil.UnixNowSec() + expiresInSec.Value;
                object oldExp = GetRaw(target, "expires_at");
                if (oldExp is string)
                {
                    target["expires_at"] = DateTime.UtcNow.AddSeconds(expiresInSec.Value).ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture);
                }
                else
                {
                    target["expires_in"] = expiresInSec.Value;
                    target["expires_at"] = expSec;
                }
            }
            target["last_refresh"] = DateTime.UtcNow.ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture);
            return JsonUtil.Serialize(merged);
        }

        private static async Task<string> TryRefreshTokenAsync(string refreshToken, string existingAuthJson, string clientId = null)
        {
            try
            {
                string effectiveClientId = !string.IsNullOrWhiteSpace(clientId) ? clientId : GrokOAuthClientId;
                var form = new List<KeyValuePair<string, string>>
                {
                    new KeyValuePair<string, string>("grant_type", "refresh_token"),
                    new KeyValuePair<string, string>("client_id", effectiveClientId),
                    new KeyValuePair<string, string>("refresh_token", refreshToken)
                };
                using (var req = new HttpRequestMessage(HttpMethod.Post, GrokTokenEndpoint))
                {
                    req.Content = new FormUrlEncodedContent(form);
                    req.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
                    using (var resp = await SharedHttp.SendAsync(req).ConfigureAwait(false))
                    {
                        if (!resp.IsSuccessStatusCode) return null;
                        string body = await resp.Content.ReadAsStringAsync().ConfigureAwait(false);
                        var tokenResp = JsonUtil.DeserializeDict(body);
                        string newAccess = JsonUtil.GetString(tokenResp, "access_token");
                        if (string.IsNullOrEmpty(newAccess)) return null;

                        string newRefresh = JsonUtil.GetString(tokenResp, "refresh_token");
                        string newId = JsonUtil.GetString(tokenResp, "id_token");
                        long? expiresIn = JsonUtil.GetNullableLong(tokenResp, "expires_in");
                        return MergeRefreshedTokenIntoAuthJson(existingAuthJson, newAccess, newRefresh, newId, expiresIn);
                    }
                }
            }
            catch
            {
                return null;
            }
        }

        public static Tuple<AccountUsageSnapshot, string> ParseGrokBillingSnapshot(string json, long nowMs, string fallbackPlan = null)
        {
            var root = JsonUtil.DeserializeDict(json);
            if (root == null)
                throw new InvalidOperationException("Grok billing API returned an empty response.");

            var cfg = JsonUtil.GetDict(root, "config") ?? root;
            var period = JsonUtil.GetDict(cfg, "currentPeriod") ?? JsonUtil.GetDict(cfg, "current_period");

            string periodType = FirstNonEmpty(
                JsonUtil.GetString(period, "type"),
                JsonUtil.GetString(cfg, "periodType"),
                "USAGE_PERIOD_TYPE_WEEKLY");
            string periodStart = FirstNonEmpty(JsonUtil.GetString(period, "start"), JsonUtil.GetString(period, "startTime"));
            string periodEnd = FirstNonEmpty(JsonUtil.GetString(period, "end"), JsonUtil.GetString(period, "endTime"));

            long? startSec = TryParseTimestampSec(periodStart);
            long? endSec = TryParseTimestampSec(periodEnd);

            long windowMins = 10080;
            string ptUpper = (periodType ?? "").ToUpperInvariant();
            if (ptUpper.Contains("MONTH")) windowMins = 43200;
            else if (ptUpper.Contains("DAY")) windowMins = 1440;
            else if (ptUpper.Contains("WEEK")) windowMins = 10080;
            else if (startSec.HasValue && endSec.HasValue && endSec.Value > startSec.Value)
            {
                windowMins = Math.Max(60, (long)Math.Round((endSec.Value - startSec.Value) / 60.0));
            }

            var productUsage = new List<GrokProductUsage>();
            object rawProducts;
            if ((cfg.TryGetValue("productUsage", out rawProducts) || cfg.TryGetValue("product_usage", out rawProducts))
                && rawProducts is IEnumerable && !(rawProducts is string))
            {
                foreach (var item in (IEnumerable)rawProducts)
                {
                    var d = item as Dictionary<string, object>;
                    if (d == null) continue;
                    string prod = FirstNonEmpty(JsonUtil.GetString(d, "product"), JsonUtil.GetString(d, "name"));
                    double? pct = TryReadDouble(d, "usagePercent") ?? TryReadDouble(d, "usage_percent") ?? TryReadDouble(d, "percent");
                    if (!string.IsNullOrEmpty(prod))
                    {
                        productUsage.Add(new GrokProductUsage
                        {
                            product = prod,
                            usagePercent = Scoring.ClampPercent(pct ?? 0)
                        });
                    }
                }
            }
            productUsage.Sort(delegate (GrokProductUsage a, GrokProductUsage b) { return b.usagePercent.CompareTo(a.usagePercent); });

            double? onDemandCap = TryReadNumericOrVal(cfg, "onDemandCap") ?? TryReadNumericOrVal(cfg, "on_demand_cap");
            double? onDemandUsed = TryReadNumericOrVal(cfg, "onDemandUsed") ?? TryReadNumericOrVal(cfg, "on_demand_used");
            double? prepaidBalance = TryReadNumericOrVal(cfg, "prepaidBalance") ?? TryReadNumericOrVal(cfg, "prepaid_balance");

            double? rawPct = TryReadDouble(cfg, "creditUsagePercent")
                ?? TryReadDouble(cfg, "credit_usage_percent")
                ?? TryReadDouble(cfg, "usagePercent")
                ?? TryReadDouble(cfg, "totalPercentUsed");

            int usedPercent;
            if (rawPct.HasValue)
            {
                usedPercent = Scoring.ClampPercent(rawPct.Value);
            }
            else if (productUsage.Count > 0)
            {
                usedPercent = Scoring.ClampPercent(productUsage.Sum(p => p.usagePercent));
            }
            else if (onDemandCap.HasValue && onDemandCap.Value > 0 && onDemandUsed.HasValue && onDemandUsed.Value > 0)
            {
                usedPercent = Scoring.ClampPercent((onDemandUsed.Value / onDemandCap.Value) * 100.0);
            }
            else
            {
                usedPercent = 0;
            }

            bool isUnified = JsonUtil.GetBool(cfg, "isUnifiedBillingUser") || JsonUtil.GetBool(cfg, "is_unified_billing_user");
            string planRaw = FirstNonEmpty(
                JsonUtil.GetString(cfg, "tier"),
                JsonUtil.GetString(cfg, "plan"),
                JsonUtil.GetString(cfg, "planType"),
                JsonUtil.GetString(cfg, "subscriptionTier"),
                JsonUtil.GetString(root, "tier"),
                JsonUtil.GetString(root, "plan"),
                fallbackPlan);
            string normPlan = NormalizeGrokPlanType(planRaw, isUnified || period != null);

            var grokSnap = new GrokUsageSnapshot
            {
                periodType = periodType,
                periodStart = periodStart,
                periodEnd = periodEnd,
                resetsAt = endSec,
                creditUsagePercent = usedPercent,
                productUsage = productUsage,
                onDemandCap = onDemandCap,
                onDemandUsed = onDemandUsed,
                prepaidBalance = prepaidBalance,
                isUnifiedBillingUser = isUnified,
                rawBillingSource = "cli-chat-proxy.grok.com/v1/billing"
            };

            CreditsSnapshot credits = null;
            if (prepaidBalance.HasValue && prepaidBalance.Value > 0)
            {
                credits = new CreditsSnapshot
                {
                    hasCredits = true,
                    unlimited = false,
                    balance = prepaidBalance.Value.ToString("0.00", CultureInfo.InvariantCulture)
                };
            }

            var rl = new RateLimitSnapshot
            {
                limitId = "grok",
                limitName = "Unified Weekly Pool",
                primary = null,
                secondary = new RateLimitWindow
                {
                    usedPercent = usedPercent,
                    windowDurationMins = windowMins,
                    resetsAt = endSec
                },
                credits = credits,
                planType = normPlan
            };

            var snap = new AccountUsageSnapshot
            {
                fetchedAt = nowMs,
                rateLimits = rl,
                grokUsage = grokSnap
            };

            return Tuple.Create(snap, normPlan);
        }

        private static double? TryReadDouble(Dictionary<string, object> dict, string key)
        {
            if (dict == null) return null;
            object val;
            if (!dict.TryGetValue(key, out val) || val == null) return null;
            try { return Convert.ToDouble(val, CultureInfo.InvariantCulture); }
            catch { return null; }
        }

        private static double? TryReadNumericOrVal(Dictionary<string, object> dict, string key)
        {
            if (dict == null) return null;
            object val;
            if (!dict.TryGetValue(key, out val) || val == null) return null;
            var nested = val as Dictionary<string, object>;
            if (nested != null)
            {
                return TryReadDouble(nested, "val")
                    ?? TryReadDouble(nested, "value")
                    ?? TryReadDouble(nested, "amount");
            }
            try { return Convert.ToDouble(val, CultureInfo.InvariantCulture); }
            catch { return null; }
        }
    }
}
