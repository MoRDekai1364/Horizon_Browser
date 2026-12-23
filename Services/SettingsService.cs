using System;
using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;

namespace Horizon.Stealth.Services;

public class PinItem
{
    public string Name { get; set; } = "New Pin";
    public string Url { get; set; } = "";
    public string Category { get; set; } = "";
    public string IconPath  { get; set; } = "";
    public int OpenCount { get; set; } = 0;
    public DateTime LastOpened { get; set; } = DateTime.MinValue;
    public string IconEmoji { get; set; } = "";   // e.g. "🎮", "💼" — overrides image if set
    
    public override string ToString() => Name; 
}

public class FluxItem
{
    public string Id { get; set; } = Guid.NewGuid().ToString();
    public string FileName { get; set; } = "";
    public string FilePath { get; set; } = "";
    public long TotalBytes { get; set; } = 0;
    public long ReceivedBytes { get; set; } = 0;
    public string State { get; set; } = "STAGING"; 
    public bool IsExpanded { get; set; } = false;
}

public class GoogleBrowserAccount
{
    public string Email     { get; set; } = "";
    public string Name      { get; set; } = "";
    public string AvatarUrl { get; set; } = "";
}

public class AccountContainerProfile
{
    public string Id          { get; set; } = Guid.NewGuid().ToString("N")[..8];
    public string Email       { get; set; } = "";
    public string DisplayName { get; set; } = "";
    public string Provider    { get; set; } = "Google";
    public string ColorHex    { get; set; } = "#4285F4";
    public string ContainerId => "acct_" + System.Text.RegularExpressions.Regex.Replace(Email.ToLowerInvariant(), @"[^a-z0-9]", "_");
}

public static class SettingsService
{
    private static string _folder => ConfigService.UserDataRoot;
    private static string _path => Path.Combine(_folder, "config.json");

    public static SettingsData Current { get; private set; } = DefaultSettingsService.Apply(new SettingsData());

    public const int CurrentConfigVersion = 6;

    private static SettingsData? ReadFile(string path)
    {
        try
        {
            if (!File.Exists(path)) return null;
            return CompatJson.Deserialize<SettingsData>(File.ReadAllText(path), () => DefaultSettingsService.Apply(new SettingsData()));
        }
        catch
        {
            return null;
        }
    }

    private static void PreserveCorrupt()
    {
        try
        {
            string stamp = DateTime.Now.ToString("yyyyMMdd_HHmmss");
            File.Copy(_path, Path.Combine(_folder, $"config.corrupt_{stamp}.json"), true);
        }
        catch { }
    }

    private static void Migrate(SettingsData data)
    {
        if (data.DismissedInstallationPaths == null)
        {
            data.DismissedInstallationPaths = new List<string>();
        }

        if (string.IsNullOrWhiteSpace(data.AppLanguage))
        {
            data.AppLanguage = "en";
        }
        if (string.Equals(data.SearchEngine, "AlohFind", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(data.SearchEngine, "AlohaFind", StringComparison.OrdinalIgnoreCase) ||
            (data.SearchEngineUrl?.Contains("alohafind.com", StringComparison.OrdinalIgnoreCase) ?? false))
        {
            data.SearchEngine = "Startpage";
            data.SearchEngineUrl = "https://www.startpage.com/sp/search?query={query}";
        }

        if (data.ConfigVersion > CurrentConfigVersion) return;
        if (data.ConfigVersion < 3)
        {
            data.HomeShowRightColumn = false;
            data.HomeRightColumnFavorites = true;
            data.HomeRightColumnBookmarks = true;
        }
        if (data.ConfigVersion < 4)
        {
            data.AppLanguage = "en";
        }
        if (data.ConfigVersion < 5)
        {
            if (data.NarrowWindowThresholdPx <= 600)
                data.NarrowWindowThresholdPx = 700;
        }
        if (data.ConfigVersion < 6)
        {
            MediaSelectionSync.MapLegacy(data);
        }
        MediaSelectionSync.Normalize(data);
        data.ConfigVersion = CurrentConfigVersion;
    }

    public static void Load()
    {
        try
        {
            if (!Directory.Exists(_folder)) Directory.CreateDirectory(_folder);

            var data = SafeFile.Load(_path, text => CompatJson.Deserialize<SettingsData>(text, () => DefaultSettingsService.Apply(new SettingsData())));
            if (data != null)
            {
                Current = data;
            }
            else
            {
                Current = DefaultSettingsService.Apply(new SettingsData());
                if (!File.Exists(_path)) Save();
            }
        }
        catch (Exception ex)
        {
            Current = DefaultSettingsService.Apply(new SettingsData());
            LogService.RecordCrash(ex, "Settings Load");
        }

        Migrate(Current);
        MediaSelectionSync.Attach();
        LogService.DebugEnabled = Current.DebugLogging;

        // v2 migration: old default (1270) was nearly identical to the default window width
        // (1280). Any saved value ≥ 1000 was the broken value — reset to the correct default.
        if (Current.NarrowWindowThresholdPx >= 1000)
            Current.NarrowWindowThresholdPx = 700;
    }

    // Shared source of truth for the built-in engines, so SettingsWindow and HomePageView
    // never fall out of sync. Mirrors the ComboBoxItems in SettingsWindow.xaml (CboSearch).
    public static readonly List<SearchEngineEntry> BuiltInSearchEngines = new()
    {
        new SearchEngineEntry { Name = "Startpage",   Url = "https://www.startpage.com/sp/search?query={query}",   BuiltIn = true },
        new SearchEngineEntry { Name = "DuckDuckGo",  Url = "https://duckduckgo.com/?q={query}",         BuiltIn = true },
        new SearchEngineEntry { Name = "Google",      Url = "https://www.google.com/search?q={query}",  BuiltIn = true },
        new SearchEngineEntry { Name = "Bing",        Url = "https://www.bing.com/search?q={query}",    BuiltIn = true },
        new SearchEngineEntry { Name = "Brave",       Url = "https://search.brave.com/search?q={query}", BuiltIn = true },
        new SearchEngineEntry { Name = "Ecosia",      Url = "https://www.ecosia.org/search?q={query}",  BuiltIn = true },
    };

    private static readonly HashSet<string> AlwaysKeepProperties = new(StringComparer.OrdinalIgnoreCase)
    {
        "ConfigVersion", "ExtraData", "VpnRelayPort"
    };

    private static readonly HashSet<string> DataProperties = new(StringComparer.OrdinalIgnoreCase)
    {
        "ClaudeApiKey", "ChatGptApiKey", "GeminiApiKey",
        "GoogleClientId", "GoogleClientSecret", "MicrosoftClientId",
        "GoogleOAuthToken", "MicrosoftOAuthToken", "SyncAccounts",
        "DefaultGoogleAccountEmail", "GoogleAccountOrder", "GoogleBrowserAccounts",
        "AccountSwitcherButtonX", "AccountSwitcherButtonY",
        "PinnedUrls", "LastSessionUrls", "SavedHomepages", "CustomSearchEngines",
        "SavedLayoutSets", "ActiveLayoutSetId", "PinnedFsLocations",
        "WidgetNotes", "WidgetNoteTabs", "WidgetWeatherCity", "WeatherFavoriteCities",
        "VpnActiveProfileId", "NextDnsId", "PendingUpdateInstallerPath",
        "WallpaperCustomList", "WallpaperFolderPath",
        "StartupVideoCustomList", "HomeVisualizerWebsites",
        "WallpaperSelection", "StartupVideoSelection", "MediaSourcePaths"
    };

    public static int ResetSettingsOnly()
    {
        return ResetToDefaults(wipeData: false);
    }

    public static int ResetBrowserDataOnly()
    {
        var fresh = DefaultSettingsService.Apply(new SettingsData());
        var target = Current;
        int changed = 0;

        var props = typeof(SettingsData).GetProperties(BindingFlags.Public | BindingFlags.Instance)
            .Where(p => p.CanRead && p.CanWrite && p.GetIndexParameters().Length == 0);

        foreach (var p in props)
        {
            if (AlwaysKeepProperties.Contains(p.Name)) continue;
            if (!DataProperties.Contains(p.Name)) continue;
            try
            {
                p.SetValue(target, p.GetValue(fresh));
                changed++;
            }
            catch (Exception ex)
            {
                LogService.Write("SETTINGS", $"Reset data skipped '{p.Name}': {ex.Message}");
            }
        }

        Save();

        try { HistoryService.Clear(); } catch (Exception ex) { LogService.RecordCrash(ex, "SettingsService.ResetData.History"); }
        try { BookmarkService.Clear(); } catch (Exception ex) { LogService.RecordCrash(ex, "SettingsService.ResetData.Bookmarks"); }

        LogService.Write("SETTINGS", $"ResetBrowserDataOnly done. Data properties reset={changed}");
        return changed;
    }

    public static int ResetToDefaults(bool wipeData)
    {
        var fresh = DefaultSettingsService.Apply(new SettingsData());
        var target = Current;
        int changed = 0;

        var props = typeof(SettingsData).GetProperties(BindingFlags.Public | BindingFlags.Instance)
            .Where(p => p.CanRead && p.CanWrite && p.GetIndexParameters().Length == 0);

        foreach (var p in props)
        {
            if (AlwaysKeepProperties.Contains(p.Name)) continue;
            if (!wipeData && DataProperties.Contains(p.Name)) continue;
            try
            {
                p.SetValue(target, p.GetValue(fresh));
                changed++;
            }
            catch (Exception ex)
            {
                LogService.Write("SETTINGS", $"Reset skipped '{p.Name}': {ex.Message}");
            }
        }

        Save();
        LogService.Write("SETTINGS", $"ResetToDefaults done. WipeData={wipeData}, properties reset={changed}");
        return changed;
    }

    public static List<AccountContainerProfile> GetAvailableAccountProfiles()
    {
        var result = new List<AccountContainerProfile>();
        var seenEmails = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var p in Current.AccountProfiles)
        {
            if (!string.IsNullOrWhiteSpace(p.Email) && seenEmails.Add(p.Email))
                result.Add(p);
        }

        foreach (var ga in Current.GoogleBrowserAccounts)
        {
            if (!string.IsNullOrWhiteSpace(ga.Email) && seenEmails.Add(ga.Email))
            {
                result.Add(new AccountContainerProfile
                {
                    Email = ga.Email,
                    DisplayName = string.IsNullOrWhiteSpace(ga.Name) ? ga.Email : ga.Name,
                    Provider = "Google",
                    ColorHex = "#4285F4"
                });
            }
        }

        foreach (var sa in Current.SyncAccounts)
        {
            if (!string.IsNullOrWhiteSpace(sa.Email) && seenEmails.Add(sa.Email))
            {
                result.Add(new AccountContainerProfile
                {
                    Email = sa.Email,
                    DisplayName = string.IsNullOrWhiteSpace(sa.DisplayName) ? sa.Email : sa.DisplayName,
                    Provider = string.IsNullOrWhiteSpace(sa.Provider) ? "Microsoft" : sa.Provider,
                    ColorHex = string.Equals(sa.Provider, "Microsoft", StringComparison.OrdinalIgnoreCase) ? "#00A4EF" : "#4285F4"
                });
            }
        }

        return result;
    }

    public static void Save()
    {
        LogService.DebugEnabled = Current.DebugLogging;
        try
        {
            var options = new JsonSerializerOptions { WriteIndented = true };
            var json = JsonSerializer.Serialize(Current, options);
            SafeFile.WriteJson(_path, json);
        }
        catch (Exception ex)
        {
            LogService.RecordCrash(ex, "Settings Save");
        }
    }
}

public class SearchEngineEntry
{
    public string Name { get; set; } = "";
    public string Url { get; set; } = "";
    public bool BuiltIn { get; set; } = false;
}

public class WidgetPosition
{
    public string WidgetId { get; set; } = "";
    public int Row { get; set; } = 0;
    public int Column { get; set; } = 0;
    public int RowSpan { get; set; } = 1;
    public int ColumnSpan { get; set; } = 1;
}

public class LayoutProfile
{
    public List<WidgetPosition> Widgets { get; set; } = new();
}

public class LayoutSet
{
    public string Id { get; set; } = Guid.NewGuid().ToString();
    public string Name { get; set; } = "Default Layout";
    public LayoutProfile NormalLayout { get; set; } = new();
    public LayoutProfile InactivityLayout { get; set; } = new();
}

public class SettingsData
{
    public int ConfigVersion { get; set; } = 2;

    [JsonExtensionData]
    public Dictionary<string, JsonElement>? ExtraData { get; set; }

    public List<LayoutSet> SavedLayoutSets { get; set; } = new();
    public string ActiveLayoutSetId { get; set; } = "";
    public string HomePage         { get; set; } = "horizon://home";
    public string SearchEngine     { get; set; } = "Startpage";
    public string SearchEngineUrl  { get; set; } = "https://www.startpage.com/sp/search?query={query}";
    public List<SearchEngineEntry> CustomSearchEngines { get; set; } = new();

    public List<PinItem> PinnedUrls { get; set; } = new();
    public List<string> PermanentPinnedTabUrls { get; set; } = new();
    public List<string> LastSessionUrls { get; set; } = new();
    public List<string> SavedHomepages { get; set; } = new();
    
    public string Theme { get; set; } = "Horizon";
    public string BackgroundImage { get; set; } = ""; 
    public double BackgroundOpacity { get; set; } = 1.0;
    public string WeatherLayoutMode { get; set; } = "Auto"; 

    public string       WallpaperMode        { get; set; } = "Random";
    public string       WallpaperFileName    { get; set; } = "";
    public List<string> WallpaperCustomList  { get; set; } = new();
    public string       WallpaperOrder       { get; set; } = "Sequential";
    public int          WallpaperCustomIndex { get; set; } = -1;
    public string       WallpaperFolderPath  { get; set; } = "";
    public bool         DismissedAllInstallationPrompts { get; set; } = false;
    public bool         HomeLiveWallpaperEnabled { get; set; } = false;
    public string       HomeLiveWallpaperPath    { get; set; } = "";

    // ── Media manager model (config v6). The legacy Wallpaper* fields above stay for the old UI until Phase 6. ──
    // "Single" | "Selection" | "Collection"
    public string         WallpaperSource           { get; set; } = "Collection";
    // Collection mode: folder name, "" = loose files in the library root
    public string         WallpaperActiveCollection { get; set; } = "";
    public MediaRef       WallpaperSingle           { get; set; } = new();
    public List<MediaRef> WallpaperSelection        { get; set; } = new();
    // "Random" | "Sequential" - used by Collection and Selection
    public string         WallpaperPlayOrder        { get; set; } = "Random";
    public int            WallpaperPlayIndex        { get; set; } = -1;

    // Shared by wallpapers and startup videos. Default false: files are copied and the source path is forgotten.
    public bool                       MediaRememberSourcePaths { get; set; } = false;
    // true = wallpapers come from the media library (collections). false = the old folder-based code, kept only as a fallback.
    public bool UseMediaLibrary { get; set; } = true;

    // Only filled while the option above is on. Key = "W:Collection/File" or "V:Collection/File".
    public Dictionary<string, string> MediaSourcePaths         { get; set; } = new();

    public bool HomeShowClockWeatherSection { get; set; } = true;
    public bool HomeShowSearchSection       { get; set; } = true;

    public bool HomeShowClock           { get; set; } = true;
    public bool HomeShowWeather         { get; set; } = true;
    public bool HomeShowMediaWidget     { get; set; } = true;
    public bool HomeShowCalendarWidget  { get; set; } = true;
    public bool HomeShowDownloadsWidget { get; set; } = true; 
    public bool HomeShowFavoritesWidget { get; set; } = true;
    public bool HomeShowBookmarksWidget { get; set; } = true; 
    public bool HomeShowBatteryWidget   { get; set; } = true; 
    public bool HomeShowVpnAdBlockWidget { get; set; } = true;
    public bool HomeShowRightColumn { get; set; } = false;
    public bool HomeRightColumnFavorites { get; set; } = true;
    public bool HomeRightColumnBookmarks { get; set; } = true; 

    public string HomePageTheme { get; set; } = "Default";
    public string HomeGroupStyle { get; set; } = "Folder";
    public string HomeBookmarkGrouping { get; set; } = "Domain";
    public int HomeFavoriteRows { get; set; } = 2;
    public int HomeBookmarkRows { get; set; } = 2;
    public int HomeFolderThreshold { get; set; } = 30;
    public string HomeSearchMode { get; set; } = "Search";
    public string HomeFolderOpenMode { get; set; } = "Popup";
    public string HomeWidgetBoardConfigJson { get; set; } = "";
    public string HomeWidgetNotesText { get; set; } = "";
    public bool   TikTokAutoplayOnLoad { get; set; } = false;
    public bool   FingerprintSpoofEnabled { get; set; } = true;
    public bool   FingerprintWorkerCoverageEnabled { get; set; } = false;
    public bool   RelaxSameSiteCookies { get; set; } = false;
    public List<string> FavoriteFolders { get; set; } = new();
    public List<string> BookmarkFolders { get; set; } = new();
    public List<string> PinnedUtilityIds { get; set; } = new();
    public List<string> HeaderContextUtilityIds { get; set; } = new();
    public List<string> HomepageWidgetUtilityIds { get; set; } = new();
    public List<string> PinnedHeaderExtensionIds { get; set; } = new();
    public List<string> PinnedHeaderStackExtensionIds { get; set; } = new();
    public List<string> PinnedHomepageExtensionIds { get; set; } = new();

    public bool   HomeAdaptiveColorsEnabled { get; set; } = true;
    public double HomeTintStrength           { get; set; } = 30.0;
    public bool DisableBlurEffects           { get; set; } = false;
    public bool TabSwitcherGridMode          { get; set; } = false;
    public bool CompactTabsEnabled           { get; set; } = true;
    public bool RouteTabLinksToWebApps       { get; set; } = false;
    public string PinnedTabMode              { get; set; } = "Hybrid";
    public int PinnedTabStackThreshold       { get; set; } = 3;
    public string TabPreviewMode             { get; set; } = "Snapshot";
    public bool ShowFullscreenOverlay        { get; set; } = true;
    public bool ShowSplitViewOverlay         { get; set; } = true;
    public Dictionary<string, bool> ExtensionShortcutPermissions { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    public int  SplitViewPickMode            { get; set; } = 1;
    public double SplitViewRatio             { get; set; } = 0.5;
    public Dictionary<string, string> SplitViewLayoutRatios { get; set; } = new();
    public string SplitViewLastLayout        { get; set; } = "";
    public int  CompactTabHoverDelayMs       { get; set; } = 80;
    public string HomeFontFamily            { get; set; } = "Segoe UI"; 
    public double HomeInactivityTimeoutSeconds { get; set; } = 15.0; 

    public bool         HomeVisualizerEnabled   { get; set; } = false;
    public string       HomeVisualizerScope     { get; set; } = "Everywhere"; // "Everywhere" | "MediaTabOnly" | "SelectedWebsites"
    public List<string> HomeVisualizerWebsites  { get; set; } = new(); 

    public bool DebugLogging { get; set; } = false;
    public bool AutoHideHeader { get; set; } = false;
    public bool AutoHideSidebar { get; set; } = false;
    public bool SidebarMiniMode { get; set; } = false;
    public bool HomeSidebarFloatingOverlay { get; set; } = true;
    public bool WebAppShortcutDesktop { get; set; } = true;
    public List<string> CardNeverSaveHosts { get; set; } = new();
    public bool CardSaveOffersEnabled { get; set; } = true;
    public string SpendBaseCurrency { get; set; } = "EUR";
    public decimal? SpendOverallLimit { get; set; }
    public int SpendResetDay { get; set; } = 1;
    public bool SpendLimitRequiresAuth { get; set; }
    public bool SpendTrackingEnabled { get; set; } = true;
    public bool CvvProtected { get; set; }
    public bool CvvPromptShown { get; set; }
    public int VaultAutoLockMinutes { get; set; } = 3;
    public bool WebAppShortcutStartMenu { get; set; } = true;
    public bool WebAppOfferOnLeave { get; set; } = true;
    public int WebAppOfferDefaultAction { get; set; } = 0;
    public bool WebAppOpenLinksInOwnApp { get; set; } = true;
    public System.Collections.Generic.List<string> WebAppAutoOpenIds { get; set; } = new();
    public int VpnRelayPort { get; set; } = 0;
    public int HeaderSensitivityMs { get; set; } = 300;
    public int SidebarSensitivityMs { get; set; } = 300;
    
    public bool ShowSessionRestore    { get; set; } = true;
    public bool AutoRestoreSession    { get; set; } = false;

    public bool SilentUpdateCheckEnabled    { get; set; } = true;
    public bool AutoDownloadUpdatesEnabled  { get; set; } = true;
    public string PendingUpdateInstallerPath { get; set; } = "";
    public string UpdateCheckFrequency { get; set; } = "Weekly"; // "Daily", "Weekly", "Monthly", "Manual"
    public DateTime? LastUpdateCheckTime { get; set; } = null;
    public DateTime? NextUpdateCheckTime { get; set; } = null;
    public DateTime? SnoozeUntilDate { get; set; } = null;
    public string SkippedUpdateVersion { get; set; } = "";
    public string LastInstalledReleaseSignature { get; set; } = "";
    public string PendingUpdateReleaseSignature { get; set; } = "";
    public string AutoInstallLocation { get; set; } = "";
    public string PendingUpdateDownloadChoice { get; set; } = ""; // "DownloadNow", "DownloadLater"
    
    public bool IsStealthMode { get; set; } = true;
    public bool EnableSponsorBlock { get; set; } = true;
    public bool SB_Sponsors { get; set; } = true;
    public bool SB_Intro { get; set; } = true;
    public bool SB_Outro { get; set; } = true;
    public bool SB_Interaction { get; set; } = false;
    public bool SB_SelfPromo { get; set; } = true;
    public bool SB_MusicOfftopic { get; set; } = false;
    public string NextDnsId { get; set; } = "";
    public string DownloadsPath { get; set; } = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads");
    public string DefaultDownloadFolder { get; set; } = "";
    public bool ShowNativeDownloadPopup { get; set; } = false;
    public bool UseNativeSaveDialog { get; set; } = false;

    public int JanitorSmallFileMb { get; set; } = 0;
    public int JanitorLargeFileGb { get; set; } = 0;
    public int JanitorRetentionMin { get; set; } = 0;

    public bool   PerTabLanguageEnabled { get; set; } = true;
    public string DefaultLanguage       { get; set; } = "en";
    public string AppLanguage           { get; set; } = "en";
    public int    TabsPerRow            { get; set; } = 10;

    // ── Extension toggles ────────────────────────────────────────────────────
    public bool ConsentOMaticEnabled    { get; set; } = true;
    public bool AdGuardEnabled          { get; set; } = true;
    
    // ── AdGuard filter toggles ───────────────────────────────────────────────────
    public bool AdGuard_BlockAds        { get; set; } = true;
    public bool AdGuard_BlockTrackers   { get; set; } = true;
    public bool AdGuard_BlockAnnoyances { get; set; } = true;
    public bool AdGuard_SocialWidgets   { get; set; } = false;
    public bool AdGuard_StrictMode      { get; set; } = true;

    public bool HideSponsoredResults    { get; set; } = true;

    // ── Consent-O-Matic default answers ─────────────────────────────────────────
    public bool CoM_RejectMarketing   { get; set; } = true;
    public bool CoM_RejectAnalytics   { get; set; } = true;
    public bool CoM_RejectPreferences { get; set; } = true;
    public bool CoM_RejectOthers      { get; set; } = true;

    // ── Header Widget ────────────────────────────────────────────────────────
    public List<string> WidgetModes       { get; set; } = new() { "Clock" };
    public int          WidgetCycleSecs   { get; set; } = 7;
    public bool         WidgetShowCycle   { get; set; } = true;
    public string       WidgetNotes       { get; set; } = "";
    public Dictionary<string, string> WidgetNoteTabs { get; set; } = new();
    public string       WidgetWeatherCity { get; set; } = "";
    public List<string> WeatherFavoriteCities { get; set; } = new();
    public bool          WeatherRightPaneDefaultOpen { get; set; } = true;
    public bool          WeatherLeftPaneDefaultOpen  { get; set; } = false;
    public bool         WidgetDisableCycle         { get; set; } = false;
    public bool         WeatherWidgetMarquee       { get; set; } = false;
    public bool         WeatherWidgetHoverWiden    { get; set; } = false;
    public bool         MediaWidgetMarquee         { get; set; } = false;
    public bool         MediaWidgetHoverWiden      { get; set; } = false;
    public bool         MediaWidgetAutoShowOnMinimize { get; set; } = true;
    public bool         MediaWidgetAutoShowMinimized  { get; set; } = false;


    // ── Tab title display ────────────────────────────────────────────────────
    public string TabTitleMode           { get; set; } = "Full";       // "Full" | "DomainOnly"
    public string TabTitleHoverMode      { get; set; } = "FadeIn";     // "FadeIn" | "None"
    public string VisualizerColorScheme  { get; set; } = "Thumbnail";  // "Favicon" | "Thumbnail"
    public double PaletteSampleRateSec   { get; set; } = 1.0;

    // ── Sleeping tabs ────────────────────────────────────────────────────────
    public bool   SleepingTabsEnabled    { get; set; } = true;
    public int    SleepingTabsMinutes    { get; set; } = 10;
    public double MediaTabHoverWidth     { get; set; } = 181.0;
    public double TabDefaultWidth       { get; set; } = 140.0;
    public double TabMediaPlaybackWidth { get; set; } = 160.0;
    public double TabDownloadModeWidth  { get; set; } = 160.0;
    public double DownloadTabHoverWidth { get; set; } = 200.0;
    public bool EnableBackgroundTimerThrottling { get; set; } = true;
    public bool EnableCosmeticTimerThrottling { get; set; } = true;
    public bool EnableDynamicRamTiering { get; set; } = true;
    public bool EnableExemptionBasedSuspension { get; set; } = true;
    public bool EnableTabDiscardAndStateCapture { get; set; } = true;

    // ── Pinned file browser locations ────────────────────────────────────────
    public List<string> PinnedFsLocations { get; set; } = new();

    // ── Clock widget ─────────────────────────────────────────────────────────
    // 0 = 24 h + seconds   1 = 24 h no seconds   2 = 12 h AM/PM
    // 3 = 24 h + :ss corner (smaller)   4 = Stopwatch   5 = Timer
    public int ClockMode { get; set; } = 0;

    // ── Scroll speed ─────────────────────────────────────────────────────────
    // 1.0 = native Chrome speed. Default 1.07 = Chrome + 7%.
    public double ScrollSpeedMultiplier { get; set; } = 1.07;

    public int TabSwitcherOrder { get; set; } = 0;

    // ── Zoom ─────────────────────────────────────────────────────────────────
    // 1.0 = 100%. Applied to new tabs and live-applied to the current tab on save.
    public double DefaultZoomLevel { get; set; } = 1.0;

    public bool   VpnEnabled            { get; set; } = false;
    public bool   VpnAutoConnect        { get; set; } = false;
    public string VpnActiveProfileId    { get; set; } = "";
    public bool   VpnKillSwitchEnabled  { get; set; } = false;
    public bool   VpnNotifyOnFallback   { get; set; } = true;
    public bool   VpnBlockWebRtcLeak    { get; set; } = true;
    public string VpnBypassList         { get; set; } = "localhost;127.0.0.1;<local>";
    public bool   VpnWizardCompleted    { get; set; } = false;
    public string GeoLookupMode         { get; set; } = "Local"; // "Local" | "Api" | "Off"

    // ── Calculator AI mode API keys ──────────────────────────────────────────
    public string ClaudeApiKey   { get; set; } = "";
    public string ChatGptApiKey  { get; set; } = "";
    public string GeminiApiKey   { get; set; } = "";

    // ── Account sync — Google ────────────────────────────────────────────────
    // Obtain from console.cloud.google.com → OAuth 2.0 credentials (Desktop App)
    public string GoogleClientId     { get; set; } = "";
    public string GoogleClientSecret { get; set; } = "";

    // ── Account sync — Microsoft ─────────────────────────────────────────────
    // Obtain from portal.azure.com → App registrations (public client — no secret needed)
    public string MicrosoftClientId  { get; set; } = "";

    // ── Logged-in sync accounts (multi-account, both providers) ─────────────
    // Each entry holds its own access + refresh tokens.
    
    // ── OAuth tokens (cached after login) ───────────────────────────────────────
    public string GoogleOAuthToken      { get; set; } = "";
    public string MicrosoftOAuthToken   { get; set; } = "";
    
    public List<SyncAccount> SyncAccounts { get; set; } = new();

    public int NarrowWindowMode        { get; set; } = 1;
    public int NarrowWindowThresholdPx { get; set; } = 700;

    // ── Settings window UX ───────────────────────────────────────────────────
    public int LastSettingsTabIndex { get; set; } = 0;

    

    // ── Google Account Switcher button ──────────────────────────────────────
    public string       DefaultGoogleAccountEmail { get; set; } = "";
    public List<string> GoogleAccountOrder        { get; set; } = new();
    public List<GoogleBrowserAccount> GoogleBrowserAccounts { get; set; } = new();
    public List<AccountContainerProfile> AccountProfiles { get; set; } = new();
    public double?      AccountSwitcherButtonX    { get; set; } = null;
    public double?      AccountSwitcherButtonY    { get; set; } = null;

    // ── Background keep-alive ─────────────────────────────────────────────────
    // When true, closing the window hides to tray instead of terminating.
    // The WebView2 environment stays warm → near-instant next open.
    public bool BackgroundKeepAliveEnabled { get; set; } = false;

    // ── Start on system startup ──────────────────────────────────────────────
    // When true, a registry Run key launches Horizon minimized/hidden to tray
    // at Windows login. See StartupService.
    public bool StartOnSystemStartup { get; set; } = false;

    // ── Startup splash ───────────────────────────────────────────────────────
    public bool ShowStartupVideo { get; set; } = true;
    public double StartupVideoCachedWidth  { get; set; } = 0;
    public double StartupVideoCachedHeight { get; set; } = 0;
    public string StartupVideoBgColorHex   { get; set; } = "#0A1A3C";
    public double StartupVideoWarmupMs     { get; set; } = -1;

    // "Fixed" | "Random" | "Custom"
    public string       StartupVideoMode        { get; set; } = "Fixed";
    public string       StartupVideoFileName     { get; set; } = "Animate_this_image.mp4";
    public List<string>  StartupVideoCustomList   { get; set; } = new();
    // "Sequential" | "Random" — only applies to Custom mode
    public string       StartupVideoOrder         { get; set; } = "Sequential";
    public int          StartupVideoCustomIndex   { get; set; } = -1;

    // ── Media manager model (config v6). The legacy StartupVideo* fields above stay until Phase 7. ──
    // "Single" | "Selection" | "Collection"
    public string         StartupVideoSource           { get; set; } = "Single";
    public string         StartupVideoActiveCollection { get; set; } = "";
    public MediaRef       StartupVideoSingle           { get; set; } = new MediaRef { FileName = "Animate_this_image.mp4" };
    public List<MediaRef> StartupVideoSelection        { get; set; } = new();
    public string         StartupVideoPlayOrder        { get; set; } = "Sequential";
    public int            StartupVideoPlayIndex        { get; set; } = -1;

    // ── Existing Installation Warnings ───────────────────────────────────────
    public List<string> DismissedInstallationPaths { get; set; } = new();

    // ── Remote Debugging & AI Browser Agent Integration ──────────────────────
    public bool EnableRemoteDebugging { get; set; } = true;
    public int  RemoteDebuggingPort   { get; set; } = 9222;
}