using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace CodexUsage
{
    public sealed class AccountService
    {
        private readonly string _statePath;
        private readonly string _dataDir;
        private readonly string _backupDir;
        private readonly string _grokBackupDir;
        private readonly string _codexAuthPath;
        private readonly string _grokAuthPath;
        private readonly string _claudeCredPath;
        private readonly string _claudeBackupDir;
        private readonly string _tempBaseDir;
        private readonly NativeDpapiVault _vault;
        private readonly object _stateLock = new object();
        private readonly object _binaryCacheLock = new object();
        private readonly object _backupCacheLock = new object();
        private readonly ConcurrentDictionary<string, bool> _inFlightRefreshes = new ConcurrentDictionary<string, bool>();
        private readonly ConcurrentDictionary<string, ActiveLoginEntry> _activeLogins = new ConcurrentDictionary<string, ActiveLoginEntry>();
        private readonly SemaphoreSlim _antigravityLiveGate = new SemaphoreSlim(1, 1);

        private sealed class AntigravityLeftUnchangedException : Exception
        {
            public AntigravityLeftUnchangedException(string message) : base(message) { }
        }

        private PersistedAppState _state = new PersistedAppState();
        private bool _loaded;

        private long _binaryCacheAtMs;
        private string _binaryCacheKey;
        private CodexBinaryInfo _cachedCodexBin;
        private CodexBinaryInfo _cachedGrokBin;
        private CodexBinaryInfo _cachedCursorBin;
        private CodexBinaryInfo _cachedAgBin;
        private CodexBinaryInfo _cachedClaudeBin;
        private string _lastAuthFilesStamp;
        private bool? _cachedEncryptionAvailable;
        private string _codexBackupsStamp;
        private List<BackupInfo> _cachedCodexBackups;
        private string _grokBackupsStamp;
        private List<BackupInfo> _cachedGrokBackups;

        public event Action<DashboardState> StateChanged;
        public event Action<LoginSessionEvent> LoginEvent;

        private sealed class ActiveLoginEntry
        {
            public string SessionId;
            public string Provider;
            public string EphemeralHomeDir;
            public Func<Task> CancelAsync;
            public Action Close;
            public int CleanedUp;
        }

        public AccountService(
            string statePath,
            NativeDpapiVault vault,
            string backupDir,
            string codexAuthPath = null,
            string tempBaseDir = null,
            string grokAuthPath = null,
            string grokBackupDir = null,
            string claudeCredPath = null)
        {
            _statePath = statePath;
            _dataDir = Path.GetDirectoryName(statePath) ?? Path.GetTempPath();
            _vault = vault;
            _backupDir = backupDir;
            _grokBackupDir = string.IsNullOrEmpty(grokBackupDir)
                ? Path.Combine(_dataDir, "backups-grok")
                : grokBackupDir;
            _claudeBackupDir = Path.Combine(_dataDir, "backups-claude");
            _codexAuthPath = string.IsNullOrEmpty(codexAuthPath) ? ActiveAuth.GetDefaultCodexAuthPath() : codexAuthPath;
            _grokAuthPath = string.IsNullOrEmpty(grokAuthPath) ? GrokBridge.GetDefaultGrokAuthPath() : grokAuthPath;
            _claudeCredPath = string.IsNullOrEmpty(claudeCredPath) ? ClaudeBridge.GetCredentialsPath() : claudeCredPath;
            _tempBaseDir = string.IsNullOrEmpty(tempBaseDir) ? Path.GetTempPath() : tempBaseDir;
        }

        public string DataDir { get { return _dataDir; } }

        public void Load()
        {
            lock (_stateLock)
            {
                if (_loaded) return;
                if (File.Exists(_statePath))
                {
                    try
                    {
                        string raw = File.ReadAllText(_statePath, Encoding.UTF8);
                        var parsed = JsonUtil.Deserialize<PersistedAppState>(raw);
                        if (parsed != null)
                        {
                            if (parsed.accounts == null) parsed.accounts = new List<AccountRecord>();
                            if (parsed.settings == null) parsed.settings = new AppSettings();
                            if (string.IsNullOrEmpty(parsed.settings.theme)) parsed.settings.theme = "dark";
                            if (string.IsNullOrEmpty(parsed.settings.viewMode)) parsed.settings.viewMode = "table";
                            if (string.IsNullOrEmpty(parsed.settings.sortMode)) parsed.settings.sortMode = "best";
                            if (string.IsNullOrEmpty(parsed.settings.percentDisplay)) parsed.settings.percentDisplay = "remaining";
                            parsed.settings.activeProvider = Providers.Normalize(parsed.settings.activeProvider);
                            if (parsed.settings.customCodexPath == null) parsed.settings.customCodexPath = "";
                            if (parsed.settings.customGrokPath == null) parsed.settings.customGrokPath = "";
                            if (parsed.settings.customCursorPath == null) parsed.settings.customCursorPath = "";
                            if (parsed.settings.customAntigravityPath == null) parsed.settings.customAntigravityPath = "";
                            if (parsed.settings.customClaudePath == null) parsed.settings.customClaudePath = "";
                            if (!parsed.settings.hideEmails.HasValue) parsed.settings.hideEmails = true;

                            bool mutatedOnLoad = false;
                            for (int i = 0; i < parsed.accounts.Count; i++)
                            {
                                var a = parsed.accounts[i];
                                a.provider = Providers.Normalize(a.provider);
                                if (string.Equals(a.status, "refreshing", StringComparison.OrdinalIgnoreCase))
                                    a.status = "idle";
                                if (a.note == null) a.note = "";
                                if (string.IsNullOrEmpty(a.color) || Array.IndexOf(Scoring.ColorPalette, a.color) < 0)
                                    a.color = Scoring.ColorPalette[i % Scoring.ColorPalette.Length];
                                if (string.IsNullOrEmpty(a.planType))
                                    a.planType = "unknown";
                                if (a.provider == Providers.Grok)
                                {
                                    int numPlan;
                                    if (int.TryParse(a.planType.Trim(), out numPlan))
                                    {
                                        a.planType = "x_subscription";
                                        mutatedOnLoad = true;
                                    }
                                }
                                if (UpgradeAutoEmailPrefixLabel(a))
                                    mutatedOnLoad = true;
                            }
                            _state = parsed;
                            if (mutatedOnLoad)
                            {
                                try { SaveLocked(); } catch { }
                            }
                        }
                    }
                    catch
                    {
                        _state = new PersistedAppState();
                    }
                }
                _loaded = true;
            }
        }

        private void SaveLocked()
        {
            string json = JsonUtil.Serialize(_state);
            ActiveAuth.AtomicWriteFile(_statePath, json);
        }

        public void InvalidateBinaryCache()
        {
            lock (_binaryCacheLock)
            {
                _binaryCacheAtMs = 0;
                _binaryCacheKey = null;
                _cachedCodexBin = null;
                _cachedGrokBin = null;
                _cachedCursorBin = null;
                _cachedAgBin = null;
                _cachedClaudeBin = null;
            }
        }

        private void EnsureBinaryCache(
            AppSettings settings,
            bool skipScanIfCold,
            out CodexBinaryInfo codexBin,
            out CodexBinaryInfo grokBin,
            out CodexBinaryInfo cursorBin,
            out CodexBinaryInfo agBin,
            out CodexBinaryInfo claudeBin)
        {
            string key = MakeBinaryPathsKey(settings);
            long nowMs = JsonUtil.UnixNowMs();

            lock (_binaryCacheLock)
            {
                if (_binaryCacheKey == key && (nowMs - _binaryCacheAtMs) < 300000 && _cachedCodexBin != null)
                {
                    codexBin = _cachedCodexBin;
                    grokBin = _cachedGrokBin;
                    cursorBin = _cachedCursorBin;
                    agBin = _cachedAgBin;
                    claudeBin = _cachedClaudeBin;
                    return;
                }
                if (skipScanIfCold && _cachedCodexBin != null)
                {
                    codexBin = _cachedCodexBin;
                    grokBin = _cachedGrokBin;
                    cursorBin = _cachedCursorBin;
                    agBin = _cachedAgBin;
                    claudeBin = _cachedClaudeBin;
                    return;
                }
            }

            if (skipScanIfCold)
            {
                codexBin = new CodexBinaryInfo { found = false };
                grokBin = new CodexBinaryInfo { found = false };
                cursorBin = new CodexBinaryInfo { found = false };
                agBin = new CodexBinaryInfo { found = false };
                claudeBin = new CodexBinaryInfo { found = false };
                return;
            }

            CodexBinaryInfo cBin = null;
            CodexBinaryInfo gBin = null;
            CodexBinaryInfo curBin = null;
            CodexBinaryInfo aBin = null;
            CodexBinaryInfo clBin = null;
            Parallel.Invoke(
                delegate { cBin = CodexBridge.InspectCodexBinary(settings.customCodexPath); },
                delegate { gBin = GrokBridge.InspectGrokBinary(settings.customGrokPath); },
                delegate { curBin = GrokBridge.InspectCursorBinary(settings.customCursorPath); },
                delegate { aBin = AntigravityBridge.InspectAntigravityBinary(settings.customAntigravityPath); },
                delegate { clBin = ClaudeBridge.InspectClaudeBinary(settings.customClaudePath); });

            lock (_binaryCacheLock)
            {
                _binaryCacheKey = key;
                _binaryCacheAtMs = JsonUtil.UnixNowMs();
                _cachedCodexBin = cBin;
                _cachedGrokBin = gBin;
                _cachedCursorBin = curBin;
                _cachedAgBin = aBin;
                _cachedClaudeBin = clBin;
            }

            codexBin = cBin;
            grokBin = gBin;
            cursorBin = curBin;
            agBin = aBin;
            claudeBin = clBin;
        }

        public Task<DashboardState> WarmBinaryCacheAsync()
        {
            return Task.Run(delegate
            {
                return EmitState();
            });
        }

        private string SyncNewerActiveTokenBackToVault()
        {
            List<AccountRecord> accountsCopy;
            lock (_stateLock) { accountsCopy = Scoring.FilterByProvider(_state.accounts, Providers.Codex); }

            var active = ActiveAuth.ReadActiveCodexAuth(_codexAuthPath, accountsCopy);
            if (active.RawText == null || active.Metadata == null || string.IsNullOrEmpty(active.Status.matchedAccountId))
                return null;

            AccountRecord matched = null;
            lock (_stateLock)
            {
                matched = _state.accounts.FirstOrDefault(a => a.id == active.Status.matchedAccountId);
                if (matched == null) return null;
                if (!ActiveAuth.IsNewerAuthRefresh(active.Metadata.LastRefresh, matched.lastAuthRefresh))
                    return null;
            }

            if (_vault.IsAvailable())
            {
                _vault.SetAuthJson(matched.id, active.RawText);
                lock (_stateLock)
                {
                    matched.lastAuthRefresh = active.Metadata.LastRefresh;
                    if (active.Metadata.PlanType != "unknown")
                        matched.planType = active.Metadata.PlanType;
                    if (!string.IsNullOrEmpty(active.Metadata.SubscriptionActiveUntil))
                        matched.subscriptionActiveUntil = active.Metadata.SubscriptionActiveUntil;
                    SaveLocked();
                }
                return matched.id;
            }
            return null;
        }

        private string SyncNewerActiveGrokTokenBackToVault()
        {
            List<AccountRecord> grokAccounts;
            lock (_stateLock) { grokAccounts = Scoring.FilterByProvider(_state.accounts, Providers.Grok); }

            var active = GrokBridge.ReadActiveGrokAuth(_grokAuthPath, grokAccounts);
            if (active.RawText == null || active.Metadata == null || string.IsNullOrEmpty(active.Status.matchedAccountId))
                return null;

            AccountRecord matched = null;
            lock (_stateLock)
            {
                matched = _state.accounts.FirstOrDefault(a => a.id == active.Status.matchedAccountId);
                if (matched == null) return null;

                bool newer = false;
                if (ActiveAuth.IsNewerAuthRefresh(active.Metadata.LastRefresh, matched.lastAuthRefresh))
                {
                    newer = true;
                }
                else if (string.IsNullOrEmpty(active.Metadata.LastRefresh) && _vault.IsAvailable())
                {
                    try
                    {
                        string existingJson = _vault.GetAuthJson(matched.id);
                        if (!string.IsNullOrEmpty(existingJson))
                        {
                            var existingMeta = GrokBridge.ParseGrokAuthJson(existingJson);
                            if (active.Metadata.ExpiresAtSec.HasValue &&
                                (!existingMeta.ExpiresAtSec.HasValue || active.Metadata.ExpiresAtSec.Value > existingMeta.ExpiresAtSec.Value))
                                newer = true;
                        }
                    }
                    catch { }
                }

                if (!newer) return null;
            }

            if (_vault.IsAvailable())
            {
                _vault.SetAuthJson(matched.id, active.RawText);
                lock (_stateLock)
                {
                    if (!string.IsNullOrEmpty(active.Metadata.LastRefresh))
                        matched.lastAuthRefresh = active.Metadata.LastRefresh;
                    if (active.Metadata.PlanType != "unknown")
                        matched.planType = active.Metadata.PlanType;
                    SaveLocked();
                }
                return matched.id;
            }
            return null;
        }

        private static string GetFileStamp(string path)
        {
            try
            {
                if (string.IsNullOrEmpty(path) || !File.Exists(path)) return "0";
                var fi = new FileInfo(path);
                return fi.LastWriteTimeUtc.Ticks.ToString() + ":" + fi.Length.ToString();
            }
            catch
            {
                return "err";
            }
        }

        private string GetAuthFilesStamp()
        {
            return GetFileStamp(_codexAuthPath) + "|" + GetFileStamp(_grokAuthPath) + "|" + GetFileStamp(_claudeCredPath);
        }

        public bool RefreshIfExternalAuthChanged()
        {
            Load();
            string stamp = GetAuthFilesStamp();
            string prev = _lastAuthFilesStamp;
            if (prev == null)
            {
                _lastAuthFilesStamp = stamp;
                return false;
            }
            if (string.Equals(stamp, prev, StringComparison.Ordinal))
                return false;

            EmitState();
            return true;
        }

        private static string GetDirectoryStamp(string dirPath, string pattern)
        {
            try
            {
                if (string.IsNullOrEmpty(dirPath) || !Directory.Exists(dirPath)) return "missing";
                var files = Directory.GetFiles(dirPath, pattern);
                return Directory.GetLastWriteTimeUtc(dirPath).Ticks.ToString() + ":" + files.Length.ToString();
            }
            catch
            {
                return "err";
            }
        }

        private List<BackupInfo> GetCachedCodexBackups()
        {
            string stamp = GetDirectoryStamp(_backupDir, "auth-backup-*.json");
            lock (_backupCacheLock)
            {
                if (_cachedCodexBackups != null && string.Equals(_codexBackupsStamp, stamp, StringComparison.Ordinal))
                    return new List<BackupInfo>(_cachedCodexBackups);
            }
            var fresh = ActiveAuth.ListAuthBackups(_backupDir);
            foreach (var b in fresh) b.provider = Providers.Codex;
            lock (_backupCacheLock)
            {
                _codexBackupsStamp = stamp;
                _cachedCodexBackups = fresh;
                return new List<BackupInfo>(fresh);
            }
        }

        private List<BackupInfo> GetCachedGrokBackups()
        {
            string stamp = GetDirectoryStamp(_grokBackupDir, "grok-auth-backup-*.json");
            lock (_backupCacheLock)
            {
                if (_cachedGrokBackups != null && string.Equals(_grokBackupsStamp, stamp, StringComparison.Ordinal))
                    return new List<BackupInfo>(_cachedGrokBackups);
            }
            var fresh = GrokBridge.ListGrokBackups(_grokBackupDir);
            lock (_backupCacheLock)
            {
                _grokBackupsStamp = stamp;
                _cachedGrokBackups = fresh;
                return new List<BackupInfo>(fresh);
            }
        }

        private static AppSettings CloneSettings(AppSettings s)
        {
            if (s == null) return new AppSettings();
            return new AppSettings
            {
                theme = s.theme,
                viewMode = s.viewMode,
                sortMode = s.sortMode,
                percentDisplay = s.percentDisplay,
                activeProvider = s.activeProvider,
                activeAntigravityAccountId = s.activeAntigravityAccountId,
                customCodexPath = s.customCodexPath,
                customGrokPath = s.customGrokPath,
                customCursorPath = s.customCursorPath,
                customAntigravityPath = s.customAntigravityPath,
                customClaudePath = s.customClaudePath,
                hideEmails = s.hideEmails,
                autoRefreshMins = s.autoRefreshMins,
                windowWidth = s.windowWidth,
                windowHeight = s.windowHeight,
                windowMaximized = s.windowMaximized
            };
        }

        private static AccountRecord CloneAccountShallow(AccountRecord a)
        {
            if (a == null) return null;
            return new AccountRecord
            {
                id = a.id,
                provider = a.provider,
                label = a.label,
                color = a.color,
                note = a.note,
                order = a.order,
                email = a.email,
                displayName = a.displayName,
                chatgptAccountId = a.chatgptAccountId,
                providerAccountId = a.providerAccountId,
                userSub = a.userSub,
                planType = a.planType,
                subscriptionActiveUntil = a.subscriptionActiveUntil,
                cursorProfileDir = a.cursorProfileDir,
                addedAt = a.addedAt,
                lastSyncedAt = a.lastSyncedAt,
                lastAuthRefresh = a.lastAuthRefresh,
                snapshot = a.snapshot,
                status = a.status,
                errorMessage = a.errorMessage
            };
        }

        public DashboardState GetDashboardState(bool skipBinaryScan = false)
        {
            Load();
            _lastAuthFilesStamp = GetAuthFilesStamp();
            SyncNewerActiveTokenBackToVault();
            SyncNewerActiveGrokTokenBackToVault();

            List<AccountRecord> accountsSnapshot;
            AppSettings settingsSnapshot;
            lock (_stateLock)
            {
                accountsSnapshot = new List<AccountRecord>(_state.accounts.Count);
                for (int i = 0; i < _state.accounts.Count; i++)
                    accountsSnapshot.Add(CloneAccountShallow(_state.accounts[i]));
                settingsSnapshot = CloneSettings(_state.settings);
            }

            var codexAccounts = Scoring.FilterByProvider(accountsSnapshot, Providers.Codex);
            var grokAccounts = Scoring.FilterByProvider(accountsSnapshot, Providers.Grok);
            var claudeAccounts = Scoring.FilterByProvider(accountsSnapshot, Providers.Claude);

            var activeCodex = ActiveAuth.ReadActiveCodexAuth(_codexAuthPath, codexAccounts);
            var activeGrok = GrokBridge.ReadActiveGrokAuth(_grokAuthPath, grokAccounts);
            var activeClaude = ClaudeBridge.ReadActiveClaudeAuth(_claudeCredPath, claudeAccounts);

            CodexBinaryInfo codexBinary, grokBinary, cursorBinary, agBinary, claudeBinary;
            EnsureBinaryCache(settingsSnapshot, skipBinaryScan, out codexBinary, out grokBinary, out cursorBinary, out agBinary, out claudeBinary);

            if (!_cachedEncryptionAvailable.HasValue || !_cachedEncryptionAvailable.Value)
                _cachedEncryptionAvailable = _vault.IsAvailable();
            bool encAvail = _cachedEncryptionAvailable.Value;
            var codexBackups = GetCachedCodexBackups();
            var grokBackups = GetCachedGrokBackups();

            return new DashboardState
            {
                accounts = accountsSnapshot,
                settings = settingsSnapshot,
                activeCodex = activeCodex.Status,
                activeGrok = activeGrok.Status,
                activeClaude = activeClaude,
                codexBinary = codexBinary,
                grokBinary = grokBinary,
                cursorBinary = cursorBinary,
                antigravityBinary = agBinary,
                claudeBinary = claudeBinary,
                encryptionAvailable = encAvail,
                backups = codexBackups,
                grokBackups = grokBackups
            };
        }

        private DashboardState EmitState(bool skipBinaryScan = false)
        {
            var snap = GetDashboardState(skipBinaryScan);
            var handler = StateChanged;
            if (handler != null)
            {
                try { handler(snap); } catch { }
            }
            return snap;
        }

        private void EmitLogin(LoginSessionEvent ev)
        {
            var handler = LoginEvent;
            if (handler != null)
            {
                try { handler(ev); } catch { }
            }
        }

        private static string GetEmailPrefix(string email)
        {
            if (string.IsNullOrWhiteSpace(email)) return null;
            int at = email.IndexOf('@');
            return at > 0 ? email.Substring(0, at).Trim() : null;
        }

        private static bool IsAutoGeneratedLabel(AccountRecord acc)
        {
            if (acc == null || string.IsNullOrWhiteSpace(acc.label)) return true;
            string lbl = acc.label.Trim();
            string emailPrefix = GetEmailPrefix(acc.email);
            if (!string.IsNullOrEmpty(emailPrefix) && string.Equals(lbl, emailPrefix, StringComparison.OrdinalIgnoreCase))
                return true;
            if (lbl.StartsWith("Cursor #", StringComparison.OrdinalIgnoreCase) ||
                lbl.StartsWith("Account ", StringComparison.OrdinalIgnoreCase))
                return true;
            return false;
        }

        private static bool UpgradeAutoEmailPrefixLabel(AccountRecord acc)
        {
            if (acc == null || string.IsNullOrWhiteSpace(acc.displayName)) return false;
            string cleanName = acc.displayName.Trim();
            if (cleanName.Length == 0 || cleanName.Length > 32) return false;
            if (IsAutoGeneratedLabel(acc) && !string.Equals(acc.label, cleanName, StringComparison.Ordinal))
            {
                acc.label = cleanName;
                return true;
            }
            return false;
        }

        private string DefaultLabelForLocked(string provider, string email, string displayName)
        {
            if (!string.IsNullOrWhiteSpace(displayName))
            {
                string trimmed = displayName.Trim();
                if (trimmed.Length <= 32) return trimmed;
            }
            string prefix = GetEmailPrefix(email);
            if (!string.IsNullOrEmpty(prefix) && prefix.Length <= 24)
                return prefix;

            int provCount = _state.accounts.Count(a => Providers.Normalize(a.provider) == provider);
            if (provider == Providers.Grok) return string.Format("Cursor #{0}", provCount + 1);
            if (provider == Providers.Antigravity) return provCount == 0 ? "Antigravity" : string.Format("Antigravity #{0}", provCount + 1);
            if (provider == Providers.Claude) return provCount == 0 ? "Claude" : string.Format("Claude #{0}", provCount + 1);
            return string.Format("Account {0}", provCount + 1);
        }

        public ImportAccountResult UpsertAccountFromAuthJson(
            string authJsonText,
            string label = null,
            string color = null,
            string note = null,
            string targetAccountId = null)
        {
            Load();
            var meta = ActiveAuth.ParseAuthJsonMetadata(authJsonText);
            if (!meta.HasTokens)
            {
                throw new InvalidOperationException(
                    "This auth.json does not contain ChatGPT OAuth tokens (found API key only or empty tokens).");
            }

            AccountRecord existing = null;
            lock (_stateLock)
            {
                if (!string.IsNullOrEmpty(targetAccountId))
                    existing = _state.accounts.FirstOrDefault(a => a.id == targetAccountId);
                if (existing == null)
                    existing = _state.accounts.FirstOrDefault(a =>
                        Providers.Normalize(a.provider) == Providers.Codex &&
                        ActiveAuth.DoesAuthMatchAccount(meta, a));
            }

            if (existing != null)
            {
                _vault.SetAuthJson(existing.id, authJsonText);
                lock (_stateLock)
                {
                    existing.provider = Providers.Codex;
                    if (!string.IsNullOrEmpty(meta.Email)) existing.email = meta.Email;
                    if (!string.IsNullOrEmpty(meta.DisplayName)) existing.displayName = meta.DisplayName;
                    if (!string.IsNullOrEmpty(meta.ChatgptAccountId)) existing.chatgptAccountId = meta.ChatgptAccountId;
                    if (!string.IsNullOrEmpty(meta.UserSub)) existing.userSub = meta.UserSub;
                    if (meta.PlanType != "unknown") existing.planType = meta.PlanType;
                    if (!string.IsNullOrEmpty(meta.SubscriptionActiveUntil)) existing.subscriptionActiveUntil = meta.SubscriptionActiveUntil;
                    if (!string.IsNullOrEmpty(meta.LastRefresh)) existing.lastAuthRefresh = meta.LastRefresh;
                    if (!string.IsNullOrWhiteSpace(label)) existing.label = label.Trim();
                    if (!string.IsNullOrEmpty(color)) existing.color = color;
                    if (note != null) existing.note = note;
                    existing.status = "idle";
                    existing.errorMessage = null;
                    SaveLocked();
                }
                return new ImportAccountResult { account = existing, wasUpdated = true };
            }

            string id = Guid.NewGuid().ToString();
            _vault.SetAuthJson(id, authJsonText);

            AccountRecord record;
            lock (_stateLock)
            {
                var provAccs = _state.accounts.Where(a => Providers.Normalize(a.provider) == Providers.Codex).ToList();
                int nextOrder = provAccs.Count == 0 ? 0 : (provAccs.Max(a => a.order) + 1);
                string defaultColor = Scoring.PickNextUnusedColor(provAccs);
                record = new AccountRecord
                {
                    id = id,
                    provider = Providers.Codex,
                    label = !string.IsNullOrWhiteSpace(label) ? label.Trim() : DefaultLabelForLocked(Providers.Codex, meta.Email, meta.DisplayName),
                    color = !string.IsNullOrEmpty(color) ? color : defaultColor,
                    note = note ?? "",
                    order = nextOrder,
                    email = meta.Email,
                    displayName = meta.DisplayName,
                    chatgptAccountId = meta.ChatgptAccountId,
                    userSub = meta.UserSub,
                    planType = meta.PlanType,
                    subscriptionActiveUntil = meta.SubscriptionActiveUntil,
                    addedAt = JsonUtil.UnixNowMs(),
                    lastSyncedAt = null,
                    lastAuthRefresh = meta.LastRefresh,
                    snapshot = null,
                    status = "idle",
                    errorMessage = null
                };
                _state.accounts.Add(record);
                SaveLocked();
            }

            return new ImportAccountResult { account = record, wasUpdated = false };
        }

        public async Task<ImportAccountResult> ImportActiveCodexAsync()
        {
            Load();
            if (!File.Exists(_codexAuthPath))
                throw new FileNotFoundException("No active Codex login found at " + _codexAuthPath);
            string rawText = File.ReadAllText(_codexAuthPath, Encoding.UTF8);
            var res = UpsertAccountFromAuthJson(rawText);
            EmitState();
            await RefreshAccountAsync(res.account.id).ConfigureAwait(false);
            var fresh = GetDashboardState();
            var updated = fresh.accounts.FirstOrDefault(a => a.id == res.account.id) ?? res.account;
            return new ImportAccountResult { account = updated, wasUpdated = res.wasUpdated };
        }

        public async Task<ImportAccountResult> ImportAuthFileAsync(string filePath)
        {
            string rawText = File.ReadAllText(filePath, Encoding.UTF8);
            var res = UpsertAccountFromAuthJson(rawText);
            EmitState();
            await RefreshAccountAsync(res.account.id).ConfigureAwait(false);
            var fresh = GetDashboardState();
            var updated = fresh.accounts.FirstOrDefault(a => a.id == res.account.id) ?? res.account;
            return new ImportAccountResult { account = updated, wasUpdated = res.wasUpdated };
        }

        public ImportAccountResult UpsertGrokAccountFromAuthJson(
            string authJsonText,
            string label = null,
            string color = null,
            string note = null,
            string targetAccountId = null)
        {
            Load();
            var meta = GrokBridge.ParseGrokAuthJson(authJsonText);
            if (!meta.HasTokens)
            {
                string keyHint = "";
                try
                {
                    var d = JsonUtil.DeserializeDict(authJsonText);
                    if (d != null && d.Count > 0)
                        keyHint = " (keys: " + string.Join(", ", d.Keys.Take(6)) + ")";
                }
                catch { }
                throw new InvalidOperationException(
                    "This Grok auth.json does not contain OAuth access or refresh tokens" + keyHint + ".");
            }

            AccountRecord existing = null;
            lock (_stateLock)
            {
                if (!string.IsNullOrEmpty(targetAccountId))
                    existing = _state.accounts.FirstOrDefault(a => a.id == targetAccountId);
                if (existing == null)
                    existing = _state.accounts.FirstOrDefault(a => GrokBridge.DoesGrokAuthMatchAccount(meta, a));
            }

            if (existing != null)
            {
                _vault.SetAuthJson(existing.id, authJsonText);
                lock (_stateLock)
                {
                    existing.provider = Providers.Grok;
                    if (!string.IsNullOrEmpty(meta.Email)) existing.email = meta.Email;
                    if (!string.IsNullOrEmpty(meta.DisplayName)) existing.displayName = meta.DisplayName;
                    if (!string.IsNullOrEmpty(meta.AccountId)) existing.providerAccountId = meta.AccountId;
                    if (!string.IsNullOrEmpty(meta.UserSub)) existing.userSub = meta.UserSub;
                    if (meta.PlanType != "unknown") existing.planType = meta.PlanType;
                    if (!string.IsNullOrEmpty(meta.LastRefresh)) existing.lastAuthRefresh = meta.LastRefresh;
                    if (!string.IsNullOrWhiteSpace(label)) existing.label = label.Trim();
                    if (!string.IsNullOrEmpty(color)) existing.color = color;
                    if (note != null) existing.note = note;
                    existing.status = "idle";
                    existing.errorMessage = null;
                    SaveLocked();
                }
                return new ImportAccountResult { account = existing, wasUpdated = true };
            }

            string id = Guid.NewGuid().ToString();
            _vault.SetAuthJson(id, authJsonText);

            AccountRecord record;
            lock (_stateLock)
            {
                var provAccs = _state.accounts.Where(a => Providers.Normalize(a.provider) == Providers.Grok).ToList();
                int nextOrder = provAccs.Count == 0 ? 0 : (provAccs.Max(a => a.order) + 1);
                string defaultColor = Scoring.PickNextUnusedColor(provAccs);
                string resolvedLabel = !string.IsNullOrWhiteSpace(label)
                    ? label.Trim()
                    : DefaultLabelForLocked(Providers.Grok, meta.Email, meta.DisplayName);

                record = new AccountRecord
                {
                    id = id,
                    provider = Providers.Grok,
                    label = resolvedLabel,
                    color = !string.IsNullOrEmpty(color) ? color : defaultColor,
                    note = note ?? "",
                    order = nextOrder,
                    email = meta.Email,
                    displayName = meta.DisplayName,
                    providerAccountId = meta.AccountId,
                    userSub = meta.UserSub,
                    planType = meta.PlanType != "unknown" ? meta.PlanType : "x_subscription",
                    cursorProfileDir = GrokBridge.GetDefaultCursorProfileDir(_dataDir, id, resolvedLabel),
                    addedAt = JsonUtil.UnixNowMs(),
                    lastSyncedAt = null,
                    lastAuthRefresh = meta.LastRefresh,
                    snapshot = null,
                    status = "idle",
                    errorMessage = null
                };
                _state.accounts.Add(record);
                SaveLocked();
            }

            return new ImportAccountResult { account = record, wasUpdated = false };
        }

        public async Task<ImportAccountResult> ImportActiveGrokAsync()
        {
            Load();
            if (!File.Exists(_grokAuthPath))
                throw new FileNotFoundException("No active Grok CLI login found at " + _grokAuthPath);
            string rawText = File.ReadAllText(_grokAuthPath, Encoding.UTF8);
            var res = UpsertGrokAccountFromAuthJson(rawText);
            EmitState();
            await RefreshAccountAsync(res.account.id).ConfigureAwait(false);
            var fresh = GetDashboardState();
            var updated = fresh.accounts.FirstOrDefault(a => a.id == res.account.id) ?? res.account;
            return new ImportAccountResult { account = updated, wasUpdated = res.wasUpdated };
        }

        public async Task<ImportAccountResult> ImportGrokAuthFileAsync(string filePath)
        {
            string rawText = File.ReadAllText(filePath, Encoding.UTF8);
            var res = UpsertGrokAccountFromAuthJson(rawText);
            EmitState();
            await RefreshAccountAsync(res.account.id).ConfigureAwait(false);
            var fresh = GetDashboardState();
            var updated = fresh.accounts.FirstOrDefault(a => a.id == res.account.id) ?? res.account;
            return new ImportAccountResult { account = updated, wasUpdated = res.wasUpdated };
        }

        public string LaunchCursorProfile(string accountId)
        {
            Load();
            string customCursor;
            string profileDir;
            lock (_stateLock)
            {
                var acc = _state.accounts.FirstOrDefault(a => a.id == accountId);
                if (acc == null) throw new InvalidOperationException("Account not found.");
                customCursor = _state.settings.customCursorPath;
                if (string.IsNullOrWhiteSpace(acc.cursorProfileDir))
                {
                    acc.cursorProfileDir = GrokBridge.GetDefaultCursorProfileDir(_dataDir, acc.id, acc.label);
                    SaveLocked();
                }
                profileDir = acc.cursorProfileDir;
            }
            return GrokBridge.LaunchCursorProfile(customCursor, profileDir);
        }

        public DashboardState SetCursorProfileDir(string accountId, string profileDir)
        {
            Load();
            lock (_stateLock)
            {
                var acc = _state.accounts.FirstOrDefault(a => a.id == accountId);
                if (acc == null) throw new InvalidOperationException("Account not found.");
                acc.cursorProfileDir = string.IsNullOrWhiteSpace(profileDir)
                    ? GrokBridge.GetDefaultCursorProfileDir(_dataDir, acc.id, acc.label)
                    : profileDir.Trim();
                SaveLocked();
            }
            return EmitState();
        }

        public ImportAccountResult UpsertAntigravityAccount(AntigravityManualInput input, string targetAccountId = null)
        {
            Load();
            if (input == null) throw new ArgumentNullException("input");

            long nowMs = JsonUtil.UnixNowMs();
            var snap = AntigravityBridge.BuildSnapshot(input, nowMs);

            AccountRecord existing = null;
            bool wasUpdated = false;
            lock (_stateLock)
            {
                if (!string.IsNullOrEmpty(targetAccountId))
                    existing = _state.accounts.FirstOrDefault(a => a.id == targetAccountId);
                if (existing == null && !string.IsNullOrWhiteSpace(input.Email))
                {
                    existing = _state.accounts.FirstOrDefault(a =>
                        Providers.Normalize(a.provider) == Providers.Antigravity &&
                        string.Equals(a.email, input.Email.Trim(), StringComparison.OrdinalIgnoreCase));
                }

                if (existing != null)
                {
                    wasUpdated = true;
                    existing.provider = Providers.Antigravity;
                    if (!string.IsNullOrWhiteSpace(input.Label)) existing.label = input.Label.Trim();
                    if (!string.IsNullOrWhiteSpace(input.Email)) existing.email = input.Email.Trim();
                    if (!string.IsNullOrWhiteSpace(input.PlanType)) existing.planType = input.PlanType.Trim();
                    if (!string.IsNullOrWhiteSpace(input.Color)) existing.color = input.Color;
                    if (input.Note != null) existing.note = input.Note.Trim();
                    existing.snapshot = snap;
                    existing.lastSyncedAt = nowMs;
                    existing.status = "ok";
                    existing.errorMessage = null;
                    SaveLocked();
                }
                else
                {
                    var provAccs = _state.accounts.Where(a => Providers.Normalize(a.provider) == Providers.Antigravity).ToList();
                    int nextOrder = provAccs.Count == 0 ? 0 : (provAccs.Max(a => a.order) + 1);
                    string defaultColor = Scoring.PickNextUnusedColor(provAccs);

                    existing = new AccountRecord
                    {
                        id = Guid.NewGuid().ToString(),
                        provider = Providers.Antigravity,
                        label = !string.IsNullOrWhiteSpace(input.Label)
                            ? input.Label.Trim()
                            : DefaultLabelForLocked(Providers.Antigravity, input.Email, null),
                        email = !string.IsNullOrWhiteSpace(input.Email) ? input.Email.Trim() : null,
                        planType = !string.IsNullOrWhiteSpace(input.PlanType) ? input.PlanType.Trim() : "ai_pro",
                        color = !string.IsNullOrWhiteSpace(input.Color) ? input.Color : defaultColor,
                        note = input.Note != null ? input.Note.Trim() : "",
                        order = nextOrder,
                        addedAt = nowMs,
                        lastSyncedAt = nowMs,
                        snapshot = snap,
                        status = "ok",
                        errorMessage = null
                    };
                    _state.accounts.Add(existing);
                    SaveLocked();
                }
            }

            EmitState();
            return new ImportAccountResult { account = existing, wasUpdated = wasUpdated };
        }

        public async Task<ImportAccountResult> SyncActiveAntigravityAsync(
            string label = null,
            string color = null,
            string note = null,
            string email = null,
            bool createNew = false)
        {
            Load();
            string customAgPath;
            lock (_stateLock)
            {
                customAgPath = _state.settings.customAntigravityPath;
            }

            var live = await FetchAntigravityLiveGuardedAsync(customAgPath).ConfigureAwait(false);
            long nowMs = JsonUtil.UnixNowMs();
            string resolvedEmail = !string.IsNullOrWhiteSpace(live.Email) ? live.Email.Trim() : (!string.IsNullOrWhiteSpace(email) ? email.Trim() : null);

            AccountRecord target;
            bool wasUpdated = false;
            lock (_stateLock)
            {
                target = null;
                var agAccs = _state.accounts.Where(a => Providers.Normalize(a.provider) == Providers.Antigravity).ToList();
                if (!string.IsNullOrWhiteSpace(resolvedEmail))
                {
                    target = agAccs.FirstOrDefault(a =>
                        string.Equals(a.email, resolvedEmail, StringComparison.OrdinalIgnoreCase));
                    if (target == null && !createNew)
                    {
                        target = agAccs.FirstOrDefault(a => string.IsNullOrWhiteSpace(a.email));
                    }
                }
                else if (!createNew)
                {
                    if (!string.IsNullOrWhiteSpace(label))
                    {
                        target = agAccs.FirstOrDefault(a =>
                            string.Equals(a.label, label.Trim(), StringComparison.OrdinalIgnoreCase));
                    }
                    if (target == null && agAccs.Count == 1 && string.IsNullOrWhiteSpace(label))
                    {
                        target = agAccs[0];
                    }
                }

                if (target != null)
                {
                    wasUpdated = true;
                    target.provider = Providers.Antigravity;
                    if (!string.IsNullOrWhiteSpace(resolvedEmail)) target.email = resolvedEmail;
                    if (!string.IsNullOrWhiteSpace(live.PlanType) && live.PlanType != "unknown")
                        target.planType = live.PlanType;
                    if (!string.IsNullOrWhiteSpace(label)) target.label = label.Trim();
                    if (!string.IsNullOrWhiteSpace(color)) target.color = color.Trim();
                    if (note != null && note.Trim().Length > 0) target.note = note.Trim();
                    target.snapshot = live.Snapshot;
                    target.lastSyncedAt = nowMs;
                    target.status = "ok";
                    target.errorMessage = null;
                    _state.settings.activeAntigravityAccountId = target.id;
                    SaveLocked();
                }
                else
                {
                    int nextOrder = agAccs.Count == 0 ? 0 : (agAccs.Max(a => a.order) + 1);
                    string pickedColor = !string.IsNullOrWhiteSpace(color)
                        ? color.Trim()
                        : (agAccs.Count == 0 ? "blue" : Scoring.PickNextUnusedColor(agAccs));
                    string pickedLabel = !string.IsNullOrWhiteSpace(label)
                        ? label.Trim()
                        : (agAccs.Count == 0 ? "Antigravity" : DefaultLabelForLocked(Providers.Antigravity, resolvedEmail, null));

                    target = new AccountRecord
                    {
                        id = Guid.NewGuid().ToString(),
                        provider = Providers.Antigravity,
                        label = pickedLabel,
                        email = resolvedEmail,
                        planType = !string.IsNullOrWhiteSpace(live.PlanType) ? live.PlanType : "unknown",
                        color = pickedColor,
                        note = note != null ? note.Trim() : "",
                        order = nextOrder,
                        addedAt = nowMs,
                        lastSyncedAt = nowMs,
                        snapshot = live.Snapshot,
                        status = "ok",
                        errorMessage = null
                    };
                    _state.accounts.Add(target);
                    _state.settings.activeAntigravityAccountId = target.id;
                    SaveLocked();
                }
            }

            EmitState();
            return new ImportAccountResult { account = target, wasUpdated = wasUpdated };
        }

        public ImportAccountResult UpsertClaudeAccountFromCredentialsJson(
            string credJsonText,
            string label = null,
            string color = null,
            string note = null,
            string targetAccountId = null,
            string emailOverride = null,
            string planOverride = null)
        {
            Load();
            var meta = ClaudeBridge.ParseCredentialsMetadata(credJsonText);
            if (!meta.HasTokens)
                throw new InvalidOperationException("Claude credentials file does not contain OAuth tokens.");
            if (!_vault.IsAvailable())
                throw new InvalidOperationException("Windows DPAPI credential encryption is unavailable.");

            string resolvedEmail = !string.IsNullOrWhiteSpace(emailOverride) ? emailOverride.Trim() : meta.Email;
            string resolvedPlan = !string.IsNullOrWhiteSpace(planOverride) && planOverride != "unknown"
                ? ClaudeBridge.NormalizePlan(planOverride)
                : (!string.IsNullOrWhiteSpace(meta.PlanType) && meta.PlanType != "unknown" ? meta.PlanType : "pro");

            AccountRecord existing = null;
            lock (_stateLock)
            {
                var claudeAccounts = _state.accounts.Where(a => Providers.Normalize(a.provider) == Providers.Claude).ToList();
                if (!string.IsNullOrEmpty(targetAccountId))
                    existing = claudeAccounts.FirstOrDefault(a => a.id == targetAccountId);
                if (existing == null && !string.IsNullOrWhiteSpace(resolvedEmail))
                    existing = claudeAccounts.FirstOrDefault(a => !string.IsNullOrWhiteSpace(a.email) && string.Equals(a.email, resolvedEmail, StringComparison.OrdinalIgnoreCase));
                if (existing == null && !string.IsNullOrEmpty(meta.TokenFingerprint))
                    existing = claudeAccounts.FirstOrDefault(a => !string.IsNullOrEmpty(a.providerAccountId) && string.Equals(a.providerAccountId, meta.TokenFingerprint, StringComparison.OrdinalIgnoreCase));
            }

            if (existing != null)
            {
                _vault.SetAuthJson(existing.id, credJsonText);
                lock (_stateLock)
                {
                    existing.provider = Providers.Claude;
                    if (!string.IsNullOrWhiteSpace(resolvedEmail)) existing.email = resolvedEmail;
                    if (!string.IsNullOrWhiteSpace(resolvedPlan) && resolvedPlan != "unknown") existing.planType = resolvedPlan;
                    if (!string.IsNullOrEmpty(meta.TokenFingerprint)) existing.providerAccountId = meta.TokenFingerprint;
                    if (!string.IsNullOrWhiteSpace(label)) existing.label = label.Trim();
                    if (!string.IsNullOrWhiteSpace(color)) existing.color = color.Trim();
                    if (note != null && note.Trim().Length > 0) existing.note = note.Trim();
                    if (existing.status == "auth_expired" || existing.status == "error")
                    {
                        existing.status = "ok";
                        existing.errorMessage = null;
                    }
                    SaveLocked();
                }
                return new ImportAccountResult { account = existing, wasUpdated = true };
            }

            string id = Guid.NewGuid().ToString();
            _vault.SetAuthJson(id, credJsonText);

            AccountRecord record;
            lock (_stateLock)
            {
                var claudeAccounts = _state.accounts.Where(a => Providers.Normalize(a.provider) == Providers.Claude).ToList();
                int nextOrder = claudeAccounts.Count == 0 ? 0 : (claudeAccounts.Max(a => a.order) + 1);
                string defaultColor = claudeAccounts.Count == 0 ? "amber" : Scoring.PickNextUnusedColor(claudeAccounts);
                string resolvedLabel = !string.IsNullOrWhiteSpace(label)
                    ? label.Trim()
                    : DefaultLabelForLocked(Providers.Claude, resolvedEmail, null);

                record = new AccountRecord
                {
                    id = id,
                    provider = Providers.Claude,
                    label = resolvedLabel,
                    color = !string.IsNullOrWhiteSpace(color) ? color.Trim() : defaultColor,
                    note = note != null ? note.Trim() : "",
                    order = nextOrder,
                    email = resolvedEmail,
                    providerAccountId = meta.TokenFingerprint,
                    planType = resolvedPlan,
                    addedAt = JsonUtil.UnixNowMs(),
                    status = "idle"
                };
                _state.accounts.Add(record);
                SaveLocked();
            }

            return new ImportAccountResult { account = record, wasUpdated = false };
        }

        public async Task<ImportAccountResult> ImportActiveClaudeAsync(
            string label = null,
            string color = null,
            string note = null)
        {
            Load();
            if (!File.Exists(_claudeCredPath))
                throw new FileNotFoundException("No active Claude Code sign-in found at " + _claudeCredPath);

            string rawText = File.ReadAllText(_claudeCredPath, Encoding.UTF8);
            string custom;
            lock (_stateLock) { custom = _state.settings.customClaudePath; }

            string email = null;
            string plan = null;
            try
            {
                var identity = ClaudeBridge.ReadIdentity(custom, Path.GetDirectoryName(_claudeCredPath));
                if (identity != null)
                {
                    email = identity.Item1;
                    plan = identity.Item2;
                }
            }
            catch { }

            var res = UpsertClaudeAccountFromCredentialsJson(rawText, label, color, note, null, email, plan);
            EmitState();
            await RefreshAccountAsync(res.account.id).ConfigureAwait(false);
            var fresh = GetDashboardState();
            var updated = fresh.accounts.FirstOrDefault(a => a.id == res.account.id) ?? res.account;
            return new ImportAccountResult { account = updated, wasUpdated = res.wasUpdated };
        }

        public async Task<ImportAccountResult> ImportClaudeCredentialsFileAsync(string filePath)
        {
            Load();
            string rawText = File.ReadAllText(filePath, Encoding.UTF8);
            var res = UpsertClaudeAccountFromCredentialsJson(rawText);
            EmitState();
            await RefreshAccountAsync(res.account.id).ConfigureAwait(false);
            var fresh = GetDashboardState();
            var updated = fresh.accounts.FirstOrDefault(a => a.id == res.account.id) ?? res.account;
            return new ImportAccountResult { account = updated, wasUpdated = res.wasUpdated };
        }

        public async Task<ImportAccountResult> SyncActiveClaudeAsync()
        {
            return await ImportActiveClaudeAsync().ConfigureAwait(false);
        }

        private async Task RefreshClaudeAccountCoreAsync(AccountRecord account)
        {
            string custom;
            string savedEmail;
            string savedPlan;
            lock (_stateLock)
            {
                custom = _state.settings.customClaudePath;
                savedEmail = account.email;
                savedPlan = account.planType;
            }

            string credJson = null;
            if (_vault.IsAvailable())
            {
                try { credJson = _vault.GetAuthJson(account.id); }
                catch { credJson = null; }
            }

            string idConfigDir = null;
            if (string.IsNullOrEmpty(credJson) && File.Exists(_claudeCredPath))
            {
                bool singleClaude;
                lock (_stateLock)
                {
                    singleClaude = _state.accounts.Count(a => Providers.Normalize(a.provider) == Providers.Claude) <= 1;
                }
                string candidate = File.ReadAllText(_claudeCredPath, Encoding.UTF8);
                var candMeta = ClaudeBridge.ParseCredentialsMetadata(candidate);
                bool matchesFp = !string.IsNullOrEmpty(account.providerAccountId) &&
                    string.Equals(account.providerAccountId, candMeta.TokenFingerprint, StringComparison.OrdinalIgnoreCase);
                if (singleClaude || matchesFp)
                {
                    credJson = candidate;
                    idConfigDir = Path.GetDirectoryName(_claudeCredPath);
                    if (_vault.IsAvailable())
                    {
                        try { _vault.SetAuthJson(account.id, credJson); } catch { }
                    }
                }
            }

            if (string.IsNullOrEmpty(credJson))
                throw new InvalidOperationException("No Claude credentials stored for this account. Please re-authenticate.");

            var fetched = await ClaudeBridge.FetchLiveForCredentialsJsonAsync(
                credJson, custom, savedEmail, savedPlan, idConfigDir).ConfigureAwait(false);

            if (!string.IsNullOrEmpty(fetched.Item2) && _vault.IsAvailable())
            {
                try { _vault.SetAuthJson(account.id, fetched.Item2); } catch { }
            }

            lock (_stateLock)
            {
                if (!AccountExistsLocked(account.id)) return;
                ApplyClaudeLiveLocked(account, fetched.Item1, JsonUtil.UnixNowMs());
                var meta = ClaudeBridge.ParseCredentialsMetadata(fetched.Item2 ?? credJson);
                if (!string.IsNullOrEmpty(meta.TokenFingerprint))
                    account.providerAccountId = meta.TokenFingerprint;
                SaveLocked();
            }
        }

        private static void ApplyClaudeLiveLocked(AccountRecord account, ClaudeLiveResult live, long nowMs)
        {
            account.provider = Providers.Claude;
            if (!string.IsNullOrWhiteSpace(live.Email)) account.email = live.Email.Trim();
            if (!string.IsNullOrWhiteSpace(live.PlanType)) account.planType = live.PlanType;
            account.snapshot = live.Snapshot;
            account.lastSyncedAt = nowMs;
            account.status = "ok";
            account.errorMessage = null;
        }

        public async Task<DashboardState> RefreshAccountAsync(string accountId)
        {
            Load();
            AccountRecord account;
            string customCodexPath;
            string customAgPath;
            string provider;
            string previousStatus;
            string previousError;
            lock (_stateLock)
            {
                account = _state.accounts.FirstOrDefault(a => a.id == accountId);
                customCodexPath = _state.settings.customCodexPath;
                customAgPath = _state.settings.customAntigravityPath;
                provider = account != null ? Providers.Normalize(account.provider) : Providers.Codex;
                previousStatus = account != null ? account.status : null;
                previousError = account != null ? account.errorMessage : null;
            }
            if (account == null) throw new InvalidOperationException("Account not found");

            if (!_inFlightRefreshes.TryAdd(accountId, true))
                return GetDashboardState();

            lock (_stateLock)
            {
                account.status = "refreshing";
                account.errorMessage = null;
            }
            EmitState();

            try
            {
                if (provider == Providers.Grok)
                {
                    await RefreshGrokAccountCoreAsync(account).ConfigureAwait(false);
                }
                else if (provider == Providers.Antigravity)
                {
                    await RefreshAntigravityAccountCoreAsync(account, customAgPath).ConfigureAwait(false);
                }
                else if (provider == Providers.Claude)
                {
                    await RefreshClaudeAccountCoreAsync(account).ConfigureAwait(false);
                }
                else
                {
                    await RefreshCodexAccountCoreAsync(account, customCodexPath).ConfigureAwait(false);
                }
            }
            catch (AntigravityLeftUnchangedException)
            {
                lock (_stateLock)
                {
                    if (_state.accounts.Any(a => a.id == account.id) &&
                        string.Equals(account.status, "refreshing", StringComparison.OrdinalIgnoreCase))
                    {
                        account.status = string.IsNullOrEmpty(previousStatus) ||
                            string.Equals(previousStatus, "refreshing", StringComparison.OrdinalIgnoreCase)
                            ? "ok"
                            : previousStatus;
                        account.errorMessage = previousError;
                    }
                }
                EmitState();
                throw;
            }
            catch (Exception ex)
            {
                lock (_stateLock)
                {
                    if (_state.accounts.Any(a => a.id == account.id))
                    {
                        account.status = CodexBridge.IsAuthExpiredErrorMessage(ex.Message) ? "auth_expired" : "error";
                        account.errorMessage = ex.Message;
                        SaveLocked();
                    }
                }
            }
            finally
            {
                bool ignored;
                _inFlightRefreshes.TryRemove(accountId, out ignored);
            }

            return EmitState();
        }

        private bool AccountExistsLocked(string accountId)
        {
            return _state.accounts.Any(a => a.id == accountId);
        }

        private async Task RefreshAntigravityAccountCoreAsync(AccountRecord account, string customAgPath)
        {
            var live = await FetchAntigravityLiveGuardedAsync(customAgPath).ConfigureAwait(false);
            string leftUnchanged = ApplyFetchedAntigravity(live, account.id);
            if (leftUnchanged != null)
                throw new AntigravityLeftUnchangedException(leftUnchanged);
        }

        private async Task<LiveAntigravityFetchResult> FetchAntigravityLiveGuardedAsync(string customAgPath)
        {
            await _antigravityLiveGate.WaitAsync().ConfigureAwait(false);
            try
            {
                return await AntigravityBridge.FetchAntigravityLiveAsync(customAgPath ?? "", _tempBaseDir).ConfigureAwait(false);
            }
            finally
            {
                _antigravityLiveGate.Release();
            }
        }

        public static string SelectAntigravityRefreshTargetId(IList<AccountRecord> accounts, string liveEmail)
        {
            var ag = new List<AccountRecord>();
            if (accounts != null)
            {
                foreach (var acc in accounts)
                {
                    if (acc != null && Providers.Normalize(acc.provider) == Providers.Antigravity)
                        ag.Add(acc);
                }
            }
            if (ag.Count == 0) return null;

            if (!string.IsNullOrWhiteSpace(liveEmail))
            {
                string wanted = liveEmail.Trim();
                foreach (var acc in ag)
                {
                    if (!string.IsNullOrWhiteSpace(acc.email) &&
                        string.Equals(acc.email.Trim(), wanted, StringComparison.OrdinalIgnoreCase))
                        return acc.id;
                }
            }

            foreach (var acc in ag)
            {
                if (string.IsNullOrWhiteSpace(acc.email))
                    return acc.id;
            }

            if (ag.Count == 1)
                return ag[0].id;

            return null;
        }

        public static string ResolveActiveAntigravityAccountId(IList<AccountRecord> accounts, string configuredActiveId)
        {
            var ag = new List<AccountRecord>();
            if (accounts != null)
            {
                foreach (var acc in accounts)
                {
                    if (acc != null && Providers.Normalize(acc.provider) == Providers.Antigravity)
                        ag.Add(acc);
                }
            }
            if (ag.Count == 0) return null;

            if (!string.IsNullOrWhiteSpace(configuredActiveId))
            {
                foreach (var acc in ag)
                {
                    if (string.Equals(acc.id, configuredActiveId, StringComparison.Ordinal))
                        return acc.id;
                }
            }

            AccountRecord latest = ag[0];
            long latestTs = latest.lastSyncedAt ?? latest.addedAt;
            for (int i = 1; i < ag.Count; i++)
            {
                long ts = ag[i].lastSyncedAt ?? ag[i].addedAt;
                if (ts > latestTs)
                {
                    latest = ag[i];
                    latestTs = ts;
                }
            }
            return latest.id;
        }

        internal string ApplyFetchedAntigravity(LiveAntigravityFetchResult live, string requestedAccountId)
        {
            if (live == null) throw new ArgumentNullException("live");
            Load();
            lock (_stateLock)
            {
                string writeId;
                if (!string.IsNullOrEmpty(requestedAccountId))
                {
                    var reqAcc = _state.accounts.FirstOrDefault(a => a.id == requestedAccountId);
                    if (reqAcc == null) return "Antigravity account was not found.";

                    if (!string.IsNullOrWhiteSpace(live.Email))
                    {
                        string targetId = SelectAntigravityRefreshTargetId(_state.accounts, live.Email);
                        if (!string.Equals(targetId, requestedAccountId, StringComparison.Ordinal))
                            return "Antigravity is signed in as " + live.Email.Trim() + ". This saved account was left unchanged.";
                    }
                    writeId = requestedAccountId;
                }
                else
                {
                    string targetId = SelectAntigravityRefreshTargetId(_state.accounts, live.Email);
                    if (string.IsNullOrEmpty(targetId) && string.IsNullOrWhiteSpace(live.Email))
                    {
                        string configured = _state.settings != null ? _state.settings.activeAntigravityAccountId : null;
                        if (!string.IsNullOrWhiteSpace(configured) &&
                            _state.accounts.Any(a => a.id == configured && Providers.Normalize(a.provider) == Providers.Antigravity))
                        {
                            targetId = configured;
                        }
                    }
                    if (string.IsNullOrEmpty(targetId))
                    {
                        if (string.IsNullOrWhiteSpace(live.Email))
                            return "Antigravity did not report a signed-in email, so your saved accounts were left unchanged.";
                        return "Antigravity is signed in as " + live.Email.Trim() + ". None of your saved Antigravity accounts match, so they were left unchanged.";
                    }
                    writeId = targetId;
                }

                var target = _state.accounts.FirstOrDefault(a => a.id == writeId);
                if (target == null) return "Antigravity account was not found.";
                ApplyLiveAntigravityLocked(target, live);
                if (_state.settings != null)
                    _state.settings.activeAntigravityAccountId = target.id;
                SaveLocked();
                return null;
            }
        }

        private static void ApplyLiveAntigravityLocked(AccountRecord account, LiveAntigravityFetchResult live)
        {
            if (!string.IsNullOrWhiteSpace(live.Email)) account.email = live.Email.Trim();
            if (!string.IsNullOrWhiteSpace(live.PlanType) && live.PlanType != "unknown")
                account.planType = live.PlanType;
            account.snapshot = live.Snapshot;
            account.lastSyncedAt = JsonUtil.UnixNowMs();
            account.status = "ok";
            account.errorMessage = null;
        }

        private async Task<string> RefreshSignedInAntigravityAsync()
        {
            string customAgPath;
            lock (_stateLock) { customAgPath = _state.settings.customAntigravityPath; }
            var live = await FetchAntigravityLiveGuardedAsync(customAgPath).ConfigureAwait(false);
            return ApplyFetchedAntigravity(live, null);
        }

        public async Task<DashboardState> RefreshSignedInAntigravityIfMatchedAsync()
        {
            Load();
            await RefreshSignedInAntigravityAsync().ConfigureAwait(false);
            return EmitState();
        }

        private async Task RefreshCodexAccountCoreAsync(AccountRecord account, string customPath)
        {
            SyncNewerActiveTokenBackToVault();

            var binary = CodexBridge.FindCodexExecutable(customPath);
            if (binary == null)
                throw new InvalidOperationException("Codex CLI executable was not found. Install @openai/codex or set its path in Settings.");

            string authJson = _vault.GetAuthJson(account.id);
            if (string.IsNullOrEmpty(authJson))
            {
                lock (_stateLock)
                {
                    if (!AccountExistsLocked(account.id)) return;
                    account.status = "auth_expired";
                    account.errorMessage = "No saved credentials found in native DPAPI vault. Please re-authenticate.";
                    SaveLocked();
                }
                return;
            }

            var run = await NativeDpapiVault.WithEphemeralCodexHomeAsync(
                authJson,
                dir => CodexBridge.FetchCodexAccountLiveAsync(binary, dir),
                _tempBaseDir).ConfigureAwait(false);

            bool stillExists;
            lock (_stateLock) { stillExists = AccountExistsLocked(account.id); }
            if (!stillExists) return;

            if (run.AuthJsonChanged && !string.IsNullOrEmpty(run.AuthJsonAfter))
            {
                _vault.SetAuthJson(account.id, run.AuthJsonAfter);
                try
                {
                    var refreshedMeta = ActiveAuth.ParseAuthJsonMetadata(run.AuthJsonAfter);
                    lock (_stateLock)
                    {
                        if (!AccountExistsLocked(account.id))
                        {
                            _vault.DeleteAuthJson(account.id);
                            return;
                        }
                        if (!string.IsNullOrEmpty(refreshedMeta.LastRefresh))
                            account.lastAuthRefresh = refreshedMeta.LastRefresh;
                        if (!string.IsNullOrEmpty(refreshedMeta.SubscriptionActiveUntil))
                            account.subscriptionActiveUntil = refreshedMeta.SubscriptionActiveUntil;
                        if (!string.IsNullOrEmpty(refreshedMeta.ChatgptAccountId))
                            account.chatgptAccountId = refreshedMeta.ChatgptAccountId;
                    }
                }
                catch { }
            }

            lock (_stateLock)
            {
                if (!AccountExistsLocked(account.id)) return;
                if (run.Result.RequiresAuth)
                {
                    account.status = "auth_expired";
                    account.errorMessage = "Session expired. Click Re-authenticate to sign in again.";
                }
                else
                {
                    if (!string.IsNullOrEmpty(run.Result.Email))
                        account.email = run.Result.Email;
                    if (run.Result.PlanType != "unknown")
                        account.planType = run.Result.PlanType;
                    account.snapshot = run.Result.Snapshot;
                    account.lastSyncedAt = JsonUtil.UnixNowMs();
                    account.status = "ok";
                    account.errorMessage = null;
                }
                SaveLocked();
            }
        }

        private async Task RefreshGrokAccountCoreAsync(AccountRecord account)
        {
            SyncNewerActiveGrokTokenBackToVault();

            string authJson = _vault.GetAuthJson(account.id);
            if (string.IsNullOrEmpty(authJson))
            {
                lock (_stateLock)
                {
                    if (!AccountExistsLocked(account.id)) return;
                    account.status = "auth_expired";
                    account.errorMessage = "No saved Grok credentials found in native DPAPI vault. Please re-authenticate.";
                    SaveLocked();
                }
                return;
            }

            var live = await GrokBridge.FetchGrokAccountLiveAsync(authJson).ConfigureAwait(false);

            bool stillExists;
            lock (_stateLock) { stillExists = AccountExistsLocked(account.id); }
            if (!stillExists) return;

            if (live.AuthJsonChanged && !string.IsNullOrEmpty(live.UpdatedAuthJson))
            {
                _vault.SetAuthJson(account.id, live.UpdatedAuthJson);
                try
                {
                    var refreshedMeta = GrokBridge.ParseGrokAuthJson(live.UpdatedAuthJson);
                    lock (_stateLock)
                    {
                        if (!AccountExistsLocked(account.id))
                        {
                            _vault.DeleteAuthJson(account.id);
                            return;
                        }
                        if (!string.IsNullOrEmpty(refreshedMeta.LastRefresh))
                            account.lastAuthRefresh = refreshedMeta.LastRefresh;
                    }
                }
                catch { }
            }

            lock (_stateLock)
            {
                if (!AccountExistsLocked(account.id)) return;
                if (live.RequiresAuth)
                {
                    account.status = "auth_expired";
                    account.errorMessage = "Grok session expired. Click Re-auth to sign in again.";
                }
                else
                {
                    if (!string.IsNullOrEmpty(live.Email)) account.email = live.Email;
                    if (!string.IsNullOrEmpty(live.DisplayName)) account.displayName = live.DisplayName;
                    UpgradeAutoEmailPrefixLabel(account);
                    if (!string.IsNullOrEmpty(live.UserSub)) account.userSub = live.UserSub;
                    if (!string.IsNullOrEmpty(live.AccountId)) account.providerAccountId = live.AccountId;
                    if (!string.IsNullOrEmpty(live.PlanType) && live.PlanType != "unknown")
                        account.planType = live.PlanType;
                    account.snapshot = live.Snapshot;
                    account.lastSyncedAt = JsonUtil.UnixNowMs();
                    account.status = "ok";
                    account.errorMessage = null;
                }
                SaveLocked();
            }
        }

        public Task<DashboardState> RefreshAllAsync()
        {
            Load();
            string customAg;
            string customClaude;
            lock (_stateLock)
            {
                customAg = _state.settings.customAntigravityPath;
                customClaude = _state.settings.customClaudePath;
            }
            bool hasAgyCli = AntigravityBridge.FindAgyCliExecutable(customAg) != null;
            bool hasClaude = ClaudeBridge.FindClaudeExecutable(customClaude) != null;

            return RefreshMatchingAsync(a =>
            {
                string p = Providers.Normalize(a.provider);
                if (p == Providers.Antigravity) return hasAgyCli;
                if (p == Providers.Claude) return hasClaude;
                return p == Providers.Codex || p == Providers.Grok;
            });
        }

        public async Task<DashboardState> RefreshProviderAsync(string provider)
        {
            string target = Providers.Normalize(provider);
            if (target == Providers.Antigravity)
            {
                Load();
                bool hasAny;
                lock (_stateLock)
                {
                    hasAny = _state.accounts.Any(a => Providers.Normalize(a.provider) == Providers.Antigravity);
                }
                if (!hasAny)
                {
                    await SyncActiveAntigravityAsync().ConfigureAwait(false);
                    return GetDashboardState();
                }

                string unmatched = await RefreshSignedInAntigravityAsync().ConfigureAwait(false);
                if (unmatched != null)
                    throw new InvalidOperationException(unmatched);
                return EmitState();
            }
            if (target == Providers.Claude)
            {
                Load();
                bool hasAny;
                lock (_stateLock)
                {
                    hasAny = _state.accounts.Any(a => Providers.Normalize(a.provider) == Providers.Claude);
                }
                if (!hasAny)
                {
                    await ImportActiveClaudeAsync().ConfigureAwait(false);
                    return GetDashboardState();
                }
            }
            return await RefreshMatchingAsync(a => Providers.Normalize(a.provider) == target).ConfigureAwait(false);
        }

        private async Task<DashboardState> RefreshMatchingAsync(Func<AccountRecord, bool> predicate)
        {
            Load();
            List<string> ids;
            bool includeAntigravity;
            lock (_stateLock)
            {
                var matched = _state.accounts.Where(predicate).ToList();
                includeAntigravity = matched.Any(a => Providers.Normalize(a.provider) == Providers.Antigravity);
                ids = matched
                    .Where(a => Providers.Normalize(a.provider) != Providers.Antigravity)
                    .Select(a => a.id)
                    .ToList();
            }
            if (ids.Count == 0 && !includeAntigravity) return GetDashboardState();

            int cursor = -1;
            int workers = Math.Min(3, ids.Count);
            var tasks = new List<Task>();
            for (int w = 0; w < workers; w++)
            {
                tasks.Add(Task.Run(async delegate
                {
                    while (true)
                    {
                        int idx = Interlocked.Increment(ref cursor);
                        if (idx >= ids.Count) break;
                        try { await RefreshAccountAsync(ids[idx]).ConfigureAwait(false); } catch { }
                    }
                }));
            }
            if (ids.Count > 0)
                await Task.WhenAll(tasks).ConfigureAwait(false);
            if (includeAntigravity)
                await RefreshSignedInAntigravityAsync().ConfigureAwait(false);
            return EmitState();
        }

        public async Task<LoginSessionInfo> StartLoginAsync(
            string mode,
            string label = null,
            string color = null,
            string note = null,
            string targetAccountId = null)
        {
            if (string.Equals(mode, "claudeOAuth", StringComparison.OrdinalIgnoreCase))
            {
                return await StartClaudeLoginAsync(label, color, note, targetAccountId).ConfigureAwait(false);
            }
            if (string.Equals(mode, "grokOAuth", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(mode, "grokDeviceCode", StringComparison.OrdinalIgnoreCase))
            {
                return await StartGrokLoginAsync(mode, label, color, note, targetAccountId).ConfigureAwait(false);
            }

            Load();
            if (!_vault.IsAvailable())
                throw new InvalidOperationException("Windows DPAPI encryption is not available.");

            string customPath;
            lock (_stateLock) { customPath = _state.settings.customCodexPath; }

            var binary = CodexBridge.FindCodexExecutable(customPath);
            if (binary == null)
                throw new InvalidOperationException("Codex CLI executable was not found. Install @openai/codex or set its path in Settings.");

            string sessionId = Guid.NewGuid().ToString("N");
            string codexHomeDir = Path.Combine(_tempBaseDir, "codex-usage-login-" + sessionId);
            Directory.CreateDirectory(codexHomeDir);
            File.WriteAllText(Path.Combine(codexHomeDir, "config.toml"), "# ephemeral login home\n", new UTF8Encoding(false));

            StartedCodexLogin login;
            try
            {
                login = await CodexBridge.StartCodexLoginSessionAsync(binary, codexHomeDir, mode).ConfigureAwait(false);
            }
            catch
            {
                NativeDpapiVault.ShredAndRemoveDirectory(codexHomeDir);
                throw;
            }

            var entry = new ActiveLoginEntry
            {
                SessionId = sessionId,
                Provider = Providers.Codex,
                EphemeralHomeDir = codexHomeDir,
                CancelAsync = login.CancelAsync,
                Close = login.Close,
                CleanedUp = 0
            };
            _activeLogins[sessionId] = entry;

            Action cleanup = delegate
            {
                if (Interlocked.Exchange(ref entry.CleanedUp, 1) != 0) return;
                ActiveLoginEntry removed;
                _activeLogins.TryRemove(sessionId, out removed);
                try { login.Close(); } catch { }
                NativeDpapiVault.ShredAndRemoveDirectory(codexHomeDir);
            };

            var unused = Task.Run(async delegate
            {
                try
                {
                    var outcome = await login.Completion.ConfigureAwait(false);
                    if (entry.CleanedUp != 0) return;

                    if (!outcome.Success)
                    {
                        cleanup();
                        bool cancelled = string.Equals(outcome.Error, "Cancelled", StringComparison.OrdinalIgnoreCase);
                        EmitLogin(new LoginSessionEvent
                        {
                            sessionId = sessionId,
                            provider = Providers.Codex,
                            status = cancelled ? "cancelled" : "failed",
                            error = cancelled ? null : (!string.IsNullOrEmpty(outcome.Error) ? outcome.Error : "Sign-in did not complete.")
                        });
                        return;
                    }

                    string authJsonText = await WaitForAuthJsonFileAsync(Path.Combine(codexHomeDir, "auth.json")).ConfigureAwait(false);
                    if (string.IsNullOrEmpty(authJsonText))
                        throw new InvalidOperationException("Sign-in succeeded, but Codex did not write credentials (auth.json).");

                    var upserted = UpsertAccountFromAuthJson(authJsonText, label, color, note, targetAccountId);
                    cleanup();
                    EmitState();

                    await RefreshAccountAsync(upserted.account.id).ConfigureAwait(false);
                    var freshState = GetDashboardState();
                    var freshAcc = freshState.accounts.FirstOrDefault(a => a.id == upserted.account.id) ?? upserted.account;

                    EmitLogin(new LoginSessionEvent
                    {
                        sessionId = sessionId,
                        provider = Providers.Codex,
                        status = "completed",
                        account = freshAcc,
                        wasUpdated = upserted.wasUpdated
                    });
                }
                catch (Exception ex)
                {
                    cleanup();
                    EmitLogin(new LoginSessionEvent
                    {
                        sessionId = sessionId,
                        provider = Providers.Codex,
                        status = "failed",
                        error = ex.Message
                    });
                }
            });
            GC.KeepAlive(unused);

            return new LoginSessionInfo
            {
                sessionId = sessionId,
                provider = Providers.Codex,
                mode = mode,
                loginId = login.LoginId,
                authUrl = login.AuthUrl,
                verificationUrl = login.VerificationUrl,
                userCode = login.UserCode,
                targetAccountId = targetAccountId
            };
        }

        public async Task<LoginSessionInfo> StartGrokLoginAsync(
            string mode,
            string label = null,
            string color = null,
            string note = null,
            string targetAccountId = null)
        {
            Load();
            if (!_vault.IsAvailable())
                throw new InvalidOperationException("Windows DPAPI encryption is not available.");

            string customPath;
            lock (_stateLock) { customPath = _state.settings.customGrokPath; }

            var binary = GrokBridge.FindGrokExecutable(customPath);
            if (binary == null)
                throw new InvalidOperationException("Grok CLI (grok.exe) was not found. Install via: irm https://x.ai/cli/install.ps1 | iex");

            string sessionId = Guid.NewGuid().ToString("N");
            string grokHomeDir = Path.Combine(_tempBaseDir, "grok-usage-login-" + sessionId);
            Directory.CreateDirectory(grokHomeDir);

            StartedGrokLogin login;
            try
            {
                login = await GrokBridge.StartGrokLoginSessionAsync(binary, grokHomeDir, mode).ConfigureAwait(false);
            }
            catch
            {
                NativeDpapiVault.ShredAndRemoveDirectory(grokHomeDir);
                throw;
            }

            var entry = new ActiveLoginEntry
            {
                SessionId = sessionId,
                Provider = Providers.Grok,
                EphemeralHomeDir = grokHomeDir,
                CancelAsync = login.CancelAsync,
                Close = login.Close,
                CleanedUp = 0
            };
            _activeLogins[sessionId] = entry;

            Action cleanup = delegate
            {
                if (Interlocked.Exchange(ref entry.CleanedUp, 1) != 0) return;
                ActiveLoginEntry removed;
                _activeLogins.TryRemove(sessionId, out removed);
                try { login.Close(); } catch { }
                NativeDpapiVault.ShredAndRemoveDirectory(grokHomeDir);
            };

            var unused = Task.Run(async delegate
            {
                try
                {
                    var outcome = await login.Completion.ConfigureAwait(false);
                    if (entry.CleanedUp != 0) return;

                    if (!outcome.Success)
                    {
                        cleanup();
                        bool cancelled = string.Equals(outcome.Error, "Cancelled", StringComparison.OrdinalIgnoreCase);
                        EmitLogin(new LoginSessionEvent
                        {
                            sessionId = sessionId,
                            provider = Providers.Grok,
                            status = cancelled ? "cancelled" : "failed",
                            error = cancelled ? null : (!string.IsNullOrEmpty(outcome.Error) ? outcome.Error : "Grok sign-in did not complete.")
                        });
                        return;
                    }

                    string authJsonText = await WaitForAuthJsonFileAsync(Path.Combine(grokHomeDir, "auth.json")).ConfigureAwait(false);
                    if (string.IsNullOrEmpty(authJsonText))
                        throw new InvalidOperationException("Sign-in succeeded, but Grok CLI did not write auth.json.");

                    var upserted = UpsertGrokAccountFromAuthJson(authJsonText, label, color, note, targetAccountId);
                    cleanup();
                    EmitState();

                    await RefreshAccountAsync(upserted.account.id).ConfigureAwait(false);
                    var freshState = GetDashboardState();
                    var freshAcc = freshState.accounts.FirstOrDefault(a => a.id == upserted.account.id) ?? upserted.account;

                    EmitLogin(new LoginSessionEvent
                    {
                        sessionId = sessionId,
                        provider = Providers.Grok,
                        status = "completed",
                        account = freshAcc,
                        wasUpdated = upserted.wasUpdated
                    });
                }
                catch (Exception ex)
                {
                    cleanup();
                    EmitLogin(new LoginSessionEvent
                    {
                        sessionId = sessionId,
                        provider = Providers.Grok,
                        status = "failed",
                        error = ex.Message
                    });
                }
            });
            GC.KeepAlive(unused);

            return new LoginSessionInfo
            {
                sessionId = sessionId,
                provider = Providers.Grok,
                mode = mode,
                loginId = login.LoginId,
                authUrl = login.AuthUrl,
                verificationUrl = login.VerificationUrl,
                userCode = login.UserCode,
                targetAccountId = targetAccountId
            };
        }

        public async Task<LoginSessionInfo> StartClaudeLoginAsync(
            string label = null,
            string color = null,
            string note = null,
            string targetAccountId = null)
        {
            Load();
            if (!_vault.IsAvailable())
                throw new InvalidOperationException("Windows DPAPI encryption is not available.");

            string customPath;
            lock (_stateLock) { customPath = _state.settings.customClaudePath; }

            var exe = ClaudeBridge.FindClaudeExecutable(customPath);
            if (exe == null)
                throw new InvalidOperationException("Claude Code CLI (claude.exe) was not found. Install it from claude.ai/download.");

            string sessionId = Guid.NewGuid().ToString("N");
            string claudeConfigDir = Path.Combine(_tempBaseDir, "claude-usage-login-" + sessionId);
            Directory.CreateDirectory(claudeConfigDir);

            ClaudeLoginHandle login;
            try
            {
                login = await ClaudeBridge.StartClaudeLoginSessionAsync(exe, claudeConfigDir).ConfigureAwait(false);
            }
            catch
            {
                NativeDpapiVault.ShredAndRemoveDirectory(claudeConfigDir);
                throw;
            }

            var entry = new ActiveLoginEntry
            {
                SessionId = sessionId,
                Provider = Providers.Claude,
                EphemeralHomeDir = claudeConfigDir,
                CancelAsync = login.CancelAsync,
                Close = login.Close,
                CleanedUp = 0
            };
            _activeLogins[sessionId] = entry;

            Action cleanup = delegate
            {
                if (Interlocked.Exchange(ref entry.CleanedUp, 1) != 0) return;
                ActiveLoginEntry removed;
                _activeLogins.TryRemove(sessionId, out removed);
                try { login.Close(); } catch { }
                NativeDpapiVault.ShredAndRemoveDirectory(claudeConfigDir);
            };

            var unused = Task.Run(async delegate
            {
                try
                {
                    var outcome = await login.Completion.ConfigureAwait(false);
                    if (entry.CleanedUp != 0) return;

                    if (!outcome.Success)
                    {
                        cleanup();
                        bool cancelled = string.Equals(outcome.Error, "Cancelled", StringComparison.OrdinalIgnoreCase);
                        EmitLogin(new LoginSessionEvent
                        {
                            sessionId = sessionId,
                            provider = Providers.Claude,
                            status = cancelled ? "cancelled" : "failed",
                            error = cancelled ? null : (!string.IsNullOrEmpty(outcome.Error) ? outcome.Error : "Claude sign-in did not complete.")
                        });
                        return;
                    }

                    string credJsonText = await WaitForAuthJsonFileAsync(Path.Combine(claudeConfigDir, ".credentials.json")).ConfigureAwait(false);
                    if (string.IsNullOrEmpty(credJsonText))
                        throw new InvalidOperationException("Sign-in succeeded, but Claude Code did not write .credentials.json.");

                    string email = null;
                    string plan = null;
                    try
                    {
                        var idInfo = ClaudeBridge.ReadIdentity(customPath, claudeConfigDir);
                        if (idInfo != null) { email = idInfo.Item1; plan = idInfo.Item2; }
                    }
                    catch { }

                    var upserted = UpsertClaudeAccountFromCredentialsJson(credJsonText, label, color, note, targetAccountId, email, plan);
                    cleanup();
                    EmitState();

                    await RefreshAccountAsync(upserted.account.id).ConfigureAwait(false);
                    var freshState = GetDashboardState();
                    var freshAcc = freshState.accounts.FirstOrDefault(a => a.id == upserted.account.id) ?? upserted.account;

                    EmitLogin(new LoginSessionEvent
                    {
                        sessionId = sessionId,
                        provider = Providers.Claude,
                        status = "completed",
                        account = freshAcc,
                        wasUpdated = upserted.wasUpdated
                    });
                }
                catch (Exception ex)
                {
                    cleanup();
                    EmitLogin(new LoginSessionEvent
                    {
                        sessionId = sessionId,
                        provider = Providers.Claude,
                        status = "failed",
                        error = ex.Message
                    });
                }
            });
            GC.KeepAlive(unused);

            return new LoginSessionInfo
            {
                sessionId = sessionId,
                provider = Providers.Claude,
                mode = "claudeOAuth",
                loginId = login.LoginId,
                authUrl = login.AuthUrl,
                targetAccountId = targetAccountId
            };
        }

        private static async Task<string> WaitForAuthJsonFileAsync(string authPath)
        {
            for (int attempt = 0; attempt < 15; attempt++)
            {
                if (File.Exists(authPath))
                {
                    try
                    {
                        string txt = File.ReadAllText(authPath, Encoding.UTF8);
                        if (!string.IsNullOrWhiteSpace(txt)) return txt;
                    }
                    catch { }
                }
                await Task.Delay(120).ConfigureAwait(false);
            }
            return null;
        }

        public async Task CancelLoginAsync(string sessionId)
        {
            ActiveLoginEntry entry;
            if (!_activeLogins.TryRemove(sessionId, out entry)) return;
            if (Interlocked.Exchange(ref entry.CleanedUp, 1) != 0) return;
            try { if (entry.CancelAsync != null) await entry.CancelAsync().ConfigureAwait(false); } catch { }
            NativeDpapiVault.ShredAndRemoveDirectory(entry.EphemeralHomeDir);
            EmitLogin(new LoginSessionEvent { sessionId = sessionId, provider = entry.Provider, status = "cancelled" });
        }

        public void CancelAllLoginsSync()
        {
            foreach (var key in _activeLogins.Keys.ToList())
            {
                try { CancelLoginAsync(key).Wait(1500); } catch { }
            }
        }

        public SwitchActiveResult SetActiveAccount(string accountId)
        {
            Load();
            AccountRecord target;
            lock (_stateLock)
            {
                target = _state.accounts.FirstOrDefault(a => a.id == accountId);
            }
            if (target == null) throw new InvalidOperationException("Target account not found");

            string provider = Providers.Normalize(target.provider);
            if (provider == Providers.Antigravity)
            {
                lock (_stateLock)
                {
                    if (_state.settings != null)
                        _state.settings.activeAntigravityAccountId = target.id;
                    SaveLocked();
                }
                var freshAg = EmitState();
                return new SwitchActiveResult
                {
                    activeCodex = freshAg.activeCodex,
                    activeGrok = freshAg.activeGrok,
                    activeClaude = freshAg.activeClaude
                };
            }

            string targetAuth = _vault.GetAuthJson(accountId);
            if (string.IsNullOrEmpty(targetAuth))
                throw new InvalidOperationException("No credentials stored for this account. Please re-authenticate first.");

            if (provider == Providers.Claude)
            {
                if (File.Exists(_claudeCredPath))
                {
                    try
                    {
                        Directory.CreateDirectory(_claudeBackupDir);
                        string bkName = "claude-pre-switch-" + DateTime.UtcNow.ToString("yyyyMMddHHmmssfff") + ".json";
                        ActiveAuth.AtomicWriteFile(Path.Combine(_claudeBackupDir, bkName), File.ReadAllText(_claudeCredPath, Encoding.UTF8));
                    }
                    catch { }
                }
                string credDir = Path.GetDirectoryName(_claudeCredPath);
                if (!string.IsNullOrEmpty(credDir)) Directory.CreateDirectory(credDir);
                ActiveAuth.AtomicWriteFile(_claudeCredPath, targetAuth);
                var fresh = EmitState();
                return new SwitchActiveResult
                {
                    activeCodex = fresh.activeCodex,
                    activeGrok = fresh.activeGrok,
                    activeClaude = fresh.activeClaude
                };
            }
            else if (provider == Providers.Grok)
            {
                string syncedPrev = SyncNewerActiveGrokTokenBackToVault();
                var backup = GrokBridge.CreateGrokBackup(_grokAuthPath, _grokBackupDir, "pre-switch");
                ActiveAuth.AtomicWriteFile(_grokAuthPath, targetAuth);
                var fresh = EmitState();
                return new SwitchActiveResult
                {
                    activeCodex = fresh.activeCodex,
                    activeGrok = fresh.activeGrok,
                    backupCreated = backup,
                    syncedPreviousAccountId = syncedPrev
                };
            }
            else
            {
                string syncedPrev = SyncNewerActiveTokenBackToVault();
                var backup = ActiveAuth.CreateAuthBackup(_codexAuthPath, _backupDir, "pre-switch");
                ActiveAuth.AtomicWriteFile(_codexAuthPath, targetAuth);
                var fresh = EmitState();
                return new SwitchActiveResult
                {
                    activeCodex = fresh.activeCodex,
                    activeGrok = fresh.activeGrok,
                    backupCreated = backup,
                    syncedPreviousAccountId = syncedPrev
                };
            }
        }

        public DashboardState RestoreBackup(string filename, string provider = Providers.Codex)
        {
            if (Providers.Normalize(provider) == Providers.Grok)
                GrokBridge.RestoreGrokBackupFile(_grokBackupDir, filename, _grokAuthPath);
            else
                ActiveAuth.RestoreAuthBackupFile(_backupDir, filename, _codexAuthPath);
            return EmitState();
        }

        public DashboardState UpdateAccountMetadata(string accountId, string label, string color, string note)
        {
            Load();
            lock (_stateLock)
            {
                var acc = _state.accounts.FirstOrDefault(a => a.id == accountId);
                if (acc == null) throw new InvalidOperationException("Account not found");
                if (!string.IsNullOrWhiteSpace(label)) acc.label = label.Trim();
                if (!string.IsNullOrEmpty(color)) acc.color = color;
                if (note != null) acc.note = note.Trim();
                SaveLocked();
            }
            return EmitState();
        }

        public DashboardState ReorderAccounts(List<string> orderedIds)
        {
            Load();
            if (orderedIds == null || orderedIds.Count == 0) return GetDashboardState();

            lock (_stateLock)
            {
                var firstAcc = _state.accounts.FirstOrDefault(a => a.id == orderedIds[0]);
                string scopeProvider = firstAcc != null ? Providers.Normalize(firstAcc.provider) : null;

                var rank = new Dictionary<string, int>();
                for (int i = 0; i < orderedIds.Count; i++)
                    rank[orderedIds[i]] = i;

                int tail = orderedIds.Count;
                foreach (var acc in _state.accounts)
                {
                    if (scopeProvider != null && Providers.Normalize(acc.provider) != scopeProvider)
                        continue;
                    int r;
                    acc.order = rank.TryGetValue(acc.id, out r) ? r : tail++;
                }
                _state.accounts.Sort(delegate (AccountRecord a, AccountRecord b)
                {
                    int pc = string.Compare(Providers.Normalize(a.provider), Providers.Normalize(b.provider), StringComparison.Ordinal);
                    return pc != 0 ? pc : a.order.CompareTo(b.order);
                });
                SaveLocked();
            }
            return EmitState();
        }

        public DashboardState DeleteAccount(string accountId)
        {
            Load();
            lock (_stateLock)
            {
                var removed = _state.accounts.FirstOrDefault(a => a.id == accountId);
                string prov = removed != null ? Providers.Normalize(removed.provider) : null;
                _state.accounts.RemoveAll(a => a.id == accountId);
                if (prov != null)
                {
                    var remaining = _state.accounts.Where(a => Providers.Normalize(a.provider) == prov).OrderBy(a => a.order).ToList();
                    for (int i = 0; i < remaining.Count; i++)
                        remaining[i].order = i;
                }
                SaveLocked();
            }
            _vault.DeleteAuthJson(accountId);
            return EmitState();
        }

        public async Task<ConsumeResetCreditResult> ConsumeBankedResetAsync(string accountId, string creditId = null)
        {
            Load();
            string customPath;
            lock (_stateLock)
            {
                var acc = _state.accounts.FirstOrDefault(a => a.id == accountId);
                if (acc == null) throw new InvalidOperationException("Account not found");
                customPath = _state.settings.customCodexPath;
            }

            var binary = CodexBridge.FindCodexExecutable(customPath);
            if (binary == null)
                throw new InvalidOperationException("Codex CLI executable was not found.");

            string authJson = _vault.GetAuthJson(accountId);
            if (string.IsNullOrEmpty(authJson))
                throw new InvalidOperationException("No saved credentials found for this account.");

            string idemKey = Guid.NewGuid().ToString();
            var run = await NativeDpapiVault.WithEphemeralCodexHomeAsync(
                authJson,
                dir => CodexBridge.ConsumeRateLimitResetCreditAsync(binary, dir, creditId, idemKey),
                _tempBaseDir).ConfigureAwait(false);

            if (run.AuthJsonChanged && !string.IsNullOrEmpty(run.AuthJsonAfter))
            {
                _vault.SetAuthJson(accountId, run.AuthJsonAfter);
            }

            var freshState = await RefreshAccountAsync(accountId).ConfigureAwait(false);
            return new ConsumeResetCreditResult
            {
                outcome = run.Result,
                state = freshState
            };
        }

        private static string MakeBinaryPathsKey(AppSettings s)
        {
            if (s == null) return "||||";
            return string.Join("|", new[]
            {
                s.customCodexPath ?? "",
                s.customGrokPath ?? "",
                s.customCursorPath ?? "",
                s.customAntigravityPath ?? "",
                s.customClaudePath ?? ""
            });
        }

        public bool IsBinaryCacheWarm
        {
            get
            {
                lock (_binaryCacheLock) { return _cachedCodexBin != null && _binaryCacheAtMs > 0; }
            }
        }

        public DashboardState UpdateSettings(Action<AppSettings> mutate)
        {
            Load();
            bool pathsChanged = false;
            lock (_stateLock)
            {
                string beforeKey = MakeBinaryPathsKey(_state.settings);
                mutate(_state.settings);
                _state.settings.activeProvider = Providers.Normalize(_state.settings.activeProvider);
                string afterKey = MakeBinaryPathsKey(_state.settings);
                pathsChanged = !string.Equals(beforeKey, afterKey, StringComparison.Ordinal);
                SaveLocked();
            }
            if (pathsChanged)
            {
                InvalidateBinaryCache();
                var snap = EmitState(true);
                WarmBinaryCacheAsync();
                return snap;
            }
            return EmitState(true);
        }

        public void GetSavedWindowBounds(out double? width, out double? height, out bool maximized)
        {
            Load();
            lock (_stateLock)
            {
                width = _state.settings.windowWidth;
                height = _state.settings.windowHeight;
                maximized = _state.settings.windowMaximized.HasValue && _state.settings.windowMaximized.Value;
            }
        }

        public void SaveWindowBounds(double width, double height, bool maximized)
        {
            Load();
            if (double.IsNaN(width) || double.IsInfinity(width) || width < 480) return;
            if (double.IsNaN(height) || double.IsInfinity(height) || height < 400) return;
            lock (_stateLock)
            {
                _state.settings.windowWidth = Math.Round(width);
                _state.settings.windowHeight = Math.Round(height);
                _state.settings.windowMaximized = maximized;
                SaveLocked();
            }
        }

        public DashboardState NotifyEnvironmentChanged()
        {
            Load();
            InvalidateBinaryCache();
            return EmitState();
        }

        public PortableExportResult ExportPortableBackup(string filePath, string passphrase)
        {
            if (string.IsNullOrWhiteSpace(filePath))
                throw new ArgumentException("Target backup file path is required.");

            Load();
            var payload = new PortableBackupPayload
            {
                version = PortableVaultCrypto.CurrentVersion,
                exportedAt = JsonUtil.UnixNowMs()
            };

            int tokenCount = 0;
            lock (_stateLock)
            {
                payload.settings = new AppSettings
                {
                    theme = _state.settings.theme,
                    viewMode = _state.settings.viewMode,
                    sortMode = _state.settings.sortMode,
                    percentDisplay = _state.settings.percentDisplay,
                    activeProvider = _state.settings.activeProvider,
                    hideEmails = _state.settings.hideEmails,
                    autoRefreshMins = _state.settings.autoRefreshMins
                };

                foreach (var acc in _state.accounts)
                {
                    var cloned = JsonUtil.Deserialize<AccountRecord>(JsonUtil.Serialize(acc));
                    if (cloned == null) continue;
                    cloned.cursorProfileDir = null;

                    string authJson = null;
                    string prov = Providers.Normalize(cloned.provider);
                    if (prov == Providers.Codex || prov == Providers.Grok || prov == Providers.Claude)
                    {
                        try { authJson = _vault.GetAuthJson(acc.id); }
                        catch { authJson = null; }
                        if (!string.IsNullOrEmpty(authJson)) tokenCount++;
                    }

                    payload.accounts.Add(new PortableBackupAccount
                    {
                        account = cloned,
                        authJson = authJson
                    });
                }
            }

            string envelopeJson = PortableVaultCrypto.EncryptPayloadToEnvelopeJson(payload, passphrase);
            ActiveAuth.AtomicWriteFile(filePath, envelopeJson);

            return new PortableExportResult
            {
                FilePath = filePath,
                AccountCount = payload.accounts.Count,
                TokenCount = tokenCount
            };
        }

        public PortableImportResult ImportPortableBackup(string filePath, string passphrase)
        {
            if (string.IsNullOrWhiteSpace(filePath) || !File.Exists(filePath))
                throw new FileNotFoundException("Backup file not found: " + filePath);

            Load();
            string raw = File.ReadAllText(filePath, Encoding.UTF8);
            var payload = PortableVaultCrypto.DecryptEnvelopeJson(raw, passphrase);

            int added = 0;
            int updated = 0;
            int restoredTokens = 0;

            lock (_stateLock)
            {
                foreach (var item in payload.accounts)
                {
                    if (item == null || item.account == null) continue;
                    var incoming = item.account;
                    string prov = Providers.Normalize(incoming.provider);
                    incoming.provider = prov;

                    AccountRecord existing = FindMatchingAccountForImportLocked(incoming, prov);
                    string normalizedIncomingStatus = string.Equals(incoming.status, "refreshing", StringComparison.OrdinalIgnoreCase)
                        ? "idle"
                        : incoming.status;
                    if (existing != null)
                    {
                        if (!string.IsNullOrWhiteSpace(incoming.label)) existing.label = incoming.label;
                        if (!string.IsNullOrWhiteSpace(incoming.color)) existing.color = incoming.color;
                        if (incoming.note != null) existing.note = incoming.note;
                        if (!string.IsNullOrWhiteSpace(incoming.email)) existing.email = incoming.email;
                        if (!string.IsNullOrWhiteSpace(incoming.displayName)) existing.displayName = incoming.displayName;
                        if (!string.IsNullOrWhiteSpace(incoming.planType) && incoming.planType != "unknown")
                            existing.planType = incoming.planType;
                        if (!string.IsNullOrWhiteSpace(incoming.chatgptAccountId)) existing.chatgptAccountId = incoming.chatgptAccountId;
                        if (!string.IsNullOrWhiteSpace(incoming.providerAccountId)) existing.providerAccountId = incoming.providerAccountId;
                        if (!string.IsNullOrWhiteSpace(incoming.userSub)) existing.userSub = incoming.userSub;
                        if (!string.IsNullOrWhiteSpace(incoming.subscriptionActiveUntil))
                            existing.subscriptionActiveUntil = incoming.subscriptionActiveUntil;
                        if (incoming.snapshot != null && (existing.snapshot == null || incoming.snapshot.fetchedAt >= existing.snapshot.fetchedAt))
                        {
                            existing.snapshot = incoming.snapshot;
                            existing.lastSyncedAt = incoming.lastSyncedAt;
                            existing.status = string.IsNullOrEmpty(normalizedIncomingStatus) ? "ok" : normalizedIncomingStatus;
                            existing.errorMessage = incoming.errorMessage;
                        }
                        if (ShouldReplaceExistingTokenOnImportLocked(existing, incoming, prov, item.authJson))
                        {
                            _vault.SetAuthJson(existing.id, item.authJson);
                            if (!string.IsNullOrWhiteSpace(incoming.lastAuthRefresh))
                                existing.lastAuthRefresh = incoming.lastAuthRefresh;
                            if (string.Equals(existing.status, "auth_expired", StringComparison.OrdinalIgnoreCase))
                            {
                                existing.status = "idle";
                                existing.errorMessage = null;
                            }
                            restoredTokens++;
                        }
                        updated++;
                    }
                    else
                    {
                        string newId = string.IsNullOrWhiteSpace(incoming.id) || _state.accounts.Any(a => a.id == incoming.id)
                            ? Guid.NewGuid().ToString()
                            : incoming.id;
                        var provAccs = _state.accounts.Where(a => Providers.Normalize(a.provider) == prov).ToList();
                        int nextOrder = provAccs.Count == 0 ? 0 : (provAccs.Max(a => a.order) + 1);

                        incoming.id = newId;
                        incoming.order = nextOrder;
                        incoming.status = string.IsNullOrEmpty(normalizedIncomingStatus) ? "idle" : normalizedIncomingStatus;
                        if (string.IsNullOrWhiteSpace(incoming.color))
                            incoming.color = Scoring.PickNextUnusedColor(provAccs);
                        if (prov == Providers.Grok)
                            incoming.cursorProfileDir = GrokBridge.GetDefaultCursorProfileDir(_dataDir, newId, incoming.label);
                        else
                            incoming.cursorProfileDir = null;

                        if (!string.IsNullOrEmpty(item.authJson))
                        {
                            _vault.SetAuthJson(newId, item.authJson);
                            restoredTokens++;
                        }

                        _state.accounts.Add(incoming);
                        added++;
                    }
                }

                if (payload.settings != null)
                {
                    if (!string.IsNullOrWhiteSpace(payload.settings.theme)) _state.settings.theme = payload.settings.theme;
                    if (!string.IsNullOrWhiteSpace(payload.settings.viewMode)) _state.settings.viewMode = payload.settings.viewMode;
                    if (!string.IsNullOrWhiteSpace(payload.settings.sortMode)) _state.settings.sortMode = payload.settings.sortMode;
                    if (!string.IsNullOrWhiteSpace(payload.settings.percentDisplay)) _state.settings.percentDisplay = payload.settings.percentDisplay;
                    if (payload.settings.hideEmails.HasValue) _state.settings.hideEmails = payload.settings.hideEmails;
                    if (payload.settings.autoRefreshMins == 0 || payload.settings.autoRefreshMins == 5 ||
                        payload.settings.autoRefreshMins == 15 || payload.settings.autoRefreshMins == 30)
                        _state.settings.autoRefreshMins = payload.settings.autoRefreshMins;
                }

                SaveLocked();
            }

            EmitState();
            return new PortableImportResult
            {
                AddedCount = added,
                UpdatedCount = updated,
                RestoredTokens = restoredTokens
            };
        }

        private bool ShouldReplaceExistingTokenOnImportLocked(
            AccountRecord existing,
            AccountRecord incoming,
            string prov,
            string incomingAuthJson)
        {
            if (string.IsNullOrEmpty(incomingAuthJson)) return false;

            string localAuthJson = null;
            try { localAuthJson = _vault.GetAuthJson(existing.id); }
            catch { localAuthJson = null; }

            if (string.IsNullOrEmpty(localAuthJson)) return true;
            if (string.Equals(existing.status, "auth_expired", StringComparison.OrdinalIgnoreCase)) return true;
            if (string.Equals(localAuthJson, incomingAuthJson, StringComparison.Ordinal)) return false;

            string localRefresh = existing.lastAuthRefresh;
            string incomingRefresh = incoming.lastAuthRefresh;

            if (prov == Providers.Grok)
            {
                ParsedGrokAuthMetadata localMeta = null;
                ParsedGrokAuthMetadata incMeta = null;
                try { localMeta = GrokBridge.ParseGrokAuthJson(localAuthJson); } catch { }
                try { incMeta = GrokBridge.ParseGrokAuthJson(incomingAuthJson); } catch { }

                if (string.IsNullOrEmpty(localRefresh) && localMeta != null) localRefresh = localMeta.LastRefresh;
                if (string.IsNullOrEmpty(incomingRefresh) && incMeta != null) incomingRefresh = incMeta.LastRefresh;

                if (!string.IsNullOrEmpty(incomingRefresh) || !string.IsNullOrEmpty(localRefresh))
                    return ActiveAuth.IsNewerAuthRefresh(incomingRefresh, localRefresh);

                if (incMeta != null && incMeta.ExpiresAtSec.HasValue)
                {
                    if (localMeta == null || !localMeta.ExpiresAtSec.HasValue) return true;
                    return incMeta.ExpiresAtSec.Value > localMeta.ExpiresAtSec.Value;
                }
                return false;
            }
            else if (prov == Providers.Claude)
            {
                ClaudeAuthMetadata localMeta = null;
                ClaudeAuthMetadata incMeta = null;
                try { localMeta = ClaudeBridge.ParseCredentialsMetadata(localAuthJson); } catch { }
                try { incMeta = ClaudeBridge.ParseCredentialsMetadata(incomingAuthJson); } catch { }
                if (incMeta != null && incMeta.ExpiresAtMs.HasValue)
                {
                    if (localMeta == null || !localMeta.ExpiresAtMs.HasValue) return true;
                    return incMeta.ExpiresAtMs.Value > localMeta.ExpiresAtMs.Value;
                }
                return false;
            }
            else
            {
                ParsedAuthMetadata localMeta = null;
                ParsedAuthMetadata incMeta = null;
                try { localMeta = ActiveAuth.ParseAuthJsonMetadata(localAuthJson); } catch { }
                try { incMeta = ActiveAuth.ParseAuthJsonMetadata(incomingAuthJson); } catch { }

                if (string.IsNullOrEmpty(localRefresh) && localMeta != null) localRefresh = localMeta.LastRefresh;
                if (string.IsNullOrEmpty(incomingRefresh) && incMeta != null) incomingRefresh = incMeta.LastRefresh;

                if (!string.IsNullOrEmpty(incomingRefresh) || !string.IsNullOrEmpty(localRefresh))
                    return ActiveAuth.IsNewerAuthRefresh(incomingRefresh, localRefresh);

                long localFetched = existing.snapshot != null ? existing.snapshot.fetchedAt : 0;
                long incFetched = incoming.snapshot != null ? incoming.snapshot.fetchedAt : 0;
                return incFetched > localFetched;
            }
        }

        private AccountRecord FindMatchingAccountForImportLocked(AccountRecord incoming, string prov)
        {
            foreach (var a in _state.accounts)
            {
                if (Providers.Normalize(a.provider) != prov) continue;
                if (prov == Providers.Codex)
                {
                    if (!string.IsNullOrEmpty(incoming.chatgptAccountId) && !string.IsNullOrEmpty(a.chatgptAccountId))
                    {
                        if (string.Equals(a.chatgptAccountId, incoming.chatgptAccountId, StringComparison.OrdinalIgnoreCase))
                        {
                            if (string.IsNullOrEmpty(incoming.email) || string.IsNullOrEmpty(a.email) ||
                                string.Equals(a.email, incoming.email, StringComparison.OrdinalIgnoreCase))
                                return a;
                        }
                    }
                    else if (!string.IsNullOrEmpty(incoming.email) && !string.IsNullOrEmpty(a.email) &&
                        string.Equals(a.email, incoming.email, StringComparison.OrdinalIgnoreCase))
                    {
                        return a;
                    }
                }
                else if (prov == Providers.Grok)
                {
                    if (!string.IsNullOrEmpty(incoming.providerAccountId) && !string.IsNullOrEmpty(a.providerAccountId) &&
                        string.Equals(a.providerAccountId, incoming.providerAccountId, StringComparison.OrdinalIgnoreCase))
                        return a;
                    if (!string.IsNullOrEmpty(incoming.userSub) && !string.IsNullOrEmpty(a.userSub) &&
                        string.Equals(a.userSub, incoming.userSub, StringComparison.OrdinalIgnoreCase))
                        return a;
                    if (!string.IsNullOrEmpty(incoming.email) && !string.IsNullOrEmpty(a.email) &&
                        string.Equals(a.email, incoming.email, StringComparison.OrdinalIgnoreCase))
                        return a;
                }
                else
                {
                    if (!string.IsNullOrEmpty(incoming.email) && !string.IsNullOrEmpty(a.email) &&
                        string.Equals(a.email, incoming.email, StringComparison.OrdinalIgnoreCase))
                        return a;
                }
            }
            return null;
        }
    }
}
