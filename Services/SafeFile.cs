using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Threading;

namespace Horizon.Stealth.Services;

public static class SafeFile
{
    private static readonly object Gate = new();
    private static readonly HashSet<string> Blocked = new(StringComparer.OrdinalIgnoreCase);
    private static readonly HashSet<string> Notified = new(StringComparer.OrdinalIgnoreCase);

    public static bool IsBlocked(string path)
    {
        lock (Gate) return Blocked.Contains(path);
    }

    public static T? Load<T>(string path, Func<string, T?> parse) where T : class
    {
        lock (Gate)
        {
            string backup = path + ".bak";
            bool mainExists = File.Exists(path);

            if (!mainExists && !File.Exists(backup))
            {
                Blocked.Remove(path);
                return null;
            }

            if (mainExists)
            {
                var result = TryRead(path, parse, out bool inaccessible);
                if (result != null)
                {
                    Blocked.Remove(path);
                    return result;
                }

                if (inaccessible)
                {
                    Block(path, "could not be opened. It was left untouched and changes to it will not be saved.");
                    return null;
                }

                if (!TryPreserve(path))
                {
                    Block(path, "is damaged and could not be copied aside. Changes to it will not be saved.");
                    return null;
                }
            }

            var recovered = TryRead(backup, parse, out _);
            if (recovered != null)
            {
                try
                {
                    File.Copy(backup, path, true);
                    Blocked.Remove(path);
                    Notify(path, "was damaged or missing and has been restored from its last good copy.");
                    return recovered;
                }
                catch (Exception ex)
                {
                    LogService.RecordCrash(ex, "SafeFile.Recover");
                }
            }

            Block(path, "could not be recovered. Changes to it will not be saved. Restore a backup from Settings.");
            return null;
        }
    }

    public static void WriteJson(string path, string json)
    {
        lock (Gate)
        {
            if (Blocked.Contains(path))
            {
                LogService.Write("SAFEFILE", $"Save blocked: {path}");
                return;
            }

            string tmp = $"{path}.{Environment.ProcessId}.tmp";
            string backupTmp = tmp + ".bak";

            try
            {
                byte[] bytes = new UTF8Encoding(false).GetBytes(json);
                using (var stream = new FileStream(tmp, FileMode.Create, FileAccess.Write, FileShare.None, 4096, FileOptions.WriteThrough))
                {
                    stream.Write(bytes, 0, bytes.Length);
                    stream.Flush(true);
                }

                if (IsValidJson(path))
                {
                    File.Copy(path, backupTmp, true);
                    File.Move(backupTmp, path + ".bak", true);
                }
                else if (File.Exists(path))
                {
                    LogService.Write("SAFEFILE", $"Unreadable file, existing .bak kept: {path}");
                }

                File.Move(tmp, path, true);
            }
            finally
            {
                TryDelete(tmp);
                TryDelete(backupTmp);
            }
        }
    }

    private static T? TryRead<T>(string path, Func<string, T?> parse, out bool inaccessible) where T : class
    {
        inaccessible = false;
        if (!File.Exists(path)) return null;

        for (int attempt = 1; attempt <= 3; attempt++)
        {
            try
            {
                return parse(File.ReadAllText(path));
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
            {
                LogService.Write("SAFEFILE", $"Read attempt {attempt} failed for {path}: {ex.Message}");
                inaccessible = true;
                Thread.Sleep(150);
            }
            catch (Exception ex)
            {
                LogService.RecordCrash(ex, "SafeFile.Parse");
                inaccessible = false;
                return null;
            }
        }

        return null;
    }

    private static bool TryPreserve(string path)
    {
        try
        {
            File.Copy(path, $"{path}.corrupt_{DateTime.Now:yyyyMMdd_HHmmss}", true);
            return true;
        }
        catch (Exception ex)
        {
            LogService.RecordCrash(ex, "SafeFile.Preserve");
            return false;
        }
    }

    private static void Block(string path, string reason)
    {
        Blocked.Add(path);
        Notify(path, reason);
    }

    private static void Notify(string path, string reason)
    {
        string message = $"{Path.GetFileName(path)} {reason}";
        LogService.Write("SAFEFILE", $"{message} ({path})");
        if (!Notified.Add(path)) return;

        System.Windows.Application.Current?.Dispatcher.BeginInvoke(
            System.Windows.Threading.DispatcherPriority.ApplicationIdle,
            new Action(() => System.Windows.MessageBox.Show($"{message}\n\n{path}", "Horizon Browser data")));
    }

    private static bool IsValidJson(string path)
    {
        if (!File.Exists(path)) return false;

        try
        {
            using var stream = File.OpenRead(path);
            using var document = JsonDocument.Parse(stream);
            return true;
        }
        catch (JsonException)
        {
            return false;
        }
    }

    private static void TryDelete(string path)
    {
        try
        {
            if (File.Exists(path)) File.Delete(path);
        }
        catch (Exception ex)
        {
            LogService.Write("SAFEFILE", $"Temp cleanup failed for {path}: {ex.Message}");
        }
    }
}