using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using AirronExile.Core.Models;
using AirronExile.Services;

namespace AirronExile;

public partial class OverlayWindow : Window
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

    private const int VkEscape = 0x1B;

    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")]
    private static extern IntPtr GetWindowLongPtr(IntPtr hWnd, int nIndex);

    [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW")]
    private static extern IntPtr SetWindowLongPtr(IntPtr hWnd, int nIndex, IntPtr dwNewLong);

    [DllImport("user32.dll")]
    private static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool SetWindowPos(IntPtr hWnd, IntPtr hWndInsertAfter, int x, int y, int cx, int cy, uint uFlags);

    [DllImport("user32.dll")]
    private static extern short GetAsyncKeyState(int vKey);

    private readonly DispatcherTimer _autoHideTimer;
    private readonly DispatcherTimer _escPollTimer;

    private string _tradeUrl = string.Empty;
    private string _buyoutNote = string.Empty;
    private DateTime _shownAtUtc = DateTime.MinValue;
    private int _autoHideSeconds = 8;

    public event Action<string>? BuyoutCopied;

    public OverlayWindow()
    {
        InitializeComponent();

        _autoHideTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(250) };
        _autoHideTimer.Tick += AutoHideTimer_Tick;

        _escPollTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(80) };
        _escPollTimer.Tick += EscPollTimer_Tick;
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

    public void ShowResult(PriceCheckResult result, System.Windows.Point cursorPhysicalPos, int autoHideSeconds = 8)
    {
        _tradeUrl = result.TradeSearchUrl;
        _buyoutNote = result.FastSellBuyoutNote;
        _autoHideSeconds = Math.Clamp(autoHideSeconds, 3, 60);

        TierBadgeText.Text = result.TierLabel;
        SourceText.Text = result.DataSource;
        ActionAdviceText.Text = string.IsNullOrWhiteSpace(result.ActionAdviceBadge)
            ? result.TierLabel
            : result.ActionAdviceBadge;

        ItemTitleText.Text = result.Item.DisplayTitle;

        var metaParts = new List<string> { result.Item.Rarity.ToString() };
        if (!string.IsNullOrWhiteSpace(result.Item.ItemClass)) metaParts.Add(result.Item.ItemClass);
        if (result.Item.ItemLevel.HasValue) metaParts.Add($"iLvl {result.Item.ItemLevel.Value}");
        if (result.Item.WaystoneTier.HasValue) metaParts.Add($"Tier {result.Item.WaystoneTier.Value}");
        if (result.Item.IsCorrupted) metaParts.Add("Corrupted");
        ItemMetaText.Text = string.Join("  |  ", metaParts);

        PriceHeadlineText.Text = result.PriceHeadline;
        FastSellPriceText.Text = string.IsNullOrWhiteSpace(result.FastSellPriceText) ? "Check Trade2" : result.FastSellPriceText;
        PriceSublineText.Text = result.PriceSubline;
        SellAdviceText.Text = result.SellAdvice;

        if (!string.IsNullOrWhiteSpace(_buyoutNote))
        {
            CopyFastPriceButton.Content = $"Copy {_buyoutNote}";
            CopyFastPriceButton.IsEnabled = true;
        }
        else
        {
            CopyFastPriceButton.Content = "No Quick Price";
            CopyFastPriceButton.IsEnabled = false;
        }

        (string bgHex, string fgHex) = result.Tier switch
        {
            SellTier.Jackpot => ("#D94848", "#FFFFFF"),
            SellTier.HighValue => ("#D4A446", "#101318"),
            SellTier.Sellable => ("#2EC4D6", "#0D151A"),
            _ => ("#334155", "#E2E8F0")
        };

        TierBadge.Background = new SolidColorBrush((System.Windows.Media.Color)System.Windows.Media.ColorConverter.ConvertFromString(bgHex));
        TierBadgeText.Foreground = new SolidColorBrush((System.Windows.Media.Color)System.Windows.Media.ColorConverter.ConvertFromString(fgHex));

        if (result.Highlights.Count > 0)
        {
            HighlightsList.ItemsSource = result.Highlights;
            HighlightsPanel.Visibility = Visibility.Visible;
        }
        else
        {
            HighlightsList.ItemsSource = null;
            HighlightsPanel.Visibility = Visibility.Collapsed;
        }

        PositionNearCursor(cursorPhysicalPos);

        // Show strictly WITHOUT activating or stealing focus from Path of Exile 2
        if (!IsVisible)
        {
            Show();
        }

        IntPtr hwnd = new WindowInteropHelper(this).Handle;
        if (hwnd != IntPtr.Zero)
        {
            ShowWindow(hwnd, SwShowNoActivate);
            SetWindowPos(hwnd, HwndTopmost, 0, 0, 0, 0, SwpNoMove | SwpNoSize | SwpNoActivate | SwpShowWindow);
        }

        _shownAtUtc = DateTime.UtcNow;
        _autoHideTimer.Start();
        _escPollTimer.Start();
    }

    public void DismissOverlay()
    {
        _autoHideTimer.Stop();
        _escPollTimer.Stop();
        if (IsVisible)
        {
            Hide();
        }
    }

    private void AutoHideTimer_Tick(object? sender, EventArgs e)
    {
        if (!IsVisible)
        {
            _autoHideTimer.Stop();
            return;
        }

        if (IsMouseOver)
        {
            _shownAtUtc = DateTime.UtcNow;
            return;
        }

        if ((DateTime.UtcNow - _shownAtUtc).TotalSeconds >= _autoHideSeconds)
        {
            DismissOverlay();
        }
    }

    private void EscPollTimer_Tick(object? sender, EventArgs e)
    {
        if (!IsVisible)
        {
            _escPollTimer.Stop();
            return;
        }

        if ((GetAsyncKeyState(VkEscape) & 0x8000) != 0)
        {
            DismissOverlay();
        }
    }

    private void PositionNearCursor(System.Windows.Point cursorPos)
    {
        double dpiX = 1.0, dpiY = 1.0;
        var source = PresentationSource.FromVisual(this);
        if (source?.CompositionTarget != null)
        {
            dpiX = source.CompositionTarget.TransformToDevice.M11;
            dpiY = source.CompositionTarget.TransformToDevice.M22;
        }

        double x = (cursorPos.X / dpiX) + 20;
        double y = (cursorPos.Y / dpiY) + 20;

        double maxX = SystemParameters.WorkArea.Right - Width - 16;
        double maxY = SystemParameters.WorkArea.Bottom - 410;

        Left = Math.Max(SystemParameters.WorkArea.Left + 8, Math.Min(x, maxX));
        Top = Math.Max(SystemParameters.WorkArea.Top + 8, Math.Min(y, maxY));
    }

    private void CopyFastPriceButton_Click(object sender, RoutedEventArgs e)
    {
        if (string.IsNullOrWhiteSpace(_buyoutNote)) return;
        BuyoutCopied?.Invoke(_buyoutNote);
        CopyFastPriceButton.Content = $"Copied: {_buyoutNote}";
        _shownAtUtc = DateTime.UtcNow;
    }

    private void TradeSearchButton_Click(object sender, RoutedEventArgs e)
    {
        if (!string.IsNullOrWhiteSpace(_tradeUrl))
        {
            GameLauncherService.OpenUrl(_tradeUrl);
        }
        DismissOverlay();
    }

    private void CloseButton_Click(object sender, RoutedEventArgs e) => DismissOverlay();
}
