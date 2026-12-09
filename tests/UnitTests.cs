using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Text;
using Microsoft.Win32;
using CodexUsage;

public static class UnitTests
{
    private static int _passed;
    private static int _failed;

    private static void Assert(bool cond, string message)
    {
        if (!cond) throw new Exception("Assertion failed: " + message);
    }

    private static void Run(string name, Action test)
    {
        try
        {
            test();
            _passed++;
            Console.WriteLine("  PASS  " + name);
        }
        catch (Exception ex)
        {
            _failed++;
            Console.WriteLine("  FAIL  " + name + " -> " + ex.Message);
        }
    }

    private static string MakeFakeJwt(Dictionary<string, object> payload)
    {
        string hdr = Convert.ToBase64String(Encoding.UTF8.GetBytes("{\"alg\":\"RS256\",\"typ\":\"JWT\"}"))
            .TrimEnd('=').Replace('+', '-').Replace('/', '_');
        string body = Convert.ToBase64String(Encoding.UTF8.GetBytes(JsonUtil.Serialize(payload)))
            .TrimEnd('=').Replace('+', '-').Replace('/', '_');
        return hdr + "." + body + ".sig";
    }

    private static string MakeAuth(string email, string accountId, string lastRefresh, string plan = "plus")
    {
        var authClaim = new Dictionary<string, object>();
        authClaim["chatgpt_account_id"] = accountId;
        authClaim["chatgpt_plan_type"] = plan;
        authClaim["chatgpt_subscription_active_until"] = "2027-01-01T00:00:00Z";

        var payload = new Dictionary<string, object>();
        payload["email"] = email;
        payload["name"] = "Test User";
        payload["sub"] = "sub-" + email;
        payload["https://api.openai.com/auth"] = authClaim;

        string jwt = MakeFakeJwt(payload);
        var tokens = new Dictionary<string, object>();
        tokens["id_token"] = jwt;
        tokens["access_token"] = jwt;
        tokens["refresh_token"] = "rt-" + email + "-" + lastRefresh;
        tokens["account_id"] = accountId;

        var root = new Dictionary<string, object>();
        root["auth_mode"] = "chatgpt";
        root["tokens"] = tokens;
        root["last_refresh"] = lastRefresh;
        return JsonUtil.Serialize(root);
    }

    private static AccountRecord MakeScoredAcc(string id, string label, int order, int pUsed, int sUsed, long pReset, long sReset, bool unlimited = false)
    {
        return new AccountRecord
        {
            id = id,
            label = label,
            order = order,
            email = id + "@example.com",
            planType = "plus",
            status = "ok",
            snapshot = new AccountUsageSnapshot
            {
                fetchedAt = JsonUtil.UnixNowMs(),
                rateLimits = new RateLimitSnapshot
                {
                    limitId = "codex",
                    primary = new RateLimitWindow { usedPercent = pUsed, windowDurationMins = 300, resetsAt = pReset },
                    secondary = new RateLimitWindow { usedPercent = sUsed, windowDurationMins = 10080, resetsAt = sReset },
                    credits = new CreditsSnapshot { hasCredits = unlimited, unlimited = unlimited, balance = "0" },
                    planType = "plus"
                }
            }
        };
    }

    public static int Main()
    {
        Console.WriteLine("Running Codex Usage Native C# Test Suite...");
        long nowSec = 1999990000;

        Run("Scoring: prefers balanced quota over weekly bottleneck", delegate
        {
            var bottlenecked = MakeScoredAcc("a", "Bottlenecked", 0, 10, 95, nowSec + 3600, nowSec + 86400);
            var balanced = MakeScoredAcc("b", "Balanced", 1, 30, 15, nowSec + 3600, nowSec + 86400);
            var best = Scoring.PickBestAccount(new List<AccountRecord> { bottlenecked, balanced }, nowSec);
            Assert(best != null && best.Account.id == "b", "Expected balanced account to win");
            Assert(Scoring.FormatScoreReason(best.Account, best.Score, false) == "70% 5h · 85% 7d", "Remaining summary format");
            Assert(Scoring.FormatScoreReason(best.Account, best.Score, true) == "30% 5h · 15% 7d used", "Used summary format");
        });

        Run("Scoring: exhausted blocked unless unlimited credits", delegate
        {
            var ex = MakeScoredAcc("ex", "Exhausted", 0, 100, 20, nowSec + 1800, nowSec + 86400, false);
            var unlim = MakeScoredAcc("unlim", "Unlimited", 1, 100, 20, nowSec + 1800, nowSec + 86400, true);
            Assert(!Scoring.ScoreAccount(ex, nowSec).Usable, "Exhausted should be unusable");
            Assert(Scoring.ScoreAccount(unlim, nowSec).Usable, "Unlimited should remain usable");
            Assert(Scoring.PickBestAccount(new List<AccountRecord> { ex, unlim }, nowSec).Account.id == "unlim", "Expected unlimited");
        });

        Run("Scoring: sorts all 4 modes & formats labels/countdowns", delegate
        {
            var a1 = MakeScoredAcc("1", "Zeta", 2, 60, 50, nowSec + 7200, nowSec + 86400);
            var a2 = MakeScoredAcc("2", "Alpha", 0, 10, 5, nowSec + 9000, nowSec + 86400);
            var a3 = MakeScoredAcc("3", "Mid", 1, 100, 20, nowSec + 900, nowSec + 86400);
            var list = new List<AccountRecord> { a1, a2, a3 };

            Assert(string.Join(",", Scoring.SortAccounts(list, "best", nowSec).Select(x => x.id)) == "2,1,3", "best sort");
            Assert(string.Join(",", Scoring.SortAccounts(list, "soonest_reset", nowSec).Select(x => x.id)) == "3,1,2", "soonest_reset sort");
            Assert(string.Join(",", Scoring.SortAccounts(list, "custom", nowSec).Select(x => x.id)) == "2,3,1", "custom sort");
            Assert(string.Join(",", Scoring.SortAccounts(list, "name", nowSec).Select(x => x.id)) == "2,3,1", "name sort");

            Assert(Scoring.FormatCompactTokens(1038682984) == "1.04B", "compact tokens B");
            Assert(Scoring.FormatCompactTokens(null) == "-", "null tokens uses hyphen placeholder");
            Assert(Scoring.FormatUsdAmount(null) == "-", "null usd uses hyphen placeholder");
            Assert(new AppSettings().autoRefreshMins == 0, "autoRefreshMins defaults to 0 (Off)");
            var cdShort = Scoring.FormatResetCountdown(nowSec + 1200, nowSec * 1000);
            var cdLong = Scoring.FormatResetCountdown(nowSec + 7200, nowSec * 1000);
            Assert(cdShort.NeedsSecondTicks && !cdLong.NeedsSecondTicks, "adaptive second-tick flag");
        });

        Run("Scoring: exhausted accounts sort by soonest reset in Best available & auto-pick next unused color", delegate
        {
            var slowReset = MakeScoredAcc("agnes", "Agnes", 0, 100, 100, nowSec + 29640, nowSec + 29640);
            var midReset = MakeScoredAcc("nerissa", "Nerissa", 1, 100, 100, nowSec + 26700, nowSec + 26700);
            var fastReset = MakeScoredAcc("nadine", "Nadine", 2, 100, 100, nowSec + 25680, nowSec + 25680);
            var expiredAcc = MakeScoredAcc("exp", "Expired", 3, 100, 100, nowSec + 1000, nowSec + 1000);
            expiredAcc.status = "auth_expired";

            var sortedBest = Scoring.SortAccounts(
                new List<AccountRecord> { slowReset, midReset, fastReset, expiredAcc },
                "best", nowSec);
            Assert(
                string.Join(",", sortedBest.Select(x => x.id)) == "nadine,nerissa,agnes,exp",
                "Expected exhausted accounts sorted by soonest reset ahead of auth_expired");

            var colorList = new List<AccountRecord>
            {
                new AccountRecord { color = "emerald" },
                new AccountRecord { color = "emerald" },
                new AccountRecord { color = "cyan" }
            };
            Assert(Scoring.PickNextUnusedColor(colorList) == "blue", "Expected next unused color blue");
            Assert(Scoring.PickNextUnusedColor(new List<AccountRecord>()) == "emerald", "Expected emerald for empty list");
        });

        Run("Scoring: banked reset credits, Ready untouched windows, weekly-only normalization & email masking", delegate
        {
            var weeklyOnlyRl = new RateLimitSnapshot
            {
                primary = new RateLimitWindow { usedPercent = 0, windowDurationMins = 10080, resetsAt = nowSec + 500000 },
                secondary = null
            };
            var norm = Scoring.NormalizeWindows(weeklyOnlyRl);
            Assert(norm.ShortWindow == null && norm.WeeklyWindow != null && norm.WeeklyWindow.windowDurationMins == 10080, "Weekly-only must map to WeeklyWindow");

            var freshSt = Scoring.FormatWindowStatus(weeklyOnlyRl.primary, nowSec * 1000);
            Assert(freshSt != null && freshSt.IsFreshReady && freshSt.Label == "Ready" && !freshSt.NeedsSecondTicks, "Fresh 0% window should be Ready");

            var withBanked = MakeScoredAcc("bk", "BankedAcc", 0, 100, 50, nowSec + 1200, nowSec + 86400);
            withBanked.snapshot.rateLimitResetCredits = new RateLimitResetCreditsSummary
            {
                availableCount = 2,
                credits = new List<RateLimitResetCredit>
                {
                    new RateLimitResetCredit { id = "c1", status = "available", title = "Bonus Reset" },
                    new RateLimitResetCredit { id = "c2", status = "redeemed", title = "Used Reset" }
                }
            };
            Assert(Scoring.GetBankedResetCount(withBanked) == 2, "Banked count mismatch");
            Assert(Scoring.GetAvailableResetCredits(withBanked).Count == 1, "Available credit rows mismatch");
            Assert(Scoring.CountTotalBankedResets(new List<AccountRecord> { withBanked }) == 2, "Total banked count mismatch");

            Assert(Scoring.MaskEmail("alex.work@gmail.com") == "a•••@g•••.com", "Email mask format");
            Assert(new AppSettings().hideEmails == true, "hideEmails should default to true");
        });

        Run("ActiveAuth: JWT claims, workspace disambiguation & backup/restore security", delegate
        {
            string tmp = Path.Combine(Path.GetTempPath(), "codex-native-auth-test-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(tmp);
            try
            {
                string rawA = MakeAuth("me@example.com", "ws-personal", "2026-12-01T10:00:00Z", "pro");
                string rawB = MakeAuth("me@example.com", "ws-team", "2026-12-01T11:00:00Z", "team");
                var metaA = ActiveAuth.ParseAuthJsonMetadata(rawA);
                Assert(metaA.Email == "me@example.com" && metaA.PlanType == "pro", "JWT parse");

                var teamRec = new AccountRecord { email = "me@example.com", chatgptAccountId = "ws-team", userSub = metaA.UserSub };
                var persRec = new AccountRecord { email = "me@example.com", chatgptAccountId = "ws-personal", userSub = metaA.UserSub };
                Assert(!ActiveAuth.DoesAuthMatchAccount(metaA, teamRec), "Must separate workspaces");
                Assert(ActiveAuth.DoesAuthMatchAccount(metaA, persRec), "Must match same workspace");

                string authPath = Path.Combine(tmp, "auth.json");
                string backupDir = Path.Combine(tmp, "backups");
                ActiveAuth.AtomicWriteFile(authPath, rawA);
                var b1 = ActiveAuth.CreateAuthBackup(authPath, backupDir, "pre-switch");
                Assert(b1 != null && b1.reason == "initial", "First backup should be initial");

                ActiveAuth.AtomicWriteFile(authPath, rawB);
                ActiveAuth.RestoreAuthBackupFile(backupDir, b1.filename, authPath);
                Assert(ActiveAuth.ParseAuthJsonMetadata(File.ReadAllText(authPath)).ChatgptAccountId == "ws-personal", "Restore failed");

                bool threw = false;
                try { ActiveAuth.RestoreAuthBackupFile(backupDir, "../auth.json", authPath); } catch { threw = true; }
                Assert(threw, "Path traversal must throw");
            }
            finally { NativeDpapiVault.ShredAndRemoveDirectory(tmp); }
        });

        Run("NativeDpapiVault: Windows ProtectedData roundtrip & ephemeral CODEX_HOME shredding", delegate
        {
            string tmp = Path.Combine(Path.GetTempPath(), "codex-native-vault-test-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(tmp);
            try
            {
                string vaultPath = Path.Combine(tmp, "vault-native.json");
                var vault = new NativeDpapiVault(vaultPath);
                Assert(vault.IsAvailable(), "Windows DPAPI should be available");

                string secret = "{\"tokens\":{\"refresh_token\":\"super_secret_dpapi_xyz\"}}";
                vault.SetAuthJson("acc-1", secret);
                string onDisk = File.ReadAllText(vaultPath);
                Assert(!onDisk.Contains("super_secret_dpapi_xyz"), "Plaintext leaked on disk!");
                Assert(vault.GetAuthJson("acc-1") == secret, "DPAPI decrypt mismatch");

                string tempHomeSeen = null;
                var res = NativeDpapiVault.WithEphemeralCodexHomeAsync(secret, delegate (string dir)
                {
                    tempHomeSeen = dir;
                    Assert(File.ReadAllText(Path.Combine(dir, "auth.json")) == secret, "Ephemeral auth mismatch");
                    File.WriteAllText(Path.Combine(dir, "auth.json"), "{\"tokens\":{\"refresh_token\":\"rotated\"}}");
                    return System.Threading.Tasks.Task.FromResult(99);
                }, tmp).GetAwaiter().GetResult();

                Assert(res.Result == 99 && res.AuthJsonChanged && res.AuthJsonAfter.Contains("rotated"), "Token rotation capture");
                Assert(!Directory.Exists(tempHomeSeen), "Ephemeral CODEX_HOME must be deleted");
            }
            finally { NativeDpapiVault.ShredAndRemoveDirectory(tmp); }
        });

        Run("AccountService: upsert, switch active with backup & preserve fresher token", delegate
        {
            string tmp = Path.Combine(Path.GetTempPath(), "codex-native-svc-test-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(tmp);
            try
            {
                var vault = new NativeDpapiVault(Path.Combine(tmp, "vault-native.json"));
                string authPath = Path.Combine(tmp, "active-auth.json");
                var svc = new AccountService(Path.Combine(tmp, "state.json"), vault, Path.Combine(tmp, "backups"), authPath, tmp);
                svc.Load();

                string auth1Old = MakeAuth("one@example.com", "acct-1", "2026-12-01T08:00:00Z", "plus");
                string auth1New = MakeAuth("one@example.com", "acct-1", "2026-12-01T10:30:00Z", "pro");
                string auth2 = MakeAuth("two@example.com", "acct-2", "2026-12-01T09:00:00Z", "team");

                var r1 = svc.UpsertAccountFromAuthJson(auth1Old, "Account One");
                var r2 = svc.UpsertAccountFromAuthJson(auth2, "Account Two");
                Assert(!r1.wasUpdated && !r2.wasUpdated, "Initial adds");

                ActiveAuth.AtomicWriteFile(authPath, auth1New);
                var sw = svc.SetActiveAccount(r2.account.id);
                Assert(sw.backupCreated != null && sw.backupCreated.reason == "initial", "Backup created");
                Assert(sw.syncedPreviousAccountId == r1.account.id, "Fresher token synced back");
                Assert(vault.GetAuthJson(r1.account.id).Contains("2026-12-01T10:30:00Z"), "Vault updated with fresh token");
                Assert(ActiveAuth.ParseAuthJsonMetadata(File.ReadAllText(authPath)).Email == "two@example.com", "Active swapped");

                svc.RestoreBackup(sw.backupCreated.filename);
                Assert(ActiveAuth.ParseAuthJsonMetadata(File.ReadAllText(authPath)).Email == "one@example.com", "Restore active");

                svc.DeleteAccount(r2.account.id);
                Assert(!vault.HasAuthJson(r2.account.id), "Vault cleaned on delete");
            }
            finally { NativeDpapiVault.ShredAndRemoveDirectory(tmp); }
        });

        Run("CodexBridge: live native codex.exe read-only check & OAuth start/cancel", delegate
        {
            Assert(CodexJsonRpcClient.BuildAppServerArgs("") == "app-server", "Default app-server args must omit --stdio");
            Assert(CodexJsonRpcClient.BuildAppServerArgs("node wrapper.js") == "node wrapper.js app-server", "Prefix args must prepend cleanly");
            Assert(CodexJsonRpcClient.BuildAppServerArgs("", true) == "app-server --stdio", "Legacy fallback args must include --stdio");

            if (string.Equals(Environment.GetEnvironmentVariable("SKIP_LIVE_CLI_TESTS"), "1", StringComparison.Ordinal))
                return;

            var info = CodexBridge.InspectCodexBinary("");
            Assert(info.found && !string.IsNullOrEmpty(info.path), "Native codex.exe not found");
            var bin = CodexBridge.FindCodexExecutable("");
            Assert(bin != null && bin.Command.ToLowerInvariant().EndsWith("codex.exe"), "Expected direct codex.exe binary");

            string defaultAuth = ActiveAuth.GetDefaultCodexAuthPath();
            if (File.Exists(defaultAuth))
            {
                string authText = File.ReadAllText(defaultAuth, Encoding.UTF8);
                var live = NativeDpapiVault.WithEphemeralCodexHomeAsync(authText, dir => CodexBridge.FetchCodexAccountLiveAsync(bin, dir))
                    .GetAwaiter().GetResult();
                Assert(!live.Result.RequiresAuth && live.Result.Snapshot.rateLimits != null, "Live rate limit fetch failed");
            }

            string loginDir = Path.Combine(Path.GetTempPath(), "codex-native-oauth-test-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(loginDir);
            try
            {
                var session = CodexBridge.StartCodexLoginSessionAsync(bin, loginDir, "chatgpt").GetAwaiter().GetResult();
                Assert(!string.IsNullOrEmpty(session.AuthUrl) && session.AuthUrl.StartsWith("https://"), "Expected https authUrl");
                session.CancelAsync().GetAwaiter().GetResult();
            }
            finally { NativeDpapiVault.ShredAndRemoveDirectory(loginDir); }
        });

        Run("GrokBridge: auth parsing, billing snapshot, fresh-reset 0% fallback & multi-account scoring", delegate
        {
            string claudeUsage = "{"
                + "\"five_hour\":{\"utilization\":33.0,\"resets_at\":\"2026-04-11T07:00:00.000000+00:00\"},"
                + "\"seven_day\":{\"utilization\":13.0,\"resets_at\":\"2026-04-17T00:59:59.000000+00:00\"}"
                + "}";
            var claudeSnap = ClaudeBridge.ParseUsageJson(claudeUsage, nowSec * 1000L);
            Assert(claudeSnap.rateLimits.primary.usedPercent == 33, "Claude 5-hour used percent");
            Assert(claudeSnap.rateLimits.secondary.usedPercent == 13, "Claude weekly used percent");
            Assert(claudeSnap.rateLimits.primary.resetsAt.HasValue, "Claude 5-hour reset time");
            Assert(Providers.Normalize("claude") == Providers.Claude, "Claude provider id");

            Assert(AppUpdater.IsNewerRelease("1.0.0", "v1.2.0"), "Newer GitHub release must be detected");
            Assert(!AppUpdater.IsNewerRelease("1.0.0", "v1.0.0"), "Same release must not count as an update");
            Assert(!AppUpdater.IsNewerRelease("1.3.0", "v1.2.9"), "Older release must not count as an update");
            string releaseJson = "{\"tag_name\":\"v1.2.0\",\"assets\":["
                + "{\"name\":\"notes.zip\",\"browser_download_url\":\"https://example.com/notes.zip\"},"
                + "{\"name\":\"Quota Desk Setup.exe\",\"browser_download_url\":\"https://example.com/setup.exe\"}"
                + "]}";
            Assert(AppUpdater.ReadTagName(releaseJson) == "v1.2.0", "Release tag");
            Assert(AppUpdater.PickSetupAssetUrl(releaseJson) == "https://example.com/setup.exe", "Setup asset must be chosen");
            string silentArgs = AppUpdater.BuildSilentUpdateArgs();
            Assert(silentArgs.Contains("/VERYSILENT") && silentArgs.Contains("/LAUNCHAFTERUPDATE=1"), "Updater must invoke Inno Setup silently with relaunch flag");
            string bgArgs = AppUpdater.BuildBackgroundInstallArgs(@"C:\Users\Demo\AppData\Local\Programs\Quota Desk\");
            Assert(bgArgs.Contains("/NOCLOSEAPPLICATIONS") && bgArgs.Contains("/DIR=\"C:\\Users\\Demo\\AppData\\Local\\Programs\\Quota Desk\""), "Background install must pass /NOCLOSEAPPLICATIONS and trimmed /DIR");
            Assert(AppUpdater.BuildRestartArgs() == "--wait-mutex", "Restart must pass --wait-mutex");

            string updTmp = Path.Combine(Path.GetTempPath(), "usage-updater-test-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(updTmp);
            try
            {
                string fakeAppDir = Path.Combine(updTmp, "app");
                string fakeUpdateDir = Path.Combine(updTmp, "updates");
                Directory.CreateDirectory(fakeAppDir);
                Directory.CreateDirectory(fakeUpdateDir);

                string fakeSelf = Path.Combine(fakeAppDir, "Quota Desk.exe");
                File.WriteAllText(fakeSelf, "OLD_EXE", Encoding.UTF8);
                string stagedOld;
                Assert(AppUpdater.StageSelfBinaryForInstall(fakeSelf, out stagedOld), "StageSelfBinaryForInstall must rename exe");
                Assert(!File.Exists(fakeSelf) && File.Exists(stagedOld), "Staged .old backup must exist");
                AppUpdater.RollbackStagedSelfBinary(fakeSelf, stagedOld);
                Assert(File.Exists(fakeSelf) && !File.Exists(stagedOld), "Rollback must restore original exe");

                File.WriteAllText(fakeSelf + ".old", "STALE", Encoding.UTF8);
                File.WriteAllText(Path.Combine(fakeUpdateDir, "Quota Desk Setup.exe.download"), "PARTIAL", Encoding.UTF8);
                AppUpdater.CleanupOldUpdateArtifacts(fakeAppDir, fakeUpdateDir);
                Assert(!File.Exists(fakeSelf + ".old") && !File.Exists(Path.Combine(fakeUpdateDir, "Quota Desk Setup.exe.download")), "CleanupOldUpdateArtifacts must remove .old and .download files");

                var portFinder = new TcpListener(IPAddress.Loopback, 0);
                portFinder.Start();
                int port = ((IPEndPoint)portFinder.LocalEndpoint).Port;
                portFinder.Stop();

                byte[] fakeSetupBytes = new byte[80000];
                for (int bi = 0; bi < fakeSetupBytes.Length; bi++) fakeSetupBytes[bi] = (byte)(bi & 0xFF);
                string prefix = "http://127.0.0.1:" + port + "/";
                using (var listener = new HttpListener())
                {
                    listener.Prefixes.Add(prefix);
                    listener.Start();
                    var srvTask = System.Threading.Tasks.Task.Run(delegate
                    {
                        for (int reqCount = 0; reqCount < 2; reqCount++)
                        {
                            var ctx = listener.GetContext();
                            if (ctx.Request.RawUrl.StartsWith("/latest", StringComparison.Ordinal))
                            {
                                string mockJson = "{\"tag_name\":\"v9.9.9\",\"assets\":[{\"name\":\"Quota Desk Setup.exe\",\"browser_download_url\":\"" + prefix + "setup.exe\"}]}";
                                byte[] buf = Encoding.UTF8.GetBytes(mockJson);
                                ctx.Response.ContentType = "application/json";
                                ctx.Response.ContentLength64 = buf.Length;
                                ctx.Response.OutputStream.Write(buf, 0, buf.Length);
                            }
                            else
                            {
                                ctx.Response.ContentType = "application/octet-stream";
                                ctx.Response.ContentLength64 = fakeSetupBytes.Length;
                                ctx.Response.OutputStream.Write(fakeSetupBytes, 0, fakeSetupBytes.Length);
                            }
                            ctx.Response.OutputStream.Close();
                        }
                    });

                    var seenStages = new List<UpdateStage>();
                    Action<UpdateState> obs = delegate (UpdateState s)
                    {
                        lock (seenStages)
                        {
                            if (seenStages.Count == 0 || seenStages[seenStages.Count - 1] != s.Stage)
                                seenStages.Add(s.Stage);
                        }
                    };
                    AppUpdater.StateChanged += obs;
                    try
                    {
                        var chk = AppUpdater.CheckForUpdatesAsync(true, prefix + "latest").GetAwaiter().GetResult();
                        Assert(chk.Stage == UpdateStage.Available && chk.LatestVersion == "9.9.9", "CheckForUpdatesAsync must reach Available for newer version");

                        var dlInst = AppUpdater.DownloadAndInstallAsync(fakeUpdateDir, delegate (string setup, string dir)
                        {
                            Assert(File.Exists(setup) && new FileInfo(setup).Length == fakeSetupBytes.Length, "Downloaded setup bytes must match");
                            return System.Threading.Tasks.Task.FromResult(0);
                        }).GetAwaiter().GetResult();
                        Assert(dlInst.Stage == UpdateStage.ReadyToRestart && dlInst.LatestVersion == "9.9.9", "DownloadAndInstallAsync must end at ReadyToRestart");
                        Assert(seenStages.Contains(UpdateStage.Downloading) && seenStages.Contains(UpdateStage.Installing) && seenStages.Contains(UpdateStage.ReadyToRestart),
                            "Must emit Downloading, Installing, and ReadyToRestart stages");
                    }
                    finally
                    {
                        AppUpdater.StateChanged -= obs;
                        AppUpdater.SetStateForTesting(new UpdateState());
                    }
                    srvTask.GetAwaiter().GetResult();
                }
            }
            finally
            {
                NativeDpapiVault.ShredAndRemoveDirectory(updTmp);
            }

            string cursorArgs = GrokBridge.BuildCursorLaunchArguments(@"C:\Profiles\Joanna");
            Assert(cursorArgs.Contains(@"--user-data-dir C:\Profiles\Joanna"), "Cursor launch must target that account's profile");
            Assert(cursorArgs.Contains(@"--extensions-dir C:\Profiles\Joanna\extensions"), "Cursor launch must keep extensions inside the profile");
            Assert(cursorArgs.Contains("--new-window"), "Cursor launch must open its own window");
            string quoted = GrokBridge.QuoteProcessArg(@"C:\My Profiles\Joanna");
            Assert(quoted.StartsWith("\"") && quoted.EndsWith("\""), "Paths with spaces must be quoted");

            var jwtPayload = new Dictionary<string, object>();
            jwtPayload["email"] = "dev1@xsub.io";
            jwtPayload["name"] = "Dev One";
            jwtPayload["sub"] = "xai-sub-1";
            jwtPayload["exp"] = nowSec + 3600;
            string jwt = MakeFakeJwt(jwtPayload);

            string grokAuthJson = JsonUtil.Serialize(new Dictionary<string, object>
            {
                { "access_token", jwt },
                { "refresh_token", "rt-grok-1" },
                { "team_id", "team-alpha" },
                { "tier", "super" },
                { "last_refresh", "2026-12-01T12:00:00Z" }
            });

            var meta = GrokBridge.ParseGrokAuthJson(grokAuthJson);
            Assert(meta.HasTokens && meta.Email == "dev1@xsub.io" && meta.AccountId == "team-alpha" && meta.PlanType == "super", "Grok auth parse");

            string issuerKey = "https://auth.x.ai::b1a00492-073a-47ea-816f-4c329264a828";
            string issuerNestedAuth = JsonUtil.Serialize(new Dictionary<string, object>
            {
                {
                    issuerKey,
                    new Dictionary<string, object>
                    {
                        { "key", jwt },
                        { "refresh_token", "xai_rt_nested_1" },
                        { "auth_mode", "oidc" },
                        { "create_time", "2026-12-01T00:00:00Z" },
                        { "expires_at", "2026-12-08T00:00:00Z" },
                        { "user_id", "usr_nested_1" },
                        { "email", "nested@xsub.io" }
                    }
                }
            });
            var nestedMeta = GrokBridge.ParseGrokAuthJson(issuerNestedAuth);
            Assert(nestedMeta.HasTokens && nestedMeta.AccessToken == jwt && nestedMeta.RefreshToken == "xai_rt_nested_1", "Issuer-keyed token parse");
            Assert(nestedMeta.Email == "nested@xsub.io" && nestedMeta.UserSub == "usr_nested_1", "Issuer-keyed metadata parse");
            Assert(nestedMeta.OAuthClientId == "b1a00492-073a-47ea-816f-4c329264a828", "Issuer-keyed clientId parse");
            Assert(nestedMeta.ExpiresAtSec.HasValue && nestedMeta.ExpiresAtSec.Value > 1700000000, "ISO expires_at parse");

            string mergedNested = GrokBridge.MergeRefreshedTokenIntoAuthJson(issuerNestedAuth, "new-access-tok", "new-rt-tok", null, 7200);
            var mergedDict = JsonUtil.DeserializeDict(mergedNested);
            var innerDict = JsonUtil.GetDict(mergedDict, issuerKey);
            Assert(innerDict != null && JsonUtil.GetString(innerDict, "key") == "new-access-tok" && JsonUtil.GetString(innerDict, "refresh_token") == "new-rt-tok", "Nested refresh must preserve issuer key");
            Assert(!mergedDict.ContainsKey("access_token"), "Must not pollute root with access_token when nested");

            string billingJson = "{"
                + "\"config\": {"
                + "  \"currentPeriod\": { \"type\": \"USAGE_PERIOD_TYPE_WEEKLY\", \"start\": \"2026-11-28T00:00:00+00:00\", \"end\": \"2026-12-05T00:00:00+00:00\" },"
                + "  \"creditUsagePercent\": 24,"
                + "  \"productUsage\": [ { \"product\": \"chat\", \"usagePercent\": 6 }, { \"product\": \"grokbuild\", \"usagePercent\": 18 } ],"
                + "  \"onDemandCap\": { \"val\": 50 },"
                + "  \"onDemandUsed\": { \"val\": 4.25 },"
                + "  \"isUnifiedBillingUser\": true,"
                + "  \"prepaidBalance\": 15.5"
                + "} }";

            var parsed = GrokBridge.ParseGrokBillingSnapshot(billingJson, nowSec * 1000, "super");
            var snap = parsed.Item1;
            Assert(snap.grokUsage != null && snap.grokUsage.creditUsagePercent == 24, "Expected 24% used");
            Assert(snap.grokUsage.productUsage.Count == 2 && snap.grokUsage.productUsage[0].product == "grokbuild", "Expected productUsage sorted desc");
            Assert(snap.grokUsage.prepaidBalance.HasValue && Math.Abs(snap.grokUsage.prepaidBalance.Value - 15.5) < 0.001, "Expected prepaid balance");
            Assert(snap.rateLimits != null && snap.rateLimits.secondary != null && snap.rateLimits.secondary.usedPercent == 24, "Normalized weekly window");
            Assert(Scoring.GetRemainingPercent(snap.rateLimits.secondary) == 76, "Expected 76% remaining");

            string resetJson = "{ \"config\": { \"currentPeriod\": { \"type\": \"USAGE_PERIOD_TYPE_WEEKLY\", \"end\": \"2026-12-08T00:00:00Z\" }, \"isUnifiedBillingUser\": true, \"tier\": 1 } }";
            var resetParsed = GrokBridge.ParseGrokBillingSnapshot(resetJson, nowSec * 1000);
            Assert(resetParsed.Item1.grokUsage.creditUsagePercent == 0, "Omitted creditUsagePercent must default to 0");
            Assert(resetParsed.Item2 == "x_subscription" && Scoring.FormatPlanLabel(resetParsed.Item2, Providers.Grok) == "X Sub", "Numeric tier 1 must normalize to X Sub");
            Assert(Scoring.FormatPlanLabel("1", Providers.Grok) == "X Sub", "Raw numeric plan fallback must format as X Sub");
            var freshSt = Scoring.FormatWindowStatus(resetParsed.Item1.rateLimits.secondary, nowSec * 1000);
            Assert(freshSt != null && freshSt.IsFreshReady && freshSt.Label == "Ready", "Fresh weekly pool should display Ready");
        });

        Run("GrokBridge: live grok.exe & Cursor.exe detection and ephemeral device-code start/cancel", delegate
        {
            if (string.Equals(Environment.GetEnvironmentVariable("SKIP_LIVE_CLI_TESTS"), "1", StringComparison.Ordinal))
                return;

            var gInfo = GrokBridge.InspectGrokBinary("");
            Assert(gInfo.found && !string.IsNullOrEmpty(gInfo.path), "Installed grok.exe should be detected");
            var cInfo = GrokBridge.InspectCursorBinary("");
            Assert(cInfo.found && !string.IsNullOrEmpty(cInfo.path), "Installed Cursor should be detected");

            var gBin = GrokBridge.FindGrokExecutable("");
            string tmp = Path.Combine(Path.GetTempPath(), "grok-unit-device-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(tmp);
            try
            {
                var session = GrokBridge.StartGrokLoginSessionAsync(gBin, tmp, "grokDeviceCode").GetAwaiter().GetResult();
                Assert(!string.IsNullOrEmpty(session.UserCode) && session.UserCode.Contains("-"), "Expected device user code");
                Assert(!string.IsNullOrEmpty(session.VerificationUrl) && session.VerificationUrl.StartsWith("https://"), "Expected https verification URL");
                session.CancelAsync().GetAwaiter().GetResult();
            }
            finally { NativeDpapiVault.ShredAndRemoveDirectory(tmp); }
        });

        Run("AntigravityBridge: smart /usage paste parser, countdown anchor & snapshot builder", delegate
        {
            string samplePaste =
                "Google AI Pro\n" +
                "Gemini Models\n" +
                "  5h: 72% remaining (resets in 2h 15m)\n" +
                "  Weekly: 18% used (resets in 4d 6h)\n" +
                "Partner Models (Claude / GPT)\n" +
                "  5-Hour: 95% left · resets in 4h 50m\n" +
                "  7d: 100% remaining\n" +
                "AI Credits: 42\n";

            var parsed = AntigravityBridge.ParseUsagePaste(samplePaste, nowSec);
            Assert(parsed.PlanType == "ai_pro", "Expected ai_pro plan");
            Assert(parsed.GeminiShortRemaining == 72, "Expected Gemini 5h 72% remaining");
            Assert(parsed.GeminiShortResetAt == nowSec + (2 * 3600) + (15 * 60), "5h prefix must not hijack 2h 15m countdown");
            Assert(parsed.GeminiWeeklyRemaining == 82, "Expected 18% used -> 82% remaining");
            Assert(parsed.GeminiWeeklyResetAt == nowSec + (4 * 86400) + (6 * 3600), "Expected 4d 6h weekly countdown");
            Assert(parsed.PartnerShortRemaining == 95, "Expected Partner 5h 95%");
            Assert(parsed.PartnerWeeklyRemaining == 100, "Expected Partner 7d 100%");
            Assert(parsed.AiCreditsRemaining.HasValue && Math.Abs(parsed.AiCreditsRemaining.Value - 42.0) < 0.01, "Expected 42 AI Credits");

            var snap = AntigravityBridge.BuildSnapshot(parsed, nowSec * 1000);
            Assert(snap.rateLimits != null && snap.rateLimits.primary.usedPercent == 28, "Gemini 5h usedPercent");
            Assert(snap.rateLimitsByLimitId != null && snap.rateLimitsByLimitId.ContainsKey("partner"), "Partner bucket missing");
            Assert(snap.rateLimitsByLimitId["partner"].primary.usedPercent == 5, "Partner 5h usedPercent");
            var extraAg = Scoring.GetExtraLimitBuckets(snap.rateLimitsByLimitId, snap.rateLimits.limitId);
            Assert(extraAg.Count == 1 && extraAg[0].primary.usedPercent == 5, "GetExtraLimitBuckets must return single partner bucket");

            if (!string.Equals(Environment.GetEnvironmentVariable("SKIP_LIVE_CLI_TESTS"), "1", StringComparison.Ordinal))
            {
                var agBin = AntigravityBridge.InspectAntigravityBinary("");
                Assert(agBin.found && agBin.version.ToLowerInvariant().Contains("agy"), "Installed agy CLI should be detected");
            }

            string slJson = "{"
                + "\"product\":\"antigravity\","
                + "\"version\":\"1.5.21\","
                + "\"plan_tier\":\"Google AI Pro\","
                + "\"email\":\"dev@gmail.com\","
                + "\"quota\":{"
                + "  \"gemini-5h\":{\"remaining_fraction\":0.6206,\"reset_time\":\"2026-12-02T03:32:09Z\",\"reset_in_seconds\":6312},"
                + "  \"gemini-weekly\":{\"remaining_fraction\":0.7333,\"reset_time\":\"2026-12-08T12:36:23Z\",\"reset_in_seconds\":557366},"
                + "  \"3p-5h\":{\"remaining_fraction\":1,\"reset_time\":\"1970-01-01T00:00:00Z\",\"reset_in_seconds\":0},"
                + "  \"3p-weekly\":{\"remaining_fraction\":1,\"reset_time\":\"1970-01-01T00:00:00Z\",\"reset_in_seconds\":0},"
                + "  \"ai-credits\":{\"remaining_amount\":42}"
                + "}}";
            var slRes = AntigravityBridge.ParseStatusLineJson(slJson, nowSec * 1000);
            Assert(slRes.Email == "dev@gmail.com" && slRes.PlanType == "ai_pro", "statusLine identity & plan");
            Assert(Scoring.GetRemainingPercent(slRes.Snapshot.rateLimits.primary) == 62, "gemini-5h 62% remaining");
            Assert(Scoring.GetRemainingPercent(slRes.Snapshot.rateLimits.secondary) == 73, "gemini-weekly 73% remaining");
            var pRl = slRes.Snapshot.rateLimitsByLimitId["partner"];
            Assert(Scoring.GetRemainingPercent(pRl.primary) == 100 && pRl.primary.resetsAt == null, "3p-5h unused Ready window");
            Assert(slRes.Snapshot.antigravityUsage.aiCreditsRemaining.HasValue && Math.Abs(slRes.Snapshot.antigravityUsage.aiCreditsRemaining.Value - 42.0) < 0.01, "AI credits remaining_amount");

            string usageCmdJson = "{"
                + "\"status\":\"SUCCESS\","
                + "\"command\":{\"name\":\"usage\",\"data\":{\"groups\":["
                + "{\"name\":\"Gemini Models\",\"buckets\":["
                + "{\"id\":\"gemini-weekly\",\"window\":\"weekly\",\"remaining_fraction\":0.7275,\"reset_time\":\"2026-12-13T03:38:14Z\"},"
                + "{\"id\":\"gemini-5h\",\"window\":\"5h\",\"remaining_fraction\":0.9113,\"reset_time\":\"2026-12-07T18:32:21Z\"}"
                + "]},"
                + "{\"name\":\"Claude and GPT models\",\"buckets\":["
                + "{\"id\":\"3p-weekly\",\"window\":\"weekly\",\"remaining_fraction\":0.2985,\"reset_time\":\"2026-12-11T12:12:10Z\"},"
                + "{\"id\":\"3p-5h\",\"window\":\"5h\",\"remaining_fraction\":1,\"reset_time\":\"1970-01-01T00:00:00Z\"}"
                + "]}"
                + "]}}}";
            var cmdRes = AntigravityBridge.ParseUsageCommandJson(usageCmdJson, nowSec * 1000);
            Assert(Scoring.GetRemainingPercent(cmdRes.Snapshot.rateLimits.primary) == 91, "usage cmd gemini-5h 91%");
            Assert(Scoring.GetRemainingPercent(cmdRes.Snapshot.rateLimits.secondary) == 73, "usage cmd gemini-weekly 73%");
            var cmdPartner = cmdRes.Snapshot.rateLimitsByLimitId["partner"];
            Assert(Scoring.GetRemainingPercent(cmdPartner.primary) == 100 && cmdPartner.primary.resetsAt == null, "usage cmd 3p-5h Ready");
            Assert(Scoring.GetRemainingPercent(cmdPartner.secondary) == 30, "usage cmd 3p-weekly 30%");

            if (string.Equals(Environment.GetEnvironmentVariable("SKIP_LIVE_CLI_TESTS"), "1", StringComparison.Ordinal))
                return;

            var liveAg = AntigravityBridge.FetchAntigravityLiveAsync("").GetAwaiter().GetResult();
            Assert(liveAg != null && liveAg.Snapshot != null && liveAg.Snapshot.rateLimits != null, "Live agy sync snapshot");
            Assert(liveAg.Snapshot.rateLimits.primary != null || liveAg.Snapshot.rateLimits.secondary != null, "Live agy quota window present");
        });

        Run("AccountService: multi-provider isolation, Grok ~/.grok swap/backup & legacy migration", delegate
        {
            string tmp = Path.Combine(Path.GetTempPath(), "usage-multi-svc-test-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(tmp);
            try
            {
                string statePath = Path.Combine(tmp, "state.json");
                string codexAuth = Path.Combine(tmp, "codex-auth.json");
                string grokAuth = Path.Combine(tmp, "grok-auth.json");
                string codexBk = Path.Combine(tmp, "backups");
                string grokBk = Path.Combine(tmp, "backups-grok");
                var vault = new NativeDpapiVault(Path.Combine(tmp, "vault-native.json"));

                string legacyJson = "{ \"version\": 1, \"accounts\": ["
                    + " { \"id\": \"legacy-1\", \"label\": \"LegacyCodex\", \"email\": \"old@example.com\" },"
                    + " { \"id\": \"grok-fix-1\", \"provider\": \"grok\", \"label\": \"mygmailuser\", \"email\": \"mygmailuser@gmail.com\", \"displayName\": \"My Name\", \"planType\": \"1\" }"
                    + " ], \"settings\": { \"theme\": \"dark\" } }";
                File.WriteAllText(statePath, legacyJson, Encoding.UTF8);

                var svc = new AccountService(statePath, vault, codexBk, codexAuth, tmp, grokAuth, grokBk);
                svc.Load();
                var st0 = svc.GetDashboardState();
                Assert(st0.accounts.Count == 2 && st0.accounts[0].provider == Providers.Codex, "Legacy account must default to codex");
                Assert(st0.accounts[1].label == "My Name", "Auto email-prefix label must upgrade to displayName");
                Assert(st0.accounts[1].planType == "x_subscription", "Numeric Grok planType 1 must upgrade to x_subscription");
                svc.DeleteAccount("grok-fix-1");

                string gAuthNamed = JsonUtil.Serialize(new Dictionary<string, object> { { "access_token", "tok-named" }, { "refresh_token", "rt-named" }, { "email", "longgmailhandle@gmail.com" }, { "name", "Alex" }, { "team_id", "t-named" } });
                var namedRes = svc.UpsertGrokAccountFromAuthJson(gAuthNamed);
                Assert(namedRes.account.label == "Alex", "Default label must prefer displayName over Gmail prefix");
                svc.DeleteAccount(namedRes.account.id);

                string gAuth1 = JsonUtil.Serialize(new Dictionary<string, object> { { "access_token", "tok-g1" }, { "refresh_token", "rt-g1" }, { "email", "g1@x.ai" }, { "team_id", "t1" }, { "last_refresh", "2026-12-01T08:00:00Z" } });
                string gAuth1Fresh = JsonUtil.Serialize(new Dictionary<string, object> { { "access_token", "tok-g1-fresh" }, { "refresh_token", "rt-g1-fresh" }, { "email", "g1@x.ai" }, { "team_id", "t1" }, { "last_refresh", "2026-12-01T11:00:00Z" } });
                string gAuth2 = JsonUtil.Serialize(new Dictionary<string, object> { { "access_token", "tok-g2" }, { "refresh_token", "rt-g2" }, { "email", "g2@x.ai" }, { "team_id", "t2" }, { "last_refresh", "2026-12-01T09:00:00Z" } });

                var gr1 = svc.UpsertGrokAccountFromAuthJson(gAuth1, "Cursor #1");
                var gr2 = svc.UpsertGrokAccountFromAuthJson(gAuth2, "Cursor #2");
                Assert(gr1.account.provider == Providers.Grok && !string.IsNullOrEmpty(gr1.account.cursorProfileDir), "Grok profile init");

                ActiveAuth.AtomicWriteFile(grokAuth, gAuth1Fresh);
                var sw = svc.SetActiveAccount(gr2.account.id);
                Assert(sw.backupCreated != null && sw.backupCreated.reason == "initial" && sw.backupCreated.provider == Providers.Grok, "Grok initial backup");
                Assert(sw.syncedPreviousAccountId == gr1.account.id, "Fresher Grok token synced back");
                Assert(vault.GetAuthJson(gr1.account.id).Contains("tok-g1-fresh"), "Grok vault updated");
                Assert(GrokBridge.ParseGrokAuthJson(File.ReadAllText(grokAuth)).Email == "g2@x.ai", "Active ~/.grok swapped");
                Assert(!File.Exists(codexAuth), "Codex auth must remain untouched by Grok switch");

                svc.RestoreBackup(sw.backupCreated.filename, Providers.Grok);
                Assert(GrokBridge.ParseGrokAuthJson(File.ReadAllText(grokAuth)).Email == "g1@x.ai", "Grok backup restored");

                var agRes = svc.UpsertAntigravityAccount(new AntigravityManualInput
                {
                    Label = "My Antigravity",
                    Email = "me@gmail.com",
                    PlanType = "ai_pro",
                    GeminiShortRemaining = 90,
                    GeminiWeeklyRemaining = 85,
                    AiCreditsRemaining = 100
                });
                Assert(!agRes.wasUpdated && agRes.account.provider == Providers.Antigravity, "Antigravity add");

                var finalSt = svc.GetDashboardState();
                Assert(Scoring.FilterByProvider(finalSt.accounts, Providers.Codex).Count == 1, "1 Codex account");
                Assert(Scoring.FilterByProvider(finalSt.accounts, Providers.Grok).Count == 2, "2 Grok accounts");
                Assert(Scoring.FilterByProvider(finalSt.accounts, Providers.Antigravity).Count == 1, "1 Antigravity account");
            }
            finally { NativeDpapiVault.ShredAndRemoveDirectory(tmp); }
        });

        Run("PortableVaultCrypto & CliInstaller: AES-256 export/import across PCs, tamper check & installer specs", delegate
        {
            var sCodex = CliInstaller.GetSpec("codex");
            var sGrok = CliInstaller.GetSpec("grok");
            var sAg = CliInstaller.GetSpec("antigravity");
            var sCursor = CliInstaller.GetSpec("cursor");
            Assert(sCodex != null && sCodex.SupportsOneClickInstall && sCodex.OfficialScriptUrl.StartsWith("https://"), "Codex install spec");
            Assert(sGrok != null && sGrok.SupportsOneClickInstall && sGrok.OfficialScriptUrl.StartsWith("https://"), "Grok install spec");
            Assert(sAg != null && sAg.SupportsOneClickInstall && sAg.OfficialScriptUrl.StartsWith("https://"), "Antigravity install spec");
            Assert(sCursor != null && !sCursor.SupportsOneClickInstall && sCursor.DownloadPageUrl.StartsWith("https://"), "Cursor download spec");

            string tmpSrc = Path.Combine(Path.GetTempPath(), "usage-portable-src-" + Guid.NewGuid().ToString("N"));
            string tmpDst = Path.Combine(Path.GetTempPath(), "usage-portable-dst-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(tmpSrc);
            Directory.CreateDirectory(tmpDst);
            try
            {
                var srcVault = new NativeDpapiVault(Path.Combine(tmpSrc, "vault-native.json"));
                var srcSvc = new AccountService(
                    Path.Combine(tmpSrc, "state.json"), srcVault,
                    Path.Combine(tmpSrc, "bk-c"), Path.Combine(tmpSrc, "c-auth.json"), tmpSrc,
                    Path.Combine(tmpSrc, "g-auth.json"), Path.Combine(tmpSrc, "bk-g"));
                srcSvc.Load();

                string cAuth = MakeAuth("migrate-c@example.com", "acct-mig-1", "2026-12-01T10:00:00Z", "plus");
                string gAuth = JsonUtil.Serialize(new Dictionary<string, object>
                {
                    { "access_token", "secret_grok_migrate_token_xyz" },
                    { "refresh_token", "secret_grok_rt_xyz" },
                    { "email", "migrate-g@example.com" },
                    { "team_id", "team-mig-1" }
                });

                srcSvc.UpsertAccountFromAuthJson(cAuth, "Work Codex", "violet", "Main codex");
                srcSvc.UpsertGrokAccountFromAuthJson(gAuth, "Cursor Seven", "amber", "X sub #7");
                srcSvc.UpsertAntigravityAccount(new AntigravityManualInput
                {
                    Label = "My AG",
                    Email = "migrate-ag@gmail.com",
                    PlanType = "ai_pro",
                    Color = "cyan",
                    GeminiShortRemaining = 77,
                    GeminiWeeklyRemaining = 88
                });

                srcSvc.UpdateSettings(s => s.autoRefreshMins = 15);
                string backupFile = Path.Combine(tmpSrc, "transfer.ucbackup");
                var exp = srcSvc.ExportPortableBackup(backupFile, "MyStrongPass#2026");
                Assert(exp.AccountCount == 3 && exp.TokenCount == 2, "Expected 3 accounts and 2 encrypted tokens");

                string onDisk = File.ReadAllText(backupFile, Encoding.UTF8);
                Assert(!onDisk.Contains("secret_grok_migrate_token_xyz"), "Token plaintext must never leak in .ucbackup");
                Assert(!onDisk.Contains("migrate-c@example.com"), "Email plaintext must never leak in .ucbackup");

                bool wrongFailed = false;
                try { PortableVaultCrypto.DecryptEnvelopeJson(onDisk, "WrongPass#9999"); }
                catch (Exception ex) { wrongFailed = ex.Message.Contains("Incorrect passphrase"); }
                Assert(wrongFailed, "Wrong passphrase must fail MAC verification");

                var envDict = JsonUtil.DeserializeDict(onDisk);
                string origCt = JsonUtil.GetString(envDict, "ciphertextBase64");
                byte[] ctBytes = Convert.FromBase64String(origCt);
                ctBytes[0] ^= 0xFF;
                envDict["ciphertextBase64"] = Convert.ToBase64String(ctBytes);
                bool tamperFailed = false;
                try { PortableVaultCrypto.DecryptEnvelopeJson(JsonUtil.Serialize(envDict), "MyStrongPass#2026"); }
                catch (Exception ex) { tamperFailed = ex.Message.Contains("Incorrect passphrase"); }
                Assert(tamperFailed, "Tampered ciphertext must fail MAC verification");

                var dstVault = new NativeDpapiVault(Path.Combine(tmpDst, "vault-native.json"));
                var dstSvc = new AccountService(
                    Path.Combine(tmpDst, "state.json"), dstVault,
                    Path.Combine(tmpDst, "bk-c"), Path.Combine(tmpDst, "c-auth.json"), tmpDst,
                    Path.Combine(tmpDst, "g-auth.json"), Path.Combine(tmpDst, "bk-g"));
                dstSvc.Load();

                var imp1 = dstSvc.ImportPortableBackup(backupFile, "MyStrongPass#2026");
                Assert(imp1.AddedCount == 3 && imp1.UpdatedCount == 0 && imp1.RestoredTokens == 2, "Initial PC import counts");

                var dstState = dstSvc.GetDashboardState();
                var importedGrok = dstState.accounts.FirstOrDefault(a => a.provider == Providers.Grok);
                var importedCodex = dstState.accounts.FirstOrDefault(a => a.provider == Providers.Codex);
                var importedAg = dstState.accounts.FirstOrDefault(a => a.provider == Providers.Antigravity);
                Assert(importedCodex != null && importedCodex.label == "Work Codex" && importedCodex.color == "violet", "Codex metadata restored");
                Assert(importedGrok != null && importedGrok.label == "Cursor Seven" && importedGrok.color == "amber", "Grok metadata restored");
                Assert(importedGrok.cursorProfileDir.StartsWith(tmpDst, StringComparison.OrdinalIgnoreCase), "Grok profile dir must re-root to new PC dataDir");
                Assert(dstVault.GetAuthJson(importedGrok.id).Contains("secret_grok_migrate_token_xyz"), "Grok token re-encrypted into new DPAPI vault");
                Assert(dstVault.GetAuthJson(importedCodex.id).Contains("acct-mig-1"), "Codex token re-encrypted into new DPAPI vault");
                Assert(importedAg != null && importedAg.label == "My AG" && importedAg.color == "cyan", "Antigravity metadata restored");
                Assert(dstState.settings.autoRefreshMins == 15, "autoRefreshMins setting restored from portable backup");

                var imp2 = dstSvc.ImportPortableBackup(backupFile, "MyStrongPass#2026");
                Assert(imp2.AddedCount == 0 && imp2.UpdatedCount == 3, "Re-import must update cleanly with zero duplicates");
            }
            finally
            {
                NativeDpapiVault.ShredAndRemoveDirectory(tmpSrc);
                NativeDpapiVault.ShredAndRemoveDirectory(tmpDst);
            }
        });

        Run("Hardening: stale reset-due status, one-shot due detector, orphan temp cleanup, warm cache, window bounds & backup token priority", delegate
        {
            var pastWin = new RateLimitWindow { usedPercent = 100, windowDurationMins = 10080, resetsAt = nowSec - 120 };
            var pastSt = Scoring.FormatWindowStatus(pastWin, nowSec * 1000);
            Assert(pastSt != null && pastSt.IsPast && !pastSt.IsFreshReady && pastSt.Label == "Reset due", "Past exhausted window must display Reset due");

            var dueAcc = MakeScoredAcc("due1", "DueAcc", 0, 100, 100, nowSec - 60, nowSec - 60);
            dueAcc.lastSyncedAt = (nowSec - 300) * 1000L;
            var alreadySyncedAcc = MakeScoredAcc("sync1", "AlreadySynced", 1, 100, 100, nowSec - 60, nowSec - 60);
            alreadySyncedAcc.lastSyncedAt = (nowSec - 10) * 1000L;
            var expAcc = MakeScoredAcc("exp1", "Expired", 2, 100, 100, nowSec - 60, nowSec - 60);
            expAcc.status = "auth_expired";
            expAcc.lastSyncedAt = (nowSec - 300) * 1000L;

            var triggered = new HashSet<string>();
            var dueList = Scoring.FindDueExhaustedResets(new List<AccountRecord> { dueAcc, alreadySyncedAcc, expAcc }, nowSec, triggered);
            Assert(dueList.Count == 1 && dueList[0].Item1 == "due1", "Only unsynced exhausted account should trigger due refresh");
            triggered.Add(dueList[0].Item2);
            var dueList2 = Scoring.FindDueExhaustedResets(new List<AccountRecord> { dueAcc }, nowSec, triggered);
            Assert(dueList2.Count == 0, "One-shot key must prevent duplicate refresh for same reset cycle");

            var partnerDue = MakeScoredAcc("p1", "PartnerDue", 0, 10, 10, nowSec + 3600, nowSec + 3600);
            partnerDue.provider = Providers.Antigravity;
            partnerDue.lastSyncedAt = (nowSec - 300) * 1000L;
            partnerDue.snapshot.rateLimits.limitId = "gemini";
            partnerDue.snapshot.rateLimitsByLimitId = new Dictionary<string, RateLimitSnapshot>
            {
                {
                    "partner",
                    new RateLimitSnapshot
                    {
                        limitId = "partner",
                        primary = new RateLimitWindow { usedPercent = 100, windowDurationMins = 300, resetsAt = nowSec - 30 }
                    }
                }
            };
            var partnerHits = Scoring.FindDueExhaustedResets(new List<AccountRecord> { partnerDue }, nowSec, new HashSet<string>());
            Assert(partnerHits.Count == 1 && partnerHits[0].Item1 == "p1", "Exhausted partner window must trigger reset-due refresh");

            var futureExAcc = MakeScoredAcc("fut1", "FutureEx", 0, 100, 100, nowSec + 3600, nowSec + 3600);
            var sortedEx = Scoring.SortAccounts(new List<AccountRecord> { futureExAcc, dueAcc }, "best", nowSec);
            Assert(sortedEx[0].id == "due1", "Reset-due exhausted account must sort ahead of future resets");

            string tmp = Path.Combine(Path.GetTempPath(), "usage-hardening-test-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(tmp);
            try
            {
                string orphan1 = Path.Combine(tmp, "codex-usage-home-deadbeef");
                string orphan2 = Path.Combine(tmp, "grok-usage-login-cafebabe");
                string orphan3 = Path.Combine(tmp, "agysl_1234567890");
                string keepDir = Path.Combine(tmp, "unrelated-user-folder");
                Directory.CreateDirectory(orphan1);
                Directory.CreateDirectory(orphan2);
                Directory.CreateDirectory(orphan3);
                Directory.CreateDirectory(keepDir);
                File.WriteAllText(Path.Combine(orphan1, "auth.json"), "{\"secret\":\"shred\"}", Encoding.UTF8);

                int swept = NativeDpapiVault.CleanupOrphanedTempHomes(tmp);
                Assert(swept == 3, "Expected 3 orphaned temp dirs shredded, got " + swept);
                Assert(!Directory.Exists(orphan1) && !Directory.Exists(orphan2) && !Directory.Exists(orphan3), "Orphan dirs must be gone");
                Assert(Directory.Exists(keepDir), "Unrelated directory must remain untouched");

                var writeTasks = new List<System.Threading.Tasks.Task>();
                for (int i = 0; i < 12; i++)
                {
                    int idx = i;
                    writeTasks.Add(System.Threading.Tasks.Task.Run(delegate
                    {
                        string p = Path.Combine(tmp, "atomic-" + (idx % 3) + ".json");
                        ActiveAuth.AtomicWriteFile(p, "{\"v\":" + idx + "}");
                    }));
                }
                System.Threading.Tasks.Task.WaitAll(writeTasks.ToArray());
                Assert(File.Exists(Path.Combine(tmp, "atomic-0.json")), "Atomic write output missing");

                var vault = new NativeDpapiVault(Path.Combine(tmp, "vault-native.json"));
                string statePath = Path.Combine(tmp, "state.json");
                var svc = new AccountService(statePath, vault, Path.Combine(tmp, "bk-c"), Path.Combine(tmp, "c-auth.json"), tmp, Path.Combine(tmp, "g-auth.json"), Path.Combine(tmp, "bk-g"));
                svc.Load();
                svc.GetDashboardState();
                Assert(svc.IsBinaryCacheWarm, "Binary cache should be warm after GetDashboardState");
                svc.UpdateSettings(s => s.theme = "light");
                Assert(svc.IsBinaryCacheWarm, "Non-path UpdateSettings must keep binary cache warm");
                svc.UpdateSettings(s => s.customClaudePath = Path.Combine(tmp, "fake-claude.exe"));
                Assert(!svc.IsBinaryCacheWarm, "Changing customClaudePath must invalidate binary cache");

                svc.SaveWindowBounds(520, 460, false);
                double? smallW, smallH;
                bool smallMax;
                svc.GetSavedWindowBounds(out smallW, out smallH, out smallMax);
                Assert(smallW.HasValue && Math.Abs(smallW.Value - 520) < 0.1 && !smallMax, "Compact 520px window bounds must persist");

                svc.SaveWindowBounds(1260, 740, true);
                var svcReload = new AccountService(statePath, vault, Path.Combine(tmp, "bk-c"), Path.Combine(tmp, "c-auth.json"), tmp, Path.Combine(tmp, "g-auth.json"), Path.Combine(tmp, "bk-g"));
                double? rw, rh;
                bool rmax;
                svcReload.GetSavedWindowBounds(out rw, out rh, out rmax);
                Assert(rw.HasValue && Math.Abs(rw.Value - 1260) < 0.1 && rh.HasValue && Math.Abs(rh.Value - 740) < 0.1 && rmax, "Window bounds must persist across restarts");

                var ag1 = svc.UpsertAntigravityAccount(new AntigravityManualInput { Label = "AG1", Email = "ag1@g.com", GeminiShortRemaining = 90 });
                var ag2 = svc.UpsertAntigravityAccount(new AntigravityManualInput { Label = "AG2", Email = "ag2@g.com", GeminiShortRemaining = 80 });
                Assert(ag1.account.color != ag2.account.color, "Manual Antigravity add must auto-pick distinct unused color");
                Assert(AccountService.SelectAntigravityRefreshTargetId(
                    new List<AccountRecord> { ag1.account }, "other@g.com") == ag1.account.id,
                    "A single Antigravity account follows the signed-in Google account");
                Assert(AccountService.SelectAntigravityRefreshTargetId(
                    new List<AccountRecord> { ag1.account, ag2.account }, "other@g.com") == null,
                    "Extra Antigravity accounts must not be selected for a different sign-in");

                var liveForAg2 = new LiveAntigravityFetchResult
                {
                    Email = "ag2@g.com",
                    PlanType = "ai_ultra",
                    Snapshot = new AccountUsageSnapshot
                    {
                        fetchedAt = JsonUtil.UnixNowMs(),
                        rateLimits = new RateLimitSnapshot
                        {
                            limitId = "gemini",
                            primary = new RateLimitWindow { usedPercent = 5, windowDurationMins = 300, resetsAt = nowSec + 600 }
                        }
                    }
                };
                string applied = svc.ApplyFetchedAntigravity(liveForAg2, null);
                Assert(applied == null, "Matching Antigravity email must accept the live snapshot");
                var afterMatch = svc.GetDashboardState().accounts;
                var ag1After = afterMatch.First(a => a.id == ag1.account.id);
                var ag2After = afterMatch.First(a => a.id == ag2.account.id);
                Assert(ag2After.planType == "ai_ultra" && ag2After.snapshot.rateLimits.primary.usedPercent == 5, "Matched Antigravity account must receive the live quota");
                Assert(ag1After.email == "ag1@g.com" && ag1After.planType != "ai_ultra", "A different Antigravity account must keep its own email and quota");

                string rejected = svc.ApplyFetchedAntigravity(liveForAg2, ag1.account.id);
                Assert(rejected != null && rejected.Contains("left unchanged"), "Refreshing the other Antigravity account must not overwrite it");
                Assert(svc.GetDashboardState().accounts.First(a => a.id == ag1.account.id).email == "ag1@g.com", "Rejected refresh must leave the saved email in place");

                string noMatch = svc.ApplyFetchedAntigravity(new LiveAntigravityFetchResult
                {
                    Email = "someone-else@g.com",
                    PlanType = "ai_pro",
                    Snapshot = liveForAg2.Snapshot
                }, null);
                Assert(noMatch != null && noMatch.Contains("left unchanged"), "Unmatched signed-in Antigravity account must not be copied onto saved accounts");
                Assert(svc.GetDashboardState().accounts.Count(a => a.provider == Providers.Antigravity) == 2, "Unmatched live sign-in must not create or delete Antigravity accounts");

                string noEmailReq = svc.ApplyFetchedAntigravity(new LiveAntigravityFetchResult
                {
                    Email = null,
                    PlanType = "ai_pro",
                    Snapshot = new AccountUsageSnapshot
                    {
                        fetchedAt = JsonUtil.UnixNowMs(),
                        rateLimits = new RateLimitSnapshot
                        {
                            limitId = "gemini",
                            primary = new RateLimitWindow { usedPercent = 12, windowDurationMins = 300, resetsAt = nowSec + 900 }
                        }
                    }
                }, ag1.account.id);
                Assert(noEmailReq == null, "Explicit Antigravity account refresh must succeed when CLI omits email");
                Assert(svc.GetDashboardState().accounts.First(a => a.id == ag1.account.id).snapshot.rateLimits.primary.usedPercent == 12,
                    "Explicit no-email refresh must update only the selected Antigravity account");

                Assert(svc.GetDashboardState().settings.activeAntigravityAccountId == ag1.account.id,
                    "Refreshing an Antigravity account must set it as the single active Antigravity account");
                svc.SetActiveAccount(ag2.account.id);
                var agAfterSet = svc.GetDashboardState();
                Assert(agAfterSet.settings.activeAntigravityAccountId == ag2.account.id,
                    "SetActiveAccount must switch activeAntigravityAccountId to the selected account");
                Assert(AccountService.ResolveActiveAntigravityAccountId(agAfterSet.accounts, agAfterSet.settings.activeAntigravityAccountId) == ag2.account.id,
                    "ResolveActiveAntigravityAccountId must return only the active Antigravity account");
                string activeNoEmail = svc.ApplyFetchedAntigravity(new LiveAntigravityFetchResult
                {
                    Email = null,
                    PlanType = "ai_ultra",
                    Snapshot = new AccountUsageSnapshot
                    {
                        fetchedAt = JsonUtil.UnixNowMs(),
                        rateLimits = new RateLimitSnapshot
                        {
                            limitId = "gemini",
                            primary = new RateLimitWindow { usedPercent = 31, windowDurationMins = 300, resetsAt = nowSec + 1200 }
                        }
                    }
                }, null);
                Assert(activeNoEmail == null, "Unscoped no-email Antigravity refresh must target the single active Antigravity account");
                Assert(svc.GetDashboardState().accounts.First(a => a.id == ag2.account.id).snapshot.rateLimits.primary.usedPercent == 31,
                    "Active Antigravity account must receive the live update");
                Assert(svc.GetDashboardState().accounts.First(a => a.id == ag1.account.id).snapshot.rateLimits.primary.usedPercent == 12,
                    "Inactive Antigravity account must stay untouched");

                string claudeCredPath = Path.Combine(tmp, "claude-creds.json");
                var claudeSvc = new AccountService(
                    Path.Combine(tmp, "claude-state.json"),
                    new NativeDpapiVault(Path.Combine(tmp, "claude-vault.json")),
                    Path.Combine(tmp, "bk-cc"), Path.Combine(tmp, "cc-auth.json"), tmp,
                    Path.Combine(tmp, "cg-auth.json"), Path.Combine(tmp, "bk-cg"),
                    claudeCredPath);
                string clJson1 = JsonUtil.Serialize(new Dictionary<string, object>
                {
                    { "claudeAiOauth", new Dictionary<string, object>
                        {
                            { "accessToken", "cl-at-1" },
                            { "refreshToken", "cl-rt-1" },
                            { "expiresAt", (nowSec + 3600) * 1000L },
                            { "subscriptionType", "pro" }
                        }
                    }
                });
                string clJson2 = JsonUtil.Serialize(new Dictionary<string, object>
                {
                    { "claudeAiOauth", new Dictionary<string, object>
                        {
                            { "accessToken", "cl-at-2" },
                            { "refreshToken", "cl-rt-2" },
                            { "expiresAt", (nowSec + 7200) * 1000L },
                            { "subscriptionType", "max" }
                        }
                    }
                });
                var cl1 = claudeSvc.UpsertClaudeAccountFromCredentialsJson(clJson1, "Claude One", null, null, null, "one@anthropic.com", "pro");
                var cl2 = claudeSvc.UpsertClaudeAccountFromCredentialsJson(clJson2, "Claude Two", null, null, null, "two@anthropic.com", "max");
                Assert(cl1.account.id != cl2.account.id && !cl2.wasUpdated, "Multiple Claude accounts must coexist independently");
                Assert(claudeSvc.GetDashboardState().accounts.Count(a => a.provider == Providers.Claude) == 2, "Expected 2 separate Claude accounts");
                claudeSvc.SetActiveAccount(cl2.account.id);
                var clStateAfter = claudeSvc.GetDashboardState();
                Assert(clStateAfter.activeClaude != null && clStateAfter.activeClaude.exists && clStateAfter.activeClaude.matchedAccountId == cl2.account.id,
                    "SetActiveAccount must switch ~/.claude/.credentials.json to Claude Two");
                Assert(File.ReadAllText(claudeCredPath).Contains("cl-rt-2"), "Switched Claude credentials file must contain cl-rt-2");

                string oldTok = MakeAuth("tok@example.com", "acct-tok", "2026-12-01T08:00:00Z", "plus");
                string newTok = MakeAuth("tok@example.com", "acct-tok", "2026-12-01T14:00:00Z", "plus");
                var srcVault2 = new NativeDpapiVault(Path.Combine(tmp, "src2-vault.json"));
                var srcSvc2 = new AccountService(Path.Combine(tmp, "src2-state.json"), srcVault2, Path.Combine(tmp, "src2-bk"), Path.Combine(tmp, "src2-c.json"), tmp, Path.Combine(tmp, "src2-g.json"), Path.Combine(tmp, "src2-bkg"));
                srcSvc2.UpsertAccountFromAuthJson(oldTok, "TokAcc");
                string oldBackupFile = Path.Combine(tmp, "old-backup.ucbackup");
                srcSvc2.ExportPortableBackup(oldBackupFile, "Pass#2026!");

                var localRes = svc.UpsertAccountFromAuthJson(newTok, "TokAcc");
                var impOlder = svc.ImportPortableBackup(oldBackupFile, "Pass#2026!");
                Assert(impOlder.RestoredTokens == 0, "Older backup token must not overwrite newer valid local token");
                Assert(vault.GetAuthJson(localRes.account.id).Contains("2026-12-01T14:00:00Z"), "Newer local token must remain intact");

                var srcSvc3 = new AccountService(Path.Combine(tmp, "src3-state.json"), new NativeDpapiVault(Path.Combine(tmp, "src3-vault.json")), Path.Combine(tmp, "src3-bk"), Path.Combine(tmp, "src3-c.json"), tmp, Path.Combine(tmp, "src3-g.json"), Path.Combine(tmp, "src3-bkg"));
                string newestTok = MakeAuth("tok@example.com", "acct-tok", "2026-12-02T09:00:00Z", "plus");
                srcSvc3.UpsertAccountFromAuthJson(newestTok, "TokAcc");
                string newerBackupFile = Path.Combine(tmp, "newer-backup.ucbackup");
                srcSvc3.ExportPortableBackup(newerBackupFile, "Pass#2026!");

                var impNewer = svc.ImportPortableBackup(newerBackupFile, "Pass#2026!");
                Assert(impNewer.RestoredTokens == 1, "Newer backup token must replace older local token");
                Assert(vault.GetAuthJson(localRes.account.id).Contains("2026-12-02T09:00:00Z"), "Vault must contain newer imported token");

                svc.GetDashboardState();
                Assert(!svc.RefreshIfExternalAuthChanged(), "Unchanged auth files must return false");
                string extAuth = MakeAuth("tok@example.com", "acct-tok", "2026-12-02T11:30:00Z", "pro");
                int emitted = 0;
                svc.StateChanged += delegate { emitted++; };
                ActiveAuth.AtomicWriteFile(Path.Combine(tmp, "c-auth.json"), extAuth);
                Assert(svc.RefreshIfExternalAuthChanged(), "External auth.json write must be detected");
                Assert(emitted == 1 && vault.GetAuthJson(localRes.account.id).Contains("2026-12-02T11:30:00Z"), "External auth sync must emit state and update vault");
                Assert(!svc.RefreshIfExternalAuthChanged(), "Subsequent check without changes must return false");
            }
            finally { NativeDpapiVault.ShredAndRemoveDirectory(tmp); }
        });

        Run("InstallerCore: isolated Install, Shortcuts + AppUserModelID, Repair, Safe Uninstall, Purge Uninstall, Deferred Self-Cleanup", delegate
        {
            string runId = Guid.NewGuid().ToString("N");
            string tmp = Path.Combine(Path.GetTempPath(), "usage-installer-test-" + runId);
            string installDir = Path.Combine(tmp, "Programs", "Usage Checker");
            string startMenuDir = Path.Combine(tmp, "StartMenu");
            string desktopDir = Path.Combine(tmp, "Desktop");
            string userDataDir = Path.Combine(tmp, "UserData");
            string fakeSourceSetup = Path.Combine(tmp, "Source", "Usage Checker Setup.exe");
            string regRoot = @"Software\UsageCheckerUnitTest_" + runId;
            string uninstallSubKey = regRoot + @"\Uninstall";
            string runSubKey = regRoot + @"\Run";

            Directory.CreateDirectory(Path.GetDirectoryName(fakeSourceSetup));
            Directory.CreateDirectory(userDataDir);
            string sentinelPath = Path.Combine(userDataDir, "vault-native.json");
            File.WriteAllText(sentinelPath, "{\"keep\":true}", Encoding.UTF8);
            File.WriteAllBytes(fakeSourceSetup, Encoding.UTF8.GetBytes("FAKE-SETUP-BINARY-V1"));

            try
            {
                var opts = new InstallOptions
                {
                    InstallDir = installDir,
                    StartMenuDir = startMenuDir,
                    DesktopDir = desktopDir,
                    UserDataDir = userDataDir,
                    UninstallRegistrySubKey = uninstallSubKey,
                    RunRegistrySubKey = runSubKey,
                    RunValueName = "Usage Checker Test",
                    CreateStartMenuShortcut = true,
                    CreateDesktopShortcut = true,
                    StartWithWindows = true,
                    RemoveUserDataOnUninstall = false,
                    SelfExePath = fakeSourceSetup,
                    PayloadBytesOverride = Encoding.UTF8.GetBytes("FAKE-APP-PAYLOAD-V1"),
                    SkipProcessTermination = true
                };

                var st0 = InstallerCore.DetectInstallState(opts);
                Assert(!st0.IsInstalled, "Should report not installed before install");
                Assert(st0.HasUserData, "Should detect existing user data dir");

                int lastPct = 0;
                string installedExe = InstallerCore.InstallOrRepair(opts, delegate (int pct, string msg)
                {
                    if (pct > lastPct) lastPct = pct;
                });
                Assert(lastPct == 100, "Progress should reach 100%");
                Assert(File.Exists(installedExe), "Quota Desk.exe must be extracted");
                Assert(File.Exists(Path.Combine(installDir, InstallerCore.SetupExeName)), "Setup helper must be copied to installDir");

                string startLnk = Path.Combine(startMenuDir, InstallerCore.ShortcutFileName);
                string deskLnk = Path.Combine(desktopDir, InstallerCore.ShortcutFileName);
                Assert(File.Exists(startLnk) && File.Exists(deskLnk), "Start Menu and Desktop .lnk shortcuts must exist");
                Assert(string.Equals(ShellShortcutHelper.ReadShortcutTargetPath(startLnk), installedExe, StringComparison.OrdinalIgnoreCase), "Start Menu .lnk target must resolve to installed Quota Desk.exe");
                Assert(string.Equals(ShellShortcutHelper.ReadShortcutTargetPath(deskLnk), installedExe, StringComparison.OrdinalIgnoreCase), "Desktop .lnk target must resolve to installed Quota Desk.exe");
                Assert(string.Equals(ShellShortcutHelper.ReadShortcutAppUserModelId(startLnk), InstallerCore.AppUserModelId, StringComparison.Ordinal), "Start Menu .lnk must persist System.AppUserModel.ID");

                using (var uKey = Registry.CurrentUser.OpenSubKey(uninstallSubKey, false))
                {
                    Assert(uKey != null, "Uninstall registry key must exist");
                    Assert(string.Equals(uKey.GetValue("DisplayName") as string, "Quota Desk", StringComparison.Ordinal), "DisplayName must be Quota Desk");
                    Assert(string.Equals(uKey.GetValue("DisplayVersion") as string, InstallerCore.AppVersion, StringComparison.Ordinal), "DisplayVersion mismatch");
                    Assert((uKey.GetValue("ModifyPath") as string ?? "").Contains("--repair"), "ModifyPath must invoke --repair");
                    Assert((uKey.GetValue("UninstallString") as string ?? "").Contains("--uninstall"), "UninstallString must invoke --uninstall");
                    Assert((uKey.GetValue("QuietUninstallString") as string ?? "").Contains("--silent"), "QuietUninstallString must invoke --silent");
                }

                var st1 = InstallerCore.DetectInstallState(opts);
                Assert(st1.IsInstalled && st1.HasStartMenuShortcut && st1.HasDesktopShortcut && st1.HasStartWithWindows, "DetectInstallState must reflect full installation");

                File.WriteAllBytes(installedExe, Encoding.UTF8.GetBytes("CORRUPTED"));
                opts.PayloadBytesOverride = Encoding.UTF8.GetBytes("FAKE-APP-PAYLOAD-V2-REPAIRED");
                opts.CreateDesktopShortcut = false;
                opts.StartWithWindows = false;
                InstallerCore.InstallOrRepair(opts);

                Assert(Encoding.UTF8.GetString(File.ReadAllBytes(installedExe)) == "FAKE-APP-PAYLOAD-V2-REPAIRED", "Repair must restore fresh executable payload");
                Assert(!File.Exists(deskLnk), "Repair with Desktop unchecked must remove Desktop shortcut");
                Assert(File.Exists(startLnk), "Start Menu shortcut must remain intact");
                var st2 = InstallerCore.DetectInstallState(opts);
                Assert(st2.IsInstalled && !st2.HasDesktopShortcut && !st2.HasStartWithWindows, "DetectInstallState must reflect updated repair options");
                Assert(File.Exists(sentinelPath), "Repair must never touch user data vault");

                string unrelatedFile = Path.Combine(installDir, "my-other-notes.txt");
                File.WriteAllText(unrelatedFile, "do not delete", Encoding.UTF8);
                opts.RemoveUserDataOnUninstall = false;
                var un1 = InstallerCore.Uninstall(opts);
                Assert(!un1.RemovedUserData && !un1.NeedsDeferredSelfCleanup, "Safe uninstall from external Setup must not purge data or defer cleanup");
                Assert(!File.Exists(installedExe), "Quota Desk.exe must be deleted");
                Assert(!File.Exists(Path.Combine(installDir, InstallerCore.SetupExeName)), "Copied Setup exe must be deleted");
                Assert(!File.Exists(startLnk), "Start Menu shortcut must be deleted");
                Assert(File.Exists(unrelatedFile), "Unrelated file in installDir must never be deleted during uninstall");
                Assert(File.Exists(sentinelPath), "Safe uninstall must preserve %APPDATA%\\codex-usage");
                Assert(!InstallerCore.DetectInstallState(opts).IsInstalled, "Registry + exe removal must report not installed");

                File.Delete(unrelatedFile);
                opts.CreateDesktopShortcut = true;
                opts.StartWithWindows = true;
                InstallerCore.InstallOrRepair(opts);
                opts.RemoveUserDataOnUninstall = true;
                var un2 = InstallerCore.Uninstall(opts);
                Assert(un2.RemovedUserData, "Purge uninstall must remove userDataDir");
                Assert(!Directory.Exists(userDataDir), "userDataDir must be completely deleted on opt-in purge");
                Assert(!Directory.Exists(installDir), "Empty installDir must be removed cleanly on uninstall");

                InstallerCore.InstallOrRepair(opts);
                opts.SelfExePath = Path.Combine(installDir, InstallerCore.SetupExeName);
                opts.RemoveUserDataOnUninstall = false;
                var un3 = InstallerCore.Uninstall(opts);
                Assert(un3.NeedsDeferredSelfCleanup, "Uninstall running from inside installDir must flag NeedsDeferredSelfCleanup");
                Assert(!File.Exists(installedExe), "Quota Desk.exe must still be removed immediately");
            }
            finally
            {
                try { Registry.CurrentUser.DeleteSubKeyTree(regRoot, false); } catch { }
                NativeDpapiVault.ShredAndRemoveDirectory(tmp);
            }
        });

        Console.WriteLine(string.Format("\nResults: {0} passed, {1} failed", _passed, _failed));
        return _failed == 0 ? 0 : 1;
    }
}
