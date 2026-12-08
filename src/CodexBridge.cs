using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace CodexUsage
{
    public sealed class ResolvedBinary
    {
        public string Command { get; set; }
        public string PrefixArgs { get; set; }
        public string DisplayPath { get; set; }
    }

    public sealed class JsonRpcNotification
    {
        public string Method { get; set; }
        public Dictionary<string, object> Params { get; set; }
    }

    public sealed class LiveAccountFetchResult
    {
        public string Email { get; set; }
        public string PlanType { get; set; }
        public bool RequiresAuth { get; set; }
        public AccountUsageSnapshot Snapshot { get; set; }
    }

    public sealed class StartedCodexLogin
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

    public sealed class LoginCompletionOutcome
    {
        public bool Success { get; set; }
        public string Error { get; set; }
    }

    public static class CodexBridge
    {
        private static string[] GetWindowsVendorExeCandidates(string npmRootDir)
        {
            string triple = "x86_64-pc-windows-msvc";
            string pkg = "codex-win32-x64";
            return new[]
            {
                Path.Combine(npmRootDir, "node_modules", "@openai", "codex", "node_modules", "@openai", pkg, "vendor", triple, "bin", "codex.exe"),
                Path.Combine(npmRootDir, "node_modules", "@openai", "codex", "node_modules", "@openai", pkg, "vendor", triple, "codex", "codex.exe"),
                Path.Combine(npmRootDir, "node_modules", "@openai", pkg, "vendor", triple, "bin", "codex.exe"),
                Path.Combine(npmRootDir, "node_modules", "@openai", pkg, "vendor", triple, "codex", "codex.exe"),
                Path.Combine(npmRootDir, "node_modules", "@openai", "codex", "vendor", triple, "bin", "codex.exe"),
                Path.Combine(npmRootDir, "node_modules", "@openai", "codex", "vendor", triple, "codex", "codex.exe")
            };
        }

        public static ResolvedBinary FindCodexExecutable(string customPath)
        {
            string trimmed = customPath != null ? customPath.Trim() : "";
            if (!string.IsNullOrEmpty(trimmed) && File.Exists(trimmed))
            {
                string lower = trimmed.ToLowerInvariant();
                if (lower.EndsWith(".cmd") || lower.EndsWith(".bat"))
                {
                    string baseDir = Path.GetDirectoryName(trimmed);
                    foreach (var cand in GetWindowsVendorExeCandidates(baseDir))
                    {
                        if (File.Exists(cand))
                            return new ResolvedBinary { Command = cand, PrefixArgs = "", DisplayPath = cand };
                    }
                    return new ResolvedBinary
                    {
                        Command = Environment.GetEnvironmentVariable("ComSpec") ?? "cmd.exe",
                        PrefixArgs = "/d /s /c \"" + trimmed + "\"",
                        DisplayPath = trimmed
                    };
                }
                if (lower.EndsWith(".js"))
                {
                    return new ResolvedBinary
                    {
                        Command = "node.exe",
                        PrefixArgs = "\"" + trimmed + "\"",
                        DisplayPath = trimmed
                    };
                }
                return new ResolvedBinary { Command = trimmed, PrefixArgs = "", DisplayPath = trimmed };
            }

            string appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
            string localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            string userProfile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);

            string[] standaloneCandidates = new[]
            {
                Path.Combine(localAppData, "Programs", "OpenAI", "Codex", "bin", "codex.exe"),
                Path.Combine(userProfile, ".codex", "packages", "standalone", "current", "bin", "codex.exe"),
                Path.Combine(userProfile, ".codex", "packages", "standalone", "current", "codex.exe"),
                Path.Combine(localAppData, "Microsoft", "WinGet", "Links", "codex.exe")
            };
            foreach (var cand in standaloneCandidates)
            {
                if (File.Exists(cand))
                    return new ResolvedBinary { Command = cand, PrefixArgs = "", DisplayPath = cand };
            }

            string[] roots = new[]
            {
                Path.Combine(appData, "npm"),
                Path.Combine(localAppData, "pnpm"),
                Path.Combine(userProfile, ".npm-global")
            };

            foreach (var root in roots)
            {
                foreach (var cand in GetWindowsVendorExeCandidates(root))
                {
                    if (File.Exists(cand))
                        return new ResolvedBinary { Command = cand, PrefixArgs = "", DisplayPath = cand };
                }
            }

            try
            {
                var psi = new ProcessStartInfo("where.exe", "codex")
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
                        string dir = Path.GetDirectoryName(line);
                        if (!string.IsNullOrEmpty(dir))
                        {
                            foreach (var cand in GetWindowsVendorExeCandidates(dir))
                            {
                                if (File.Exists(cand))
                                    return new ResolvedBinary { Command = cand, PrefixArgs = "", DisplayPath = cand };
                            }
                        }
                    }
                }
            }
            catch { }

            return null;
        }

        public static CodexBinaryInfo InspectCodexBinary(string customPath)
        {
            var resolved = FindCodexExecutable(customPath);
            if (resolved == null)
            {
                return new CodexBinaryInfo
                {
                    found = false,
                    error = "Codex CLI was not found. Install @openai/codex or set a custom codex.exe path in Settings."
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
                    proc.WaitForExit(8000);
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
                    error = "Failed to execute Codex binary: " + ex.Message
                };
            }
        }

        public static bool IsAuthExpiredErrorMessage(string msg)
        {
            if (string.IsNullOrEmpty(msg)) return false;
            string lower = msg.ToLowerInvariant();
            return lower.Contains("401") ||
                   lower.Contains("unauthorized") ||
                   lower.Contains("invalid_grant") ||
                   lower.Contains("refresh_token_reused") ||
                   lower.Contains("token expired") ||
                   lower.Contains("not logged in") ||
                   lower.Contains("login required") ||
                   lower.Contains("requires authentication") ||
                   lower.Contains("auth required");
        }

        public static async Task<LiveAccountFetchResult> FetchCodexAccountLiveAsync(
            ResolvedBinary binary,
            string codexHomeDir)
        {
            using (var client = new CodexJsonRpcClient(binary, codexHomeDir))
            {
                await client.StartAsync().ConfigureAwait(false);

                var accParams = new Dictionary<string, object>();
                accParams["refreshToken"] = false;
                var accRes = await client.RequestAsync("account/read", accParams, 20000).ConfigureAwait(false) as Dictionary<string, object>;
                var accountDict = JsonUtil.GetDict(accRes, "account");
                string accType = JsonUtil.GetString(accountDict, "type");

                if (accountDict == null || !string.Equals(accType, "chatgpt", StringComparison.OrdinalIgnoreCase))
                {
                    return new LiveAccountFetchResult
                    {
                        Email = null,
                        PlanType = "unknown",
                        RequiresAuth = true,
                        Snapshot = new AccountUsageSnapshot { fetchedAt = JsonUtil.UnixNowMs() }
                    };
                }

                var rlRaw = await client.RequestAsync("account/rateLimits/read", null, 25000).ConfigureAwait(false);
                string rlJson = JsonUtil.Serialize(rlRaw);
                var rlContainer = JsonUtil.Deserialize<RateLimitsResponseContainer>(rlJson);

                AccountTokenUsage tokenUsage = null;
                try
                {
                    var usageRaw = await client.RequestAsync("account/usage/read", null, 15000).ConfigureAwait(false);
                    if (usageRaw != null)
                    {
                        var parsedUsage = JsonUtil.Deserialize<AccountTokenUsage>(JsonUtil.Serialize(usageRaw));
                        if (parsedUsage != null && parsedUsage.summary != null)
                            tokenUsage = parsedUsage;
                    }
                }
                catch
                {
                    tokenUsage = null;
                }

                string planRaw = (rlContainer != null && rlContainer.rateLimits != null && !string.IsNullOrEmpty(rlContainer.rateLimits.planType))
                    ? rlContainer.rateLimits.planType
                    : JsonUtil.GetString(accountDict, "planType");

                return new LiveAccountFetchResult
                {
                    Email = JsonUtil.GetString(accountDict, "email"),
                    PlanType = ActiveAuth.NormalizePlanType(planRaw),
                    RequiresAuth = false,
                    Snapshot = new AccountUsageSnapshot
                    {
                        fetchedAt = JsonUtil.UnixNowMs(),
                        rateLimits = rlContainer != null ? rlContainer.rateLimits : null,
                        rateLimitsByLimitId = rlContainer != null ? rlContainer.rateLimitsByLimitId : null,
                        rateLimitResetCredits = rlContainer != null ? rlContainer.rateLimitResetCredits : null,
                        tokenUsage = tokenUsage
                    }
                };
            }
        }

        public static async Task<string> ConsumeRateLimitResetCreditAsync(
            ResolvedBinary binary,
            string codexHomeDir,
            string creditId,
            string idempotencyKey)
        {
            using (var client = new CodexJsonRpcClient(binary, codexHomeDir))
            {
                await client.StartAsync().ConfigureAwait(false);
                var reqParams = new Dictionary<string, object>();
                reqParams["idempotencyKey"] = string.IsNullOrEmpty(idempotencyKey) ? Guid.NewGuid().ToString() : idempotencyKey;
                if (!string.IsNullOrEmpty(creditId))
                    reqParams["creditId"] = creditId;

                var res = await client.RequestAsync("account/rateLimitResetCredit/consume", reqParams, 25000).ConfigureAwait(false) as Dictionary<string, object>;
                return JsonUtil.GetString(res, "outcome") ?? "unknown";
            }
        }

        public static async Task<StartedCodexLogin> StartCodexLoginSessionAsync(
            ResolvedBinary binary,
            string codexHomeDir,
            string mode)
        {
            var client = new CodexJsonRpcClient(binary, codexHomeDir);
            try
            {
                await client.StartAsync().ConfigureAwait(false);
            }
            catch
            {
                client.Dispose();
                throw;
            }

            var tcs = new TaskCompletionSource<LoginCompletionOutcome>();
            string activeLoginId = "";

            Action<JsonRpcNotification> handler = delegate (JsonRpcNotification notif)
            {
                if (notif.Method == "account/login/completed" && notif.Params != null)
                {
                    string notifId = JsonUtil.GetString(notif.Params, "loginId");
                    if (!string.IsNullOrEmpty(activeLoginId) && !string.IsNullOrEmpty(notifId) && notifId != activeLoginId)
                        return;
                    bool success = JsonUtil.GetBool(notif.Params, "success");
                    string err = JsonUtil.GetString(notif.Params, "error");
                    tcs.TrySetResult(new LoginCompletionOutcome { Success = success, Error = err });
                }
            };

            Action<string> exitHandler = delegate (string reason)
            {
                tcs.TrySetResult(new LoginCompletionOutcome
                {
                    Success = false,
                    Error = string.IsNullOrEmpty(reason) ? "Codex sign-in process exited unexpectedly." : reason
                });
            };

            client.NotificationReceived += handler;
            client.ProcessExited += exitHandler;

            try
            {
                var startParams = new Dictionary<string, object>();
                startParams["type"] = string.Equals(mode, "chatgptDeviceCode", StringComparison.Ordinal)
                    ? "chatgptDeviceCode"
                    : "chatgpt";

                var response = await client.RequestAsync("account/login/start", startParams, 20000).ConfigureAwait(false) as Dictionary<string, object>;
                string loginId = JsonUtil.GetString(response, "loginId");
                if (string.IsNullOrEmpty(loginId))
                    throw new InvalidOperationException("Codex login did not return a loginId");
                activeLoginId = loginId;

                var timeoutTimer = new Timer(delegate
                {
                    tcs.TrySetResult(new LoginCompletionOutcome
                    {
                        Success = false,
                        Error = "Sign-in timed out after 10 minutes."
                    });
                }, null, TimeSpan.FromMinutes(10), Timeout.InfiniteTimeSpan);

                var ignoredCont = tcs.Task.ContinueWith(delegate { timeoutTimer.Dispose(); });
                GC.KeepAlive(ignoredCont);

                return new StartedCodexLogin
                {
                    LoginId = loginId,
                    Mode = mode,
                    AuthUrl = JsonUtil.GetString(response, "authUrl"),
                    VerificationUrl = JsonUtil.GetString(response, "verificationUrl"),
                    UserCode = JsonUtil.GetString(response, "userCode"),
                    Completion = tcs.Task,
                    CancelAsync = async delegate
                    {
                        client.ProcessExited -= exitHandler;
                        try
                        {
                            var cp = new Dictionary<string, object>();
                            cp["loginId"] = activeLoginId;
                            await client.RequestAsync("account/login/cancel", cp, 4000).ConfigureAwait(false);
                        }
                        catch { }
                        client.NotificationReceived -= handler;
                        tcs.TrySetResult(new LoginCompletionOutcome { Success = false, Error = "Cancelled" });
                        client.Dispose();
                    },
                    Close = delegate
                    {
                        client.ProcessExited -= exitHandler;
                        client.NotificationReceived -= handler;
                        client.Dispose();
                    }
                };
            }
            catch
            {
                client.ProcessExited -= exitHandler;
                client.NotificationReceived -= handler;
                client.Dispose();
                throw;
            }
        }

        private sealed class RateLimitsResponseContainer
        {
            public RateLimitSnapshot rateLimits { get; set; }
            public Dictionary<string, RateLimitSnapshot> rateLimitsByLimitId { get; set; }
            public RateLimitResetCreditsSummary rateLimitResetCredits { get; set; }
        }
    }

    public sealed class CodexJsonRpcClient : IDisposable
    {
        private readonly ResolvedBinary _binary;
        private readonly string _codexHomeDir;
        private Process _proc;
        private StreamWriter _stdinWriter;
        private int _nextId = 1;
        private readonly ConcurrentDictionary<int, TaskCompletionSource<object>> _pending =
            new ConcurrentDictionary<int, TaskCompletionSource<object>>();
        private readonly object _writeLock = new object();
        private readonly StringBuilder _stderrTail = new StringBuilder();
        private volatile bool _closed;

        public event Action<JsonRpcNotification> NotificationReceived;
        public event Action<string> ProcessExited;

        public CodexJsonRpcClient(ResolvedBinary binary, string codexHomeDir)
        {
            _binary = binary;
            _codexHomeDir = codexHomeDir;
        }

        public static string BuildAppServerArgs(string prefixArgs, bool legacyStdioFlag = false)
        {
            string appCmd = legacyStdioFlag ? "app-server --stdio" : "app-server";
            return string.IsNullOrEmpty(prefixArgs) ? appCmd : (prefixArgs + " " + appCmd);
        }

        public async Task StartAsync()
        {
            try
            {
                await StartCoreAsync(false).ConfigureAwait(false);
                return;
            }
            catch (Exception ex)
            {
                if (!ShouldRetryWithLegacyStdioFlag(ex))
                    throw;
            }
            ResetProcessForRetry();
            await StartCoreAsync(true).ConfigureAwait(false);
        }

        private static bool ShouldRetryWithLegacyStdioFlag(Exception ex)
        {
            if (ex == null || string.IsNullOrEmpty(ex.Message)) return false;
            string low = ex.Message.ToLowerInvariant();
            if (low.Contains("unexpected argument '--stdio'")) return false;
            return low.Contains("--stdio") || low.Contains("subcommand") || low.Contains("required argument");
        }

        private void ResetProcessForRetry()
        {
            _closed = false;
            lock (_stderrTail) { _stderrTail.Clear(); }
            FailAllPending(new ObjectDisposedException("CodexJsonRpcClient"));
            var writer = _stdinWriter;
            _stdinWriter = null;
            if (writer != null) { try { writer.Close(); } catch { } }
            var proc = _proc;
            _proc = null;
            if (proc != null)
            {
                try { if (!proc.HasExited) proc.Kill(); } catch { }
                try { proc.Dispose(); } catch { }
            }
        }

        private async Task StartCoreAsync(bool legacyStdioFlag)
        {
            string args = BuildAppServerArgs(_binary.PrefixArgs, legacyStdioFlag);

            var psi = new ProcessStartInfo(_binary.Command, args)
            {
                UseShellExecute = false,
                RedirectStandardInput = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true,
                StandardOutputEncoding = Encoding.UTF8,
                StandardErrorEncoding = Encoding.UTF8
            };
            psi.EnvironmentVariables["CODEX_HOME"] = _codexHomeDir;
            if (psi.EnvironmentVariables.ContainsKey("OPENAI_API_KEY"))
                psi.EnvironmentVariables.Remove("OPENAI_API_KEY");

            _proc = new Process();
            _proc.StartInfo = psi;
            _proc.EnableRaisingEvents = true;
            _proc.OutputDataReceived += delegate (object sender, DataReceivedEventArgs e)
            {
                if (!string.IsNullOrWhiteSpace(e.Data))
                    HandleLine(e.Data);
            };
            _proc.ErrorDataReceived += delegate (object sender, DataReceivedEventArgs e)
            {
                if (!string.IsNullOrEmpty(e.Data))
                {
                    lock (_stderrTail)
                    {
                        _stderrTail.AppendLine(e.Data);
                        if (_stderrTail.Length > 4000)
                            _stderrTail.Remove(0, _stderrTail.Length - 4000);
                    }
                }
            };
            _proc.Exited += delegate
            {
                bool wasIntentional = _closed;
                _closed = true;
                string tail;
                lock (_stderrTail) { tail = _stderrTail.ToString().Trim(); }
                string msg = "Codex app-server exited unexpectedly" + (string.IsNullOrEmpty(tail) ? "" : (": " + tail));
                FailAllPending(new InvalidOperationException(msg));
                if (!wasIntentional)
                {
                    var exitEv = ProcessExited;
                    if (exitEv != null)
                    {
                        try { exitEv(msg); } catch { }
                    }
                }
            };

            try { Console.InputEncoding = new UTF8Encoding(false); } catch { }

            if (!_proc.Start())
                throw new InvalidOperationException("Failed to start Codex app-server process.");

            _stdinWriter = new StreamWriter(_proc.StandardInput.BaseStream, new UTF8Encoding(false))
            {
                NewLine = "\n",
                AutoFlush = true
            };
            _proc.BeginOutputReadLine();
            _proc.BeginErrorReadLine();

            var initParams = new Dictionary<string, object>();
            var clientInfo = new Dictionary<string, object>();
            clientInfo["name"] = "codex-usage-native";
            clientInfo["version"] = "1.0.0";
            var caps = new Dictionary<string, object>();
            caps["experimentalApi"] = true;
            initParams["clientInfo"] = clientInfo;
            initParams["capabilities"] = caps;

            await RequestAsync("initialize", initParams, 15000).ConfigureAwait(false);
            Notify("initialized", null);
        }

        public void HandleLine(string line)
        {
            Dictionary<string, object> msg;
            try
            {
                msg = JsonUtil.DeserializeDict(line);
                if (msg == null) return;
            }
            catch
            {
                return;
            }

            int? id = JsonUtil.GetNullableInt(msg, "id");
            if (id.HasValue)
            {
                TaskCompletionSource<object> tcs;
                if (_pending.TryRemove(id.Value, out tcs))
                {
                    var errObj = JsonUtil.GetDict(msg, "error");
                    if (errObj != null)
                    {
                        string errMsg = JsonUtil.GetString(errObj, "message") ?? "JSON-RPC error";
                        tcs.TrySetException(new InvalidOperationException(errMsg));
                    }
                    else
                    {
                        object result = null;
                        msg.TryGetValue("result", out result);
                        tcs.TrySetResult(result);
                    }
                    return;
                }
            }

            string method = JsonUtil.GetString(msg, "method");
            if (!string.IsNullOrEmpty(method))
            {
                var ev = NotificationReceived;
                if (ev != null)
                {
                    try
                    {
                        ev(new JsonRpcNotification
                        {
                            Method = method,
                            Params = JsonUtil.GetDict(msg, "params")
                        });
                    }
                    catch { }
                }
            }
        }

        public async Task<object> RequestAsync(string method, object paramObj, int timeoutMs)
        {
            if (_proc == null || _closed)
                throw new InvalidOperationException("Codex app-server is not running.");

            int id = Interlocked.Increment(ref _nextId);
            var payload = new Dictionary<string, object>();
            payload["id"] = id;
            payload["method"] = method;
            if (paramObj != null) payload["params"] = paramObj;

            var tcs = new TaskCompletionSource<object>();
            _pending[id] = tcs;

            try
            {
                string json = JsonUtil.Serialize(payload);
                lock (_writeLock)
                {
                    _stdinWriter.WriteLine(json);
                    _stdinWriter.Flush();
                }
            }
            catch (Exception ex)
            {
                TaskCompletionSource<object> removed;
                _pending.TryRemove(id, out removed);
                throw new InvalidOperationException("Failed to write JSON-RPC request: " + ex.Message, ex);
            }

            using (var timeoutCts = new CancellationTokenSource())
            {
                var timeoutTask = Task.Delay(timeoutMs, timeoutCts.Token);
                var winner = await Task.WhenAny(tcs.Task, timeoutTask).ConfigureAwait(false);
                if (winner == timeoutTask)
                {
                    TaskCompletionSource<object> removed;
                    _pending.TryRemove(id, out removed);
                    throw new TimeoutException(string.Format("Codex request '{0}' timed out after {1}ms", method, timeoutMs));
                }
                timeoutCts.Cancel();
            }
            return await tcs.Task.ConfigureAwait(false);
        }

        public void Notify(string method, object paramObj)
        {
            if (_proc == null || _closed) return;
            var payload = new Dictionary<string, object>();
            payload["method"] = method;
            if (paramObj != null) payload["params"] = paramObj;
            try
            {
                string json = JsonUtil.Serialize(payload);
                lock (_writeLock)
                {
                    _stdinWriter.WriteLine(json);
                    _stdinWriter.Flush();
                }
            }
            catch { }
        }

        private void FailAllPending(Exception ex)
        {
            foreach (var key in _pending.Keys)
            {
                TaskCompletionSource<object> tcs;
                if (_pending.TryRemove(key, out tcs))
                    tcs.TrySetException(ex);
            }
        }

        public void Dispose()
        {
            if (_closed && _proc == null) return;
            _closed = true;
            FailAllPending(new ObjectDisposedException("CodexJsonRpcClient"));

            var writer = _stdinWriter;
            _stdinWriter = null;
            if (writer != null)
            {
                try { writer.Close(); } catch { }
            }
            var proc = _proc;
            _proc = null;
            if (proc != null)
            {
                try { proc.StandardInput.Close(); } catch { }
                try
                {
                    if (!proc.WaitForExit(350))
                    {
                        proc.Kill();
                        proc.WaitForExit(500);
                    }
                }
                catch { }
                try { proc.Dispose(); } catch { }
            }
        }
    }
}
