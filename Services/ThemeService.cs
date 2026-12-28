using System;
using System.Windows;
using System.Windows.Media;
using Microsoft.Win32;
using Color = System.Windows.Media.Color;
using ColorConverter = System.Windows.Media.ColorConverter;

namespace RogBrightness.Services;

public sealed class ThemePalette
{
    public string Id { get; init; } = "rog";
    public string Name { get; init; } = "ROG";
    public bool IsLight { get; init; }

    public string BgDeep { get; init; } = "#0D0E13";
    public string BgSidebar { get; init; } = "#0A0B0F";
    public string BgHeader { get; init; } = "#0A0B0F";
    public string BgCard { get; init; } = "#15161E";
    public string BgCardAlt { get; init; } = "#1C1E28";
    public string BgInput { get; init; } = "#0E1016";
    public string BgHover { get; init; } = "#232531";

    public string BorderSubtle { get; init; } = "#2B2D3A";
    public string BorderStrong { get; init; } = "#4A2025";
    public string DividerLine { get; init; } = "#232530";

    public string Accent { get; init; } = "#E62429";
    public string AccentBright { get; init; } = "#FF4D52";
    public string AccentDim { get; init; } = "#2B1216";
    public string AccentText { get; init; } = "#FF8086";
    public string OnAccentText { get; init; } = "#FFFFFF";

    public string TextPrimary { get; init; } = "#F8FAFC";
    public string TextSecondary { get; init; } = "#CBD0DC";
    public string TextMuted { get; init; } = "#8B90A0";

    public string HeroGradStart { get; init; } = "#1E1216";
    public string HeroGradEnd { get; init; } = "#13141B";
    public string HeroTopEnd { get; init; } = "#FF4D52";

    public string CardGradTop { get; init; } = "#181922";
    public string CardGradBottom { get; init; } = "#12131A";

    public string SliderTrack { get; init; } = "#262833";
    public string ToggleOffBg { get; init; } = "#20222C";
    public string ToggleOffBorder { get; init; } = "#3A3D4D";
    public string HudBg { get; init; } = "#E60C0D12";
}

public static class ThemeService
{
    public static readonly ThemePalette RogDark = new()
    {
        Id = "rog",
        Name = "ROG",
        IsLight = false,
        BgDeep = "#0D0E13",
        BgSidebar = "#090A0E",
        BgHeader = "#090A0E",
        BgCard = "#15161E",
        BgCardAlt = "#1D1F29",
        BgInput = "#0D0F14",
        BgHover = "#252734",
        BorderSubtle = "#2B2D39",
        BorderStrong = "#572126",
        DividerLine = "#23252F",
        Accent = "#E62429",
        AccentBright = "#FF4D52",
        AccentDim = "#2B1115",
        AccentText = "#FF8A8E",
        HeroGradStart = "#221115",
        HeroGradEnd = "#13141B",
        HeroTopEnd = "#FF4D52",
        CardGradTop = "#181922",
        CardGradBottom = "#12131A",
        SliderTrack = "#262834",
        ToggleOffBg = "#20222C",
        ToggleOffBorder = "#3C3F50",
        HudBg = "#E80C0D12",
    };

    public static readonly ThemePalette TufGaming = new()
    {
        Id = "tuf",
        Name = "TUF GAMING",
        IsLight = false,
        BgDeep = "#12100D",
        BgSidebar = "#0D0B09",
        BgHeader = "#0D0B09",
        BgCard = "#1C1914",
        BgCardAlt = "#26221B",
        BgInput = "#110F0C",
        BgHover = "#312B22",
        BorderSubtle = "#363026",
        BorderStrong = "#6E521F",
        DividerLine = "#2B261E",
        Accent = "#E5A01D",
        AccentBright = "#FBBF24",
        AccentDim = "#2E2311",
        AccentText = "#FCD34D",
        OnAccentText = "#14110B",
        HeroGradStart = "#282012",
        HeroGradEnd = "#171410",
        HeroTopEnd = "#F5B942",
        CardGradTop = "#211D17",
        CardGradBottom = "#171410",
        SliderTrack = "#2E2920",
        ToggleOffBg = "#25211A",
        ToggleOffBorder = "#4A4234",
        HudBg = "#E8110F0C",
    };

    public static readonly ThemePalette AsusPrime = new()
    {
        Id = "prime",
        Name = "ASUS PRIME",
        IsLight = false,
        BgDeep = "#061314",
        BgSidebar = "#040E0F",
        BgHeader = "#040E0F",
        BgCard = "#0B2022",
        BgCardAlt = "#112D30",
        BgInput = "#061314",
        BgHover = "#163B3F",
        BorderSubtle = "#1C3F42",
        BorderStrong = "#1C6E6A",
        DividerLine = "#153235",
        Accent = "#14B8A6",
        AccentBright = "#2DD4BF",
        AccentDim = "#0C2E2C",
        AccentText = "#5EEAD4",
        OnAccentText = "#041615",
        HeroGradStart = "#0D2D2E",
        HeroGradEnd = "#08191A",
        HeroTopEnd = "#5EEAD4",
        CardGradTop = "#0D2527",
        CardGradBottom = "#08181A",
        SliderTrack = "#163437",
        ToggleOffBg = "#112A2C",
        ToggleOffBorder = "#28575B",
        HudBg = "#E8051213",
    };

    public static readonly ThemePalette ProArt = new()
    {
        Id = "proart",
        Name = "ProArt",
        IsLight = false,
        BgDeep = "#100E0C",
        BgSidebar = "#0B0A08",
        BgHeader = "#0B0A08",
        BgCard = "#1A1612",
        BgCardAlt = "#241E18",
        BgInput = "#0F0D0B",
        BgHover = "#2F2720",
        BorderSubtle = "#362E26",
        BorderStrong = "#6E5839",
        DividerLine = "#2A241E",
        Accent = "#C9A16B",
        AccentBright = "#E0BE8D",
        AccentDim = "#2B2217",
        AccentText = "#E6C99E",
        OnAccentText = "#17120C",
        HeroGradStart = "#261F17",
        HeroGradEnd = "#15120F",
        HeroTopEnd = "#E6C99E",
        CardGradTop = "#1F1A15",
        CardGradBottom = "#14110E",
        SliderTrack = "#2C251F",
        ToggleOffBg = "#241E19",
        ToggleOffBorder = "#4A3F34",
        HudBg = "#E80E0C0A",
    };

    public static readonly ThemePalette Rog20th = new()
    {
        Id = "rog20",
        Name = "ROG 20th",
        IsLight = false,
        BgDeep = "#08080A",
        BgSidebar = "#050507",
        BgHeader = "#050507",
        BgCard = "#13120F",
        BgCardAlt = "#1B1914",
        BgInput = "#09090B",
        BgHover = "#262218",
        BorderSubtle = "#2E2A20",
        BorderStrong = "#7A6228",
        DividerLine = "#252119",
        Accent = "#DFB84F",
        AccentBright = "#F5D77A",
        AccentDim = "#2B2310",
        AccentText = "#F6DC87",
        OnAccentText = "#120F07",
        HeroGradStart = "#221C10",
        HeroGradEnd = "#0F0E0C",
        HeroTopEnd = "#F5D77A",
        CardGradTop = "#181611",
        CardGradBottom = "#0F0E0C",
        SliderTrack = "#2A261B",
        ToggleOffBg = "#201D16",
        ToggleOffBorder = "#4B422D",
        HudBg = "#EA08080A",
    };

    public static readonly ThemePalette RogLight = new()
    {
        Id = "rog_light",
        Name = "ROG Açık",
        IsLight = true,
        BgDeep = "#EEF0F4",
        BgSidebar = "#E4E7EE",
        BgHeader = "#FFFFFF",
        BgCard = "#FFFFFF",
        BgCardAlt = "#F3F5F8",
        BgInput = "#FFFFFF",
        BgHover = "#E7EAF0",
        BorderSubtle = "#CFD5DF",
        BorderStrong = "#E62429",
        DividerLine = "#D8DDE6",
        Accent = "#E62429",
        AccentBright = "#C91A1F",
        AccentDim = "#FDE8E9",
        AccentText = "#C81E24",
        OnAccentText = "#FFFFFF",
        TextPrimary = "#111318",
        TextSecondary = "#333845",
        TextMuted = "#5E6575",
        HeroGradStart = "#FFF5F5",
        HeroGradEnd = "#FFFFFF",
        HeroTopEnd = "#FF5A60",
        CardGradTop = "#FFFFFF",
        CardGradBottom = "#F7F8FB",
        SliderTrack = "#D6DCE5",
        ToggleOffBg = "#CBD2DC",
        ToggleOffBorder = "#A6AFBE",
        HudBg = "#F2FFFFFF",
    };

    public static ThemePalette Current { get; private set; } = RogDark;

    public static ThemePalette Resolve(string? themeId)
    {
        var id = (themeId ?? "rog").Trim().ToLowerInvariant();
        if (id == "system")
            return IsWindowsLightTheme() ? RogLight : RogDark;

        return id switch
        {
            "tuf" => TufGaming,
            "prime" => AsusPrime,
            "proart" => ProArt,
            "rog20" => Rog20th,
            "rog_light" => RogLight,
            _ => RogDark,
        };
    }

    public static bool IsWindowsLightTheme()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize", false);
            var val = key?.GetValue("AppsUseLightTheme");
            return val is int i && i == 1;
        }
        catch
        {
            return false;
        }
    }

    public static ThemePalette Apply(string? themeId)
    {
        var p = Resolve(themeId);
        Current = p;
        var res = System.Windows.Application.Current.Resources;

        SetBrush(res, "BgDeep", p.BgDeep);
        SetBrush(res, "BgSidebar", p.BgSidebar);
        SetBrush(res, "BgHeader", p.BgHeader);
        SetBrush(res, "BgCard", p.BgCard);
        SetBrush(res, "BgCardAlt", p.BgCardAlt);
        SetBrush(res, "BgInput", p.BgInput);
        SetBrush(res, "BgHover", p.BgHover);
        SetBrush(res, "BorderSubtle", p.BorderSubtle);
        SetBrush(res, "BorderStrong", p.BorderStrong);
        SetBrush(res, "DividerLine", p.DividerLine);
        SetBrush(res, "Accent", p.Accent);
        SetBrush(res, "AccentBright", p.AccentBright);
        SetBrush(res, "AccentDim", p.AccentDim);
        SetBrush(res, "AccentText", p.AccentText);
        SetBrush(res, "OnAccentText", p.OnAccentText);
        SetBrush(res, "TextPrimary", p.TextPrimary);
        SetBrush(res, "TextSecondary", p.TextSecondary);
        SetBrush(res, "TextMuted", p.TextMuted);
        SetBrush(res, "SliderTrack", p.SliderTrack);
        SetBrush(res, "ToggleOffBg", p.ToggleOffBg);
        SetBrush(res, "ToggleOffBorder", p.ToggleOffBorder);
        SetBrush(res, "HudBg", p.HudBg);

        res["HeroCardGrad"] = MakeGrad(p.HeroGradStart, p.HeroGradEnd, new System.Windows.Point(0, 0), new System.Windows.Point(1, 1));
        res["HeroTopGrad"] = MakeGrad(p.Accent, p.HeroTopEnd, new System.Windows.Point(0, 0), new System.Windows.Point(1, 0));
        res["SurfaceGrad"] = MakeGrad(p.CardGradTop, p.CardGradBottom, new System.Windows.Point(0, 0), new System.Windows.Point(0, 1));

        return p;
    }

    public static SolidColorBrush BrushOf(string hex)
    {
        var b = new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex));
        b.Freeze();
        return b;
    }

    private static void SetBrush(ResourceDictionary res, string key, string hex) => res[key] = BrushOf(hex);

    private static LinearGradientBrush MakeGrad(string c1, string c2, System.Windows.Point start, System.Windows.Point end)
    {
        var g = new LinearGradientBrush(
            (Color)ColorConverter.ConvertFromString(c1),
            (Color)ColorConverter.ConvertFromString(c2),
            start, end);
        g.Freeze();
        return g;
    }
}
