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
    private static int _saveScheduled;
    private static string? _pendingJson;

    public static void Save(AppConfig cfg)
    {
        try
        {
            Normalize(cfg);
            var json = JsonSerializer.Serialize(cfg, JsonOptions);
            lock (SaveLock)
            {
                _pendingJson = json;
            }
            if (System.Threading.Interlocked.Exchange(ref _saveScheduled, 1) == 0)
            {
                System.Threading.Tasks.Task.Run(() =>
                {
                    try
                    {
                        while (true)
                        {
                            System.Threading.Thread.Sleep(180);
                            string? toWrite;
                            lock (SaveLock)
                            {
                                toWrite = _pendingJson;
                                _pendingJson = null;
                            }
                            if (toWrite == null) break;
                            var tmp = ConfigPath + ".tmp";
                            File.WriteAllText(tmp, toWrite);
                            File.Move(tmp, ConfigPath, overwrite: true);
                        }
                    }
                    catch
                    {
                    }
                    finally
                    {
                        System.Threading.Interlocked.Exchange(ref _saveScheduled, 0);
                        lock (SaveLock)
                        {
                            if (_pendingJson != null && System.Threading.Interlocked.Exchange(ref _saveScheduled, 1) == 0)
                            {
                                SaveFlushLoop();
                            }
                        }
                    }
                });
            }
        }
        catch
        {
        }
    }

    private static void SaveFlushLoop()
    {
        System.Threading.Tasks.Task.Run(() =>
        {
            try
            {
                string? toWrite;
                lock (SaveLock)
                {
                    toWrite = _pendingJson;
                    _pendingJson = null;
                }
                if (toWrite != null)
                {
                    var tmp = ConfigPath + ".tmp";
                    File.WriteAllText(tmp, toWrite);
                    File.Move(tmp, ConfigPath, overwrite: true);
                }
            }
            catch { }
            finally { System.Threading.Interlocked.Exchange(ref _saveScheduled, 0); }
        });
    }

    public static void FlushNow(AppConfig cfg)
    {
        try
        {
            Normalize(cfg);
            var json = JsonSerializer.Serialize(cfg, JsonOptions);
            lock (SaveLock)
            {
                _pendingJson = null;
            }
            var tmp = ConfigPath + ".tmp";
            File.WriteAllText(tmp, json);
            File.Move(tmp, ConfigPath, overwrite: true);
        }
        catch { }
    }

    private static void Normalize(AppConfig cfg)
    {
        cfg.DayBrightness = AppConfig.Clamp(cfg.DayBrightness);
        cfg.DayContrast = AppConfig.Clamp(cfg.DayContrast);
        cfg.NightBrightness = AppConfig.Clamp(cfg.NightBrightness);
        cfg.NightContrast = AppConfig.Clamp(cfg.NightContrast);
        cfg.GameBrightness = AppConfig.Clamp(cfg.GameBrightness);
        cfg.GameContrast = AppConfig.Clamp(cfg.GameContrast);
        if (cfg.PollSeconds < 2) cfg.PollSeconds = 2;
        if (cfg.PollSeconds > 60) cfg.PollSeconds = 60;
        if (cfg.HudStep < 1) cfg.HudStep = 5;
        if (cfg.HudStep > 25) cfg.HudStep = 25;
        if (string.IsNullOrWhiteSpace(cfg.DayStart)) cfg.DayStart = "07:00";
        if (string.IsNullOrWhiteSpace(cfg.NightStart)) cfg.NightStart = "19:00";
        if (string.IsNullOrWhiteSpace(cfg.PreferredModel)) cfg.PreferredModel = "XG27ACMES";
        cfg.Games ??= new();
    }
}
