using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace CodexUsage
{
    public sealed class ClaudeLiveResult
    {
        public string Email { get; set; }
        public string PlanType { get; set; }
        public AccountUsageSnapshot Snapshot { get; set; }
    }

    public sealed class ClaudeAuthMetadata
    {
        public bool HasTokens { get; set; }
        public string Email { get; set; }
        public string PlanType { get; set; }
        public string TokenFingerprint { get; set; }
        public long? ExpiresAtMs { get; set; }
    }

    public sealed class ClaudeLoginHandle
    {
        public string LoginId;
        public string AuthUrl;
        public string VerificationUrl;
        public string UserCode;
        public Task<LoginCompletionOutcome> Completion;
        public Func<Task> CancelAsync;
        public Action Close;
    }

    public static class ClaudeBridge
    {
        public const string UsageUrl = "https://api.anthropic.com/api/oauth/usage";
        public const string TokenUrl = "https://platform.claude.com/v1/oauth/token";
        public const string ClientId = "9d1c250a-e61b-44d9-88ed-5944d1962f5e";
        public const string OauthBeta = "oauth-2025-04-20";
        public const string DownloadUrl = "https://claude.ai/download";

        private static readonly Regex UrlRegex = new Regex(@"https://[^\s""'<>]+", RegexOptions.IgnoreCase | RegexOptions.Compiled);
        private static readonly HttpClient Http = CreateClient();

        private sealed class OauthTokens
        {
            public string AccessToken;
            public string RefreshToken;
            public long? ExpiresAtMs;
            public string Email;
            public string PlanType;
        }

        private static HttpClient CreateClient()
        {
            try { ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12; } catch { }
            var client = new HttpClient();
            client.Timeout = TimeSpan.FromSeconds(20);
            return client;
        }

        public static string GetCredentialsPath(string configDirOverride = null)
        {
            string home = !string.IsNullOrWhiteSpace(configDirOverride)
                ? configDirOverride.Trim()
                : Environment.GetEnvironmentVariable("CLAUDE_CONFIG_DIR");
            if (string.IsNullOrWhiteSpace(home))
            {
                home = Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
                    ".claude");
            }
            return Path.Combine(home, ".credentials.json");
        }

        public static string FindClaudeExecutable(string customPath)
        {
            if (!string.IsNullOrWhiteSpace(customPath) && File.Exists(customPath.Trim()))
                return customPath.Trim();

            string appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
            string localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            string user = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            string[] candidates = new[]
            {
                Path.Combine(appData, "npm", "node_modules", "@anthropic-ai", "claude-code", "bin", "claude.exe"),
                Path.Combine(user, ".local", "bin", "claude.exe"),
                Path.Combine(user, ".claude", "local", "claude.exe"),
                Path.Combine(localAppData, "Programs", "claude", "claude.exe"),
                Path.Combine(localAppData, "Microsoft", "WinGet", "Links", "claude.exe")
            };
            foreach (var cand in candidates)
            {
                if (File.Exists(cand)) return cand;
            }

            try
            {
                var psi = new ProcessStartInfo("where.exe", "claude")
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
                            return line;
                    }
                }
            }
            catch { }

            return null;
        }

        public static CodexBinaryInfo InspectClaudeBinary(string customPath)
        {
            string exe = FindClaudeExecutable(customPath);
            if (exe == null)
            {
                return new CodexBinaryInfo
                {
                    found = false,
                    error = "Claude Code was not found. Install it from claude.ai/download, then sign in."
                };
            }

            string version = "Claude";
            try
            {
                string output = RunCapture(exe, "--version", 8000, null);
                if (!string.IsNullOrWhiteSpace(output)) version = output.Trim();
            }
            catch { }

            return new CodexBinaryInfo
            {
                found = true,
                path = exe,
                version = version
            };
        }

        public static string ComputeTokenFingerprint(string refreshToken, string accessToken)
        {
            string seed = !string.IsNullOrEmpty(refreshToken) ? ("rt:" + refreshToken) : (!string.IsNullOrEmpty(accessToken) ? ("at:" + accessToken) : null);
            if (string.IsNullOrEmpty(seed)) return null;
            using (var sha = SHA256.Create())
            {
                byte[] hash = sha.ComputeHash(Encoding.UTF8.GetBytes(seed));
                var sb = new StringBuilder(32);
                for (int i = 0; i < 16 && i < hash.Length; i++)
                    sb.Append(hash[i].ToString("x2"));
                return sb.ToString();
            }
        }

        public static ClaudeAuthMetadata ParseCredentialsMetadata(string credJsonText)
        {
            var meta = new ClaudeAuthMetadata { PlanType = "unknown" };
            if (string.IsNullOrWhiteSpace(credJsonText)) return meta;
            var tokens = ReadTokensFromText(credJsonText);
            meta.HasTokens = !string.IsNullOrEmpty(tokens.AccessToken) || !string.IsNullOrEmpty(tokens.RefreshToken);
            meta.Email = tokens.Email;
            meta.PlanType = !string.IsNullOrEmpty(tokens.PlanType) ? NormalizePlan(tokens.PlanType) : "unknown";
            meta.ExpiresAtMs = tokens.ExpiresAtMs;
            meta.TokenFingerprint = ComputeTokenFingerprint(tokens.RefreshToken, tokens.AccessToken);
            return meta;
        }

        public static ActiveClaudeStatus ReadActiveClaudeAuth(string credPath, IEnumerable<AccountRecord> accounts)
        {
            var st = new ActiveClaudeStatus { exists = false };
            if (string.IsNullOrEmpty(credPath) || !File.Exists(credPath)) return st;

            try
            {
                string raw = File.ReadAllText(credPath, Encoding.UTF8);
                var meta = ParseCredentialsMetadata(raw);
                if (!meta.HasTokens) return st;

                st.exists = true;
                st.email = meta.Email;
                st.planType = meta.PlanType;
                st.tokenFingerprint = meta.TokenFingerprint;

                if (accounts != null)
                {
                    foreach (var acc in accounts)
                    {
                        if (acc == null || Providers.Normalize(acc.provider) != Providers.Claude) continue;
                        if (!string.IsNullOrEmpty(meta.TokenFingerprint) &&
                            !string.IsNullOrEmpty(acc.providerAccountId) &&
                            string.Equals(acc.providerAccountId, meta.TokenFingerprint, StringComparison.OrdinalIgnoreCase))
                        {
                            st.matchedAccountId = acc.id;
                            if (string.IsNullOrEmpty(st.email)) st.email = acc.email;
                            if (string.IsNullOrEmpty(st.planType) || st.planType == "unknown") st.planType = acc.planType;
                            break;
                        }
                        if (!string.IsNullOrEmpty(meta.Email) &&
                            !string.IsNullOrEmpty(acc.email) &&
                            string.Equals(acc.email, meta.Email, StringComparison.OrdinalIgnoreCase))
                        {
                            st.matchedAccountId = acc.id;
                            if (string.IsNullOrEmpty(st.planType) || st.planType == "unknown") st.planType = acc.planType;
                            break;
                        }
                    }
                }
            }
            catch { }

            return st;
        }

        public static AccountUsageSnapshot ParseUsageJson(string json, long nowMs)
        {
            var root = JsonUtil.DeserializeDict(json);
            if (root == null)
                throw new InvalidOperationException("Claude usage response was not valid JSON.");

            var snap = new AccountUsageSnapshot
            {
                fetchedAt = nowMs,
                rateLimits = new RateLimitSnapshot
                {
                    limitId = "claude",
                    limitName = "Claude",
                    primary = ReadWindow(JsonUtil.GetDict(root, "five_hour"), 300),
                    secondary = ReadWindow(JsonUtil.GetDict(root, "seven_day"), 10080),
                    planType = "claude"
                },
                rateLimitsByLimitId = new Dictionary<string, RateLimitSnapshot>()
            };
            snap.rateLimitsByLimitId["claude"] = snap.rateLimits;

            AddExtraWindow(snap, "opus", "Opus weekly", JsonUtil.GetDict(root, "seven_day_opus"));
            AddExtraWindow(snap, "sonnet", "Sonnet weekly", JsonUtil.GetDict(root, "seven_day_sonnet"));
            return snap;
        }

        public static async Task<Tuple<ClaudeLiveResult, string>> FetchLiveForCredentialsJsonAsync(
            string credJsonText,
            string customPath,
            string knownEmail = null,
            string knownPlan = null,
            string identityConfigDir = null)
        {
            if (string.IsNullOrWhiteSpace(credJsonText))
                throw new InvalidOperationException("No Claude credentials are stored for this account. Re-authenticate first.");

            var tokens = ReadTokensFromText(credJsonText);
            if (string.IsNullOrEmpty(tokens.AccessToken))
                throw new InvalidOperationException("Claude sign-in has no access token. Sign in again.");

            string updatedJson = null;
            if (tokens.ExpiresAtMs.HasValue && tokens.ExpiresAtMs.Value <= JsonUtil.UnixNowMs() + 60000L && !string.IsNullOrEmpty(tokens.RefreshToken))
            {
                var refreshed = await RefreshTokensInJsonAsync(credJsonText, tokens).ConfigureAwait(false);
                tokens = refreshed.Item1;
                updatedJson = refreshed.Item2;
            }

            var first = await RequestUsageAsync(tokens.AccessToken).ConfigureAwait(false);
            HttpStatusCode status = first.Item1;
            string body = first.Item2;
            if (status == HttpStatusCode.Unauthorized && !string.IsNullOrEmpty(tokens.RefreshToken))
            {
                var refreshed = await RefreshTokensInJsonAsync(updatedJson ?? credJsonText, tokens).ConfigureAwait(false);
                tokens = refreshed.Item1;
                updatedJson = refreshed.Item2;
                var second = await RequestUsageAsync(tokens.AccessToken).ConfigureAwait(false);
                status = second.Item1;
                body = second.Item2;
            }
            if (status == HttpStatusCode.Unauthorized || status == HttpStatusCode.Forbidden)
                throw new InvalidOperationException("Claude auth expired or unauthorized (HTTP " + (int)status + "). Please re-authenticate.");
            if (status != HttpStatusCode.OK)
                throw new InvalidOperationException("Claude quota could not be read (HTTP " + (int)status + "). Sign in again if this keeps happening.");

            string email = First(knownEmail, tokens.Email);
            string plan = !string.IsNullOrEmpty(tokens.PlanType) ? tokens.PlanType : (!string.IsNullOrEmpty(knownPlan) ? knownPlan : "pro");
            if (string.IsNullOrEmpty(email) || string.IsNullOrEmpty(knownPlan) || knownPlan == "unknown")
            {
                try
                {
                    var identity = ReadIdentity(customPath, identityConfigDir);
                    if (identity != null)
                    {
                        if (string.IsNullOrEmpty(email) && !string.IsNullOrEmpty(identity.Item1)) email = identity.Item1;
                        if (!string.IsNullOrEmpty(identity.Item2)) plan = identity.Item2;
                    }
                }
                catch { }
            }

            var res = new ClaudeLiveResult
            {
                Email = email,
                PlanType = NormalizePlan(plan),
                Snapshot = ParseUsageJson(body, JsonUtil.UnixNowMs())
            };
            return Tuple.Create(res, updatedJson);
        }

        public static async Task<ClaudeLiveResult> FetchLiveAsync(string customPath)
        {
            if (FindClaudeExecutable(customPath) == null)
                throw new InvalidOperationException("Claude Code was not found. Install it from claude.ai/download, then sign in.");

            string credPath = GetCredentialsPath();
            if (!File.Exists(credPath))
                throw new InvalidOperationException("Claude is not signed in on this PC. Open Claude Code and sign in, then sync again.");

            string credJson = File.ReadAllText(credPath, Encoding.UTF8);
            string configDir = Path.GetDirectoryName(credPath);
            var pair = await FetchLiveForCredentialsJsonAsync(credJson, customPath, null, null, configDir).ConfigureAwait(false);
            if (!string.IsNullOrEmpty(pair.Item2))
            {
                try { ActiveAuth.AtomicWriteFile(credPath, pair.Item2); } catch { }
            }
            return pair.Item1;
        }

        public static Task<ClaudeLoginHandle> StartClaudeLoginSessionAsync(string claudeExe, string claudeConfigDir)
        {
            return Task.Run(delegate
            {
                if (string.IsNullOrEmpty(claudeExe) || !File.Exists(claudeExe))
                    throw new InvalidOperationException("Claude Code CLI (claude.exe) was not found.");

                Directory.CreateDirectory(claudeConfigDir);
                var psi = new ProcessStartInfo(claudeExe, "auth login --claudeai")
                {
                    UseShellExecute = false,
                    RedirectStandardInput = true,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    CreateNoWindow = true,
                    StandardOutputEncoding = Encoding.UTF8,
                    StandardErrorEncoding = Encoding.UTF8
                };
                psi.EnvironmentVariables["CLAUDE_CONFIG_DIR"] = claudeConfigDir;

                var proc = Process.Start(psi);
                if (proc == null)
                    throw new InvalidOperationException("Failed to launch Claude auth login.");

                try { proc.StandardInput.Close(); } catch { }

                var urlTcs = new TaskCompletionSource<string>();
                var completionTcs = new TaskCompletionSource<LoginCompletionOutcome>();
                int cancelled = 0;

                Action<string> scanUrl = delegate (string line)
                {
                    if (string.IsNullOrWhiteSpace(line)) return;
                    var m = UrlRegex.Match(line);
                    if (m.Success)
                        urlTcs.TrySetResult(m.Value.TrimEnd('.', ',', ';', ')'));
                };

                Task.Run(async delegate
                {
                    try
                    {
                        var rOut = Task.Run(async delegate
                        {
                            string line;
                            while ((line = await proc.StandardOutput.ReadLineAsync().ConfigureAwait(false)) != null)
                                scanUrl(line);
                        });
                        var rErr = Task.Run(async delegate
                        {
                            string line;
                            while ((line = await proc.StandardError.ReadLineAsync().ConfigureAwait(false)) != null)
                                scanUrl(line);
                        });

                        await Task.WhenAll(rOut, rErr).ConfigureAwait(false);
                        proc.WaitForExit(15000);
                        urlTcs.TrySetResult(null);

                        if (Volatile.Read(ref cancelled) != 0)
                        {
                            completionTcs.TrySetResult(new LoginCompletionOutcome { Success = false, Error = "Cancelled" });
                            return;
                        }

                        string credFile = Path.Combine(claudeConfigDir, ".credentials.json");
                        if (proc.ExitCode == 0 && File.Exists(credFile))
                        {
                            completionTcs.TrySetResult(new LoginCompletionOutcome { Success = true });
                        }
                        else if (File.Exists(credFile))
                        {
                            completionTcs.TrySetResult(new LoginCompletionOutcome { Success = true });
                        }
                        else
                        {
                            completionTcs.TrySetResult(new LoginCompletionOutcome
                            {
                                Success = false,
                                Error = "Claude sign-in exited with code " + proc.ExitCode + "."
                            });
                        }
                    }
                    catch (Exception ex)
                    {
                        urlTcs.TrySetResult(null);
                        completionTcs.TrySetResult(new LoginCompletionOutcome { Success = false, Error = ex.Message });
                    }
                });

                using (var waitUrlTimeout = Task.Delay(2500))
                {
                    Task.WhenAny(urlTcs.Task, waitUrlTimeout).GetAwaiter().GetResult();
                }

                string capturedUrl = urlTcs.Task.IsCompleted ? urlTcs.Task.Result : null;

                return new ClaudeLoginHandle
                {
                    LoginId = Guid.NewGuid().ToString("N"),
                    AuthUrl = capturedUrl,
                    Completion = completionTcs.Task,
                    CancelAsync = delegate
                    {
                        Interlocked.Exchange(ref cancelled, 1);
                        try { if (!proc.HasExited) proc.Kill(); } catch { }
                        completionTcs.TrySetResult(new LoginCompletionOutcome { Success = false, Error = "Cancelled" });
                        return Task.FromResult(0);
                    },
                    Close = delegate
                    {
                        try { if (!proc.HasExited) proc.Kill(); } catch { }
                        try { proc.Dispose(); } catch { }
                    }
                };
            });
        }

        public static Tuple<string, string> ReadIdentity(string customPath, string configDirOverride = null)
        {
            string exe = FindClaudeExecutable(customPath);
            if (exe == null) return null;
            string json = RunCapture(exe, "auth status --json", 12000, configDirOverride);
            var dict = JsonUtil.DeserializeDict(json);
            if (dict == null) return null;
            return Tuple.Create(JsonUtil.GetString(dict, "email"), JsonUtil.GetString(dict, "subscriptionType"));
        }

        private static void AddExtraWindow(AccountUsageSnapshot snap, string id, string name, Dictionary<string, object> window)
        {
            var parsed = ReadWindow(window, 10080);
            if (parsed == null) return;
            snap.rateLimitsByLimitId[id] = new RateLimitSnapshot
            {
                limitId = id,
                limitName = name,
                secondary = parsed,
                planType = "claude"
            };
        }

        private static RateLimitWindow ReadWindow(Dictionary<string, object> window, long durationMins)
        {
            if (window == null) return null;
            double? usedRaw = ReadDouble(window, "utilization");
            if (!usedRaw.HasValue) usedRaw = ReadDouble(window, "used_percentage");
            if (!usedRaw.HasValue) return null;

            int used = Scoring.ClampPercent(usedRaw.Value);
            return new RateLimitWindow
            {
                usedPercent = used,
                windowDurationMins = durationMins,
                resetsAt = ReadResetSec(window)
            };
        }

        private static long? ReadResetSec(Dictionary<string, object> window)
        {
            string text = JsonUtil.GetString(window, "resets_at");
            if (string.IsNullOrWhiteSpace(text))
            {
                long? unix = JsonUtil.GetNullableLong(window, "resets_at");
                if (!unix.HasValue) return null;
                return unix.Value > 100000000000L ? unix.Value / 1000L : unix.Value;
            }

            DateTime parsed;
            if (DateTime.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out parsed))
            {
                var epoch = new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc);
                return (long)(parsed.ToUniversalTime() - epoch).TotalSeconds;
            }
            return null;
        }

        private static double? ReadDouble(Dictionary<string, object> dict, string key)
        {
            if (dict == null || !dict.ContainsKey(key) || dict[key] == null) return null;
            try { return Convert.ToDouble(dict[key], CultureInfo.InvariantCulture); }
            catch { return null; }
        }

        public static string NormalizePlan(string raw)
        {
            if (string.IsNullOrWhiteSpace(raw)) return "pro";
            string low = raw.Trim().ToLowerInvariant();
            if (low.Contains("max")) return "max";
            if (low.Contains("team")) return "team";
            if (low.Contains("enterprise")) return "enterprise";
            if (low.Contains("pro")) return "pro";
            if (low.Contains("free")) return "free";
            return low;
        }

        private static OauthTokens ReadTokensFromText(string rawJson)
        {
            var root = JsonUtil.DeserializeDict(rawJson);
            var oauth = root != null ? JsonUtil.GetDict(root, "claudeAiOauth") : null;
            if (oauth == null) oauth = root;
            if (oauth == null) return new OauthTokens();

            long? expires = JsonUtil.GetNullableLong(oauth, "expiresAt");
            if (!expires.HasValue) expires = JsonUtil.GetNullableLong(oauth, "expires_at");
            if (expires.HasValue && expires.Value > 0 && expires.Value < 100000000000L)
                expires = expires.Value * 1000L;

            return new OauthTokens
            {
                AccessToken = First(JsonUtil.GetString(oauth, "accessToken"), JsonUtil.GetString(oauth, "access_token")),
                RefreshToken = First(JsonUtil.GetString(oauth, "refreshToken"), JsonUtil.GetString(oauth, "refresh_token")),
                ExpiresAtMs = expires,
                Email = First(JsonUtil.GetString(root, "email"), JsonUtil.GetString(oauth, "email")),
                PlanType = First(JsonUtil.GetString(oauth, "subscriptionType"), JsonUtil.GetString(root, "subscriptionType"))
            };
        }

        private static async Task<Tuple<OauthTokens, string>> RefreshTokensInJsonAsync(string credJsonText, OauthTokens current)
        {
            if (current == null || string.IsNullOrEmpty(current.RefreshToken))
                throw new InvalidOperationException("Claude sign-in expired. Please re-authenticate.");

            var payload = new Dictionary<string, object>
            {
                { "grant_type", "refresh_token" },
                { "refresh_token", current.RefreshToken },
                { "client_id", ClientId }
            };
            string json = JsonUtil.Serialize(payload);
            using (var req = new HttpRequestMessage(HttpMethod.Post, TokenUrl))
            {
                req.Content = new StringContent(json, Encoding.UTF8, "application/json");
                req.Headers.TryAddWithoutValidation("User-Agent", "claude-code/2.1.80");
                using (var resp = await Http.SendAsync(req).ConfigureAwait(false))
                {
                    string body = await resp.Content.ReadAsStringAsync().ConfigureAwait(false);
                    if (!resp.IsSuccessStatusCode)
                        throw new InvalidOperationException("Claude sign-in could not be renewed. Please re-authenticate.");

                    var dict = JsonUtil.DeserializeDict(body);
                    string access = JsonUtil.GetString(dict, "access_token");
                    if (string.IsNullOrEmpty(access))
                        throw new InvalidOperationException("Claude sign-in could not be renewed. Please re-authenticate.");
                    string refresh = JsonUtil.GetString(dict, "refresh_token");
                    string effectiveRefresh = string.IsNullOrEmpty(refresh) ? current.RefreshToken : refresh;
                    long? expiresIn = JsonUtil.GetNullableLong(dict, "expires_in");
                    long expiresAt = JsonUtil.UnixNowMs() + ((expiresIn.HasValue ? expiresIn.Value : 3600L) * 1000L);

                    string updatedJson = RewriteTokensJson(credJsonText, access, effectiveRefresh, expiresAt);
                    var nextTokens = new OauthTokens
                    {
                        AccessToken = access,
                        RefreshToken = effectiveRefresh,
                        ExpiresAtMs = expiresAt,
                        Email = current.Email,
                        PlanType = current.PlanType
                    };
                    return Tuple.Create(nextTokens, updatedJson);
                }
            }
        }

        private static string RewriteTokensJson(string credJsonText, string access, string refresh, long expiresAtMs)
        {
            var root = JsonUtil.DeserializeDict(credJsonText);
            if (root == null) root = new Dictionary<string, object>();
            var oauth = JsonUtil.GetDict(root, "claudeAiOauth");
            bool nested = oauth != null;
            if (!nested) oauth = root;

            oauth["accessToken"] = access;
            oauth["refreshToken"] = refresh;
            oauth["expiresAt"] = expiresAtMs;
            if (nested) root["claudeAiOauth"] = oauth;

            return JsonUtil.Serialize(root);
        }

        private static async Task<Tuple<HttpStatusCode, string>> RequestUsageAsync(string accessToken)
        {
            using (var req = new HttpRequestMessage(HttpMethod.Get, UsageUrl))
            {
                req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
                req.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
                req.Headers.TryAddWithoutValidation("anthropic-beta", OauthBeta);
                req.Headers.TryAddWithoutValidation("User-Agent", "claude-code/2.1.80");
                using (var resp = await Http.SendAsync(req).ConfigureAwait(false))
                {
                    string body = await resp.Content.ReadAsStringAsync().ConfigureAwait(false);
                    return Tuple.Create(resp.StatusCode, body);
                }
            }
        }

        private static string RunCapture(string exe, string args, int timeoutMs, string configDirOverride)
        {
            var psi = new ProcessStartInfo(exe, args)
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            };
            if (!string.IsNullOrWhiteSpace(configDirOverride))
                psi.EnvironmentVariables["CLAUDE_CONFIG_DIR"] = configDirOverride.Trim();
            using (var proc = Process.Start(psi))
            {
                if (proc == null) return "";
                if (!proc.WaitForExit(timeoutMs))
                {
                    try { proc.Kill(); } catch { }
                    return "";
                }
                return proc.StandardOutput.ReadToEnd();
            }
        }

        private static string First(string a, string b)
        {
            return !string.IsNullOrEmpty(a) ? a : b;
        }
    }
}
