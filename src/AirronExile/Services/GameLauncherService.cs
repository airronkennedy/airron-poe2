using System.Diagnostics;
using System.IO;
using System.Text.Json;
using AirronExile.Core.Models;

namespace AirronExile.Services;

public static class GameLauncherService
{
    public const string Poe2SteamAppId = "2694490";

    public static string AppDataDirectory =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "AirronExile");

    public static string SettingsFilePath => Path.Combine(AppDataDirectory, "settings.json");
    public static string CachedEconomyFilePath => Path.Combine(AppDataDirectory, "economy-cache.json");

    public static string GetDefaultPoe2FilterDirectory()
    {
        string docs = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
        return Path.Combine(docs, "My Games", "Path of Exile 2");
    }

    public static AppSettings LoadSettings()
    {
        try
        {
            if (File.Exists(SettingsFilePath))
            {
                string json = File.ReadAllText(SettingsFilePath);
                var loaded = JsonSerializer.Deserialize(json, AirronExileJsonContext.Default.AppSettings);
                if (loaded != null)
                {
                    if (string.IsNullOrWhiteSpace(loaded.Poe2FilterDirectory))
                        loaded.Poe2FilterDirectory = GetDefaultPoe2FilterDirectory();
                    return loaded;
                }
            }
        }
        catch
        {
            // Fall through to defaults
        }

        return new AppSettings
        {
            Poe2FilterDirectory = GetDefaultPoe2FilterDirectory()
        };
    }

    public static void SaveSettings(AppSettings settings)
    {
        Directory.CreateDirectory(AppDataDirectory);
        string json = JsonSerializer.Serialize(settings, AirronExileJsonContext.Default.AppSettings);
        File.WriteAllText(SettingsFilePath, json);
    }

    public static EconomySnapshot? LoadCachedEconomy()
    {
        try
        {
            if (File.Exists(CachedEconomyFilePath))
            {
                string json = File.ReadAllText(CachedEconomyFilePath);
                return JsonSerializer.Deserialize(json, AirronExileJsonContext.Default.EconomySnapshot);
            }
        }
        catch
        {
            // Ignore corrupted cache
        }
        return null;
    }

    public static void SaveCachedEconomy(EconomySnapshot snapshot)
    {
        try
        {
            Directory.CreateDirectory(AppDataDirectory);
            string json = JsonSerializer.Serialize(snapshot, AirronExileJsonContext.Default.EconomySnapshot);
            File.WriteAllText(CachedEconomyFilePath, json);
        }
        catch
        {
            // Non-fatal
        }
    }

    public static string? DetectStandaloneExecutable()
    {
        string[] candidates =
        [
            @"C:\Program Files (x86)\Grinding Gear Games\Path of Exile 2\PathOfExile.exe",
            @"C:\Program Files\Grinding Gear Games\Path of Exile 2\PathOfExile.exe",
            @"D:\Games\Path of Exile 2\PathOfExile.exe",
            @"C:\Program Files (x86)\Steam\steamapps\common\Path of Exile 2\PathOfExileSteam.exe"
        ];

        return candidates.FirstOrDefault(File.Exists);
    }

    public static (bool Launched, string Message) LaunchPathOfExile2(string? customExecutablePath)
    {
        try
        {
            if (!string.IsNullOrWhiteSpace(customExecutablePath) && File.Exists(customExecutablePath))
            {
                Process.Start(new ProcessStartInfo
                {
                    FileName = customExecutablePath,
                    WorkingDirectory = Path.GetDirectoryName(customExecutablePath) ?? "",
                    UseShellExecute = true
                });
                return (true, $"Launched {Path.GetFileName(customExecutablePath)}");
            }

            string? standalone = DetectStandaloneExecutable();
            if (!string.IsNullOrWhiteSpace(standalone) &&
                !standalone.Contains("Steam", StringComparison.OrdinalIgnoreCase))
            {
                Process.Start(new ProcessStartInfo
                {
                    FileName = standalone,
                    WorkingDirectory = Path.GetDirectoryName(standalone) ?? "",
                    UseShellExecute = true
                });
                return (true, "Launched standalone Path of Exile 2");
            }

            Process.Start(new ProcessStartInfo
            {
                FileName = $"steam://rungameid/{Poe2SteamAppId}",
                UseShellExecute = true
            });
            return (true, "Launched Path of Exile 2 via Steam");
        }
        catch (Exception ex)
        {
            return (false, $"Could not launch Path of Exile 2: {ex.Message}");
        }
    }

    public static void OpenUrl(string url)
    {
        if (string.IsNullOrWhiteSpace(url)) return;
        Process.Start(new ProcessStartInfo
        {
            FileName = url,
            UseShellExecute = true
        });
    }

    public static void OpenFolder(string path)
    {
        Directory.CreateDirectory(path);
        Process.Start(new ProcessStartInfo
        {
            FileName = path,
            UseShellExecute = true
        });
    }
}
