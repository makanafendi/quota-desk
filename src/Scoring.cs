using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace CodexUsage
{
    public enum HealthTier
    {
        Healthy,
        Warning,
        Critical,
        Exhausted,
        Unknown
    }

    public sealed class AccountScore
    {
        public string AccountId { get; set; }
        public bool Usable { get; set; }
        public double Score { get; set; }
        public int? PrimaryRemaining { get; set; }
        public int? SecondaryRemaining { get; set; }
        public int? BottleneckRemaining { get; set; }
        public long? NextResetAt { get; set; }
        public string Reason { get; set; }
    }

    public sealed class BestAccountPick
    {
        public AccountRecord Account { get; set; }
        public AccountScore Score { get; set; }
    }

    public sealed class CountdownInfo
    {
        public string Label { get; set; }
        public string ExactLocal { get; set; }
        public bool IsPast { get; set; }
        public bool NeedsSecondTicks { get; set; }
        public bool IsFreshReady { get; set; }
    }

    public sealed class NormalizedRateWindows
    {
        public RateLimitWindow ShortWindow { get; set; }
        public RateLimitWindow WeeklyWindow { get; set; }
    }

    public static class Scoring
    {
        public static readonly string[] ColorPalette = new[]
        {
            "emerald", "cyan", "blue", "violet", "amber", "rose", "slate"
        };

        public static int ClampPercent(double value)
        {
            if (double.IsNaN(value) || double.IsInfinity(value)) return 0;
            int r = (int)Math.Round(value);
            if (r < 0) return 0;
            if (r > 100) return 100;
            return r;
        }

        public static int? GetRemainingPercent(RateLimitWindow window)
        {
            if (window == null) return null;
            return ClampPercent(100 - window.usedPercent);
        }

        public static int? GetUsedPercent(RateLimitWindow window)
        {
            if (window == null) return null;
            return ClampPercent(window.usedPercent);
        }

        public static HealthTier GetHealthTier(int? remainingPercent)
        {
            if (!remainingPercent.HasValue) return HealthTier.Unknown;
            int v = remainingPercent.Value;
            if (v <= 0) return HealthTier.Exhausted;
            if (v < 20) return HealthTier.Critical;
            if (v < 50) return HealthTier.Warning;
            return HealthTier.Healthy;
        }

        public static string GetWindowLabel(RateLimitWindow window, string fallback)
        {
            if (window == null || !window.windowDurationMins.HasValue || window.windowDurationMins.Value <= 0)
                return fallback;
            long mins = window.windowDurationMins.Value;
            if (mins == 300) return "5-Hour Limit";
            if (mins == 10080) return "Weekly Limit";
            if (mins % 10080 == 0)
            {
                long weeks = mins / 10080;
                return weeks == 1 ? "Weekly Limit" : string.Format("{0}-Week Limit", weeks);
            }
            if (mins % 1440 == 0)
            {
                long days = mins / 1440;
                return days == 1 ? "Daily Limit" : string.Format("{0}-Day Limit", days);
            }
            if (mins % 60 == 0)
            {
                return string.Format("{0}-Hour Limit", mins / 60);
            }
            return string.Format("{0}-Min Limit", mins);
        }

        public static string GetShortWindowLabel(RateLimitWindow window, string fallback)
        {
            if (window == null || !window.windowDurationMins.HasValue || window.windowDurationMins.Value <= 0)
                return fallback;
            long mins = window.windowDurationMins.Value;
            if (mins == 300) return "5h";
            if (mins == 10080) return "7d";
            if (mins % 1440 == 0) return string.Format("{0}d", mins / 1440);
            if (mins % 60 == 0) return string.Format("{0}h", mins / 60);
            return string.Format("{0}m", mins);
        }

        public static string FormatPlanLabel(string plan, string provider = null)
        {
            string prov = Providers.Normalize(provider);
            int numericPlan;
            if (string.IsNullOrWhiteSpace(plan) ||
                string.Equals(plan.Trim(), "unknown", StringComparison.OrdinalIgnoreCase) ||
                int.TryParse(plan.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out numericPlan))
            {
                if (prov == Providers.Grok) return "X Sub";
                if (prov == Providers.Antigravity) return "Antigravity";
                if (prov == Providers.Claude) return "Claude";
                return "ChatGPT";
            }
            switch (plan.Trim().ToLowerInvariant())
            {
                case "free": return "Free";
                case "go": return "Go";
                case "plus": return prov == Providers.Antigravity ? "AI Plus" : "Plus";
                case "pro": return prov == Providers.Antigravity ? "AI Pro" : "Pro";
                case "max": return "Max";
                case "pro_trial":
                case "ai_pro_trial":
                case "google_ai_pro_trial": return "AI Pro Trial";
                case "ai_plus":
                case "google_ai_plus": return "AI Plus";
                case "ai_pro":
                case "google_ai_pro": return "AI Pro";
                case "ai_ultra":
                case "google_ai_ultra": return "AI Ultra";
                case "prolite": return "Pro Lite";
                case "premium": return "Premium";
                case "super":
                case "supergrok": return "Super";
                case "ultra": return prov == Providers.Antigravity ? "AI Ultra" : "Ultra";
                case "x_subscription":
                case "xsub":
                case "unified": return "X Sub";
                case "team":
                case "teams": return "Team";
                case "business":
                case "self_serve_business_prolite":
                case "self_serve_business_usage_based": return "Business";
                case "enterprise":
                case "ent26":
                case "gemini_enterprise":
                case "enterprise_cbp_automation":
                case "enterprise_cbp_usage_based": return "Enterprise";
                case "edu": return "Edu";
                default:
                    if (prov == Providers.Grok) return CultureInfo.InvariantCulture.TextInfo.ToTitleCase(plan.Trim().Replace('_', ' '));
                    if (prov == Providers.Antigravity) return CultureInfo.InvariantCulture.TextInfo.ToTitleCase(plan.Trim().Replace('_', ' '));
                    return "ChatGPT";
            }
        }

        public static List<AccountRecord> FilterByProvider(List<AccountRecord> accounts, string provider)
        {
            var result = new List<AccountRecord>();
            if (accounts == null) return result;
            string target = Providers.Normalize(provider);
            foreach (var acc in accounts)
            {
                if (acc != null && Providers.Normalize(acc.provider) == target)
                    result.Add(acc);
            }
            return result;
        }

        public static string FormatGrokProductName(string product)
        {
            if (string.IsNullOrWhiteSpace(product)) return "Other";
            switch (product.Trim().ToLowerInvariant())
            {
                case "grokbuild":
                case "grok_build":
                case "grok-build": return "Grok Build";
                case "cursor": return "Cursor";
                case "chat":
                case "grokchat": return "Grok Chat";
                case "imagine":
                case "grokimagine": return "Imagine";
                case "voice": return "Voice";
                case "grokbot":
                case "grok_bot":
                case "bot": return "Grok Bot";
                default:
                    return CultureInfo.InvariantCulture.TextInfo.ToTitleCase(product.Trim().Replace('_', ' ').Replace('-', ' '));
            }
        }

        public static string FormatUsdAmount(double? amount)
        {
            if (!amount.HasValue) return "-";
            return string.Format(CultureInfo.InvariantCulture, "${0:0.00}", amount.Value);
        }

        public static string FormatCompactTokens(long? tokens)
        {
            if (!tokens.HasValue) return "-";
            double v = tokens.Value;
            if (v >= 1000000000.0) return string.Format(CultureInfo.InvariantCulture, "{0:0.00}B", v / 1000000000.0);
            if (v >= 1000000.0) return string.Format(CultureInfo.InvariantCulture, "{0:0.0}M", v / 1000000.0);
            if (v >= 1000.0) return string.Format(CultureInfo.InvariantCulture, "{0:0.0}K", v / 1000.0);
            return tokens.Value.ToString(CultureInfo.InvariantCulture);
        }

        public static List<RateLimitSnapshot> GetExtraLimitBuckets(
            Dictionary<string, RateLimitSnapshot> byId,
            string primaryLimitId)
        {
            var result = new List<RateLimitSnapshot>();
            if (byId == null || byId.Count == 0) return result;
            string primaryKey = string.IsNullOrEmpty(primaryLimitId) ? "codex" : primaryLimitId;
            foreach (var kv in byId)
            {
                if (kv.Value == null) continue;
                if (string.Equals(kv.Key, primaryKey, StringComparison.OrdinalIgnoreCase)) continue;
                if (!string.IsNullOrEmpty(kv.Value.limitId) &&
                    string.Equals(kv.Value.limitId, primaryKey, StringComparison.OrdinalIgnoreCase)) continue;
                result.Add(new RateLimitSnapshot
                {
                    limitId = string.IsNullOrEmpty(kv.Value.limitId) ? kv.Key : kv.Value.limitId,
                    limitName = kv.Value.limitName,
                    primary = kv.Value.primary,
                    secondary = kv.Value.secondary,
                    credits = kv.Value.credits,
                    individualLimit = kv.Value.individualLimit,
                    spendControlReached = kv.Value.spendControlReached,
                    planType = kv.Value.planType,
                    rateLimitReachedType = kv.Value.rateLimitReachedType
                });
            }
            return result;
        }

        public static long? GetNextResetTimestamp(AccountRecord account, long nowSec)
        {
            if (account == null || account.snapshot == null || account.snapshot.rateLimits == null)
                return null;
            var rl = account.snapshot.rateLimits;
            var candidates = new List<long>();
            int? pRem = GetRemainingPercent(rl.primary);
            int? sRem = GetRemainingPercent(rl.secondary);

            if (pRem.HasValue && pRem.Value == 0 && rl.primary != null && rl.primary.resetsAt.HasValue && rl.primary.resetsAt.Value > 0)
                candidates.Add(rl.primary.resetsAt.Value);
            if (sRem.HasValue && sRem.Value == 0 && rl.secondary != null && rl.secondary.resetsAt.HasValue && rl.secondary.resetsAt.Value > 0)
                candidates.Add(rl.secondary.resetsAt.Value);
            if (candidates.Count > 0) return candidates.Min();

            if (rl.primary != null && rl.primary.resetsAt.HasValue && rl.primary.resetsAt.Value > nowSec)
                candidates.Add(rl.primary.resetsAt.Value);
            if (rl.secondary != null && rl.secondary.resetsAt.HasValue && rl.secondary.resetsAt.Value > nowSec)
                candidates.Add(rl.secondary.resetsAt.Value);
            return candidates.Count > 0 ? (long?)candidates.Min() : null;
        }

        public static AccountScore ScoreAccount(AccountRecord account, long nowSec)
        {
            var rl = (account.snapshot != null) ? account.snapshot.rateLimits : null;
            int? primaryRem = GetRemainingPercent(rl != null ? rl.primary : null);
            int? secondaryRem = GetRemainingPercent(rl != null ? rl.secondary : null);
            long? nextResetAt = GetNextResetTimestamp(account, nowSec);

            if (string.Equals(account.status, "auth_expired", StringComparison.OrdinalIgnoreCase))
            {
                return new AccountScore
                {
                    AccountId = account.id,
                    Usable = false,
                    Score = -20,
                    PrimaryRemaining = primaryRem,
                    SecondaryRemaining = secondaryRem,
                    BottleneckRemaining = null,
                    NextResetAt = nextResetAt,
                    Reason = "Sign-in expired"
                };
            }

            if (rl == null || (!primaryRem.HasValue && !secondaryRem.HasValue))
            {
                return new AccountScore
                {
                    AccountId = account.id,
                    Usable = false,
                    Score = -10,
                    PrimaryRemaining = primaryRem,
                    SecondaryRemaining = secondaryRem,
                    BottleneckRemaining = null,
                    NextResetAt = nextResetAt,
                    Reason = string.Equals(account.status, "error", StringComparison.OrdinalIgnoreCase)
                        ? "Refresh error"
                        : "Not yet synced"
                };
            }

            double parsedBalance = 0;
            bool hasPositiveBalance = rl.credits != null &&
                rl.credits.hasCredits &&
                !string.IsNullOrWhiteSpace(rl.credits.balance) &&
                double.TryParse(rl.credits.balance, NumberStyles.Any, CultureInfo.InvariantCulture, out parsedBalance) &&
                parsedBalance > 0;
            bool hasUnlimited = rl.credits != null && rl.credits.unlimited;
            bool hasPaidBuffer = hasUnlimited || hasPositiveBalance;

            bool primaryBlocked = primaryRem.HasValue && primaryRem.Value <= 0;
            bool secondaryBlocked = secondaryRem.HasValue && secondaryRem.Value <= 0;
            bool hardLimitHit = !string.IsNullOrEmpty(rl.rateLimitReachedType) ||
                (rl.spendControlReached.HasValue && rl.spendControlReached.Value);

            int? bottleneck = null;
            if (primaryRem.HasValue && secondaryRem.HasValue)
                bottleneck = Math.Min(primaryRem.Value, secondaryRem.Value);
            else if (primaryRem.HasValue)
                bottleneck = primaryRem.Value;
            else if (secondaryRem.HasValue)
                bottleneck = secondaryRem.Value;

            if ((primaryBlocked || secondaryBlocked || hardLimitHit) && !hasPaidBuffer)
            {
                string blockedReason = secondaryBlocked
                    ? "Weekly quota exhausted"
                    : (primaryBlocked ? "5-hour quota exhausted" : "Rate limit reached");
                return new AccountScore
                {
                    AccountId = account.id,
                    Usable = false,
                    Score = 0,
                    PrimaryRemaining = primaryRem,
                    SecondaryRemaining = secondaryRem,
                    BottleneckRemaining = 0,
                    NextResetAt = nextResetAt,
                    Reason = blockedReason
                };
            }

            double baseScore;
            if (primaryRem.HasValue && secondaryRem.HasValue)
            {
                int b = Math.Min(primaryRem.Value, secondaryRem.Value);
                baseScore = b * 0.6 + primaryRem.Value * 0.25 + secondaryRem.Value * 0.15;
            }
            else
            {
                baseScore = primaryRem.HasValue ? primaryRem.Value : (secondaryRem.HasValue ? secondaryRem.Value : 0);
            }

            double creditBonus = hasUnlimited ? 8.0 : (hasPaidBuffer ? 3.0 : 0.0);
            double finalScore = Math.Round((baseScore + creditBonus) * 10.0) / 10.0;

            string reason;
            var norm = NormalizeWindows(rl);
            int? shortRem = GetRemainingPercent(norm.ShortWindow);
            int? weekRem = GetRemainingPercent(norm.WeeklyWindow);
            if (shortRem.HasValue && weekRem.HasValue)
            {
                reason = string.Format("{0}% {1} · {2}% {3}",
                    shortRem.Value, GetShortWindowLabel(norm.ShortWindow, "5h"),
                    weekRem.Value, GetShortWindowLabel(norm.WeeklyWindow, "7d"));
            }
            else if (weekRem.HasValue)
            {
                reason = string.Format("{0}% {1}", weekRem.Value, GetShortWindowLabel(norm.WeeklyWindow, "7d"));
            }
            else
            {
                reason = string.Format("{0}% {1}",
                    shortRem.HasValue ? shortRem.Value : 0,
                    GetShortWindowLabel(norm.ShortWindow, "5h"));
            }
            if (hasUnlimited) reason += " · Unlimited credits";

            return new AccountScore
            {
                AccountId = account.id,
                Usable = true,
                Score = finalScore,
                PrimaryRemaining = primaryRem,
                SecondaryRemaining = secondaryRem,
                BottleneckRemaining = bottleneck,
                NextResetAt = nextResetAt,
                Reason = reason
            };
        }

        public static string FormatScoreReason(AccountRecord account, AccountScore score, bool showUsed)
        {
            if (!showUsed || account == null || account.snapshot == null || account.snapshot.rateLimits == null)
                return score != null ? (score.Reason ?? "") : "";

            var rl = account.snapshot.rateLimits;
            var norm = NormalizeWindows(rl);
            int? shortUsed = GetUsedPercent(norm.ShortWindow);
            int? weekUsed = GetUsedPercent(norm.WeeklyWindow);

            string text;
            if (shortUsed.HasValue && weekUsed.HasValue)
            {
                text = string.Format("{0}% {1} · {2}% {3} used",
                    shortUsed.Value, GetShortWindowLabel(norm.ShortWindow, "5h"),
                    weekUsed.Value, GetShortWindowLabel(norm.WeeklyWindow, "7d"));
            }
            else if (weekUsed.HasValue)
            {
                text = string.Format("{0}% {1} used", weekUsed.Value, GetShortWindowLabel(norm.WeeklyWindow, "7d"));
            }
            else if (shortUsed.HasValue)
            {
                text = string.Format("{0}% {1} used", shortUsed.Value, GetShortWindowLabel(norm.ShortWindow, "5h"));
            }
            else
            {
                return score != null ? (score.Reason ?? "") : "";
            }

            if (rl.credits != null && rl.credits.unlimited)
                text += " · Unlimited credits";
            return text;
        }

        public static BestAccountPick PickBestAccount(List<AccountRecord> accounts, long nowSec)
        {
            if (accounts == null || accounts.Count == 0) return null;
            var usable = new List<BestAccountPick>();
            foreach (var acc in accounts)
            {
                var sc = ScoreAccount(acc, nowSec);
                if (sc.Usable)
                {
                    usable.Add(new BestAccountPick { Account = acc, Score = sc });
                }
            }
            if (usable.Count == 0) return null;

            usable.Sort(delegate (BestAccountPick a, BestAccountPick b)
            {
                int cmp = b.Score.Score.CompareTo(a.Score.Score);
                if (cmp != 0) return cmp;
                int bSec = b.Score.SecondaryRemaining.HasValue ? b.Score.SecondaryRemaining.Value : -1;
                int aSec = a.Score.SecondaryRemaining.HasValue ? a.Score.SecondaryRemaining.Value : -1;
                cmp = bSec.CompareTo(aSec);
                if (cmp != 0) return cmp;
                int bPri = b.Score.PrimaryRemaining.HasValue ? b.Score.PrimaryRemaining.Value : -1;
                int aPri = a.Score.PrimaryRemaining.HasValue ? a.Score.PrimaryRemaining.Value : -1;
                cmp = bPri.CompareTo(aPri);
                if (cmp != 0) return cmp;
                return a.Account.order.CompareTo(b.Account.order);
            });
            return usable[0];
        }

        public static List<AccountRecord> SortAccounts(List<AccountRecord> accounts, string sortMode, long nowSec)
        {
            var list = new List<AccountRecord>(accounts);
            var scoreMap = new Dictionary<string, AccountScore>();
            foreach (var acc in list)
            {
                scoreMap[acc.id] = ScoreAccount(acc, nowSec);
            }

            if (string.Equals(sortMode, "soonest_reset", StringComparison.OrdinalIgnoreCase))
            {
                list.Sort(delegate (AccountRecord a, AccountRecord b)
                {
                    long? ra = scoreMap[a.id].NextResetAt;
                    long? rb = scoreMap[b.id].NextResetAt;
                    if (!ra.HasValue && !rb.HasValue) return a.order.CompareTo(b.order);
                    if (!ra.HasValue) return 1;
                    if (!rb.HasValue) return -1;
                    int cmp = ra.Value.CompareTo(rb.Value);
                    return cmp != 0 ? cmp : a.order.CompareTo(b.order);
                });
                return list;
            }

            if (string.Equals(sortMode, "name", StringComparison.OrdinalIgnoreCase))
            {
                list.Sort(delegate (AccountRecord a, AccountRecord b)
                {
                    string na = (!string.IsNullOrEmpty(a.label) ? a.label : (a.email ?? "")).ToLowerInvariant();
                    string nb = (!string.IsNullOrEmpty(b.label) ? b.label : (b.email ?? "")).ToLowerInvariant();
                    return string.Compare(na, nb, StringComparison.CurrentCultureIgnoreCase);
                });
                return list;
            }

            if (string.Equals(sortMode, "custom", StringComparison.OrdinalIgnoreCase))
            {
                list.Sort(delegate (AccountRecord a, AccountRecord b)
                {
                    return a.order.CompareTo(b.order);
                });
                return list;
            }

            list.Sort(delegate (AccountRecord a, AccountRecord b)
            {
                var sa = scoreMap[a.id];
                var sb = scoreMap[b.id];
                if (sa.Usable != sb.Usable) return sa.Usable ? -1 : 1;
                if (!sa.Usable && !sb.Usable)
                {
                    int statusCmp = sb.Score.CompareTo(sa.Score);
                    if (statusCmp != 0) return statusCmp;
                    long? ra = sa.NextResetAt;
                    long? rb = sb.NextResetAt;
                    if (ra.HasValue && rb.HasValue)
                    {
                        int rCmp = ra.Value.CompareTo(rb.Value);
                        if (rCmp != 0) return rCmp;
                    }
                    else if (ra.HasValue != rb.HasValue)
                    {
                        return ra.HasValue ? -1 : 1;
                    }
                    return a.order.CompareTo(b.order);
                }
                int cmp = sb.Score.CompareTo(sa.Score);
                if (cmp != 0) return cmp;
                int bSec = sb.SecondaryRemaining.HasValue ? sb.SecondaryRemaining.Value : -1;
                int aSec = sa.SecondaryRemaining.HasValue ? sa.SecondaryRemaining.Value : -1;
                cmp = bSec.CompareTo(aSec);
                if (cmp != 0) return cmp;
                return a.order.CompareTo(b.order);
            });
            return list;
        }

        public static string PickNextUnusedColor(List<AccountRecord> accounts)
        {
            if (accounts == null || accounts.Count == 0) return ColorPalette[0];
            var counts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            foreach (var c in ColorPalette) counts[c] = 0;
            foreach (var acc in accounts)
            {
                if (acc != null && !string.IsNullOrEmpty(acc.color) && counts.ContainsKey(acc.color))
                    counts[acc.color]++;
            }
            string bestColor = ColorPalette[0];
            int bestCount = int.MaxValue;
            foreach (var c in ColorPalette)
            {
                if (counts[c] < bestCount)
                {
                    bestCount = counts[c];
                    bestColor = c;
                }
            }
            return bestColor;
        }

        public static CountdownInfo FormatResetCountdown(long? resetsAtSec, long nowEpochMs)
        {
            if (!resetsAtSec.HasValue || resetsAtSec.Value <= 0) return null;

            var epoch = new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc);
            var targetUtc = epoch.AddSeconds(resetsAtSec.Value);
            var targetLocal = targetUtc.ToLocalTime();
            var nowUtc = epoch.AddMilliseconds(nowEpochMs);
            var remaining = targetUtc - nowUtc;

            string exactLocal = targetLocal.ToString("ddd, MMM d, h:mm tt", CultureInfo.CurrentCulture);

            if (remaining.TotalSeconds <= 0)
            {
                return new CountdownInfo
                {
                    Label = "Ready",
                    ExactLocal = exactLocal,
                    IsPast = true,
                    NeedsSecondTicks = false
                };
            }

            if (remaining.TotalDays >= 1.0)
            {
                int days = (int)Math.Floor(remaining.TotalDays);
                int hours = remaining.Hours;
                return new CountdownInfo
                {
                    Label = hours > 0 ? string.Format("{0}d {1}h", days, hours) : string.Format("{0}d", days),
                    ExactLocal = exactLocal,
                    IsPast = false,
                    NeedsSecondTicks = false
                };
            }

            if (remaining.TotalHours >= 1.0)
            {
                int hours = (int)Math.Floor(remaining.TotalHours);
                int mins = remaining.Minutes;
                return new CountdownInfo
                {
                    Label = mins > 0 ? string.Format("{0}h {1}m", hours, mins) : string.Format("{0}h", hours),
                    ExactLocal = exactLocal,
                    IsPast = false,
                    NeedsSecondTicks = false
                };
            }

            int m = (int)Math.Floor(remaining.TotalMinutes);
            int s = remaining.Seconds;
            return new CountdownInfo
            {
                Label = m > 0 ? string.Format("{0}m {1}s", m, s) : string.Format("{0}s", s),
                ExactLocal = exactLocal,
                IsPast = false,
                NeedsSecondTicks = true
            };
        }

        public static string FormatTimeAgo(long? timestampMs, long nowEpochMs)
        {
            if (!timestampMs.HasValue || timestampMs.Value <= 0) return "Never synced";
            long diffSec = (nowEpochMs - timestampMs.Value) / 1000;
            if (diffSec < 15) return "Just now";
            if (diffSec < 60) return string.Format("{0}s ago", diffSec);
            long mins = diffSec / 60;
            if (mins < 60) return string.Format("{0}m ago", mins);
            long hours = mins / 60;
            if (hours < 24) return string.Format("{0}h ago", hours);
            return string.Format("{0}d ago", hours / 24);
        }

        public static NormalizedRateWindows NormalizeWindows(RateLimitSnapshot rl)
        {
            var res = new NormalizedRateWindows();
            if (rl == null) return res;

            var p = rl.primary;
            var s = rl.secondary;
            bool pIsWeekly = p != null && p.windowDurationMins.HasValue && p.windowDurationMins.Value >= 10080;
            bool sIsShort = s != null && s.windowDurationMins.HasValue && s.windowDurationMins.Value > 0 && s.windowDurationMins.Value < 10080;

            if (pIsWeekly && s == null)
            {
                res.ShortWindow = null;
                res.WeeklyWindow = p;
                return res;
            }
            if (pIsWeekly && sIsShort)
            {
                res.ShortWindow = s;
                res.WeeklyWindow = p;
                return res;
            }
            res.ShortWindow = p;
            res.WeeklyWindow = s;
            return res;
        }

        public static long GetBankedResetCount(AccountRecord account)
        {
            if (account == null || account.snapshot == null || account.snapshot.rateLimitResetCredits == null)
                return 0;
            var summary = account.snapshot.rateLimitResetCredits;
            long count = summary.availableCount > 0 ? summary.availableCount : 0;
            if (summary.credits != null && summary.credits.Count > 0)
            {
                long availRows = summary.credits.LongCount(c =>
                    c != null && string.Equals(c.status, "available", StringComparison.OrdinalIgnoreCase));
                if (availRows > count) count = availRows;
            }
            return count;
        }

        public static List<RateLimitResetCredit> GetAvailableResetCredits(AccountRecord account)
        {
            var list = new List<RateLimitResetCredit>();
            if (account == null || account.snapshot == null || account.snapshot.rateLimitResetCredits == null)
                return list;
            var credits = account.snapshot.rateLimitResetCredits.credits;
            if (credits == null) return list;
            foreach (var c in credits)
            {
                if (c != null && string.Equals(c.status, "available", StringComparison.OrdinalIgnoreCase))
                    list.Add(c);
            }
            return list;
        }

        public static int CountReadyAccounts(List<AccountRecord> accounts, long nowSec)
        {
            if (accounts == null) return 0;
            int ready = 0;
            foreach (var acc in accounts)
            {
                if (ScoreAccount(acc, nowSec).Usable) ready++;
            }
            return ready;
        }

        public static long CountTotalBankedResets(List<AccountRecord> accounts)
        {
            if (accounts == null) return 0;
            long total = 0;
            foreach (var acc in accounts) total += GetBankedResetCount(acc);
            return total;
        }

        public static CountdownInfo FormatWindowStatus(RateLimitWindow window, long nowEpochMs)
        {
            if (window == null) return null;
            var cd = FormatResetCountdown(window.resetsAt, nowEpochMs);
            if (window.usedPercent <= 0)
            {
                return new CountdownInfo
                {
                    Label = "Ready",
                    ExactLocal = cd != null ? ("Full 100% · Resets " + cd.ExactLocal) : "Full 100% (unused window)",
                    IsPast = false,
                    NeedsSecondTicks = false,
                    IsFreshReady = true
                };
            }
            if (cd != null && cd.IsPast)
            {
                return new CountdownInfo
                {
                    Label = "Reset due",
                    ExactLocal = "Reset passed " + cd.ExactLocal + " · refresh to verify",
                    IsPast = true,
                    NeedsSecondTicks = false,
                    IsFreshReady = false
                };
            }
            return cd;
        }

        public static List<Tuple<string, string>> FindDueExhaustedResets(
            List<AccountRecord> accounts,
            long nowSec,
            HashSet<string> alreadyTriggeredKeys)
        {
            var due = new List<Tuple<string, string>>();
            if (accounts == null) return due;

            foreach (var acc in accounts)
            {
                if (acc == null || string.IsNullOrEmpty(acc.id)) continue;
                if (string.Equals(acc.status, "refreshing", StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(acc.status, "auth_expired", StringComparison.OrdinalIgnoreCase))
                    continue;
                if (acc.snapshot == null || acc.snapshot.rateLimits == null) continue;

                var rl = acc.snapshot.rateLimits;
                var windows = new List<RateLimitWindow>();
                if (rl.primary != null) windows.Add(rl.primary);
                if (rl.secondary != null) windows.Add(rl.secondary);
                if (acc.snapshot.rateLimitsByLimitId != null)
                {
                    foreach (var kv in acc.snapshot.rateLimitsByLimitId)
                    {
                        if (kv.Value == null) continue;
                        if (!string.IsNullOrEmpty(rl.limitId) &&
                            (string.Equals(kv.Key, rl.limitId, StringComparison.OrdinalIgnoreCase) ||
                             string.Equals(kv.Value.limitId, rl.limitId, StringComparison.OrdinalIgnoreCase)))
                            continue;
                        if (kv.Value.primary != null) windows.Add(kv.Value.primary);
                        if (kv.Value.secondary != null) windows.Add(kv.Value.secondary);
                    }
                }
                long syncedSec = acc.lastSyncedAt.HasValue ? (acc.lastSyncedAt.Value / 1000L) : 0L;

                foreach (var w in windows)
                {
                    if (w == null || w.usedPercent < 100 || !w.resetsAt.HasValue || w.resetsAt.Value <= 0)
                        continue;
                    if (w.resetsAt.Value > nowSec)
                        continue;
                    if (syncedSec >= w.resetsAt.Value)
                        continue;

                    string key = acc.id + ":" + w.resetsAt.Value.ToString(CultureInfo.InvariantCulture);
                    if (alreadyTriggeredKeys != null && alreadyTriggeredKeys.Contains(key))
                        continue;

                    due.Add(Tuple.Create(acc.id, key));
                    break;
                }
            }
            return due;
        }

        public static string MaskEmail(string email)
        {
            if (string.IsNullOrWhiteSpace(email)) return "Hidden";
            int at = email.IndexOf('@');
            if (at <= 0) return "••••••";
            string local = email.Substring(0, at);
            string domain = email.Substring(at + 1);
            string localMask = local.Length > 1 ? (local[0] + "•••") : "•••";
            int dot = domain.LastIndexOf('.');
            string domainMask = dot > 1 ? (domain[0] + "•••" + domain.Substring(dot)) : "•••";
            return localMask + "@" + domainMask;
        }

        public static string FormatShortDate(string isoDate)
        {
            DateTime dt;
            if (DateTime.TryParseExact(isoDate, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out dt))
            {
                return dt.ToString("MMM d", CultureInfo.CurrentCulture);
            }
            return isoDate ?? "";
        }
    }
}
