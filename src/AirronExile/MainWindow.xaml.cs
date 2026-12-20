using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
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

    private AppSettings _settings = new();
    private EconomySnapshot _economy = PoeNinjaEconomyClient.CreateFallbackSnapshot("Conquerors of Wraeclast");
    private List<LeagueInfo> _leagues = PoeNinjaEconomyClient.GetDefaultLeagues();
    private readonly ObservableCollection<CustomAddonRecord> _customAddons = new();

    private System.Windows.Forms.NotifyIcon? _trayIcon;
    private bool _isRealExit;
    private bool _suppressLeagueChange;
    private string _updateDownloadUrl = string.Empty;

    public MainWindow()
    {
        InitializeComponent();
        CustomAddonsListBox.ItemsSource = _customAddons;
    }

    private async void Window_Loaded(object sender, RoutedEventArgs e)
    {
        string ver = Assembly.GetExecutingAssembly().GetName().Version?.ToString(3) ?? "1.0.0";
        VersionBadgeText.Text = $"v{ver}";

        _settings = GameLauncherService.LoadSettings();
        ApplySettingsToUi();

        SetupTrayIcon();

        _hotkeyService.Attach(this);
        _hotkeyService.ItemCaptured += HotkeyService_ItemCaptured;
        _hotkeyService.StatusMessage += msg => Dispatcher.Invoke(() => SetStatus(msg));
        ApplyHotkeyRegistration();

        // Load cached economy first for instant UI responsiveness
        var cached = GameLauncherService.LoadCachedEconomy();
        if (cached != null && cached.Items.Count > 0)
        {
            _economy = cached;
            RefreshEconomyGrid();
        }

        // Kick off live syncs in parallel
        await Task.WhenAll(
            LoadLeaguesAndEconomyAsync(),
            CheckForAppUpdateAsync(ver),
            SyncManifestAsync()
        );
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
        MinimizeToTrayCheckBox.IsChecked = _settings.MinimizeToTray;
        SelectComboBoxByText(HotkeyModifierComboBox, _settings.HotkeyModifiers);
        SelectComboBoxByText(HotkeyKeyComboBox, _settings.HotkeyKey);

        AddonFilterCheckBox.IsChecked = _settings.EnabledAddons.GetValueOrDefault("airronexile-highvalue-filter", true);
        AddonOverlayCheckBox.IsChecked = _settings.EnabledAddons.GetValueOrDefault("airronexile-price-overlay", true);
        AddonNeverSinkCheckBox.IsChecked = _settings.EnabledAddons.GetValueOrDefault("neversink-poe2-filter", false);
        AddonHotkeyBadge.Text = $"{_settings.HotkeyModifiers}+{_settings.HotkeyKey}".ToUpperInvariant();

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
        _hotkeyService.Dispose();
        _overlayWindow.Close();
        if (_trayIcon != null)
        {
            _trayIcon.Visible = false;
            _trayIcon.Dispose();
        }
        Close();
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
                $"Price-check overlay is active. Press {_settings.HotkeyModifiers}+{_settings.HotkeyKey} over any PoE2 item.",
                System.Windows.Forms.ToolTipIcon.Info);
            return;
        }

        _hotkeyService.Dispose();
        _overlayWindow.Close();
        if (_trayIcon != null)
        {
            _trayIcon.Visible = false;
            _trayIcon.Dispose();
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
        SetStatus($"Syncing live PoE2 economy for {_settings.SelectedLeague}...");
        try
        {
            _economy = await _economyClient.FetchEconomyAsync(_settings.SelectedLeague);
            GameLauncherService.SaveCachedEconomy(_economy);
            RefreshEconomyGrid();
            SetStatus($"Synced {_economy.Items.Count} PoE2 items from {_economy.Source} (1 Div = {_economy.DivineToExaltedRate:0.#} Ex).");
        }
        catch (Exception ex)
        {
            SetStatus($"Economy sync warning: {ex.Message}");
        }
        finally
        {
            RefreshPricesButton.IsEnabled = true;
        }
    }

    private void RefreshEconomyGrid()
    {
        string query = EconomySearchTextBox.Text?.Trim() ?? string.Empty;
        var filtered = string.IsNullOrWhiteSpace(query)
            ? _economy.Items.Take(250).ToList()
            : _economy.Items.Where(i =>
                i.Name.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                i.Category.Contains(query, StringComparison.OrdinalIgnoreCase)).Take(250).ToList();

        EconomyDataGrid.ItemsSource = filtered;
        EconomyRateSummaryText.Text =
            $"{_economy.Source}  |  League: {_economy.League}  |  1 Divine = {_economy.DivineToExaltedRate:0.#} Exalted  |  {_economy.Items.Count} items synced";
    }

    private async Task CheckForAppUpdateAsync(string currentVersion)
    {
        var (available, latestTag, url) = await _addonSync.CheckAppUpdateAsync(currentVersion);
        if (available && !string.IsNullOrWhiteSpace(url))
        {
            _updateDownloadUrl = url;
            UpdateBannerText.Text = $"AirronExile {latestTag} is available on GitHub Releases.";
            UpdateBanner.Visibility = Visibility.Visible;
        }
    }

    private async Task SyncManifestAsync()
    {
        var manifest = await _addonSync.FetchManifestAsync();
        SetStatus($"Manifest synced ({manifest.Addons.Count} managed addons ready).");
    }

    private void HotkeyService_ItemCaptured(ParsedPoe2Item item, System.Windows.Point cursorPos)
    {
        Dispatcher.Invoke(() =>
        {
            SaveSettingsFromUi();
            var result = PriceEvaluator.Evaluate(item, _economy, _settings.Thresholds);
            _overlayWindow.ShowResult(result, cursorPos);
            SetStatus($"Price checked: {item.DisplayTitle} -> {result.PriceHeadline}");
        });
    }

    private void ApplyHotkeyRegistration()
    {
        bool overlayOn = _settings.OverlayEnabled && _settings.EnabledAddons.GetValueOrDefault("airronexile-price-overlay", true);
        if (!overlayOn)
        {
            _hotkeyService.Unregister();
            HotkeyStatusText.Text = "Overlay Hotkey: Disabled";
            HotkeyStatusText.Foreground = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(155, 168, 190));
            return;
        }

        bool ok = _hotkeyService.Register(_settings.HotkeyModifiers, _settings.HotkeyKey);
        string combo = $"{_settings.HotkeyModifiers}+{_settings.HotkeyKey}";
        AddonHotkeyBadge.Text = combo.ToUpperInvariant();

        if (ok)
        {
            HotkeyStatusText.Text = $"Overlay Hotkey: {combo} (Active)";
            HotkeyStatusText.Foreground = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(52, 179, 122));
        }
        else
        {
            HotkeyStatusText.Text = $"Overlay Hotkey: {combo} (Conflict)";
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
        _settings.MinimizeToTray = MinimizeToTrayCheckBox.IsChecked == true;
        _settings.HotkeyModifiers = (HotkeyModifierComboBox.SelectedItem as ComboBoxItem)?.Content?.ToString() ?? "Ctrl";
        _settings.HotkeyKey = (HotkeyKeyComboBox.SelectedItem as ComboBoxItem)?.Content?.ToString() ?? "D";

        _settings.EnabledAddons["airronexile-highvalue-filter"] = AddonFilterCheckBox.IsChecked == true;
        _settings.EnabledAddons["airronexile-price-overlay"] = AddonOverlayCheckBox.IsChecked == true;
        _settings.EnabledAddons["neversink-poe2-filter"] = AddonNeverSinkCheckBox.IsChecked == true;

        _settings.CustomAddons = _customAddons.ToList();
        GameLauncherService.SaveSettings(_settings);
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

    private async void RefreshPricesButton_Click(object sender, RoutedEventArgs e)
    {
        await RefreshEconomyAsync();
    }

    private void LaunchGameButton_Click(object sender, RoutedEventArgs e)
    {
        var (_, msg) = GameLauncherService.LaunchPathOfExile2(_settings.Poe2ExecutablePath);
        SetStatus(msg);
    }

    private void DownloadUpdateButton_Click(object sender, RoutedEventArgs e)
    {
        GameLauncherService.OpenUrl(_updateDownloadUrl);
    }

    private async void SyncManifestButton_Click(object sender, RoutedEventArgs e)
    {
        await SyncManifestAsync();
    }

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

            string summary =
                $"Installed {LootFilterGenerator.DefaultFilterFileName} ({result.Strictness}): " +
                $"{result.JackpotCount} Jackpot, {result.HighValueCount} High-Value, {result.ValuableCount} Valuable, {result.WorthSellingCount} Sellable items ({result.TotalRuleBlocks} rules).";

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

    private void EconomySearchTextBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        RefreshEconomyGrid();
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
        SetStatus($"Applied global price-check hotkey: {_settings.HotkeyModifiers}+{_settings.HotkeyKey}");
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
            _overlayWindow.ShowResult(result, new System.Windows.Point(Left + 300, Top + 180));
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
            _overlayWindow.ShowResult(result, new System.Windows.Point(Left + 300, Top + 180));
        }
    }

    private void SetStatus(string text)
    {
        StatusBarText.Text = text;
    }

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
}
