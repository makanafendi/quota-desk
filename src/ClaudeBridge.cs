using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Threading.Tasks;

namespace CodexUsage
{
    public sealed class ClaudeLiveResult
    {
        public string Email { get; set; }
        public string PlanType { get; set; }
        public AccountUsageSnapshot Snapshot { get; set; }
    }

    public static class ClaudeBridge
    {
        public const string UsageUrl = "https://api.anthropic.com/api/oauth/usage";
        public const string TokenUrl = "https://platform.claude.com/v1/oauth/token";
        public const string ClientId = "9d1c250a-e61b-44d9-88ed-5944d1962f5e";
        public const string OauthBeta = "oauth-2025-04-20";
        public const string DownloadUrl = "https://claude.ai/download";

        private static readonly HttpClient Http = CreateClient();

        private sealed class OauthTokens
        {
            public string AccessToken;
            public string RefreshToken;
            public long? ExpiresAtMs;
        }

        private static HttpClient CreateClient()
        {
            try { ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12; } catch { }
            var client = new HttpClient();
            client.Timeout = TimeSpan.FromSeconds(20);
            return client;
        }

        public static string GetCredentialsPath()
        {
            string home = Environment.GetEnvironmentVariable("CLAUDE_CONFIG_DIR");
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
                string output = RunCapture(exe, "--version", 8000);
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

        public static async Task<ClaudeLiveResult> FetchLiveAsync(string customPath)
        {
            if (FindClaudeExecutable(customPath) == null)
                throw new InvalidOperationException("Claude Code was not found. Install it from claude.ai/download, then sign in.");

            string credPath = GetCredentialsPath();
            if (!File.Exists(credPath))
                throw new InvalidOperationException("Claude is not signed in on this PC. Open Claude Code and sign in, then sync again.");

            var tokens = ReadTokens(credPath);
            if (string.IsNullOrEmpty(tokens.AccessToken))
                throw new InvalidOperationException("Claude sign-in has no access token. Sign in again in Claude Code.");

            if (tokens.ExpiresAtMs.HasValue && tokens.ExpiresAtMs.Value <= JsonUtil.UnixNowMs() + 60000L)
                tokens = await RefreshTokensAsync(credPath, tokens).ConfigureAwait(false);

            HttpStatusCode status;
            string body;
            var first = await RequestUsageAsync(tokens.AccessToken).ConfigureAwait(false);
            status = first.Item1;
            body = first.Item2;
            if (status == HttpStatusCode.Unauthorized && !string.IsNullOrEmpty(tokens.RefreshToken))
            {
                tokens = await RefreshTokensAsync(credPath, tokens).ConfigureAwait(false);
                var second = await RequestUsageAsync(tokens.AccessToken).ConfigureAwait(false);
                status = second.Item1;
                body = second.Item2;
            }
            if (status != HttpStatusCode.OK)
                throw new InvalidOperationException("Claude quota could not be read (HTTP " + (int)status + "). Sign in again in Claude Code if this keeps happening.");

            string email = null;
            string plan = "pro";
            try
            {
                var identity = ReadIdentity(customPath);
                if (identity != null)
                {
                    email = identity.Item1;
                    if (!string.IsNullOrEmpty(identity.Item2)) plan = identity.Item2;
                }
            }
            catch { }

            return new ClaudeLiveResult
            {
                Email = email,
                PlanType = NormalizePlan(plan),
                Snapshot = ParseUsageJson(body, JsonUtil.UnixNowMs())
            };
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

        private static string NormalizePlan(string raw)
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

        private static OauthTokens ReadTokens(string credPath)
        {
            var root = JsonUtil.DeserializeDict(File.ReadAllText(credPath, Encoding.UTF8));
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
                ExpiresAtMs = expires
            };
        }

        private static async Task<OauthTokens> RefreshTokensAsync(string credPath, OauthTokens current)
        {
            if (current == null || string.IsNullOrEmpty(current.RefreshToken))
                throw new InvalidOperationException("Claude sign-in expired. Open Claude Code and sign in again.");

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
                        throw new InvalidOperationException("Claude sign-in could not be renewed. Open Claude Code and sign in again.");

                    var dict = JsonUtil.DeserializeDict(body);
                    string access = JsonUtil.GetString(dict, "access_token");
                    if (string.IsNullOrEmpty(access))
                        throw new InvalidOperationException("Claude sign-in could not be renewed. Open Claude Code and sign in again.");
                    string refresh = JsonUtil.GetString(dict, "refresh_token");
                    long? expiresIn = JsonUtil.GetNullableLong(dict, "expires_in");
                    long expiresAt = JsonUtil.UnixNowMs() + ((expiresIn.HasValue ? expiresIn.Value : 3600L) * 1000L);

                    WriteTokens(credPath, access, string.IsNullOrEmpty(refresh) ? current.RefreshToken : refresh, expiresAt);
                    return new OauthTokens
                    {
                        AccessToken = access,
                        RefreshToken = string.IsNullOrEmpty(refresh) ? current.RefreshToken : refresh,
                        ExpiresAtMs = expiresAt
                    };
                }
            }
        }

        private static void WriteTokens(string credPath, string access, string refresh, long expiresAtMs)
        {
            var root = JsonUtil.DeserializeDict(File.ReadAllText(credPath, Encoding.UTF8));
            if (root == null) root = new Dictionary<string, object>();
            var oauth = JsonUtil.GetDict(root, "claudeAiOauth");
            bool nested = oauth != null;
            if (!nested) oauth = root;

            oauth["accessToken"] = access;
            oauth["refreshToken"] = refresh;
            oauth["expiresAt"] = expiresAtMs;
            if (nested) root["claudeAiOauth"] = oauth;

            ActiveAuth.AtomicWriteFile(credPath, JsonUtil.Serialize(root));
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

        private static Tuple<string, string> ReadIdentity(string customPath)
        {
            string exe = FindClaudeExecutable(customPath);
            if (exe == null) return null;
            string json = RunCapture(exe, "auth status --json", 12000);
            var dict = JsonUtil.DeserializeDict(json);
            if (dict == null) return null;
            return Tuple.Create(JsonUtil.GetString(dict, "email"), JsonUtil.GetString(dict, "subscriptionType"));
        }

        private static string RunCapture(string exe, string args, int timeoutMs)
        {
            var psi = new ProcessStartInfo(exe, args)
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            };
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
