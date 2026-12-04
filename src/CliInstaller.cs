using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace CodexUsage
{
    public sealed class CliInstallSpec
    {
        public string ToolId { get; set; }
        public string DisplayName { get; set; }
        public string OfficialScriptUrl { get; set; }
        public string PowerShellCommand { get; set; }
        public string DownloadPageUrl { get; set; }
        public bool SupportsOneClickInstall { get; set; }
    }

    public sealed class CliInstallResult
    {
        public bool Success { get; set; }
        public CodexBinaryInfo BinaryInfo { get; set; }
        public string LastOutput { get; set; }
        public string Error { get; set; }
    }

    public static class CliInstaller
    {
        public const string CodexInstallUrl = "https://chatgpt.com/codex/install.ps1";
        public const string GrokInstallUrl = "https://x.ai/cli/install.ps1";
        public const string AntigravityInstallUrl = "https://antigravity.google/cli/install.ps1";
        public const string CursorDownloadUrl = "https://cursor.com/download";

        private static readonly Regex AnsiEscapeRegex = new Regex(@"\x1B\[[0-?]*[ -/]*[@-~]", RegexOptions.Compiled);

        public static CliInstallSpec GetSpec(string toolId)
        {
            string key = (toolId ?? "").Trim().ToLowerInvariant();
            switch (key)
            {
                case "codex":
                    return new CliInstallSpec
                    {
                        ToolId = "codex",
                        DisplayName = "Codex CLI",
                        OfficialScriptUrl = CodexInstallUrl,
                        PowerShellCommand = "irm " + CodexInstallUrl + " | iex",
                        SupportsOneClickInstall = true
                    };
                case "grok":
                    return new CliInstallSpec
                    {
                        ToolId = "grok",
                        DisplayName = "Grok CLI",
                        OfficialScriptUrl = GrokInstallUrl,
                        PowerShellCommand = "irm " + GrokInstallUrl + " | iex",
                        SupportsOneClickInstall = true
                    };
                case "antigravity":
                    return new CliInstallSpec
                    {
                        ToolId = "antigravity",
                        DisplayName = "Antigravity CLI",
                        OfficialScriptUrl = AntigravityInstallUrl,
                        PowerShellCommand = "irm " + AntigravityInstallUrl + " | iex",
                        SupportsOneClickInstall = true
                    };
                case "cursor":
                    return new CliInstallSpec
                    {
                        ToolId = "cursor",
                        DisplayName = "Cursor Editor",
                        DownloadPageUrl = CursorDownloadUrl,
                        SupportsOneClickInstall = false
                    };
                case "claude":
                    return new CliInstallSpec
                    {
                        ToolId = "claude",
                        DisplayName = "Claude Code",
                        DownloadPageUrl = ClaudeBridge.DownloadUrl,
                        SupportsOneClickInstall = false
                    };
                default:
                    return null;
            }
        }

        public static CodexBinaryInfo InspectTool(string toolId, string customPath = "")
        {
            string key = (toolId ?? "").Trim().ToLowerInvariant();
            switch (key)
            {
                case "codex": return CodexBridge.InspectCodexBinary(customPath);
                case "grok": return GrokBridge.InspectGrokBinary(customPath);
                case "antigravity": return AntigravityBridge.InspectAntigravityBinary(customPath);
                case "cursor": return GrokBridge.InspectCursorBinary(customPath);
                case "claude": return ClaudeBridge.InspectClaudeBinary(customPath);
                default: return new CodexBinaryInfo { found = false, error = "Unknown tool: " + toolId };
            }
        }

        public static Task<CliInstallResult> InstallAsync(
            string toolId,
            Action<string> onProgress = null,
            int timeoutMs = 180000)
        {
            return Task.Run(delegate
            {
                var spec = GetSpec(toolId);
                if (spec == null || !spec.SupportsOneClickInstall || string.IsNullOrEmpty(spec.OfficialScriptUrl))
                {
                    return new CliInstallResult
                    {
                        Success = false,
                        Error = "One-click CLI install is not available for this tool."
                    };
                }

                NotifyProgress(onProgress, "Downloading official " + spec.DisplayName + " installer…");

                string psScript =
                    "$ErrorActionPreference = 'Stop'; " +
                    "$ProgressPreference = 'SilentlyContinue'; " +
                    "[Net.ServicePointManager]::SecurityProtocol = [Net.SecurityProtocolType]::Tls12; " +
                    "irm '" + spec.OfficialScriptUrl + "' | iex";

                var outputLines = new List<string>();
                object linesLock = new object();

                var psi = new ProcessStartInfo("powershell.exe")
                {
                    Arguments = "-NoProfile -ExecutionPolicy Bypass -Command \"" + psScript.Replace("\"", "\\\"") + "\"",
                    UseShellExecute = false,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    CreateNoWindow = true,
                    StandardOutputEncoding = Encoding.UTF8,
                    StandardErrorEncoding = Encoding.UTF8
                };

                int exitCode = -1;
                try
                {
                    using (var proc = new Process())
                    {
                        proc.StartInfo = psi;
                        proc.OutputDataReceived += delegate (object s, DataReceivedEventArgs e)
                        {
                            if (string.IsNullOrWhiteSpace(e.Data)) return;
                            string clean = StripAnsi(e.Data).Trim();
                            if (clean.Length == 0) return;
                            lock (linesLock)
                            {
                                if (outputLines.Count >= 40) outputLines.RemoveAt(0);
                                outputLines.Add(clean);
                            }
                            NotifyProgress(onProgress, clean);
                        };
                        proc.ErrorDataReceived += delegate (object s, DataReceivedEventArgs e)
                        {
                            if (string.IsNullOrWhiteSpace(e.Data)) return;
                            string clean = StripAnsi(e.Data).Trim();
                            if (clean.Length == 0) return;
                            lock (linesLock)
                            {
                                if (outputLines.Count >= 40) outputLines.RemoveAt(0);
                                outputLines.Add(clean);
                            }
                        };

                        proc.Start();
                        proc.BeginOutputReadLine();
                        proc.BeginErrorReadLine();

                        bool finished = proc.WaitForExit(timeoutMs);
                        if (!finished)
                        {
                            try { proc.Kill(); } catch { }
                            return new CliInstallResult
                            {
                                Success = false,
                                Error = spec.DisplayName + " installer timed out after " + (timeoutMs / 1000) + "s."
                            };
                        }
                        proc.WaitForExit();
                        exitCode = proc.ExitCode;
                    }
                }
                catch (Exception ex)
                {
                    return new CliInstallResult
                    {
                        Success = false,
                        Error = "Could not launch PowerShell installer: " + ex.Message
                    };
                }

                RefreshProcessPathFromUserEnvironment();

                var detected = InspectTool(spec.ToolId, "");
                string lastLine = "";
                lock (linesLock)
                {
                    if (outputLines.Count > 0) lastLine = outputLines[outputLines.Count - 1];
                }

                if (detected != null && detected.found)
                {
                    return new CliInstallResult
                    {
                        Success = true,
                        BinaryInfo = detected,
                        LastOutput = lastLine
                    };
                }

                string errDetail = exitCode != 0
                    ? ("Installer exited with code " + exitCode + (!string.IsNullOrEmpty(lastLine) ? (": " + lastLine) : "."))
                    : ("Installer finished, but " + spec.DisplayName + " was not detected yet. Try clicking Choose… or restarting the app.");

                return new CliInstallResult
                {
                    Success = false,
                    BinaryInfo = detected,
                    LastOutput = lastLine,
                    Error = errDetail
                };
            });
        }

        private static void RefreshProcessPathFromUserEnvironment()
        {
            try
            {
                string userPath = Environment.GetEnvironmentVariable("Path", EnvironmentVariableTarget.User) ?? "";
                string procPath = Environment.GetEnvironmentVariable("Path", EnvironmentVariableTarget.Process) ?? "";
                if (string.IsNullOrWhiteSpace(userPath)) return;

                var existing = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (var p in procPath.Split(new[] { ';' }, StringSplitOptions.RemoveEmptyEntries))
                    existing.Add(p.Trim());

                var additions = new List<string>();
                foreach (var p in userPath.Split(new[] { ';' }, StringSplitOptions.RemoveEmptyEntries))
                {
                    string trimmed = p.Trim();
                    if (trimmed.Length > 0 && !existing.Contains(trimmed))
                    {
                        existing.Add(trimmed);
                        additions.Add(trimmed);
                    }
                }
                if (additions.Count > 0)
                {
                    string merged = string.Join(";", additions) + (procPath.Length > 0 ? (";" + procPath) : "");
                    Environment.SetEnvironmentVariable("Path", merged, EnvironmentVariableTarget.Process);
                }
            }
            catch { }
        }

        private static string StripAnsi(string s)
        {
            return string.IsNullOrEmpty(s) ? "" : AnsiEscapeRegex.Replace(s, "");
        }

        private static void NotifyProgress(Action<string> onProgress, string text)
        {
            if (onProgress == null || string.IsNullOrWhiteSpace(text)) return;
            try { onProgress(text); } catch { }
        }
    }
}
