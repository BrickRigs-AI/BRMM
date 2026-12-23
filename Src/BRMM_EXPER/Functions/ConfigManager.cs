using BRMM_Core;
using System;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace BRMM_EXPER.Functions
{
    public class BRMM_Config
    {
        public BrmmUser? User { get; set; }

        [JsonIgnore]
        public string? Token { get; set; }

        public string? EncryptedToken { get; set; }
        public string? Game_Directory { get; set; }
        public bool? Experimental { get; set; }
        public StyleConfig Main_Style { get; set; } = new();
        public AllowenceConfig Allowences { get; set; } = new();
    }

    public class AllowenceConfig
    {
        public bool? Discord_Rpc { get; set; } = false;
        public bool? Telementry { get; set; } = false;
        public bool? Developer_Settings { get; set; } = false;
    }

    public class StyleConfig
    {
        public string? Home_Page_Style { get; set; }
        public string MainColor { get; set; } = "#FF0000";
        public string SecondaryColor { get; set; } = "#00FF00";
        public string ThirdColor { get; set; } = "#0000FF";
        public string Text_Primary_Color { get; set; } = "#FFFFFF";
        public string Text_Secondary_Color { get; set; } = "#AAAAAA";
    }

    internal class ConfigManager
    {
        private static readonly string ConfigDir = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "BRMM");

        private static readonly string ConfigPath = Path.Combine(ConfigDir, "config.json");

        private static readonly byte[] TokenEntropy = Encoding.UTF8.GetBytes("BRMM_EXPER_TOKEN_V1");

        private static readonly JsonSerializerOptions JsonOptions = new()
        {
            WriteIndented = true,
            PropertyNameCaseInsensitive = true
        };

        // Shared single Discord RPC instance across the whole app
        internal static DiscordRpcService DiscordRpc { get; } = new();

        private BRMM_Config? Config;

        public BRMM_Config? GetConfig() => Config;

        public BRMM_Config? ReloadConfig()
        {
            if (!File.Exists(ConfigPath))
            {
                Config = null;
                SyncDiscordRpc(null);
                return null;
            }

            try
            {
                string json = File.ReadAllText(ConfigPath, Encoding.UTF8);
                Config = JsonSerializer.Deserialize<BRMM_Config>(json, JsonOptions);
                if (Config != null)
                    Config.Token = UnprotectToken(Config.EncryptedToken);
            }
            catch (JsonException)
            {
                Config = null;
            }

            SyncDiscordRpc(Config);
            return Config;
        }

        public void UpdateConfig(BRMM_Config config)
        {
            Config = config;
            Config.EncryptedToken = ProtectToken(Config.Token);

            Directory.CreateDirectory(ConfigDir);

            string tempPath = ConfigPath + ".tmp";
            string json = JsonSerializer.Serialize(Config, JsonOptions);
            File.WriteAllText(tempPath, json, Encoding.UTF8);
            File.Move(tempPath, ConfigPath, overwrite: true);

            SyncDiscordRpc(Config);
        }

        private static void SyncDiscordRpc(BRMM_Config? config)
        {
            bool enabled = config?.Allowences?.Discord_Rpc == true;
            DiscordRpc.SetEnabled(enabled);
        }

        private static string? ProtectToken(string? plainToken)
        {
            if (string.IsNullOrEmpty(plainToken))
                return null;

            byte[] bytes = Encoding.UTF8.GetBytes(plainToken);

            if (OperatingSystem.IsWindows())
            {
                byte[] protectedBytes = ProtectedData.Protect(bytes, TokenEntropy, DataProtectionScope.CurrentUser);
                return Convert.ToBase64String(protectedBytes);
            }

            return EncryptFallbackAesGcm(bytes);
        }

        private static string? UnprotectToken(string? encryptedToken)
        {
            if (string.IsNullOrEmpty(encryptedToken))
                return null;

            try
            {
                if (OperatingSystem.IsWindows())
                {
                    byte[] protectedBytes = Convert.FromBase64String(encryptedToken);
                    byte[] bytes = ProtectedData.Unprotect(protectedBytes, TokenEntropy, DataProtectionScope.CurrentUser);
                    return Encoding.UTF8.GetString(bytes);
                }

                return DecryptFallbackAesGcm(encryptedToken);
            }
            catch
            {
                return null;
            }
        }

        private static byte[] DeriveFallbackKey()
        {
            string machineId = File.Exists("/etc/machine-id")
                ? File.ReadAllText("/etc/machine-id").Trim()
                : Environment.MachineName;

            byte[] ikm = Encoding.UTF8.GetBytes($"{machineId}:{Environment.UserName}");
            return HKDF.DeriveKey(HashAlgorithmName.SHA256, ikm, 32, TokenEntropy);
        }

        private static string EncryptFallbackAesGcm(byte[] plaintext)
        {
            byte[] key = DeriveFallbackKey();
            byte[] nonce = RandomNumberGenerator.GetBytes(12);
            byte[] ciphertext = new byte[plaintext.Length];
            byte[] tag = new byte[16];

            using var aes = new AesGcm(key, 16);
            aes.Encrypt(nonce, plaintext, ciphertext, tag);

            byte[] packed = new byte[nonce.Length + tag.Length + ciphertext.Length];
            Buffer.BlockCopy(nonce, 0, packed, 0, 12);
            Buffer.BlockCopy(tag, 0, packed, 12, 16);
            Buffer.BlockCopy(ciphertext, 0, packed, 28, ciphertext.Length);
            return "v1:" + Convert.ToBase64String(packed);
        }

        private static string? DecryptFallbackAesGcm(string encoded)
        {
            if (!encoded.StartsWith("v1:", StringComparison.Ordinal))
                return null;

            byte[] packed = Convert.FromBase64String(encoded[3..]);
            if (packed.Length < 28)
                return null;

            byte[] key = DeriveFallbackKey();
            byte[] nonce = packed[..12];
            byte[] tag = packed[12..28];
            byte[] ciphertext = packed[28..];
            byte[] plaintext = new byte[ciphertext.Length];

            using var aes = new AesGcm(key, 16);
            aes.Decrypt(nonce, ciphertext, tag, plaintext);
            return Encoding.UTF8.GetString(plaintext);
        }
    }
}