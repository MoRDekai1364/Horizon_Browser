# Horizon Browser — System Implementation Map (`SIM_KNOWLEDGE.md`)

> **Living Research Cache**: Consult this map before spawning `research` subagents or scanning files. Update in-place whenever code or architecture changes.

## 1. Shell, Header Glass & Pinned Tabs (`MainWindow.xaml` & `MainWindow.xaml.cs`)
- **Header Glass & Ambient Glow**:
  - `InitHeaderWallpaperGlass()` (`MainWindow.xaml.cs:12224`): Initializes header wallpaper crop and blur layers.
  - `RefreshHeaderWallpaperCrop()` (`MainWindow.xaml.cs:12191`): Recalculates header wallpaper crop; when `IsHomeActive()` is true, spans 100% width with `HeaderSidebarStripHost` collapsed so sidebar open/close never splits or shifts homepage header glass.
  - `UpdateHeaderAmbientGlow(TabViewModel? tab)` (`MainWindow.xaml.cs:13883`): Derives header ambient glow from active tab state.
- **Header Toggle-Close Buttons**:
  - `BtnSettings_Click` (`MainWindow.xaml.cs:10855`, XAML `MainWindow.xaml:2222`, `2458`)
  - `BtnPinnedTabsStack_Click` (`MainWindow.xaml.cs:12833`, XAML `MainWindow.xaml:668`)
  - `BtnCompactTabsBadge_Click` (`MainWindow.xaml.cs:15638`, XAML `MainWindow.xaml:598`, `616`, `2426`)
- **Proposition D Pinned Tabs**:
  - `BtnPinnedTabsStack` (`MainWindow.xaml:663`): Toggled visible/collapsed (`MainWindow.xaml.cs:6275`, `6282`) based on pinned tab state.
  - `SettingsService.Current.PinnedTabMode` (`MainWindow.xaml.cs:12622`, `13004`): Supports `"InlineExpand"` and preview modes.
  - `_pinnedPreviewWindow` (`MainWindow.xaml.cs:12608`, `12712`): Topmost hover preview window using `EnableNativeBlur(_pinnedPreviewWindow, _pinnedPreviewRoot)` (DWM blur) + live snapshot (`_pinnedPreviewImage`) with 115ms entry / 90ms exit / 95ms glide animations, shown on hover for all pinned & regular tabs and hidden on leave/click.
- **Tab Chip Brushes & Borders**:
  - `BaseBorder` (`MainWindow.xaml:775`, `MainWindow.xaml.cs:7001`, `8994`) and `TabBorder` (`MainWindow.xaml:787`, `2800`, `MainWindow.xaml.cs:7005`, `7069`, `8998`, `9054`) bind to `Brush_TabChip*` / `Brush_TabBar2Chip*` dynamic resources.
- **Sidebar Zero-Stutter `SetWindowRgn` Slide**:
  - `SetWindowRgn` (`MainWindow.xaml.cs:1591`, `9913`, `9922`): Clips `_clippedWebViewHwnd` for 1 render frame (`MainWindow.xaml.cs:10063`) so WebView2 resize settles cleanly behind the sliding sidebar without HWND flicker/stutter.
  - `ToggleSidebar(bool isOpen)` (`MainWindow.xaml.cs:9927`), `ApplySidebarMode()` (`MainWindow.xaml.cs:46527`), `SyncOpenSidebarWidth(double target, bool isMini)` (`MainWindow.xaml.cs:46509`), `GetVisibleSidebarWidth()` (`MainWindow.xaml.cs:46481`).

## 2. URL Overlay & Split View (`MainWindow.UrlOverlay.cs` & `MainWindow.SplitView.cs`)
- **URL Overlay** (`MainWindow.UrlOverlay.cs`):
  - `ShowUrlOverlay()` (`MainWindow.UrlOverlay.cs`): Opens overlay with homepage support and clipboard link detection via `AnalyzeClipboardLinks()` (`MainWindow.UrlOverlay.cs:684`).
- **Split View** (`MainWindow.SplitView.cs`):
  - `ToggleSplitView()` (`MainWindow.SplitView.cs:2172`): Toggles split view; closes picker if open or opens snap picker.
  - `SplitShowSnapPicker()` (`MainWindow.SplitView.cs:1978`) & `SplitClosePicker()` (`MainWindow.SplitView.cs:1856`): Uses 140ms open / 115ms close animations.

## 3. Sidebars (`Controls\FluxSidebar.xaml/.cs` & `Controls\VaultSidebar.xaml/.cs`)
- **Arc & Span Chip Shaping**:
  - `VaultSidebar.ComputeArcIndent(itemMidY, pillMidY, 88.0, 30.0)` (`VaultSidebar.xaml.cs:47`, called in `FluxSidebar.xaml.cs:911`, `933`, `VaultSidebar.xaml.cs:111`).
  - `VaultSidebar.ComputeSpanIndent(itemTop, itemBottom, spanTop, spanBottom, 38.0, 12.0)` (`VaultSidebar.xaml.cs:55`, called in `FluxSidebar.xaml.cs:912`, `934`, `VaultSidebar.xaml.cs:112`).
  - `ApplyDynamicChipShape` (`FluxSidebar.xaml.cs` / `VaultSidebar.xaml.cs`): Applies dynamic left/right indents around active pills and scrollbar thumbs.
- **Overlay Blur & B/W Glass Buttons**:
  - `UpdateOverlayBlur()` (`VaultSidebar.xaml.cs:120`): Syncs sidebar overlay blur backdrop on scroll/layout/state changes.
  - B/W glass button palette: `#7810141C` resting background (`FluxSidebar.xaml:32`, `68`, `108`, `581`; `VaultSidebar.xaml:47`), `#38FFFFFF` active/selected background (`FluxSidebar.xaml:593`, `1030`).
  - Dock toggle: `BtnToggleSidebarDock` (`FluxSidebar.xaml:544`, `FluxSidebar.xaml.cs:943`) switches between 320px expanded and 52px mini mode.

## 4. Shared Theme & Styles (`Themes\Horizon.xaml`)
- **Tab Chip Brushes** (`Themes\Horizon.xaml:26-33`): `Brush_TabChipBg` (`#8C0E0E0E`), `Brush_TabChipBorder` (`#28FFFFFF`), `Brush_TabChipHoverBg` (`#B316181F`), `Brush_TabChipSelectedBg` (`#C81E2432`), `Brush_TabChipSelectedBorder` (`#55FFFFFF`), `Brush_TabChipText` (`#FFFFFF`), `Brush_TabChipPopupBg` (`#1A1A1A`), `Brush_TabBar2ChipBg` (`#8C0E0E0E`) (all `po:Freeze="False"`).
- **Glass Controls**:
  - `Style_GlassPillButton` (`118`), `Style_GlassPillButtonAccent` (`161`), `Style_GlassPillButtonPrimary` (`167`), `Style_GlassPillButtonWarning` (`173`), `Style_GlassPillButtonDanger` (`179`).
  - `Style_GlassSegmentButton` (`185`), `Style_GlassInput` (`229`), `PillComboBoxStyle` (`260`).
- **Global ScrollBar**: Implicit `10px` `Style TargetType="ScrollBar"` (`Themes\Horizon.xaml:587-595`).
- **Invariant**: Shared styles must live in `Themes\Horizon.xaml` (merged into `App.xaml.Resources`), never only in local `UserControl.Resources` (causes `StaticResourceExtension` launch crashes).

## 5. Fullscreen Glass & 7 Manager Windows (`Services\FullscreenGlassHelper.cs` & `Views\*ManagerWindow.xaml.cs`)
- **DWM Real-Time Blur Helper** (`Services\FullscreenGlassHelper.cs`):
  - `FullscreenGlassHelper.Attach(Window, GlassBackdropHost)` attaches DWM `ACCENT_ENABLE_BLURBEHIND` (`AccentState = 3` at line `151`) + `#8C0E0E0E` scrim (`11`).
  - Uses `WindowState.Normal` with left-side bounds covering the header while respecting `mw.GetVisibleSidebarWidth()` (`121`).
- **Attached Manager Windows** (all 7 call `FullscreenGlassHelper.Attach(this, GlassBackdropHost)`):
  - `Views\BookmarksManagerWindow.xaml.cs:72`
  - `Views\DownloadsManagerWindow.xaml.cs:88`
  - `Views\ExtensionsManagerWindow.xaml.cs:68`
  - `Views\FavoritesManagerWindow.xaml.cs:69`
  - `Views\HistoryManagerWindow.xaml.cs:113`
  - `Views\MediaManagerWindow.xaml.cs:172`
  - `Views\PasswordsManagerWindow.xaml.cs:74`

## 6. WebApps, Icon Pipeline v3 & Updater (`Services\WebAppService.cs`, `WebAppHostService.cs`, `Tools\Horizon.Updater\MainWindow.xaml.cs`, `*.iss`)
- **Icon Pipeline v3** (`Services\WebAppService.cs`):
  - `HasCustomIcon` (`28`, `207`, `846`, `863`, `870-871`) and `IconSha256` (`29`, `208`, `864-866`, `880`) protect user-customized icons from automatic overwrites (`CurrentIconPipelineVersion`).
  - `RemoveSolidBackgroundAndCrop(BitmapSource src)` (`1281`, `1306`): Strips solid backgrounds and crops icon frames cleanly.
- **WebApp UI & Host**:
  - `Views\WebAppInstalledDialog.xaml.cs` (`13`, `18`): Post-install confirmation dialog (`WebAppInstallResult`).
  - `Services\WebAppHostService.cs`: Manages standalone WebApp host mutexes (`Horizon.Stealth.WebAppHost` at `270`, `HorizonWebAppHost_v1` at `274`) and standby watcher (`--webapp-standby --parent-pid={pid}` at `57`, `168-197`) so WebApp processes survive/restore cleanly.
  - `Views\WebAppWindow.xaml` & `.cs`: 40px top header with `BarGlassImage` (`Margin="0,0,0,-32"` at `WebAppWindow.xaml:195`) for 1:1 blur alignment and `BarGlassTint` (`#8C0E0E0E` at `201`).
- **Updater & Installer** (`Tools\Horizon.Updater\MainWindow.xaml.cs`, `Setup_Horizon_Browser_*.iss`):
  - Updater snapshots/restores `%LocalApplicationData%\Horizon_Browser\HorizonData` (`vault.dat`, `bookmarks.json`, `cookies.json`, `config.json`, `EBWebView`, `FaviconCache` at `136-207`, `356`, `481-519`) and relaunches `Horizon.Browser.exe`.
  - `.iss` scripts handle `.NET 8.0 Desktop Runtime` & `WebView2 Runtime` prerequisites (`Setup_Horizon_Browser_beta.iss:86-201`, `Setup_Horizon_Browser_Official_Release.iss:85-200`).
  - **Rule**: Never copy or sync builds to `D:\Program Files\Horizon_Browser_Official_Release`.

## 7. Key Views & Settings
- `Views\TabSwitcherWindow.xaml.cs`: Topmost `Ctrl+Tab` switcher; collapses wallpaper glass host when `!IsHomeActive()` to prevent halo bleed over web pages.
- `Views\CommandBarWindow.xaml.cs`: `Ctrl+T` SuperSearch; ranks direct URL (`1500`), single-word `.com` (`850`), web search (`800`, group `0`), root domain matches above deep inner-page bookmarks (`180-380`).
- `Views\HistoryManagerWindow.xaml.cs`: History manager (`FullscreenGlassHelper.Attach` at `113`).
- `Services\SettingsService.cs` & `Views\SettingsWindow.xaml(.cs)`: Central settings model/persistence (`config.json`) and settings UI.

## 8. AdBlocking & Extensions (`Services\NativeAdBlockService.cs`, `Services\ExtensionService.cs`, `Extensions\adguard\`)
- **AdGuard MV3** (`Extensions\adguard\manifest.json`): Upgraded from MV2 (`5.3.0.8`) to official MV3 (`5.6.2.9`, `manifest_version: 3`) for Edge WebView2 158+ compatibility.
- **Non-Destructive Bundled Sync** (`Services\ExtensionService.cs:391-405`): `SyncBundledExtensions()` returns early if `AppBundleRoot` is missing or empty so bundled extensions are never wiped on partial launches.
- **Native C# Blocker** (`Services\NativeAdBlockService.cs`): Hooks `WebResourceRequested` on subresource contexts + `AddScriptToExecuteOnDocumentCreatedAsync` cosmetic hiding, honoring `AdGuardEnabled`, `AdGuard_BlockAds`, `AdGuard_BlockTrackers`, `AdGuard_BlockAnnoyances`, and `AdGuard_SocialWidgets` live (attached in `BrowserView.xaml.cs` and `WebAppWindow.xaml.cs`, with background `adblock_hosts.txt` sync).
- **Extension Load & Live Toggle** (`Controls\BrowserView.xaml.cs`): Awaits `LoadExtensionsAsync()` up to 800ms before initial navigation, strips legacy `"MV2"` AdGuard before installing MV3, and exposes `SyncAdGuardExtensionStateAsync(bool)`.
