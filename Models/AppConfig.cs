using System.Collections.Generic;
using System.Text.Json.Serialization;

namespace RogBrightness.Models;

public sealed class AppConfig
{
    [JsonPropertyName("auto_enabled")]
    public bool AutoEnabled { get; set; } = true;

    [JsonPropertyName("apply_contrast")]
    public bool ApplyContrast { get; set; } = false;

    [JsonPropertyName("smooth_transition")]
    public bool SmoothTransition { get; set; } = true;

    [JsonPropertyName("detect_d3d_fullscreen")]
    public bool DetectD3dFullscreen { get; set; } = true;

    [JsonPropertyName("use_dwc_gamelist")]
    public bool UseDwcGameList { get; set; } = true;

    [JsonPropertyName("minimize_to_tray")]
    public bool MinimizeToTray { get; set; } = true;

    [JsonPropertyName("start_minimized")]
    public bool StartMinimized { get; set; } = true;

    [JsonPropertyName("show_mini_overlay")]
    public bool ShowMiniOverlay { get; set; } = true;

    [JsonPropertyName("enable_hotkeys")]
    public bool EnableHotkeys { get; set; } = true;

    [JsonPropertyName("apply_to_all_monitors")]
    public bool ApplyToAllMonitors { get; set; } = false;

    [JsonPropertyName("day_start")]
    public string DayStart { get; set; } = "07:00";

    [JsonPropertyName("night_start")]
    public string NightStart { get; set; } = "19:00";

    [JsonPropertyName("day_brightness")]
    public int DayBrightness { get; set; } = 85;

    [JsonPropertyName("day_contrast")]
    public int DayContrast { get; set; } = 70;

    [JsonPropertyName("night_brightness")]
    public int NightBrightness { get; set; } = 48;

    [JsonPropertyName("night_contrast")]
    public int NightContrast { get; set; } = 70;

    [JsonPropertyName("game_brightness")]
    public int GameBrightness { get; set; } = 100;

    [JsonPropertyName("game_contrast")]
    public int GameContrast { get; set; } = 75;

    [JsonPropertyName("poll_seconds")]
    public int PollSeconds { get; set; } = 3;

    [JsonPropertyName("hud_step")]
    public int HudStep { get; set; } = 5;

    [JsonPropertyName("preferred_model")]
    public string PreferredModel { get; set; } = "XG27ACMES";

    [JsonPropertyName("theme_id")]
    public string ThemeId { get; set; } = "rog";

    [JsonPropertyName("idle_blackout_minutes")]
    public int IdleBlackoutMinutes { get; set; } = 0;

    [JsonPropertyName("prevent_blackout_on_media")]
    public bool PreventBlackoutOnMedia { get; set; } = true;

    [JsonPropertyName("app_profiles")]
    public List<AppBrightnessProfile> AppProfiles { get; set; } = new();

    [JsonPropertyName("games")]
    public List<string> Games { get; set; } = new()
    {
        "VALORANT-Win64-Shipping.exe",
        "cs2.exe",
        "League of Legends.exe",
        "FortniteClient-Win64-Shipping.exe",
        "Overwatch.exe",
        "r5apex.exe",
        "GTA5.exe",
        "RDR2.exe",
        "Cyberpunk2077.exe",
        "eldenring.exe",
        "witcher3.exe",
        "RocketLeague.exe",
        "eurotrucks2.exe",
    };

    public (int brightness, int contrast) GetProfileValues(string mode) => mode switch
    {
        "game" => (Clamp(GameBrightness), Clamp(GameContrast)),
        "night" => (Clamp(NightBrightness), Clamp(NightContrast)),
        _ => (Clamp(DayBrightness), Clamp(DayContrast)),
    };

    public static int Clamp(int v) => v < 0 ? 0 : (v > 100 ? 100 : v);
}

public sealed class AppBrightnessProfile
{
    [JsonPropertyName("exe_name")]
    public string ExeName { get; set; } = "";

    [JsonPropertyName("brightness")]
    public int Brightness { get; set; } = 80;

    [JsonPropertyName("contrast")]
    public int Contrast { get; set; } = 70;

    [JsonPropertyName("apply_contrast")]
    public bool ApplyContrast { get; set; } = false;
}

public sealed class MonitorInfo
{
    public string Device { get; init; } = "";
    public string Model { get; init; } = "";
    public string Description { get; init; } = "";
    public bool IsPrimary { get; init; }
    public int Brightness { get; init; }
    public int Contrast { get; init; } = -1;
    public int MinBrightness { get; init; }
    public int MaxBrightness { get; init; } = 100;

    public string DisplayLabel =>
        $"{Model} • {Device.Replace(@"\\.\", "")}" + (IsPrimary ? " (Ana)" : "");
}

public sealed class DwcGameEntry
{
    public string ExeName { get; init; } = "";
    public string AppName { get; init; } = "";
    public int ModeId { get; init; }
}

public sealed class MonitorExtendedState
{
    public int? Brightness { get; init; }
    public int? Contrast { get; set; }
    public int? Saturation { get; init; }
    public int? Sharpness { get; init; }
    public int? ColorPreset { get; init; }
    public int? RedGain { get; init; }
    public int? GreenGain { get; init; }
    public int? BlueGain { get; init; }
    public int? GammaRaw { get; init; }
    public int? InputSource { get; init; }
    public int? AudioVolume { get; init; }
    public int? AudioMute { get; init; }
    public string? DisplayLabel { get; init; }

    public string InputLabel => InputSource switch
    {
        0x0F => "DP",
        0x11 => "HDMI",
        0x1A => "USB-C",
        _ => "—",
    };

    public string GammaLabel => GammaRaw switch
    {
        0x5000 or 0x50 => "1.8",
        0x6400 or 0x64 => "2.0",
        0x7800 or 0x78 => "2.2",
        0x8C00 or 0x8C => "2.4",
        0xA000 or 0xA0 => "2.6",
        _ => "—",
    };
}
