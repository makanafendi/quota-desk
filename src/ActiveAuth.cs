using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;

namespace CodexUsage
{
    public sealed class ParsedAuthMetadata
    {
        public string AuthMode { get; set; }
        public string Email { get; set; }
        public string DisplayName { get; set; }
        public string UserSub { get; set; }
        public string ChatgptAccountId { get; set; }
        public string PlanType { get; set; }
        public string SubscriptionActiveUntil { get; set; }
        public string LastRefresh { get; set; }
        public bool HasTokens { get; set; }
    }

    public sealed class ActiveAuthReadResult
    {
        public ActiveCodexStatus Status { get; set; }
        public string RawText { get; set; }
        public ParsedAuthMetadata Metadata { get; set; }
    }

    public static class ActiveAuth
    {
        private static readonly HashSet<string> ValidPlans = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "free", "go", "plus", "pro", "prolite", "team",
            "self_serve_business_prolite", "self_serve_business_usage_based",
            "business", "ent26", "enterprise_cbp_automation",
            "enterprise_cbp_usage_based", "enterprise", "edu", "unknown"
        };

        private static readonly Regex BackupFilenameRegex = new Regex(
            @"^auth-backup-(\d+)-([a-z0-9_-]+)\.json$",
            RegexOptions.IgnoreCase | RegexOptions.Compiled);

        public static string NormalizePlanType(string raw)
        {
            if (string.IsNullOrWhiteSpace(raw)) return "unknown";
            string norm = raw.Trim().ToLowerInvariant();
            return ValidPlans.Contains(norm) ? norm : "unknown";
        }

        public static Dictionary<string, object> DecodeJwtPayload(string token)
        {
            if (string.IsNullOrWhiteSpace(token)) return null;
            string[] parts = token.Split('.');
            if (parts.Length < 2) return null;
            try
            {
                string b64 = parts[1].Replace('-', '+').Replace('_', '/');
                int mod = b64.Length % 4;
                if (mod == 2) b64 += "==";
                else if (mod == 3) b64 += "=";
                byte[] bytes = Convert.FromBase64String(b64);
                string json = Encoding.UTF8.GetString(bytes);
                return JsonUtil.DeserializeDict(json);
            }
            catch
            {
                return null;
            }
        }

        public static ParsedAuthMetadata ParseAuthJsonMetadata(string authJsonText)
        {
            Dictionary<string, object> parsed;
            try
            {
                parsed = JsonUtil.DeserializeDict(authJsonText);
                if (parsed == null) throw new InvalidOperationException("auth.json must contain a JSON object");
            }
            catch (Exception ex)
            {
                throw new InvalidOperationException("Invalid auth.json format: " + ex.Message, ex);
            }

            var tokens = JsonUtil.GetDict(parsed, "tokens");
            string idToken = JsonUtil.GetString(tokens, "id_token");
            string accessToken = JsonUtil.GetString(tokens, "access_token");
            string refreshToken = JsonUtil.GetString(tokens, "refresh_token");
            bool hasTokens = !string.IsNullOrEmpty(idToken) || !string.IsNullOrEmpty(accessToken) || !string.IsNullOrEmpty(refreshToken);

            var idPayload = DecodeJwtPayload(idToken);
            var accessPayload = DecodeJwtPayload(accessToken);

            var idAuthClaim = JsonUtil.GetDict(idPayload, "https://api.openai.com/auth");
            var accessAuthClaim = JsonUtil.GetDict(accessPayload, "https://api.openai.com/auth");
            var profileClaim = JsonUtil.GetDict(accessPayload, "https://api.openai.com/profile");

            string email = FirstNonEmpty(
                JsonUtil.GetString(idPayload, "email"),
                JsonUtil.GetString(profileClaim, "email"),
                JsonUtil.GetString(accessPayload, "email"));

            string displayName = FirstNonEmpty(
                JsonUtil.GetString(idPayload, "name"),
                JsonUtil.GetString(profileClaim, "name"));

            string userSub = FirstNonEmpty(
                JsonUtil.GetString(idPayload, "sub"),
                JsonUtil.GetString(accessPayload, "sub"));

            string accountId = FirstNonEmpty(
                JsonUtil.GetString(tokens, "account_id"),
                JsonUtil.GetString(idAuthClaim, "chatgpt_account_id"),
                JsonUtil.GetString(accessAuthClaim, "chatgpt_account_id"));

            string planRaw = FirstNonEmpty(
                JsonUtil.GetString(idAuthClaim, "chatgpt_plan_type"),
                JsonUtil.GetString(accessAuthClaim, "chatgpt_plan_type"));

            string subUntil = FirstNonEmpty(
                JsonUtil.GetString(idAuthClaim, "chatgpt_subscription_active_until"),
                JsonUtil.GetString(accessAuthClaim, "chatgpt_subscription_active_until"));

            return new ParsedAuthMetadata
            {
                AuthMode = JsonUtil.GetString(parsed, "auth_mode"),
                Email = email,
                DisplayName = displayName,
                UserSub = userSub,
                ChatgptAccountId = accountId,
                PlanType = NormalizePlanType(planRaw),
                SubscriptionActiveUntil = subUntil,
                LastRefresh = FirstNonEmpty(JsonUtil.GetString(parsed, "last_refresh")),
                HasTokens = hasTokens
            };
        }

        private static string FirstNonEmpty(params string[] values)
        {
            foreach (var v in values)
            {
                if (!string.IsNullOrWhiteSpace(v)) return v.Trim();
            }
            return null;
        }

        public static bool DoesAuthMatchAccount(ParsedAuthMetadata meta, AccountRecord account)
        {
            if (meta == null || account == null) return false;
            if (!string.IsNullOrEmpty(meta.ChatgptAccountId) && !string.IsNullOrEmpty(account.chatgptAccountId))
            {
                if (!string.Equals(meta.ChatgptAccountId, account.chatgptAccountId, StringComparison.Ordinal))
                    return false;
                if (!string.IsNullOrEmpty(meta.Email) && !string.IsNullOrEmpty(account.email))
                    return string.Equals(meta.Email, account.email, StringComparison.OrdinalIgnoreCase);
                return true;
            }

            if (!string.IsNullOrEmpty(meta.UserSub) && !string.IsNullOrEmpty(account.userSub))
            {
                if (!string.Equals(meta.UserSub, account.userSub, StringComparison.Ordinal))
                    return false;
                if (!string.IsNullOrEmpty(meta.ChatgptAccountId) && !string.IsNullOrEmpty(account.chatgptAccountId))
                    return string.Equals(meta.ChatgptAccountId, account.chatgptAccountId, StringComparison.Ordinal);
                return true;
            }

            if (!string.IsNullOrEmpty(meta.Email) && !string.IsNullOrEmpty(account.email))
            {
                return string.Equals(meta.Email, account.email, StringComparison.OrdinalIgnoreCase);
            }
            return false;
        }

        public static bool IsNewerAuthRefresh(string candidate, string current)
        {
            if (string.IsNullOrWhiteSpace(candidate)) return false;
            if (string.IsNullOrWhiteSpace(current)) return true;
            DateTime candDt, currDt;
            if (!DateTime.TryParse(candidate, CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal, out candDt))
                return false;
            if (!DateTime.TryParse(current, CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal, out currDt))
                return true;
            return candDt > currDt;
        }

        public static string GetDefaultCodexAuthPath()
        {
            string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            return Path.Combine(home, ".codex", "auth.json");
        }

        public static void AtomicWriteFile(string filePath, string content)
        {
            string dir = Path.GetDirectoryName(filePath);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            string tempPath = string.Format(
                "{0}.tmp.{1}.{2}.{3}",
                filePath,
                System.Diagnostics.Process.GetCurrentProcess().Id,
                JsonUtil.UnixNowMs(),
                Guid.NewGuid().ToString("N").Substring(0, 8));
            File.WriteAllText(tempPath, content, new UTF8Encoding(false));

            Exception lastErr = null;
            for (int attempt = 0; attempt < 5; attempt++)
            {
                try
                {
                    if (File.Exists(filePath))
                    {
                        File.Replace(tempPath, filePath, null);
                    }
                    else
                    {
                        File.Move(tempPath, filePath);
                    }
                    return;
                }
                catch (Exception ex)
                {
                    lastErr = ex;
                    Thread.Sleep(60 * (attempt + 1));
                }
            }

            try { if (File.Exists(tempPath)) File.Delete(tempPath); } catch { }
            throw lastErr;
        }

        public static ActiveAuthReadResult ReadActiveCodexAuth(string codexAuthPath, List<AccountRecord> accounts)
        {
            if (!File.Exists(codexAuthPath))
            {
                return new ActiveAuthReadResult
                {
                    RawText = null,
                    Metadata = null,
                    Status = new ActiveCodexStatus { exists = false }
                };
            }

            try
            {
                string raw = File.ReadAllText(codexAuthPath, Encoding.UTF8);
                var meta = ParseAuthJsonMetadata(raw);
                AccountRecord matched = null;
                if (accounts != null)
                {
                    foreach (var acc in accounts)
                    {
                        if (DoesAuthMatchAccount(meta, acc))
                        {
                            matched = acc;
                            break;
                        }
                    }
                }
                return new ActiveAuthReadResult
                {
                    RawText = raw,
                    Metadata = meta,
                    Status = new ActiveCodexStatus
                    {
                        exists = true,
                        matchedAccountId = matched != null ? matched.id : null,
                        email = meta.Email,
                        chatgptAccountId = meta.ChatgptAccountId,
                        planType = meta.PlanType,
                        lastRefresh = meta.LastRefresh
                    }
                };
            }
            catch
            {
                return new ActiveAuthReadResult
                {
                    RawText = null,
                    Metadata = null,
                    Status = new ActiveCodexStatus { exists = true }
                };
            }
        }

        public static List<BackupInfo> ListAuthBackups(string backupDir)
        {
            var list = new List<BackupInfo>();
            if (!Directory.Exists(backupDir)) return list;

            foreach (var fullPath in Directory.GetFiles(backupDir, "auth-backup-*.json"))
            {
                string filename = Path.GetFileName(fullPath);
                try
                {
                    string content = File.ReadAllText(fullPath, Encoding.UTF8);
                    var meta = ParseAuthJsonMetadata(content);
                    var m = BackupFilenameRegex.Match(filename);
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
                        chatgptAccountId = meta.ChatgptAccountId,
                        reason = reason
                    });
                }
                catch
                {
                }
            }

            list.Sort(delegate (BackupInfo a, BackupInfo b) { return b.createdAt.CompareTo(a.createdAt); });
            return list;
        }

        public static BackupInfo CreateAuthBackup(string codexAuthPath, string backupDir, string reason, int maxRolling = 15)
        {
            if (!File.Exists(codexAuthPath)) return null;
            string rawText = File.ReadAllText(codexAuthPath, Encoding.UTF8);
            Directory.CreateDirectory(backupDir);

            var existing = ListAuthBackups(backupDir);
            bool hasInitial = existing.Any(b => string.Equals(b.reason, "initial", StringComparison.OrdinalIgnoreCase));
            string effectiveReason = (!hasInitial && string.Equals(reason, "pre-switch", StringComparison.OrdinalIgnoreCase))
                ? "initial"
                : reason;

            long createdAt = JsonUtil.UnixNowMs();
            string filename = string.Format("auth-backup-{0}-{1}.json", createdAt, effectiveReason);
            string targetPath = Path.Combine(backupDir, filename);
            AtomicWriteFile(targetPath, rawText);

            ParsedAuthMetadata meta = null;
            try { meta = ParseAuthJsonMetadata(rawText); } catch { }

            var updated = ListAuthBackups(backupDir);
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
                chatgptAccountId = meta != null ? meta.ChatgptAccountId : null,
                reason = effectiveReason
            };
        }

        public static void RestoreAuthBackupFile(string backupDir, string filename, string codexAuthPath)
        {
            if (string.IsNullOrWhiteSpace(filename))
                throw new InvalidOperationException("Invalid backup filename");
            string safeName = Path.GetFileName(filename);
            if (!string.Equals(safeName, filename, StringComparison.Ordinal) || !BackupFilenameRegex.IsMatch(safeName))
                throw new InvalidOperationException("Invalid backup filename");

            string sourcePath = Path.Combine(backupDir, safeName);
            string content = File.ReadAllText(sourcePath, Encoding.UTF8);
            ParseAuthJsonMetadata(content);
            CreateAuthBackup(codexAuthPath, backupDir, "pre-restore");
            AtomicWriteFile(codexAuthPath, content);
        }
    }
}
