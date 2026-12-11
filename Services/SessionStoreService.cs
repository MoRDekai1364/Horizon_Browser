using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Horizon.Stealth.Services;

public sealed class SessionTabEntry
{
    public string Url { get; set; } = "";
    public string Title { get; set; } = "";
}

public sealed class SessionSnapshot
{
    public int Version { get; set; } = 1;
    public string InstallKey { get; set; } = "";
    public string InstallPath { get; set; } = "";
    public DateTime SavedUtc { get; set; } = DateTime.UtcNow;
    public List<SessionTabEntry> Tabs { get; set; } = new();
}

public static class SessionStoreService
{
    private const string HomeSentinel = "horizon://home";

    private static readonly object _gate = new();
    private static readonly JsonSerializerOptions _json = new() { WriteIndented = true };
    private static bool _rotated;

    public static string InstallPath { get; } = NormalizeInstallPath(AppContext.BaseDirectory);
    public static string InstallKey { get; } = ComputeKey(InstallPath);

    private static string Folder => Path.Combine(ConfigService.UserDataRoot, "sessions");
    private static string CurrentFile => Path.Combine(Folder, $"session_{InstallKey}.current.json");
    private static string PreviousFile => Path.Combine(Folder, $"session_{InstallKey}.previous.json");

    private static string NormalizeInstallPath(string path)
    {
        try
        {
            return Path.GetFullPath(path).TrimEnd('\\', '/').ToLowerInvariant();
        }
        catch
        {
            return (path ?? "").TrimEnd('\\', '/').ToLowerInvariant();
        }
    }

    private static string ComputeKey(string normalizedPath)
    {
        byte[] hash = SHA256.HashData(Encoding.UTF8.GetBytes(normalizedPath));
        return Convert.ToHexString(hash)[..16].ToLowerInvariant();
    }

    private static bool IsMeaningful(SessionSnapshot snap)
    {
        return snap.Tabs.Any(t =>
            !string.IsNullOrWhiteSpace(t.Url) &&
            !string.Equals(t.Url.Trim().TrimEnd('/'), HomeSentinel, StringComparison.OrdinalIgnoreCase));
    }

    private static SessionSnapshot? Read(string path)
    {
        try
        {
            if (!File.Exists(path)) return null;
            var snap = JsonSerializer.Deserialize<SessionSnapshot>(File.ReadAllText(path, Encoding.UTF8), _json);
            if (snap == null) return null;
            if (!string.Equals(snap.InstallKey, InstallKey, StringComparison.Ordinal)) return null;
            snap.Tabs ??= new List<SessionTabEntry>();
            return snap;
        }
        catch (Exception ex)
        {
            LogService.Write("SESSION", $"Could not read session file '{Path.GetFileName(path)}': {ex.Message}");
            return null;
        }
    }

    private static void WriteAtomic(string path, SessionSnapshot snap)
    {
        Directory.CreateDirectory(Folder);
        string tmp = path + ".tmp";
        File.WriteAllText(tmp, JsonSerializer.Serialize(snap, _json), new UTF8Encoding(false));
        File.Move(tmp, path, true);
    }

    private static void EnsureRotated()
    {
        if (_rotated) return;
        lock (_gate)
        {
            if (_rotated) return;
            _rotated = true;
            try
            {
                var current = Read(CurrentFile);
                if (current != null && IsMeaningful(current))
                {
                    Directory.CreateDirectory(Folder);
                    File.Move(CurrentFile, PreviousFile, true);
                }
                else if (File.Exists(CurrentFile))
                {
                    File.Delete(CurrentFile);
                }
            }
            catch (Exception ex)
            {
                LogService.Write("SESSION", $"Session rotation failed: {ex.Message}");
            }
        }
    }

    public static void SaveCurrent(IEnumerable<SessionTabEntry> tabs)
    {
        EnsureRotated();
        var list = tabs.Where(t => !string.IsNullOrWhiteSpace(t.Url)).ToList();
        if (list.Count == 0) return;
        lock (_gate)
        {
            try
            {
                WriteAtomic(CurrentFile, new SessionSnapshot
                {
                    InstallKey = InstallKey,
                    InstallPath = InstallPath,
                    SavedUtc = DateTime.UtcNow,
                    Tabs = list
                });
            }
            catch (Exception ex)
            {
                LogService.Write("SESSION", $"Session save failed: {ex.Message}");
            }
        }
    }

    public static SessionSnapshot? LoadPrevious()
    {
        EnsureRotated();
        lock (_gate)
        {
            var snap = Read(PreviousFile);
            if (snap == null || snap.Tabs.Count == 0) return null;
            return snap;
        }
    }

    public static void ClearPrevious()
    {
        lock (_gate)
        {
            try
            {
                if (File.Exists(PreviousFile)) File.Delete(PreviousFile);
            }
            catch (Exception ex)
            {
                LogService.Write("SESSION", $"Could not clear previous session: {ex.Message}");
            }
        }
    }
}
