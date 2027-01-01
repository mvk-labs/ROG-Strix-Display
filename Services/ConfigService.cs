using System;
using System.IO;
using System.Text.Encodings.Web;
using System.Text.Json;
using RogBrightness.Models;

namespace RogBrightness.Services;

public static class ConfigService
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        PropertyNameCaseInsensitive = true,
    };

    public static string AppDirectory => AppDomain.CurrentDomain.BaseDirectory;
    public static string ConfigPath => Path.Combine(AppDirectory, "config.json");

    public static AppConfig Load()
    {
        try
        {
            if (File.Exists(ConfigPath))
            {
                var json = File.ReadAllText(ConfigPath);
                var cfg = JsonSerializer.Deserialize<AppConfig>(json, JsonOptions);
                if (cfg != null)
                {
                    Normalize(cfg);
                    return cfg;
                }
            }
        }
        catch
        {
        }
        return new AppConfig();
    }

    private static readonly object SaveLock = new();
    private static readonly object FileIoLock = new();
    private static int _saveScheduled;
    private static string? _pendingJson;
    private static long _pendingVersion;
    private static long _writtenVersion;

    public static void Save(AppConfig cfg)
    {
        try
        {
            Normalize(cfg);
            var json = JsonSerializer.Serialize(cfg, JsonOptions);
            lock (SaveLock)
            {
                _pendingJson = json;
                _pendingVersion++;
            }
            ScheduleFlushLoop();
        }
        catch
        {
        }
    }

    private static void ScheduleFlushLoop()
    {
        if (System.Threading.Interlocked.Exchange(ref _saveScheduled, 1) != 0)
            return;

        System.Threading.Tasks.Task.Run(() =>
        {
            try
            {
                while (true)
                {
                    System.Threading.Thread.Sleep(180);
                    string? toWrite;
                    long version;
                    lock (SaveLock)
                    {
                        toWrite = _pendingJson;
                        version = _pendingVersion;
                        _pendingJson = null;
                    }
                    if (toWrite == null) break;
                    WriteFileAtomic(toWrite, version);
                }
            }
            catch
            {
            }
            finally
            {
                System.Threading.Interlocked.Exchange(ref _saveScheduled, 0);
                bool hasMore;
                lock (SaveLock) hasMore = _pendingJson != null;
                if (hasMore) ScheduleFlushLoop();
            }
        });
    }

    public static void FlushNow(AppConfig cfg)
    {
        try
        {
            Normalize(cfg);
            var json = JsonSerializer.Serialize(cfg, JsonOptions);
            long version;
            lock (SaveLock)
            {
                _pendingJson = null;
                version = ++_pendingVersion;
            }
            WriteFileAtomic(json, version);
        }
        catch { }
    }

    private static void WriteFileAtomic(string json, long version)
    {
        lock (FileIoLock)
        {
            if (version < _writtenVersion) return;
            var tmp = ConfigPath + ".tmp";
            File.WriteAllText(tmp, json);
            File.Move(tmp, ConfigPath, overwrite: true);
            _writtenVersion = version;
        }
    }

    private static void Normalize(AppConfig cfg)
    {
        cfg.DayBrightness = AppConfig.Clamp(cfg.DayBrightness);
        cfg.DayContrast = AppConfig.Clamp(cfg.DayContrast);
        cfg.NightBrightness = AppConfig.Clamp(cfg.NightBrightness);
        cfg.NightContrast = AppConfig.Clamp(cfg.NightContrast);
        cfg.GameBrightness = AppConfig.Clamp(cfg.GameBrightness);
        cfg.GameContrast = AppConfig.Clamp(cfg.GameContrast);
        cfg.IdleBlackoutMinutes = Math.Clamp(cfg.IdleBlackoutMinutes, 0, 1440);
        if (cfg.PollSeconds < 2) cfg.PollSeconds = 2;
        if (cfg.PollSeconds > 60) cfg.PollSeconds = 60;
        if (cfg.HudStep < 1) cfg.HudStep = 5;
        if (cfg.HudStep > 25) cfg.HudStep = 25;
        if (string.IsNullOrWhiteSpace(cfg.DayStart)) cfg.DayStart = "07:00";
        if (string.IsNullOrWhiteSpace(cfg.NightStart)) cfg.NightStart = "19:00";
        if (string.IsNullOrWhiteSpace(cfg.PreferredModel)) cfg.PreferredModel = "XG27ACMES";
        cfg.AppProfiles ??= new();
        cfg.Games ??= new();
    }
}
