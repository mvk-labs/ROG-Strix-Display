using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using Microsoft.Win32;
using RogBrightness.Models;
using RogBrightness.Services;
using Forms = System.Windows.Forms;
using Color = System.Windows.Media.Color;
using ColorConverter = System.Windows.Media.ColorConverter;
using Brush = System.Windows.Media.Brush;
using Brushes = System.Windows.Media.Brushes;

namespace RogBrightness;

public sealed class GameListRow
{
    public string ExeName { get; init; } = "";
    public string DisplayTitle { get; init; } = "";
    public string Subtitle { get; init; } = "";
    public Visibility RemoveVisibility { get; init; } = Visibility.Visible;
}

public sealed class AppProfileRow
{
    public string ExeName { get; init; } = "";
    public string Summary { get; init; } = "";
}

public partial class MainWindow : Window
{
    private const int WmHotKey = 0x0312;
    private const uint ModControl = 0x0002;
    private const uint ModAlt = 0x0001;
    private const uint ModNoRepeat = 0x4000;

    private const int HkUp = 201;
    private const int HkDown = 202;
    private const int HkAuto = 203;
    private const int HkDay = 204;
    private const int HkNight = 205;
    private const int HkGame = 206;
    private const int HkBlackout = 207;

    private const int DwmwaUseImmersiveDarkMode = 20;
    private const int DwmwaWindowCornerPreference = 33;
    private const int DwmwcpRound = 2;

    private readonly AppConfig _config;
    private readonly MonitorDdcService _ddc;
    private readonly CancellationTokenSource _cts = new();

    private readonly record struct BrightnessWriteRequest(int TargetB, int? TargetC, bool Smooth, int Epoch);
    private readonly object _writeQueueLock = new();
    private BrightnessWriteRequest? _pendingWrite;
    private readonly SemaphoreSlim _writeSignal = new(0, 1);
    private int _writeRequestEpoch;

    private readonly object _vcpQueueLock = new();
    private readonly Dictionary<byte, (int Value, string Label, bool Verify)> _pendingVcp = new();
    private readonly SemaphoreSlim _vcpSignal = new(0, 1);

    private CancellationTokenSource? _extReadCts;
    private long _lastManualPollTick;
    private bool _extReadInFlight;

    private OverlayWindow? _overlayWindow;
    private BlackoutWindow? _blackoutWindow;
    private bool _isBlackoutActive;
    private bool _blackoutFromIdle;
    private int _preBlackoutBrightness = 70;
    private bool _hidOverlayForBlackout;
    private Forms.NotifyIcon? _trayIcon;
    private System.Drawing.Icon? _trayDrawingIcon;
    private HwndSource? _hwndSource;
    private bool _hotkeysRegistered;

    private List<MonitorInfo> _monitors = new();
    private MonitorInfo? _currentMonitor;
    private MonitorExtendedState? _hwState;
    private List<DwcGameEntry> _dwcEntries = new();
    private bool _showingDwcGames;

    private bool _isLoadingUi = true;
    private bool _quitting;
    private string? _manualOverride;
    private bool _tempOverrideActive;
    private string? _tempOverrideBaseMode;
    private string _saveTargetSlot = "day";
    private string? _lastAppliedMode;
    private int _lastBrightness = -1;
    private volatile bool _initialReadDone;
    private long _lastUserWriteTick;
    private string _lastModeLabel = "Manuel";
    private string _lastModeHex = "#38BDF8";
    private string? _selectedMonitorDevice;
    private int _activePage;
    private CancellationTokenSource? _nudgeDebounceCts;

    public MainWindow(AppConfig config)
    {
        _config = config;
        _ddc = new MonitorDdcService(_config.PreferredModel);

        InitializeComponent();
        SetupTrayIcon();
        LoadConfigIntoUi();
        WireSliderDragCompleted();

        _isLoadingUi = false;

        SourceInitialized += MainWindow_SourceInitialized;
        Loaded += MainWindow_Loaded;

        Task.Run(() => BrightnessWriterLoopAsync(_cts.Token));
        Task.Run(() => VcpWriterLoopAsync(_cts.Token));
        Task.Run(() => MonitorLoopAsync(_cts.Token));
        Task.Run(LoadDwcCountAsync);
    }

    private void WireSliderDragCompleted()
    {
        SldLive.AddHandler(Thumb.DragCompletedEvent, new DragCompletedEventHandler((_, _) =>
        {
            if (!_isLoadingUi) ApplyManualBrightness((int)Math.Round(SldLive.Value));
        }));

        foreach (var sl in new[] { SldDay, SldNight, SldGame })
        {
            sl.AddHandler(Thumb.DragCompletedEvent, new DragCompletedEventHandler((_, _) =>
            {
                if (!_isLoadingUi) SaveProfilesAndReevaluate();
            }));
        }

        foreach (var sl in new[] { SldHwContrast, SldHwSaturation, SldHwSharpness, SldRgbR, SldRgbG, SldRgbB, SldHwVolume })
        {
            var captured = sl;
            captured.AddHandler(Thumb.DragCompletedEvent, new DragCompletedEventHandler((_, _) =>
            {
                if (!_isLoadingUi) HwSlider_MouseUp(captured, null!);
            }));
        }
    }

    public void EnsureOverlayOnSilentStart()
    {
        if (_config.ShowMiniOverlay)
        {
            SetOverlayVisible(true);
        }
        RefreshMonitorAsync(applyInitial: false, forceRefresh: false, triggerExtendedAfter: false);
    }

    private void MainWindow_SourceInitialized(object? sender, EventArgs e)
    {
        var handle = new WindowInteropHelper(this).Handle;
        var dark = ThemeService.Current.IsLight ? 0 : 1;
        DwmSetWindowAttribute(handle, DwmwaUseImmersiveDarkMode, ref dark, sizeof(int));
        var corner = DwmwcpRound;
        DwmSetWindowAttribute(handle, DwmwaWindowCornerPreference, ref corner, sizeof(int));

        _hwndSource = HwndSource.FromHwnd(handle);
        _hwndSource?.AddHook(WndProc);
        UpdateHotkeys();
    }

    private void MainWindow_Loaded(object sender, RoutedEventArgs e)
    {
        InitializeInitialModeLabel();
        if (_config.ShowMiniOverlay)
        {
            SetOverlayVisible(true);
        }
        SelectPage(0);
        UpdateThemePickerUi();
        RefreshMonitorAsync(applyInitial: false, forceRefresh: false, triggerExtendedAfter: true);
        UpdateModeCardsUi();
        UpdateGamesView();
        UpdateAppProfilesView();
    }

    private void InitializeInitialModeLabel()
    {
        var now = DateTime.Now.TimeOfDay;
        var dayStart = ParseHhmm(_config.DayStart, new TimeSpan(7, 0, 0));
        var nightStart = ParseHhmm(_config.NightStart, new TimeSpan(19, 0, 0));
        var isDay = IsDayTime(now, dayStart, nightStart);

        if (!_config.AutoEnabled)
        {
            _manualOverride = "manual";
            _lastModeLabel = "Manuel";
            _lastModeHex = "#38BDF8";
            SetBadge("MANUEL", "#152C44", "#7DD3FC");
            TxtActiveReason.Text = $"Manuel mod aktif (Otomatik geçiş kapalı • {(isDay ? "Gündüz" : "Gece")} saati {DateTime.Now:HH:mm})";
            DotStatus.Fill = BrushFromHex("#38BDF8");
        }
        else if (isDay)
        {
            _lastModeLabel = "Gündüz";
            _lastModeHex = "#F59E0B";
            SetBadge("GÜNDÜZ", "#463315", "#F59E0B");
            TxtActiveReason.Text = $"Saat {DateTime.Now:HH:mm} • Gündüz ({dayStart:hh\\:mm}–{nightStart:hh\\:mm})";
            DotStatus.Fill = BrushFromHex("#F59E0B");
        }
        else
        {
            _lastModeLabel = "Gece";
            _lastModeHex = "#818CF8";
            SetBadge("GECE", "#23254D", "#818CF8");
            TxtActiveReason.Text = $"Saat {DateTime.Now:HH:mm} • Gece ({nightStart:hh\\:mm}–{dayStart:hh\\:mm})";
            DotStatus.Fill = BrushFromHex("#818CF8");
        }
    }

    private void SidebarNav_Click(object sender, MouseButtonEventArgs e)
    {
        if (sender is Border b && int.TryParse(b.Tag?.ToString(), out var idx))
            SelectPage(idx);
    }

    private void SelectPage(int idx)
    {
        _activePage = idx;
        PageHome.Visibility = idx == 0 ? Visibility.Visible : Visibility.Collapsed;
        PageDisplay.Visibility = idx == 1 ? Visibility.Visible : Visibility.Collapsed;
        PageGames.Visibility = idx == 2 ? Visibility.Visible : Visibility.Collapsed;
        PageSettings.Visibility = idx == 3 ? Visibility.Visible : Visibility.Collapsed;

        if (idx == 1 && _initialReadDone)
        {
            RefreshExtendedStateAsync(silent: true);
        }

        var t = ThemeService.Current;
        StyleNav(NavHome, NavBarHome, NavIconHome, NavTextHome, idx == 0, t);
        StyleNav(NavDisplay, NavBarDisplay, NavIconDisplay, NavTextDisplay, idx == 1, t);
        StyleNav(NavGames, NavBarGames, NavIconGames, NavTextGames, idx == 2, t);
        StyleNav(NavSettings, NavBarSettings, NavIconSettings, NavTextSettings, idx == 3, t);
    }

    private static void StyleNav(Border row, Border bar, System.Windows.Shapes.Path icon, TextBlock text, bool active, ThemePalette t)
    {
        if (active)
        {
            row.Background = BrushFromHex(t.AccentDim);
            bar.Background = BrushFromHex(t.Accent);
            icon.Fill = BrushFromHex(t.Accent);
            text.Foreground = BrushFromHex(t.TextPrimary);
            text.FontWeight = FontWeights.Bold;
        }
        else
        {
            row.Background = Brushes.Transparent;
            bar.Background = Brushes.Transparent;
            icon.Fill = BrushFromHex(t.TextMuted);
            text.Foreground = BrushFromHex(t.TextMuted);
            text.FontWeight = FontWeights.SemiBold;
        }
    }

    private void ThemeCard_Click(object sender, MouseButtonEventArgs e)
    {
        if (sender is FrameworkElement fe && fe.Tag is string themeId)
        {
            _config.ThemeId = themeId;
            ConfigService.Save(_config);
            var pal = ThemeService.Apply(themeId);
            ApplyDwmThemeFlag(pal.IsLight);
            UpdateThemePickerUi();
            SelectPage(_activePage);
            UpdateModeCardsUi();
            if (_hwState != null) ApplyExtendedStateToUi(_hwState);
            _overlayWindow?.ApplyTheme();
            ThemedTrayMenuRenderer.ApplyTo(_trayIcon?.ContextMenuStrip);
            BtnToggleOverlay.Foreground = BrushFromHex(_overlayWindow?.IsVisible == true ? pal.AccentText : pal.TextPrimary);
            SetFooter($"Tema uygulandı: {pal.Name}");
        }
    }

    private void ApplyDwmThemeFlag(bool isLight)
    {
        try
        {
            var handle = new WindowInteropHelper(this).Handle;
            if (handle == IntPtr.Zero) return;
            var dark = isLight ? 0 : 1;
            DwmSetWindowAttribute(handle, DwmwaUseImmersiveDarkMode, ref dark, sizeof(int));
        }
        catch { }
    }

    private void UpdateThemePickerUi()
    {
        var selected = (_config.ThemeId ?? "rog").Trim().ToLowerInvariant();
        var t = ThemeService.Current;
        void Mark(Border ring, System.Windows.Shapes.Ellipse dot, Border card, bool active, string defaultBorder)
        {
            ring.BorderBrush = BrushFromHex(active ? t.Accent : t.TextMuted);
            dot.Fill = active ? BrushFromHex(t.Accent) : Brushes.Transparent;
            card.BorderBrush = BrushFromHex(active ? t.Accent : defaultBorder);
            card.BorderThickness = new Thickness(active ? 2 : 1.5);
        }

        Mark(RadioRog, DotRog, CardThemeRog, selected == "rog", "#3A3C48");
        Mark(RadioTuf, DotTuf, CardThemeTuf, selected == "tuf", "#4A4234");
        Mark(RadioPrime, DotPrime, CardThemePrime, selected == "prime", "#1C6E6A");
        Mark(RadioProArt, DotProArt, CardThemeProArt, selected == "proart", "#6E5839");
        Mark(RadioRog20, DotRog20, CardThemeRog20, selected == "rog20", "#7A6228");
        Mark(RadioLight, DotLight, CardThemeLight, selected == "rog_light", "#C4CAD4");
        Mark(RadioSystem, DotSystem, CardThemeSystem, selected == "system", "#525763");
    }

    private void LoadDwcCountAsync()
    {
        var (_, entries) = GameDetectorService.LoadDwcGames();
        Dispatcher.BeginInvoke(() =>
        {
            _dwcEntries = entries;
            TxtDwcInfo.Text = entries.Count > 0 ? $"DWC: {entries.Count} oyun" : "";
            TxtDwcSettingSub.Text = entries.Count > 0
                ? $"ASUS listesinden {entries.Count} oyun salt okunur"
                : "DisplayWidget Center bulunamadı";
            UpdateModeCardSubtitles();
            UpdateGamesView();
        });
    }

    private void LoadConfigIntoUi()
    {
        TxtDayStart.Text = _config.DayStart;
        TxtNightStart.Text = _config.NightStart;

        SldDay.Value = _config.DayBrightness;
        TxtDayVal.Text = $"%{_config.DayBrightness}";
        TxtDayContrast.Text = _config.DayContrast.ToString();

        SldNight.Value = _config.NightBrightness;
        TxtNightVal.Text = $"%{_config.NightBrightness}";
        TxtNightContrast.Text = _config.NightContrast.ToString();

        SldGame.Value = _config.GameBrightness;
        TxtGameVal.Text = $"%{_config.GameBrightness}";
        TxtGameContrast.Text = _config.GameContrast.ToString();

        ChkAuto.IsChecked = _config.AutoEnabled;
        ChkDwc.IsChecked = _config.UseDwcGameList;
        ChkD3d.IsChecked = _config.DetectD3dFullscreen;
        ChkSmooth.IsChecked = _config.SmoothTransition;
        ChkContrast.IsChecked = _config.ApplyContrast;
        ChkOverlay.IsChecked = _config.ShowMiniOverlay;
        ChkTray.IsChecked = _config.MinimizeToTray;
        ChkStartMin.IsChecked = _config.StartMinimized;
        ChkAutostart.IsChecked = StartupService.IsEnabled();
        ChkHotkeys.IsChecked = _config.EnableHotkeys;
        ChkPreventMediaBlackout.IsChecked = _config.PreventBlackoutOnMedia;
        ChkAllMonitors.IsChecked = _config.ApplyToAllMonitors;

        TxtPreferredModel.Text = _config.PreferredModel;
        TxtPollSec.Text = _config.PollSeconds.ToString();
        TxtHudStep.Text = _config.HudStep.ToString();
        SelectIdleBlackoutCombo(_config.IdleBlackoutMinutes);

        UpdateModeCardSubtitles();
    }

    private void SelectIdleBlackoutCombo(int minutes)
    {
        if (CmbIdleBlackout == null) return;
        foreach (ComboBoxItem item in CmbIdleBlackout.Items)
        {
            if (int.TryParse(item.Tag?.ToString(), out var m) && m == minutes)
            {
                CmbIdleBlackout.SelectedItem = item;
                return;
            }
        }
        CmbIdleBlackout.SelectedIndex = 0;
    }

    private void CmbIdleBlackout_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_isLoadingUi) return;
        if (CmbIdleBlackout?.SelectedItem is ComboBoxItem item && int.TryParse(item.Tag?.ToString(), out var m))
        {
            _config.IdleBlackoutMinutes = m;
            ConfigService.Save(_config);
            SetFooter(m > 0
                ? $"Boşta kalma zamanlayıcısı: {m} dk sonra sadece ASUS ekran karartılır."
                : "Boşta kalma ekran karartma kapatıldı.");
        }
    }

    private void UpdateModeCardSubtitles()
    {
        TxtDaySub.Text = $"{_config.DayStart} • %{_config.DayBrightness}";
        TxtNightSub.Text = $"{_config.NightStart} • %{_config.NightBrightness}";
        TxtGameSub.Text = $"Otomatik • %{_config.GameBrightness}";
        TxtAutoSub.Text = _config.UseDwcGameList && _dwcEntries.Count > 0
            ? $"Saat & {_dwcEntries.Count + _config.Games.Count} oyun"
            : "Saat & oyun";
    }

    private void SetupTrayIcon()
    {
        try
        {
            var iconUri = new Uri("pack://application:,,,/Assets/rog_icon.ico");
            var streamInfo = System.Windows.Application.GetResourceStream(iconUri);
            if (streamInfo != null)
            {
                _trayDrawingIcon = new System.Drawing.Icon(streamInfo.Stream, new System.Drawing.Size(32, 32));
            }
        }
        catch { }

        var menu = new Forms.ContextMenuStrip();
        menu.Items.Add("Arayüzü Göster", null, (_, _) => Dispatcher.Invoke(ShowFromTray));
        menu.Items.Add(new Forms.ToolStripSeparator());
        menu.Items.Add("Otomatik", null, (_, _) => Dispatcher.Invoke(() => SelectMode("auto")));
        menu.Items.Add("Gündüz", null, (_, _) => Dispatcher.Invoke(() => SelectMode("day")));
        menu.Items.Add("Gece", null, (_, _) => Dispatcher.Invoke(() => SelectMode("night")));
        menu.Items.Add("Oyun", null, (_, _) => Dispatcher.Invoke(() => SelectMode("game")));
        menu.Items.Add(new Forms.ToolStripSeparator());
        menu.Items.Add("Parlaklık %25", null, (_, _) => Dispatcher.Invoke(() => ApplyManualBrightness(25)));
        menu.Items.Add("Parlaklık %50", null, (_, _) => Dispatcher.Invoke(() => ApplyManualBrightness(50)));
        menu.Items.Add("Parlaklık %75", null, (_, _) => Dispatcher.Invoke(() => ApplyManualBrightness(75)));
        menu.Items.Add("Parlaklık %100", null, (_, _) => Dispatcher.Invoke(() => ApplyManualBrightness(100)));
        menu.Items.Add(new Forms.ToolStripSeparator());
        menu.Items.Add("Mini HUD Aç / Kapat", null, (_, _) => Dispatcher.Invoke(ToggleOverlay));
        menu.Items.Add("Ekranı Karart / Aç (Ctrl+Alt+K)", null, (_, _) => Dispatcher.Invoke(ToggleBlackout));
        menu.Items.Add(new Forms.ToolStripSeparator());
        menu.Items.Add("Tam Çıkış", null, (_, _) => Dispatcher.Invoke(QuitApp));
        ThemedTrayMenuRenderer.ApplyTo(menu);

        _trayIcon = new Forms.NotifyIcon
        {
            Icon = _trayDrawingIcon ?? System.Drawing.SystemIcons.Application,
            Text = "ROG Strix Display",
            ContextMenuStrip = menu,
            Visible = true,
        };
        _trayIcon.MouseClick += (_, e) =>
        {
            if (e.Button == Forms.MouseButtons.Left)
                Dispatcher.Invoke(ShowFromTray);
        };
        _trayIcon.DoubleClick += (_, _) => Dispatcher.Invoke(ShowFromTray);
    }

    public void BringToFront() => ShowFromTray();

    private void ShowFromTray()
    {
        if (!IsVisible) Show();
        if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
        Activate();
        Topmost = true;
        Topmost = false;
        Focus();
        if (_initialReadDone)
        {
            RefreshBrightnessOnlyAsync();
            if (_activePage == 1) RefreshExtendedStateAsync(silent: true);
        }
    }

    private void SetOverlayVisible(bool show)
    {
        if (show)
        {
            if (_overlayWindow == null)
            {
                _overlayWindow = new OverlayWindow();
                _overlayWindow.OpenMainRequested += ShowFromTray;
                _overlayWindow.SwitchModeRequested += SelectMode;
                _overlayWindow.SetBrightnessRequested += ApplyManualBrightness;
                _overlayWindow.StepBrightnessRequested += StepBrightness;
                _overlayWindow.BlackoutRequested += ToggleBlackout;
                _overlayWindow.HideOverlayRequested += () =>
                {
                    _config.ShowMiniOverlay = false;
                    ChkOverlay.IsChecked = false;
                    ConfigService.Save(_config);
                    SetOverlayVisible(false);
                    SetFooter("Mini HUD gizlendi.");
                };
            }
            if (_lastBrightness >= 0)
                _overlayWindow.UpdateState(_lastBrightness, _lastModeLabel, _lastModeHex);
            _overlayWindow.ApplyTheme();
            _overlayWindow.Show();
            BtnToggleOverlay.Foreground = BrushFromHex(ThemeService.Current.AccentText);
        }
        else
        {
            _overlayWindow?.Hide();
            BtnToggleOverlay.Foreground = BrushFromHex(ThemeService.Current.TextPrimary);
        }
    }

    private void ToggleOverlay()
    {
        _config.ShowMiniOverlay = !_config.ShowMiniOverlay;
        ChkOverlay.IsChecked = _config.ShowMiniOverlay;
        ConfigService.Save(_config);
        SetOverlayVisible(_config.ShowMiniOverlay);
        SetFooter(_config.ShowMiniOverlay ? "Mini HUD açıldı." : "Mini HUD kapatıldı.");
    }

    private void RefreshBrightnessOnlyAsync()
    {
        if (Environment.TickCount64 - Interlocked.Read(ref _lastUserWriteTick) < 2000) return;
        Task.Run(() =>
        {
            var (ok, b, c) = _ddc.ReadLiveBrightnessOnly(_selectedMonitorDevice, readContrast: true);
            if (!ok) return;
            if (Environment.TickCount64 - Interlocked.Read(ref _lastUserWriteTick) < 2000) return;
            _lastBrightness = b;
            Dispatcher.BeginInvoke(() =>
            {
                SyncLiveUi(b);
                if (c >= 0) TxtContrastBadge.Text = $"Kontrast: %{c}";
                if (_overlayWindow?.IsVisible == true)
                    _overlayWindow.UpdateState(b, _lastModeLabel, _lastModeHex);
                if (_trayIcon != null)
                    SetTrayTooltip($"ROG Strix Display • {_lastModeLabel} %{b}");
            });
        });
    }

    private void RefreshMonitorAsync(bool applyInitial, bool forceRefresh = false, bool triggerExtendedAfter = false)
    {
        Task.Run(() =>
        {
            var monitors = _ddc.DetectMonitors(forceRefresh);
            var target = _ddc.PickPreferred(monitors, _selectedMonitorDevice);
            Dispatcher.BeginInvoke(() =>
            {
                _monitors = monitors;
                _currentMonitor = target;
                if (monitors.Count > 1)
                {
                    CmbMonitor.Visibility = Visibility.Visible;
                    _isLoadingUi = true;
                    CmbMonitor.ItemsSource = monitors.Select(m => m.DisplayLabel).ToList();
                    var idx = target != null ? monitors.IndexOf(target) : 0;
                    CmbMonitor.SelectedIndex = Math.Max(0, idx);
                    _isLoadingUi = false;
                }
                else
                {
                    CmbMonitor.Visibility = Visibility.Collapsed;
                }

                if (target != null)
                {
                    TxtMonitorStatus.Text = $"{target.DisplayLabel}";
                    TxtSidebarModel.Text = target.Model;
                    TxtSidebarPort.Text = $"{target.Device.Replace(@"\\.\", "")} • DDC/CI";
                    DotSidebarMon.Fill = BrushFromHex("#22C55E");
                    TxtContrastBadge.Text = target.Contrast >= 0 ? $"Kontrast: %{target.Contrast}" : "Kontrast: —";
                    if (Environment.TickCount64 - Interlocked.Read(ref _lastUserWriteTick) > 1500)
                    {
                        SyncLiveUi(target.Brightness);
                        _lastBrightness = target.Brightness;
                    }
                    _initialReadDone = true;
                    if (_overlayWindow?.IsVisible == true && _lastBrightness >= 0)
                        _overlayWindow.UpdateState(_lastBrightness, _lastModeLabel, _lastModeHex);
                    if (_trayIcon != null && _lastBrightness >= 0)
                        SetTrayTooltip($"ROG Strix Display • {_lastModeLabel} %{_lastBrightness}");
                    if (applyInitial)
                        SetFooter($"Monitör yenilendi: {target.Model} (%{_lastBrightness})");
                }
                else
                {
                    _initialReadDone = true;
                    TxtMonitorStatus.Text = "DDC/CI destekli monitör bulunamadı";
                    TxtSidebarModel.Text = "Bulunamadı";
                    TxtSidebarPort.Text = "Bağlantı yok";
                    DotSidebarMon.Fill = BrushFromHex("#F59E0B");
                    TxtContrastBadge.Text = "Kontrast: —";
                    SetBadge("MONİTÖR YOK", "#5A3310", "#FDE68A");
                    SetFooter("DDC/CI monitör algılanamadı — kablo veya OSD DDC/CI ayarını kontrol et.");
                }
            });

            if (triggerExtendedAfter && target != null)
            {
                Task.Run(async () =>
                {
                    try
                    {
                        await Task.Delay(550, _cts.Token);
                        if (Environment.TickCount64 - Interlocked.Read(ref _lastUserWriteTick) > 1200)
                            RefreshExtendedStateAsync(silent: true);
                    }
                    catch (OperationCanceledException) { }
                });
            }
        });
    }

    private void SyncLiveUi(int value)
    {
        value = AppConfig.Clamp(value);
        _isLoadingUi = true;
        SldLive.Value = value;
        TxtLiveValue.Text = $"%{value}";
        _isLoadingUi = false;
    }

    private void SelectMode(string key)
    {
        if (key == "auto")
        {
            _manualOverride = null;
            _tempOverrideActive = false;
            _tempOverrideBaseMode = null;
            BtnSaveToProfile.Visibility = Visibility.Collapsed;
            _config.AutoEnabled = true;
            _isLoadingUi = true;
            ChkAuto.IsChecked = true;
            _isLoadingUi = false;
            _lastAppliedMode = null;
            ConfigService.Save(_config);
            UpdateModeCardsUi();
            Task.Run(EvaluateTick);
        }
        else
        {
            Interlocked.Exchange(ref _lastUserWriteTick, Environment.TickCount64);
            _manualOverride = key;
            _tempOverrideActive = false;
            _tempOverrideBaseMode = null;
            BtnSaveToProfile.Visibility = Visibility.Collapsed;
            _config.AutoEnabled = false;
            _isLoadingUi = true;
            ChkAuto.IsChecked = false;
            _isLoadingUi = false;
            ConfigService.Save(_config);

            var (b, c) = _config.GetProfileValues(key);
            var (label, hex, badgeBg) = key switch
            {
                "game" => ("Oyun", "#E62429", "#4C1B21"),
                "night" => ("Gece", "#818CF8", "#23254D"),
                _ => ("Gündüz", "#F59E0B", "#463315"),
            };

            _lastModeLabel = label;
            _lastModeHex = hex;
            SetBadge(label.ToUpperInvariant(), badgeBg, hex);
            TxtActiveReason.Text = $"Manuel mod: {label} → %{b}";
            DotStatus.Fill = BrushFromHex(hex);
            UpdateModeCardsUi();
            PushBrightnessAsync(b, _config.ApplyContrast ? c : null, _config.SmoothTransition);
        }
    }

    private void StepBrightness(int direction)
    {
        var baseVal = _lastBrightness >= 0 ? _lastBrightness : (int)Math.Round(SldLive.Value);
        var step = Math.Max(1, _config.HudStep);
        var next = AppConfig.Clamp(baseVal + direction * step);
        ApplyManualBrightness(next);
    }

    private (string mode, string label, string hex, string badgeBg, string nextTransitionHint) ResolveClockOrGameSlot(bool includeGame)
    {
        var now = DateTime.Now.TimeOfDay;
        var dayStart = ParseHhmm(_config.DayStart, new TimeSpan(7, 0, 0));
        var nightStart = ParseHhmm(_config.NightStart, new TimeSpan(19, 0, 0));

        if (includeGame)
        {
            var detected = GameDetectorService.DetectRunningGame(
                _config.Games, _config.DetectD3dFullscreen, _config.UseDwcGameList);
            if (!string.IsNullOrEmpty(detected))
                return ("game", "Oyun", "#E62429", "#4C1B21", "Oyun kapanınca otomatik moda döner");
        }

        if (IsDayTime(now, dayStart, nightStart))
            return ("day", "Gündüz", "#F59E0B", "#463315", $"{nightStart:hh\\:mm}'da Gece moduna (veya oyunda) döner");

        return ("night", "Gece", "#818CF8", "#23254D", $"{dayStart:hh\\:mm}'da Gündüz moduna (veya oyunda) döner");
    }

    private static string SaveButtonLabel(string slot) => slot switch
    {
        "game" => "✓ Oyuna Kaydet",
        "night" => "✓ Gece'ye Kaydet",
        _ => "✓ Gündüz'e Kaydet",
    };

    private static string SlotDisplayName(string slot) => slot switch
    {
        "game" => "Oyun",
        "night" => "Gece",
        _ => "Gündüz",
    };

    private void ApplyManualBrightnessState(int value, bool saveConfigNow)
    {
        value = AppConfig.Clamp(value);
        _lastBrightness = value;

        if (_config.AutoEnabled && _manualOverride == null)
        {
            // Seçenek 3 (Hibrit): Otomatik mod KAPANMAZ; geçici olarak bu dilimde kalır.
            var (slot, _, hex, _, nextHint) = ResolveClockOrGameSlot(includeGame: _lastAppliedMode == "game");
            if (_tempOverrideActive && !string.IsNullOrEmpty(_tempOverrideBaseMode))
                slot = _tempOverrideBaseMode;
            else
                _tempOverrideBaseMode = slot;

            _tempOverrideActive = true;
            _saveTargetSlot = slot;
            _lastModeLabel = "Geçici";
            _lastModeHex = hex;

            SyncLiveUi(value);
            SetBadge("GEÇİCİ", "#1B2A44", "#7DD3FC");
            TxtActiveReason.Text = $"Geçici %{value} • {nextHint}";
            DotStatus.Fill = BrushFromHex(hex);
            BtnSaveToProfile.Content = SaveButtonLabel(slot);
            BtnSaveToProfile.Visibility = Visibility.Visible;
            UpdateModeCardsUi();
        }
        else
        {
            var (slot, _, _, _, _) = ResolveClockOrGameSlot(includeGame: false);
            _manualOverride = "manual";
            _tempOverrideActive = false;
            _tempOverrideBaseMode = null;
            _saveTargetSlot = slot;
            _config.AutoEnabled = false;
            _isLoadingUi = true;
            ChkAuto.IsChecked = false;
            _isLoadingUi = false;
            if (saveConfigNow) ConfigService.Save(_config);

            _lastModeLabel = "Manuel";
            _lastModeHex = "#38BDF8";
            SyncLiveUi(value);
            SetBadge("MANUEL", "#152C44", "#7DD3FC");
            TxtActiveReason.Text = $"Manuel parlaklık: %{value} (Otomatik geçiş kapalı)";
            DotStatus.Fill = BrushFromHex("#38BDF8");
            BtnSaveToProfile.Content = SaveButtonLabel(slot);
            BtnSaveToProfile.Visibility = Visibility.Visible;
            UpdateModeCardsUi();
        }

        if (_overlayWindow?.IsVisible == true)
            _overlayWindow.UpdateState(value, _lastModeLabel, _lastModeHex);
    }

    private void ApplyManualBrightness(int value)
    {
        Interlocked.Exchange(ref _lastUserWriteTick, Environment.TickCount64);
        ApplyManualBrightnessState(value, saveConfigNow: true);
        PushBrightnessAsync(AppConfig.Clamp(value), null, smooth: false);
    }

    private void BtnSaveToProfile_Click(object sender, RoutedEventArgs e)
    {
        var val = _lastBrightness >= 0 ? _lastBrightness : (int)Math.Round(SldLive.Value);
        val = AppConfig.Clamp(val);
        var slot = string.IsNullOrWhiteSpace(_saveTargetSlot) ? ResolveClockOrGameSlot(includeGame: false).mode : _saveTargetSlot;

        _isLoadingUi = true;
        switch (slot)
        {
            case "game":
                _config.GameBrightness = val;
                SldGame.Value = val;
                TxtGameVal.Text = $"%{val}";
                break;
            case "night":
                _config.NightBrightness = val;
                SldNight.Value = val;
                TxtNightVal.Text = $"%{val}";
                break;
            default:
                _config.DayBrightness = val;
                SldDay.Value = val;
                TxtDayVal.Text = $"%{val}";
                break;
        }
        _isLoadingUi = false;

        ConfigService.Save(_config);
        UpdateModeCardSubtitles();

        _tempOverrideActive = false;
        _tempOverrideBaseMode = null;
        BtnSaveToProfile.Visibility = Visibility.Collapsed;

        var slotName = SlotDisplayName(slot);
        if (_config.AutoEnabled && _manualOverride == null)
        {
            _lastAppliedMode = slot;
            Task.Run(EvaluateTick);
        }
        else
        {
            TxtActiveReason.Text = $"Manuel parlaklık: %{val} ({slotName} profili güncellendi)";
        }

        SetFooter($"{slotName} profili %{val} olarak kaydedildi.");
    }

    private static void CancelCtsSafe(CancellationTokenSource? cts)
    {
        if (cts == null) return;
        try { cts.Cancel(); }
        catch (ObjectDisposedException) { }
    }

    private void PushBrightnessAsync(int targetB, int? targetC, bool smooth)
    {
        targetB = AppConfig.Clamp(targetB);
        _ddc.PreemptBackgroundReads();
        CancelCtsSafe(Volatile.Read(ref _extReadCts));

        lock (_writeQueueLock)
        {
            var epoch = Interlocked.Increment(ref _writeRequestEpoch);
            _pendingWrite = new BrightnessWriteRequest(targetB, targetC, smooth, epoch);
        }

        if (_writeSignal.CurrentCount == 0)
        {
            try { _writeSignal.Release(); } catch (SemaphoreFullException) { } catch (ObjectDisposedException) { }
        }
    }

    private async Task BrightnessWriterLoopAsync(CancellationToken token)
    {
        try
        {
            while (!token.IsCancellationRequested)
            {
                await _writeSignal.WaitAsync(token);

                while (!token.IsCancellationRequested)
                {
                    BrightnessWriteRequest req;
                    lock (_writeQueueLock)
                    {
                        if (!_pendingWrite.HasValue) break;
                        req = _pendingWrite.Value;
                        _pendingWrite = null;
                    }

                    var startB = _lastBrightness >= 0 ? _lastBrightness : req.TargetB;
                    if (req.Smooth && Math.Abs(req.TargetB - startB) >= 6)
                    {
                        var steps = Math.Min(5, Math.Max(2, Math.Abs(req.TargetB - startB) / 12));
                        for (var i = 1; i < steps; i++)
                        {
                            if (Volatile.Read(ref _writeRequestEpoch) != req.Epoch || token.IsCancellationRequested)
                                break;
                            var val = (int)Math.Round(startB + (req.TargetB - startB) * (i / (double)steps));
                            _ddc.SetBrightness(val, null, _config.ApplyToAllMonitors, _selectedMonitorDevice);
                            if (Volatile.Read(ref _writeRequestEpoch) == req.Epoch)
                            {
                                _ = Dispatcher.BeginInvoke(() =>
                                {
                                    SyncLiveUi(val);
                                    if (_overlayWindow?.IsVisible == true)
                                        _overlayWindow.UpdateState(val, _lastModeLabel, _lastModeHex);
                                });
                            }
                            await Task.Delay(35, token);
                        }
                    }

                    // Daha yeni bir istek geldiyse eskisini atla ve doğrudan yenisine geç!
                    if (Volatile.Read(ref _writeRequestEpoch) != req.Epoch)
                        continue;

                    var ok = _ddc.SetBrightness(req.TargetB, req.TargetC, _config.ApplyToAllMonitors, _selectedMonitorDevice);
                    if (ok && Volatile.Read(ref _writeRequestEpoch) == req.Epoch)
                    {
                        _lastBrightness = req.TargetB;
                        _ = Dispatcher.BeginInvoke(() =>
                        {
                            SyncLiveUi(req.TargetB);
                            if (req.TargetC.HasValue)
                                TxtContrastBadge.Text = $"Kontrast: %{req.TargetC.Value}";
                            if (_overlayWindow?.IsVisible == true)
                                _overlayWindow.UpdateState(req.TargetB, _lastModeLabel, _lastModeHex);
                            if (_trayIcon != null)
                                SetTrayTooltip($"ROG Strix Display • {_lastModeLabel} %{req.TargetB}");
                        });
                    }
                }
            }
        }
        catch (OperationCanceledException) { }
    }

    private async Task VcpWriterLoopAsync(CancellationToken token)
    {
        try
        {
            while (!token.IsCancellationRequested)
            {
                await _vcpSignal.WaitAsync(token);

                while (!token.IsCancellationRequested)
                {
                    KeyValuePair<byte, (int Value, string Label, bool Verify)> item;
                    lock (_vcpQueueLock)
                    {
                        if (_pendingVcp.Count == 0) break;
                        using var en = _pendingVcp.GetEnumerator();
                        en.MoveNext();
                        item = en.Current;
                        _pendingVcp.Remove(item.Key);
                    }

                    var (ok, rb) = _ddc.SetVcpValue(item.Key, item.Value.Value, _selectedMonitorDevice, verify: item.Value.Verify);
                    _ = Dispatcher.BeginInvoke(() =>
                    {
                        if (!ok)
                        {
                            SetFooter($"{item.Value.Label} uygulanamadı (monitör desteklemiyor veya meşgul).");
                            return;
                        }
                        SetFooter(rb.HasValue ? $"{item.Value.Label} uygulandı." : $"{item.Value.Label} gönderildi.");
                        if (item.Value.Verify)
                            RefreshExtendedStateAsync(silent: true);
                    });
                }
            }
        }
        catch (OperationCanceledException) { }
    }

    private async Task MonitorLoopAsync(CancellationToken token)
    {
        try
        {
            await Task.Delay(1800, token);
            while (!token.IsCancellationRequested)
            {
                try { EvaluateTick(); } catch { }
                await Task.Delay(Math.Max(2, _config.PollSeconds) * 1000, token);
            }
        }
        catch (OperationCanceledException) { }
    }

    private void EvaluateTick()
    {
        if (!_initialReadDone) return;

        // Boşta kalınca yalnızca seçili ASUS monitörü otomatik karart / hareket edince aç
        if (_isBlackoutActive)
        {
            if (_blackoutFromIdle && GetSystemIdleMs() < 1500)
                Dispatcher.BeginInvoke(ExitBlackout);
            return;
        }
        if (_config.IdleBlackoutMinutes > 0)
        {
            var idleMs = GetSystemIdleMs();
            if (idleMs >= (ulong)_config.IdleBlackoutMinutes * 60_000UL)
            {
                var blocked = _config.PreventBlackoutOnMedia
                    ? MediaGuardService.ShouldBlockIdleBlackout(
                        _config.Games, _config.DetectD3dFullscreen, _config.UseDwcGameList, out _)
                    : !string.IsNullOrEmpty(GameDetectorService.DetectRunningGame(
                        _config.Games, _config.DetectD3dFullscreen, _config.UseDwcGameList));

                if (!blocked)
                {
                    Dispatcher.BeginInvoke(() => EnterBlackout(fromIdle: true));
                    return;
                }
            }
        }

        // Manuel moddayken Capabilities okumadan sadece 6 sn'de bir hafif parlaklık sorgusu yap!
        if (!_config.AutoEnabled || _manualOverride != null)
        {
            var nowTick = Environment.TickCount64;
            if (_extReadInFlight) return;
            if (nowTick - Interlocked.Read(ref _lastUserWriteTick) < 3500) return;
            if (nowTick - Interlocked.Read(ref _lastManualPollTick) < 6000) return;
            Interlocked.Exchange(ref _lastManualPollTick, nowTick);

            var (ok, b, _) = _ddc.ReadLiveBrightnessOnly(_selectedMonitorDevice, readContrast: false);
            if (ok && b != _lastBrightness && Environment.TickCount64 - Interlocked.Read(ref _lastUserWriteTick) >= 3500)
            {
                _lastBrightness = b;
                Dispatcher.BeginInvoke(() =>
                {
                    SyncLiveUi(b);
                    if (_overlayWindow?.IsVisible == true)
                        _overlayWindow.UpdateState(b, _lastModeLabel, _lastModeHex);
                    if (_trayIcon != null)
                        SetTrayTooltip($"ROG Strix Display • {_lastModeLabel} %{b}");
                });
            }
            return;
        }

        var now = DateTime.Now.TimeOfDay;
        var dayStart = ParseHhmm(_config.DayStart, new TimeSpan(7, 0, 0));
        var nightStart = ParseHhmm(_config.NightStart, new TimeSpan(19, 0, 0));

        var detected = GameDetectorService.DetectRunningGame(
            _config.Games, _config.DetectD3dFullscreen, _config.UseDwcGameList);
        var detectedApp = string.IsNullOrEmpty(detected)
            ? GameDetectorService.DetectRunningAppProfile(_config.AppProfiles)
            : null;

        string mode, label, hex, badgeBg, reason;
        int targetB, targetC;
        bool applyAppContrast = _config.ApplyContrast;

        if (!string.IsNullOrEmpty(detected))
        {
            mode = "game";
            label = "Oyun";
            hex = "#E62429";
            badgeBg = "#4C1B21";
            reason = $"Algılanan oyun: {detected}";
            (targetB, targetC) = _config.GetProfileValues(mode);
        }
        else if (detectedApp != null)
        {
            mode = $"app:{detectedApp.ExeName}";
            label = "Uygulama";
            hex = "#38BDF8";
            badgeBg = "#152C44";
            reason = $"Özel profil: {detectedApp.ExeName}";
            targetB = AppConfig.Clamp(detectedApp.Brightness);
            targetC = AppConfig.Clamp(detectedApp.Contrast);
            applyAppContrast = detectedApp.ApplyContrast;
        }
        else if (IsDayTime(now, dayStart, nightStart))
        {
            mode = "day";
            label = "Gündüz";
            hex = "#F59E0B";
            badgeBg = "#463315";
            reason = $"Saat {DateTime.Now:HH:mm} • Gündüz ({dayStart:hh\\:mm}–{nightStart:hh\\:mm})";
            (targetB, targetC) = _config.GetProfileValues(mode);
        }
        else
        {
            mode = "night";
            label = "Gece";
            hex = "#818CF8";
            badgeBg = "#23254D";
            reason = $"Saat {DateTime.Now:HH:mm} • Gece ({nightStart:hh\\:mm}–{dayStart:hh\\:mm})";
            (targetB, targetC) = _config.GetProfileValues(mode);
        }

        // Geçici manuel ayar aktifken AYNI dilimdeysek kullanıcının değerine dokunma!
        // Saat dilimi değiştiğinde veya oyun açılıp kapandığında otomatik devam eder.
        if (_tempOverrideActive)
        {
            if (mode == _tempOverrideBaseMode)
            {
                var nextHint = mode switch
                {
                    "game" => "Oyun kapanınca otomatik moda döner",
                    "day" => $"{nightStart:hh\\:mm}'da Gece moduna (veya oyunda) döner",
                    _ => $"{dayStart:hh\\:mm}'da Gündüz moduna (veya oyunda) döner",
                };
                _saveTargetSlot = mode;
                _lastModeLabel = "Geçici";
                _lastModeHex = hex;
                Dispatcher.BeginInvoke(() =>
                {
                    SetBadge("GEÇİCİ", "#1B2A44", "#7DD3FC");
                    TxtActiveReason.Text = $"Geçici %{_lastBrightness} • {nextHint}";
                    DotStatus.Fill = BrushFromHex(hex);
                    BtnSaveToProfile.Content = SaveButtonLabel(mode);
                    BtnSaveToProfile.Visibility = Visibility.Visible;
                    if (_overlayWindow?.IsVisible == true && _lastBrightness >= 0)
                        _overlayWindow.UpdateState(_lastBrightness, "Geçici", hex);
                });
                return;
            }

            // Dilim değişti (ör. Gündüz → Gece veya oyun açıldı/kapandı): geçici ayarı bırak!
            _tempOverrideActive = false;
            _tempOverrideBaseMode = null;
            Dispatcher.BeginInvoke(() => BtnSaveToProfile.Visibility = Visibility.Collapsed);
        }

        var shouldApply = (mode != _lastAppliedMode) || (_lastBrightness != targetB);

        _lastModeLabel = label;
        _lastModeHex = hex;

        Dispatcher.BeginInvoke(() =>
        {
            SetBadge(label.ToUpperInvariant(), badgeBg, hex);
            TxtActiveReason.Text = $"{reason} → %{targetB}";
            DotStatus.Fill = BrushFromHex(hex);
            if (_overlayWindow?.IsVisible == true)
                _overlayWindow.UpdateState(_lastBrightness, label, hex);
        });

        if (shouldApply)
        {
            _lastAppliedMode = mode;
            PushBrightnessAsync(targetB, applyAppContrast ? targetC : null, _config.SmoothTransition);
        }
    }

    private void UpdateModeCardsUi()
    {
        var active = (_config.AutoEnabled && _manualOverride == null) ? "auto" : _manualOverride;
        var t = ThemeService.Current;
        StyleModeCard(CardAuto, StripeAuto, PillAuto, TxtPillAuto, active == "auto", t.Accent, "Ctrl+Alt+7", t);
        StyleModeCard(CardDay, StripeDay, PillDay, TxtPillDay, active == "day", "#F59E0B", "Ctrl+Alt+8", t);
        StyleModeCard(CardNight, StripeNight, PillNight, TxtPillNight, active == "night", "#818CF8", "Ctrl+Alt+9", t);
        StyleModeCard(CardGame, StripeGame, PillGame, TxtPillGame, active == "game", "#E62429", "Ctrl+Alt+0", t);
    }

    private static void StyleModeCard(Border card, Border stripe, Border pill, TextBlock pillText, bool active, string accent, string shortcut, ThemePalette t)
    {
        if (active)
        {
            card.BorderBrush = BrushFromHex(accent);
            card.Background = BrushFromHex(t.AccentDim);
            stripe.Background = BrushFromHex(accent);
            pill.Background = BrushFromHex(accent);
            pill.BorderBrush = BrushFromHex(accent);
            pillText.Text = "AKTİF";
            pillText.Foreground = BrushFromHex(accent == t.Accent ? t.OnAccentText : "#0A0F1C");
        }
        else
        {
            card.BorderBrush = BrushFromHex(t.BorderSubtle);
            card.Background = BrushFromHex(t.BgCard);
            stripe.Background = BrushFromHex(t.BorderSubtle);
            pill.Background = BrushFromHex(t.BgCardAlt);
            pill.BorderBrush = BrushFromHex(t.BorderSubtle);
            pillText.Text = shortcut;
            pillText.Foreground = BrushFromHex(t.TextMuted);
        }
    }

    private void SetBadge(string text, string bgHex, string fgHex)
    {
        TxtModeBadge.Text = text;
        TxtModeBadge.Foreground = BrushFromHex(fgHex);
        BadgeMode.Background = BrushFromHex(bgHex);
        BadgeMode.BorderBrush = BrushFromHex(fgHex);
    }

    private void SetFooter(string msg) => TxtFooter.Text = msg;

    private static bool TryParseStrictHhmm(string raw, out TimeSpan result)
    {
        result = default;
        var parts = (raw ?? "").Trim().Split(':');
        if (parts.Length == 2 &&
            int.TryParse(parts[0], out var h) && h is >= 0 and <= 23 &&
            int.TryParse(parts[1], out var m) && m is >= 0 and <= 59 &&
            parts[1].Length == 2)
        {
            result = new TimeSpan(h, m, 0);
            return true;
        }
        return false;
    }

    private static TimeSpan ParseHhmm(string raw, TimeSpan fallback)
        => TryParseStrictHhmm(raw, out var ts) ? ts : fallback;

    private static bool IsDayTime(TimeSpan now, TimeSpan dayStart, TimeSpan nightStart)
        => dayStart < nightStart
            ? (now >= dayStart && now < nightStart)
            : (now >= dayStart || now < nightStart);

    private static readonly Dictionary<string, SolidColorBrush> BrushCache = new(StringComparer.OrdinalIgnoreCase);

    private static SolidColorBrush BrushFromHex(string hex)
    {
        if (BrushCache.TryGetValue(hex, out var cached))
            return cached;
        try
        {
            var b = new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex));
            b.Freeze();
            BrushCache[hex] = b;
            return b;
        }
        catch
        {
            return Brushes.White;
        }
    }

    // === UI OLAYLARI ===

    private void BtnMinimize_Click(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;
    private void BtnHideToTray_Click(object sender, RoutedEventArgs e) => Hide();
    private void BtnClose_Click(object sender, RoutedEventArgs e) => Close();

    private void MainWindow_StateChanged(object? sender, EventArgs e)
    {
        // Normal minimize stays on taskbar
    }

    private void MainWindow_Closing(object? sender, System.ComponentModel.CancelEventArgs e)
    {
        if (!_quitting && _config.MinimizeToTray)
        {
            e.Cancel = true;
            Hide();
            TrimSelfWorkingSet();
            return;
        }
        Cleanup();
    }

    private void QuitApp()
    {
        _quitting = true;
        Close();
        System.Windows.Application.Current.Shutdown(0);
    }

    private void Cleanup()
    {
        if (_isBlackoutActive)
        {
            try
            {
                _blackoutWindow?.Close();
                _blackoutWindow = null;
                _ddc.SetBrightness(_preBlackoutBrightness, null, _config.ApplyToAllMonitors, _selectedMonitorDevice);
            }
            catch { }
            _isBlackoutActive = false;
        }
        ConfigService.FlushNow(_config);
        CancelCtsSafe(Interlocked.Exchange(ref _nudgeDebounceCts, null));
        CancelCtsSafe(Interlocked.Exchange(ref _extReadCts, null));
        _cts.Cancel();
        UnregisterHotkeys();
        if (_overlayWindow != null)
        {
            _overlayWindow.Close();
            _overlayWindow = null;
        }
        if (_trayIcon != null)
        {
            var cms = _trayIcon.ContextMenuStrip;
            _trayIcon.ContextMenuStrip = null;
            _trayIcon.Visible = false;
            _trayIcon.Dispose();
            cms?.Dispose();
            _trayIcon = null;
        }
        _trayDrawingIcon?.Dispose();
        _cts.Dispose();
    }

    private void SetTrayTooltip(string text)
    {
        if (_trayIcon == null) return;
        _trayIcon.Text = text.Length > 120 ? text[..120] : text;
    }

    private void SldLive_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_isLoadingUi) return;
        TxtLiveValue.Text = $"%{(int)Math.Round(SldLive.Value)}";
    }

    private void SldLive_MouseUp(object sender, MouseButtonEventArgs e)
    {
        if (_isLoadingUi) return;
        ApplyManualBrightness((int)Math.Round(SldLive.Value));
    }

    private void SldLive_KeyUp(object sender, System.Windows.Input.KeyEventArgs e)
    {
        if (_isLoadingUi) return;
        if (e.Key is Key.Left or Key.Right or Key.Up or Key.Down) return; // Debounced PreviewKeyDown zaten uygular
        ApplyManualBrightness((int)Math.Round(SldLive.Value));
    }

    private void BtnNudgeMinus_Click(object sender, RoutedEventArgs e) => NudgeLiveBrightness(-1);
    private void BtnNudgePlus_Click(object sender, RoutedEventArgs e) => NudgeLiveBrightness(1);

    private void MainWindow_PreviewKeyDown(object sender, System.Windows.Input.KeyEventArgs e)
    {
        // Metin kutusunda yazarken ok tuşları metin imlecini yönetsin
        if (Keyboard.FocusedElement is System.Windows.Controls.TextBox) return;
        if (e.Key is Key.Left or Key.Down)
        {
            if (Keyboard.FocusedElement is Slider sl && sl != SldLive)
            {
                var step = sl.TickFrequency > 1 ? sl.TickFrequency : 1;
                sl.Value = Math.Max(sl.Minimum, Math.Round(sl.Value) - step);
                SaveOrPushFocusedSlider(sl);
            }
            else
            {
                NudgeLiveBrightness(-1);
            }
            e.Handled = true;
        }
        else if (e.Key is Key.Right or Key.Up)
        {
            if (Keyboard.FocusedElement is Slider sl && sl != SldLive)
            {
                var step = sl.TickFrequency > 1 ? sl.TickFrequency : 1;
                sl.Value = Math.Min(sl.Maximum, Math.Round(sl.Value) + step);
                SaveOrPushFocusedSlider(sl);
            }
            else
            {
                NudgeLiveBrightness(1);
            }
            e.Handled = true;
        }
    }

    private void SaveOrPushFocusedSlider(Slider sl)
    {
        if (sl == SldDay || sl == SldNight || sl == SldGame)
        {
            SaveProfilesAndReevaluate();
        }
        else
        {
            HwSlider_MouseUp(sl, null!);
        }
    }

    private void NudgeLiveBrightness(int delta)
    {
        Interlocked.Exchange(ref _lastUserWriteTick, Environment.TickCount64);
        _ddc.PreemptBackgroundReads();
        CancelCtsSafe(Volatile.Read(ref _extReadCts));
        var baseVal = _lastBrightness >= 0 ? _lastBrightness : (int)Math.Round(SldLive.Value);
        var next = AppConfig.Clamp(baseVal + delta);

        ApplyManualBrightnessState(next, saveConfigNow: false);

        // Hızlı basımlarda I2C hattını yormadan 90ms debounce ile tek yazıcı kuyruğuna gönder
        var cts = new CancellationTokenSource();
        var prev = Interlocked.Exchange(ref _nudgeDebounceCts, cts);
        CancelCtsSafe(prev);
        var token = cts.Token;
        var targetVal = next;
        var saveNeeded = !_config.AutoEnabled;
        Task.Run(async () =>
        {
            try
            {
                await Task.Delay(90, token);
                if (saveNeeded) ConfigService.Save(_config);
                PushBrightnessAsync(targetVal, null, smooth: false);
            }
            catch (OperationCanceledException) { }
            finally
            {
                Interlocked.CompareExchange(ref _nudgeDebounceCts, null, cts);
                cts.Dispose();
            }
        });
    }

    private void MainWindow_PreviewMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton == MouseButton.XButton1) // Mouse geri (sol alt yan tuş)
        {
            if (_activePage > 0) SelectPage(_activePage - 1);
            e.Handled = true;
        }
        else if (e.ChangedButton == MouseButton.XButton2) // Mouse ileri (sol üst yan tuş)
        {
            if (_activePage < 3) SelectPage(_activePage + 1);
            e.Handled = true;
        }
    }

    private void BtnPreset_Click(object sender, RoutedEventArgs e)
    {
        if (sender is System.Windows.Controls.Button btn && int.TryParse(btn.Tag?.ToString(), out var val))
            ApplyManualBrightness(val);
    }

    private void BtnToggleOverlay_Click(object sender, RoutedEventArgs e) => ToggleOverlay();
    private void BtnBlackout_Click(object sender, RoutedEventArgs e) => ToggleBlackout();

    private void ToggleBlackout()
    {
        if (_isBlackoutActive) ExitBlackout();
        else EnterBlackout();
    }

    private void EnterBlackout() => EnterBlackout(fromIdle: false);

    private void EnterBlackout(bool fromIdle)
    {
        if (_isBlackoutActive) return;
        _preBlackoutBrightness = _lastBrightness >= 0 ? _lastBrightness : (int)Math.Round(SldLive.Value);
        _isBlackoutActive = true;
        _blackoutFromIdle = fromIdle;
        Interlocked.Exchange(ref _lastUserWriteTick, Environment.TickCount64);

        var targetDev = _selectedMonitorDevice ?? _currentMonitor?.Device;
        var targetScreen = BlackoutWindow.FindScreen(targetDev);

        // Mini HUD aynı monitördeyse siyah perdede parlamaması için geçici olarak gizle
        _hidOverlayForBlackout = false;
        if (_overlayWindow?.IsVisible == true)
        {
            try
            {
                var hudCenter = _overlayWindow.PointToScreen(new System.Windows.Point(_overlayWindow.ActualWidth / 2.0, _overlayWindow.ActualHeight / 2.0));
                var hudScreen = Forms.Screen.FromPoint(new System.Drawing.Point((int)Math.Round(hudCenter.X), (int)Math.Round(hudCenter.Y)));
                if (string.Equals(hudScreen.DeviceName, targetScreen.DeviceName, StringComparison.OrdinalIgnoreCase))
                {
                    _overlayWindow.Hide();
                    _hidOverlayForBlackout = true;
                }
            }
            catch { }
        }

        if (_blackoutWindow == null)
        {
            _blackoutWindow = new BlackoutWindow();
            _blackoutWindow.WakeRequested += () => Dispatcher.BeginInvoke(ExitBlackout);
        }
        _blackoutWindow.ShowOnMonitor(targetDev);

        BtnBlackout.Content = "☀ Aç";
        BtnBlackout.Foreground = BrushFromHex(ThemeService.Current.AccentText);
        SetFooter("ASUS ekran karartıldı — açmak için tıklayın, tuşa basın veya Ctrl+Alt+K.");

        // Arka plan ışığını da %0'a indir (kayıtlı profil/otomatik mod bozulmaz)
        PushBrightnessAsync(0, null, smooth: false);
    }

    private void ExitBlackout()
    {
        if (!_isBlackoutActive) return;
        _isBlackoutActive = false;
        _blackoutFromIdle = false;
        Interlocked.Exchange(ref _lastUserWriteTick, Environment.TickCount64);

        try { _blackoutWindow?.Hide(); } catch { }

        if (_hidOverlayForBlackout && _config.ShowMiniOverlay)
        {
            _overlayWindow?.Show();
            _hidOverlayForBlackout = false;
        }

        BtnBlackout.Content = "⏾ Karart";
        BtnBlackout.SetResourceReference(ForegroundProperty, "TextPrimary");

        var restoreB = AppConfig.Clamp(_preBlackoutBrightness);
        _lastBrightness = restoreB;
        SyncLiveUi(restoreB);
        PushBrightnessAsync(restoreB, null, smooth: false);
        SetFooter($"Ekran açıldı (%{restoreB}).");
    }
    private void BtnRefreshMonitor_Click(object sender, RoutedEventArgs e)
    {
        _ddc.ClearCache();
        RefreshMonitorAsync(applyInitial: true, forceRefresh: true, triggerExtendedAfter: _activePage == 1);
    }

    private void CmbMonitor_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_isLoadingUi) return;
        var idx = CmbMonitor.SelectedIndex;
        if (idx >= 0 && idx < _monitors.Count)
        {
            _selectedMonitorDevice = _monitors[idx].Device;
            _currentMonitor = _monitors[idx];
            _lastBrightness = _currentMonitor.Brightness;
            TxtMonitorStatus.Text = _currentMonitor.DisplayLabel;
            TxtContrastBadge.Text = _currentMonitor.Contrast >= 0 ? $"Kontrast: %{_currentMonitor.Contrast}" : "Kontrast: —";
            SyncLiveUi(_currentMonitor.Brightness);
            if (_overlayWindow?.IsVisible == true)
                _overlayWindow.UpdateState(_lastBrightness, _lastModeLabel, _lastModeHex);
            RefreshBrightnessOnlyAsync();
            if (_activePage == 1) RefreshExtendedStateAsync(silent: true);
            SetFooter($"Hedef monitör seçildi: {_currentMonitor.Model}");
        }
    }

    private void CardAuto_Click(object sender, MouseButtonEventArgs e) => SelectMode("auto");
    private void CardDay_Click(object sender, MouseButtonEventArgs e) => SelectMode("day");
    private void CardNight_Click(object sender, MouseButtonEventArgs e) => SelectMode("night");
    private void CardGame_Click(object sender, MouseButtonEventArgs e) => SelectMode("game");

    private void ProfileSlider_Changed(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_isLoadingUi) return;
        TxtDayVal.Text = $"%{(int)Math.Round(SldDay.Value)}";
        TxtNightVal.Text = $"%{(int)Math.Round(SldNight.Value)}";
        TxtGameVal.Text = $"%{(int)Math.Round(SldGame.Value)}";
    }

    private void ProfileSlider_MouseUp(object sender, MouseButtonEventArgs e) => SaveProfilesAndReevaluate();
    private void ProfileInput_Changed(object sender, RoutedEventArgs e) => SaveProfilesAndReevaluate();

    private void SaveProfilesAndReevaluate()
    {
        if (_isLoadingUi) return;
        var dayRaw = TxtDayStart.Text.Trim();
        var nightRaw = TxtNightStart.Text.Trim();
        if (TryParseStrictHhmm(dayRaw, out _)) _config.DayStart = dayRaw;
        if (TryParseStrictHhmm(nightRaw, out _)) _config.NightStart = nightRaw;
        _config.DayBrightness = AppConfig.Clamp((int)Math.Round(SldDay.Value));
        _config.NightBrightness = AppConfig.Clamp((int)Math.Round(SldNight.Value));
        _config.GameBrightness = AppConfig.Clamp((int)Math.Round(SldGame.Value));

        if (int.TryParse(TxtDayContrast.Text.Trim(), out var dc)) _config.DayContrast = AppConfig.Clamp(dc);
        if (int.TryParse(TxtNightContrast.Text.Trim(), out var nc)) _config.NightContrast = AppConfig.Clamp(nc);
        if (int.TryParse(TxtGameContrast.Text.Trim(), out var gc)) _config.GameContrast = AppConfig.Clamp(gc);

        ConfigService.Save(_config);
        UpdateModeCardSubtitles();
        _lastAppliedMode = null;
        Task.Run(EvaluateTick);
        SetFooter("Profil değerleri kaydedildi.");
    }

    // === OYUN LİSTESİ ===

    private void BtnShowUserGames_Click(object sender, RoutedEventArgs e)
    {
        _showingDwcGames = false;
        BtnShowUserGames.Style = (Style)FindResource("AccentButton");
        BtnShowDwcGames.Style = (Style)FindResource("DarkButton");
        UpdateGamesView();
    }

    private void BtnShowDwcGames_Click(object sender, RoutedEventArgs e)
    {
        _showingDwcGames = true;
        BtnShowDwcGames.Style = (Style)FindResource("AccentButton");
        BtnShowUserGames.Style = (Style)FindResource("DarkButton");
        UpdateGamesView();
    }

    private void TxtGameSearch_TextChanged(object sender, TextChangedEventArgs e) => UpdateGamesView();

    private void UpdateGamesView()
    {
        var q = (TxtGameSearch.Text ?? "").Trim();
        if (_showingDwcGames)
        {
            TxtGamesHeader.Text = $"DisplayWidget Center Oyunları ({_dwcEntries.Count})";
            TxtGamesSub.Text = "ASUS DisplayWidget Center'dan salt okunur olarak yüklenir.";
            var items = _dwcEntries
                .Where(g => string.IsNullOrEmpty(q) || g.AppName.Contains(q, StringComparison.OrdinalIgnoreCase) || g.ExeName.Contains(q, StringComparison.OrdinalIgnoreCase))
                .Select(g => new GameListRow
                {
                    ExeName = g.ExeName,
                    DisplayTitle = g.AppName,
                    Subtitle = g.ExeName,
                    RemoveVisibility = Visibility.Collapsed,
                }).ToList();
            IcGames.ItemsSource = items;
        }
        else
        {
            TxtGamesHeader.Text = $"Kişisel Oyun Listesi ({_config.Games.Count})";
            TxtGamesSub.Text = _config.UseDwcGameList && _dwcEntries.Count > 0
                ? $"Buna ek olarak DisplayWidget Center'dan {_dwcEntries.Count} oyun otomatik takip ediliyor."
                : "Oyun açıldığında parlaklık otomatik Oyun profiline geçer.";
            var items = _config.Games
                .Where(g => string.IsNullOrEmpty(q) || g.Contains(q, StringComparison.OrdinalIgnoreCase))
                .Select(g => new GameListRow
                {
                    ExeName = g,
                    DisplayTitle = Path.GetFileNameWithoutExtension(g),
                    Subtitle = g,
                    RemoveVisibility = Visibility.Visible,
                }).ToList();
            IcGames.ItemsSource = items;
        }
    }

    private void BtnAddGameExe_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new Microsoft.Win32.OpenFileDialog
        {
            Title = "Oyun .exe dosyasını seç",
            Filter = "Uygulama (*.exe)|*.exe",
        };
        if (dlg.ShowDialog(this) == true)
        {
            AddGameName(Path.GetFileName(dlg.FileName));
        }
    }

    private void BtnAddRunningApp_Click(object sender, RoutedEventArgs e)
    {
        var apps = GameDetectorService.ListActiveUserApps();
        var picker = new AppPickerDialog(apps) { Owner = this };
        if (picker.ShowDialog() == true && !string.IsNullOrWhiteSpace(picker.SelectedExe))
        {
            AddGameName(picker.SelectedExe);
        }
    }

    private void AddGameName(string exeName)
    {
        if (!_config.Games.Any(g => string.Equals(g, exeName, StringComparison.OrdinalIgnoreCase)))
        {
            _config.Games.Add(exeName);
            ConfigService.Save(_config);
            _showingDwcGames = false;
            BtnShowUserGames.Style = (Style)FindResource("AccentButton");
            BtnShowDwcGames.Style = (Style)FindResource("DarkButton");
            UpdateGamesView();
            UpdateModeCardSubtitles();
            SetFooter($"Listeye eklendi: {exeName}");
        }
    }

    private void BtnRemoveGame_Click(object sender, RoutedEventArgs e)
    {
        if (sender is System.Windows.Controls.Button btn && btn.Tag is string exe)
        {
            _config.Games.RemoveAll(g => string.Equals(g, exe, StringComparison.OrdinalIgnoreCase));
            ConfigService.Save(_config);
            UpdateGamesView();
            UpdateModeCardSubtitles();
            SetFooter($"Listeden çıkarıldı: {exe}");
        }
    }

    // === UYGULAMAYA ÖZEL PARLAKLIK & KONTRAST PROFİLLERİ ===

    private void UpdateAppProfilesView()
    {
        if (IcAppProfiles == null) return;
        var rows = (_config.AppProfiles ?? new())
            .Select(p => new AppProfileRow
            {
                ExeName = p.ExeName,
                Summary = p.ApplyContrast
                    ? $"Parlaklık %{AppConfig.Clamp(p.Brightness)}  •  Kontrast %{AppConfig.Clamp(p.Contrast)}"
                    : $"Parlaklık %{AppConfig.Clamp(p.Brightness)}"
            }).ToList();
        IcAppProfiles.ItemsSource = rows;
    }

    private void BtnPickAppRule_Click(object sender, RoutedEventArgs e)
    {
        var apps = GameDetectorService.ListActiveUserApps();
        var picker = new AppPickerDialog(apps) { Owner = this };
        if (picker.ShowDialog() == true && !string.IsNullOrWhiteSpace(picker.SelectedExe))
            TxtAppRuleExe.Text = picker.SelectedExe;
    }

    private void BtnAddAppRule_Click(object sender, RoutedEventArgs e)
    {
        var exe = (TxtAppRuleExe.Text ?? "").Trim();
        if (string.IsNullOrWhiteSpace(exe))
        {
            SetFooter("Önce bir uygulama (.exe) adı gir veya Seç butonunu kullan.");
            return;
        }
        if (!exe.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) exe += ".exe";
        var b = int.TryParse(TxtAppRuleB.Text.Trim(), out var bv) ? AppConfig.Clamp(bv) : 80;
        var c = int.TryParse(TxtAppRuleC.Text.Trim(), out var cv) ? AppConfig.Clamp(cv) : 70;
        var applyC = ChkAppRuleC.IsChecked == true;

        _config.AppProfiles ??= new();
        _config.AppProfiles.RemoveAll(p => string.Equals(p.ExeName, exe, StringComparison.OrdinalIgnoreCase));
        _config.AppProfiles.Add(new AppBrightnessProfile
        {
            ExeName = exe,
            Brightness = b,
            Contrast = c,
            ApplyContrast = applyC
        });
        ConfigService.Save(_config);
        TxtAppRuleExe.Text = "";
        UpdateAppProfilesView();
        _lastAppliedMode = null;
        Task.Run(EvaluateTick);
        SetFooter($"Özel profil eklendi: {exe} (%{b}{(applyC ? $" / Kontrast %{c}" : "")})");
    }

    private void BtnRemoveAppRule_Click(object sender, RoutedEventArgs e)
    {
        if (sender is System.Windows.Controls.Button btn && btn.Tag is string exe)
        {
            _config.AppProfiles?.RemoveAll(p => string.Equals(p.ExeName, exe, StringComparison.OrdinalIgnoreCase));
            ConfigService.Save(_config);
            UpdateAppProfilesView();
            _lastAppliedMode = null;
            Task.Run(EvaluateTick);
            SetFooter($"Özel profil silindi: {exe}");
        }
    }

    // === AYARLAR ===

    private void SettingToggle_Click(object sender, RoutedEventArgs e)
    {
        if (_isLoadingUi) return;
        _config.AutoEnabled = ChkAuto.IsChecked == true;
        _config.UseDwcGameList = ChkDwc.IsChecked == true;
        _config.DetectD3dFullscreen = ChkD3d.IsChecked == true;
        _config.SmoothTransition = ChkSmooth.IsChecked == true;
        _config.ApplyContrast = ChkContrast.IsChecked == true;
        var startMinChanged = _config.StartMinimized != (ChkStartMin.IsChecked == true);
        _config.MinimizeToTray = ChkTray.IsChecked == true;
        _config.StartMinimized = ChkStartMin.IsChecked == true;
        _config.EnableHotkeys = ChkHotkeys.IsChecked == true;
        _config.PreventBlackoutOnMedia = ChkPreventMediaBlackout.IsChecked == true;
        _config.ApplyToAllMonitors = ChkAllMonitors.IsChecked == true;

        var wantOverlay = ChkOverlay.IsChecked == true;
        if (wantOverlay != _config.ShowMiniOverlay)
        {
            _config.ShowMiniOverlay = wantOverlay;
            SetOverlayVisible(wantOverlay);
        }

        if (_config.AutoEnabled)
        {
            _manualOverride = null;
        }
        else
        {
            _tempOverrideActive = false;
            _tempOverrideBaseMode = null;
            BtnSaveToProfile.Visibility = Visibility.Collapsed;
        }

        if (startMinChanged && StartupService.IsEnabled())
            StartupService.SetEnabled(true, _config.StartMinimized);

        ConfigService.Save(_config);
        UpdateHotkeys();
        UpdateModeCardSubtitles();
        UpdateModeCardsUi();
        UpdateGamesView();
        _lastAppliedMode = null;
        Task.Run(EvaluateTick);
        SetFooter("Ayarlar güncellendi.");
    }

    private void ChkAutostart_Click(object sender, RoutedEventArgs e)
    {
        if (_isLoadingUi) return;
        var want = ChkAutostart.IsChecked == true;
        if (!StartupService.SetEnabled(want, ChkStartMin.IsChecked == true))
        {
            ConfirmDialog.Info(this, "Başlangıç Ayarı", "Windows başlangıç kaydı güncellenemedi.");
            ChkAutostart.IsChecked = StartupService.IsEnabled();
            return;
        }
        SetFooter(want ? "Windows açılışında otomatik başlatma açıldı." : "Windows başlangıç kaydı kaldırıldı.");
    }

    private void BtnSaveAdvanced_Click(object sender, RoutedEventArgs e)
    {
        _config.PreferredModel = string.IsNullOrWhiteSpace(TxtPreferredModel.Text) ? "XG27ACMES" : TxtPreferredModel.Text.Trim();
        if (int.TryParse(TxtPollSec.Text.Trim(), out var poll)) _config.PollSeconds = Math.Clamp(poll, 2, 60);
        if (int.TryParse(TxtHudStep.Text.Trim(), out var step)) _config.HudStep = Math.Clamp(step, 1, 25);
        TxtPollSec.Text = _config.PollSeconds.ToString();
        TxtHudStep.Text = _config.HudStep.ToString();
        _ddc.PreferredModel = _config.PreferredModel;
        ConfigService.Save(_config);
        RefreshMonitorAsync(applyInitial: true);
        SetFooter("Gelişmiş ayarlar kaydedildi.");
    }

    // === GÖRÜNTÜ & SES (DONANIM DDC/CI) ===

    private void HwSummaryBar_Click(object sender, MouseButtonEventArgs e)
    {
        SelectPage(1);
        RefreshExtendedStateAsync(silent: true);
    }

    private void BtnReadAllVcp_Click(object sender, RoutedEventArgs e) => RefreshExtendedStateAsync(silent: false);

    private void RefreshExtendedStateAsync(bool silent)
    {
        var cts = new CancellationTokenSource();
        var prev = Interlocked.Exchange(ref _extReadCts, cts);
        CancelCtsSafe(prev);
        var token = cts.Token;

        _extReadInFlight = true;
        Task.Run(() =>
        {
            try
            {
                var st = _ddc.ReadExtendedState(_selectedMonitorDevice, token);
                if (token.IsCancellationRequested || st == null)
                {
                    if (!silent && !token.IsCancellationRequested)
                    {
                        Dispatcher.BeginInvoke(() =>
                        {
                            TxtQuickHwSummary.Text = "Monitör okunamadı";
                            SetFooter("Görüntü ve ses ayarları monitörden okunamadı.");
                        });
                    }
                    return;
                }
                Dispatcher.BeginInvoke(() =>
                {
                    if (token.IsCancellationRequested) return;
                    _hwState = st;
                    ApplyExtendedStateToUi(st);
                    if (!silent) SetFooter("Monitör ayarları yeniden okundu.");
                });
            }
            catch (OperationCanceledException) { }
            finally
            {
                if (Interlocked.CompareExchange(ref _extReadCts, null, cts) == cts)
                {
                    _extReadInFlight = false;
                }
                cts.Dispose();
            }
        });
    }

    private void ApplyExtendedStateToUi(MonitorExtendedState st)
    {
        _isLoadingUi = true;
        try
        {
            if (st.Contrast.HasValue)
            {
                SldHwContrast.Value = st.Contrast.Value;
                TxtHwContrast.Text = $"%{st.Contrast.Value}";
                TxtContrastBadge.Text = $"Kontrast: %{st.Contrast.Value}";
            }
            if (st.Saturation.HasValue)
            {
                SldHwSaturation.Value = st.Saturation.Value;
                TxtHwSaturation.Text = $"%{st.Saturation.Value}";
            }
            if (st.Sharpness.HasValue)
            {
                SldHwSharpness.Value = st.Sharpness.Value;
                TxtHwSharpness.Text = $"{st.Sharpness.Value}";
            }
            if (st.RedGain.HasValue)
            {
                SldRgbR.Value = st.RedGain.Value;
                TxtRgbR.Text = $"{st.RedGain.Value}";
            }
            if (st.GreenGain.HasValue)
            {
                SldRgbG.Value = st.GreenGain.Value;
                TxtRgbG.Text = $"{st.GreenGain.Value}";
            }
            if (st.BlueGain.HasValue)
            {
                SldRgbB.Value = st.BlueGain.Value;
                TxtRgbB.Text = $"{st.BlueGain.Value}";
            }
            if (st.AudioVolume.HasValue)
            {
                SldHwVolume.Value = st.AudioVolume.Value;
                TxtHwVolume.Text = $"%{st.AudioVolume.Value}";
            }

            UpdateMuteButtonUi(st.AudioMute == 1);
            HighlightChipGroup(new[] { BtnG18, BtnG20, BtnG22, BtnG24, BtnG26 }, st.GammaRaw, isGamma: true);
            HighlightChipGroup(new[] { BtnCT5000, BtnCT6500, BtnCT7500, BtnCT9300, BtnCTUser }, st.ColorPreset, isGamma: false);
            HighlightChipGroup(new[] { BtnInputDp, BtnInputHdmi, BtnInputUsbc }, st.InputSource, isGamma: false);

            var parts = new List<string>();
            if (st.Contrast.HasValue) parts.Add($"Kontrast %{st.Contrast.Value}");
            if (st.Saturation.HasValue) parts.Add($"Doygunluk %{st.Saturation.Value}");
            if (st.Sharpness.HasValue) parts.Add($"Keskinlik {st.Sharpness.Value}");
            if (st.GammaLabel != "—") parts.Add($"Gamma {st.GammaLabel}");
            if (st.InputLabel != "—") parts.Add(st.InputLabel);
            if (st.AudioVolume.HasValue) parts.Add(st.AudioMute == 1 ? "Sessiz" : $"Ses %{st.AudioVolume.Value}");
            TxtQuickHwSummary.Text = parts.Count > 0 ? string.Join("  •  ", parts) : "Hazır";
        }
        finally
        {
            _isLoadingUi = false;
        }
    }

    private void UpdateMuteButtonUi(bool muted)
    {
        var t = ThemeService.Current;
        BtnMuteToggle.Content = muted ? "🔇 Sessiz" : "🔊 Açık";
        BtnMuteToggle.Background = BrushFromHex(muted ? t.Accent : t.BgCardAlt);
        BtnMuteToggle.BorderBrush = BrushFromHex(muted ? t.AccentBright : t.BorderSubtle);
        BtnMuteToggle.Foreground = BrushFromHex(muted ? t.OnAccentText : t.TextSecondary);
    }

    private static void HighlightChipGroup(System.Windows.Controls.Button[] buttons, int? activeValue, bool isGamma)
    {
        var t = ThemeService.Current;
        foreach (var btn in buttons)
        {
            if (!int.TryParse(btn.Tag?.ToString(), out var tagVal)) continue;
            var match = activeValue.HasValue && (activeValue.Value == tagVal || (isGamma && (activeValue.Value == (tagVal >> 8))));
            btn.Background = BrushFromHex(match ? t.Accent : t.BgCardAlt);
            btn.BorderBrush = BrushFromHex(match ? t.AccentBright : t.BorderSubtle);
            btn.Foreground = BrushFromHex(match ? t.OnAccentText : t.TextSecondary);
        }
    }

    private void HwSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_isLoadingUi) return;
        if (sender == SldHwContrast) TxtHwContrast.Text = $"%{(int)Math.Round(SldHwContrast.Value)}";
        else if (sender == SldHwSaturation) TxtHwSaturation.Text = $"%{(int)Math.Round(SldHwSaturation.Value)}";
        else if (sender == SldHwSharpness) TxtHwSharpness.Text = $"{(int)Math.Round(SldHwSharpness.Value)}";
        else if (sender == SldRgbR) TxtRgbR.Text = $"{(int)Math.Round(SldRgbR.Value)}";
        else if (sender == SldRgbG) TxtRgbG.Text = $"{(int)Math.Round(SldRgbG.Value)}";
        else if (sender == SldRgbB) TxtRgbB.Text = $"{(int)Math.Round(SldRgbB.Value)}";
        else if (sender == SldHwVolume) TxtHwVolume.Text = $"%{(int)Math.Round(SldHwVolume.Value)}";
    }

    private void HwSlider_MouseUp(object sender, MouseButtonEventArgs e)
    {
        if (_isLoadingUi) return;
        byte vcp;
        int val;
        string name;
        if (sender == SldHwContrast)
        {
            vcp = 0x12;
            val = (int)Math.Round(SldHwContrast.Value);
            name = $"Kontrast %{val}";
            if (_hwState != null) _hwState.Contrast = val;
            TxtContrastBadge.Text = $"Kontrast: %{val}";
        }
        else if (sender == SldHwSaturation) { vcp = 0x8A; val = (int)Math.Round(SldHwSaturation.Value); name = $"Renk Doygunluğu %{val}"; }
        else if (sender == SldHwSharpness) { vcp = 0x87; val = (int)Math.Round(SldHwSharpness.Value / 10.0) * 10; name = $"Keskinlik {val}"; }
        else if (sender == SldRgbR) { vcp = 0x16; val = (int)Math.Round(SldRgbR.Value); name = $"Kırmızı (R) {val}"; }
        else if (sender == SldRgbG) { vcp = 0x18; val = (int)Math.Round(SldRgbG.Value); name = $"Yeşil (G) {val}"; }
        else if (sender == SldRgbB) { vcp = 0x1A; val = (int)Math.Round(SldRgbB.Value); name = $"Mavi (B) {val}"; }
        else if (sender == SldHwVolume) { vcp = 0x62; val = (int)Math.Round(SldHwVolume.Value); name = $"Ses %{val}"; }
        else return;

        PushVcpAsync(vcp, val, name, refreshAfter: false);
    }

    private void BtnGamma_Click(object sender, RoutedEventArgs e)
    {
        if (sender is System.Windows.Controls.Button btn && int.TryParse(btn.Tag?.ToString(), out var rawVal))
            PushVcpAsync(0x72, rawVal, $"Gamma {btn.Content}", refreshAfter: true);
    }

    private void BtnColorTemp_Click(object sender, RoutedEventArgs e)
    {
        if (sender is System.Windows.Controls.Button btn && int.TryParse(btn.Tag?.ToString(), out var code))
            PushVcpAsync(0x14, code, $"Renk Sıcaklığı: {btn.Content}", refreshAfter: true);
    }

    private void BtnMuteToggle_Click(object sender, RoutedEventArgs e)
    {
        var currentlyMuted = _hwState?.AudioMute == 1;
        var nextCode = currentlyMuted ? 2 : 1; // MCCS 0x8D: 1=Mute, 2=Unmute
        PushVcpAsync(0x8D, nextCode, nextCode == 1 ? "Monitör sesi kapatıldı" : "Monitör sesi açıldı", refreshAfter: true);
    }

    private void BtnInputSource_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not System.Windows.Controls.Button btn || !int.TryParse(btn.Tag?.ToString(), out var code))
            return;
        if (_hwState?.InputSource == code)
        {
            SetFooter($"Zaten {btn.Content} girişindesin.");
            return;
        }
        if (!ConfirmDialog.Ask(this, "Giriş Kaynağını Değiştir", $"Monitör girişi '{btn.Content}' olarak değiştirilsin mi?\n\nEğer o girişte bağlı bir cihaz yoksa ekran kararabilir (monitör tuşundan geri alabilirsin).", "Değiştir", "Vazgeç"))
            return;
        PushVcpAsync(0x60, code, $"Giriş kaynağı: {btn.Content}", refreshAfter: true);
    }

    private void PushVcpAsync(byte vcp, int value, string label, bool refreshAfter)
    {
        _ddc.PreemptBackgroundReads();
        CancelCtsSafe(Volatile.Read(ref _extReadCts));

        lock (_vcpQueueLock)
        {
            _pendingVcp[vcp] = (value, label, refreshAfter);
        }

        if (_vcpSignal.CurrentCount == 0)
        {
            try { _vcpSignal.Release(); } catch (SemaphoreFullException) { } catch (ObjectDisposedException) { }
        }
    }

    private void BtnResetDefaults_Click(object sender, RoutedEventArgs e)
    {
        if (!ConfirmDialog.Ask(this, "Varsayılanlara Dön", "Tüm parlaklık profilleri ve ayarlar varsayılan değerlere sıfırlanacak (oyun listen korunur). Emin misin?", "Sıfırla", "Vazgeç"))
            return;

        var savedGames = new List<string>(_config.Games);
        var def = new AppConfig { Games = savedGames };
        _config.AutoEnabled = def.AutoEnabled;
        _config.ApplyContrast = def.ApplyContrast;
        _config.SmoothTransition = def.SmoothTransition;
        _config.DetectD3dFullscreen = def.DetectD3dFullscreen;
        _config.UseDwcGameList = def.UseDwcGameList;
        _config.MinimizeToTray = def.MinimizeToTray;
        _config.StartMinimized = def.StartMinimized;
        _config.ShowMiniOverlay = def.ShowMiniOverlay;
        _config.EnableHotkeys = def.EnableHotkeys;
        _config.PreventBlackoutOnMedia = def.PreventBlackoutOnMedia;
        _config.IdleBlackoutMinutes = def.IdleBlackoutMinutes;
        _config.ApplyToAllMonitors = def.ApplyToAllMonitors;
        _config.DayStart = def.DayStart;
        _config.NightStart = def.NightStart;
        _config.DayBrightness = def.DayBrightness;
        _config.DayContrast = def.DayContrast;
        _config.NightBrightness = def.NightBrightness;
        _config.NightContrast = def.NightContrast;
        _config.GameBrightness = def.GameBrightness;
        _config.GameContrast = def.GameContrast;
        _config.PollSeconds = def.PollSeconds;
        _config.HudStep = def.HudStep;
        _config.PreferredModel = def.PreferredModel;
        ConfigService.Save(_config);

        _isLoadingUi = true;
        LoadConfigIntoUi();
        _isLoadingUi = false;
        SetOverlayVisible(_config.ShowMiniOverlay);
        UpdateHotkeys();
        _manualOverride = null;
        _tempOverrideActive = false;
        _tempOverrideBaseMode = null;
        BtnSaveToProfile.Visibility = Visibility.Collapsed;
        _lastAppliedMode = null;
        UpdateModeCardsUi();
        Task.Run(EvaluateTick);
        SetFooter("Varsayılan ayarlar geri yüklendi.");
    }

    // === GLOBAL HOTKEYS ===

    private void UpdateHotkeys()
    {
        UnregisterHotkeys();
        if (!_config.EnableHotkeys) return;
        var handle = new WindowInteropHelper(this).Handle;
        if (handle == IntPtr.Zero) return;

        RegisterHotKey(handle, HkUp, ModControl | ModAlt | ModNoRepeat, (uint)KeyInterop.VirtualKeyFromKey(Key.Up));
        RegisterHotKey(handle, HkDown, ModControl | ModAlt | ModNoRepeat, (uint)KeyInterop.VirtualKeyFromKey(Key.Down));
        RegisterHotKey(handle, HkAuto, ModControl | ModAlt | ModNoRepeat, (uint)KeyInterop.VirtualKeyFromKey(Key.D7));
        RegisterHotKey(handle, HkDay, ModControl | ModAlt | ModNoRepeat, (uint)KeyInterop.VirtualKeyFromKey(Key.D8));
        RegisterHotKey(handle, HkNight, ModControl | ModAlt | ModNoRepeat, (uint)KeyInterop.VirtualKeyFromKey(Key.D9));
        RegisterHotKey(handle, HkGame, ModControl | ModAlt | ModNoRepeat, (uint)KeyInterop.VirtualKeyFromKey(Key.D0));
        RegisterHotKey(handle, HkBlackout, ModControl | ModAlt | ModNoRepeat, (uint)KeyInterop.VirtualKeyFromKey(Key.K));
        _hotkeysRegistered = true;
    }

    private void UnregisterHotkeys()
    {
        if (!_hotkeysRegistered) return;
        var handle = new WindowInteropHelper(this).Handle;
        if (handle != IntPtr.Zero)
        {
            UnregisterHotKey(handle, HkUp);
            UnregisterHotKey(handle, HkDown);
            UnregisterHotKey(handle, HkAuto);
            UnregisterHotKey(handle, HkDay);
            UnregisterHotKey(handle, HkNight);
            UnregisterHotKey(handle, HkGame);
            UnregisterHotKey(handle, HkBlackout);
        }
        _hotkeysRegistered = false;
    }

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == WmHotKey)
        {
            switch (wParam.ToInt32())
            {
                case HkUp: StepBrightness(1); handled = true; break;
                case HkDown: StepBrightness(-1); handled = true; break;
                case HkAuto: SelectMode("auto"); handled = true; break;
                case HkDay: SelectMode("day"); handled = true; break;
                case HkNight: SelectMode("night"); handled = true; break;
                case HkGame: SelectMode("game"); handled = true; break;
                case HkBlackout: ToggleBlackout(); handled = true; break;
            }
        }
        return IntPtr.Zero;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct LASTINPUTINFO
    {
        public uint cbSize;
        public uint dwTime;
    }

    [DllImport("user32.dll")]
    private static extern bool GetLastInputInfo(ref LASTINPUTINFO plii);

    private static ulong GetSystemIdleMs()
    {
        var lii = new LASTINPUTINFO { cbSize = (uint)Marshal.SizeOf<LASTINPUTINFO>() };
        if (!GetLastInputInfo(ref lii)) return 0;
        var tick = unchecked((uint)Environment.TickCount);
        return unchecked(tick - lii.dwTime);
    }

    [DllImport("kernel32.dll")]
    private static extern bool SetProcessWorkingSetSize(IntPtr proc, IntPtr min, IntPtr max);

    private static void TrimSelfWorkingSet()
    {
        try
        {
            using var proc = System.Diagnostics.Process.GetCurrentProcess();
            SetProcessWorkingSetSize(proc.Handle, (IntPtr)(-1), (IntPtr)(-1));
        }
        catch { }
    }

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int attrValue, int attrSize);

    [DllImport("user32.dll")]
    private static extern bool RegisterHotKey(IntPtr hWnd, int id, uint fsModifiers, uint vk);

    [DllImport("user32.dll")]
    private static extern bool UnregisterHotKey(IntPtr hWnd, int id);
}
