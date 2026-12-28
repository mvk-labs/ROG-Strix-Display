using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text.Json;
using RogBrightness.Models;

namespace RogBrightness.Services;

public static class GameDetectorService
{
    private const string DwcGameListPath = @"C:\ProgramData\ASUS\DisplayWidgetCenter\UserConfig\GameList.json";
    private const int QunsRunningD3dFullScreen = 3;

    private static readonly HashSet<int> DwcGameModeIds = new() { 4, 5, 6, 7 }; // Racing, RPG, FPS, MOBA

    private static readonly HashSet<string> IgnoredFullscreenExes = new(StringComparer.OrdinalIgnoreCase)
    {
        "explorer.exe", "chrome.exe", "msedge.exe", "firefox.exe", "opera.exe", "brave.exe",
        "vlc.exe", "mpv.exe", "wmplayer.exe", "antigravity.exe", "code.exe",
        "applicationframehost.exe", "shellexperiencehost.exe", "searchhost.exe",
        "systemsettings.exe", "lockapp.exe", "python.exe", "pythonw.exe",
        "discord.exe", "spotify.exe", "displaywidgetcenter.exe", "nvidia overlay.exe",
        "coreshift.exe", "msi control center.exe", "rog parlaklık kontrol.exe",
    };

    private static readonly HashSet<string> SystemNoise = new(StringComparer.OrdinalIgnoreCase)
    {
        "system", "idle", "registry", "svchost", "csrss", "wininit", "winlogon",
        "services", "lsass", "smss", "dwm", "conhost", "fontdrvhost", "taskhostw",
        "sihost", "ctfmon", "explorer", "searchhost", "shellexperiencehost",
        "runtimebroker", "dllhost", "python", "pythonw", "audiodg", "spoolsv",
        "wmiprvse", "memory compression", "rog parlaklık kontrol", "coreshift", "msi control center",
    };

    private static readonly object CacheLock = new();
    private static DateTime _cachedMtime = DateTime.MinValue;
    private static Dictionary<string, string> _cachedDwcLabels = new(StringComparer.OrdinalIgnoreCase);
    private static List<DwcGameEntry> _cachedDwcEntries = new();

    public static (Dictionary<string, string> labels, List<DwcGameEntry> entries) LoadDwcGames()
    {
        try
        {
            if (!File.Exists(DwcGameListPath))
                return (new(StringComparer.OrdinalIgnoreCase), new());

            var mtime = File.GetLastWriteTimeUtc(DwcGameListPath);
            lock (CacheLock)
            {
                if (mtime == _cachedMtime && _cachedDwcEntries.Count > 0)
                    return (_cachedDwcLabels, _cachedDwcEntries);

                var json = File.ReadAllText(DwcGameListPath);
                using var doc = JsonDocument.Parse(json);
                var labels = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                var entries = new List<DwcGameEntry>();

                if (doc.RootElement.ValueKind == JsonValueKind.Array)
                {
                    foreach (var item in doc.RootElement.EnumerateArray())
                    {
                        if (!item.TryGetProperty("ModeName", out var modeProp) || modeProp.ValueKind != JsonValueKind.Number)
                            continue;
                        var modeId = modeProp.GetInt32();
                        if (!DwcGameModeIds.Contains(modeId)) continue;

                        if (!item.TryGetProperty("AppExeName", out var exeProp)) continue;
                        var exeRaw = (exeProp.GetString() ?? "").Trim();
                        if (string.IsNullOrEmpty(exeRaw)) continue;

                        var exeKey = exeRaw.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? exeRaw : exeRaw + ".exe";
                        var appName = item.TryGetProperty("AppName", out var nameProp)
                            ? (nameProp.GetString() ?? exeRaw).Trim()
                            : exeRaw;

                        if (!labels.ContainsKey(exeKey))
                        {
                            labels[exeKey] = appName;
                            entries.Add(new DwcGameEntry { ExeName = exeKey, AppName = appName, ModeId = modeId });
                        }
                    }
                }

                _cachedMtime = mtime;
                _cachedDwcLabels = labels;
                _cachedDwcEntries = entries.OrderBy(e => e.AppName, StringComparer.OrdinalIgnoreCase).ToList();
                return (_cachedDwcLabels, _cachedDwcEntries);
            }
        }
        catch
        {
            return (new(StringComparer.OrdinalIgnoreCase), new());
        }
    }

    public static string? DetectRunningGame(IEnumerable<string> gameList, bool detectD3d, bool useDwcGameList)
    {
        var wanted = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var g in gameList)
        {
            if (string.IsNullOrWhiteSpace(g)) continue;
            var clean = g.Trim();
            wanted.Add(clean.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? clean : clean + ".exe");
        }

        Dictionary<string, string>? dwcLabels = null;
        if (useDwcGameList)
        {
            var (labels, _) = LoadDwcGames();
            dwcLabels = labels;
            foreach (var k in labels.Keys) wanted.Add(k);
        }

        if (wanted.Count > 0)
        {
            foreach (var proc in Process.GetProcesses())
            {
                try
                {
                    var exeName = proc.ProcessName + ".exe";
                    if (wanted.Contains(exeName))
                    {
                        if (dwcLabels != null && dwcLabels.TryGetValue(exeName, out var label))
                            return label;
                        return exeName;
                    }
                }
                catch { }
                finally { proc.Dispose(); }
            }
        }

        if (detectD3d)
            return DetectD3dFullscreenGame();

        return null;
    }

    public static AppBrightnessProfile? DetectRunningAppProfile(IEnumerable<AppBrightnessProfile>? profiles)
    {
        if (profiles == null) return null;
        var map = new Dictionary<string, AppBrightnessProfile>(StringComparer.OrdinalIgnoreCase);
        foreach (var p in profiles)
        {
            if (string.IsNullOrWhiteSpace(p.ExeName)) continue;
            var clean = p.ExeName.Trim();
            var key = clean.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? clean : clean + ".exe";
            if (!map.ContainsKey(key)) map[key] = p;
        }
        if (map.Count == 0) return null;

        foreach (var proc in Process.GetProcesses())
        {
            try
            {
                var exeName = proc.ProcessName + ".exe";
                if (map.TryGetValue(exeName, out var profile))
                    return profile;
            }
            catch { }
            finally { proc.Dispose(); }
        }
        return null;
    }

    public static string? DetectD3dFullscreenGame()
    {
        try
        {
            if (SHQueryUserNotificationState(out var state) != 0)
                return null;
            if (state != QunsRunningD3dFullScreen)
                return null;

            var fg = GetForegroundExeName();
            if (!string.IsNullOrEmpty(fg) && IgnoredFullscreenExes.Contains(fg))
                return null;

            return string.IsNullOrEmpty(fg) ? "Tam Ekran Oyun" : fg;
        }
        catch
        {
            return null;
        }
    }

    public static List<string> ListActiveUserApps()
    {
        var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var proc in Process.GetProcesses())
        {
            try
            {
                var name = proc.ProcessName;
                if (string.IsNullOrWhiteSpace(name) || SystemNoise.Contains(name))
                    continue;
                if (proc.WorkingSet64 < 15L * 1024 * 1024)
                    continue;
                set.Add(name + ".exe");
            }
            catch { }
            finally { proc.Dispose(); }
        }
        return set.OrderBy(s => s, StringComparer.OrdinalIgnoreCase).ToList();
    }

    private static string GetForegroundExeName()
    {
        try
        {
            var hwnd = GetForegroundWindow();
            if (hwnd == IntPtr.Zero) return "";
            GetWindowThreadProcessId(hwnd, out var pid);
            if (pid == 0) return "";
            using var proc = Process.GetProcessById((int)pid);
            return proc.ProcessName + ".exe";
        }
        catch
        {
            return "";
        }
    }

    [DllImport("shell32.dll")]
    private static extern int SHQueryUserNotificationState(out int pquns);

    [DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint lpdwProcessId);
}
