using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Threading.Tasks;

namespace CodexUsage
{
    public static class AppUpdater
    {
        private static readonly HttpClient Http = CreateClient();

        private static HttpClient CreateClient()
        {
            try { ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12; } catch { }
            var client = new HttpClient();
            client.Timeout = TimeSpan.FromMinutes(5);
            client.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent", "UsageChecker");
            client.DefaultRequestHeaders.TryAddWithoutValidation("Accept", "application/vnd.github+json");
            return client;
        }

        public static bool TryParseReleaseVersion(string tag, out Version version)
        {
            version = null;
            if (string.IsNullOrWhiteSpace(tag)) return false;
            string text = tag.Trim();
            if (text.StartsWith("v", StringComparison.OrdinalIgnoreCase))
                text = text.Substring(1);
            int cut = text.IndexOfAny(new[] { '-', '+' });
            if (cut > 0) text = text.Substring(0, cut);
            return Version.TryParse(text, out version);
        }

        public static bool IsNewerRelease(string current, string tag)
        {
            Version currentVersion;
            Version nextVersion;
            if (!TryParseReleaseVersion(current, out currentVersion)) return false;
            if (!TryParseReleaseVersion(tag, out nextVersion)) return false;
            return nextVersion > currentVersion;
        }

        public static string ReadTagName(string releaseJson)
        {
            var root = JsonUtil.DeserializeDict(releaseJson);
            return root == null ? null : JsonUtil.GetString(root, "tag_name");
        }

        public static string PickSetupAssetUrl(string releaseJson)
        {
            var root = JsonUtil.DeserializeDict(releaseJson);
            if (root == null) return null;
            object assetsObj;
            if (!root.TryGetValue("assets", out assetsObj) || assetsObj == null) return null;
            var list = assetsObj as IEnumerable;
            if (list == null || assetsObj is string) return null;

            string fallback = null;
            foreach (var item in list)
            {
                var asset = item as Dictionary<string, object>;
                if (asset == null) continue;
                string name = JsonUtil.GetString(asset, "name") ?? "";
                string url = JsonUtil.GetString(asset, "browser_download_url");
                if (string.IsNullOrEmpty(url)) continue;
                if (!name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) continue;
                if (name.IndexOf("setup", StringComparison.OrdinalIgnoreCase) >= 0)
                    return url;
                if (fallback == null) fallback = url;
            }
            return fallback;
        }

        public static async Task<string> CheckAndDownloadAsync(Action onDownloadStarting)
        {
            string api = "https://api.github.com/repos/" + AppRelease.GitHubOwner + "/" + AppRelease.GitHubRepo + "/releases/latest";
            string json;
            try
            {
                json = await Http.GetStringAsync(api).ConfigureAwait(false);
            }
            catch
            {
                return null;
            }

            string tag = ReadTagName(json);
            if (!IsNewerRelease(AppRelease.Version, tag)) return null;
            string url = PickSetupAssetUrl(json);
            if (string.IsNullOrEmpty(url)) return null;

            string dir = UpdateDirectory();
            Directory.CreateDirectory(dir);
            string dest = Path.Combine(dir, "UsageCheckerSetup.exe");
            string marker = Path.Combine(dir, "UsageCheckerSetup.tag");
            if (IsReadyFile(dest, marker, tag)) return dest;

            if (onDownloadStarting != null) onDownloadStarting();
            string temp = dest + ".download";
            try
            {
                using (var response = await Http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead).ConfigureAwait(false))
                {
                    if (!response.IsSuccessStatusCode) return null;
                    using (var input = await response.Content.ReadAsStreamAsync().ConfigureAwait(false))
                    using (var output = new FileStream(temp, FileMode.Create, FileAccess.Write, FileShare.None))
                    {
                        await input.CopyToAsync(output).ConfigureAwait(false);
                    }
                }
                if (File.Exists(dest)) File.Delete(dest);
                File.Move(temp, dest);
                File.WriteAllText(marker, tag.Trim(), Encoding.UTF8);
            }
            catch
            {
                try { if (File.Exists(temp)) File.Delete(temp); } catch { }
                return null;
            }

            return IsReadyFile(dest, marker, tag) ? dest : null;
        }

        public static void StartInstaller(string setupPath)
        {
            if (string.IsNullOrWhiteSpace(setupPath) || !File.Exists(setupPath))
                throw new FileNotFoundException("The downloaded update could not be found.");
            Process.Start(new ProcessStartInfo(setupPath, "--repair --silent")
            {
                UseShellExecute = true
            });
        }

        private static string UpdateDirectory()
        {
            return Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "UsageChecker",
                "updates");
        }

        private static bool IsReadyFile(string dest, string marker, string tag)
        {
            if (!File.Exists(dest) || !File.Exists(marker)) return false;
            if (new FileInfo(dest).Length < 100000) return false;
            string saved = File.ReadAllText(marker, Encoding.UTF8).Trim();
            return string.Equals(saved, tag.Trim(), StringComparison.OrdinalIgnoreCase);
        }
    }
}
