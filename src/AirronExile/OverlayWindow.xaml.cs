using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using AirronExile.Core.Models;
using AirronExile.Services;

namespace AirronExile;

public partial class OverlayWindow : Window
{
    private string _tradeUrl = string.Empty;

    public OverlayWindow()
    {
        InitializeComponent();
    }

    public void ShowResult(PriceCheckResult result, System.Windows.Point cursorPhysicalPos)
    {
        _tradeUrl = result.TradeSearchUrl;

        TierBadgeText.Text = result.TierLabel;
        SourceText.Text = result.DataSource;
        ItemTitleText.Text = result.Item.DisplayTitle;

        var metaParts = new List<string> { result.Item.Rarity.ToString() };
        if (!string.IsNullOrWhiteSpace(result.Item.ItemClass)) metaParts.Add(result.Item.ItemClass);
        if (result.Item.ItemLevel.HasValue) metaParts.Add($"iLvl {result.Item.ItemLevel.Value}");
        if (result.Item.WaystoneTier.HasValue) metaParts.Add($"Tier {result.Item.WaystoneTier.Value}");
        if (result.Item.IsCorrupted) metaParts.Add("Corrupted");
        ItemMetaText.Text = string.Join("  |  ", metaParts);

        PriceHeadlineText.Text = result.PriceHeadline;
        PriceSublineText.Text = result.PriceSubline;
        SellAdviceText.Text = result.SellAdvice;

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
        Show();
        Activate();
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

        double x = (cursorPos.X / dpiX) + 18;
        double y = (cursorPos.Y / dpiY) + 18;

        double maxX = SystemParameters.WorkArea.Right - Width - 16;
        double maxY = SystemParameters.WorkArea.Bottom - 360;

        Left = Math.Max(SystemParameters.WorkArea.Left + 8, Math.Min(x, maxX));
        Top = Math.Max(SystemParameters.WorkArea.Top + 8, Math.Min(y, maxY));
    }

    private void TradeSearchButton_Click(object sender, RoutedEventArgs e)
    {
        if (!string.IsNullOrWhiteSpace(_tradeUrl))
        {
            GameLauncherService.OpenUrl(_tradeUrl);
        }
        Hide();
    }

    private void CloseButton_Click(object sender, RoutedEventArgs e) => Hide();

    private void Window_KeyDown(object sender, System.Windows.Input.KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            Hide();
        }
    }

    private void Window_Deactivated(object sender, EventArgs e)
    {
        if (IsVisible)
        {
            Hide();
        }
    }
}
