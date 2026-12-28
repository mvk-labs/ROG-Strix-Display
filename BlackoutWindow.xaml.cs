using System;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using Forms = System.Windows.Forms;

namespace RogBrightness;

/// <summary>
/// Sadece seçili monitörü (ör. ASUS XG27ACMES) tam siyah perdeyle kapatır.
/// Laptop ekranı açık kalır, arka plan işleri kesilmez. Tık veya tuşla anında uyanır.
/// </summary>
public partial class BlackoutWindow : Window
{
    private static readonly IntPtr HwndTopmost = new(-1);
    private const uint SwpShowWindow = 0x0040;
    private const uint SwpNoOwnerZOrder = 0x0200;

    private long _shownTick;
    private bool _wakeFired;

    public event Action? WakeRequested;

    public BlackoutWindow()
    {
        InitializeComponent();
    }

    public void ShowOnMonitor(string? deviceName)
    {
        _wakeFired = false;
        _shownTick = Environment.TickCount64;

        var screen = FindScreen(deviceName);
        var bounds = screen.Bounds;

        // İlk açılış için yaklaşık DIP değeri; asıl piksel yerleşimi SetWindowPos ile yapılır (mixed-DPI tam oturur).
        WindowStartupLocation = WindowStartupLocation.Manual;
        Left = bounds.Left;
        Top = bounds.Top;
        Width = 320;
        Height = 200;

        Show();
        Activate();
        Focus();

        var hwnd = new WindowInteropHelper(this).Handle;
        if (hwnd != IntPtr.Zero)
        {
            SetWindowPos(hwnd, HwndTopmost, bounds.Left, bounds.Top, bounds.Width, bounds.Height, SwpShowWindow | SwpNoOwnerZOrder);
        }
    }

    public static Forms.Screen FindScreen(string? deviceName)
    {
        if (!string.IsNullOrWhiteSpace(deviceName))
        {
            foreach (var s in Forms.Screen.AllScreens)
            {
                if (string.Equals(s.DeviceName, deviceName, StringComparison.OrdinalIgnoreCase))
                    return s;
            }
        }
        return Forms.Screen.PrimaryScreen ?? Forms.Screen.AllScreens[0];
    }

    private void TriggerWake()
    {
        if (_wakeFired) return;
        if (Environment.TickCount64 - _shownTick < 450) return;
        _wakeFired = true;
        WakeRequested?.Invoke();
    }

    private void Window_WakeInput(object sender, MouseButtonEventArgs e)
    {
        e.Handled = true;
        TriggerWake();
    }

    private void Window_WakeKey(object sender, System.Windows.Input.KeyEventArgs e)
    {
        e.Handled = true;
        TriggerWake();
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool SetWindowPos(IntPtr hWnd, IntPtr hWndInsertAfter, int X, int Y, int cx, int cy, uint uFlags);
}
