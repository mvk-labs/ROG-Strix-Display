using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using RogBrightness.Models;

namespace RogBrightness.Services;

/// <summary>
/// Thread-safe, düşük gecikmeli Win32 DDC/CI (dxva2.dll) kontrolü.
/// Capabilities okumalarını önbelleğe alır ve kullanıcı yazmalarına öncelik verir.
/// </summary>
public sealed class MonitorDdcService
{
    private const uint MonitorInfoPrimaryFlag = 1;
    private const int MinWriteIntervalMs = 45;
    private const int MinReadIntervalMs = 25;

    private sealed record CachedMonitorMeta(string Device, string Model, string Description, bool IsPrimary);

    private readonly object _lock = new();
    private readonly Stopwatch _paceWatch = Stopwatch.StartNew();
    private long _lastIoMs = -1000;
    private string? _cachedDevice;
    private string _preferredModel;
    private List<CachedMonitorMeta>? _cachedMetas;
    private int _writeEpoch;

    public string PreferredModel
    {
        get { lock (_lock) return _preferredModel; }
        set
        {
            lock (_lock)
            {
                _preferredModel = string.IsNullOrWhiteSpace(value) ? "XG27ACMES" : value.Trim();
                _cachedDevice = null;
                _cachedMetas = null;
            }
        }
    }

    public MonitorDdcService(string preferredModel = "XG27ACMES")
    {
        _preferredModel = string.IsNullOrWhiteSpace(preferredModel) ? "XG27ACMES" : preferredModel.Trim();
    }

    /// <summary>
    /// Arka plan çoklu okuma işlemlerini (ReadExtendedState) anında durdurur ki
    /// kullanıcı parlaklık/ayar değişimi I2C hattını beklemeden uygulansın.
    /// </summary>
    public void PreemptBackgroundReads() => Interlocked.Increment(ref _writeEpoch);

    public List<MonitorInfo> DetectMonitors(bool forceRefresh = false)
    {
        lock (_lock)
        {
            if (forceRefresh)
                _cachedMetas = null;

            var metaByDevice = new Dictionary<string, CachedMonitorMeta>(StringComparer.OrdinalIgnoreCase);
            if (_cachedMetas != null)
            {
                foreach (var m in _cachedMetas)
                    metaByDevice[m.Device] = m;
            }

            var newMetas = new List<CachedMonitorMeta>();
            var results = new List<MonitorInfo>();

            EnumeratePhysicalMonitors((handle, device, isPrimary, desc) =>
            {
                PaceLocked(MinReadIntervalMs);
                var okB = GetMonitorBrightness(handle, out var minB, out var curB, out var maxB);
                _lastIoMs = _paceWatch.ElapsedMilliseconds;
                if (!okB) return;

                var contrast = -1;
                PaceLocked(MinReadIntervalMs);
                if (GetMonitorContrast(handle, out _, out var curC, out _))
                    contrast = (int)curC;
                _lastIoMs = _paceWatch.ElapsedMilliseconds;

                string model;
                if (metaByDevice.TryGetValue(device, out var existing) && !string.IsNullOrWhiteSpace(existing.Model))
                {
                    model = existing.Model;
                }
                else
                {
                    var caps = ReadCapabilities(handle);
                    _lastIoMs = _paceWatch.ElapsedMilliseconds;
                    model = ParseModel(caps);
                    if (string.IsNullOrWhiteSpace(model))
                        model = desc;
                }

                newMetas.Add(new CachedMonitorMeta(device, model, desc, isPrimary));
                results.Add(new MonitorInfo
                {
                    Device = device,
                    Model = model,
                    Description = desc,
                    IsPrimary = isPrimary,
                    Brightness = (int)curB,
                    Contrast = contrast,
                    MinBrightness = (int)minB,
                    MaxBrightness = (int)maxB,
                });
            });

            _cachedMetas = newMetas;
            if (string.IsNullOrWhiteSpace(_cachedDevice) && results.Count > 0)
            {
                _cachedDevice = PickPreferred(results, null)?.Device;
            }
            return results;
        }
    }

    public MonitorInfo? PickPreferred(List<MonitorInfo> monitors, string? overrideDevice = null)
    {
        if (monitors.Count == 0) return null;

        if (!string.IsNullOrWhiteSpace(overrideDevice))
        {
            var exact = monitors.Find(m => string.Equals(m.Device, overrideDevice, StringComparison.OrdinalIgnoreCase));
            if (exact != null) return exact;
        }

        var wanted = PreferredModel.ToUpperInvariant();
        foreach (var m in monitors)
        {
            if (!string.IsNullOrEmpty(wanted) && m.Model.ToUpperInvariant().Contains(wanted))
                return m;
        }
        foreach (var m in monitors)
        {
            if (m.IsPrimary) return m;
        }
        return monitors[0];
    }

    public MonitorInfo? GetCurrentTarget(string? overrideDevice = null, bool forceRefresh = false)
    {
        var monitors = DetectMonitors(forceRefresh);
        return PickPreferred(monitors, overrideDevice);
    }

    /// <summary>
    /// Sadece hedef monitörün canlı parlaklık değerini okur (Capabilities okumaz, çok hızlıdır).
    /// </summary>
    public (bool ok, int brightness, int contrast) ReadLiveBrightnessOnly(string? targetDevice = null, bool readContrast = false)
    {
        lock (_lock)
        {
            var chosen = ResolveDeviceLocked(targetDevice);
            if (string.IsNullOrWhiteSpace(chosen)) return (false, -1, -1);

            var ok = false;
            var brightness = -1;
            var contrast = -1;

            EnumeratePhysicalMonitors((handle, device, _, _) =>
            {
                if (ok || !string.Equals(device, chosen, StringComparison.OrdinalIgnoreCase))
                    return;

                PaceLocked(MinReadIntervalMs);
                if (GetMonitorBrightness(handle, out _, out var curB, out _))
                {
                    ok = true;
                    brightness = (int)curB;
                }
                _lastIoMs = _paceWatch.ElapsedMilliseconds;

                if (ok && readContrast)
                {
                    PaceLocked(MinReadIntervalMs);
                    if (GetMonitorContrast(handle, out _, out var curC, out _))
                        contrast = (int)curC;
                    _lastIoMs = _paceWatch.ElapsedMilliseconds;
                }
            });

            if (!ok)
            {
                _cachedDevice = null;
            }
            return (ok, brightness, contrast);
        }
    }

    public bool SetBrightness(int value, int? contrast = null, bool applyToAll = false, string? targetDevice = null)
    {
        value = AppConfig.Clamp(value);
        PreemptBackgroundReads();

        lock (_lock)
        {
            if (applyToAll)
            {
                var anyOk = false;
                EnumeratePhysicalMonitors((handle, _, _, _) =>
                {
                    if (!GetMonitorBrightness(handle, out _, out _, out _)) return;
                    PaceLocked(MinWriteIntervalMs);
                    var ok = ApplyValuesLocked(handle, value, contrast);
                    _lastIoMs = _paceWatch.ElapsedMilliseconds;
                    if (ok) anyOk = true;
                });
                return anyOk;
            }

            var chosen = ResolveDeviceLocked(targetDevice);
            if (string.IsNullOrWhiteSpace(chosen)) return false;

            var found = false;
            var success = false;
            EnumeratePhysicalMonitors((handle, device, _, _) =>
            {
                if (success || !string.Equals(device, chosen, StringComparison.OrdinalIgnoreCase))
                    return;
                found = true;
                PaceLocked(MinWriteIntervalMs);
                success = ApplyValuesLocked(handle, value, contrast);
                _lastIoMs = _paceWatch.ElapsedMilliseconds;
            });

            if (!found)
            {
                _cachedDevice = null;
                _cachedMetas = null;
            }
            return success;
        }
    }

    public void ClearCache()
    {
        lock (_lock)
        {
            _cachedDevice = null;
            _cachedMetas = null;
        }
    }

    /// <summary>
    /// Genişletilmiş DDC/CI VCP durumunu okur. Kullanıcı yazma işlemi gelirse
    /// iki okuma arasında anında iptal edilip null döner (sıfır kasma).
    /// </summary>
    public MonitorExtendedState? ReadExtendedState(string? targetDevice = null, CancellationToken token = default)
    {
        var myEpoch = Volatile.Read(ref _writeEpoch);

        string? device;
        CachedMonitorMeta? meta = null;
        lock (_lock)
        {
            if (Volatile.Read(ref _writeEpoch) != myEpoch || token.IsCancellationRequested) return null;
            device = ResolveDeviceLocked(targetDevice);
            if (string.IsNullOrWhiteSpace(device)) return null;
            meta = _cachedMetas?.Find(m => string.Equals(m.Device, device, StringComparison.OrdinalIgnoreCase));
        }

        int? ReadSingleVcp(byte vcp)
        {
            if (Volatile.Read(ref _writeEpoch) != myEpoch || token.IsCancellationRequested) return null;
            lock (_lock)
            {
                if (Volatile.Read(ref _writeEpoch) != myEpoch || token.IsCancellationRequested) return null;
                int? val = null;
                EnumeratePhysicalMonitors((handle, dev, _, _) =>
                {
                    if (val.HasValue || !string.Equals(dev, device, StringComparison.OrdinalIgnoreCase))
                        return;
                    PaceLocked(MinReadIntervalMs);
                    var ok = GetVCPFeatureAndVCPFeatureReply(handle, vcp, out _, out var cur, out _);
                    _lastIoMs = _paceWatch.ElapsedMilliseconds;
                    if (ok) val = (int)cur;
                });
                return val;
            }
        }

        bool Aborted() => Volatile.Read(ref _writeEpoch) != myEpoch || token.IsCancellationRequested;

        var b = ReadSingleVcp(0x10); if (Aborted()) return null;
        var c = ReadSingleVcp(0x12); if (Aborted()) return null;
        var cp = ReadSingleVcp(0x14); if (Aborted()) return null;
        var r = ReadSingleVcp(0x16); if (Aborted()) return null;
        var g = ReadSingleVcp(0x18); if (Aborted()) return null;
        var bl = ReadSingleVcp(0x1A); if (Aborted()) return null;
        var inp = ReadSingleVcp(0x60); if (Aborted()) return null;
        var vol = ReadSingleVcp(0x62); if (Aborted()) return null;
        var gam = ReadSingleVcp(0x72); if (Aborted()) return null;
        var shp = ReadSingleVcp(0x87); if (Aborted()) return null;
        var sat = ReadSingleVcp(0x8A); if (Aborted()) return null;
        var mut = ReadSingleVcp(0x8D); if (Aborted()) return null;

        var model = meta?.Model ?? "Monitör";
        var label = $"{model} • {device.Replace(@"\\.\", "")}" + (meta?.IsPrimary == true ? " (Ana)" : "");

        return new MonitorExtendedState
        {
            Brightness = b,
            Contrast = c,
            ColorPreset = cp,
            RedGain = r,
            GreenGain = g,
            BlueGain = bl,
            InputSource = inp,
            AudioVolume = vol,
            GammaRaw = gam,
            Sharpness = shp,
            Saturation = sat,
            AudioMute = mut,
            DisplayLabel = label,
        };
    }

    public (bool ok, int? readback) SetVcpValue(byte vcpCode, int value, string? targetDevice = null, bool verify = false)
    {
        PreemptBackgroundReads();

        lock (_lock)
        {
            var device = ResolveDeviceLocked(targetDevice);
            if (string.IsNullOrWhiteSpace(device)) return (false, null);

            var ok = false;
            int? readback = null;
            EnumeratePhysicalMonitors((handle, dev, _, _) =>
            {
                if (ok || !string.Equals(dev, device, StringComparison.OrdinalIgnoreCase))
                    return;

                for (var i = 0; i < 3; i++)
                {
                    PaceLocked(MinWriteIntervalMs);
                    if (SetVCPFeature(handle, vcpCode, (uint)value))
                    {
                        ok = true;
                        _lastIoMs = _paceWatch.ElapsedMilliseconds;
                        break;
                    }
                    _lastIoMs = _paceWatch.ElapsedMilliseconds;
                    Thread.Sleep(55);
                }

                if (ok && verify)
                {
                    Thread.Sleep(90);
                    if (GetVCPFeatureAndVCPFeatureReply(handle, vcpCode, out _, out var cur, out _))
                        readback = (int)cur;
                    _lastIoMs = _paceWatch.ElapsedMilliseconds;
                }
            });
            return (ok, readback);
        }
    }

    private string? ResolveDeviceLocked(string? targetDevice)
    {
        if (!string.IsNullOrWhiteSpace(targetDevice)) return targetDevice;
        if (!string.IsNullOrWhiteSpace(_cachedDevice)) return _cachedDevice;

        if (_cachedMetas != null && _cachedMetas.Count > 0)
        {
            var wantedCached = _preferredModel.ToUpperInvariant();
            CachedMonitorMeta? best = null;
            var bestScore = -1;
            foreach (var m in _cachedMetas)
            {
                var sc = (!string.IsNullOrEmpty(wantedCached) && m.Model.ToUpperInvariant().Contains(wantedCached))
                    ? 3 : (m.IsPrimary ? 2 : 1);
                if (sc > bestScore) { bestScore = sc; best = m; }
            }
            if (best != null)
            {
                _cachedDevice = best.Device;
                return _cachedDevice;
            }
        }

        var wanted = _preferredModel.ToUpperInvariant();
        var candidates = new List<(int score, string device, CachedMonitorMeta meta)>();
        EnumeratePhysicalMonitors((handle, device, isPrimary, desc) =>
        {
            PaceLocked(MinReadIntervalMs);
            var ok = GetMonitorBrightness(handle, out _, out _, out _);
            _lastIoMs = _paceWatch.ElapsedMilliseconds;
            if (!ok) return;

            var caps = ReadCapabilities(handle);
            _lastIoMs = _paceWatch.ElapsedMilliseconds;
            var model = ParseModel(caps);
            if (string.IsNullOrWhiteSpace(model)) model = desc;

            var score = (!string.IsNullOrEmpty(wanted) && model.ToUpperInvariant().Contains(wanted))
                ? 3
                : (isPrimary ? 2 : 1);
            candidates.Add((score, device, new CachedMonitorMeta(device, model, desc, isPrimary)));
        });

        if (candidates.Count == 0) return null;
        candidates.Sort((a, b) => b.score.CompareTo(a.score));
        _cachedMetas = candidates.ConvertAll(c => c.meta);
        _cachedDevice = candidates[0].device;
        return _cachedDevice;
    }

    private void PaceLocked(int minIntervalMs)
    {
        var elapsed = _paceWatch.ElapsedMilliseconds - _lastIoMs;
        if (elapsed < minIntervalMs)
        {
            Thread.Sleep((int)(minIntervalMs - elapsed));
        }
    }

    private static bool ApplyValuesLocked(IntPtr handle, int brightness, int? contrast)
    {
        var ok = false;
        for (var i = 0; i < 3; i++)
        {
            if (SetMonitorBrightness(handle, (uint)brightness))
            {
                ok = true;
                break;
            }
            Thread.Sleep(55);
        }

        if (contrast.HasValue && contrast.Value is >= 0 and <= 100)
        {
            Thread.Sleep(45);
            for (var i = 0; i < 3; i++)
            {
                if (SetMonitorContrast(handle, (uint)contrast.Value))
                    break;
                Thread.Sleep(55);
            }
        }
        return ok;
    }

    private static string ReadCapabilities(IntPtr handle)
    {
        if (!GetCapabilitiesStringLength(handle, out var len) || len == 0 || len > 8192)
            return "";
        var sb = new StringBuilder((int)len);
        if (!CapabilitiesRequestAndCapabilitiesReply(handle, sb, len))
            return "";
        return sb.ToString();
    }

    private static string ParseModel(string caps)
    {
        if (string.IsNullOrEmpty(caps)) return "";
        var m = Regex.Match(caps, @"model\(([^)]+)\)", RegexOptions.IgnoreCase);
        return m.Success ? m.Groups[1].Value.Trim() : "";
    }

    private static void EnumeratePhysicalMonitors(Action<IntPtr, string, bool, string> callback)
    {
        MonitorEnumProc proc = (hMonitor, _, _, _) =>
        {
            var mi = new MONITORINFOEX { cbSize = (uint)Marshal.SizeOf<MONITORINFOEX>() };
            if (!GetMonitorInfo(hMonitor, ref mi))
                return true;
            var isPrimary = (mi.dwFlags & MonitorInfoPrimaryFlag) != 0;

            if (!GetNumberOfPhysicalMonitorsFromHMONITOR(hMonitor, out var count) || count == 0)
                return true;

            var arr = new PHYSICAL_MONITOR[count];
            if (GetPhysicalMonitorsFromHMONITOR(hMonitor, count, arr))
            {
                try
                {
                    for (var i = 0; i < count; i++)
                    {
                        callback(arr[i].hPhysicalMonitor, mi.szDevice ?? "", isPrimary, arr[i].szPhysicalMonitorDescription ?? "");
                    }
                }
                finally
                {
                    DestroyPhysicalMonitors(count, arr);
                }
            }
            return true;
        };

        EnumDisplayMonitors(IntPtr.Zero, IntPtr.Zero, proc, IntPtr.Zero);
        GC.KeepAlive(proc);
    }

    private delegate bool MonitorEnumProc(IntPtr hMonitor, IntPtr hdcMonitor, IntPtr lprcMonitor, IntPtr dwData);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct PHYSICAL_MONITOR
    {
        public IntPtr hPhysicalMonitor;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)]
        public string szPhysicalMonitorDescription;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct RECT
    {
        public int Left, Top, Right, Bottom;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct MONITORINFOEX
    {
        public uint cbSize;
        public RECT rcMonitor;
        public RECT rcWork;
        public uint dwFlags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)]
        public string szDevice;
    }

    [DllImport("user32.dll")]
    private static extern bool EnumDisplayMonitors(IntPtr hdc, IntPtr lprcClip, MonitorEnumProc lpfnEnum, IntPtr dwData);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern bool GetMonitorInfo(IntPtr hMonitor, ref MONITORINFOEX lpmi);

    [DllImport("dxva2.dll", SetLastError = true)]
    private static extern bool GetNumberOfPhysicalMonitorsFromHMONITOR(IntPtr hMonitor, out uint pdwNumberOfPhysicalMonitors);

    [DllImport("dxva2.dll", SetLastError = true)]
    private static extern bool GetPhysicalMonitorsFromHMONITOR(IntPtr hMonitor, uint dwPhysicalMonitorArraySize, [Out] PHYSICAL_MONITOR[] pPhysicalMonitorArray);

    [DllImport("dxva2.dll", SetLastError = true)]
    private static extern bool DestroyPhysicalMonitors(uint dwPhysicalMonitorArraySize, [In] PHYSICAL_MONITOR[] pPhysicalMonitorArray);

    [DllImport("dxva2.dll", SetLastError = true)]
    private static extern bool GetMonitorBrightness(IntPtr hMonitor, out uint pdwMinimumBrightness, out uint pdwCurrentBrightness, out uint pdwMaximumBrightness);

    [DllImport("dxva2.dll", SetLastError = true)]
    private static extern bool SetMonitorBrightness(IntPtr hMonitor, uint dwNewBrightness);

    [DllImport("dxva2.dll", SetLastError = true)]
    private static extern bool GetMonitorContrast(IntPtr hMonitor, out uint pdwMinimumContrast, out uint pdwCurrentContrast, out uint pdwMaximumContrast);

    [DllImport("dxva2.dll", SetLastError = true)]
    private static extern bool SetMonitorContrast(IntPtr hMonitor, uint dwNewContrast);

    [DllImport("dxva2.dll", SetLastError = true)]
    private static extern bool GetCapabilitiesStringLength(IntPtr hMonitor, out uint pdwCapabilitiesStringLengthInCharacters);

    [DllImport("dxva2.dll", CharSet = CharSet.Ansi, SetLastError = true)]
    private static extern bool CapabilitiesRequestAndCapabilitiesReply(IntPtr hMonitor, [Out] StringBuilder pszASCIICapabilitiesString, uint dwCapabilitiesStringLengthInCharacters);

    [DllImport("dxva2.dll", SetLastError = true)]
    private static extern bool GetVCPFeatureAndVCPFeatureReply(IntPtr hMonitor, byte bVCPCode, out uint pvct, out uint pdwCurrentValue, out uint pdwMaximumValue);

    [DllImport("dxva2.dll", SetLastError = true)]
    private static extern bool SetVCPFeature(IntPtr hMonitor, byte bVCPCode, uint dwNewValue);
}
