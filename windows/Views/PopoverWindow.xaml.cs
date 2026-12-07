using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using DisplayTinker.Models;
using DisplayTinker.Native;
using DisplayTinker.Services;

namespace DisplayTinker.Views;

public partial class PopoverWindow : Window
{
    private readonly DisplayManager _manager;
    private readonly Action _quitAction;
    private DateTime _lastDeactivatedUtc = DateTime.MinValue;
    private bool _suppressDeactivateHide;

    public PopoverWindow(DisplayManager manager, Action quitAction)
    {
        _manager = manager;
        _quitAction = quitAction;
        InitializeComponent();
        DataContext = _manager;
    }

    public bool WasJustDeactivated => (DateTime.UtcNow - _lastDeactivatedUtc).TotalMilliseconds < 250;

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        IntPtr hwnd = new WindowInteropHelper(this).Handle;
        int exStyle = Win32DisplayApi.GetWindowLong(hwnd, Win32DisplayApi.GWL_EXSTYLE);
        Win32DisplayApi.SetWindowLong(hwnd, Win32DisplayApi.GWL_EXSTYLE, exStyle | Win32DisplayApi.WS_EX_TOOLWINDOW);
    }

    public void ToggleNearTray(bool suppressAutoHide = false)
    {
        if (IsVisible)
        {
            Hide();
            return;
        }

        ShowNearTray(suppressAutoHide);
    }

    public void ShowNearTray(bool suppressAutoHide = false)
    {
        _suppressDeactivateHide = suppressAutoHide;

        // First make sure layout is measured, then show & position accurately on the target monitor.
        if (!IsVisible)
        {
            Opacity = 0;
            Show();
        }

        UpdateLayout();
        PositionNearCursorOrTray();
        Opacity = 1;
        Activate();
        Focus();
    }

    private void PositionNearCursorOrTray()
    {
        System.Drawing.Point cursorPos = System.Windows.Forms.Cursor.Position;
        var screen = System.Windows.Forms.Screen.FromPoint(cursorPos);
        System.Drawing.Rectangle work = screen.WorkingArea;

        DpiScale dpi = VisualTreeHelper.GetDpi(this);
        double scaleX = dpi.DpiScaleX > 0 ? dpi.DpiScaleX : 1.0;
        double scaleY = dpi.DpiScaleY > 0 ? dpi.DpiScaleY : 1.0;

        double workLeft = work.Left / scaleX;
        double workTop = work.Top / scaleY;
        double workRight = work.Right / scaleX;
        double workBottom = work.Bottom / scaleY;
        double cursorDipX = cursorPos.X / scaleX;

        double winWidth = ActualWidth > 0 ? ActualWidth : Width;
        double winHeight = ActualHeight > 0 ? ActualHeight : 360;

        const double edgeGap = 4.0;
        double left;

        // If cursor is near the bottom-right / bottom-center taskbar area, align near cursor; otherwise anchor bottom-right.
        bool cursorInWork = cursorPos.X >= work.Left && cursorPos.X <= work.Right;
        if (cursorInWork && cursorPos.Y >= work.Bottom - 80)
        {
            left = cursorDipX - (winWidth / 2.0);
        }
        else
        {
            left = workRight - winWidth - edgeGap;
        }

        double top = workBottom - winHeight - edgeGap;

        left = Math.Max(workLeft + edgeGap, Math.Min(left, workRight - winWidth - edgeGap));
        top = Math.Max(workTop + edgeGap, Math.Min(top, workBottom - winHeight - edgeGap));

        Left = left;
        Top = top;
    }

    private void Window_Deactivated(object? sender, EventArgs e)
    {
        if (_suppressDeactivateHide)
        {
            return;
        }

        _lastDeactivatedUtc = DateTime.UtcNow;
        Hide();
    }

    private void Window_PreviewKeyDown(object sender, System.Windows.Input.KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            Hide();
            e.Handled = true;
            return;
        }

        if ((Keyboard.Modifiers & ModifierKeys.Control) == ModifierKeys.Control)
        {
            if (e.Key == Key.R)
            {
                _manager.RefreshAll();
                e.Handled = true;
            }
            else if (e.Key == Key.Q)
            {
                _quitAction();
                e.Handled = true;
            }
        }
    }

    private void RefreshButton_Click(object sender, RoutedEventArgs e)
    {
        _manager.RefreshAll();
    }

    private void DismissErrorButton_Click(object sender, RoutedEventArgs e)
    {
        _manager.LastError = null;
    }

    private void LaunchAtLoginCheckBox_Click(object sender, RoutedEventArgs e)
    {
        bool targetState = !_manager.LaunchAtLogin;
        _manager.SetLaunchAtLogin(targetState);
    }

    private void QuitButton_Click(object sender, RoutedEventArgs e)
    {
        _quitAction();
    }

    private void Card_ResolutionSelected(object? sender, (MonitorInfo Monitor, ResolutionKey Resolution) args)
    {
        _manager.SetResolution(args.Monitor, args.Resolution);
    }

    private void Card_RefreshRateSelected(object? sender, (MonitorInfo Monitor, DisplayModeEntry Mode) args)
    {
        _manager.SetRefreshRate(args.Monitor, args.Mode);
    }

    private void Card_BrightnessChanged(object? sender, (MonitorInfo Monitor, double Fraction) args)
    {
        _manager.SetBrightness(args.Monitor, args.Fraction);
    }

    private void Card_RefreshBrightnessRequested(object? sender, MonitorInfo monitor)
    {
        _ = _manager.ReadBrightnessFromMonitorAsync(monitor);
    }
}
