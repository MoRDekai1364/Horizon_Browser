using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Text.Json.Nodes;

namespace Horizon.Stealth.Services;

internal static class InstallationSwitcher
{
    private const string ExeName = "Horizon.Browser.exe";

    public static Dictionary<string, string> Others()
    {
        var found = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (File.Exists(ConfigService.KnownInstallationsFile))
        {
            foreach (string line in File.ReadAllLines(ConfigService.KnownInstallationsFile))
            {
                var parts = line.Split('|');
                if (parts.Length == 2) found[parts[0].TrimEnd('\\', '/')] = parts[1];
            }
        }
        foreach (var installation in InstallationDiscoveryService.DiscoverInstallations())
            found.TryAdd(installation.Path.TrimEnd('\\', '/'), "Horizon_Browser");

        found.Remove(ConfigService.SourceDir.TrimEnd('\\', '/'));
        foreach (string dir in new List<string>(found.Keys))
        {
            if (!File.Exists(Path.Combine(dir, ExeName))) found.Remove(dir);
        }
        return found;
    }

    public static void Open(string dir, string dataFolder, string webAppId)
    {
        string source = WebAppService.GetAppDir(webAppId);
        string target = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            dataFolder, "WebApps", webAppId);
        string manifest = Path.Combine(target, "manifest.json");

        if (!File.Exists(manifest))
        {
            Directory.CreateDirectory(target);
            foreach (string file in Directory.GetFiles(source))
                File.Copy(file, Path.Combine(target, Path.GetFileName(file)), true);

            if (JsonNode.Parse(File.ReadAllText(manifest)) is JsonObject json)
            {
                json["DesktopShortcutPath"] = "";
                json["StartMenuShortcutPath"] = "";
                json["ShareTargetPackageName"] = "";
                json["RegisterInShareMenu"] = false;
                File.WriteAllText(manifest, json.ToJsonString());
            }
        }

        WebAppHostService.AllowForeground();
        Process.Start(new ProcessStartInfo(Path.Combine(dir, ExeName), "--webapp-id=" + webAppId)
        {
            UseShellExecute = true,
            WorkingDirectory = dir
        });
    }
}