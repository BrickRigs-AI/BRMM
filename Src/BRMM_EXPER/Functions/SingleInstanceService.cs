using Microsoft.Win32;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace BRMM_EXPER.Functions
{
    internal sealed class SingleInstanceService : IDisposable
    {
        private readonly Mutex _mutex;
        private readonly string _pipeName;
        private CancellationTokenSource? _cts;

        public bool IsPrimaryInstance { get; }
        public event Action<string>? MessageReceived;

        public SingleInstanceService(string appId)
        {
            string userSuffix = Convert.ToHexString(
                SHA256.HashData(Encoding.UTF8.GetBytes($"{Environment.UserDomainName}\\{Environment.UserName}")))[..16];

            _pipeName = $"{appId}_{userSuffix}";

            string mutexName = OperatingSystem.IsWindows()
                ? $"Local\\{_pipeName}_Mutex"
                : $"{_pipeName}_Mutex";

            _mutex = new Mutex(initiallyOwned: true, mutexName, out bool createdNew);
            IsPrimaryInstance = createdNew;
        }

        public void StartListening()
        {
            if (!IsPrimaryInstance || _cts != null) return;

            _cts = new CancellationTokenSource();
            var ct = _cts.Token;

            _ = Task.Run(async () =>
            {
                while (!ct.IsCancellationRequested)
                {
                    try
                    {
                        using var server = new NamedPipeServerStream(
                            _pipeName,
                            PipeDirection.In,
                            1,
                            PipeTransmissionMode.Byte,
                            PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);

                        await server.WaitForConnectionAsync(ct);

                        using var reader = new StreamReader(server, Encoding.UTF8);
                        string? message = await reader.ReadLineAsync(ct);

                        if (!string.IsNullOrWhiteSpace(message))
                            MessageReceived?.Invoke(message);
                    }
                    catch (OperationCanceledException)
                    {
                        break;
                    }
                    catch
                    {
                        await Task.Delay(250, ct);
                    }
                }
            }, ct);
        }

        public bool SendToPrimary(string message, int timeoutMs = 2000)
        {
            try
            {
                using var client = new NamedPipeClientStream(
                    ".",
                    _pipeName,
                    PipeDirection.Out,
                    PipeOptions.CurrentUserOnly);

                client.Connect(timeoutMs);
                using var writer = new StreamWriter(client, Encoding.UTF8) { AutoFlush = true };
                writer.WriteLine(message);
                return true;
            }
            catch
            {
                return false;
            }
        }

        public void Dispose()
        {
            _cts?.Cancel();
            _cts?.Dispose();
            if (IsPrimaryInstance)
            {
                try { _mutex.ReleaseMutex(); } catch { }
            }
            _mutex.Dispose();
        }
    }

    internal sealed class PendingLoginSession
    {
        public required string State { get; init; }
        public required string CodeVerifier { get; init; }
        public required string CodeChallenge { get; init; }
        public required DateTimeOffset ExpiresAt { get; init; }
    }

    internal static class ProtocolAuthService
    {
        private const string Protocol = "brmm";
        private static readonly object SyncLock = new();
        private static PendingLoginSession? _pendingLogin;

        public static void RegisterUrlProtocol()
        {
            if (OperatingSystem.IsWindows())
                RegisterWindowsProtocol();
            else if (OperatingSystem.IsLinux())
                RegisterLinuxProtocol();
        }

        private static void RegisterWindowsProtocol()
        {
            if (!OperatingSystem.IsWindows())
                return;

            string? exePath = Environment.ProcessPath;
            if (string.IsNullOrWhiteSpace(exePath) || !File.Exists(exePath))
                return;

            if (Path.GetFileName(exePath).Equals("dotnet.exe", StringComparison.OrdinalIgnoreCase))
                return;

            try
            {
                using RegistryKey? key = Registry.CurrentUser.CreateSubKey($@"Software\Classes\{Protocol}");
                if (key == null) return;

                key.SetValue("", "URL:BRMM Protocol");
                key.SetValue("URL Protocol", "");

                using (RegistryKey? defaultIcon = key.CreateSubKey("DefaultIcon"))
                {
                    defaultIcon?.SetValue("", $"\"{exePath}\",0");
                }

                using (RegistryKey? commandKey = key.CreateSubKey(@"shell\open\command"))
                {
                    string expectedCommand = $"\"{exePath}\" \"%1\"";
                    if (!string.Equals(commandKey?.GetValue("") as string, expectedCommand, StringComparison.Ordinal))
                    {
                        commandKey?.SetValue("", expectedCommand);
                    }
                }
            }
            catch
            {
                // Ignore if registry access is restricted
            }
        }

        private static void RegisterLinuxProtocol()
        {
            string? exePath = Environment.GetEnvironmentVariable("APPIMAGE") ?? Environment.ProcessPath;
            if (string.IsNullOrWhiteSpace(exePath) || !File.Exists(exePath))
                return;

            if (Path.GetFileName(exePath) is "dotnet" or "dotnet.dll")
                return;

            try
            {
                string appsDir = Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                    "applications");
                Directory.CreateDirectory(appsDir);

                string desktopFile = Path.Combine(appsDir, "brmm.desktop");
                string escapedPath = exePath.Replace("\"", "\\\"");

                string content =
                    "[Desktop Entry]\n" +
                    "Type=Application\n" +
                    "Name=BRMM\n" +
                    $"Exec=\"{escapedPath}\" %u\n" +
                    "StartupNotify=false\n" +
                    $"MimeType=x-scheme-handler/{Protocol};\n" +
                    "NoDisplay=true\n";

                if (!File.Exists(desktopFile) || File.ReadAllText(desktopFile) != content)
                {
                    File.WriteAllText(desktopFile, content);

                    using var proc = Process.Start(new ProcessStartInfo
                    {
                        FileName = "xdg-mime",
                        Arguments = $"default brmm.desktop x-scheme-handler/{Protocol}",
                        UseShellExecute = false,
                        CreateNoWindow = true
                    });
                    proc?.WaitForExit(2000);
                }
            }
            catch
            {
                // Ignore if desktop integration is unavailable
            }
        }

        public static string? ExtractProtocolUri(string[] args)
        {
            foreach (string arg in args)
            {
                if (arg.StartsWith($"{Protocol}://", StringComparison.OrdinalIgnoreCase))
                    return arg;
            }
            return null;
        }

        public static void StartBrowserLogin(string baseLoginUrl)
        {
            string state = CreateRandomUrlToken(32);
            string verifier = CreateRandomUrlToken(64);
            string challenge = Base64UrlEncode(SHA256.HashData(Encoding.ASCII.GetBytes(verifier)));

            lock (SyncLock)
            {
                _pendingLogin = new PendingLoginSession
                {
                    State = state,
                    CodeVerifier = verifier,
                    CodeChallenge = challenge,
                    ExpiresAt = DateTimeOffset.UtcNow.AddMinutes(5)
                };
            }

            string separator = baseLoginUrl.Contains('?') ? "&" : "?";
            string url =
                $"{baseLoginUrl}{separator}state={Uri.EscapeDataString(state)}" +
                $"&code_challenge={Uri.EscapeDataString(challenge)}" +
                $"&code_challenge_method=S256";

            Process.Start(new ProcessStartInfo
            {
                FileName = url,
                UseShellExecute = true
            });
        }

        public static bool TryValidateAuthCallback(
            string rawUri,
            out string? code,
            out string? codeVerifier,
            out string? legacyToken,
            out string error)
        {
            code = null;
            codeVerifier = null;
            legacyToken = null;
            error = string.Empty;

            if (string.IsNullOrWhiteSpace(rawUri) || rawUri.Length > 4096)
            {
                error = "Invalid callback URI length.";
                return false;
            }

            if (!Uri.TryCreate(rawUri, UriKind.Absolute, out Uri? uri) ||
                !uri.Scheme.Equals(Protocol, StringComparison.OrdinalIgnoreCase))
            {
                error = "Unsupported URI scheme.";
                return false;
            }

            if (!uri.Host.Equals("auth", StringComparison.OrdinalIgnoreCase))
            {
                error = "Unknown protocol action.";
                return false;
            }

            Dictionary<string, string> query = ParseQuery(uri.Query);

            if (!query.TryGetValue("state", out string? returnedState) || string.IsNullOrEmpty(returnedState))
            {
                error = "Missing state parameter.";
                return false;
            }

            PendingLoginSession? pending;
            lock (SyncLock)
            {
                pending = _pendingLogin;
                _pendingLogin = null;
            }

            if (pending == null || DateTimeOffset.UtcNow > pending.ExpiresAt)
            {
                error = "No active login session or login expired.";
                return false;
            }

            if (!FixedTimeEquals(pending.State, returnedState))
            {
                error = "Invalid login state (possible CSRF attempt).";
                return false;
            }

            if (query.TryGetValue("code", out string? authCode) && !string.IsNullOrWhiteSpace(authCode))
            {
                code = authCode;
                codeVerifier = pending.CodeVerifier;
                return true;
            }

            if (query.TryGetValue("token", out string? token) && !string.IsNullOrWhiteSpace(token))
            {
                legacyToken = token;
                return true;
            }

            error = "Missing authorization code or token.";
            return false;
        }

        private static Dictionary<string, string> ParseQuery(string query)
        {
            var dict = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            if (string.IsNullOrEmpty(query)) return dict;

            foreach (string part in query.TrimStart('?').Split('&', StringSplitOptions.RemoveEmptyEntries))
            {
                int idx = part.IndexOf('=');
                if (idx <= 0) continue;

                string key = Uri.UnescapeDataString(part[..idx]);
                string val = Uri.UnescapeDataString(part[(idx + 1)..]);
                dict[key] = val;
            }
            return dict;
        }

        private static string CreateRandomUrlToken(int byteCount) =>
            Base64UrlEncode(RandomNumberGenerator.GetBytes(byteCount));

        private static string Base64UrlEncode(byte[] bytes) =>
            Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');

        private static bool FixedTimeEquals(string a, string b) =>
            CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(a), Encoding.UTF8.GetBytes(b));
    }
}