using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net.Http;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Horizon.Stealth.Core;
using Microsoft.Web.WebView2.Core;

namespace Horizon.Stealth.Services;

/// <summary>
/// Fast native C# WebResourceRequested + cosmetic ad/tracker/annoyance blocker.
/// Works alongside bundled AdGuard MV3 and inside standalone WebApp windows,
/// respecting SettingsService.Current.AdGuard* toggles in real time.
/// </summary>
public static class NativeAdBlockService
{
    private static readonly ConditionalWeakTable<CoreWebView2, object> _hookedCores = new();
    private static readonly ConcurrentDictionary<CoreWebView2, string> _topHosts = new();
    private static readonly ConcurrentDictionary<CoreWebView2, string> _topUrls = new();
    private static long _totalBlocked;
    private static int _hostsSyncStarted;
    private static int _braveSyncRunning;
    private static volatile string _activeConfigKey = "";

    private static readonly string HostsCachePath = Path.Combine(ConfigService.UserDataRoot, "adblock_hosts.txt");
    private static readonly string BraveCacheDir = Path.Combine(ConfigService.UserDataRoot, "adblock_brave");
    private static readonly string BraveDatPath = Path.Combine(BraveCacheDir, "engine.dat");
    private static readonly string BraveResourcesPath = Path.Combine(BraveCacheDir, "resources.json");
    private static readonly string BraveMetaPath = Path.Combine(BraveCacheDir, "sync_meta.txt");

    private const string BraveResourcesZipUrl = "https://codeload.github.com/brave/adblock-resources/zip/refs/heads/master";

    private static readonly string[] BraveAdsLists =
    {
        "https://easylist.to/easylist/easylist.txt",
        "https://raw.githubusercontent.com/uBlockOrigin/uAssets/master/filters/filters.txt",
        "https://raw.githubusercontent.com/uBlockOrigin/uAssets/master/filters/badware.txt",
        "https://raw.githubusercontent.com/uBlockOrigin/uAssets/master/filters/quick-fixes.txt",
        "https://raw.githubusercontent.com/uBlockOrigin/uAssets/master/filters/resource-abuse.txt",
        "https://raw.githubusercontent.com/uBlockOrigin/uAssets/master/filters/unbreak.txt",
        "https://raw.githubusercontent.com/brave/adblock-lists/master/brave-unbreak.txt",
        "https://raw.githubusercontent.com/brave/adblock-lists/master/brave-lists/brave-firstparty.txt"
    };

    private static readonly string[] BravePrivacyLists =
    {
        "https://easylist.to/easylist/easyprivacy.txt",
        "https://raw.githubusercontent.com/uBlockOrigin/uAssets/master/filters/privacy.txt",
        "https://pgl.yoyo.org/adservers/serverlist.php?hostformat=adblockplus&showintro=0&mimetype=plaintext"
    };

    private static readonly string[] BraveAnnoyanceLists =
    {
        "https://secure.fanboy.co.nz/fanboy-annoyance.txt",
        "https://raw.githubusercontent.com/brave/adblock-lists/master/brave-lists/brave-cookie-notices.txt"
    };

    private static readonly string[] BraveSocialLists =
    {
        "https://easylist.to/easylist/fanboy-social.txt",
        "https://raw.githubusercontent.com/brave/adblock-lists/master/brave-lists/brave-social.txt"
    };

    private static readonly string[] BraveStrictLists =
    {
        "https://filters.adtidy.org/extension/ublock/filters/3.txt",
        "https://raw.githubusercontent.com/hagezi/dns-blocklists/main/adblock/multi.txt"
    };

    private static readonly HashSet<string> _adDomains = new(StringComparer.OrdinalIgnoreCase)
    {
        "doubleclick.net", "2mdn.net", "googlesyndication.com", "googleadservices.com",
        "adservice.google.com", "pagead2.googlesyndication.com", "ads.youtube.com",
        "adnxs.com", "taboola.com", "outbrain.com", "criteo.com", "criteo.net",
        "pubmatic.com", "rubiconproject.com", "amazon-adsystem.com", "media.net",
        "popads.net", "popcash.net", "propellerads.com", "mgid.com", "revcontent.com",
        "openx.net", "casalemedia.com", "yieldmo.com", "sharethrough.com", "33across.com",
        "moatads.com", "adform.net", "adroll.com", "bidswitch.net", "smartadserver.com",
        "teads.tv", "spotxchange.com", "springserve.com", "gumgum.com", "indexww.com",
        "lijit.com", "sovrn.com", "triplelift.com", "zemanta.com", "zedo.com",
        "undertone.com", "serving-sys.com", "flashtalking.com", "adsrvr.org", "turn.com",
        "rlcdn.com", "exoclick.com", "juicyads.com", "trafficjunky.com", "hilltopads.net",
        "adsterra.com", "a-ads.com", "adcolony.com", "applovin.com", "vungle.com",
        "unityads.unity3d.com", "inmobi.com", "smaato.net", "advertising.com",
        "adtechus.com", "atdmt.com", "contextweb.com", "conversantmedia.com",
        "fastclick.net", "mediaplex.com", "revsci.net", "skimresources.com",
        "viglink.com", "buysellads.com", "carbonads.com", "srv.carbonads.net",
        "ads.yahoo.com", "ads.twitter.com", "ads-twitter.com", "ad.doubleclick.net",
        "static.doubleclick.net", "m.doubleclick.net", "googleads.g.doubleclick.net",
        "tpc.googlesyndication.com", "fundingchoicesmessages.google.com", "ads.tiktok.com",
        "notify.bugsnag.com", "sessions.bugsnag.com", "api.bugsnag.com", "app.bugsnag.com",
        "browser.sentry-cdn.com", "app.getsentry.com"
    };

    private static readonly HashSet<string> _trackerDomains = new(StringComparer.OrdinalIgnoreCase)
    {
        "google-analytics.com", "analytics.google.com", "googletagmanager.com",
        "scorecardresearch.com", "quantserve.com", "hotjar.com", "hotjar.io",
        "mixpanel.com", "segment.io", "segment.com", "amplitude.com", "fullstory.com",
        "clarity.ms", "newrelic.com", "nr-data.net", "mouseflow.com", "crazyegg.com",
        "chartbeat.com", "chartbeat.net", "omtrdc.net", "demdex.net", "krxd.net",
        "bluekai.com", "agkn.com", "tapad.com", "mathtag.com", "adsymptotic.com",
        "branch.io", "appsflyer.com", "adjust.com", "bugsnag.com", "mc.yandex.ru",
        "pixel.wp.com", "bat.bing.com", "ct.pinterest.com", "analytics.tiktok.com",
        "px.ads.linkedin.com", "snap.licdn.com", "tr.snapchat.com", "connect.facebook.net"
    };

    private static readonly HashSet<string> _annoyanceDomains = new(StringComparer.OrdinalIgnoreCase)
    {
        "cookiebot.com", "onetrust.com", "cookielaw.org", "trustarc.com",
        "quantcast.mgr.consensu.org", "consensu.org", "didomi.io", "usercentrics.eu",
        "onesignal.com", "pushwoosh.com", "pushengage.com", "subscribers.com",
        "optinmonster.com", "sumome.com", "privy.com", "sleeknote.com"
    };

    private static readonly HashSet<string> _socialDomains = new(StringComparer.OrdinalIgnoreCase)
    {
        "connect.facebook.net", "platform.twitter.com", "syndication.twitter.com",
        "platform.linkedin.com", "assets.pinterest.com", "buttons.github.io",
        "addthis.com", "sharethis.com", "addtoany.com"
    };

    private static volatile HashSet<string> _syncedHosts = new(StringComparer.OrdinalIgnoreCase);

    private static readonly CoreWebView2WebResourceContext[] SubresourceContexts =
    {
        CoreWebView2WebResourceContext.Document,
        CoreWebView2WebResourceContext.Script,
        CoreWebView2WebResourceContext.Image,
        CoreWebView2WebResourceContext.Stylesheet,
        CoreWebView2WebResourceContext.XmlHttpRequest,
        CoreWebView2WebResourceContext.Fetch,
        CoreWebView2WebResourceContext.Media,
        CoreWebView2WebResourceContext.Other,
        CoreWebView2WebResourceContext.Ping,
        CoreWebView2WebResourceContext.Font
    };  

    private const string CosmeticAdBlockScript = @"(function(){
  if (window.__hzAdCosmeticInit) return;
  window.__hzAdCosmeticInit = true;
  try {
    var css = [
      'ins.adsbygoogle',
      '.adsbygoogle',
      '[id^=""google_ads_iframe""]',
      '[id^=""div-gpt-ad""]',
      '[data-ad-slot]',
      'ytd-ad-slot-renderer',
      'ytd-banner-promo-renderer',
      'ytd-promoted-sparkles-web-renderer',
      'ytd-display-ad-renderer',
      'ytd-in-feed-ad-layout-renderer',
      '#player-ads',
      '.ytp-ad-overlay-container',
      '.ytp-ad-text-overlay',
      '.OUTBRAIN',
      '[id^=""taboola-""]',
      '[class*=""taboola-""]'
    ].join(',') + '{display:none !important;visibility:hidden !important;height:0 !important;min-height:0 !important;pointer-events:none !important;}';
    var inject = function() {
      if (document.getElementById('hz-adblock-cosmetic')) return;
      var st = document.createElement('style');
      st.id = 'hz-adblock-cosmetic';
      st.textContent = css;
      (document.head || document.documentElement).appendChild(st);
    };
    if (document.head || document.documentElement) inject();
    else document.addEventListener('DOMContentLoaded', inject, { once: true });
  } catch (e) {}
})();";

    private const string YouTubeAdShieldScript = @"(function(){
  if (window.__hzYtShieldInit || window.__horizonScriptDisabled) return;
  if (!/(^|\.)youtube\.com$/i.test(location.hostname)) return;
  window.__hzYtShieldInit = true;
  try {
    var prune = function(o) {
      if (!o || typeof o !== 'object') return o;
      if (o.adPlacements) o.adPlacements = [];
      if (o.playerAds) o.playerAds = [];
      if (o.adSlots) o.adSlots = [];
      if (o.playerResponse && typeof o.playerResponse === 'object') {
        if (o.playerResponse.adPlacements) o.playerResponse.adPlacements = [];
        if (o.playerResponse.playerAds) o.playerResponse.playerAds = [];
        if (o.playerResponse.adSlots) o.playerResponse.adSlots = [];
      }
      return o;
    };
    var origParse = JSON.parse;
    JSON.parse = function() {
      var res = origParse.apply(this, arguments);
      return prune(res);
    };
    var origRespJson = Response.prototype.json;
    Response.prototype.json = function() {
      return origRespJson.apply(this, arguments).then(prune);
    };
    var initialDesc = Object.getOwnPropertyDescriptor(window, 'ytInitialPlayerResponse');
    if (!initialDesc || initialDesc.configurable) {
      var cachedInitial = prune(window.ytInitialPlayerResponse);
      Object.defineProperty(window, 'ytInitialPlayerResponse', {
        configurable: true,
        get: function() { return cachedInitial; },
        set: function(v) { cachedInitial = prune(v); }
      });
    }
    var wasAd = false;
    var prevMuted = false;
    setInterval(function() {
      if (window.__horizonScriptDisabled) return;
      var player = document.querySelector('.html5-video-player');
      var isAd = !!(player && (player.classList.contains('ad-showing') || player.classList.contains('ad-interrupting')));
      var skipBtns = document.querySelectorAll('.ytp-skip-ad-button, .ytp-ad-skip-button, .ytp-ad-skip-button-modern, .ytp-ad-skip-button-slot button, button[id^=""skip-button""]');
      for (var i = 0; i < skipBtns.length; i++) {
        var b = skipBtns[i];
        if (b && b.offsetParent !== null) {
          try { b.click(); } catch (e) {}
        }
      }
      var v = document.querySelector('video');
      if (isAd && v) {
        if (!wasAd) {
          prevMuted = v.muted;
          wasAd = true;
        }
        try {
          v.muted = true;
          if (isFinite(v.duration) && v.duration > 0 && v.currentTime < v.duration - 0.1) {
            v.currentTime = v.duration;
          } else {
            v.playbackRate = 16;
          }
          if (v.paused) v.play().catch(function(){});
        } catch (e) {}
      } else if (wasAd && v) {
        wasAd = false;
        try {
          v.muted = prevMuted;
          v.playbackRate = 1;
          if (v.paused) v.play().catch(function(){});
        } catch (e) {}
      }
    }, 250);
  } catch (e) {}
})();";

    public static long TotalBlockedCount => Interlocked.Read(ref _totalBlocked);

    private const string BraveCosmeticBootstrapScript = @"(function(){
  if (window.__hzBraveBootstrapInit || window.__horizonScriptDisabled) return;
  if (location.protocol !== 'http:' && location.protocol !== 'https:') return;
  window.__hzBraveBootstrapInit = true;
  try {
    var syncBridge = window.chrome && window.chrome.webview && window.chrome.webview.hostObjects && window.chrome.webview.hostObjects.sync && window.chrome.webview.hostObjects.sync.hzAdblock;
    if (!syncBridge) return;
    var raw = syncBridge.GetPagePayload(location.href);
    if (!raw) return;
    var payload = JSON.parse(raw);
    if (!payload) return;

    var appendHead = function(node) {
      var target = document.head || document.documentElement;
      if (target) target.appendChild(node);
      else document.addEventListener('DOMContentLoaded', function() { (document.head || document.documentElement).appendChild(node); }, { once: true });
    };

    if (payload.csp) {
      var meta = document.createElement('meta');
      meta.httpEquiv = 'Content-Security-Policy';
      meta.content = payload.csp;
      appendHead(meta);
    }

    var cosmetic = payload.cosmetic;
    if (!cosmetic) return;

    if (cosmetic.hide_selectors && cosmetic.hide_selectors.length > 0) {
      var st = document.createElement('style');
      st.id = 'hz-brave-cosmetic';
      st.textContent = cosmetic.hide_selectors.join(',') + '{display:none !important;}';
      appendHead(st);
    }

    if (cosmetic.injected_script && cosmetic.injected_script.length > 0) {
      try {
        (new Function(cosmetic.injected_script))();
      } catch (e) {}
    }

    var procedural = cosmetic.procedural_actions || [];
    var applyProcedural = function() {
      for (var i = 0; i < procedural.length; i++) {
        try {
          var rule = typeof procedural[i] === 'string' ? JSON.parse(procedural[i]) : procedural[i];
          if (!rule || !rule.selector || !rule.selector.length) continue;
          var nodes = [];
          for (var s = 0; s < rule.selector.length; s++) {
            var op = rule.selector[s];
            if (op.type === 'css-selector') {
              nodes = s === 0 ? Array.from(document.querySelectorAll(op.arg)) : nodes.filter(function(n) { return n.matches && n.matches(op.arg); });
            } else if (op.type === 'has-text') {
              var re = op.arg.startsWith('/') && op.arg.lastIndexOf('/') > 0
                ? new RegExp(op.arg.slice(1, op.arg.lastIndexOf('/')), op.arg.slice(op.arg.lastIndexOf('/') + 1))
                : null;
              nodes = nodes.filter(function(n) {
                var txt = n.textContent || '';
                return re ? re.test(txt) : txt.indexOf(op.arg) !== -1;
              });
            } else if (op.type === 'upward') {
              var nextNodes = [];
              var lvl = parseInt(op.arg, 10);
              for (var k = 0; k < nodes.length; k++) {
                var cur = nodes[k];
                if (!isNaN(lvl)) {
                  for (var step = 0; step < lvl && cur; step++) cur = cur.parentElement;
                } else if (cur && cur.closest) {
                  cur = cur.closest(op.arg);
                }
                if (cur && nextNodes.indexOf(cur) === -1) nextNodes.push(cur);
              }
              nodes = nextNodes;
            }
          }
          var act = rule.action;
          for (var j = 0; j < nodes.length; j++) {
            var el = nodes[j];
            if (!act) {
              el.style.setProperty('display', 'none', 'important');
            } else if (act.type === 'remove') {
              el.remove();
            } else if (act.type === 'style' && act.arg) {
              el.style.cssText += ';' + act.arg;
            } else if (act.type === 'remove-attr' && act.arg) {
              el.removeAttribute(act.arg);
            } else if (act.type === 'remove-class' && act.arg) {
              el.classList.remove(act.arg);
            }
          }
        } catch (e) {}
      }
    };

    var asyncBridge = window.chrome && window.chrome.webview && window.chrome.webview.hostObjects && window.chrome.webview.hostObjects.hzAdblock;
    var seenClasses = new Set();
    var seenIds = new Set();
    var pendingClasses = [];
    var pendingIds = [];
    var exceptionsJson = JSON.stringify(cosmetic.exceptions || []);
    var dynStyle = null;
    var flushTimer = null;

    var collectNode = function(node) {
      if (!node || node.nodeType !== 1) return;
      if (node.id && !seenIds.has(node.id)) {
        seenIds.add(node.id);
        pendingIds.push(node.id);
      }
      if (node.classList && node.classList.length) {
        for (var i = 0; i < node.classList.length; i++) {
          var c = node.classList[i];
          if (c && !seenClasses.has(c)) {
            seenClasses.add(c);
            pendingClasses.push(c);
          }
        }
      }
    };

    var flushGeneric = function() {
      flushTimer = null;
      if (procedural.length > 0) applyProcedural();
      if (cosmetic.generichide || !asyncBridge) return;
      if (pendingClasses.length === 0 && pendingIds.length === 0) return;
      var cls = pendingClasses.splice(0, 250);
      var ids = pendingIds.splice(0, 250);
      asyncBridge.GetHiddenSelectors(JSON.stringify(cls), JSON.stringify(ids), exceptionsJson).then(function(selRaw) {
        if (!selRaw) return;
        var sels = JSON.parse(selRaw);
        if (!sels || !sels.length) return;
        if (!dynStyle) {
          dynStyle = document.createElement('style');
          dynStyle.id = 'hz-brave-dynamic';
          appendHead(dynStyle);
        }
        dynStyle.textContent += sels.join(',') + '{display:none !important;}';
      }).catch(function(){});
    };

    var scheduleFlush = function() {
      if (flushTimer) return;
      flushTimer = setTimeout(flushGeneric, 150);
    };

    var startDomObserver = function() {
      if (procedural.length > 0) applyProcedural();
      if (!cosmetic.generichide) {
        var all = document.querySelectorAll('[id],[class]');
        for (var i = 0; i < all.length && i < 2000; i++) collectNode(all[i]);
        scheduleFlush();
      }
      if (document.documentElement && (procedural.length > 0 || !cosmetic.generichide)) {
        var mo = new MutationObserver(function(muts) {
          var touched = false;
          for (var i = 0; i < muts.length; i++) {
            var added = muts[i].addedNodes;
            for (var j = 0; j < added.length; j++) {
              var n = added[j];
              if (n.nodeType !== 1) continue;
              touched = true;
              if (!cosmetic.generichide) {
                collectNode(n);
                if (n.querySelectorAll) {
                  var kids = n.querySelectorAll('[id],[class]');
                  for (var k = 0; k < kids.length && k < 200; k++) collectNode(kids[k]);
                }
              }
            }
          }
          if (touched) scheduleFlush();
        });
        mo.observe(document.documentElement, { childList: true, subtree: true });
      }
    };

    if (document.readyState === 'loading') {
      document.addEventListener('DOMContentLoaded', startDomObserver, { once: true });
    } else {
      startDomObserver();
    }
  } catch (e) {}
})();";

    [ClassInterface(ClassInterfaceType.AutoDual)]
    [ComVisible(true)]
    public class AdBlockHostBridge
    {
        public string GetPagePayload(string url)
        {
            if (string.IsNullOrEmpty(url)) return "";
            if (!SettingsService.Current.AdGuardEnabled) return "";
            if (!HorizonCore.IsAdBlockEngineReady) return "";

            string? cosmeticJson = HorizonCore.GetAdBlockCosmeticResourcesJson(url);
            string? csp = HorizonCore.GetAdBlockCsp(url, url, "document");
            if (string.IsNullOrEmpty(cosmeticJson) && string.IsNullOrEmpty(csp)) return "";

            var sb = new StringBuilder(256);
            sb.Append('{');
            sb.Append("\"cosmetic\":");
            sb.Append(string.IsNullOrEmpty(cosmeticJson) ? "null" : cosmeticJson);
            sb.Append(",\"csp\":");
            sb.Append(string.IsNullOrEmpty(csp) ? "null" : JsonSerializer.Serialize(csp));
            sb.Append('}');
            return sb.ToString();
        }

        public string GetHiddenSelectors(string classesJson, string idsJson, string exceptionsJson)
        {
            if (!SettingsService.Current.AdGuardEnabled) return "";
            if (!HorizonCore.IsAdBlockEngineReady) return "";
            return HorizonCore.GetAdBlockHiddenClassIdSelectorsJson(classesJson, idsJson, exceptionsJson) ?? "";
        }
    }

    public static void ReloadEngine()
    {
        EnsureBraveEngineLoaded(forceRebuild: true);
    }

    public static void Attach(CoreWebView2 core)
    {
        if (core == null) return;
        if (!_hookedCores.TryAdd(core, new object())) return;   

        EnsureHostsListLoaded();
        EnsureBraveEngineLoaded(forceRebuild: false);

        foreach (var ctx in SubresourceContexts)
        {
            try { core.AddWebResourceRequestedFilter("*", ctx); } catch { }
        }

        core.NavigationStarting += (s, e) =>
        {
            if (s is not CoreWebView2 c) return;
            if (Uri.TryCreate(e.Uri, UriKind.Absolute, out var navUri))
            {
                _topHosts[c] = navUri.Host;
                _topUrls[c] = e.Uri;
            }

            if (SettingsService.Current.AdGuardEnabled &&
                HorizonCore.IsAdBlockEngineReady &&
                (e.Uri.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
                 e.Uri.StartsWith("https://", StringComparison.OrdinalIgnoreCase)))
            {
                string? resJson = HorizonCore.CheckAdBlockNetworkJson(e.Uri, e.Uri, "document", "GET");
                if (!string.IsNullOrEmpty(resJson))
                {
                    try
                    {
                        using var doc = JsonDocument.Parse(resJson);
                        if (doc.RootElement.TryGetProperty("rewritten_url", out var rwProp) &&
                            rwProp.ValueKind == JsonValueKind.String)
                        {
                            string? rewritten = rwProp.GetString();
                            if (!string.IsNullOrEmpty(rewritten) &&
                                !string.Equals(rewritten, e.Uri, StringComparison.Ordinal))
                            {
                                e.Cancel = true;
                                Interlocked.Increment(ref _totalBlocked);
                                c.Navigate(rewritten);
                            }
                        }
                    }
                    catch { }
                }
            }
        };

        core.WebResourceRequested += OnWebResourceRequested;

        try
        {
            core.Settings.AreHostObjectsAllowed = true;
            core.AddHostObjectToScript("hzAdblock", new AdBlockHostBridge());
        }
        catch (Exception ex)
        {
            LogService.Debug("adblock", () => $"Host object attach skipped: {ex.Message}");
        }

        _ = core.AddScriptToExecuteOnDocumentCreatedAsync(BraveCosmeticBootstrapScript);

        _ = core.AddScriptToExecuteOnDocumentCreatedAsync(CosmeticAdBlockScript);
        _ = core.AddScriptToExecuteOnDocumentCreatedAsync(YouTubeAdShieldScript);
    }   

    private static string MapResourceType(CoreWebView2WebResourceContext ctx) => ctx switch
    {
        CoreWebView2WebResourceContext.Script => "script",
        CoreWebView2WebResourceContext.Image => "image",
        CoreWebView2WebResourceContext.Stylesheet => "stylesheet",
        CoreWebView2WebResourceContext.XmlHttpRequest => "xmlhttprequest",
        CoreWebView2WebResourceContext.Fetch => "fetch",
        CoreWebView2WebResourceContext.Media => "media",
        CoreWebView2WebResourceContext.Font => "font",
        CoreWebView2WebResourceContext.Ping => "ping",
        CoreWebView2WebResourceContext.Document => "subdocument",
        _ => "other"
    };

    private static CoreWebView2WebResourceResponse? TryCreateRedirectResponse(CoreWebView2 core, string dataUri)
    {
        try
        {
            int commaIdx = dataUri.IndexOf(',');
            if (commaIdx < 5) return null;
            string meta = dataUri.Substring(5, commaIdx - 5);
            string payload = dataUri.Substring(commaIdx + 1);
            bool isBase64 = meta.EndsWith(";base64", StringComparison.OrdinalIgnoreCase);
            string mime = meta.Split(';')[0];
            if (string.IsNullOrWhiteSpace(mime)) mime = "text/plain";
            byte[] bytes = isBase64
                ? Convert.FromBase64String(payload)
                : Encoding.UTF8.GetBytes(Uri.UnescapeDataString(payload));
            var stream = new MemoryStream(bytes);
            return core.Environment.CreateWebResourceResponse(
                stream,
                200,
                "OK",
                $"Content-Type: {mime}\r\nAccess-Control-Allow-Origin: *");
        }
        catch
        {
            return null;
        }
    }

    private static void OnWebResourceRequested(object? sender, CoreWebView2WebResourceRequestedEventArgs e)
    {
        if (sender is not CoreWebView2 core) return;

        var s = SettingsService.Current;
        if (!s.AdGuardEnabled) return;

        string rawUri = e.Request?.Uri ?? "";
        if (string.IsNullOrEmpty(rawUri)) return;
        if (rawUri.StartsWith("chrome-extension://", StringComparison.OrdinalIgnoreCase) ||
            rawUri.StartsWith("horizon://", StringComparison.OrdinalIgnoreCase) ||
            rawUri.StartsWith("data:", StringComparison.OrdinalIgnoreCase) ||
            rawUri.StartsWith("blob:", StringComparison.OrdinalIgnoreCase) ||
            rawUri.StartsWith("about:", StringComparison.OrdinalIgnoreCase))
            return;

        bool block = false;

        if (s.AdGuard_BlockAds)
        {
            string reqType = MapResourceType(e.ResourceContext);
            string method = e.Request?.Method ?? "GET";
            string? sourceUrl = core.Source;
            if (string.IsNullOrEmpty(sourceUrl) || sourceUrl.StartsWith("about:", StringComparison.OrdinalIgnoreCase))
                sourceUrl = null;
            string? resJson = HorizonCore.CheckAdBlockNetworkJson(rawUri, sourceUrl ?? rawUri, reqType, method);
            if (string.IsNullOrEmpty(resJson)) return;

            try
            {
                using var doc = JsonDocument.Parse(resJson);
                var root = doc.RootElement;

                if (!s.AdGuard_StrictMode &&
                    root.TryGetProperty("redirect", out var redirProp) &&
                    redirProp.ValueKind == JsonValueKind.String)
                {
                    string? dataUri = redirProp.GetString();
                    if (!string.IsNullOrEmpty(dataUri) &&
                        dataUri.StartsWith("data:", StringComparison.OrdinalIgnoreCase))
                    {
                        var redirResp = TryCreateRedirectResponse(core, dataUri);
                        if (redirResp != null)
                        {
                            e.Response = redirResp;
                            Interlocked.Increment(ref _totalBlocked);
                            return;
                        }
                    }
                }

                if (root.TryGetProperty("rewritten_url", out var rwProp) &&
                    rwProp.ValueKind == JsonValueKind.String)
                {
                    string? rewritten = rwProp.GetString();
                    if (!string.IsNullOrEmpty(rewritten) &&
                        !string.Equals(rewritten, rawUri, StringComparison.Ordinal))
                    {
                        e.Response = core.Environment.CreateWebResourceResponse(
                            null,
                            307,
                            "Temporary Redirect",
                            $"Location: {rewritten}");
                        Interlocked.Increment(ref _totalBlocked);
                        return;
                    }
                }

                if (root.TryGetProperty("matched", out var matchProp) && matchProp.GetBoolean())
                {
                    e.Response = core.Environment.CreateWebResourceResponse(null, 307, "Temporary Redirect", "Location: about:blank");
                    Interlocked.Increment(ref _totalBlocked);
                }
            }
            catch { }
            return;
        }

        if (!Uri.TryCreate(rawUri, UriKind.Absolute, out var uri)) return;
        string host = uri.Host;
        if (string.IsNullOrEmpty(host)) return;

        _topHosts.TryGetValue(core, out string? topHost);
        bool isFirstParty = !string.IsNullOrEmpty(topHost) && IsSameRegistrableHost(host, topHost);

        if (s.AdGuard_BlockAds &&
            (host.Equals("ads.tiktok.com", StringComparison.OrdinalIgnoreCase) ||
             host.EndsWith(".ads.tiktok.com", StringComparison.OrdinalIgnoreCase)))
            block = true;

        if (block)
            return;

        if (s.AdGuard_BlockAds)
        {
            if (IsExplicitAdUrl(rawUri, uri))
                block = true;
            else if (!isFirstParty && (MatchesDomainSet(host, _adDomains) || MatchesDomainSet(host, _syncedHosts)))
                block = true;
        }

        if (!block && s.AdGuard_BlockTrackers && !isFirstParty && MatchesDomainSet(host, _trackerDomains))
            block = true;

        if (!block && s.AdGuard_BlockAnnoyances && !isFirstParty && MatchesDomainSet(host, _annoyanceDomains))
            block = true;

        if (!block && s.AdGuard_SocialWidgets && !isFirstParty && MatchesDomainSet(host, _socialDomains))
            block = true;

        if (!block) return;

        try
        {
            e.Response = core.Environment.CreateWebResourceResponse(null, 307, "Temporary Redirect", "Location: about:blank");
            Interlocked.Increment(ref _totalBlocked);
        }
        catch { }
    }

    private static string BuildConfigKey()
    {
        var s = SettingsService.Current;
        return $"{s.AdGuard_BlockAds}|{s.AdGuard_BlockTrackers}|{s.AdGuard_BlockAnnoyances}|{s.AdGuard_SocialWidgets}|{s.AdGuard_StrictMode}";
    }

    private static void EnsureBraveEngineLoaded(bool forceRebuild)
    {
        if (!HorizonCore.IsAvailable) return;

        string targetKey = BuildConfigKey();
        if (!forceRebuild && HorizonCore.IsAdBlockEngineReady && _activeConfigKey == targetKey)
            return;

        if (Interlocked.Exchange(ref _braveSyncRunning, 1) == 1) return;

        _ = Task.Run(async () =>
        {
            try
            {
                Directory.CreateDirectory(BraveCacheDir);
                string? resourcesJson = File.Exists(BraveResourcesPath)
                    ? await File.ReadAllTextAsync(BraveResourcesPath).ConfigureAwait(false)
                    : null;

                string cachedKey = File.Exists(BraveMetaPath)
                    ? (await File.ReadAllTextAsync(BraveMetaPath).ConfigureAwait(false)).Trim()
                    : "";

                bool datFresh = !forceRebuild &&
                                File.Exists(BraveDatPath) &&
                                cachedKey == targetKey &&
                                (DateTime.UtcNow - File.GetLastWriteTimeUtc(BraveDatPath)).TotalDays < 3.0;

                if (!HorizonCore.IsAdBlockEngineReady && File.Exists(BraveDatPath))
                {
                    if (HorizonCore.LoadAdBlockDat(BraveDatPath, resourcesJson))
                    {
                        _activeConfigKey = cachedKey;
                        LogService.Write("ADBLOCK", "Loaded Brave adblock-rust engine from cached engine.dat.");
                    }
                }

                if (datFresh && HorizonCore.IsAdBlockEngineReady && !string.IsNullOrEmpty(resourcesJson))
                    return;

                using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(25) };
                http.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent", "HorizonBrowser/1.0");

                bool resourcesStale = string.IsNullOrEmpty(resourcesJson) ||
                                      !File.Exists(BraveResourcesPath) ||
                                      (DateTime.UtcNow - File.GetLastWriteTimeUtc(BraveResourcesPath)).TotalDays >= 3.0;
                if (resourcesStale)
                {
                    string? assembled = await DownloadAndAssembleBraveResourcesAsync(http).ConfigureAwait(false);
                    if (!string.IsNullOrEmpty(assembled))
                    {
                        resourcesJson = assembled;
                        await File.WriteAllTextAsync(BraveResourcesPath, resourcesJson).ConfigureAwait(false);
                    }
                }

                var urls = new List<string>();
                var s = SettingsService.Current;
                if (s.AdGuard_BlockAds) urls.AddRange(BraveAdsLists);
                if (s.AdGuard_BlockTrackers) urls.AddRange(BravePrivacyLists);
                if (s.AdGuard_BlockAnnoyances) urls.AddRange(BraveAnnoyanceLists);
                if (s.AdGuard_SocialWidgets) urls.AddRange(BraveSocialLists);
                if (s.AdGuard_StrictMode) urls.AddRange(BraveStrictLists);

                if (urls.Count == 0)
                    urls.AddRange(BraveAdsLists);

                var downloadTasks = urls.Select(async u =>
                {
                    try { return await http.GetStringAsync(u).ConfigureAwait(false); }
                    catch { return string.Empty; }
                }).ToArray();

                string[] listContents = await Task.WhenAll(downloadTasks).ConfigureAwait(false);
                var combined = new StringBuilder(1024 * 1024);
                int fetchedCount = 0;
                foreach (var content in listContents)
                {
                    if (string.IsNullOrWhiteSpace(content)) continue;
                    combined.AppendLine(content);
                    fetchedCount++;
                }
                combined.AppendLine("||ads.tiktok.com^");
                combined.AppendLine("||notify.bugsnag.com^");
                combined.AppendLine("||sessions.bugsnag.com^");
                combined.AppendLine("||api.bugsnag.com^");
                combined.AppendLine("||app.bugsnag.com^");
                combined.AppendLine("||browser.sentry-cdn.com^");
                combined.AppendLine("||app.getsentry.com^");
                combined.AppendLine("/pagead.js$domain=adblock.turtlecute.org");
                combined.AppendLine("/ads.js$domain=adblock.turtlecute.org");
                combined.AppendLine("||ads.js^");

                if (fetchedCount > 0 && HorizonCore.InitAdBlockFromLists(combined.ToString(), resourcesJson, BraveDatPath))
                {
                    _activeConfigKey = targetKey;
                    await File.WriteAllTextAsync(BraveMetaPath, targetKey).ConfigureAwait(false);
                    LogService.Write("ADBLOCK", $"Compiled Brave adblock-rust engine from {fetchedCount}/{urls.Count} filter lists.");
                }
            }
            catch (Exception ex)
            {
                LogService.Write("ADBLOCK", $"Brave engine sync failed (fallback active): {ex.Message}");
            }
            finally
            {
                Interlocked.Exchange(ref _braveSyncRunning, 0);
            }
        });
    }

    private static async Task<string?> DownloadAndAssembleBraveResourcesAsync(HttpClient http)
    {
        try
        {
            byte[] zipBytes = await http.GetByteArrayAsync(BraveResourcesZipUrl).ConfigureAwait(false);
            using var ms = new MemoryStream(zipBytes);
            using var archive = new ZipArchive(ms, ZipArchiveMode.Read);

            var metaEntry = archive.Entries.FirstOrDefault(e =>
                e.FullName.EndsWith("/resources/metadata.json", StringComparison.OrdinalIgnoreCase) ||
                e.FullName.EndsWith("metadata.json", StringComparison.OrdinalIgnoreCase));
            if (metaEntry == null) return null;

            string basePrefix = metaEntry.FullName.Substring(0, metaEntry.FullName.Length - "metadata.json".Length);
            string metaText;
            using (var sr = new StreamReader(metaEntry.Open(), Encoding.UTF8))
                metaText = await sr.ReadToEndAsync().ConfigureAwait(false);

            using var doc = JsonDocument.Parse(metaText);
            if (doc.RootElement.ValueKind != JsonValueKind.Array) return null;

            var entryMap = archive.Entries.ToDictionary(e => e.FullName.Replace('\\', '/'), e => e, StringComparer.OrdinalIgnoreCase);
            var outList = new List<Dictionary<string, object>>();

            foreach (var item in doc.RootElement.EnumerateArray())
            {
                string? name = item.TryGetProperty("name", out var nProp) ? nProp.GetString() : null;
                string? relPath = item.TryGetProperty("resourcePath", out var pProp) ? pProp.GetString() : null;
                if (string.IsNullOrEmpty(name) || string.IsNullOrEmpty(relPath)) continue;

                string normalized = (basePrefix + relPath.TrimStart('/')).Replace('\\', '/');
                if (!entryMap.TryGetValue(normalized, out var resEntry)) continue;

                byte[] fileBytes;
                using (var es = resEntry.Open())
                using (var buf = new MemoryStream())
                {
                    await es.CopyToAsync(buf).ConfigureAwait(false);
                    fileBytes = buf.ToArray();
                }

                string contentType = item.TryGetProperty("contentType", out var ctProp)
                    ? (ctProp.GetString() ?? "text/plain")
                    : "text/plain";

                var aliases = new List<string>();
                if (item.TryGetProperty("aliases", out var aProp) && aProp.ValueKind == JsonValueKind.Array)
                {
                    foreach (var a in aProp.EnumerateArray())
                    {
                        var sv = a.GetString();
                        if (!string.IsNullOrEmpty(sv)) aliases.Add(sv);
                    }
                }

                object kindObj = string.Equals(contentType, "template", StringComparison.OrdinalIgnoreCase)
                    ? "template"
                    : new Dictionary<string, string> { ["mime"] = contentType };

                outList.Add(new Dictionary<string, object>
                {
                    ["name"] = name,
                    ["aliases"] = aliases,
                    ["kind"] = kindObj,
                    ["content"] = Convert.ToBase64String(fileBytes)
                });
            }

            if (outList.Count == 0) return null;
            LogService.Write("ADBLOCK", $"Assembled {outList.Count} Brave scriptlet/redirect resources.");
            return JsonSerializer.Serialize(outList);
        }
        catch (Exception ex)
        {
            LogService.Debug("adblock", () => $"Brave resources assembly skipped: {ex.Message}");
            return null;
        }
    }

    private static bool IsExplicitAdUrl(string rawUri, Uri uri)
    {
        string pathAndQuery = uri.PathAndQuery;
        if (pathAndQuery.Contains("/pagead/", StringComparison.OrdinalIgnoreCase) ||
            pathAndQuery.Contains("/api/stats/ads", StringComparison.OrdinalIgnoreCase) ||
            pathAndQuery.Contains("/ptracking", StringComparison.OrdinalIgnoreCase) ||
            pathAndQuery.Contains("/get_midroll_info", StringComparison.OrdinalIgnoreCase) ||
            pathAndQuery.Contains("ad_type=", StringComparison.OrdinalIgnoreCase))
            return true;

        if (uri.Host.EndsWith("doubleclick.net", StringComparison.OrdinalIgnoreCase) &&
            pathAndQuery.Contains("/gampad/", StringComparison.OrdinalIgnoreCase))
            return true;

        return false;
    }

    private static bool MatchesDomainSet(string host, HashSet<string> set)
    {
        if (set.Count == 0) return false;
        if (set.Contains(host)) return true;

        int dot = host.IndexOf('.');
        while (dot > 0 && dot < host.Length - 1)
        {
            string parent = host.Substring(dot + 1);
            if (set.Contains(parent)) return true;
            dot = host.IndexOf('.', dot + 1);
        }
        return false;
    }

    private static bool IsSameRegistrableHost(string a, string b)
    {
        if (string.Equals(a, b, StringComparison.OrdinalIgnoreCase)) return true;
        return a.EndsWith("." + b, StringComparison.OrdinalIgnoreCase) ||
               b.EndsWith("." + a, StringComparison.OrdinalIgnoreCase);
    }

    private static void EnsureHostsListLoaded()
    {
        if (Interlocked.Exchange(ref _hostsSyncStarted, 1) == 1) return;

        _ = Task.Run(async () =>
        {
            try
            {
                if (File.Exists(HostsCachePath))
                {
                    LoadHostsFile(HostsCachePath);
                    var age = DateTime.UtcNow - File.GetLastWriteTimeUtc(HostsCachePath);
                    if (age.TotalDays < 3.0) return;
                }

                using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(15) };
                http.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent", "HorizonBrowser/1.0");
                string content = await http.GetStringAsync(
                    "https://pgl.yoyo.org/adservers/serverlist.php?hostformat=hosts&showintro=0&mimetype=plaintext")
                    .ConfigureAwait(false);

                if (!string.IsNullOrWhiteSpace(content) && content.Length > 1024)
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(HostsCachePath)!);
                    await File.WriteAllTextAsync(HostsCachePath, content).ConfigureAwait(false);
                    LoadHostsFile(HostsCachePath);
                }
            }
            catch (Exception ex)
            {
                LogService.Debug("adblock", () => $"hosts sync skipped: {ex.Message}");
            }
        });
    }

    private static void LoadHostsFile(string path)
    {
        var parsed = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (string rawLine in File.ReadLines(path))
        {
            string line = rawLine.Trim();
            if (line.Length == 0 || line[0] == '#') continue;
            var parts = line.Split(new[] { ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries);
            string domain = parts.Length >= 2 ? parts[1] : parts[0];
            if (!string.IsNullOrWhiteSpace(domain) &&
                !domain.Equals("localhost", StringComparison.OrdinalIgnoreCase) &&
                domain.Contains('.'))
            {
                parsed.Add(domain);
            }
        }
        if (parsed.Count > 0)
        {
            _syncedHosts = parsed;
            LogService.Write("ADBLOCK", $"Loaded {parsed.Count} native adblock domains.");
        }
    }
}
