using System.IO;
using System.Text.Json;
using System.Windows;
using AirronExile.Core.Models;
using AirronExile.Core.Services;

namespace AirronExile;

public partial class App : System.Windows.Application
{
    protected override async void OnStartup(StartupEventArgs e)
    {
        if (e.Args.Length >= 2 && string.Equals(e.Args[0], "--export-addons", StringComparison.OrdinalIgnoreCase))
        {
            string outDir = e.Args[1];
            try
            {
                Directory.CreateDirectory(outDir);
                var client = new PoeNinjaEconomyClient();
                var leagues = await client.FetchLeaguesAsync();
                string league = leagues.FirstOrDefault(l => l.Indexed)?.Name ?? "Conquerors of Wraeclast";
                var snapshot = await client.FetchEconomyAsync(league);
                var thresholds = new FilterThresholds { JackpotExalted = snapshot.DivineToExaltedRate };
                var filter = LootFilterGenerator.Generate(snapshot, FilterStrictness.SemiStrict, thresholds);

                string filterPath = Path.Combine(outDir, LootFilterGenerator.DefaultFilterFileName);
                await File.WriteAllTextAsync(filterPath, filter.FilterContent);

                var manifest = AddonSyncService.CreateDefaultManifest();
                var filterAddon = manifest.Addons.FirstOrDefault(a => a.Id == "airronexile-highvalue-filter");
                if (filterAddon != null)
                {
                    filterAddon.Sha256 = AddonSyncService.ComputeSha256(filterPath);
                }

                string manifestPath = Path.Combine(outDir, "manifest.json");
                string manifestJson = JsonSerializer.Serialize(manifest, AirronExileJsonContext.Default.AddonManifest);
                await File.WriteAllTextAsync(manifestPath, manifestJson);
                Shutdown(0);
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine(ex.ToString());
                Shutdown(1);
            }
            return;
        }

        base.OnStartup(e);
        var main = new MainWindow();
        MainWindow = main;
        main.Show();
    }
}
