using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Windows;
using System.Windows.Threading;
using Horizon.Stealth.Views;
using Microsoft.Win32;
using Windows.Security.Credentials;

namespace Horizon.Stealth.Services;

public sealed class VaultPayload
{
    public List<VaultItem> Passwords { get; set; } = new();

    [JsonExtensionData]
    public Dictionary<string, JsonElement>? Sections { get; set; }
}

public sealed class VaultWrap
{
    public string Type { get; set; } = "";
    public string Salt { get; set; } = "";
    public int Iterations { get; set; }
    public string Nonce { get; set; } = "";
    public string Cipher { get; set; } = "";
    public string Tag { get; set; } = "";
}

public sealed class VaultEnvelope
{
    public int Version { get; set; } = 2;
    public List<VaultWrap> Wraps { get; set; } = new();
    public string Nonce { get; set; } = "";
    public string Cipher { get; set; } = "";
    public string Tag { get; set; } = "";
    public int FailedPinAttempts { get; set; }
    public long LockedUntilUtcTicks { get; set; }
    public long Rev { get; set; }
    public List<VaultWrap> CvvWraps { get; set; } = new();
}

public static class VaultSecurity
{
    private const string HelloKeyName = "HorizonVaultKey";
    private const int PinIterations = 600000;

    private static readonly byte[] DataAad = Encoding.UTF8.GetBytes("HZV2.data");
    private static readonly byte[] SecretEntropy = Encoding.UTF8.GetBytes("HorizonVault.v2.device");

    private static byte[]? _masterKey;
    private static DispatcherTimer? _timer;
    private static bool _hooked;

    public static event Action? SessionEnded;

    public static string EnvelopePath => Path.Combine(ConfigService.UserDataRoot, "vault2.dat");
    private static string DeviceSecretPath => Path.Combine(ConfigService.UserDataRoot, "vault2.sec");

    public static bool HasVaultFile => File.Exists(EnvelopePath);
    public static bool IsUnlocked => _masterKey != null;

    public static async Task<bool> IsHelloAvailableAsync()
    {
        try
        {
            return await KeyCredentialManager.IsSupportedAsync();
        }
        catch
        {
            return false;
        }
    }

    public static async Task<bool> SetupAsync(Window? owner, VaultPayload payload)
    {
        if (HasVaultFile) return false;

        bool helloAvailable = await IsHelloAvailableAsync();
        var choice = VaultAuthWindow.ShowSetup(owner, helloAvailable);
        if (choice == null) return false;

        var mk = RandomNumberGenerator.GetBytes(32);
        try
        {
            var env = new VaultEnvelope();

            if (choice.UseHello)
            {
                var helloWrap = await BuildHelloWrapAsync(mk);
                if (helloWrap == null)
                {
                    System.Windows.MessageBox.Show("Windows Hello could not be used to protect the vault. Nothing was changed.",
                        "Horizon Vault", MessageBoxButton.OK, MessageBoxImage.Warning);
                    CryptographicOperations.ZeroMemory(mk);
                    return false;
                }
                env.Wraps.Add(helloWrap);
            }

            if (choice.Pin != null)
            {
                string pin = choice.Pin;
                var pinWrap = await Task.Run(() => BuildPinWrap(mk, pin));
                env.Wraps.Add(pinWrap);
            }

            var json = JsonSerializer.SerializeToUtf8Bytes(payload);
            EncryptData(env, mk, json);
            CryptographicOperations.ZeroMemory(json);
            SaveEnvelope(env);

            _masterKey = mk;
            StartSession();
            LogService.Write("VAULT", "Encrypted vault created.");
            return true;
        }
        catch (Exception ex)
        {
            LogService.RecordCrash(ex, "VaultSecurity.SetupAsync");
            CryptographicOperations.ZeroMemory(mk);
            _masterKey = null;
            return false;
        }
    }

    public static async Task<bool> UnlockAsync()
    {
        if (_masterKey != null) return true;

        var env = LoadEnvelope();
        if (env == null) return false;

        var hello = env.Wraps.FirstOrDefault(w => w.Type == "hello");
        var pin = env.Wraps.FirstOrDefault(w => w.Type == "pin");
        bool helloReady = hello != null && await IsHelloAvailableAsync();
        var owner = GetActiveWindow();

        if (helloReady)
        {
            var mkHello = await UnwrapHelloAsync(hello!);
            if (mkHello != null) return BeginSession(mkHello);

            if (pin == null)
            {
                System.Windows.MessageBox.Show("Windows Hello verification failed or was cancelled.",
                    "Horizon Vault", MessageBoxButton.OK, MessageBoxImage.Warning);
                return false;
            }
        }

        if (pin == null)
        {
            System.Windows.MessageBox.Show("This vault is protected by Windows Hello, which is not available right now.",
                "Horizon Vault", MessageBoxButton.OK, MessageBoxImage.Warning);
            return false;
        }

        string? error = null;
        while (true)
        {
            long now = DateTime.UtcNow.Ticks;
            if (env.LockedUntilUtcTicks > now)
            {
                var wait = TimeSpan.FromTicks(env.LockedUntilUtcTicks - now);
                System.Windows.MessageBox.Show(
                    "Too many wrong PIN attempts. Try again in " + (wait.TotalMinutes >= 1 ? Math.Ceiling(wait.TotalMinutes) + " minute(s)." : Math.Ceiling(wait.TotalSeconds) + " second(s)."),
                    "Horizon Vault", MessageBoxButton.OK, MessageBoxImage.Warning);
                return false;
            }

            var result = VaultAuthWindow.ShowUnlock(owner, helloReady, error);
            if (result == null) return false;

            if (result.UseHello)
            {
                var mkRetry = await UnwrapHelloAsync(hello!);
                if (mkRetry != null) return BeginSession(mkRetry);
                error = "Windows Hello verification failed.";
                continue;
            }

            string typed = result.Pin ?? "";
            var mkPin = await Task.Run(() => UnwrapPin(pin, typed));
            if (mkPin != null)
            {
                env.FailedPinAttempts = 0;
                env.LockedUntilUtcTicks = 0;
                SaveEnvelope(env);
                return BeginSession(mkPin);
            }

            env.FailedPinAttempts++;
            if (env.FailedPinAttempts >= 3)
            {
                int seconds = (int)Math.Min(900, 5 * Math.Pow(2, env.FailedPinAttempts - 3));
                env.LockedUntilUtcTicks = DateTime.UtcNow.AddSeconds(seconds).Ticks;
            }
            SaveEnvelope(env);
            error = "Wrong PIN.";
        }
    }

    public static VaultPayload? ReadPayload()
    {
        if (_masterKey == null) return null;
        var env = LoadEnvelope();
        if (env == null) return null;

        try
        {
            var plain = Decrypt(_masterKey, FromB64(env.Nonce), FromB64(env.Cipher), FromB64(env.Tag), DataAad);
            var payload = JsonSerializer.Deserialize<VaultPayload>(plain);
            CryptographicOperations.ZeroMemory(plain);
            return payload;
        }
        catch (Exception ex)
        {
            LogService.RecordCrash(ex, "VaultSecurity.ReadPayload");
            return null;
        }
    }

    public static void WritePayload(VaultPayload payload)
    {
        if (_masterKey == null) return;
        var env = LoadEnvelope();
        if (env == null) return;

        try
        {
            var json = JsonSerializer.SerializeToUtf8Bytes(payload);
            EncryptData(env, _masterKey, json);
            CryptographicOperations.ZeroMemory(json);
            SaveEnvelope(env);
        }
        catch (Exception ex)
        {
            LogService.RecordCrash(ex, "VaultSecurity.WritePayload");
        }
    }

    private static bool PinLockedNow()
    {
        var current = LoadEnvelope();
        if (current == null || current.LockedUntilUtcTicks <= DateTime.UtcNow.Ticks) return false;
        var wait = TimeSpan.FromTicks(current.LockedUntilUtcTicks - DateTime.UtcNow.Ticks);
        System.Windows.MessageBox.Show(
            "Too many wrong PIN attempts. Try again in " + (wait.TotalMinutes >= 1 ? Math.Ceiling(wait.TotalMinutes) + " minute(s)." : Math.Ceiling(wait.TotalSeconds) + " second(s)."),
            "Horizon Vault", MessageBoxButton.OK, MessageBoxImage.Warning);
        return true;
    }

    private static void RegisterPinFailure()
    {
        var current = LoadEnvelope();
        if (current == null) return;
        current.FailedPinAttempts++;
        if (current.FailedPinAttempts >= 3)
        {
            int seconds = (int)Math.Min(900, 5 * Math.Pow(2, current.FailedPinAttempts - 3));
            current.LockedUntilUtcTicks = DateTime.UtcNow.AddSeconds(seconds).Ticks;
        }
        SaveEnvelope(current);
    }

    private static void ClearPinFailures()
    {
        var current = LoadEnvelope();
        if (current == null) return;
        current.FailedPinAttempts = 0;
        current.LockedUntilUtcTicks = 0;
        SaveEnvelope(current);
    }

    private static VaultWrap BuildTypedPinWrap(string type, byte[] secret, string pin)
    {
        var salt = RandomNumberGenerator.GetBytes(32);
        var device = GetOrCreateDeviceSecret();
        var kek = DerivePinKek(pin, salt, PinIterations, device);
        var wrap = BuildWrap(type, salt, PinIterations, kek, secret);
        CryptographicOperations.ZeroMemory(kek);
        CryptographicOperations.ZeroMemory(device);
        return wrap;
    }

    private static async Task<string?> AskVerifiedPinAsync(Window? owner, VaultWrap pinWrap)
    {
        string? error = null;
        for (int attempt = 0; attempt < 3; attempt++)
        {
            if (PinLockedNow()) return null;

            var result = VaultAuthWindow.ShowUnlock(owner, false, error);
            if (result == null || result.Pin == null) return null;

            string typed = result.Pin;
            var mk = await Task.Run(() => UnwrapPin(pinWrap, typed));
            if (mk != null)
            {
                CryptographicOperations.ZeroMemory(mk);
                ClearPinFailures();
                return typed;
            }

            RegisterPinFailure();
            error = "Wrong PIN.";
        }
        return null;
    }

    public static string SealCvv(byte[] key, string cvv)
    {
        var plain = Encoding.UTF8.GetBytes(cvv);
        Encrypt(key, plain, Encoding.UTF8.GetBytes("HZV2.cvv"), out var nonce, out var cipher, out var tag);
        CryptographicOperations.ZeroMemory(plain);
        var blob = new byte[12 + 16 + cipher.Length];
        Buffer.BlockCopy(nonce, 0, blob, 0, 12);
        Buffer.BlockCopy(tag, 0, blob, 12, 16);
        Buffer.BlockCopy(cipher, 0, blob, 28, cipher.Length);
        return Convert.ToBase64String(blob);
    }

    public static string? UnsealCvv(byte[] key, string sealedValue)
    {
        try
        {
            var blob = Convert.FromBase64String(sealedValue);
            if (blob.Length < 28) return null;
            var nonce = new byte[12];
            var tag = new byte[16];
            var cipher = new byte[blob.Length - 28];
            Buffer.BlockCopy(blob, 0, nonce, 0, 12);
            Buffer.BlockCopy(blob, 12, tag, 0, 16);
            Buffer.BlockCopy(blob, 28, cipher, 0, cipher.Length);
            var plain = Decrypt(key, nonce, cipher, tag, Encoding.UTF8.GetBytes("HZV2.cvv"));
            string text = Encoding.UTF8.GetString(plain);
            CryptographicOperations.ZeroMemory(plain);
            return text;
        }
        catch
        {
            return null;
        }
    }

    public static async Task<byte[]?> CreateCvvProtectionAsync(Window? owner)
    {
        if (_masterKey == null) return null;
        var env = LoadEnvelope();
        if (env == null) return null;

        var ck = RandomNumberGenerator.GetBytes(32);
        var wraps = new List<VaultWrap>();
        var hello = env.Wraps.FirstOrDefault(w => w.Type == "hello");
        var pin = env.Wraps.FirstOrDefault(w => w.Type == "pin");

        if (hello != null && await IsHelloAvailableAsync())
        {
            var challenge = RandomNumberGenerator.GetBytes(32);
            var signature = await HelloSignAsync(challenge, false);
            if (signature == null)
            {
                CryptographicOperations.ZeroMemory(ck);
                return null;
            }
            var kek = DeriveKek(SHA256.HashData(signature), challenge, "horizon-vault-hello-v1");
            wraps.Add(BuildWrap("cvv-hello", challenge, 0, kek, ck));
            CryptographicOperations.ZeroMemory(kek);
        }

        if (pin != null)
        {
            string? typed = await AskVerifiedPinAsync(owner, pin);
            if (typed == null)
            {
                CryptographicOperations.ZeroMemory(ck);
                return null;
            }
            var secret = ck;
            wraps.Add(await Task.Run(() => BuildTypedPinWrap("cvv-pin", secret, typed)));
        }

        if (wraps.Count == 0)
        {
            CryptographicOperations.ZeroMemory(ck);
            return null;
        }

        var fresh = LoadEnvelope();
        if (fresh == null)
        {
            CryptographicOperations.ZeroMemory(ck);
            return null;
        }
        fresh.CvvWraps = wraps;
        SaveEnvelope(fresh);
        return ck;
    }

    public static async Task<byte[]?> GetCvvKeyAsync(Window? owner)
    {
        var env = LoadEnvelope();
        if (env == null || env.CvvWraps.Count == 0) return null;

        var helloWrap = env.CvvWraps.FirstOrDefault(w => w.Type == "cvv-hello");
        var pinWrap = env.CvvWraps.FirstOrDefault(w => w.Type == "cvv-pin");
        bool helloReady = helloWrap != null && await IsHelloAvailableAsync();

        if (helloReady)
        {
            var key = await UnwrapHelloAsync(helloWrap!);
            if (key != null) return key;
            if (pinWrap == null) return null;
        }

        if (pinWrap == null) return null;

        string? error = null;
        for (int attempt = 0; attempt < 3; attempt++)
        {
            if (PinLockedNow()) return null;

            var result = VaultAuthWindow.ShowUnlock(owner, helloReady, error);
            if (result == null) return null;

            if (result.UseHello)
            {
                var helloKey = await UnwrapHelloAsync(helloWrap!);
                if (helloKey != null) return helloKey;
                error = "Windows Hello verification failed.";
                continue;
            }

            string typed = result.Pin ?? "";
            var pinKey = await Task.Run(() => UnwrapPin(pinWrap, typed));
            if (pinKey != null)
            {
                ClearPinFailures();
                return pinKey;
            }

            RegisterPinFailure();
            error = "Wrong PIN.";
        }
        return null;
    }

    public static void RemoveCvvProtection()
    {
        var current = LoadEnvelope();
        if (current == null) return;
        current.CvvWraps.Clear();
        SaveEnvelope(current);
    }

    public static async Task<bool> ChangePinAsync(Window? owner)
    {
        if (_masterKey == null) return false;
        var env = LoadEnvelope();
        if (env == null) return false;

        var mk = (byte[])_masterKey.Clone();
        byte[]? ck = null;
        try
        {
            var pinWrap = env.Wraps.FirstOrDefault(w => w.Type == "pin");
            string? oldPin = null;
            if (pinWrap != null)
            {
                oldPin = await AskVerifiedPinAsync(owner, pinWrap);
                if (oldPin == null) return false;
            }
            else if (!await ConfirmIdentityAsync())
            {
                return false;
            }

            string? newPin = VaultAuthWindow.ShowNewPin(owner);
            if (newPin == null) return false;

            if (env.CvvWraps.Count > 0)
            {
                var cvvPin = env.CvvWraps.FirstOrDefault(w => w.Type == "cvv-pin");
                if (cvvPin != null && oldPin != null)
                {
                    string typedOld = oldPin;
                    ck = await Task.Run(() => UnwrapPin(cvvPin, typedOld));
                }
                else
                {
                    ck = await GetCvvKeyAsync(owner);
                }
                if (ck == null) return false;
            }

            var newWrap = await Task.Run(() => BuildPinWrap(mk, newPin));
            VaultWrap? newCvvWrap = null;
            if (ck != null)
            {
                var secret = ck;
                newCvvWrap = await Task.Run(() => BuildTypedPinWrap("cvv-pin", secret, newPin));
            }

            var fresh = LoadEnvelope();
            if (fresh == null) return false;
            fresh.Wraps.RemoveAll(w => w.Type == "pin");
            fresh.Wraps.Add(newWrap);
            if (newCvvWrap != null)
            {
                fresh.CvvWraps.RemoveAll(w => w.Type == "cvv-pin");
                fresh.CvvWraps.Add(newCvvWrap);
            }
            SaveEnvelope(fresh);
            return true;
        }
        finally
        {
            CryptographicOperations.ZeroMemory(mk);
            if (ck != null) CryptographicOperations.ZeroMemory(ck);
        }
    }

    public static async Task<bool> RefreshHelloAsync(Window? owner)
    {
        if (_masterKey == null) return false;
        var env = LoadEnvelope();
        if (env == null) return false;

        if (!env.Wraps.Any(w => w.Type == "pin"))
        {
            System.Windows.MessageBox.Show("Add a PIN first, so the vault can still be opened if Windows Hello changes.",
                "Horizon Vault", MessageBoxButton.OK, MessageBoxImage.Information);
            return false;
        }

        if (!await IsHelloAvailableAsync())
        {
            System.Windows.MessageBox.Show("Windows Hello is not set up on this PC.",
                "Horizon Vault", MessageBoxButton.OK, MessageBoxImage.Information);
            return false;
        }

        var mk = (byte[])_masterKey.Clone();
        byte[]? ck = null;
        try
        {
            if (env.CvvWraps.Count > 0)
            {
                ck = await GetCvvKeyAsync(owner);
                if (ck == null) return false;
            }

            var helloWrap = await BuildHelloWrapAsync(mk);
            if (helloWrap == null)
            {
                System.Windows.MessageBox.Show("Windows Hello could not be set up. Use your PIN to open the vault.",
                    "Horizon Vault", MessageBoxButton.OK, MessageBoxImage.Warning);
                return false;
            }

            VaultWrap? cvvHello = null;
            if (ck != null)
            {
                var challenge = RandomNumberGenerator.GetBytes(32);
                var signature = await HelloSignAsync(challenge, false);
                if (signature == null) return false;
                var kek = DeriveKek(SHA256.HashData(signature), challenge, "horizon-vault-hello-v1");
                cvvHello = BuildWrap("cvv-hello", challenge, 0, kek, ck);
                CryptographicOperations.ZeroMemory(kek);
            }

            var fresh = LoadEnvelope();
            if (fresh == null) return false;
            fresh.Wraps.RemoveAll(w => w.Type == "hello");
            fresh.Wraps.Add(helloWrap);
            if (cvvHello != null)
            {
                fresh.CvvWraps.RemoveAll(w => w.Type == "cvv-hello");
                fresh.CvvWraps.Add(cvvHello);
            }
            SaveEnvelope(fresh);
            return true;
        }
        finally
        {
            CryptographicOperations.ZeroMemory(mk);
            if (ck != null) CryptographicOperations.ZeroMemory(ck);
        }
    }

    public static byte[] EncryptBlob(byte[] plain)
    {
        if (_masterKey == null) throw new InvalidOperationException("The vault is locked.");
        Encrypt(_masterKey, plain, Encoding.UTF8.GetBytes("HZV2.blob"), out var nonce, out var cipher, out var tag);
        var result = new byte[12 + 16 + cipher.Length];
        Buffer.BlockCopy(nonce, 0, result, 0, 12);
        Buffer.BlockCopy(tag, 0, result, 12, 16);
        Buffer.BlockCopy(cipher, 0, result, 28, cipher.Length);
        return result;
    }

    public static byte[]? DecryptBlob(byte[] data)
    {
        if (_masterKey == null || data.Length < 28) return null;
        try
        {
            var nonce = new byte[12];
            var tag = new byte[16];
            var cipher = new byte[data.Length - 28];
            Buffer.BlockCopy(data, 0, nonce, 0, 12);
            Buffer.BlockCopy(data, 12, tag, 0, 16);
            Buffer.BlockCopy(data, 28, cipher, 0, cipher.Length);
            return Decrypt(_masterKey, nonce, cipher, tag, Encoding.UTF8.GetBytes("HZV2.blob"));
        }
        catch (CryptographicException)
        {
            return null;
        }
    }

    public static async Task<bool> ConfirmIdentityAsync()
    {
        var env = LoadEnvelope();
        if (env == null) return false;

        var hello = env.Wraps.FirstOrDefault(w => w.Type == "hello");
        var pin = env.Wraps.FirstOrDefault(w => w.Type == "pin");
        bool helloReady = hello != null && await IsHelloAvailableAsync();

        if (helloReady)
        {
            var mk = await UnwrapHelloAsync(hello!);
            if (mk != null)
            {
                CryptographicOperations.ZeroMemory(mk);
                return true;
            }
            if (pin == null) return false;
        }

        if (pin == null) return false;

        string? error = null;
        for (int attempt = 0; attempt < 3; attempt++)
        {
            if (env.LockedUntilUtcTicks > DateTime.UtcNow.Ticks)
            {
                System.Windows.MessageBox.Show("Too many wrong PIN attempts. Try again later.",
                    "Horizon Vault", MessageBoxButton.OK, MessageBoxImage.Warning);
                return false;
            }

            var result = VaultAuthWindow.ShowUnlock(GetActiveWindow(), helloReady, error);
            if (result == null) return false;

            if (result.UseHello)
            {
                var mkHello = await UnwrapHelloAsync(hello!);
                if (mkHello != null)
                {
                    CryptographicOperations.ZeroMemory(mkHello);
                    return true;
                }
                error = "Windows Hello verification failed.";
                continue;
            }

            string typed = result.Pin ?? "";
            var mkPin = await Task.Run(() => UnwrapPin(pin, typed));
            if (mkPin != null)
            {
                CryptographicOperations.ZeroMemory(mkPin);
                env.FailedPinAttempts = 0;
                env.LockedUntilUtcTicks = 0;
                SaveEnvelope(env);
                return true;
            }

            env.FailedPinAttempts++;
            if (env.FailedPinAttempts >= 3)
            {
                int seconds = (int)Math.Min(900, 5 * Math.Pow(2, env.FailedPinAttempts - 3));
                env.LockedUntilUtcTicks = DateTime.UtcNow.AddSeconds(seconds).Ticks;
            }
            SaveEnvelope(env);
            error = "Wrong PIN.";
        }
        return false;
    }

    public static void EndSession() 
    {
        _timer?.Stop();
        _timer = null;

        var key = _masterKey;
        _masterKey = null;
        if (key == null) return;

        CryptographicOperations.ZeroMemory(key);
        SessionEnded?.Invoke();
    }

    private static bool BeginSession(byte[] mk)
    {
        _masterKey = mk;
        StartSession();
        return true;
    }

    private static void StartSession()
    {
        HookSystemEvents();
        int minutes = Math.Clamp(SettingsService.Current.VaultAutoLockMinutes, 0, 120);
        TimeSpan interval = minutes == 0 ? TimeSpan.FromSeconds(10) : TimeSpan.FromMinutes(minutes);
        _timer?.Stop();
        _timer = new DispatcherTimer { Interval = interval };
        _timer.Tick += (_, _) => EndSession();
        _timer.Start();
    }

    private static void HookSystemEvents()
    {
        if (_hooked) return;
        _hooked = true;

        SystemEvents.SessionSwitch += (_, e) =>
        {
            if (e.Reason == SessionSwitchReason.SessionLock ||
                e.Reason == SessionSwitchReason.ConsoleDisconnect ||
                e.Reason == SessionSwitchReason.RemoteDisconnect)
            {
                DispatchEnd();
            }
        };

        SystemEvents.PowerModeChanged += (_, e) =>
        {
            if (e.Mode == PowerModes.Suspend) DispatchEnd();
        };
    }

    private static void DispatchEnd()
    {
        System.Windows.Application.Current?.Dispatcher.BeginInvoke(new Action(EndSession));
    }

    private static Window? GetActiveWindow()
    {
        var app = System.Windows.Application.Current;
        if (app == null) return null;
        return app.Windows.OfType<Window>().FirstOrDefault(w => w.IsActive && w.IsVisible) ?? app.MainWindow;
    }

    private static VaultEnvelope? LoadEnvelope()
    {
        try
        {
            if (!File.Exists(EnvelopePath)) return null;
            return JsonSerializer.Deserialize<VaultEnvelope>(File.ReadAllText(EnvelopePath, Encoding.UTF8));
        }
        catch (Exception ex)
        {
            LogService.RecordCrash(ex, "VaultSecurity.LoadEnvelope");
            return null;
        }
    }

    private static void SaveEnvelope(VaultEnvelope env)
    {
        var current = LoadEnvelope();
        if (current != null && current.Rev > env.Rev)
        {
            current.FailedPinAttempts = env.FailedPinAttempts;
            current.LockedUntilUtcTicks = env.LockedUntilUtcTicks;
            env = current;
        }
        WriteEnvelopeFile(env);
    }

    private static void WriteEnvelopeFile(VaultEnvelope env)
    {
        Directory.CreateDirectory(ConfigService.UserDataRoot);
        string tmp = EnvelopePath + ".tmp";
        File.WriteAllText(tmp, JsonSerializer.Serialize(env), new UTF8Encoding(false));
        File.Move(tmp, EnvelopePath, true);
    }

    private static void EncryptData(VaultEnvelope env, byte[] key, byte[] plain)
    {
        Encrypt(key, plain, DataAad, out var nonce, out var cipher, out var tag);
        env.Nonce = Convert.ToBase64String(nonce);
        env.Cipher = Convert.ToBase64String(cipher);
        env.Tag = Convert.ToBase64String(tag);
        env.Rev++;
    }

    private static void Encrypt(byte[] key, byte[] plain, byte[] aad, out byte[] nonce, out byte[] cipher, out byte[] tag)
    {
        nonce = RandomNumberGenerator.GetBytes(12);
        cipher = new byte[plain.Length];
        tag = new byte[16];
        using var gcm = new AesGcm(key, 16);
        gcm.Encrypt(nonce, plain, cipher, tag, aad);
    }

    private static byte[] Decrypt(byte[] key, byte[] nonce, byte[] cipher, byte[] tag, byte[] aad)
    {
        var plain = new byte[cipher.Length];
        using var gcm = new AesGcm(key, 16);
        gcm.Decrypt(nonce, cipher, tag, plain, aad);
        return plain;
    }

    private static byte[] FromB64(string value) => Convert.FromBase64String(value);

    private static byte[] WrapAad(string type) => Encoding.UTF8.GetBytes("HZV2.wrap." + type);

    private static byte[] DeriveKek(byte[] ikm, byte[] salt, string info)
    {
        return HKDF.DeriveKey(HashAlgorithmName.SHA256, ikm, 32, salt, Encoding.UTF8.GetBytes(info));
    }

    private static VaultWrap BuildWrap(string type, byte[] salt, int iterations, byte[] kek, byte[] mk)
    {
        Encrypt(kek, mk, WrapAad(type), out var nonce, out var cipher, out var tag);
        return new VaultWrap
        {
            Type = type,
            Salt = Convert.ToBase64String(salt),
            Iterations = iterations,
            Nonce = Convert.ToBase64String(nonce),
            Cipher = Convert.ToBase64String(cipher),
            Tag = Convert.ToBase64String(tag)
        };
    }

    private static byte[]? Unwrap(VaultWrap wrap, byte[] kek)
    {
        try
        {
            return Decrypt(kek, FromB64(wrap.Nonce), FromB64(wrap.Cipher), FromB64(wrap.Tag), WrapAad(wrap.Type));
        }
        catch (CryptographicException)
        {
            return null;
        }
    }

    private static byte[]? LoadDeviceSecret()
    {
        try
        {
            if (!File.Exists(DeviceSecretPath)) return null;
            return ProtectedData.Unprotect(File.ReadAllBytes(DeviceSecretPath), SecretEntropy, DataProtectionScope.CurrentUser);
        }
        catch
        {
            return null;
        }
    }

    private static byte[] GetOrCreateDeviceSecret()
    {
        var existing = LoadDeviceSecret();
        if (existing != null) return existing;

        var secret = RandomNumberGenerator.GetBytes(32);
        Directory.CreateDirectory(ConfigService.UserDataRoot);
        File.WriteAllBytes(DeviceSecretPath, ProtectedData.Protect(secret, SecretEntropy, DataProtectionScope.CurrentUser));
        return secret;
    }

    private static byte[] DerivePinKek(string pin, byte[] salt, int iterations, byte[] deviceSecret)
    {
        var pinBytes = Encoding.UTF8.GetBytes(pin);
        var stretched = Rfc2898DeriveBytes.Pbkdf2(pinBytes, salt, iterations, HashAlgorithmName.SHA512, 32);
        var ikm = new byte[stretched.Length + deviceSecret.Length];
        Buffer.BlockCopy(stretched, 0, ikm, 0, stretched.Length);
        Buffer.BlockCopy(deviceSecret, 0, ikm, stretched.Length, deviceSecret.Length);
        var kek = DeriveKek(ikm, salt, "horizon-vault-pin-v1");
        CryptographicOperations.ZeroMemory(pinBytes);
        CryptographicOperations.ZeroMemory(stretched);
        CryptographicOperations.ZeroMemory(ikm);
        return kek;
    }

    private static VaultWrap BuildPinWrap(byte[] mk, string pin)
    {
        var salt = RandomNumberGenerator.GetBytes(32);
        var deviceSecret = GetOrCreateDeviceSecret();
        var kek = DerivePinKek(pin, salt, PinIterations, deviceSecret);
        var wrap = BuildWrap("pin", salt, PinIterations, kek, mk);
        CryptographicOperations.ZeroMemory(kek);
        CryptographicOperations.ZeroMemory(deviceSecret);
        return wrap;
    }

    private static byte[]? UnwrapPin(VaultWrap wrap, string pin)
    {
        var deviceSecret = LoadDeviceSecret();
        if (deviceSecret == null) return null;

        var kek = DerivePinKek(pin, FromB64(wrap.Salt), wrap.Iterations, deviceSecret);
        var mk = Unwrap(wrap, kek);
        CryptographicOperations.ZeroMemory(kek);
        CryptographicOperations.ZeroMemory(deviceSecret);
        return mk;
    }

    private static async Task<byte[]?> HelloSignAsync(byte[] challenge, bool create)
    {
        try
        {
            KeyCredential? credential;
            if (create)
            {
                var created = await KeyCredentialManager.RequestCreateAsync(HelloKeyName, KeyCredentialCreationOption.ReplaceExisting);
                if (created.Status != KeyCredentialStatus.Success) return null;
                credential = created.Credential;
            }
            else
            {
                var opened = await KeyCredentialManager.OpenAsync(HelloKeyName);
                if (opened.Status != KeyCredentialStatus.Success) return null;
                credential = opened.Credential;
            }

            var buffer = Windows.Security.Cryptography.CryptographicBuffer.CreateFromByteArray(challenge);
            var signed = await credential.RequestSignAsync(buffer);
            if (signed.Status != KeyCredentialStatus.Success) return null;

            Windows.Security.Cryptography.CryptographicBuffer.CopyToByteArray(signed.Result, out byte[] signature);
            return signature;
        }
        catch (Exception ex)
        {
            LogService.Write("VAULT-ERR", "Windows Hello operation failed: " + ex.Message);
            return null;
        }
    }

    private static async Task<VaultWrap?> BuildHelloWrapAsync(byte[] mk)
    {
        var challenge = RandomNumberGenerator.GetBytes(32);
        var signature = await HelloSignAsync(challenge, true);
        if (signature == null) return null;

        var kek = DeriveKek(SHA256.HashData(signature), challenge, "horizon-vault-hello-v1");
        var wrap = BuildWrap("hello", challenge, 0, kek, mk);
        CryptographicOperations.ZeroMemory(kek);

        var check = await UnwrapHelloAsync(wrap);
        if (check == null) return null;
        bool same = CryptographicOperations.FixedTimeEquals(check, mk);
        CryptographicOperations.ZeroMemory(check);
        return same ? wrap : null;
    }

    private static async Task<byte[]?> UnwrapHelloAsync(VaultWrap wrap)
    {
        var signature = await HelloSignAsync(FromB64(wrap.Salt), false);
        if (signature == null) return null;

        var kek = DeriveKek(SHA256.HashData(signature), FromB64(wrap.Salt), "horizon-vault-hello-v1");
        var mk = Unwrap(wrap, kek);
        CryptographicOperations.ZeroMemory(kek);
        return mk;
    }
}