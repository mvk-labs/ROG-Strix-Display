using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using RogBrightness.Services;
using Forms = System.Windows.Forms;

using Color = System.Windows.Media.Color;
using ColorConverter = System.Windows.Media.ColorConverter;
using Point = System.Windows.Point;

namespace RogBrightness;

public partial class OverlayWindow : Window
{
    private const double DragThresholdPx = 5.0;
    private const double ShadowMargin = 16.0;
    private const double ScreenEdgePad = 4.0;

    private bool _isCollapsed = true;
    private bool _expandLeft;
    private string _lastThemeId = "";
    private string _lastDotHex = "";
    private bool _pointerDown;
    private bool _isDragging;
    private bool _suppressNextClick;
    private bool _isAdjustingLayout;
    private double _lastActualWidth;
    private Point _dragStartScreen;
    private double _winStartLeft;
    private double _winStartTop;

    public bool IsCollapsed => _isCollapsed;

    public event Action? OpenMainRequested;
    public event Action<string>? SwitchModeRequested;
    public event Action<int>? SetBrightnessRequested;
    public event Action<int>? StepBrightnessRequested;
    public event Action? BlackoutRequested;
    public event Action? HideOverlayRequested;

    public OverlayWindow()
    {
        InitializeComponent();
        Loaded += (_, _) => UpdateDirectionAndClamp();
        OuterPill.LostMouseCapture += (_, _) =>
        {
            if (_pointerDown)
            {
                _pointerDown = false;
                if (_isDragging)
                {
                    _isDragging = false;
                    UpdateDirectionAndClamp();
                }
            }
        };
        ApplyTheme();
        ApplyLayoutState(preserveLogoAnchor: false);
    }

    public void ApplyTheme()
    {
        var t = ThemeService.Current;
        _lastThemeId = t.Id;
        try
        {
            var accent = (Color)ColorConverter.ConvertFromString(t.Accent);
            var rim = new SolidColorBrush(Color.FromArgb(t.IsLight ? (byte)205 : (byte)175, accent.R, accent.G, accent.B));
            rim.Freeze();
            OuterPill.BorderBrush = rim;

            var bubbleRim = new SolidColorBrush(Color.FromArgb(t.IsLight ? (byte)170 : (byte)125, accent.R, accent.G, accent.B));
            bubbleRim.Freeze();
            LogoBubble.BorderBrush = bubbleRim;

            TxtMode.Foreground = ThemeService.BrushOf(t.AccentText);
            PillShadow.Opacity = t.IsLight ? 0.16 : 0.40;
        }
        catch { }
    }

    public void UpdateState(int brightness, string modeLabel, string modeDotHex)
    {
        TxtBrightness.Text = $"%{brightness}";
        TxtMode.Text = modeLabel;
        if (!string.Equals(_lastThemeId, ThemeService.Current.Id, StringComparison.OrdinalIgnoreCase))
            ApplyTheme();
        if (!string.Equals(_lastDotHex, modeDotHex, StringComparison.OrdinalIgnoreCase))
        {
            _lastDotHex = modeDotHex;
            try
            {
                var dotColor = (Color)ColorConverter.ConvertFromString(modeDotHex);
                var dotBrush = new SolidColorBrush(dotColor);
                dotBrush.Freeze();
                DotMode.Fill = dotBrush;
            }
            catch { }
        }
    }

    private void ToggleCollapse()
    {
        if (_isCollapsed)
        {
            _expandLeft = IsLogoOnRightHalfOfMonitor();
        }
        _isCollapsed = !_isCollapsed;
        ApplyLayoutState(preserveLogoAnchor: true);
    }

    private void ApplyLayoutState(bool preserveLogoAnchor)
    {
        if (_isAdjustingLayout) return;
        _isAdjustingLayout = true;
        try
        {
            double anchorEdgeDip = 0;
            bool wasRightAnchored = _expandLeft;
            if (preserveLogoAnchor && ActualWidth > 0)
            {
                anchorEdgeDip = wasRightAnchored
                    ? Left + ActualWidth - ShadowMargin
                    : Left + ShadowMargin;
            }

            if (_expandLeft)
            {
                Grid.SetColumn(ExpandedPanel, 0);
                Grid.SetColumn(LogoBubble, 1);
                ExpandedPanel.Margin = new Thickness(2, 0, 8, 0);
                ActionsLeft.Visibility = Visibility.Visible;
                ActionsRight.Visibility = Visibility.Collapsed;
            }
            else
            {
                Grid.SetColumn(LogoBubble, 0);
                Grid.SetColumn(ExpandedPanel, 1);
                ExpandedPanel.Margin = new Thickness(8, 0, 2, 0);
                ActionsLeft.Visibility = Visibility.Collapsed;
                ActionsRight.Visibility = Visibility.Visible;
            }

            if (_isCollapsed)
            {
                ExpandedPanel.Visibility = Visibility.Collapsed;
                OuterPill.Padding = new Thickness(4);
                OuterPill.CornerRadius = new CornerRadius(6);
                OuterPill.ToolTip = "Tıkla: Göster  •  Tekerlek: Parlaklık  •  Çift tık / Sağ tık: Aç  •  Sürükle: Taşı";
            }
            else
            {
                ExpandedPanel.Visibility = Visibility.Visible;
                OuterPill.Padding = _expandLeft
                    ? new Thickness(6, 5, 5, 5)
                    : new Thickness(5, 5, 6, 5);
                OuterPill.CornerRadius = new CornerRadius(6);
                OuterPill.ToolTip = "Tıkla: Logoya küçült  •  Tekerlek: Parlaklık  •  ↗ / Sağ tık: Aç  •  Sürükle: Taşı";
            }

            UpdateLayout();

            if (preserveLogoAnchor && ActualWidth > 0)
            {
                Left = _expandLeft
                    ? anchorEdgeDip + ShadowMargin - ActualWidth
                    : anchorEdgeDip - ShadowMargin;
            }

            ClampToActiveMonitor();
            _lastActualWidth = ActualWidth;
        }
        finally
        {
            _isAdjustingLayout = false;
        }
    }

    private void UpdateDirectionAndClamp()
    {
        if (!IsLoaded || ActualWidth <= 0) return;
        var shouldExpandLeft = IsLogoOnRightHalfOfMonitor();
        if (shouldExpandLeft != _expandLeft)
        {
            var logoCenterBefore = GetLogoCenterWindowX();
            _expandLeft = shouldExpandLeft;
            ApplyLayoutState(preserveLogoAnchor: false);
            var logoCenterAfter = GetLogoCenterWindowX();
            Left += (logoCenterBefore - logoCenterAfter);
        }
        ClampToActiveMonitor();
        _lastActualWidth = ActualWidth;
    }

    private double GetLogoCenterWindowX()
    {
        if (!IsLoaded || LogoBubble.ActualWidth <= 0) return ActualWidth / 2.0;
        return LogoBubble.TranslatePoint(new Point(LogoBubble.ActualWidth / 2.0, LogoBubble.ActualHeight / 2.0), this).X;
    }

    private bool IsLogoOnRightHalfOfMonitor()
    {
        if (!IsLoaded || PresentationSource.FromVisual(this) == null) return _expandLeft;
        var centerLocal = LogoBubble.ActualWidth > 0
            ? LogoBubble.TranslatePoint(new Point(LogoBubble.ActualWidth / 2.0, LogoBubble.ActualHeight / 2.0), this)
            : new Point(ActualWidth / 2.0, ActualHeight / 2.0);
        var centerPx = PointToScreen(centerLocal);
        var wa = Forms.Screen.FromPoint(new System.Drawing.Point((int)Math.Round(centerPx.X), (int)Math.Round(centerPx.Y))).WorkingArea;
        return centerPx.X > (wa.Left + wa.Width / 2.0);
    }

    private void ClampToActiveMonitor()
    {
        if (!IsLoaded || ActualWidth <= 0 || ActualHeight <= 0) return;
        var src = PresentationSource.FromVisual(this);
        if (src?.CompositionTarget == null) return;

        var centerLocal = LogoBubble.ActualWidth > 0
            ? LogoBubble.TranslatePoint(new Point(LogoBubble.ActualWidth / 2.0, LogoBubble.ActualHeight / 2.0), this)
            : new Point(ActualWidth / 2.0, ActualHeight / 2.0);
        var centerPx = PointToScreen(centerLocal);
        var wa = Forms.Screen.FromPoint(new System.Drawing.Point((int)Math.Round(centerPx.X), (int)Math.Round(centerPx.Y))).WorkingArea;

        var originPx = PointToScreen(new Point(0, 0));
        var scaleX = src.CompositionTarget.TransformFromDevice.M11;
        var scaleY = src.CompositionTarget.TransformFromDevice.M22;

        var minVisLeft = Left + (wa.Left - originPx.X) * scaleX + ScreenEdgePad;
        var maxVisRight = Left + (wa.Right - originPx.X) * scaleX - ScreenEdgePad;
        var minVisTop = Top + (wa.Top - originPx.Y) * scaleY + ScreenEdgePad;
        var maxVisBottom = Top + (wa.Bottom - originPx.Y) * scaleY - ScreenEdgePad;

        var visLeft = Left + ShadowMargin;
        var visRight = Left + ActualWidth - ShadowMargin;
        var visTop = Top + ShadowMargin;
        var visBottom = Top + ActualHeight - ShadowMargin;

        if (visRight > maxVisRight) Left -= (visRight - maxVisRight);
        if (visLeft < minVisLeft) Left += (minVisLeft - visLeft);
        if (visBottom > maxVisBottom) Top -= (visBottom - maxVisBottom);
        if (visTop < minVisTop) Top += (minVisTop - visTop);
    }

    private void OverlayWindow_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (_isAdjustingLayout || _isDragging || !IsLoaded) return;
        if (_expandLeft && _lastActualWidth > 0 && Math.Abs(ActualWidth - _lastActualWidth) > 0.5)
        {
            Left -= (ActualWidth - _lastActualWidth);
        }
        ClampToActiveMonitor();
        _lastActualWidth = ActualWidth;
    }

    private void Window_PreviewMouseWheel(object sender, MouseWheelEventArgs e)
    {
        StepBrightnessRequested?.Invoke(e.Delta > 0 ? 1 : -1);
        e.Handled = true;
    }

    private void Pill_MouseDown(object sender, MouseButtonEventArgs e)
    {
        if (IsInsideActionChip(e.OriginalSource as DependencyObject))
            return;

        if (e.ClickCount == 2)
        {
            _suppressNextClick = true;
            _pointerDown = false;
            _isDragging = false;
            OpenMainRequested?.Invoke();
            e.Handled = true;
            return;
        }

        _pointerDown = true;
        _isDragging = false;
        _dragStartScreen = PointToScreen(e.GetPosition(this));
        _winStartLeft = Left;
        _winStartTop = Top;
        OuterPill.CaptureMouse();
        e.Handled = true;
    }

    private void Pill_MouseMove(object sender, System.Windows.Input.MouseEventArgs e)
    {
        if (!_pointerDown) return;
        var current = PointToScreen(e.GetPosition(this));
        var dx = current.X - _dragStartScreen.X;
        var dy = current.Y - _dragStartScreen.Y;

        if (!_isDragging && (Math.Abs(dx) >= DragThresholdPx || Math.Abs(dy) >= DragThresholdPx))
            _isDragging = true;

        if (_isDragging)
        {
            var src = PresentationSource.FromVisual(this);
            var scaleX = src?.CompositionTarget?.TransformFromDevice.M11 ?? 1.0;
            var scaleY = src?.CompositionTarget?.TransformFromDevice.M22 ?? 1.0;
            Left = _winStartLeft + dx * scaleX;
            Top = _winStartTop + dy * scaleY;
        }
    }

    private void Pill_MouseUp(object sender, MouseButtonEventArgs e)
    {
        if (_suppressNextClick)
        {
            _suppressNextClick = false;
            e.Handled = true;
            return;
        }
        if (!_pointerDown) return;
        _pointerDown = false;
        OuterPill.ReleaseMouseCapture();

        if (_isDragging)
        {
            _isDragging = false;
            UpdateDirectionAndClamp();
        }
        else
        {
            ToggleCollapse();
        }
        e.Handled = true;
    }

    private static bool IsInsideActionChip(DependencyObject? dep)
    {
        while (dep != null)
        {
            if (dep is System.Windows.Controls.Border b && b.Tag is string tag &&
                (tag == "collapse" || tag == "open" || tag == "minus" || tag == "plus" || tag == "blackout"))
            {
                return true;
            }
            dep = dep is Visual or System.Windows.Media.Media3D.Visual3D
                ? VisualTreeHelper.GetParent(dep)
                : LogicalTreeHelper.GetParent(dep);
        }
        return false;
    }

    private void ActionOpenMain_Click(object sender, MouseButtonEventArgs e)
    {
        e.Handled = true;
        OpenMainRequested?.Invoke();
    }

    private void ActionCollapse_Click(object sender, MouseButtonEventArgs e)
    {
        e.Handled = true;
        ToggleCollapse();
    }

    private void ActionMinus_Click(object sender, MouseButtonEventArgs e)
    {
        e.Handled = true;
        StepBrightnessRequested?.Invoke(-1);
    }

    private void ActionPlus_Click(object sender, MouseButtonEventArgs e)
    {
        e.Handled = true;
        StepBrightnessRequested?.Invoke(1);
    }

    private void ActionBlackout_Click(object sender, MouseButtonEventArgs e)
    {
        e.Handled = true;
        BlackoutRequested?.Invoke();
    }

    private void HudContextMenu_Opened(object sender, RoutedEventArgs e)
    {
        if (FindResource("HudContextMenu") is ContextMenu menu)
        {
            foreach (var item in menu.Items)
            {
                if (item is MenuItem mi && mi.Name == "MenuToggleCollapse")
                {
                    mi.Header = _isCollapsed ? "›  Kontrolleri Göster" : "‹  Logoya Küçült";
                    break;
                }
            }
        }
    }

    private void MenuOpenMain_Click(object sender, RoutedEventArgs e) => OpenMainRequested?.Invoke();
    private void MenuAuto_Click(object sender, RoutedEventArgs e) => SwitchModeRequested?.Invoke("auto");
    private void MenuDay_Click(object sender, RoutedEventArgs e) => SwitchModeRequested?.Invoke("day");
    private void MenuNight_Click(object sender, RoutedEventArgs e) => SwitchModeRequested?.Invoke("night");
    private void MenuGame_Click(object sender, RoutedEventArgs e) => SwitchModeRequested?.Invoke("game");
    private void MenuB25_Click(object sender, RoutedEventArgs e) => SetBrightnessRequested?.Invoke(25);
    private void MenuB50_Click(object sender, RoutedEventArgs e) => SetBrightnessRequested?.Invoke(50);
    private void MenuB75_Click(object sender, RoutedEventArgs e) => SetBrightnessRequested?.Invoke(75);
    private void MenuB100_Click(object sender, RoutedEventArgs e) => SetBrightnessRequested?.Invoke(100);
    private void MenuToggleCollapse_Click(object sender, RoutedEventArgs e) => ToggleCollapse();
    private void MenuBlackout_Click(object sender, RoutedEventArgs e) => BlackoutRequested?.Invoke();
    private void MenuHide_Click(object sender, RoutedEventArgs e) => HideOverlayRequested?.Invoke();
}
