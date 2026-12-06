using System.IO;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Horizon.Stealth.Services;

public class MemberCard
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Name { get; set; } = "";
    public string Number { get; set; } = "";
    public string Format { get; set; } = "QR";
    public string Notes { get; set; } = "";
    public string Domain { get; set; } = "";
    public string ImageFile { get; set; } = "";
    public string PinSalt { get; set; } = "";
    public string PinHash { get; set; } = "";
    public int PinIterations { get; set; }
    public DateTime DateAdded { get; set; } = DateTime.Now;

    [JsonIgnore]
    public bool HasPin => !string.IsNullOrEmpty(PinHash);

    [JsonIgnore]
    public bool IsUnlocked => !HasPin || MemberCardService.IsUnlocked(Id);

    [JsonIgnore]
    public string DisplayNumber => IsUnlocked ? Number : "\u2022\u2022\u2022\u2022\u2022\u2022";

    [JsonIgnore]
    public string LockGlyph => !HasPin ? "" : (IsUnlocked ? "\U0001F513" : "\U0001F512");

    [JsonIgnore]
    public string Subtitle => Format + "  " + DisplayNumber;

    [JsonIgnore]
    public string Initial => Name.Length > 0 ? char.ToUpperInvariant(Name[0]).ToString() : "?";

    [JsonIgnore]
    public System.Windows.Media.ImageSource? LogoSource => BrandLogoService.TryGetCached(Domain);

    [JsonIgnore]
    public System.Windows.Visibility LogoVisibility =>
        LogoSource != null ? System.Windows.Visibility.Visible : System.Windows.Visibility.Collapsed;

    [JsonIgnore]
    public System.Windows.Visibility InitialVisibility =>
        LogoSource != null ? System.Windows.Visibility.Collapsed : System.Windows.Visibility.Visible;

    [JsonIgnore]
    public System.Windows.Media.Brush AccentBrush => BrandLogoService.AccentFor(Domain, Name);
}

public static class MemberCardService
{
    public static readonly string[] Formats =
    {
        "QR", "Code128", "EAN13", "EAN8", "UPCA", "Code39", "PDF417", "DataMatrix", "Aztec"
    };

    private const int PinIterationsDefault = 150000;
    private const int MaxFailures = 5;
    private const int LockoutSeconds = 30;

    private static readonly string _path = Path.Combine(ConfigService.UserDataRoot, "member_cards.json");
    private static readonly object _gate = new();
    private static readonly HashSet<string> _unlocked = new();
    private static readonly Dictionary<string, int> _failures = new();
    private static readonly Dictionary<string, DateTime> _lockedUntil = new();
    private static List<MemberCard> _cards = new();
    private static bool _loaded;

    public static event Action? OnUpdated;

    public static IReadOnlyList<MemberCard> Items
    {
        get
        {
            EnsureLoaded();
            List<MemberCard> list;
            lock (_gate) list = _cards.ToList();
            PrefetchLogos(list);
            return list;
        }
    }

    private static void PrefetchLogos(List<MemberCard> cards)
    {
        foreach (string domain in cards.Select(c => c.Domain).Where(d => !string.IsNullOrWhiteSpace(d)).Distinct())
        {
            if (BrandLogoService.TryGetCached(domain) != null) continue;
            string target = domain;
            _ = Task.Run(async () =>
            {
                if (!await BrandLogoService.EnsureAsync(target)) return;
                System.Windows.Application.Current?.Dispatcher.BeginInvoke(new Action(() => OnUpdated?.Invoke()));
            });
        }
    }

    public static bool IsValidPin(string? pin)
    {
        return !string.IsNullOrEmpty(pin) && pin.Length >= 4 && pin.Length <= 12 && pin.All(char.IsDigit);
    }

    public static bool IsUnlocked(string id)
    {
        lock (_gate) return _unlocked.Contains(id);
    }

    public static void LockAll()
    {
        lock (_gate)
        {
            _unlocked.Clear();
            _failures.Clear();
            _lockedUntil.Clear();
        }
        OnUpdated?.Invoke();
    }

    public static bool Matches(MemberCard card, string query)
    {
        if (string.IsNullOrEmpty(query)) return true;
        string q = query.ToLowerInvariant();
        if (card.Name.ToLowerInvariant().Contains(q)) return true;
        if (card.Notes.ToLowerInvariant().Contains(q)) return true;
        return card.IsUnlocked && card.Number.ToLowerInvariant().Contains(q);
    }

    public static void Add(MemberCard card, string? newPin)
    {
        EnsureLoaded();
        if (IsValidPin(newPin)) ApplyPin(card, newPin!);
        lock (_gate) _cards.Add(card);
        Save();
        OnUpdated?.Invoke();
    }

    public static void Update(MemberCard original, MemberCard edited, string? newPin, bool removePin)
    {
        EnsureLoaded();
        lock (_gate)
        {
            original.Name = edited.Name;
            original.Number = edited.Number;
            original.Format = edited.Format;
            original.Notes = edited.Notes;
            original.Domain = edited.Domain;

            if (removePin)
            {
                original.PinHash = "";
                original.PinSalt = "";
                original.PinIterations = 0;
                _unlocked.Remove(original.Id);
            }
            else if (IsValidPin(newPin))
            {
                ApplyPin(original, newPin!);
                _unlocked.Add(original.Id);
            }
        }
        Save();
        OnUpdated?.Invoke();
    }

    public static void Remove(MemberCard card)
    {
        EnsureLoaded();
        lock (_gate)
        {
            _cards.Remove(card);
            DeletePhoto(card);
            _unlocked.Remove(card.Id);
            _failures.Remove(card.Id);
            _lockedUntil.Remove(card.Id);
        }
        Save();
        OnUpdated?.Invoke();
    }

    public static int LockoutRemainingSeconds(MemberCard card)
    {
        lock (_gate)
        {
            if (!_lockedUntil.TryGetValue(card.Id, out var until)) return 0;
            double left = (until - DateTime.UtcNow).TotalSeconds;
            if (left <= 0)
            {
                _lockedUntil.Remove(card.Id);
                _failures.Remove(card.Id);
                return 0;
            }
            return (int)Math.Ceiling(left);
        }
    }

    public static bool TryUnlock(MemberCard card, string? pin)
    {
        if (!card.HasPin) return true;
        if (LockoutRemainingSeconds(card) > 0) return false;

        bool ok = VerifyPin(card, pin);
        lock (_gate)
        {
            if (ok)
            {
                _unlocked.Add(card.Id);
                _failures.Remove(card.Id);
                _lockedUntil.Remove(card.Id);
            }
            else
            {
                int count = _failures.TryGetValue(card.Id, out var f) ? f + 1 : 1;
                _failures[card.Id] = count;
                if (count >= MaxFailures)
                {
                    _lockedUntil[card.Id] = DateTime.UtcNow.AddSeconds(LockoutSeconds);
                    LogService.Write("MEMBER", "PIN lockout triggered for a member card.");
                }
            }
        }

        if (ok) OnUpdated?.Invoke();
        return ok;
    }

    public static bool VerifyPin(MemberCard card, string? pin)
    {
        if (!card.HasPin) return true;
        if (string.IsNullOrEmpty(pin)) return false;

        try
        {
            byte[] salt = Convert.FromBase64String(card.PinSalt);
            byte[] expected = Convert.FromBase64String(card.PinHash);
            int iterations = card.PinIterations > 0 ? card.PinIterations : PinIterationsDefault;
            byte[] actual = Rfc2898DeriveBytes.Pbkdf2(pin, salt, iterations, HashAlgorithmName.SHA256, expected.Length);
            return CryptographicOperations.FixedTimeEquals(actual, expected);
        }
        catch (Exception ex)
        {
            LogService.Write("MEMBER-ERR", "PIN verify failed: " + ex.Message);
            return false;
        }
    }

    private static string PhotoDir => Path.Combine(ConfigService.UserDataRoot, "member_images");

    public static string? PhotoPath(MemberCard card)
    {
        if (string.IsNullOrEmpty(card.ImageFile)) return null;
        string path = Path.Combine(PhotoDir, Path.GetFileName(card.ImageFile));
        return File.Exists(path) ? path : null;
    }

    public static void SavePhoto(MemberCard card, byte[] jpeg)
    {
        try
        {
            Directory.CreateDirectory(PhotoDir);
            string fileName = card.Id + ".jpg";
            File.WriteAllBytes(Path.Combine(PhotoDir, fileName), jpeg);
            card.ImageFile = fileName;
        }
        catch (Exception ex)
        {
            LogService.Write("MEMBER-ERR", "photo save failed: " + ex.Message);
        }
    }

    private static void DeletePhoto(MemberCard card)
    {
        try
        {
            string? path = PhotoPath(card);
            if (path != null) File.Delete(path);
        }
        catch (Exception ex)
        {
            LogService.Write("MEMBER-ERR", "photo delete failed: " + ex.Message);
        }
    }

    private static void ApplyPin(MemberCard card, string pin)
    {
        byte[] salt = RandomNumberGenerator.GetBytes(16);
        byte[] hash = Rfc2898DeriveBytes.Pbkdf2(pin, salt, PinIterationsDefault, HashAlgorithmName.SHA256, 32);
        card.PinSalt = Convert.ToBase64String(salt);
        card.PinHash = Convert.ToBase64String(hash);
        card.PinIterations = PinIterationsDefault;
    }

    private static void EnsureLoaded()
    {
        lock (_gate)
        {
            if (_loaded) return;
            _loaded = true;

            try
            {
                if (!File.Exists(_path)) return;
                string json = File.ReadAllText(_path);
                var data = JsonSerializer.Deserialize<List<MemberCard>>(json);
                if (data != null) _cards = data;
                LogService.Write("MEMBER", "Loaded " + _cards.Count + " member cards.");
            }
            catch (Exception ex)
            {
                LogService.Write("MEMBER-ERR", "Load failed: " + ex.Message);
                try
                {
                    if (File.Exists(_path)) File.Copy(_path, _path + ".corrupt", true);
                }
                catch
                {
                }
            }
        }
    }

    private static void Save()
    {
        try
        {
            string json;
            lock (_gate)
            {
                json = JsonSerializer.Serialize(_cards, new JsonSerializerOptions { WriteIndented = true });
            }

            string tmp = _path + ".tmp";
            File.WriteAllText(tmp, json);
            File.Move(tmp, _path, true);
        }
        catch (Exception ex)
        {
            LogService.RecordCrash(ex, "MemberCardService.Save");
        }
    }
}