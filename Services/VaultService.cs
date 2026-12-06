using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Windows;

namespace Horizon.Stealth.Services;

public class VaultItem
{
    public string Title { get; set; } = "";
    public string Url { get; set; } = "";
    public string Username { get; set; } = "";
    public string Password { get; set; } = ""; 
    public DateTime DateAdded { get; set; } = DateTime.Now;
}

public static class VaultService
{
    private static List<VaultItem> _items = new();
    private static readonly string _vaultPath = Path.Combine(ConfigService.UserDataRoot, "vault.dat");

    public static event Action? OnUpdated;

    public static bool IsLocked { get; private set; } = false;
    public static IReadOnlyList<VaultItem> Items => _items;

    public static void Initialize()
    {
        Load();
        LogService.Write("VAULT", $"Initialized. Loaded {_items.Count} credentials.");
        VaultSecurity.SessionEnded -= OnSecuritySessionEnded;
        VaultSecurity.SessionEnded += OnSecuritySessionEnded;
        if (VaultSecurity.HasVaultFile)
        {
            _items.Clear();
            IsLocked = true;
            LogService.Write("VAULT", "Encrypted vault found. Locked until authentication.");
        }
        else if (_items.Count > 0)
        {
            SchedulePrompt();
        }
        OnUpdated?.Invoke();
    }

    public static void Add(string url, string user, string pass, string title = "")
    {
        if (IsLocked)
        {
            _ = UnlockThenAddAsync(url, user, pass, title);
            return;
        }

        if (IsDuplicate(url, user)) return;

        _items.Add(new VaultItem { Title = title, Url = url, Username = user, Password = pass });
        Save();
        OnUpdated?.Invoke();
    }

    public static void Remove(VaultItem item)
    {
        if (_items.Contains(item))
        {
            _items.Remove(item);
            Save();
            OnUpdated?.Invoke();
        }
    }

    public static void UpdateItem(VaultItem item, string title, string url, string user, string pass)
    {
        item.Title = title;
        item.Url = url;
        item.Username = user;
        item.Password = pass;
        Save();
        OnUpdated?.Invoke();
    }

    public static void Lock()
    {
        _items.Clear();
        IsLocked = true;
        VaultSecurity.EndSession();
        try { System.Windows.Clipboard.Clear(); } catch { }
        VaultSecurity.EndSession();
        _cards.Clear();
        _ledger.Clear();
        OnUpdated?.Invoke();
    }

    private static Dictionary<string, JsonElement>? _sections;
    private static bool _setupPrompted;

    public static void Unlock() => _ = UnlockAsync();

    public static async Task<bool> UnlockAsync()
    {
        if (!VaultSecurity.HasVaultFile)
        {
            UnlockLegacy();
            return true;
        }

        if (IsLocked) VaultSecurity.EndSession();
        if (!IsLocked && VaultSecurity.IsUnlocked) return true;

        bool ok = await VaultSecurity.UnlockAsync();
        if (!ok) return false;

        var payload = VaultSecurity.ReadPayload();
        if (payload == null)
        {
            VaultSecurity.EndSession();
            return false;
        }

        _items = payload.Passwords ?? new List<VaultItem>();
        _sections = payload.Sections;
        LoadCards();
        LoadLedger();    
        IsLocked = false;
        OnUpdated?.Invoke();
        return true;
    }

    public static async Task<bool> SetupProtectionAsync(Window? owner)
    {
        if (IsLocked || VaultSecurity.HasVaultFile) return false;

        bool ok = await VaultSecurity.SetupAsync(owner, BuildPayload());
        if (!ok) return false;

        TryDeleteLegacyFile();
        OnUpdated?.Invoke();
        return true;
    }

    private static List<CardItem> _cards = new();
    private static bool _cardsLoadFailed;

    public static IReadOnlyList<CardItem> Cards => _cards;

    private static void LoadCards()
    {
        _cards = new List<CardItem>();
        _cardsLoadFailed = false;
        try
        {
            if (_sections != null && _sections.TryGetValue("cards", out var element))
                _cards = JsonSerializer.Deserialize<List<CardItem>>(element.GetRawText()) ?? new List<CardItem>();
        }
        catch (Exception ex)
        {
            _cardsLoadFailed = true;
            LogService.RecordCrash(ex, "VaultService.LoadCards");
        }
    }

    public static async Task<bool> AddCardAsync(CardItem card, Window? owner)
    {
        if (!VaultSecurity.HasVaultFile)
        {
            if (IsLocked) UnlockLegacy();
            if (!await SetupProtectionAsync(owner))
            {
                MessageBox.Show("Cards can only be saved after the vault is protected with Windows Hello or a PIN.", "Horizon Vault");
                return false;
            }
        }
        else if (IsLocked && !await UnlockAsync())
        {
            return false;
        }

        if (_cardsLoadFailed)
        {
            MessageBox.Show("Saved cards could not be read, so new cards cannot be added safely. Check the logs.", "Horizon Vault");
            return false;
        }

        if (_cards.Any(c => c.Number == card.Number))
        {
            MessageBox.Show("This card is already saved.", "Horizon Vault");
            return false;
        }

        if (SettingsService.Current.CvvProtected && !string.IsNullOrEmpty(card.Cvv))
        {
            var cvvKey = await VaultSecurity.GetCvvKeyAsync(owner);
            if (cvvKey == null) return false;
            card.CvvSealed = VaultSecurity.SealCvv(cvvKey, card.Cvv);
            card.Cvv = "";
            CryptographicOperations.ZeroMemory(cvvKey);
        }

        if (!SettingsService.Current.CvvProtected && !SettingsService.Current.CvvPromptShown)
        {
            SettingsService.Current.CvvPromptShown = true;
            SettingsService.Save();
            _ = OfferCvvProtectionAsync(owner);
        }

        _cards.Add(card);
        Save();
        OnUpdated?.Invoke();
        return true;
    }

    public static void UpdateCard(CardItem target, CardItem edited) => _ = UpdateCardAsync(target, edited);

    private static async Task UpdateCardAsync(CardItem target, CardItem edited)
    {
        if (IsLocked || !_cards.Contains(target)) return;

        if (SettingsService.Current.CvvProtected && !string.IsNullOrEmpty(edited.Cvv))
        {
            var owner = System.Windows.Application.Current?.Windows.OfType<Window>().FirstOrDefault(w => w.IsActive);
            var cvvKey = await VaultSecurity.GetCvvKeyAsync(owner);
            if (cvvKey == null) return;
            edited.CvvSealed = VaultSecurity.SealCvv(cvvKey, edited.Cvv);
            edited.Cvv = "";
            CryptographicOperations.ZeroMemory(cvvKey);
        }

        UpdateCardCore(target, edited);
    }

    private static void UpdateCardCore(CardItem target, CardItem edited)
    {
        if (IsLocked || !_cards.Contains(target)) return;

        target.Nickname = edited.Nickname;
        target.Holder = edited.Holder;
        target.Number = edited.Number;
        target.ExpMonth = edited.ExpMonth;
        target.ExpYear = edited.ExpYear;
        target.Cvv = edited.Cvv;
        target.CvvSealed = edited.CvvSealed;
        target.Notes = edited.Notes;
        target.MonthlyLimit = edited.MonthlyLimit;
        Save();
        OnUpdated?.Invoke();
    }

    public static async Task<string?> GetCvvAsync(CardItem card, Window? owner)
    {
        if (!string.IsNullOrEmpty(card.Cvv)) return card.Cvv;
        if (string.IsNullOrEmpty(card.CvvSealed)) return null;

        var key = await VaultSecurity.GetCvvKeyAsync(owner);
        if (key == null) return null;

        string? value = VaultSecurity.UnsealCvv(key, card.CvvSealed);
        CryptographicOperations.ZeroMemory(key);
        return value;
    }

    private static async Task OfferCvvProtectionAsync(Window? owner)
    {
        await Task.Yield();
        var answer = MessageBox.Show(
            "Protect saved CVVs with an extra check?\n\nIf you choose Yes, Horizon asks for Windows Hello or your PIN every time a saved CVV is used. You can change this later in Vault options.",
            "Horizon Vault", MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No);
        if (answer == MessageBoxResult.Yes) await EnableCvvProtectionAsync(owner);
    }

    public static async Task<bool> EnableCvvProtectionAsync(Window? owner)
    {
        if (IsLocked && !await UnlockAsync()) return false;

        var key = await VaultSecurity.CreateCvvProtectionAsync(owner);
        if (key == null) return false;

        foreach (var card in _cards.Where(c => !string.IsNullOrEmpty(c.Cvv)))
        {
            card.CvvSealed = VaultSecurity.SealCvv(key, card.Cvv);
            card.Cvv = "";
        }
        CryptographicOperations.ZeroMemory(key);

        SettingsService.Current.CvvProtected = true;
        SettingsService.Save();
        Save();
        OnUpdated?.Invoke();
        return true;
    }

    public static async Task<bool> DisableCvvProtectionAsync(Window? owner)
    {
        if (IsLocked && !await UnlockAsync()) return false;

        var key = await VaultSecurity.GetCvvKeyAsync(owner);
        if (key == null) return false;

        var plain = new Dictionary<CardItem, string>();
        foreach (var card in _cards.Where(c => !string.IsNullOrEmpty(c.CvvSealed)))
        {
            string? value = VaultSecurity.UnsealCvv(key, card.CvvSealed);
            if (value == null)
            {
                CryptographicOperations.ZeroMemory(key);
                MessageBox.Show("A saved CVV could not be decrypted, so protection was not removed.", "Horizon Vault");
                return false;
            }
            plain[card] = value;
        }
        CryptographicOperations.ZeroMemory(key);

        foreach (var pair in plain)
        {
            pair.Key.Cvv = pair.Value;
            pair.Key.CvvSealed = "";
        }

        VaultSecurity.RemoveCvvProtection();
        SettingsService.Current.CvvProtected = false;
        SettingsService.Save();
        Save();
        OnUpdated?.Invoke();
        return true;
    }

    public static async Task<int> ReconvertLedgerAsync()
    {
        if (IsLocked && !await UnlockAsync()) return 0;
        int changed = await SpendingTracker.ReconvertAsync(_ledger);
        if (changed > 0)
        {
            Save();
            OnUpdated?.Invoke();
        }
        return changed;
    }

    public static void RemoveCard(CardItem card)
    {
        if (IsLocked || !_cards.Remove(card)) return;
        Save();
        OnUpdated?.Invoke();
    }

    private static List<PurchaseRecord> _ledger = new();
    private static bool _ledgerLoadFailed;

    public static IReadOnlyList<PurchaseRecord> Ledger => _ledger;

    private static void LoadLedger()
    {
        _ledger = new List<PurchaseRecord>();
        _ledgerLoadFailed = false;
        try
        {
            if (_sections != null && _sections.TryGetValue("ledger", out var element))
                _ledger = JsonSerializer.Deserialize<List<PurchaseRecord>>(element.GetRawText()) ?? new List<PurchaseRecord>();
        }
        catch (Exception ex)
        {
            _ledgerLoadFailed = true;
            LogService.RecordCrash(ex, "VaultService.LoadLedger");
        }
    }

    public static bool AddPurchase(PurchaseRecord record)
    {
        if (IsLocked || _ledgerLoadFailed || !VaultSecurity.HasVaultFile) return false;
        _ledger.Add(record);
        Save();
        OnUpdated?.Invoke();
        return true;
    }

    public static void UpdatePurchase(PurchaseRecord target, PurchaseRecord edited)
    {
        if (IsLocked || !_ledger.Contains(target)) return;
        target.CardId = edited.CardId;
        target.CardLabel = edited.CardLabel;
        target.Merchant = edited.Merchant;
        target.Host = edited.Host;
        target.Url = edited.Url;
        target.Amount = edited.Amount;
        target.Currency = edited.Currency;
        target.Rate = edited.Rate;
        target.BaseCurrency = edited.BaseCurrency;
        target.Date = edited.Date;
        target.OrderRef = edited.OrderRef;
        target.DetailLines = edited.DetailLines;
        target.IsRefund = edited.IsRefund;
        target.Notes = edited.Notes;
        Save();
        OnUpdated?.Invoke();
    }

    public static void RemovePurchase(PurchaseRecord record)
    {
        if (IsLocked || !_ledger.Remove(record)) return;
        if (!string.IsNullOrEmpty(record.ReceiptId)) SpendingTracker.DeleteReceipt(record.ReceiptId);
        Save();
        OnUpdated?.Invoke();
    }

    public static void CopySensitive(string value, int clearAfterSeconds = 30)
    {
        try
        {
            System.Windows.Clipboard.SetText(value);
            var timer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(clearAfterSeconds) };
            timer.Tick += (_, _) =>
            {
                timer.Stop();
                try
                {
                    if (System.Windows.Clipboard.ContainsText() && System.Windows.Clipboard.GetText() == value)
                        System.Windows.Clipboard.Clear();
                }
                catch
                {
                }
            };
            timer.Start();
        }
        catch
        {
        }
    }

    private static VaultPayload BuildPayload()
    {
        var sections = _sections != null
            ? new Dictionary<string, JsonElement>(_sections)
            : new Dictionary<string, JsonElement>();
        if (!_cardsLoadFailed) sections["cards"] = JsonSerializer.SerializeToElement(_cards);
        if (!_ledgerLoadFailed) sections["ledger"] = JsonSerializer.SerializeToElement(_ledger);
        return new VaultPayload { Passwords = _items, Sections = sections };
    }

    private static async Task UnlockThenAddAsync(string url, string user, string pass, string title)
    {
        if (await UnlockAsync()) Add(url, user, pass, title);
    }

    private static void OnSecuritySessionEnded()
    {
        if (!IsLocked) Lock();
    }

    private static void SchedulePrompt()
    {
        if (_setupPrompted) return;
        _setupPrompted = true;

        _ = Task.Delay(2500).ContinueWith(_ =>
            System.Windows.Application.Current?.Dispatcher.BeginInvoke(new Action(async () =>
            {
                try
                {
                    await SetupProtectionAsync(System.Windows.Application.Current.MainWindow);
                }
                catch (Exception ex)
                {
                    LogService.RecordCrash(ex, "VaultService.SetupPrompt");
                }
            })));
    }

    private static void TryDeleteLegacyFile()
    {
        try
        {
            if (!File.Exists(_vaultPath)) return;
            long length = new FileInfo(_vaultPath).Length;
            File.WriteAllBytes(_vaultPath, RandomNumberGenerator.GetBytes((int)Math.Min(length, int.MaxValue)));
            File.Delete(_vaultPath);
        }
        catch
        {
        }
    }

    private static void UnlockLegacy()
    {
        Load();
        OnUpdated?.Invoke();
    }

    public static void ImportCsv(string filePath)
    {
        try
        {
            var lines = File.ReadAllLines(filePath);
            int count = 0;
            int skipped = 0;
            var csvSplit = new Regex(",(?=(?:[^\"]*\"[^\"]*\")*(?![^\"]*\"))");

            // ── Detect column layout from header row ─────────────────────────
            int titleIdx = -1, urlIdx = 0, userIdx = 1, passIdx = 2;
            int startLine = 0;

            if (lines.Length > 0)
            {
                var hdr = csvSplit.Split(lines[0]).Select(CleanField).ToArray();

                int FindCol(params string[] names)
                {
                    foreach (var n in names)
                        for (int i = 0; i < hdr.Length; i++)
                            if (hdr[i].Equals(n, StringComparison.OrdinalIgnoreCase)) return i;
                    return -1;
                }

                int ti = FindCol("name", "title", "label");
                int ui = FindCol("url", "website", "login_uri", "uri", "origin");
                int un = FindCol("username", "login_username", "user", "email", "login");
                int pw = FindCol("password", "login_password", "pass");

                if (ui >= 0 || pw >= 0) // looks like a named header row
                {
                    titleIdx  = ti >= 0 ? ti  : -1;
                    urlIdx    = ui >= 0 ? ui  : 0;
                    userIdx   = un >= 0 ? un  : 1;
                    passIdx   = pw >= 0 ? pw  : 2;
                    startLine = 1;
                }
            }

            for (int li = startLine; li < lines.Length; li++)
            {
                var parts = csvSplit.Split(lines[li]);
                int need  = Math.Max(urlIdx, Math.Max(userIdx, passIdx));
                if (parts.Length <= need) continue;

                string title = titleIdx >= 0 && titleIdx < parts.Length ? CleanField(parts[titleIdx]) : "";
                string url   = CleanField(parts[urlIdx]);
                string user  = userIdx < parts.Length ? CleanField(parts[userIdx]) : "";
                string pass  = CleanField(parts[passIdx]);

                if (string.IsNullOrEmpty(url) || string.IsNullOrEmpty(pass)) continue;

                if (IsDuplicate(url, user)) { skipped++; continue; }

                _items.Add(new VaultItem { Title = title, Url = url, Username = user, Password = pass });
                count++;
            }

            Save();
            OnUpdated?.Invoke();
            MessageBox.Show($"Import Complete.\n\nNew: {count}\nSkipped (Duplicates): {skipped}", "Horizon Vault");
        }
        catch (Exception ex)
        {
            LogService.RecordCrash(ex, "VaultService.ImportCsv");
            MessageBox.Show("Import failed. Check logs.", "Error");
        }
    }

    public static void ExportCsv(string filePath) => _ = ExportCsvAsync(filePath);

    public static async Task ExportCsvAsync(string filePath)
    {
        if (VaultSecurity.HasVaultFile && !await VaultSecurity.ConfirmIdentityAsync()) return;
        ExportCsvCore(filePath);
    }

    private static void ExportCsvCore(string filePath)
    {
        try
        {
            var sb = new StringBuilder();
            sb.AppendLine("name,url,username,password");
            foreach (var item in _items)
            {
                sb.AppendLine($"\"{EscapeCsv(item.Title)}\",\"{EscapeCsv(item.Url)}\",\"{EscapeCsv(item.Username)}\",\"{EscapeCsv(item.Password)}\"");
            }
            File.WriteAllText(filePath, sb.ToString(), Encoding.UTF8);
            MessageBox.Show($"Successfully exported {_items.Count} credentials.", "Horizon Vault");
        }
        catch (Exception ex)
        {
            LogService.RecordCrash(ex, "VaultService.ExportCsv");
            MessageBox.Show("Export failed. Check logs.", "Error");
        }
    }

    private static bool IsDuplicate(string url, string user)
    {
        return _items.Any(x => x.Url.Equals(url, StringComparison.OrdinalIgnoreCase) && 
                               x.Username.Equals(user, StringComparison.OrdinalIgnoreCase));
    }

    private static string EscapeCsv(string field)
    {
        return (field ?? "").Replace("\"", "\"\"");
    }

    private static string CleanField(string field)
    {
        string cleaned = field.Trim();
        if (cleaned.StartsWith("\"") && cleaned.EndsWith("\""))
        {
            cleaned = cleaned.Substring(1, cleaned.Length - 2);
            cleaned = cleaned.Replace("\"\"", "\"");
        }
        return cleaned;
    }

    private static void Save()
    {
        try
        {
            if (VaultSecurity.HasVaultFile || VaultSecurity.IsUnlocked)
            {
                if (IsLocked || !VaultSecurity.IsUnlocked) return;
                VaultSecurity.WritePayload(BuildPayload());
                return;
            }

            var json = JsonSerializer.Serialize(_items);
            var bytes = Encoding.UTF8.GetBytes(json);
            var encrypted = ProtectedData.Protect(bytes, null, DataProtectionScope.CurrentUser);
            File.WriteAllBytes(_vaultPath, encrypted);
        }
        catch (Exception ex)
        {
            LogService.RecordCrash(ex, "VaultService.Save");
        }
    }

    private static void Load()
    {
        if (!File.Exists(_vaultPath)) return;

        try
        {
            var encrypted = File.ReadAllBytes(_vaultPath);
            var bytes = ProtectedData.Unprotect(encrypted, null, DataProtectionScope.CurrentUser);
            var json = Encoding.UTF8.GetString(bytes);
            
            var data = JsonSerializer.Deserialize<List<VaultItem>>(json);
            if (data != null)
            {
                foreach (var item in data)
                {
                    bool titleLooksLikeUrl = item.Title.StartsWith("http", StringComparison.OrdinalIgnoreCase)
                                         || item.Title.Contains(".")  && !item.Title.Contains(" ");
                    bool urlIsEmpty = string.IsNullOrEmpty(item.Url);
                    bool urlLooksLikeUsername = !string.IsNullOrEmpty(item.Url)
                                             && !item.Url.StartsWith("http", StringComparison.OrdinalIgnoreCase)
                                             && !item.Url.Contains("/");

                    if (titleLooksLikeUrl || urlIsEmpty || urlLooksLikeUsername)
                    {
                        item.Password  = item.Username;
                        item.Username  = item.Url;
                        item.Url       = item.Title;
                        item.Title     = "";
                    }
                }
                _items = data;
                IsLocked = false;
                Save();
            }
        }
        catch (Exception)
        {
            LogService.Write("VAULT-ERR", "Failed to decrypt vault. Data may be corrupt or from another user.");
        }
    }
    
    public static VaultItem? FindMatch(string currentUrl)
    {
        if (Uri.TryCreate(currentUrl, UriKind.Absolute, out var currentUri))
        {
            return _items.FirstOrDefault(x =>
            {
                if (Uri.TryCreate(x.Url, UriKind.Absolute, out var itemUri))
                    return currentUri.Host.EndsWith(itemUri.Host, StringComparison.OrdinalIgnoreCase) ||
                           itemUri.Host.EndsWith(currentUri.Host, StringComparison.OrdinalIgnoreCase);
                return currentUrl.Contains(x.Url, StringComparison.OrdinalIgnoreCase);
            });
        }
        return _items.FirstOrDefault(x => currentUrl.Contains(x.Url, StringComparison.OrdinalIgnoreCase));
    }

    public static void WipeAndImport(string filePath)
    {
        _items.Clear();
        ImportCsv(filePath);
    }
}