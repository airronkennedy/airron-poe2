using System.IO;
using System.Net.Http;
using System.Diagnostics;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using AirronExile.Core.Services;

namespace AirronExile.Services;

public static class SelfUpdateService
{
    public const string StagedFileName = "AirronExile.update.exe";
    public const string UpdatedToArg = "--updated-to";
    public const string ReleasesPageUrl = "https://github.com/airronkennedy/airron-poe2/releases/latest";
    private const long MinimumExeBytes = 1_000_000;

    public static string StagedUpdatePath => Path.Combine(Path.GetTempPath(), StagedFileName);
    public static string UpdateLogPath => Path.Combine(Path.GetTempPath(), "AirronExile-update.log");
    public static string UpdateStatePath => Path.Combine(GameLauncherService.AppDataDirectory, UpdateLoopGuard.StateFileName);

    public static UpdateLoopGuard CreateLoopGuard() => new(UpdateStatePath);

    /// <summary>Running app version, taken from the informational version (matches the release tag).</summary>
    public static string GetCurrentVersion()
    {
        var asm = Assembly.GetExecutingAssembly();
        string? info = asm.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
        return AppVersion.ResolveCurrentVersion(info, asm.GetName().Version);
    }

    /// <summary>Reads the value of "--updated-to &lt;tag&gt;" passed by the updater script, if present.</summary>
    public static string? GetUpdatedToArgument(string[]? args)
    {
        if (args == null) return null;
        for (int i = 0; i < args.Length - 1; i++)
        {
            if (string.Equals(args[i], UpdatedToArg, StringComparison.OrdinalIgnoreCase))
            {
                return args[i + 1];
            }
        }
        return null;
    }

    public static bool CanSelfUpdate()
    {
        string? path = Environment.ProcessPath;
        if (string.IsNullOrWhiteSpace(path)) return false;
        string file = Path.GetFileName(path);
        return file.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) &&
               !file.Equals("dotnet.exe", StringComparison.OrdinalIgnoreCase) &&
               File.Exists(path);
    }

    /// <summary>Removes leftovers from earlier update attempts (staged exe, helper scripts from exited processes).</summary>
    public static void CleanupLeftovers()
    {
        try
        {
            string temp = Path.GetTempPath();
            string staged = StagedUpdatePath;
            // Leave a freshly written staged file alone in case another instance is mid-update.
            if (File.Exists(staged) && DateTime.UtcNow - File.GetLastWriteTimeUtc(staged) > TimeSpan.FromMinutes(10))
            {
                File.Delete(staged);
            }
            foreach (string script in Directory.GetFiles(temp, "AirronExile-update-*.cmd"))
            {
                try
                {
                    // Only remove scripts older than 10 minutes so a script that is still running is left alone.
                    if (DateTime.UtcNow - File.GetLastWriteTimeUtc(script) > TimeSpan.FromMinutes(10)) File.Delete(script);
                }
                catch { }
            }
        }
        catch { }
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
        if (!AppVersion.TryParse(latestTag, out _))
        {
            return (false, "The latest release tag could not be read.");
        }

        string currentExe = Environment.ProcessPath!;
        string staged = StagedUpdatePath;

        try
        {
            progress?.Report($"Updating AirronExile to {latestTag}... downloading...");
            using var http = new HttpClient { Timeout = TimeSpan.FromMinutes(10) };
            http.DefaultRequestHeaders.UserAgent.ParseAdd("AirronExile-Updater/1.3 (+https://github.com/airronkennedy/airron-poe2)");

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
                TryDelete(staged);
                return (false, "Downloaded update was incomplete. Keeping the current version.");
            }

            await using (var fs = File.OpenRead(staged))
            {
                int b0 = fs.ReadByte();
                int b1 = fs.ReadByte();
                if (b0 != 'M' || b1 != 'Z')
                {
                    fs.Close();
                    TryDelete(staged);
                    return (false, "Downloaded update was not a valid Windows program. Keeping the current version.");
                }
            }

            // Checksum verification against the release sidecar (required when the sidecar is available).
            string expectedSha = string.Empty;
            string actualSha;
            await using (var fs = File.OpenRead(staged))
            {
                actualSha = Convert.ToHexString(await SHA256.HashDataAsync(fs, ct)).ToLowerInvariant();
            }
            try
            {
                string shaText = await http.GetStringAsync(exeDownloadUrl + ".sha256", ct);
                expectedSha = shaText.Trim().Split(new[] { ' ', '\t', '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries).FirstOrDefault()?.ToLowerInvariant() ?? string.Empty;
            }
            catch
            {
                expectedSha = string.Empty;
            }
            if (expectedSha.Length == 64 && !string.Equals(actualSha, expectedSha, StringComparison.OrdinalIgnoreCase))
            {
                TryDelete(staged);
                return (false, "Downloaded update failed its checksum check. Keeping the current version.");
            }

            int pid = Environment.ProcessId;
            string scriptPath = Path.Combine(Path.GetTempPath(), $"AirronExile-update-{pid}.cmd");
            string script = UpdateScriptBuilder.Build(pid, staged, currentExe, latestTag, actualSha, UpdateLogPath);
            await File.WriteAllTextAsync(scriptPath, script, Encoding.Default, ct);

            progress?.Report($"Update {latestTag} downloaded. Restarting AirronExile...");
            var started = Process.Start(new ProcessStartInfo
            {
                FileName = "cmd.exe",
                Arguments = $"/d /c \"\"{scriptPath}\"\"",
                CreateNoWindow = true,
                UseShellExecute = false,
                WindowStyle = ProcessWindowStyle.Hidden
            });
            if (started == null)
            {
                TryDelete(scriptPath);
                TryDelete(staged);
                return (false, "Could not start the update helper. Keeping the current version.");
            }

            return (true, $"Restarting into AirronExile {latestTag}...");
        }
        catch (Exception ex)
        {
            TryDelete(staged);
            return (false, $"Auto-update skipped ({ex.Message}).");
        }
    }

    private static void TryDelete(string path)
    {
        try { if (File.Exists(path)) File.Delete(path); } catch { }
    }
}
