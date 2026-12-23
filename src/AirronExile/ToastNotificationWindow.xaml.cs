using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Threading;

namespace AirronExile;

/// <summary>
/// Quiet corner notice used by the background auto-refresh. It is a non-activating,
/// tool-window style popup, so it never takes focus away from Path of Exile 2.
/// </summary>
public partial class ToastNotificationWindow : Window
{
    private const int GwlExStyle = -20;
    private const int WsExToolWindow = 0x00000080;
    private const int WsExNoActivate = 0x08000000;
    private const int WsExTopmost = 0x00000008;

    private const int WmMouseActivate = 0x0021;
    private const int MaNoActivate = 3;

    private const int SwShowNoActivate = 4;
    private static readonly IntPtr HwndTopmost = new(-1);
    private const uint SwpNoSize = 0x0001;
    private const uint SwpNoMove = 0x0002;
    private const uint SwpNoActivate = 0x0010;
    private const uint SwpShowWindow = 0x0040;

    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")]
    private static extern IntPtr GetWindowLongPtr(IntPtr hWnd, int nIndex);

    [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW")]
    private static extern IntPtr SetWindowLongPtr(IntPtr hWnd, int nIndex, IntPtr dwNewLong);

    [DllImport("user32.dll")]
    private static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool SetWindowPos(IntPtr hWnd, IntPtr hWndInsertAfter, int x, int y, int cx, int cy, uint uFlags);

    private readonly DispatcherTimer _autoCloseTimer;

    public ToastNotificationWindow()
    {
        InitializeComponent();
        _autoCloseTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(7) };
        _autoCloseTimer.Tick += (_, _) => Dismiss();
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        IntPtr hwnd = new WindowInteropHelper(this).Handle;
        IntPtr exStyle = GetWindowLongPtr(hwnd, GwlExStyle);
        IntPtr newStyle = new(exStyle.ToInt64() | WsExNoActivate | WsExToolWindow | WsExTopmost);
        SetWindowLongPtr(hwnd, GwlExStyle, newStyle);

        var source = HwndSource.FromHwnd(hwnd);
        source?.AddHook(WndProc);
    }

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == WmMouseActivate)
        {
            handled = true;
            return new IntPtr(MaNoActivate);
        }
        return IntPtr.Zero;
    }

    public void ShowToast(string header, string body, IEnumerable<string> lines, int autoCloseSeconds = 7)
    {
        ToastHeaderText.Text = header;
        ToastBodyText.Text = body;
        ToastBodyText.Visibility = string.IsNullOrWhiteSpace(body) ? Visibility.Collapsed : Visibility.Visible;
        ToastLinesList.ItemsSource = lines.ToList();

        _autoCloseTimer.Stop();
        _autoCloseTimer.Interval = TimeSpan.FromSeconds(Math.Max(2, autoCloseSeconds));

        if (!IsVisible) Show();
        UpdateLayout();
        PositionBottomRight();

        IntPtr hwnd = new WindowInteropHelper(this).Handle;
        if (hwnd != IntPtr.Zero)
        {
            ShowWindow(hwnd, SwShowNoActivate);
            SetWindowPos(hwnd, HwndTopmost, 0, 0, 0, 0, SwpNoMove | SwpNoSize | SwpNoActivate | SwpShowWindow);
        }

        _autoCloseTimer.Start();
    }

    private void PositionBottomRight()
    {
        // WorkArea is in device-independent units and excludes the taskbar.
        Rect area = SystemParameters.WorkArea;
        double w = ActualWidth > 0 ? ActualWidth : Width;
        double h = ActualHeight > 0 ? ActualHeight : 120;
        if (double.IsNaN(w) || w <= 0) w = 340;
        Left = area.Right - w - 8;
        Top = area.Bottom - h - 8;
    }

    public void Dismiss()
    {
        _autoCloseTimer.Stop();
        if (IsVisible) Hide();
    }

    private void Toast_MouseLeftButtonUp(object sender, MouseButtonEventArgs e) => Dismiss();
}
