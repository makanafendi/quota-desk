using System;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace CodexUsage
{
    public sealed class NativeVaultEntry
    {
        public string cipherBase64 { get; set; }
        public long updatedAt { get; set; }
    }

    public sealed class NativeVaultFile
    {
        public int version { get; set; }
        public string provider { get; set; }
        public Dictionary<string, NativeVaultEntry> entries { get; set; }

        public NativeVaultFile()
        {
            version = 1;
            provider = "windows-dpapi";
            entries = new Dictionary<string, NativeVaultEntry>();
        }
    }

    public sealed class EphemeralHomeResult<T>
    {
        public T Result { get; set; }
        public string AuthJsonAfter { get; set; }
        public bool AuthJsonChanged { get; set; }
    }

    public sealed class NativeDpapiVault
    {
        private static readonly byte[] Entropy = Encoding.UTF8.GetBytes("codex-usage-native-dpapi-v1");
        private readonly string _vaultPath;
        private readonly object _syncLock = new object();

        public NativeDpapiVault(string vaultPath)
        {
            _vaultPath = vaultPath;
        }

        public string VaultPath { get { return _vaultPath; } }

        public bool IsAvailable()
        {
            try
            {
                byte[] sample = Encoding.UTF8.GetBytes("dpapi-probe");
                byte[] enc = ProtectedData.Protect(sample, Entropy, DataProtectionScope.CurrentUser);
                byte[] dec = ProtectedData.Unprotect(enc, Entropy, DataProtectionScope.CurrentUser);
                return Encoding.UTF8.GetString(dec) == "dpapi-probe";
            }
            catch
            {
                return false;
            }
        }

        public static string EncryptStringToBase64(string plainText)
        {
            byte[] plainBytes = Encoding.UTF8.GetBytes(plainText);
            byte[] cipherBytes = ProtectedData.Protect(plainBytes, Entropy, DataProtectionScope.CurrentUser);
            return Convert.ToBase64String(cipherBytes);
        }

        public static string DecryptBase64ToString(string cipherBase64)
        {
            byte[] cipherBytes = Convert.FromBase64String(cipherBase64);
            byte[] plainBytes = ProtectedData.Unprotect(cipherBytes, Entropy, DataProtectionScope.CurrentUser);
            return Encoding.UTF8.GetString(plainBytes);
        }

        private NativeVaultFile ReadVaultFileLocked()
        {
            if (!File.Exists(_vaultPath)) return new NativeVaultFile();
            string raw = File.ReadAllText(_vaultPath, Encoding.UTF8);
            var parsed = JsonUtil.Deserialize<NativeVaultFile>(raw);
            if (parsed == null || parsed.entries == null) return new NativeVaultFile();
            return parsed;
        }

        private void WriteVaultFileLocked(NativeVaultFile file)
        {
            ActiveAuth.AtomicWriteFile(_vaultPath, JsonUtil.Serialize(file));
        }

        public void SetAuthJson(string accountId, string authJsonText)
        {
            if (!IsAvailable())
                throw new InvalidOperationException("Windows DPAPI encryption is not available.");
            string cipher = EncryptStringToBase64(authJsonText);
            lock (_syncLock)
            {
                var file = ReadVaultFileLocked();
                file.entries[accountId] = new NativeVaultEntry
                {
                    cipherBase64 = cipher,
                    updatedAt = JsonUtil.UnixNowMs()
                };
                WriteVaultFileLocked(file);
            }
        }

        public string GetAuthJson(string accountId)
        {
            NativeVaultEntry entry = null;
            lock (_syncLock)
            {
                var file = ReadVaultFileLocked();
                file.entries.TryGetValue(accountId, out entry);
            }
            if (entry == null || string.IsNullOrEmpty(entry.cipherBase64)) return null;
            return DecryptBase64ToString(entry.cipherBase64);
        }

        public bool HasAuthJson(string accountId)
        {
            lock (_syncLock)
            {
                var file = ReadVaultFileLocked();
                return file.entries.ContainsKey(accountId);
            }
        }

        public void DeleteAuthJson(string accountId)
        {
            lock (_syncLock)
            {
                var file = ReadVaultFileLocked();
                if (file.entries.Remove(accountId))
                {
                    WriteVaultFileLocked(file);
                }
            }
        }

        public static void ShredAndRemoveDirectory(string dirPath)
        {
            if (string.IsNullOrEmpty(dirPath) || !Directory.Exists(dirPath)) return;
            string authPath = Path.Combine(dirPath, "auth.json");
            try
            {
                if (File.Exists(authPath))
                {
                    var fi = new FileInfo(authPath);
                    if (fi.Length > 0)
                    {
                        File.WriteAllBytes(authPath, new byte[fi.Length]);
                    }
                    File.Delete(authPath);
                }
            }
            catch { }

            for (int attempt = 0; attempt < 6; attempt++)
            {
                try
                {
                    if (Directory.Exists(dirPath))
                        Directory.Delete(dirPath, true);
                    return;
                }
                catch
                {
                    Thread.Sleep(100 * (attempt + 1));
                }
            }
        }

        private static readonly string[] OrphanTempPrefixes = new[]
        {
            "codex-usage-home-",
            "codex-usage-login-",
            "grok-usage-home-",
            "grok-usage-login-",
            "agysl_"
        };

        public static int CleanupOrphanedTempHomes(string tempBaseDir = null)
        {
            string root = string.IsNullOrEmpty(tempBaseDir) ? Path.GetTempPath() : tempBaseDir;
            if (string.IsNullOrEmpty(root) || !Directory.Exists(root)) return 0;

            int cleaned = 0;
            foreach (var prefix in OrphanTempPrefixes)
            {
                string[] dirs;
                try { dirs = Directory.GetDirectories(root, prefix + "*"); }
                catch { continue; }

                foreach (var dir in dirs)
                {
                    try
                    {
                        ShredAndRemoveDirectory(dir);
                        if (!Directory.Exists(dir)) cleaned++;
                    }
                    catch { }
                }
            }
            return cleaned;
        }

        public static async Task<EphemeralHomeResult<T>> WithEphemeralCodexHomeAsync<T>(
            string initialAuthJson,
            Func<string, Task<T>> action,
            string tempBaseDir = null)
        {
            string root = string.IsNullOrEmpty(tempBaseDir) ? Path.GetTempPath() : tempBaseDir;
            string codexHomeDir = Path.Combine(root, "codex-usage-home-" + Guid.NewGuid().ToString("N"));
            string authPath = Path.Combine(codexHomeDir, "auth.json");

            Directory.CreateDirectory(codexHomeDir);
            File.WriteAllText(Path.Combine(codexHomeDir, "config.toml"), "# ephemeral isolated home\n", new UTF8Encoding(false));

            if (initialAuthJson != null)
            {
                File.WriteAllText(authPath, initialAuthJson, new UTF8Encoding(false));
            }

            try
            {
                T res = await action(codexHomeDir).ConfigureAwait(false);
                string authAfter = null;
                try
                {
                    if (File.Exists(authPath))
                        authAfter = File.ReadAllText(authPath, Encoding.UTF8);
                }
                catch { }

                bool changed = authAfter != null && !string.Equals(authAfter, initialAuthJson, StringComparison.Ordinal);
                return new EphemeralHomeResult<T>
                {
                    Result = res,
                    AuthJsonAfter = authAfter,
                    AuthJsonChanged = changed
                };
            }
            finally
            {
                ShredAndRemoveDirectory(codexHomeDir);
            }
        }

        public static async Task<EphemeralHomeResult<T>> WithEphemeralGrokHomeAsync<T>(
            string initialAuthJson,
            Func<string, Task<T>> action,
            string tempBaseDir = null)
        {
            string root = string.IsNullOrEmpty(tempBaseDir) ? Path.GetTempPath() : tempBaseDir;
            string grokHomeDir = Path.Combine(root, "grok-usage-home-" + Guid.NewGuid().ToString("N"));
            string authPath = Path.Combine(grokHomeDir, "auth.json");

            Directory.CreateDirectory(grokHomeDir);
            if (initialAuthJson != null)
            {
                File.WriteAllText(authPath, initialAuthJson, new UTF8Encoding(false));
            }

            try
            {
                T res = await action(grokHomeDir).ConfigureAwait(false);
                string authAfter = null;
                try
                {
                    if (File.Exists(authPath))
                        authAfter = File.ReadAllText(authPath, Encoding.UTF8);
                }
                catch { }

                bool changed = authAfter != null && !string.Equals(authAfter, initialAuthJson, StringComparison.Ordinal);
                return new EphemeralHomeResult<T>
                {
                    Result = res,
                    AuthJsonAfter = authAfter,
                    AuthJsonChanged = changed
                };
            }
            finally
            {
                ShredAndRemoveDirectory(grokHomeDir);
            }
        }
    }

    public sealed class PortableBackupAccount
    {
        public AccountRecord account { get; set; }
        public string authJson { get; set; }
    }

    public sealed class PortableBackupPayload
    {
        public int version { get; set; }
        public long exportedAt { get; set; }
        public AppSettings settings { get; set; }
        public List<PortableBackupAccount> accounts { get; set; }

        public PortableBackupPayload()
        {
            version = 1;
            accounts = new List<PortableBackupAccount>();
        }
    }

    public sealed class PortableBackupEnvelope
    {
        public string format { get; set; }
        public int version { get; set; }
        public string kdf { get; set; }
        public int iterations { get; set; }
        public string cipher { get; set; }
        public string saltBase64 { get; set; }
        public string ivBase64 { get; set; }
        public string ciphertextBase64 { get; set; }
        public string macBase64 { get; set; }
        public long exportedAt { get; set; }
        public int accountCount { get; set; }
    }

    public sealed class PortableExportResult
    {
        public string FilePath { get; set; }
        public int AccountCount { get; set; }
        public int TokenCount { get; set; }
    }

    public sealed class PortableImportResult
    {
        public int AddedCount { get; set; }
        public int UpdatedCount { get; set; }
        public int RestoredTokens { get; set; }
    }

    public static class PortableVaultCrypto
    {
        public const string FormatId = "usage-checker-portable-backup";
        public const int CurrentVersion = 1;
        public const int DefaultIterations = 200000;

        public static string EncryptPayloadToEnvelopeJson(PortableBackupPayload payload, string passphrase)
        {
            if (payload == null) throw new ArgumentNullException("payload");
            if (string.IsNullOrWhiteSpace(passphrase) || passphrase.Trim().Length < 6)
                throw new InvalidOperationException("Passphrase must be at least 6 characters.");

            byte[] plainBytes = Encoding.UTF8.GetBytes(JsonUtil.Serialize(payload));
            byte[] salt = RandomBytes(32);
            byte[] iv = RandomBytes(16);
            byte[] encKey = null;
            byte[] macKey = null;
            try
            {
                DeriveKeys(passphrase, salt, DefaultIterations, out encKey, out macKey);
                byte[] cipherBytes;
                using (var aes = new AesManaged())
                {
                    aes.KeySize = 256;
                    aes.BlockSize = 128;
                    aes.Mode = CipherMode.CBC;
                    aes.Padding = PaddingMode.PKCS7;
                    aes.Key = encKey;
                    aes.IV = iv;
                    using (var enc = aes.CreateEncryptor())
                    {
                        cipherBytes = enc.TransformFinalBlock(plainBytes, 0, plainBytes.Length);
                    }
                }

                byte[] macBytes = ComputeMac(macKey, CurrentVersion, salt, iv, cipherBytes);

                var env = new PortableBackupEnvelope
                {
                    format = FormatId,
                    version = CurrentVersion,
                    kdf = "PBKDF2-HMAC-SHA256",
                    iterations = DefaultIterations,
                    cipher = "AES-256-CBC+HMAC-SHA256",
                    saltBase64 = Convert.ToBase64String(salt),
                    ivBase64 = Convert.ToBase64String(iv),
                    ciphertextBase64 = Convert.ToBase64String(cipherBytes),
                    macBase64 = Convert.ToBase64String(macBytes),
                    exportedAt = payload.exportedAt > 0 ? payload.exportedAt : JsonUtil.UnixNowMs(),
                    accountCount = payload.accounts != null ? payload.accounts.Count : 0
                };
                return JsonUtil.Serialize(env);
            }
            finally
            {
                ZeroBytes(plainBytes);
                ZeroBytes(encKey);
                ZeroBytes(macKey);
            }
        }

        public static PortableBackupPayload DecryptEnvelopeJson(string envelopeJson, string passphrase)
        {
            if (string.IsNullOrWhiteSpace(envelopeJson))
                throw new InvalidOperationException("Backup file is empty.");
            if (string.IsNullOrEmpty(passphrase))
                throw new InvalidOperationException("Enter the passphrase used when exporting this backup.");

            PortableBackupEnvelope env = null;
            try
            {
                env = JsonUtil.Deserialize<PortableBackupEnvelope>(envelopeJson.Trim().TrimStart('\uFEFF'));
            }
            catch
            {
                throw new InvalidOperationException("This file is not a valid Quota Desk backup (.ucbackup).");
            }

            if (env == null || !string.Equals(env.format, FormatId, StringComparison.Ordinal))
                throw new InvalidOperationException("This file is not a valid Quota Desk backup (.ucbackup).");
            if (env.version != CurrentVersion)
                throw new InvalidOperationException("Unsupported backup version: " + env.version);
            if (env.iterations < 10000 || env.iterations > 2000000)
                throw new InvalidOperationException("Invalid backup key derivation settings.");
            if (string.IsNullOrEmpty(env.saltBase64) || string.IsNullOrEmpty(env.ivBase64) ||
                string.IsNullOrEmpty(env.ciphertextBase64) || string.IsNullOrEmpty(env.macBase64))
                throw new InvalidOperationException("Backup file is incomplete or corrupted.");

            byte[] salt, iv, cipherBytes, expectedMac;
            try
            {
                salt = Convert.FromBase64String(env.saltBase64);
                iv = Convert.FromBase64String(env.ivBase64);
                cipherBytes = Convert.FromBase64String(env.ciphertextBase64);
                expectedMac = Convert.FromBase64String(env.macBase64);
            }
            catch
            {
                throw new InvalidOperationException("Backup file contains malformed encrypted data.");
            }

            byte[] encKey = null;
            byte[] macKey = null;
            byte[] plainBytes = null;
            try
            {
                DeriveKeys(passphrase, salt, env.iterations, out encKey, out macKey);
                byte[] actualMac = ComputeMac(macKey, env.version, salt, iv, cipherBytes);
                if (!FixedTimeEquals(actualMac, expectedMac))
                    throw new InvalidOperationException("Incorrect passphrase or corrupted backup file.");

                using (var aes = new AesManaged())
                {
                    aes.KeySize = 256;
                    aes.BlockSize = 128;
                    aes.Mode = CipherMode.CBC;
                    aes.Padding = PaddingMode.PKCS7;
                    aes.Key = encKey;
                    aes.IV = iv;
                    using (var dec = aes.CreateDecryptor())
                    {
                        plainBytes = dec.TransformFinalBlock(cipherBytes, 0, cipherBytes.Length);
                    }
                }

                string json = Encoding.UTF8.GetString(plainBytes);
                var payload = JsonUtil.Deserialize<PortableBackupPayload>(json);
                if (payload == null || payload.accounts == null)
                    throw new InvalidOperationException("Decrypted backup payload is empty.");
                return payload;
            }
            catch (CryptographicException)
            {
                throw new InvalidOperationException("Incorrect passphrase or corrupted backup file.");
            }
            finally
            {
                ZeroBytes(plainBytes);
                ZeroBytes(encKey);
                ZeroBytes(macKey);
            }
        }

        private static byte[] RandomBytes(int count)
        {
            byte[] b = new byte[count];
            using (var rng = new RNGCryptoServiceProvider())
            {
                rng.GetBytes(b);
            }
            return b;
        }

        private static void DeriveKeys(string passphrase, byte[] salt, int iterations, out byte[] encKey, out byte[] macKey)
        {
            byte[] passBytes = Encoding.UTF8.GetBytes(passphrase);
            try
            {
                using (var pbkdf2 = new Rfc2898DeriveBytes(passBytes, salt, iterations, HashAlgorithmName.SHA256))
                {
                    byte[] derived = pbkdf2.GetBytes(64);
                    encKey = new byte[32];
                    macKey = new byte[32];
                    Buffer.BlockCopy(derived, 0, encKey, 0, 32);
                    Buffer.BlockCopy(derived, 32, macKey, 0, 32);
                    ZeroBytes(derived);
                }
            }
            finally
            {
                ZeroBytes(passBytes);
            }
        }

        private static byte[] ComputeMac(byte[] macKey, int version, byte[] salt, byte[] iv, byte[] ciphertext)
        {
            byte[] verBytes = BitConverter.GetBytes(version);
            using (var hmac = new HMACSHA256(macKey))
            {
                hmac.TransformBlock(verBytes, 0, verBytes.Length, null, 0);
                hmac.TransformBlock(salt, 0, salt.Length, null, 0);
                hmac.TransformBlock(iv, 0, iv.Length, null, 0);
                hmac.TransformFinalBlock(ciphertext, 0, ciphertext.Length);
                return hmac.Hash;
            }
        }

        private static bool FixedTimeEquals(byte[] a, byte[] b)
        {
            if (a == null || b == null || a.Length != b.Length) return false;
            int diff = 0;
            for (int i = 0; i < a.Length; i++)
                diff |= a[i] ^ b[i];
            return diff == 0;
        }

        private static void ZeroBytes(byte[] data)
        {
            if (data == null) return;
            Array.Clear(data, 0, data.Length);
        }
    }
}
