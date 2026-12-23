    using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Net.Http;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;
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
    private static long _totalBlocked;
    private static int _hostsSyncStarted;

    private static readonly string HostsCachePath = Path.Combine(ConfigService.UserDataRoot, "adblock_hosts.txt");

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
        "tpc.googlesyndication.com", "fundingchoicesmessages.google.com"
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

    public static void Attach(CoreWebView2 core)
    {
        if (core == null) return;
        if (!_hookedCores.TryAdd(core, new object())) return;   

        EnsureHostsListLoaded();

        foreach (var ctx in SubresourceContexts)
        {
            try { core.AddWebResourceRequestedFilter("*", ctx); } catch { }
        }

        core.NavigationStarting += (s, e) =>
        {
            if (s is CoreWebView2 c && Uri.TryCreate(e.Uri, UriKind.Absolute, out var navUri))
                _topHosts[c] = navUri.Host;
        };

        core.WebResourceRequested += OnWebResourceRequested;

        _ = core.AddScriptToExecuteOnDocumentCreatedAsync(CosmeticAdBlockScript);
        _ = core.AddScriptToExecuteOnDocumentCreatedAsync(YouTubeAdShieldScript);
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

        if (!Uri.TryCreate(rawUri, UriKind.Absolute, out var uri)) return;
        string host = uri.Host;
        if (string.IsNullOrEmpty(host)) return;

        _topHosts.TryGetValue(core, out string? topHost);
        bool isFirstParty = !string.IsNullOrEmpty(topHost) && IsSameRegistrableHost(host, topHost);

        bool block = false;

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
            e.Response = core.Environment.CreateWebResourceResponse(null, 204, "No Content", "");
            Interlocked.Increment(ref _totalBlocked);
        }
        catch { }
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
