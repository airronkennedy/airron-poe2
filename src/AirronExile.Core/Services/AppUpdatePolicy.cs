using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace AirronExile.Core.Services;

/// <summary>
/// Version parsing/comparison and the persistent anti-loop guard for the self-updater.
/// </summary>
public static class AppVersion
{
    /// <summary>
    /// Parses tags and versions such as "v1.3.1", "1.3", "1.3.1.0" or "1.3.1+abc123".
    /// Missing parts are treated as 0 and the 4th part is ignored, so 1.3 == 1.3.0 == 1.3.0.0.
    /// </summary>
    public static bool TryParse(string? text, out Version version)
    {
        version = new Version(0, 0, 0);
        if (string.IsNullOrWhiteSpace(text)) return false;

        string s = text.Trim();
        if (s.StartsWith("v", StringComparison.OrdinalIgnoreCase)) s = s[1..].Trim();

        int cut = s.IndexOfAny(new[] { '+', '-', ' ' });
        if (cut >= 0) s = s[..cut];
        if (s.Length == 0) return false;

        string[] parts = s.Split('.');
        if (parts.Length > 4) return false;

        var nums = new int[3];
        for (int i = 0; i < parts.Length; i++)
        {
            if (!int.TryParse(parts[i], NumberStyles.None, CultureInfo.InvariantCulture, out int n)) return false;
            if (i < 3) nums[i] = n;
        }

        version = new Version(nums[0], nums[1], nums[2]);
        return true;
    }

    /// <summary>Returns &gt; 0 if a is newer than b, 0 if equal, &lt; 0 if older. Unparseable values compare as 0.0.0.</summary>
    public static int Compare(string? a, string? b)
    {
        TryParse(a, out var va);
        TryParse(b, out var vb);
        return va.CompareTo(vb);
    }

    /// <summary>True only when both parse and latest is strictly newer than current.</summary>
    public static bool IsNewer(string? latest, string? current)
    {
        if (!TryParse(latest, out var l) || !TryParse(current, out var c)) return false;
        return l > c;
    }

    /// <summary>Normalizes a tag to "vX.Y.Z"; returns the trimmed input if it cannot be parsed.</summary>
    public static string NormalizeTag(string? tag)
    {
        return TryParse(tag, out var v) ? $"v{v.Major}.{v.Minor}.{v.Build}" : (tag ?? string.Empty).Trim();
    }

    /// <summary>
    /// Picks the running app version. Prefers the informational version (set from &lt;Version&gt;, which also
    /// names the release tag) and falls back to the assembly version. This avoids a stale
    /// &lt;AssemblyVersion&gt; making a new build report an older version.
    /// </summary>
    public static string ResolveCurrentVersion(string? informationalVersion, Version? assemblyVersion)
    {
        if (TryParse(informationalVersion, out var info) && info > new Version(0, 0, 0))
        {
            return $"{info.Major}.{info.Minor}.{info.Build}";
        }
        if (assemblyVersion != null)
        {
            return $"{assemblyVersion.Major}.{assemblyVersion.Minor}.{Math.Max(assemblyVersion.Build, 0)}";
        }
        return "0.0.0";
    }
}

public sealed class UpdateAttemptRecord
{
    [JsonPropertyName("targetTag")] public string TargetTag { get; set; } = string.Empty;
    [JsonPropertyName("attempts")] public int Attempts { get; set; }
    [JsonPropertyName("firstAttemptUtc")] public DateTime FirstAttemptUtc { get; set; }
    [JsonPropertyName("lastAttemptUtc")] public DateTime LastAttemptUtc { get; set; }
    [JsonPropertyName("fromVersion")] public string FromVersion { get; set; } = string.Empty;
}

public sealed class UpdateAttemptState
{
    [JsonPropertyName("records")] public List<UpdateAttemptRecord> Records { get; set; } = new();
}

/// <summary>
/// Persistent guard that stops the self-updater from retrying the same target version forever
/// (for example when the replacement fails or the new build still reports an old version).
/// State lives in a small JSON file, by default %LOCALAPPDATA%\AirronExile\update-state.json.
/// </summary>
public sealed class UpdateLoopGuard
{
    public const string StateFileName = "update-state.json";
    public const int DefaultMaxAttempts = 2;
    public static readonly TimeSpan DefaultWindow = TimeSpan.FromHours(24);

    private readonly string _statePath;
    private readonly int _maxAttempts;
    private readonly TimeSpan _window;
    private readonly Func<DateTime> _utcNow;

    public UpdateLoopGuard(string statePath, int maxAttempts = DefaultMaxAttempts, TimeSpan? window = null, Func<DateTime>? utcNow = null)
    {
        _statePath = statePath;
        _maxAttempts = Math.Max(1, maxAttempts);
        _window = window ?? DefaultWindow;
        _utcNow = utcNow ?? (() => DateTime.UtcNow);
    }

    public string StatePath => _statePath;
    public int MaxAttempts => _maxAttempts;

    /// <summary>
    /// Decides whether an automatic update to <paramref name="targetTag"/> may run now.
    /// Returns false once the same target has been attempted MaxAttempts times inside the window
    /// while the app is still older than that target. Attempts older than the window are forgotten.
    /// </summary>
    public bool CanAutoUpdate(string currentVersion, string targetTag, out int attemptsSoFar)
    {
        attemptsSoFar = 0;
        var state = Load();
        Prune(state, currentVersion);
        var rec = Find(state, targetTag);
        if (rec == null) return true;

        attemptsSoFar = rec.Attempts;
        bool stillOld = AppVersion.IsNewer(targetTag, currentVersion);
        return !(stillOld && rec.Attempts >= _maxAttempts);
    }

    /// <summary>Records that an update attempt to targetTag is starting. Returns the new attempt count.</summary>
    public int RecordAttempt(string currentVersion, string targetTag)
    {
        var state = Load();
        Prune(state, currentVersion);
        var rec = Find(state, targetTag);
        var now = _utcNow();
        if (rec == null)
        {
            rec = new UpdateAttemptRecord { TargetTag = AppVersion.NormalizeTag(targetTag), FirstAttemptUtc = now };
            state.Records.Add(rec);
        }
        rec.Attempts++;
        rec.LastAttemptUtc = now;
        rec.FromVersion = currentVersion ?? string.Empty;
        Save(state);
        return rec.Attempts;
    }

    /// <summary>
    /// Marks the attempt toward targetTag as failed right away (for example the relaunched app is
    /// still older than the target it was supposed to become). Counts it as MaxAttempts so the
    /// automatic updater does not try again inside the window.
    /// </summary>
    public void MarkFailed(string currentVersion, string targetTag)
    {
        var state = Load();
        Prune(state, currentVersion);
        var rec = Find(state, targetTag);
        var now = _utcNow();
        if (rec == null)
        {
            rec = new UpdateAttemptRecord { TargetTag = AppVersion.NormalizeTag(targetTag), FirstAttemptUtc = now };
            state.Records.Add(rec);
        }
        rec.Attempts = Math.Max(rec.Attempts, _maxAttempts);
        rec.LastAttemptUtc = now;
        Save(state);
    }

    /// <summary>Clears recorded attempts for targets the running version has reached.</summary>
    public void ClearCompleted(string currentVersion)
    {
        var state = Load();
        int before = state.Records.Count;
        Prune(state, currentVersion);
        if (state.Records.Count != before) Save(state);
    }

    private void Prune(UpdateAttemptState state, string currentVersion)
    {
        var now = _utcNow();
        state.Records.RemoveAll(r =>
            !AppVersion.IsNewer(r.TargetTag, currentVersion) ||   // we are now at or past the target: success
            now - r.LastAttemptUtc > _window ||                    // old attempts expire
            r.LastAttemptUtc > now + TimeSpan.FromHours(1));       // clock went backwards: ignore
    }

    private static UpdateAttemptRecord? Find(UpdateAttemptState state, string targetTag)
    {
        string norm = AppVersion.NormalizeTag(targetTag);
        return state.Records.FirstOrDefault(r => string.Equals(AppVersion.NormalizeTag(r.TargetTag), norm, StringComparison.OrdinalIgnoreCase));
    }

    private UpdateAttemptState Load()
    {
        try
        {
            if (!File.Exists(_statePath)) return new UpdateAttemptState();
            string json = File.ReadAllText(_statePath);
            return JsonSerializer.Deserialize<UpdateAttemptState>(json) ?? new UpdateAttemptState();
        }
        catch
        {
            return new UpdateAttemptState();
        }
    }

    private void Save(UpdateAttemptState state)
    {
        try
        {
            string? dir = Path.GetDirectoryName(_statePath);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            string tmp = _statePath + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(state, new JsonSerializerOptions { WriteIndented = true }));
            File.Move(tmp, _statePath, overwrite: true);
        }
        catch
        {
            // Guard state is best-effort; never crash the app over it.
        }
    }
}
