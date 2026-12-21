using System.IO;
using System.Net.Http;
using System.Diagnostics;
using System.Text;

namespace AirronExile.Services;

public static class SelfUpdateService
{
    public const string StagedFileName = "AirronExile.update.exe";
    private const long MinimumExeBytes = 1_000_000;

    public static string StagedUpdatePath => Path.Combine(Path.GetTempPath(), StagedFileName);

    public static bool CanSelfUpdate()
    {
        string? path = Environment.ProcessPath;
        if (string.IsNullOrWhiteSpace(path)) return false;
        string file = Path.GetFileName(path);
        return file.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) &&
               !file.Equals("dotnet.exe", StringComparison.OrdinalIgnoreCase) &&
               File.Exists(path);
    }

    public static async Task<(bool Launched, string Message)> DownloadAndApplyAsync(
        string exeDownloadUrl,
        string latestTag,
        IProgress<string>? progress = null,
        CancellationToken ct = default)
    {
        if (!CanSelfUpdate())
        {
            return (false, "Self-update is only available when running the published AirronExile.exe.");
        }
        if (string.IsNullOrWhiteSpace(exeDownloadUrl) ||
            !exeDownloadUrl.EndsWith("AirronExile.exe", StringComparison.OrdinalIgnoreCase))
        {
            return (false, "No AirronExile.exe download was found on the latest release.");
        }

        string currentExe = Environment.ProcessPath!;
        string staged = StagedUpdatePath;

        try
        {
            progress?.Report($"Updating AirronExile to {latestTag}... downloading...");
            using var http = new HttpClient { Timeout = TimeSpan.FromMinutes(10) };
            http.DefaultRequestHeaders.UserAgent.ParseAdd("AirronExile-Updater/1.2 (+https://github.com/airronkennedy/airron-poe2)");

            using (var resp = await http.GetAsync(exeDownloadUrl, HttpCompletionOption.ResponseHeadersRead, ct))
            {
                resp.EnsureSuccessStatusCode();
                long? total = resp.Content.Headers.ContentLength;
                await using var input = await resp.Content.ReadAsStreamAsync(ct);
                await using var output = File.Create(staged);

                byte[] buffer = new byte[128 * 1024];
                long received = 0;
                int lastPercent = -1;
                int read;
                while ((read = await input.ReadAsync(buffer, ct)) > 0)
                {
                    await output.WriteAsync(buffer.AsMemory(0, read), ct);
                    received += read;
                    if (total is > 0)
                    {
                        int pct = (int)(received * 100 / total.Value);
                        if (pct >= lastPercent + 5)
                        {
                            lastPercent = pct;
                            progress?.Report($"Updating AirronExile to {latestTag}... downloading {pct}%");
                        }
                    }
                }
            }

            var info = new FileInfo(staged);
            if (!info.Exists || info.Length <= MinimumExeBytes)
            {
                return (false, "Downloaded update was incomplete. Keeping the current version.");
            }

            await using (var fs = File.OpenRead(staged))
            {
                int b0 = fs.ReadByte();
                int b1 = fs.ReadByte();
                if (b0 != 'M' || b1 != 'Z')
                {
                    return (false, "Downloaded update was not a valid Windows program. Keeping the current version.");
                }
            }

            // Optional checksum verification against the release sidecar.
            try
            {
                string shaText = await http.GetStringAsync(exeDownloadUrl + ".sha256", ct);
                string? expected = shaText.Trim().Split(new[] { ' ', '\t', '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries).FirstOrDefault();
                if (!string.IsNullOrWhiteSpace(expected) && expected.Length == 64)
                {
                    string actual = AirronExile.Core.Services.AddonSyncService.ComputeSha256(staged);
                    if (!string.Equals(actual, expected, StringComparison.OrdinalIgnoreCase))
                    {
                        return (false, "Downloaded update failed its checksum check. Keeping the current version.");
                    }
                }
            }
            catch
            {
                // Sidecar unavailable: size + PE header checks above still apply.
            }

            int pid = Environment.ProcessId;
            string scriptPath = Path.Combine(Path.GetTempPath(), $"AirronExile-update-{pid}.cmd");
            var lines = new[]
            {
                "@echo off",
                "setlocal",
                "set COUNT=0",
                ":waitloop",
                $"tasklist /FI \"PID eq {pid}\" 2>NUL | find /I \"{pid}\" >NUL",
                "if errorlevel 1 goto replace",
                "set /a COUNT+=1",
                "if %COUNT% GEQ 15 goto replace",
                "timeout /t 1 /nobreak >NUL",
                "goto waitloop",
                ":replace",
                "timeout /t 1 /nobreak >NUL",
                $"move /Y \"{staged}\" \"{currentExe}\" >NUL 2>&1",
                "if errorlevel 1 (",
                "  timeout /t 2 /nobreak >NUL",
                $"  move /Y \"{staged}\" \"{currentExe}\" >NUL 2>&1",
                ")",
                $"start \"\" \"{currentExe}\"",
                "del \"%~f0\" >NUL 2>&1"
            };
            await File.WriteAllTextAsync(scriptPath, string.Join("\r\n", lines) + "\r\n", new UTF8Encoding(false), ct);

            progress?.Report($"Update {latestTag} downloaded. Restarting AirronExile...");
            Process.Start(new ProcessStartInfo
            {
                FileName = "cmd.exe",
                Arguments = $"/c \"{scriptPath}\"",
                CreateNoWindow = true,
                UseShellExecute = false,
                WindowStyle = ProcessWindowStyle.Hidden
            });

            return (true, $"Restarting into AirronExile {latestTag}...");
        }
        catch (Exception ex)
        {
            return (false, $"Auto-update skipped ({ex.Message}).");
        }
    }
}
