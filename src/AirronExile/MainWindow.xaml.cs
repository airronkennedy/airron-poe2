using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using AirronExile.Core.Models;
using AirronExile.Core.Services;
using AirronExile.Services;

namespace AirronExile;

public partial class MainWindow : Window
{
    private readonly PoeNinjaEconomyClient _economyClient = new();
    private readonly AddonSyncService _addonSync = new();
    private readonly GlobalHotkeyService _hotkeyService = new();
    private readonly OverlayWindow _overlayWindow = new();
    private readonly Trade2LiveSearchService _trade2 = new();
    private readonly LegendBarWindow _legendBarWindow = new();

    private AppSettings _settings = new();
    private EconomySnapshot _economy = PoeNinjaEconomyClient.CreateFallbackSnapshot("Conquerors of Wraeclast");
    private List<LeagueInfo> _leagues = PoeNinjaEconomyClient.GetDefaultLeagues();
    private readonly ObservableCollection<CustomAddonRecord> _customAddons = new();
    private readonly ObservableCollection<SessionLootEntry> _sessionLog = new();

    private System.Windows.Forms.NotifyIcon? _trayIcon;
    private bool _isRealExit;
    private bool _suppressLeagueChange;
    private string _updateDownloadUrl = string.Empty;
    private string _updateExeUrl = string.Empty;
    private string _updateLatestTag = string.Empty;
    private bool _selfUpdateRunning;

    // Background economy auto-refresh
    private readonly ToastNotificationWindow _toastWindow = new();
    private readonly SemaphoreSlim _economyRefreshGate = new(1, 1);
    private DispatcherTimer? _autoRefreshTimer;
    private DateTimeOffset? _lastRefreshAt;
    private DateTimeOffset? _nextRefreshAt;
    private bool _suppressAutoRefreshUi = true;
    private bool _isShuttingDown;

    public MainWindow()
    {
        InitializeComponent();
        CustomAddonsListBox.ItemsSource = _customAddons;
        SessionLogDataGrid.ItemsSource = _sessionLog;
        _overlayWindow.BuyoutCopied += OverlayWindow_BuyoutCopied;
        _overlayWindow.Trade2Checker = CheckTrade2Async;
    }

    private async void Window_Loaded(object sender, RoutedEventArgs e)
    {
        string ver = SelfUpdateService.GetCurrentVersion();
        VersionBadgeText.Text = $"v{ver}";

        _settings = GameLauncherService.LoadSettings();
        PrepareUpdateGuard(ver);
        ApplySettingsToUi();

        SetupTrayIcon();

        _hotkeyService.Attach(this);
        _hotkeyService.ItemCaptured += HotkeyService_ItemCaptured;
        _hotkeyService.LegendBarToggleRequested += () => Dispatcher.Invoke(ToggleLegendBar);
        _hotkeyService.StatusMessage += msg => Dispatcher.Invoke(() => SetStatus(msg));
        ApplyHotkeyRegistration();
        ApplyLegendBarVisibility(_settings.ShowLegendBar);

        var cached = GameLauncherService.LoadCachedEconomy();
        if (cached != null && cached.Items.Count > 0)
        {
            _economy = cached;
            RefreshEconomyViews();
        }

        await Task.WhenAll(
            LoadLeaguesAndEconomyAsync(),
            CheckForAppUpdateAsync(ver),
            SyncManifestAsync()
        );

        // Startup already fetched prices; schedule the first background tick one interval from now.
        StartAutoRefreshScheduler();
    }

    private void StartAutoRefreshScheduler()
    {
        _settings.AutoRefreshIntervalMinutes = EconomyRefreshEvaluator.ClampIntervalMinutes(_settings.AutoRefreshIntervalMinutes);
        var now = DateTimeOffset.Now;
        _lastRefreshAt ??= now;
        _nextRefreshAt = EconomyRefreshEvaluator.NextRefreshDue(now, _settings.AutoRefreshIntervalMinutes);

        _autoRefreshTimer ??= new DispatcherTimer { Interval = TimeSpan.FromSeconds(30) };
        _autoRefreshTimer.Tick -= AutoRefreshTimer_Tick;
        _autoRefreshTimer.Tick += AutoRefreshTimer_Tick;
        _autoRefreshTimer.Start();
        UpdateAutoRefreshStatusText();
    }

    private async void AutoRefreshTimer_Tick(object? sender, EventArgs e)
    {
        try
        {
            if (_isShuttingDown) return;
            if (!_settings.AutoRefreshPricesEnabled)
            {
                UpdateAutoRefreshStatusText();
                return;
            }

            var now = DateTimeOffset.Now;
            if (_nextRefreshAt.HasValue && now < _nextRefreshAt.Value)
            {
                UpdateAutoRefreshStatusText();
                return;
            }

            await RunBackgroundRefreshAsync();
        }
        catch (Exception ex)
        {
            SetStatus($"Background refresh warning: {ex.Message}");
        }
    }

    private async Task RunBackgroundRefreshAsync()
    {
        // Skip this tick if a manual sync or another refresh is still running.
        if (!await _economyRefreshGate.WaitAsync(0))
        {
            return;
        }

        try
        {
            string league = _settings.SelectedLeague;
            EconomySnapshot previous = _economy;
            EconomySnapshot fetched;
            try
            {
                using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(90));
                fetched = await _economyClient.FetchEconomyAsync(league, cts.Token);
            }
            catch (Exception ex)
            {
                ScheduleNextAutoRefresh();
                SetStatus($"Background price refresh failed ({ex.Message}). Keeping current prices; will retry next interval.");
                return;
            }

            if (_isShuttingDown) return;

            // The client returns a built-in fallback snapshot when the network is down or rate limited.
            if (fetched is null || fetched.IsFallback || fetched.Items.Count == 0)
            {
                ScheduleNextAutoRefresh();
                SetStatus("Background price refresh could not reach live prices. Keeping current prices; will retry next interval.");
                return;
            }

            // League changed while fetching: drop this result.
            if (!string.Equals(league, _settings.SelectedLeague, StringComparison.OrdinalIgnoreCase))
            {
                ScheduleNextAutoRefresh();
                return;
            }

            _economy = fetched;
            GameLauncherService.SaveCachedEconomy(_economy);
            RefreshEconomyViews();
            _lastRefreshAt = DateTimeOffset.Now;
            ScheduleNextAutoRefresh();

            var spikes = EconomyRefreshEvaluator.DetectPriceMoves(previous, fetched);
            bool filterChanged = TryAutoRebuildFilter();

            SetStatus($"Background refresh: {_economy.Items.Count} PoE2 items | 1 Div = {_economy.DivineToExaltedRate:0.#} Ex." +
                      (filterChanged ? " Loot filter updated; press Reload in PoE2." : string.Empty));

            var spikeLines = spikes.Select(m => m.Format()).ToList();
            if (filterChanged)
            {
                var lines = _settings.ShowSpikeAlerts ? spikeLines.Take(2).ToList() : new List<string>();
                _toastWindow.ShowToast("Filter updated", "Press Reload in PoE2 (Options > Game > Item Filter)", lines);
            }
            else if (_settings.ShowSpikeAlerts && spikeLines.Count > 0)
            {
                _toastWindow.ShowToast("Price spike detected", string.Empty, spikeLines.Take(3).ToList());
            }
        }
        finally
        {
            _economyRefreshGate.Release();
        }
    }

    /// <summary>
    /// Rebuilds AirronExile_HighValue.filter with the current prices if it is already installed.
    /// Writes only when the rules changed (ignoring the generated timestamp). Never creates the
    /// file if it does not exist and never creates a missing folder.
    /// </summary>
    private bool TryAutoRebuildFilter()
    {
        try
        {
            if (!_settings.AutoRebuildFilterOnRefresh) return false;
            string dir = _settings.Poe2FilterDirectory;
            if (string.IsNullOrWhiteSpace(dir) || !Directory.Exists(dir)) return false;

            string dest = Path.Combine(dir, LootFilterGenerator.DefaultFilterFileName);
            if (!File.Exists(dest)) return false;

            string existing = File.ReadAllText(dest);
            var result = LootFilterGenerator.Generate(_economy, _settings.Strictness, _settings.Thresholds);
            if (!EconomyRefreshEvaluator.FilterContentChanged(existing, result.FilterContent)) return false;

            if (!EconomyRefreshEvaluator.TryWriteFileAtomic(dest, result.FilterContent, out string error))
            {
                SetStatus($"Could not update loot filter: {error}");
                return false;
            }

            FilterStatusHintText.Text = "Loot filter updated from background price refresh. In PoE2: Options -> Game -> Item Filter -> select AirronExile_HighValue and click Reload.";
            return true;
        }
        catch (Exception ex)
        {
            SetStatus($"Could not update loot filter: {ex.Message}");
            return false;
        }
    }

    private void ScheduleNextAutoRefresh()
    {
        _nextRefreshAt = EconomyRefreshEvaluator.NextRefreshDue(DateTimeOffset.Now, _settings.AutoRefreshIntervalMinutes);
        UpdateAutoRefreshStatusText();
    }

    private void UpdateAutoRefreshStatusText()
    {
        if (AutoRefreshStatusText is null) return;
        string last = _lastRefreshAt.HasValue ? _lastRefreshAt.Value.LocalDateTime.ToString("h:mm tt", CultureInfo.InvariantCulture) : "not yet";
        string next;
        if (!_settings.AutoRefreshPricesEnabled) next = "off";
        else if (_nextRefreshAt.HasValue) next = _nextRefreshAt.Value.LocalDateTime.ToString("h:mm tt", CultureInfo.InvariantCulture);
        else next = "pending";
        AutoRefreshStatusText.Text = $"Last refresh: {last}  |  Next refresh: {next}  |  Every {EconomyRefreshEvaluator.FormatIntervalLabel(_settings.AutoRefreshIntervalMinutes)}";
    }

    private void ApplyAutoRefreshSettingsToUi()
    {
        _suppressAutoRefreshUi = true;
        try
        {
            _settings.AutoRefreshIntervalMinutes = EconomyRefreshEvaluator.ClampIntervalMinutes(_settings.AutoRefreshIntervalMinutes);
            AutoRefreshPricesCheckBox.IsChecked = _settings.AutoRefreshPricesEnabled;
            AutoRebuildFilterCheckBox.IsChecked = _settings.AutoRebuildFilterOnRefresh;
            ShowSpikeAlertsCheckBox.IsChecked = _settings.ShowSpikeAlerts;
            foreach (ComboBoxItem item in AutoRefreshIntervalComboBox.Items)
            {
                if (int.TryParse(item.Tag?.ToString(), out int tag) && tag == _settings.AutoRefreshIntervalMinutes)
                {
                    AutoRefreshIntervalComboBox.SelectedItem = item;
                    break;
                }
            }
        }
        finally
        {
            _suppressAutoRefreshUi = false;
        }
    }

    private void AutoRefreshSettingChanged_Click(object sender, RoutedEventArgs e)
    {
        if (_suppressAutoRefreshUi) return;
        _settings.AutoRefreshPricesEnabled = AutoRefreshPricesCheckBox.IsChecked == true;
        _settings.AutoRebuildFilterOnRefresh = AutoRebuildFilterCheckBox.IsChecked == true;
        _settings.ShowSpikeAlerts = ShowSpikeAlertsCheckBox.IsChecked == true;
        GameLauncherService.SaveSettings(_settings);
        UpdateAutoRefreshStatusText();
    }

    private void AutoRefreshIntervalComboBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_suppressAutoRefreshUi) return;
        if (AutoRefreshIntervalComboBox.SelectedItem is ComboBoxItem item &&
            int.TryParse(item.Tag?.ToString(), out int minutes))
        {
            _settings.AutoRefreshIntervalMinutes = EconomyRefreshEvaluator.ClampIntervalMinutes(minutes);
            GameLauncherService.SaveSettings(_settings);
            _nextRefreshAt = EconomyRefreshEvaluator.NextRefreshDue(_lastRefreshAt ?? DateTimeOffset.Now, _settings.AutoRefreshIntervalMinutes);
            if (_nextRefreshAt < DateTimeOffset.Now)
            {
                _nextRefreshAt = DateTimeOffset.Now.AddSeconds(30);
            }
            UpdateAutoRefreshStatusText();
        }
    }

    private void ApplySettingsToUi()
    {
        FilterFolderTextBox.Text = _settings.Poe2FilterDirectory;
        StrictnessComboBox.SelectedIndex = (int)_settings.Strictness;
        JackpotDivTextBox.Text = _settings.Thresholds.JackpotInDivines.ToString(CultureInfo.InvariantCulture);
        HighValueExTextBox.Text = _settings.Thresholds.HighValueExalted.ToString(CultureInfo.InvariantCulture);
        ValuableExTextBox.Text = _settings.Thresholds.ValuableExalted.ToString(CultureInfo.InvariantCulture);
        WorthSellingExTextBox.Text = _settings.Thresholds.WorthSellingExalted.ToString(CultureInfo.InvariantCulture);

        OverlayEnabledCheckBox.IsChecked = _settings.OverlayEnabled;
        AutoClipboardCheckBox.IsChecked = _settings.AutoClipboardWatch;
        ShowLegendBarCheckBox.IsChecked = _settings.ShowLegendBar;
        AutoTrade2CheckBox.IsChecked = _settings.AutoTrade2Check;
        _overlayWindow.AutoTrade2Enabled = _settings.AutoTrade2Check;
        AutoUpdateCheckBox.IsChecked = _settings.AutoUpdateOnStartup;
        MinimizeToTrayCheckBox.IsChecked = _settings.MinimizeToTray;
        SelectComboBoxByText(HotkeyModifierComboBox, _settings.HotkeyModifiers);
        SelectComboBoxByText(HotkeyKeyComboBox, _settings.HotkeyKey);
        SelectAutoHideComboBox(_settings.OverlayAutoHideSeconds);
        ApplyAutoRefreshSettingsToUi();

        AddonFilterCheckBox.IsChecked = _settings.EnabledAddons.GetValueOrDefault("airronexile-highvalue-filter", true);
        AddonOverlayCheckBox.IsChecked = _settings.EnabledAddons.GetValueOrDefault("airronexile-price-overlay", true);
        AddonNeverSinkCheckBox.IsChecked = _settings.EnabledAddons.GetValueOrDefault("neversink-poe2-filter", false);

        _customAddons.Clear();
        foreach (var item in _settings.CustomAddons)
        {
            _customAddons.Add(item);
        }
    }

    private void SetupTrayIcon()
    {
        _trayIcon = new System.Windows.Forms.NotifyIcon
        {
            Icon = SystemIcons.Shield,
            Text = "AirronExile - PoE2 Manager & Price Overlay",
            Visible = true
        };

        var menu = new System.Windows.Forms.ContextMenuStrip();
        menu.Items.Add("Open AirronExile", null, (_, _) => Dispatcher.Invoke(RestoreFromTray));
        menu.Items.Add("Toggle In-Game Color Bar (F8)", null, (_, _) => Dispatcher.Invoke(ToggleLegendBar));
        menu.Items.Add("Refresh Live Prices", null, (_, _) => Dispatcher.Invoke(async () => await RefreshEconomyAsync()));
        menu.Items.Add(new System.Windows.Forms.ToolStripSeparator());
        menu.Items.Add("Exit AirronExile", null, (_, _) => Dispatcher.Invoke(ExitApplication));

        _trayIcon.ContextMenuStrip = menu;
        _trayIcon.DoubleClick += (_, _) => Dispatcher.Invoke(RestoreFromTray);
    }

    private void RestoreFromTray()
    {
        Show();
        WindowState = WindowState.Normal;
        Activate();
    }

    private void ExitApplication()
    {
        _isRealExit = true;
        StopAutoRefresh();
        _hotkeyService.Dispose();
        _overlayWindow.Close();
        _legendBarWindow.Close();
        _toastWindow.Close();
        if (_trayIcon != null)
        {
            _trayIcon.Visible = false;
            _trayIcon.Dispose();
        }
        Close();
    }

    private void StopAutoRefresh()
    {
        _isShuttingDown = true;
        if (_autoRefreshTimer != null)
        {
            _autoRefreshTimer.Stop();
            _autoRefreshTimer.Tick -= AutoRefreshTimer_Tick;
        }
        _toastWindow.Dismiss();
    }

    private void Window_Closing(object? sender, System.ComponentModel.CancelEventArgs e)
    {
        SaveSettingsFromUi();
        if (!_isRealExit && _settings.MinimizeToTray && _settings.OverlayEnabled)
        {
            e.Cancel = true;
            Hide();
            _trayIcon?.ShowBalloonTip(
                2000,
                "AirronExile Running in Tray",
                "Price overlay is active. Hover any PoE2 item and press Ctrl+C (or F8 for the Color Bar).",
                System.Windows.Forms.ToolTipIcon.Info);
            return;
        }

        StopAutoRefresh();
        _hotkeyService.Dispose();
        _overlayWindow.Close();
        _legendBarWindow.Close();
        _toastWindow.Close();
        if (_trayIcon != null)
        {
            _trayIcon.Visible = false;
            _trayIcon.Dispose();
        }
    }

    private void ToggleLegendBar()
    {
        ApplyLegendBarVisibility(!_settings.ShowLegendBar);
        SaveSettingsFromUi();
    }

    private void ApplyLegendBarVisibility(bool show)
    {
        _settings.ShowLegendBar = show;
        ShowLegendBarCheckBox.IsChecked = show;
        ToggleLegendBarButton.Content = show ? "In-Game Color Bar (F8): ON" : "In-Game Color Bar (F8): OFF";

        if (show)
        {
            _legendBarWindow.ShowNoActivate();
            SetStatus("Mini Color-to-Price Bar shown (drag to any corner, press F8 to toggle).");
        }
        else if (_legendBarWindow.IsVisible)
        {
            _legendBarWindow.Hide();
            SetStatus("Mini Color-to-Price Bar hidden (press F8 anytime to show).");
        }
    }

    private async Task LoadLeaguesAndEconomyAsync()
    {
        SetStatus("Fetching active Path of Exile 2 leagues...");
        _leagues = await _economyClient.FetchLeaguesAsync();

        _suppressLeagueChange = true;
        LeagueComboBox.ItemsSource = _leagues;
        var match = _leagues.FirstOrDefault(l =>
            string.Equals(l.Name, _settings.SelectedLeague, StringComparison.OrdinalIgnoreCase))
            ?? _leagues.FirstOrDefault(l => l.Indexed)
            ?? _leagues.First();
        LeagueComboBox.SelectedItem = match;
        _settings.SelectedLeague = match.Name;
        _suppressLeagueChange = false;

        await RefreshEconomyAsync();
    }

    private async Task RefreshEconomyAsync()
    {
        RefreshPricesButton.IsEnabled = false;
        SetStatus($"Syncing live PoE2 economy (poe.ninja + poe2scout uniques) for {_settings.SelectedLeague}...");
        await _economyRefreshGate.WaitAsync();
        try
        {
            _economy = await _economyClient.FetchEconomyAsync(_settings.SelectedLeague);
            GameLauncherService.SaveCachedEconomy(_economy);
            RefreshEconomyViews();
            _lastRefreshAt = DateTimeOffset.Now;
            if (_autoRefreshTimer != null) ScheduleNextAutoRefresh();
            SetStatus($"Synced {_economy.Items.Count} PoE2 items ({_economy.LiveUniqueCount} live uniques) | 1 Div = {_economy.DivineToExaltedRate:0.#} Ex.");
        }
        catch (Exception ex)
        {
            SetStatus($"Economy sync warning: {ex.Message}");
        }
        finally
        {
            _economyRefreshGate.Release();
            RefreshPricesButton.IsEnabled = true;
        }
    }

    private void RefreshEconomyViews()
    {
        RefreshEconomyGrid();
        RefreshWatchlistGrid();
        UpdateCurrencyConverter();
        UpdateTierBreakdownPreview();
    }

    private void UpdateTierBreakdownPreview()
    {
        var preview = LootFilterGenerator.Generate(_economy, _settings.Strictness, _settings.Thresholds);
        TierBreakdownSummaryText.Text =
            $"5+ Div: {preview.Tier1Count}  |  1-5 Div: {preview.Tier2Count}  |  50+ Ex: {preview.Tier3Count}  |  20-50 Ex: {preview.Tier4Count}  |  5-20 Ex: {preview.Tier5Count}  |  1-5 Ex: {preview.Tier6Count}  |  Unique Bases: {preview.UniqueBasesTieredCount}";
    }

    private void RefreshEconomyGrid()
    {
        string query = EconomySearchTextBox.Text?.Trim() ?? string.Empty;
        var filtered = string.IsNullOrWhiteSpace(query)
            ? _economy.Items.Take(300).ToList()
            : _economy.Items.Where(i =>
                i.Name.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                i.BaseType.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                i.Category.Contains(query, StringComparison.OrdinalIgnoreCase)).Take(300).ToList();

        EconomyDataGrid.ItemsSource = filtered;
        EconomyRateSummaryText.Text =
            $"{_economy.Source}  |  League: {_economy.League}  |  1 Divine = {_economy.DivineToExaltedRate:0.#} Exalted  |  {_economy.Items.Count} total items";
    }

    private void RefreshWatchlistGrid()
    {
        string query = WatchlistSearchTextBox.Text?.Trim() ?? string.Empty;
        var items = _economy.Items.Where(i => i.ExaltedValue >= 5.0);
        if (!string.IsNullOrWhiteSpace(query))
        {
            items = items.Where(i =>
                i.Name.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                i.BaseType.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                i.Category.Contains(query, StringComparison.OrdinalIgnoreCase));
        }

        WatchlistDataGrid.ItemsSource = items.Take(250).ToList();
    }

    private void UpdateCurrencyConverter()
    {
        if (ConverterAmountTextBox is null || ConverterCurrencyComboBox is null || ConverterResultText is null) return;

        if (!double.TryParse(ConverterAmountTextBox.Text, NumberStyles.Float, CultureInfo.InvariantCulture, out double amt) || amt < 0)
        {
            ConverterResultText.Text = "Enter a valid number to convert at live league rates.";
            return;
        }

        string currency = (ConverterCurrencyComboBox.SelectedItem as ComboBoxItem)?.Content?.ToString() ?? "Divine Orb";
        var (div, ex, chaos, fastNote) = PriceEvaluator.ConvertCurrency(
            amt,
            currency,
            _economy.DivineToExaltedRate,
            _economy.DivineToChaosRate);

        ConverterResultText.Text =
            $"{div:0.##} Divine  =  {ex:0.#} Exalted  =  {chaos:0.#} Chaos   |   Fast Sell: {fastNote}";
    }

    private string _updateBlockedReason = string.Empty;

    /// <summary>
    /// Cleans updater leftovers and checks whether the previous run was relaunched by the updater
    /// (--updated-to tag). If this build is still older than that tag, the replacement did not take,
    /// so automatic updates to that tag are blocked instead of retrying forever.
    /// </summary>
    private void PrepareUpdateGuard(string currentVersion)
    {
        try
        {
            SelfUpdateService.CleanupLeftovers();
            var guard = SelfUpdateService.CreateLoopGuard();
            guard.ClearCompleted(currentVersion);

            string? updatedTo = SelfUpdateService.GetUpdatedToArgument(Environment.GetCommandLineArgs());
            if (!string.IsNullOrWhiteSpace(updatedTo) && AppVersion.IsNewer(updatedTo, currentVersion))
            {
                guard.MarkFailed(currentVersion, updatedTo);
                _updateBlockedReason =
                    $"The update to {AppVersion.NormalizeTag(updatedTo)} did not finish (this is still v{currentVersion}). ";
            }
        }
        catch
        {
            // Never let update bookkeeping stop the app from opening.
        }
    }

    private async Task CheckForAppUpdateAsync(string currentVersion)
    {
        var (available, latestTag, url, exeUrl) = await _addonSync.CheckAppUpdateAsync(currentVersion);
        if (!available)
        {
            if (!string.IsNullOrEmpty(_updateBlockedReason))
            {
                SetStatus(_updateBlockedReason.Trim());
            }
            return;
        }

        _updateDownloadUrl = url;
        _updateExeUrl = exeUrl;
        _updateLatestTag = latestTag;

        bool blocked = false;
        try
        {
            blocked = !SelfUpdateService.CreateLoopGuard().CanAutoUpdate(currentVersion, latestTag, out _);
        }
        catch { }

        if (blocked)
        {
            ShowUpdateBlocked(latestTag);
            return;
        }

        if (_settings.AutoUpdateOnStartup && SelfUpdateService.CanSelfUpdate() && !string.IsNullOrWhiteSpace(exeUrl))
        {
            UpdateBannerText.Text = $"Updating AirronExile to {latestTag}... downloading...";
            UpdateBanner.Visibility = Visibility.Visible;
            bool restarted = await ApplySelfUpdateAsync(currentVersion, automatic: true);
            if (restarted) return;
        }

        UpdateBannerText.Text = $"AirronExile {latestTag} is available. Click Update Now to install it automatically.";
        UpdateBanner.Visibility = Visibility.Visible;
    }

    private void ShowUpdateBlocked(string latestTag)
    {
        string reason = string.IsNullOrEmpty(_updateBlockedReason)
            ? $"AirronExile already tried to update to {latestTag} and it did not take. "
            : _updateBlockedReason;
        string msg = $"{reason}Automatic updating is paused so it cannot restart over and over. Click Update Now to retry, or download {latestTag} from {SelfUpdateService.ReleasesPageUrl}";
        UpdateBannerText.Text = msg;
        UpdateBanner.Visibility = Visibility.Visible;
        SetStatus(msg);
    }

    private async Task<bool> ApplySelfUpdateAsync(string currentVersion = "", bool automatic = false)
    {
        if (_selfUpdateRunning) return false;
        _selfUpdateRunning = true;
        try
        {
            var progress = new Progress<string>(msg =>
            {
                UpdateBannerText.Text = msg;
                SetStatus(msg);
            });
            var (launched, message) = await SelfUpdateService.DownloadAndApplyAsync(_updateExeUrl, _updateLatestTag, progress);
            SetStatus(message);
            if (launched)
            {
                try
                {
                    // Count the attempt before restarting so a failed replacement is remembered next launch.
                    SelfUpdateService.CreateLoopGuard().RecordAttempt(
                        string.IsNullOrEmpty(currentVersion) ? SelfUpdateService.GetCurrentVersion() : currentVersion,
                        _updateLatestTag);
                }
                catch { }
                _isRealExit = true;
                System.Windows.Application.Current.Shutdown();
                return true;
            }

            UpdateBannerText.Text = $"{message} AirronExile {_updateLatestTag} is available.";
            UpdateBanner.Visibility = Visibility.Visible;
            return false;
        }
        finally
        {
            _selfUpdateRunning = false;
        }
    }

    private async Task SyncManifestAsync()
    {
        var manifest = await _addonSync.FetchManifestAsync();
        SetStatus($"Manifest synced ({manifest.Addons.Count} managed addons ready).");
    }

    private Task<Trade2SearchResult> CheckTrade2Async(ParsedPoe2Item item)
    {
        string league = _economy?.League ?? _settings.SelectedLeague;
        double divEx = _economy?.DivineToExaltedRate ?? 300.0;
        double divChaos = _economy?.DivineToChaosRate ?? 22.0;
        return _trade2.SearchAsync(item, league, divEx, divChaos);
    }

    private void HotkeyService_ItemCaptured(ParsedPoe2Item item, System.Windows.Point cursorPos)
    {
        Dispatcher.Invoke(() =>
        {
            SaveSettingsFromUi();
            var result = PriceEvaluator.Evaluate(item, _economy, _settings.Thresholds);
            _overlayWindow.ShowResult(result, cursorPos, _settings.OverlayAutoHideSeconds);
            RecordSessionLoot(result);
            SetStatus($"Price checked: {item.DisplayTitle} -> {result.PriceHeadline}");
        });
    }

    private void RecordSessionLoot(PriceCheckResult result)
    {
        double exVal = result.StackTotalExalted ?? result.EstimatedExalted ?? 0;
        double divVal = result.StackTotalDivine ?? result.EstimatedDivine ?? 0;

        _sessionLog.Insert(0, new SessionLootEntry
        {
            TimeText = DateTime.Now.ToString("HH:mm"),
            ItemTitle = result.Item.DisplayTitle,
            TierLabel = result.TierLabel,
            PriceSummary = result.PriceHeadline,
            FastSellNote = string.IsNullOrWhiteSpace(result.FastSellBuyoutNote) ? "-" : result.FastSellBuyoutNote,
            ExaltedValue = exVal,
            DivineValue = divVal
        });

        while (_sessionLog.Count > 100)
        {
            _sessionLog.RemoveAt(_sessionLog.Count - 1);
        }

        UpdateSessionTotals();
    }

    private void UpdateSessionTotals()
    {
        double totalEx = _sessionLog.Sum(x => x.ExaltedValue);
        double totalDiv = _sessionLog.Sum(x => x.DivineValue);
        SessionTotalText.Text = $"Session Total: {totalEx:0.#} Exalted ({totalDiv:0.##} Div)  |  {_sessionLog.Count} item(s) checked";
    }

    private void OverlayWindow_BuyoutCopied(string buyoutNote)
    {
        try
        {
            _hotkeyService.SuppressClipboardBriefly(600);
            System.Windows.Clipboard.SetText(buyoutNote);
            SetStatus($"Copied fast-sell stash note to clipboard: {buyoutNote}");
        }
        catch (Exception ex)
        {
            SetStatus($"Could not copy to clipboard: {ex.Message}");
        }
    }

    private void ApplyHotkeyRegistration()
    {
        bool overlayOn = _settings.OverlayEnabled && _settings.EnabledAddons.GetValueOrDefault("airronexile-price-overlay", true);
        _hotkeyService.OverlayEnabled = overlayOn;
        _hotkeyService.AutoClipboardEnabled = _settings.AutoClipboardWatch;

        if (!overlayOn)
        {
            _hotkeyService.Unregister();
            HotkeyStatusText.Text = "Overlay: Disabled | F8 Color Bar";
            HotkeyStatusText.Foreground = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(155, 168, 190));
            AddonHotkeyBadge.Text = "DISABLED";
            return;
        }

        bool hotkeyDisabled = _settings.HotkeyKey.Equals("None", StringComparison.OrdinalIgnoreCase) ||
                              _settings.HotkeyModifiers.Equals("None", StringComparison.OrdinalIgnoreCase);

        bool ok = hotkeyDisabled || _hotkeyService.Register(_settings.HotkeyModifiers, _settings.HotkeyKey);

        var activeModes = new List<string>();
        if (_settings.AutoClipboardWatch) activeModes.Add("Ctrl+C");
        if (!hotkeyDisabled && ok) activeModes.Add($"{_settings.HotkeyModifiers}+{_settings.HotkeyKey}");

        string modeLabel = activeModes.Count > 0 ? string.Join(" / ", activeModes) : "No trigger selected";
        AddonHotkeyBadge.Text = modeLabel.ToUpperInvariant();

        if (activeModes.Count > 0)
        {
            HotkeyStatusText.Text = $"Overlay: {modeLabel} | F8 Color Bar (No Focus Steal)";
            HotkeyStatusText.Foreground = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(52, 179, 122));
        }
        else
        {
            HotkeyStatusText.Text = "Overlay: Hotkey conflict (Enable Ctrl+C mode)";
            HotkeyStatusText.Foreground = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(217, 72, 72));
        }
    }

    private void SaveSettingsFromUi()
    {
        _settings.Poe2FilterDirectory = string.IsNullOrWhiteSpace(FilterFolderTextBox.Text)
            ? GameLauncherService.GetDefaultPoe2FilterDirectory()
            : FilterFolderTextBox.Text.Trim();

        _settings.Strictness = StrictnessComboBox.SelectedIndex switch
        {
            0 => FilterStrictness.Regular,
            2 => FilterStrictness.Strict,
            3 => FilterStrictness.UberStrict,
            _ => FilterStrictness.SemiStrict
        };

        if (double.TryParse(JackpotDivTextBox.Text, NumberStyles.Float, CultureInfo.InvariantCulture, out double jDiv) && jDiv > 0)
        {
            _settings.Thresholds.JackpotInDivines = jDiv;
            _settings.Thresholds.JackpotExalted = jDiv * _economy.DivineToExaltedRate;
        }
        if (double.TryParse(HighValueExTextBox.Text, NumberStyles.Float, CultureInfo.InvariantCulture, out double hEx) && hEx > 0)
            _settings.Thresholds.HighValueExalted = hEx;
        if (double.TryParse(ValuableExTextBox.Text, NumberStyles.Float, CultureInfo.InvariantCulture, out double vEx) && vEx > 0)
            _settings.Thresholds.ValuableExalted = vEx;
        if (double.TryParse(WorthSellingExTextBox.Text, NumberStyles.Float, CultureInfo.InvariantCulture, out double wEx) && wEx > 0)
            _settings.Thresholds.WorthSellingExalted = wEx;

        _settings.OverlayEnabled = OverlayEnabledCheckBox.IsChecked == true;
        _settings.AutoClipboardWatch = AutoClipboardCheckBox.IsChecked == true;
        _settings.ShowLegendBar = ShowLegendBarCheckBox.IsChecked == true;
        _settings.AutoTrade2Check = AutoTrade2CheckBox.IsChecked == true;
        _overlayWindow.AutoTrade2Enabled = _settings.AutoTrade2Check;
        _settings.MinimizeToTray = MinimizeToTrayCheckBox.IsChecked == true;
        _settings.HotkeyModifiers = (HotkeyModifierComboBox.SelectedItem as ComboBoxItem)?.Content?.ToString() ?? "Ctrl";
        _settings.HotkeyKey = (HotkeyKeyComboBox.SelectedItem as ComboBoxItem)?.Content?.ToString() ?? "D";

        if (AutoHideSecondsComboBox.SelectedItem is ComboBoxItem hideItem &&
            int.TryParse(hideItem.Tag?.ToString(), out int secs))
        {
            _settings.OverlayAutoHideSeconds = secs;
        }

        _settings.EnabledAddons["airronexile-highvalue-filter"] = AddonFilterCheckBox.IsChecked == true;
        _settings.EnabledAddons["airronexile-price-overlay"] = AddonOverlayCheckBox.IsChecked == true;
        _settings.EnabledAddons["neversink-poe2-filter"] = AddonNeverSinkCheckBox.IsChecked == true;

        _settings.CustomAddons = _customAddons.ToList();
        GameLauncherService.SaveSettings(_settings);
    }

    private async void OneClickSetupButton_Click(object sender, RoutedEventArgs e)
    {
        OneClickSetupButton.IsEnabled = false;
        try
        {
            await RefreshEconomyAsync();
            OverlayEnabledCheckBox.IsChecked = true;
            AutoClipboardCheckBox.IsChecked = true;
            AddonFilterCheckBox.IsChecked = true;
            AddonOverlayCheckBox.IsChecked = true;
            SaveSettingsFromUi();
            ApplyHotkeyRegistration();

            var result = LootFilterGenerator.Generate(_economy, _settings.Strictness, _settings.Thresholds);
            Directory.CreateDirectory(_settings.Poe2FilterDirectory);
            string dest = Path.Combine(_settings.Poe2FilterDirectory, LootFilterGenerator.DefaultFilterFileName);
            File.WriteAllText(dest, result.FilterContent);

            string summary =
                $"1-Click Setup complete! Installed 7-Tier {LootFilterGenerator.DefaultFilterFileName} ({result.TotalRuleBlocks} rules, {result.UniqueBasesTieredCount} unique bases) & started overlay.";
            FilterStatusHintText.Text = summary + " In PoE2: Options -> Game -> Item Filter -> select AirronExile_HighValue -> Reload.";
            SetStatus(summary);
        }
        catch (Exception ex)
        {
            SetStatus($"1-Click Setup error: {ex.Message}");
        }
        finally
        {
            OneClickSetupButton.IsEnabled = true;
        }
    }

    private void ToggleLegendBarButton_Click(object sender, RoutedEventArgs e) => ToggleLegendBar();

    private void ShowLegendBarCheckBox_Click(object sender, RoutedEventArgs e)
    {
        ApplyLegendBarVisibility(ShowLegendBarCheckBox.IsChecked == true);
        SaveSettingsFromUi();
    }

    private async void LeagueComboBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_suppressLeagueChange) return;
        if (LeagueComboBox.SelectedItem is LeagueInfo league)
        {
            _settings.SelectedLeague = league.Name;
            GameLauncherService.SaveSettings(_settings);
            await RefreshEconomyAsync();
        }
    }

    private async void RefreshPricesButton_Click(object sender, RoutedEventArgs e) => await RefreshEconomyAsync();

    private void LaunchGameButton_Click(object sender, RoutedEventArgs e)
    {
        var (_, msg) = GameLauncherService.LaunchPathOfExile2(_settings.Poe2ExecutablePath);
        SetStatus(msg);
    }

    private async void DownloadUpdateButton_Click(object sender, RoutedEventArgs e)
    {
        if (SelfUpdateService.CanSelfUpdate() && !string.IsNullOrWhiteSpace(_updateExeUrl))
        {
            // A manual retry is allowed, but it is still counted by the loop guard.
            await ApplySelfUpdateAsync(automatic: false);
            return;
        }
        GameLauncherService.OpenUrl(_updateDownloadUrl);
    }

    private void AutoUpdateCheckBox_Click(object sender, RoutedEventArgs e)
    {
        _settings.AutoUpdateOnStartup = AutoUpdateCheckBox.IsChecked == true;
        GameLauncherService.SaveSettings(_settings);
        SetStatus(_settings.AutoUpdateOnStartup
            ? "Auto-update on startup is ON. New versions install and relaunch automatically."
            : "Auto-update on startup is OFF. Use Update Now on the banner when a new version is available.");
    }

    private async void SyncManifestButton_Click(object sender, RoutedEventArgs e) => await SyncManifestAsync();

    private void AddonToggle_Click(object sender, RoutedEventArgs e)
    {
        SaveSettingsFromUi();
        ApplyHotkeyRegistration();
    }

    private void BuildInstallFilterButton_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            SaveSettingsFromUi();
            var result = LootFilterGenerator.Generate(_economy, _settings.Strictness, _settings.Thresholds);
            Directory.CreateDirectory(_settings.Poe2FilterDirectory);
            string dest = Path.Combine(_settings.Poe2FilterDirectory, LootFilterGenerator.DefaultFilterFileName);
            File.WriteAllText(dest, result.FilterContent);
            UpdateTierBreakdownPreview();

            string summary =
                $"Installed 7-Tier {LootFilterGenerator.DefaultFilterFileName} ({result.Strictness}): " +
                $"T1(5+Div): {result.Tier1Count}, T2(1-5Div): {result.Tier2Count}, T3(50+Ex): {result.Tier3Count}, T4(20-50Ex): {result.Tier4Count}, T5(5-20Ex): {result.Tier5Count}, T6(1-5Ex): {result.Tier6Count} ({result.TotalRuleBlocks} rules).";

            FilterStatusHintText.Text = summary + " In PoE2: Options -> Game -> Item Filter -> select AirronExile_HighValue -> Reload.";
            SetStatus(summary);
        }
        catch (Exception ex)
        {
            System.Windows.MessageBox.Show($"Failed to build/install loot filter:\n{ex.Message}", "AirronExile", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private async void SyncNeverSinkButton_Click(object sender, RoutedEventArgs e)
    {
        SyncNeverSinkButton.IsEnabled = false;
        SetStatus("Downloading NeverSink's latest PoE2 Semi-Strict filter...");
        try
        {
            SaveSettingsFromUi();
            string path = await _addonSync.SyncNeverSinkFilterAsync(_settings.Poe2FilterDirectory);
            AddonNeverSinkCheckBox.IsChecked = true;
            SaveSettingsFromUi();
            SetStatus($"Downloaded NeverSink PoE2 filter to {path}");
        }
        catch (Exception ex)
        {
            SetStatus($"NeverSink sync failed: {ex.Message}");
        }
        finally
        {
            SyncNeverSinkButton.IsEnabled = true;
        }
    }

    private void ImportFilterButton_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new Microsoft.Win32.OpenFileDialog
        {
            Title = "Import Path of Exile 2 Loot Filter",
            Filter = "PoE2 Loot Filters (*.filter)|*.filter|All Files (*.*)|*.*"
        };

        if (dialog.ShowDialog() == true)
        {
            try
            {
                SaveSettingsFromUi();
                Directory.CreateDirectory(_settings.Poe2FilterDirectory);
                string fileName = Path.GetFileName(dialog.FileName);
                string dest = Path.Combine(_settings.Poe2FilterDirectory, fileName);
                File.Copy(dialog.FileName, dest, overwrite: true);

                _customAddons.Add(new CustomAddonRecord
                {
                    Id = Guid.NewGuid().ToString("N")[..8],
                    Name = Path.GetFileNameWithoutExtension(fileName),
                    Kind = "filter",
                    Path = dest,
                    Enabled = true
                });
                SaveSettingsFromUi();
                SetStatus($"Imported filter {fileName} into PoE2 filter folder.");
            }
            catch (Exception ex)
            {
                SetStatus($"Import failed: {ex.Message}");
            }
        }
    }

    private void AddExternalExeButton_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new Microsoft.Win32.OpenFileDialog
        {
            Title = "Register External ToS-Safe PoE2 Tool (.exe)",
            Filter = "Executables (*.exe)|*.exe"
        };

        if (dialog.ShowDialog() == true)
        {
            _customAddons.Add(new CustomAddonRecord
            {
                Id = Guid.NewGuid().ToString("N")[..8],
                Name = Path.GetFileNameWithoutExtension(dialog.FileName),
                Kind = "external-exe",
                Path = dialog.FileName,
                Enabled = true
            });
            SaveSettingsFromUi();
            SetStatus($"Added external addon: {Path.GetFileName(dialog.FileName)}");
        }
    }

    private void LaunchCustomAddonButton_Click(object sender, RoutedEventArgs e)
    {
        if (sender is System.Windows.Controls.Button btn && btn.Tag is CustomAddonRecord record)
        {
            try
            {
                if (string.Equals(record.Kind, "filter", StringComparison.OrdinalIgnoreCase))
                {
                    GameLauncherService.OpenFolder(Path.GetDirectoryName(record.Path) ?? _settings.Poe2FilterDirectory);
                }
                else if (File.Exists(record.Path))
                {
                    Process.Start(new ProcessStartInfo
                    {
                        FileName = record.Path,
                        WorkingDirectory = Path.GetDirectoryName(record.Path) ?? "",
                        UseShellExecute = true
                    });
                    SetStatus($"Launched {record.Name}.");
                }
            }
            catch (Exception ex)
            {
                SetStatus($"Could not open {record.Name}: {ex.Message}");
            }
        }
    }

    private void RemoveCustomAddonButton_Click(object sender, RoutedEventArgs e)
    {
        if (sender is System.Windows.Controls.Button btn && btn.Tag is CustomAddonRecord record)
        {
            _customAddons.Remove(record);
            SaveSettingsFromUi();
            SetStatus($"Removed {record.Name} from custom addons.");
        }
    }

    private void BrowseFilterFolderButton_Click(object sender, RoutedEventArgs e)
    {
        using var dialog = new System.Windows.Forms.FolderBrowserDialog
        {
            Description = "Select Path of Exile 2 Item Filter Folder (Documents\\My Games\\Path of Exile 2)",
            SelectedPath = Directory.Exists(FilterFolderTextBox.Text)
                ? FilterFolderTextBox.Text
                : GameLauncherService.GetDefaultPoe2FilterDirectory()
        };

        if (dialog.ShowDialog() == System.Windows.Forms.DialogResult.OK)
        {
            FilterFolderTextBox.Text = dialog.SelectedPath;
            SaveSettingsFromUi();
        }
    }

    private void OpenFilterFolderButton_Click(object sender, RoutedEventArgs e)
    {
        SaveSettingsFromUi();
        GameLauncherService.OpenFolder(_settings.Poe2FilterDirectory);
    }

    private void EconomySearchTextBox_TextChanged(object sender, TextChangedEventArgs e) => RefreshEconomyGrid();

    private void WatchlistSearchTextBox_TextChanged(object sender, TextChangedEventArgs e) => RefreshWatchlistGrid();

    private void ConverterInput_Changed(object sender, EventArgs e) => UpdateCurrencyConverter();

    private void ClearSessionLogButton_Click(object sender, RoutedEventArgs e)
    {
        _sessionLog.Clear();
        UpdateSessionTotals();
        SetStatus("Cleared session loot log.");
    }

    private void OverlaySettingChanged_Click(object sender, RoutedEventArgs e)
    {
        SaveSettingsFromUi();
        ApplyHotkeyRegistration();
    }

    private void ApplyHotkeyButton_Click(object sender, RoutedEventArgs e)
    {
        SaveSettingsFromUi();
        ApplyHotkeyRegistration();
        SetStatus("Applied non-activating overlay settings.");
    }

    private void TestSampleCurrencyButton_Click(object sender, RoutedEventArgs e)
    {
        const string sample = """
            Item Class: Stackable Currency
            Rarity: Currency
            Divine Orb
            --------
            Stack Size: 3/20
            --------
            Randomises the values of the random modifiers on an item
            """;

        if (Poe2ItemParser.TryParse(sample, out var parsed))
        {
            SaveSettingsFromUi();
            var result = PriceEvaluator.Evaluate(parsed, _economy, _settings.Thresholds);
            _overlayWindow.ShowResult(result, new System.Windows.Point(Left + 320, Top + 160), _settings.OverlayAutoHideSeconds);
            RecordSessionLoot(result);
        }
    }

    private void TestSampleUniqueButton_Click(object sender, RoutedEventArgs e)
    {
        const string sample = """
            Item Class: Amulets
            Rarity: Unique
            Astramentis
            Stellar Amulet
            --------
            Item Level: 81
            --------
            +100 to all Attributes
            """;

        if (Poe2ItemParser.TryParse(sample, out var parsed))
        {
            SaveSettingsFromUi();
            var result = PriceEvaluator.Evaluate(parsed, _economy, _settings.Thresholds);
            _overlayWindow.ShowResult(result, new System.Windows.Point(Left + 320, Top + 160), _settings.OverlayAutoHideSeconds);
            RecordSessionLoot(result);
        }
    }

    private void TestSampleRareButton_Click(object sender, RoutedEventArgs e)
    {
        const string sample = """
            Item Class: Boots
            Rarity: Rare
            Tempest Stride
            Sekhema Sandals
            --------
            Energy Shield: 94
            --------
            Item Level: 82
            --------
            35% increased Movement Speed
            +128 to maximum Life
            +42% to Fire Resistance
            +39% to Cold Resistance
            +36% to Lightning Resistance
            +32% increased Rarity of Items found
            """;

        if (Poe2ItemParser.TryParse(sample, out var parsed))
        {
            SaveSettingsFromUi();
            var result = PriceEvaluator.Evaluate(parsed, _economy, _settings.Thresholds);
            _overlayWindow.ShowResult(result, new System.Windows.Point(Left + 320, Top + 160), _settings.OverlayAutoHideSeconds);
            RecordSessionLoot(result);
        }
    }

    private void SetStatus(string text) => StatusBarText.Text = text;

    private static void SelectComboBoxByText(System.Windows.Controls.ComboBox box, string value)
    {
        foreach (ComboBoxItem item in box.Items)
        {
            if (string.Equals(item.Content?.ToString(), value, StringComparison.OrdinalIgnoreCase))
            {
                box.SelectedItem = item;
                return;
            }
        }
    }

    private void SelectAutoHideComboBox(int seconds)
    {
        foreach (ComboBoxItem item in AutoHideSecondsComboBox.Items)
        {
            if (int.TryParse(item.Tag?.ToString(), out int tagVal) && tagVal == seconds)
            {
                AutoHideSecondsComboBox.SelectedItem = item;
                return;
            }
        }
    }
}
