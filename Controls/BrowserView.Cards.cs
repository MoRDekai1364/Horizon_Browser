using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using Horizon.Stealth.Services;
using Microsoft.Web.WebView2.Core;

namespace Horizon.Stealth.Controls;

public partial class BrowserView
{
    private sealed class CardFrameInfo
    {
        public CoreWebView2Frame? Frame { get; set; }
        public string Host { get; set; } = "";
        public HashSet<string> Roles { get; } = new();
    }

    private sealed class CardDraft
    {
        public string Number = "";
        public int ExpMonth;
        public int ExpYear;
        public string Cvv = "";
        public string Holder = "";
        public DateTime Utc = DateTime.UtcNow;
    }

    private enum CardBarMode
    {
        Fill,
        Save
    }

    private static readonly string[] CardPspHosts =
    {
        "stripe.com", "stripe.network", "paypal.com", "paypalobjects.com", "braintreegateway.com",
        "braintree-api.com", "adyen.com", "checkout.com", "squareup.com", "squarecdn.com",
        "authorize.net", "worldpay.com", "mollie.com", "klarna.com", "recurly.com", "shopify.com",
        "shopifycs.com", "paddle.com", "2checkout.com", "verifone.com", "nmi.com", "payu.com",
        "epay.bg", "borica.bg", "paysafe.com", "sumup.com", "bluesnap.com", "cybersource.com",
        "razorpay.com", "mercadopago.com", "nuvei.com"
    };

    private readonly object _cardTopKey = new();
    private readonly Dictionary<object, CardFrameInfo> _cardFrames = new();
    private CardDraft? _cardDraft;
    private DispatcherTimer? _cardSaveTimer;
    private CardBarMode _cardBarMode = CardBarMode.Fill;
    private bool _cardUiWired;
    private bool _cardBusy;
    private string? _lastFilledCardId;
    private DateTime _lastFilledCardUtc;

    private void InitializeCardAutofill()
    {
        var core = MainWebView.CoreWebView2;
        core.FrameCreated += (_, e) => RegisterCardFrame(e.Frame);
        core.NavigationStarting += (_, _) => Dispatcher.BeginInvoke(new Action(ResetCardState));
        core.NavigationCompleted += (_, _) => Dispatcher.BeginInvoke(new Action(() =>
        {
            CardLog("nav completed, host=" + CurrentTopHost() + ", draft=" + (_cardDraft != null));
            if (_cardDraft != null) ScheduleCardSaveOffer();
        }));

        if (_cardUiWired) return;
        _cardUiWired = true;
        CardBarPrimaryBtn.Click += (_, _) => _ = OnCardBarPrimaryAsync();
        CardBarSecondaryBtn.Click += (_, _) => NeverSaveCardsForSite();
        CardBarTertiaryBtn.Click += (_, _) => DisableCardSaveOffers();
        CardBarDismissBtn.Click += (_, _) => HideCardBar();
    }

    private static void CardLog(string message) => LogService.Write("Cards", message);

    private void RegisterCardFrame(CoreWebView2Frame frame)
    {
        CardLog("frame registered, name=" + frame.Name);
        frame.WebMessageReceived += (_, e) =>
        {
            try
            {
                var obj = JsonSerializer.Deserialize<JsonElement>(e.WebMessageAsJson);
                if (obj.ValueKind != JsonValueKind.Object) return;
                string? type = obj.TryGetProperty("type", out var t) ? t.GetString() : null;
                if (type == null || !type.StartsWith("card_")) return;
                string source = e.Source;
                Dispatcher.BeginInvoke(new Action(() => HandleCardMessage(frame, obj, source)));
            }
            catch
            {
            }
        };

        frame.Destroyed += (_, _) => Dispatcher.BeginInvoke(new Action(() =>
        {
            _cardFrames.Remove(frame);
            RefreshCardBar();
        }));
    }

    private void HandleCardMessage(CoreWebView2Frame? frame, JsonElement obj, string source)
    {
        string type = obj.TryGetProperty("type", out var t) ? t.GetString() ?? "" : "";
        string host = HostOf(source);
        CardLog("msg " + type + ", fromFrame=" + (frame != null) + ", host=" + host);

        if (type == "card_fields")
        {
            object key = (object?)frame ?? _cardTopKey;
            var roles = new HashSet<string>();
            if (obj.TryGetProperty("roles", out var arr) && arr.ValueKind == JsonValueKind.Array)
            {
                foreach (var r in arr.EnumerateArray())
                {
                    string? role = r.GetString();
                    if (role == "number" || role == "exp" || role == "expMonth" || role == "expYear" || role == "cvv" || role == "name")
                        roles.Add(role);
                }
            }

            if (roles.Count == 0)
            {
                _cardFrames.Remove(key);
            }
            else
            {
                if (!_cardFrames.TryGetValue(key, out var info))
                {
                    info = new CardFrameInfo { Frame = frame };
                    _cardFrames[key] = info;
                }
                info.Host = host;
                info.Roles.Clear();
                foreach (var role in roles) info.Roles.Add(role);
            }

            CardLog("fields roles=[" + string.Join(",", roles) + "], trackedFrames=" + _cardFrames.Count);
            RefreshCardBar();
            return;
        }

        if (type == "card_capture")
        {
            MergeCardDraft(obj);
            CardLog("capture merged, hasNumber=" + (_cardDraft != null && _cardDraft.Number.Length > 0) +
                    ", expMonth=" + (_cardDraft?.ExpMonth ?? 0) + ", hasCvv=" + (_cardDraft != null && _cardDraft.Cvv.Length > 0));
            ScheduleCardSaveOffer();
        }
    }

    private void MergeCardDraft(JsonElement obj)
    {
        _cardDraft ??= new CardDraft();

        if (obj.TryGetProperty("number", out var n) && n.ValueKind == JsonValueKind.String)
        {
            string digits = CardBrand.Digits(n.GetString());
            if (digits.Length >= 12 && digits.Length <= 19 && CardBrand.IsValidLuhn(digits))
                _cardDraft.Number = digits;
        }

        if (obj.TryGetProperty("exp", out var exp) && exp.ValueKind == JsonValueKind.String)
        {
            var parsed = ParseCardExpiry(exp.GetString());
            if (parsed != null)
            {
                _cardDraft.ExpMonth = parsed.Value.Month;
                _cardDraft.ExpYear = parsed.Value.Year;
            }
        }

        if (obj.TryGetProperty("expMonth", out var em) && em.ValueKind == JsonValueKind.String &&
            int.TryParse(CardBrand.Digits(em.GetString()), out int month) && month >= 1 && month <= 12)
        {
            _cardDraft.ExpMonth = month;
        }

        if (obj.TryGetProperty("expYear", out var ey) && ey.ValueKind == JsonValueKind.String &&
            int.TryParse(CardBrand.Digits(ey.GetString()), out int year))
        {
            if (year < 100) year += 2000;
            if (year >= 2000 && year <= 2100) _cardDraft.ExpYear = year;
        }

        if (obj.TryGetProperty("cvv", out var cv) && cv.ValueKind == JsonValueKind.String)
        {
            string cvv = CardBrand.Digits(cv.GetString());
            if (cvv.Length >= 3 && cvv.Length <= 4) _cardDraft.Cvv = cvv;
        }

        if (obj.TryGetProperty("name", out var nm) && nm.ValueKind == JsonValueKind.String)
        {
            string holder = (nm.GetString() ?? "").Trim();
            if (holder.Length > 0 && holder.Length <= 60) _cardDraft.Holder = holder;
        }

        _cardDraft.Utc = DateTime.UtcNow;
    }

    private static (int Month, int Year)? ParseCardExpiry(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;

        int month;
        int year;
        string digits = CardBrand.Digits(text);

        if (text.Contains('/'))
        {
            var parts = text.Split('/');
            if (parts.Length < 2) return null;
            if (!int.TryParse(CardBrand.Digits(parts[0]), out month)) return null;
            if (!int.TryParse(CardBrand.Digits(parts[1]), out year)) return null;
        }
        else if (digits.Length == 4)
        {
            month = int.Parse(digits.Substring(0, 2));
            year = int.Parse(digits.Substring(2, 2));
        }
        else if (digits.Length == 6)
        {
            month = int.Parse(digits.Substring(0, 2));
            year = int.Parse(digits.Substring(2, 4));
        }
        else
        {
            return null;
        }

        if (year < 100) year += 2000;
        if (month < 1 || month > 12 || year < 2000 || year > 2100) return null;
        return (month, year);
    }

    private void ScheduleCardSaveOffer()
    {
        _cardSaveTimer ??= new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(1200) };
        _cardSaveTimer.Stop();
        _cardSaveTimer.Tick -= OnCardSaveTimer;
        _cardSaveTimer.Tick += OnCardSaveTimer;
        _cardSaveTimer.Start();
    }

    private void OnCardSaveTimer(object? sender, EventArgs e)
    {
        _cardSaveTimer?.Stop();
        TryOfferSaveCard();
    }

    private void TryOfferSaveCard()
    {
        var draft = _cardDraft;
        if (draft == null || draft.Number.Length == 0)
        {
            CardLog("offer skipped: no draft number");
            return;
        }

        if (!SettingsService.Current.CardSaveOffersEnabled)
        {
            CardLog("offer skipped: disabled in settings");
            _cardDraft = null;
            return;
        }

        string host = CurrentTopHost();
        if (host.Length == 0 || !IsHttpsPage())
        {
            CardLog("offer skipped: host/https, host=" + host);
            return;
        }
        if (SettingsService.Current.CardNeverSaveHosts.Contains(host, StringComparer.OrdinalIgnoreCase))
        {
            CardLog("offer skipped: never-save host " + host);
            return;
        }
        if (VaultService.Cards.Any(c => c.Number == draft.Number))
        {
            CardLog("offer skipped: card already in vault");
            return;
        }
        CardLog("offer shown, host=" + host);

        string last4 = draft.Number.Substring(draft.Number.Length - 4);
        _cardBarMode = CardBarMode.Save;
        CardBarText.Text = "\U0001F4B3  Save " + CardBrand.Detect(draft.Number) + " \u2022\u2022\u2022\u2022 " + last4 + " to Vault?";
        CardBarPrimaryBtn.Content = "Save card";
        CardBarSecondaryBtn.Visibility = Visibility.Visible;
        CardBarTertiaryBtn.Visibility = Visibility.Visible;
        CardBar.Visibility = Visibility.Visible;
    }

    private void RefreshCardBar()
    {
        if (_cardBarMode == CardBarMode.Save && CardBar.Visibility == Visibility.Visible) return;

        bool hasNumber = _cardFrames.Values.Any(f => f.Roles.Contains("number"));
        bool hasVault = VaultSecurity.HasVaultFile || VaultService.Cards.Count > 0;
        if (!hasNumber || !hasVault || !IsHttpsPage())
        {
            CardBar.Visibility = Visibility.Collapsed;
            return;
        }

        _cardBarMode = CardBarMode.Fill;
        CardBarText.Text = "\U0001F4B3  Fill a saved card on " + CurrentTopHost() + "?";
        CardBarPrimaryBtn.Content = "Fill card...";
        CardBarSecondaryBtn.Visibility = Visibility.Collapsed;
        CardBarTertiaryBtn.Visibility = Visibility.Collapsed;
        CardBar.Visibility = Visibility.Visible;
    }

    private void HideCardBar()
    {
        CardBar.Visibility = Visibility.Collapsed;
        CardBarTertiaryBtn.Visibility = Visibility.Collapsed;
        if (_cardBarMode == CardBarMode.Save) _cardDraft = null;
        _cardBarMode = CardBarMode.Fill;
    }

    private void ResetCardState()
    {
        _cardFrames.Clear();
        if (_cardDraft != null && (_cardDraft.Number.Length == 0 || (DateTime.UtcNow - _cardDraft.Utc).TotalSeconds > 90))
            _cardDraft = null;
        _cardSaveTimer?.Stop();
        CardBar.Visibility = Visibility.Collapsed;
        _cardBarMode = CardBarMode.Fill;
    }

    private void NeverSaveCardsForSite()
    {
        string host = CurrentTopHost();
        if (host.Length > 0 && !SettingsService.Current.CardNeverSaveHosts.Contains(host, StringComparer.OrdinalIgnoreCase))
        {
            SettingsService.Current.CardNeverSaveHosts.Add(host);
            SettingsService.Save();
        }
        HideCardBar();
    }

    private void DisableCardSaveOffers()
    {
        SettingsService.Current.CardSaveOffersEnabled = false;
        SettingsService.Save();
        _cardDraft = null;
        HideCardBar();
    }

    private async Task OnCardBarPrimaryAsync()
    {
        if (_cardBusy) return;
        _cardBusy = true;
        try
        {
            if (_cardBarMode == CardBarMode.Save) await CommitSaveCardAsync();
            else await FillCardAsync();
        }
        catch (Exception ex)
        {
            LogService.RecordCrash(ex, "BrowserView.Cards");
        }
        finally
        {
            _cardBusy = false;
        }
    }

    private async Task CommitSaveCardAsync()
    {
        var draft = _cardDraft;
        if (draft == null) return;

        var card = new CardItem
        {
            Number = draft.Number,
            ExpMonth = draft.ExpMonth,
            ExpYear = draft.ExpYear,
            Cvv = draft.Cvv,
            Holder = draft.Holder,
            Nickname = ""
        };

        bool saved = await VaultService.AddCardAsync(card, Window.GetWindow(this));
        if (saved)
        {
            _cardDraft = null;
            HideCardBar();
        }
    }

    private async Task FillCardAsync()
    {
        var owner = Window.GetWindow(this);

        if (!IsHttpsPage())
        {
            System.Windows.MessageBox.Show(owner, "Cards are only filled on secure (HTTPS) pages.", "Horizon Vault");
            return;
        }

        bool wasLocked = VaultService.IsLocked;
        if (wasLocked && !await VaultService.UnlockAsync()) return;
        if (wasLocked)
        {
            owner?.Activate();
            await Task.Delay(250);
        }

        var cards = VaultService.Cards.ToList();
        if (cards.Count == 0)
        {
            System.Windows.MessageBox.Show(owner, "No saved cards yet. Add one in Passwords > Cards.", "Horizon Vault");
            return;
        }

        var card = await PickCardAsync(cards);
        if (card == null) return;
        if (!await CheckSpendingLimitAsync(card, owner)) return;

        if (card.IsExpired &&
            System.Windows.MessageBox.Show(owner, "This card expired on " + card.ExpiryDisplay + ". Fill it anyway?", "Horizon Vault",
                MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) != MessageBoxResult.Yes)
            return;

        string topHost = CurrentTopHost();
        var unknown = _cardFrames.Values
            .Select(f => f.Host)
            .Where(h => h.Length > 0 && !IsTrustedCardHost(h, topHost))
            .Distinct()
            .ToList();
        if (unknown.Count > 0 &&
            System.Windows.MessageBox.Show(owner,
                "The card fields on this page are hosted by " + string.Join(", ", unknown) + ", which is not " + topHost + " or a known payment provider.\n\nFill anyway?",
                "Horizon Vault", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) != MessageBoxResult.Yes)
            return;

        string? cvvValue = null;
        if (_cardFrames.Values.Any(f => f.Roles.Contains("cvv")))
            cvvValue = await VaultService.GetCvvAsync(card, owner);

        int filled = 0;
        foreach (var info in _cardFrames.Values.ToList())
        {
            string script = "window.__hzFillCard&&window.__hzFillCard(" + BuildCardFillPayload(card, info.Roles, cvvValue) + ")";
            string result = info.Frame != null
                ? await info.Frame.ExecuteScriptAsync(script)
                : await MainWebView.CoreWebView2.ExecuteScriptAsync(script);
            if (int.TryParse(result, out int count)) filled += count;
        }

        _lastFilledCardId = card.Id;
        _lastFilledCardUtc = DateTime.UtcNow;
        HideCardBar();

        if (filled == 0)
            System.Windows.MessageBox.Show(owner, "No card fields could be filled on this page.", "Horizon Vault");
    }

    private Task<CardItem?> PickCardAsync(List<CardItem> cards)
    {
        var completion = new TaskCompletionSource<CardItem?>();
        var menu = new ContextMenu
        {
            StaysOpen = false,
            PlacementTarget = CardBarPrimaryBtn,
            Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom
        };
        if (TryFindResource("HeaderContextMenuStyle") is Style style) menu.Style = style;

        foreach (var c in cards)
        {
            var card = c;
            var item = new MenuItem
            {
                Header = card.DisplayTitle + "   \u2022\u2022\u2022\u2022 " + card.Last4 + "   " + card.ExpiryDisplay
            };
            item.Click += (_, _) => completion.TrySetResult(card);
            menu.Items.Add(item);
        }

        var opened = DateTime.UtcNow;
        bool retried = false;
        menu.Closed += (_, _) => Dispatcher.BeginInvoke(new Action(() =>
        {
            if (completion.Task.IsCompleted) return;
            if (!retried && (DateTime.UtcNow - opened).TotalMilliseconds < 500)
            {
                retried = true;
                opened = DateTime.UtcNow;
                CardLog("picker closed instantly, reopening");
                menu.IsOpen = true;
                return;
            }
            completion.TrySetResult(null);
        }), DispatcherPriority.Background);
        menu.IsOpen = true;
        return completion.Task;
    }

    private static string BuildCardFillPayload(CardItem card, HashSet<string> roles, string? cvv)
    {
        var data = new Dictionary<string, string>();
        if (roles.Contains("number")) data["number"] = CardBrand.Digits(card.Number);
        if (roles.Contains("name") && !string.IsNullOrWhiteSpace(card.Holder)) data["name"] = card.Holder;
        if (roles.Contains("cvv") && !string.IsNullOrEmpty(cvv)) data["cvv"] = cvv;
        if (roles.Contains("exp") || roles.Contains("expMonth") || roles.Contains("expYear"))
        {
            data["month"] = card.ExpMonth.ToString("00");
            data["year4"] = card.ExpYear.ToString("0000");
            data["year2"] = (card.ExpYear % 100).ToString("00");
        }
        return JsonSerializer.Serialize(data);
    }

    private static string HostOf(string? url)
    {
        return Uri.TryCreate(url, UriKind.Absolute, out var uri) ? uri.Host.ToLowerInvariant() : "";
    }

    private string CurrentTopHost() => HostOf(MainWebView.Source?.ToString());

    private bool IsHttpsPage()
    {
        return string.Equals(MainWebView.Source?.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase);
    }

    private static bool IsTrustedCardHost(string host, string topHost)
    {
        if (topHost.Length > 0 && (host == topHost || host.EndsWith("." + topHost) || topHost.EndsWith("." + host))) return true;
        foreach (var psp in CardPspHosts)
        {
            if (host == psp || host.EndsWith("." + psp)) return true;
        }
        return false;
    }
}