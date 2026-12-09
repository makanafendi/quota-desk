using System;
using System.Collections.Generic;
using System.Web.Script.Serialization;

namespace CodexUsage
{
    public sealed class RateLimitWindow
    {
        public int usedPercent { get; set; }
        public long? windowDurationMins { get; set; }
        public long? resetsAt { get; set; }
    }

    public sealed class CreditsSnapshot
    {
        public bool hasCredits { get; set; }
        public bool unlimited { get; set; }
        public string balance { get; set; }
    }

    public sealed class SpendControlLimitSnapshot
    {
        public string limit { get; set; }
        public string used { get; set; }
        public int remainingPercent { get; set; }
        public long resetsAt { get; set; }
    }

    public sealed class RateLimitResetCredit
    {
        public string id { get; set; }
        public string status { get; set; }
        public string resetType { get; set; }
        public long grantedAt { get; set; }
        public long? expiresAt { get; set; }
        public string title { get; set; }
        public string description { get; set; }
    }

    public sealed class RateLimitResetCreditsSummary
    {
        public long availableCount { get; set; }
        public List<RateLimitResetCredit> credits { get; set; }
    }

    public sealed class RateLimitSnapshot
    {
        public string limitId { get; set; }
        public string limitName { get; set; }
        public RateLimitWindow primary { get; set; }
        public RateLimitWindow secondary { get; set; }
        public CreditsSnapshot credits { get; set; }
        public SpendControlLimitSnapshot individualLimit { get; set; }
        public bool? spendControlReached { get; set; }
        public string planType { get; set; }
        public string rateLimitReachedType { get; set; }
    }

    public sealed class TokenUsageDailyBucket
    {
        public string startDate { get; set; }
        public long tokens { get; set; }
    }

    public sealed class TokenUsageSummary
    {
        public long? lifetimeTokens { get; set; }
        public long? peakDailyTokens { get; set; }
        public long? longestRunningTurnSec { get; set; }
        public long? currentStreakDays { get; set; }
        public long? longestStreakDays { get; set; }
    }

    public sealed class AccountTokenUsage
    {
        public TokenUsageSummary summary { get; set; }
        public List<TokenUsageDailyBucket> dailyUsageBuckets { get; set; }
    }

    public sealed class GrokProductUsage
    {
        public string product { get; set; }
        public int usagePercent { get; set; }
    }

    public sealed class GrokUsageSnapshot
    {
        public string periodType { get; set; }
        public string periodStart { get; set; }
        public string periodEnd { get; set; }
        public long? resetsAt { get; set; }
        public int creditUsagePercent { get; set; }
        public List<GrokProductUsage> productUsage { get; set; }
        public double? onDemandCap { get; set; }
        public double? onDemandUsed { get; set; }
        public double? prepaidBalance { get; set; }
        public bool isUnifiedBillingUser { get; set; }
        public string rawBillingSource { get; set; }
    }

    public sealed class AntigravityUsageSnapshot
    {
        public double? aiCreditsRemaining { get; set; }
        public bool useG1Credits { get; set; }
        public string updateSource { get; set; }
        public string rawPasteExcerpt { get; set; }
    }

    public sealed class AccountUsageSnapshot
    {
        public long fetchedAt { get; set; }
        public RateLimitSnapshot rateLimits { get; set; }
        public Dictionary<string, RateLimitSnapshot> rateLimitsByLimitId { get; set; }
        public RateLimitResetCreditsSummary rateLimitResetCredits { get; set; }
        public AccountTokenUsage tokenUsage { get; set; }
        public GrokUsageSnapshot grokUsage { get; set; }
        public AntigravityUsageSnapshot antigravityUsage { get; set; }
    }

    public static class AppRelease
    {
        public const string Version = "1.2.1";
        public const string GitHubOwner = "makanafendi";
        public const string GitHubRepo = "quota-desk";
    }

    public static class Providers
    {
        public const string Codex = "codex";
        public const string Grok = "grok";
        public const string Antigravity = "antigravity";
        public const string Claude = "claude";

        public static string Normalize(string raw)
        {
            if (string.IsNullOrWhiteSpace(raw)) return Codex;
            string s = raw.Trim().ToLowerInvariant();
            if (s == Grok || s == "cursor" || s == "cursor-grok" || s == "xai") return Grok;
            if (s == Antigravity || s == "agy" || s == "google") return Antigravity;
            if (s == Claude || s == "anthropic" || s == "claude-code") return Claude;
            return Codex;
        }
    }

    public sealed class AccountRecord
    {
        public string id { get; set; }
        public string provider { get; set; }
        public string label { get; set; }
        public string color { get; set; }
        public string note { get; set; }
        public int order { get; set; }
        public string email { get; set; }
        public string displayName { get; set; }
        public string chatgptAccountId { get; set; }
        public string providerAccountId { get; set; }
        public string userSub { get; set; }
        public string planType { get; set; }
        public string subscriptionActiveUntil { get; set; }
        public string cursorProfileDir { get; set; }
        public long addedAt { get; set; }
        public long? lastSyncedAt { get; set; }
        public string lastAuthRefresh { get; set; }
        public AccountUsageSnapshot snapshot { get; set; }
        public string status { get; set; }
        public string errorMessage { get; set; }

        public AccountRecord()
        {
            provider = Providers.Codex;
            color = "emerald";
            note = "";
            planType = "unknown";
            status = "idle";
        }
    }

    public sealed class AppSettings
    {
        public string theme { get; set; }
        public string viewMode { get; set; }
        public string sortMode { get; set; }
        public string percentDisplay { get; set; }
        public string activeProvider { get; set; }
        public string activeAntigravityAccountId { get; set; }
        public string customCodexPath { get; set; }
        public string customGrokPath { get; set; }
        public string customCursorPath { get; set; }
        public string customAntigravityPath { get; set; }
        public string customClaudePath { get; set; }
        public bool? hideEmails { get; set; }
        public int autoRefreshMins { get; set; }
        public double? windowWidth { get; set; }
        public double? windowHeight { get; set; }
        public bool? windowMaximized { get; set; }

        public AppSettings()
        {
            theme = "dark";
            viewMode = "table";
            sortMode = "best";
            percentDisplay = "remaining";
            activeProvider = Providers.Codex;
            activeAntigravityAccountId = null;
            customCodexPath = "";
            customGrokPath = "";
            customCursorPath = "";
            customAntigravityPath = "";
            customClaudePath = "";
            hideEmails = true;
            autoRefreshMins = 0;
            windowWidth = null;
            windowHeight = null;
            windowMaximized = null;
        }
    }

    public sealed class ConsumeResetCreditResult
    {
        public string outcome { get; set; }
        public DashboardState state { get; set; }
    }

    public sealed class PersistedAppState
    {
        public int version { get; set; }
        public List<AccountRecord> accounts { get; set; }
        public AppSettings settings { get; set; }

        public PersistedAppState()
        {
            version = 1;
            accounts = new List<AccountRecord>();
            settings = new AppSettings();
        }
    }

    public sealed class ActiveCodexStatus
    {
        public bool exists { get; set; }
        public string matchedAccountId { get; set; }
        public string email { get; set; }
        public string chatgptAccountId { get; set; }
        public string planType { get; set; }
        public string lastRefresh { get; set; }
    }

    public sealed class ActiveGrokStatus
    {
        public bool exists { get; set; }
        public string matchedAccountId { get; set; }
        public string email { get; set; }
        public string accountId { get; set; }
        public string planType { get; set; }
        public string lastRefresh { get; set; }
    }

    public sealed class ActiveClaudeStatus
    {
        public bool exists { get; set; }
        public string matchedAccountId { get; set; }
        public string email { get; set; }
        public string planType { get; set; }
        public string tokenFingerprint { get; set; }
    }

    public sealed class CodexBinaryInfo
    {
        public bool found { get; set; }
        public string path { get; set; }
        public string version { get; set; }
        public string error { get; set; }
    }

    public sealed class BackupInfo
    {
        public string filename { get; set; }
        public long createdAt { get; set; }
        public string email { get; set; }
        public string chatgptAccountId { get; set; }
        public string reason { get; set; }
        public string provider { get; set; }
    }

    public sealed class DashboardState
    {
        public List<AccountRecord> accounts { get; set; }
        public AppSettings settings { get; set; }
        public ActiveCodexStatus activeCodex { get; set; }
        public ActiveGrokStatus activeGrok { get; set; }
        public ActiveClaudeStatus activeClaude { get; set; }
        public CodexBinaryInfo codexBinary { get; set; }
        public CodexBinaryInfo grokBinary { get; set; }
        public CodexBinaryInfo cursorBinary { get; set; }
        public CodexBinaryInfo antigravityBinary { get; set; }
        public CodexBinaryInfo claudeBinary { get; set; }
        public bool encryptionAvailable { get; set; }
        public List<BackupInfo> backups { get; set; }
        public List<BackupInfo> grokBackups { get; set; }
    }

    public sealed class LoginSessionInfo
    {
        public string sessionId { get; set; }
        public string provider { get; set; }
        public string mode { get; set; }
        public string loginId { get; set; }
        public string authUrl { get; set; }
        public string verificationUrl { get; set; }
        public string userCode { get; set; }
        public string targetAccountId { get; set; }
    }

    public sealed class LoginSessionEvent
    {
        public string sessionId { get; set; }
        public string provider { get; set; }
        public string status { get; set; }
        public AccountRecord account { get; set; }
        public bool wasUpdated { get; set; }
        public string error { get; set; }
    }

    public sealed class ImportAccountResult
    {
        public AccountRecord account { get; set; }
        public bool wasUpdated { get; set; }
    }

    public sealed class SwitchActiveResult
    {
        public ActiveCodexStatus activeCodex { get; set; }
        public ActiveGrokStatus activeGrok { get; set; }
        public ActiveClaudeStatus activeClaude { get; set; }
        public BackupInfo backupCreated { get; set; }
        public string syncedPreviousAccountId { get; set; }
    }

    public static class JsonUtil
    {
        public static JavaScriptSerializer CreateSerializer()
        {
            var ser = new JavaScriptSerializer();
            ser.MaxJsonLength = 32 * 1024 * 1024;
            return ser;
        }

        public static string Serialize(object obj)
        {
            return CreateSerializer().Serialize(obj);
        }

        public static T Deserialize<T>(string json)
        {
            return CreateSerializer().Deserialize<T>(json);
        }

        public static Dictionary<string, object> DeserializeDict(string json)
        {
            return CreateSerializer().Deserialize<Dictionary<string, object>>(json);
        }

        public static string GetString(Dictionary<string, object> dict, string key)
        {
            if (dict == null) return null;
            object val;
            if (!dict.TryGetValue(key, out val) || val == null) return null;
            var s = val as string;
            return s != null ? s : Convert.ToString(val);
        }

        public static Dictionary<string, object> GetDict(Dictionary<string, object> dict, string key)
        {
            if (dict == null) return null;
            object val;
            if (!dict.TryGetValue(key, out val) || val == null) return null;
            return val as Dictionary<string, object>;
        }

        public static bool GetBool(Dictionary<string, object> dict, string key)
        {
            if (dict == null) return false;
            object val;
            if (!dict.TryGetValue(key, out val) || val == null) return false;
            if (val is bool) return (bool)val;
            bool parsed;
            return bool.TryParse(Convert.ToString(val), out parsed) && parsed;
        }

        public static long? GetNullableLong(Dictionary<string, object> dict, string key)
        {
            if (dict == null) return null;
            object val;
            if (!dict.TryGetValue(key, out val) || val == null) return null;
            try { return Convert.ToInt64(val); } catch { return null; }
        }

        public static int? GetNullableInt(Dictionary<string, object> dict, string key)
        {
            if (dict == null) return null;
            object val;
            if (!dict.TryGetValue(key, out val) || val == null) return null;
            try { return Convert.ToInt32(val); } catch { return null; }
        }

        public static long UnixNowMs()
        {
            return (long)(DateTime.UtcNow - new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc)).TotalMilliseconds;
        }

        public static long UnixNowSec()
        {
            return (long)(DateTime.UtcNow - new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc)).TotalSeconds;
        }
    }
}
