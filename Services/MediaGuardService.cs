using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;

namespace RogBrightness.Services;

/// <summary>
/// Dizi / film (Netflix, Prime Video, Disney+, YouTube, BluTV, VLC vb.), tam ekran video,
/// aktif ses çalma veya oyun çalışırken boşta ekran karartmayı otomatik olarak engeller.
/// </summary>
public static class MediaGuardService
{
    private const int QunsBusy = 2;
    private const int QunsRunningD3dFullScreen = 3;
    private const int QunsPresentationMode = 4;
    private const float AudioPeakThreshold = 0.005f;
    private const long AudioHoldoverMs = 30_000; // Sessiz sahneler/reklam arası için 30 sn tampon

    private static long _lastAudioActiveTick;

    private static readonly HashSet<string> MediaPlayerExes = new(StringComparer.OrdinalIgnoreCase)
    {
        "vlc", "mpv", "potplayer", "potplayermini64", "mpc-hc", "mpc-hc64",
        "mpc-be", "mpc-be64", "stremio", "kodi", "wmplayer", "video.ui",
        "microsoft.media.player", "netflix", "primevideo", "plex", "jellyfin"
    };

    private static readonly (string Name, Regex Pattern)[] StreamingPhrasePatterns = BuildPhrasePatterns(new[]
    {
        "netflix", "prime video", "amazon prime", "disney+", "disney plus",
        "youtube", "blutv", "exxen", "mubi", "twitch",
        "crunchyroll", "hbo max", "stremio", "jellyfin",
        "vlc media player", "potplayer", "mpc-hc", "mpc-be",
        "kodi", "apple tv"
    });

    // Kısa veya günlük kelimelerle çakışan platformlar için alan adı ve başlık segmenti kuralları
    private static readonly (string Name, Regex DomainPattern, Regex SegmentPattern)[] AmbiguousPlatformPatterns =
    {
        (
            "gain",
            new Regex(@"(?<![\p{L}\p{N}])gain\.tv(?![\p{L}\p{N}])", RegexOptions.Compiled),
            new Regex(@"^(?:gain|gain\s+tv)$", RegexOptions.Compiled)
        ),
        (
            "tod",
            new Regex(@"(?<![\p{L}\p{N}])tod(?:tv)?\.(?:tv|com(?:\.tr)?)(?![\p{L}\p{N}])", RegexOptions.Compiled),
            new Regex(@"^(?:tod|tod\s+tv)$", RegexOptions.Compiled)
        ),
        (
            "kick",
            new Regex(@"(?<![\p{L}\p{N}])kick\.com(?![\p{L}\p{N}])", RegexOptions.Compiled),
            new Regex(@"^(?:kick|kick\s+(?:live|streaming))$", RegexOptions.Compiled)
        ),
        (
            "plex",
            new Regex(@"(?<![\p{L}\p{N}])plex\.tv(?![\p{L}\p{N}])", RegexOptions.Compiled),
            new Regex(@"^(?:plex|plex\s+(?:web|media\s+server|htpc|player))$", RegexOptions.Compiled)
        ),
        (
            "tabii",
            new Regex(@"(?<![\p{L}\p{N}])tabii\.com(?![\p{L}\p{N}])", RegexOptions.Compiled),
            new Regex(@"^(?:tabii|tabii\s+tv)$", RegexOptions.Compiled)
        )
    };

    private static readonly Regex MaxDomainPattern =
        new(@"(?<![\p{L}\p{N}])max\.com(?![\p{L}\p{N}])", RegexOptions.Compiled);

    private static readonly Regex NonMediaCountSegmentPattern =
        new(@"^\d+(?:[.,]\d+)?\s*(?:items?|results?|files?|pages?|tasks?|notes?|tabs?|entries|records|rows?|lines?|words?|chars?|mb|gb|kb|%|hz|fps|px|cm|mm|kg|lb|oz|deg|°|₺|\$|€|adet|öğe|oge|sonuç|sonuc|dosya|satır|satir)(?![\p{L}\p{N}])", RegexOptions.Compiled);

    private static readonly Regex LeadingBadgePattern =
        new(@"^\(\d+\+?\)\s*", RegexOptions.Compiled);

    private static readonly Regex TrailingBrowserPattern =
        new(@"\s*(?:[-–—|·])\s*(?:google chrome|microsoft\u200b?\s*edge|brave|mozilla firefox|opera(?:\s+gx)?|vivaldi|arc|chromium|zen browser)\s*$", RegexOptions.Compiled);

    private static readonly Regex TitleSegmentSplitPattern =
        new(@"\s*(?:\||·|—|–|\s-\s|:\s+)\s*", RegexOptions.Compiled);

    private static (string Name, Regex Pattern)[] BuildPhrasePatterns(string[] keywords)
    {
        var list = new (string Name, Regex Pattern)[keywords.Length];
        for (int i = 0; i < keywords.Length; i++)
        {
            var kw = keywords[i];
            list[i] = (kw, new Regex($@"(?<![\p{{L}}\p{{N}}]){Regex.Escape(kw)}(?![\p{{L}}\p{{N}}])", RegexOptions.Compiled));
        }
        return list;
    }

    internal static string FoldTitleForMatching(string title) =>
        title.Replace("I\u0307", "i", StringComparison.Ordinal)
             .Replace("i\u0307", "i", StringComparison.Ordinal)
             .Replace('\u0130', 'i')
             .ToLowerInvariant();

    internal static string? MatchMediaTitle(string? rawTitle)
    {
        if (string.IsNullOrWhiteSpace(rawTitle)) return null;

        var hasTurkishDottedCapI = rawTitle.Contains('\u0130') || rawTitle.Contains("I\u0307", StringComparison.Ordinal);
        var folded = LeadingBadgePattern.Replace(FoldTitleForMatching(rawTitle.Trim()), "");

        var browserMatch = TrailingBrowserPattern.Match(folded);
        var hadBrowserSuffix = browserMatch.Success;
        if (hadBrowserSuffix)
            folded = folded[..browserMatch.Index].Trim();

        if (folded.Length == 0) return null;

        // 1. Kesin medya platformu adları (Unicode kelime sınırıyla)
        foreach (var (name, pattern) in StreamingPhrasePatterns)
        {
            if (pattern.IsMatch(folded))
                return name;
        }

        // 2. Kısa/çakışabilen platform alan adları (gain.tv, tod.tv, kick.com, plex.tv, tabii.com, max.com)
        foreach (var (name, domainPattern, _) in AmbiguousPlatformPatterns)
        {
            if (domainPattern.IsMatch(folded))
                return name == "gain" && hasTurkishDottedCapI ? "GAİN" : name;
        }
        if (MaxDomainPattern.IsMatch(folded))
            return "max";

        // 3. Başlık segmentlerine ayırarak tekil/belirsiz platform adlarını doğrula
        var segments = TitleSegmentSplitPattern.Split(folded);
        var nonEmptySegments = new List<string>(segments.Length);
        foreach (var s in segments)
        {
            var trimmed = s.Trim();
            if (trimmed.Length > 0)
                nonEmptySegments.Add(trimmed);
        }

        foreach (var (name, _, segmentPattern) in AmbiguousPlatformPatterns)
        {
            foreach (var seg in nonEmptySegments)
            {
                if (segmentPattern.IsMatch(seg))
                    return name == "gain" && hasTurkishDottedCapI ? "GAİN" : name;
            }
        }

        // 4. Tekil "Max" yalnızca gerçek yayın başlığı/tarayıcı bağlamında eşleşsin ("Max - 12 items", "3ds Max" reddedilir)
        for (int i = 0; i < nonEmptySegments.Count; i++)
        {
            if (nonEmptySegments[i] != "max") continue;

            if (nonEmptySegments.Count == 1)
            {
                if (hadBrowserSuffix)
                    return "max";
                continue;
            }

            bool hasNonCountSibling = false;
            bool hasCountSibling = false;
            for (int j = 0; j < nonEmptySegments.Count; j++)
            {
                if (j == i) continue;
                var sibling = nonEmptySegments[j];
                if (NonMediaCountSegmentPattern.IsMatch(sibling))
                    hasCountSibling = true;
                else
                    hasNonCountSibling = true;
            }

            if (hasNonCountSibling && !hasCountSibling)
                return "max";
        }

        return null;
    }

    public static bool ShouldBlockIdleBlackout(
        IEnumerable<string> games,
        bool detectD3d,
        bool useDwcGameList,
        out string reason)
    {
        // 1. Oyun kontrolü (kullanıcı listesi + DWC + D3D tam ekran)
        var game = GameDetectorService.DetectRunningGame(games, detectD3d, useDwcGameList);
        if (!string.IsNullOrEmpty(game))
        {
            reason = $"Oyun açık: {game}";
            return true;
        }

        // 2. Windows tam ekran / sunum durumu (tam ekran tarayıcı videoları dahil!)
        try
        {
            if (SHQueryUserNotificationState(out var state) == 0)
            {
                if (state is QunsBusy or QunsRunningD3dFullScreen or QunsPresentationMode)
                {
                    reason = state == QunsRunningD3dFullScreen
                        ? "Tam ekran oyun/uygulama açık"
                        : "Tam ekran video/sunum açık";
                    return true;
                }
            }
        }
        catch { }

        // 3. Aktif pencere bir medya oynatıcı veya dizi/film sekmesi mi?
        var mediaWindow = DetectForegroundMediaWindow();
        if (!string.IsNullOrEmpty(mediaWindow))
        {
            reason = $"Medya aktif: {mediaWindow}";
            return true;
        }

        // 4. Hoparlör/kulaklıkta aktif ses var mı? (30 sn sessiz sahne koruması ile)
        if (IsAudioPlayingWithHoldover())
        {
            reason = "Ses/video oynatılıyor";
            return true;
        }

        reason = "";
        return false;
    }

    public static bool IsAudioPlayingNow()
    {
        object? enumeratorObj = null;
        IMMDevice? device = null;
        object? meterObj = null;
        try
        {
            enumeratorObj = new MMDeviceEnumeratorComObject();
            var enumerator = (IMMDeviceEnumerator)enumeratorObj;
            // eRender = 0, eMultimedia = 1
            if (enumerator.GetDefaultAudioEndpoint(0, 1, out device) != 0 || device == null)
                return false;

            var iid = typeof(IAudioMeterInformation).GUID;
            if (device.Activate(ref iid, 23 /* CLSCTX_ALL */, IntPtr.Zero, out meterObj) != 0 || meterObj == null)
                return false;

            var meter = (IAudioMeterInformation)meterObj;
            return meter.GetPeakValue(out var peak) == 0 && peak > AudioPeakThreshold;
        }
        catch
        {
            return false;
        }
        finally
        {
            if (meterObj != null && Marshal.IsComObject(meterObj)) Marshal.ReleaseComObject(meterObj);
            if (device != null && Marshal.IsComObject(device)) Marshal.ReleaseComObject(device);
            if (enumeratorObj != null && Marshal.IsComObject(enumeratorObj)) Marshal.ReleaseComObject(enumeratorObj);
        }
    }

    private static bool IsAudioPlayingWithHoldover()
    {
        var now = Environment.TickCount64;
        if (IsAudioPlayingNow())
        {
            _lastAudioActiveTick = now;
            return true;
        }
        return _lastAudioActiveTick > 0 && (now - _lastAudioActiveTick) < AudioHoldoverMs;
    }

    private static string? DetectForegroundMediaWindow()
    {
        try
        {
            var hwnd = GetForegroundWindow();
            if (hwnd == IntPtr.Zero) return null;

            GetWindowThreadProcessId(hwnd, out var pid);
            if (pid != 0)
            {
                try
                {
                    using var proc = Process.GetProcessById((int)pid);
                    if (MediaPlayerExes.Contains(proc.ProcessName))
                        return proc.ProcessName;
                }
                catch { }
            }

            var sb = new StringBuilder(512);
            if (GetWindowText(hwnd, sb, sb.Capacity) > 0)
            {
                return MatchMediaTitle(sb.ToString());
            }
        }
        catch { }
        return null;
    }

    [DllImport("shell32.dll")]
    private static extern int SHQueryUserNotificationState(out int pquns);

    [DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint lpdwProcessId);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetWindowText(IntPtr hWnd, StringBuilder lpString, int nMaxCount);

    [ComImport, Guid("BCDE0395-E52F-467C-8E3D-C4579291692E")]
    private class MMDeviceEnumeratorComObject { }

    [ComImport, Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMMDeviceEnumerator
    {
        [PreserveSig] int EnumAudioEndpoints(int dataFlow, int dwStateMask, out IntPtr ppDevices);
        [PreserveSig] int GetDefaultAudioEndpoint(int dataFlow, int role, out IMMDevice ppEndpoint);
    }

    [ComImport, Guid("D666063F-1587-4E43-81F1-B948E807363F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMMDevice
    {
        [PreserveSig] int Activate(ref Guid iid, int dwClsCtx, IntPtr pActivationParams, [MarshalAs(UnmanagedType.IUnknown)] out object ppInterface);
    }

    [ComImport, Guid("C02216F6-8C67-4B5B-9D00-D008E73E0064"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAudioMeterInformation
    {
        [PreserveSig] int GetPeakValue(out float pfPeak);
    }
}
