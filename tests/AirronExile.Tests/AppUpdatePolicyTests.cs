using AirronExile.Core.Services;
using Xunit;

namespace AirronExile.Tests;

public class AppUpdatePolicyTests
{
    [Theory]
    [InlineData("v1.3.1", 1, 3, 1)]
    [InlineData("V1.3.1", 1, 3, 1)]
    [InlineData("1.3.1", 1, 3, 1)]
    [InlineData("1.3", 1, 3, 0)]
    [InlineData("v1.3.1.0", 1, 3, 1)]
    [InlineData("1.3.0+f622424aa9ed7db2e66357275964f5a26fd56084", 1, 3, 0)]
    [InlineData("  v2.0.0-beta ", 2, 0, 0)]
    public void ParsesTagsAndVersions(string text, int major, int minor, int build)
    {
        Assert.True(AppVersion.TryParse(text, out var v));
        Assert.Equal(new Version(major, minor, build), v);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("v")]
    [InlineData("latest")]
    [InlineData("1.2.x")]
    [InlineData("1.2.3.4.5")]
    [InlineData("addons-latest")]
    public void RejectsUnparseableVersions(string? text)
    {
        Assert.False(AppVersion.TryParse(text, out _));
    }

    [Fact]
    public void ComparesAcrossFormats()
    {
        Assert.True(AppVersion.IsNewer("v1.3.1", "1.3.0"));
        Assert.True(AppVersion.IsNewer("v1.3.0", "1.2.2"));
        Assert.False(AppVersion.IsNewer("v1.3.1", "1.3.1.0"));
        Assert.False(AppVersion.IsNewer("v1.3.0", "1.3.1"));
        Assert.False(AppVersion.IsNewer("v1.3", "1.3.0"));
        Assert.False(AppVersion.IsNewer("garbage", "1.3.0"));
        Assert.Equal(0, AppVersion.Compare("v1.3.1", "1.3.1+abc"));
    }

    [Fact]
    public void NormalizeTagProducesVPrefixedThreePartTag()
    {
        Assert.Equal("v1.3.1", AppVersion.NormalizeTag("1.3.1.0"));
        Assert.Equal("v1.3.0", AppVersion.NormalizeTag("V1.3"));
    }

    [Fact]
    public void V130RootCause_StaleAssemblyVersionNoLongerMakesTheAppThinkItIsOld()
    {
        // The published v1.3.0 exe carried InformationalVersion 1.3.0 but AssemblyVersion 1.2.2.0.
        // Reading the assembly version made v1.3.0 believe it was 1.2.2, so it updated to v1.3.0 again and again.
        string oldWay = new Version(1, 2, 2, 0).ToString(3);
        Assert.True(AppVersion.IsNewer("v1.3.0", oldWay));

        string fixedWay = AppVersion.ResolveCurrentVersion("1.3.0+f622424aa9ed7db2e66357275964f5a26fd56084", new Version(1, 2, 2, 0));
        Assert.Equal("1.3.0", fixedWay);
        Assert.False(AppVersion.IsNewer("v1.3.0", fixedWay));
    }

    [Fact]
    public void ResolveCurrentVersionFallsBackToAssemblyVersion()
    {
        Assert.Equal("1.2.2", AppVersion.ResolveCurrentVersion(null, new Version(1, 2, 2, 0)));
        Assert.Equal("1.2.2", AppVersion.ResolveCurrentVersion("", new Version(1, 2, 2, 0)));
        Assert.Equal("1.3.1", AppVersion.ResolveCurrentVersion("1.3.1+abc", new Version(1, 3, 1, 0)));
    }

    [Fact]
    public void ReleaseVersionFieldsInCsprojAllMatch()
    {
        string? dir = AppContext.BaseDirectory;
        while (dir != null && !File.Exists(Path.Combine(dir, "AirronExile.sln"))) dir = Path.GetDirectoryName(dir);
        Assert.NotNull(dir);
        string csproj = File.ReadAllText(Path.Combine(dir!, "src", "AirronExile", "AirronExile.csproj"));

        string Read(string name)
        {
            var m = System.Text.RegularExpressions.Regex.Match(csproj, $"<{name}>([^<]+)</{name}>");
            Assert.True(m.Success, $"{name} missing");
            return m.Groups[1].Value.Trim();
        }

        string version = Read("Version");
        Assert.True(AppVersion.TryParse(version, out var v));
        Assert.True(AppVersion.TryParse(Read("AssemblyVersion"), out var av));
        Assert.True(AppVersion.TryParse(Read("FileVersion"), out var fv));
        Assert.Equal(v, av);
        Assert.Equal(v, fv);
        Assert.Equal(new Version(1, 4, 0), v);
    }
}

public class UpdateLoopGuardTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "airronexile-guard-tests-" + Guid.NewGuid().ToString("N"));
    private DateTime _now = new(2026, 12, 23, 18, 0, 0, DateTimeKind.Utc);

    private UpdateLoopGuard NewGuard() => new(Path.Combine(_dir, UpdateLoopGuard.StateFileName), utcNow: () => _now);

    public void Dispose()
    {
        try { if (Directory.Exists(_dir)) Directory.Delete(_dir, true); } catch { }
    }

    [Fact]
    public void AllowsFirstAttemptsThenBlocksSameTarget()
    {
        var guard = NewGuard();
        Assert.True(guard.CanAutoUpdate("1.3.0", "v1.3.1", out int n0));
        Assert.Equal(0, n0);

        guard.RecordAttempt("1.3.0", "v1.3.1");
        Assert.True(guard.CanAutoUpdate("1.3.0", "v1.3.1", out int n1));
        Assert.Equal(1, n1);

        guard.RecordAttempt("1.3.0", "v1.3.1");
        Assert.False(guard.CanAutoUpdate("1.3.0", "v1.3.1", out int n2));
        Assert.Equal(2, n2);
    }

    [Fact]
    public void StatePersistsAcrossRelaunches()
    {
        NewGuard().RecordAttempt("1.2.2", "v1.3.0");
        NewGuard().RecordAttempt("1.2.2", "v1.3.0");

        // A brand new guard instance (as after a restart) still sees the earlier attempts.
        Assert.True(File.Exists(Path.Combine(_dir, UpdateLoopGuard.StateFileName)));
        Assert.False(NewGuard().CanAutoUpdate("1.2.2", "v1.3.0", out _));
    }

    [Fact]
    public void SimulatedInfiniteLoopIsStoppedAfterMaxAttempts()
    {
        // Reproduces the v1.3.0 loop: every launch the app thinks it is 1.2.2 and latest is v1.3.0.
        int updates = 0;
        for (int launch = 0; launch < 50; launch++)
        {
            var guard = NewGuard();
            if (guard.CanAutoUpdate("1.2.2", "v1.3.0", out _))
            {
                guard.RecordAttempt("1.2.2", "v1.3.0");
                updates++;
            }
            _now = _now.AddSeconds(20);
        }
        Assert.Equal(UpdateLoopGuard.DefaultMaxAttempts, updates);
    }

    [Fact]
    public void SuccessfulUpdateClearsTheGuard()
    {
        var guard = NewGuard();
        guard.RecordAttempt("1.3.0", "v1.3.1");
        guard.RecordAttempt("1.3.0", "v1.3.1");
        Assert.False(guard.CanAutoUpdate("1.3.0", "v1.3.1", out _));

        // Next launch is really 1.3.1.
        guard.ClearCompleted("1.3.1");
        Assert.True(guard.CanAutoUpdate("1.3.1", "v1.3.2", out _));
        Assert.True(guard.CanAutoUpdate("1.3.1", "v1.3.1", out int n));
        Assert.Equal(0, n);
    }

    [Fact]
    public void RelaunchedButStillOldMarksTargetFailedImmediately()
    {
        var guard = NewGuard();
        guard.RecordAttempt("1.3.0", "v1.3.1");
        // Updater relaunched with --updated-to v1.3.1 but the exe is still 1.3.0.
        guard.MarkFailed("1.3.0", "v1.3.1");
        Assert.False(NewGuard().CanAutoUpdate("1.3.0", "v1.3.1", out _));
    }

    [Fact]
    public void NewerTargetIsNotBlockedByOlderFailures()
    {
        var guard = NewGuard();
        guard.MarkFailed("1.3.0", "v1.3.1");
        Assert.False(guard.CanAutoUpdate("1.3.0", "v1.3.1", out _));
        Assert.True(guard.CanAutoUpdate("1.3.0", "v1.3.2", out _));
    }

    [Fact]
    public void AttemptsExpireAfterWindow()
    {
        var guard = NewGuard();
        guard.RecordAttempt("1.3.0", "v1.3.1");
        guard.RecordAttempt("1.3.0", "v1.3.1");
        Assert.False(guard.CanAutoUpdate("1.3.0", "v1.3.1", out _));

        _now = _now.AddHours(25);
        Assert.True(NewGuard().CanAutoUpdate("1.3.0", "v1.3.1", out int n));
        Assert.Equal(0, n);
    }

    [Fact]
    public void TagFormatDifferencesCountAsSameTarget()
    {
        var guard = NewGuard();
        guard.RecordAttempt("1.3.0", "v1.3.1");
        guard.RecordAttempt("1.3.0", "1.3.1.0");
        Assert.False(guard.CanAutoUpdate("1.3.0", "V1.3.1", out int n));
        Assert.Equal(2, n);
    }

    [Fact]
    public void CorruptStateFileDoesNotCrash()
    {
        Directory.CreateDirectory(_dir);
        File.WriteAllText(Path.Combine(_dir, UpdateLoopGuard.StateFileName), "{not json");
        var guard = NewGuard();
        Assert.True(guard.CanAutoUpdate("1.3.0", "v1.3.1", out _));
        guard.RecordAttempt("1.3.0", "v1.3.1");
        Assert.True(guard.CanAutoUpdate("1.3.0", "v1.3.1", out int n));
        Assert.Equal(1, n);
    }
}

public class UpdateScriptBuilderTests
{
    private static string Script() => UpdateScriptBuilder.Build(
        4321,
        @"C:\Users\Airron\AppData\Local\Temp\AirronExile.update.exe",
        @"C:\Users\Airron\Downloads\AirronExile.exe",
        "v1.3.1",
        new string('a', 64),
        @"C:\Users\Airron\AppData\Local\Temp\AirronExile-update.log");

    [Fact]
    public void ScriptWaitsForTheProcessAndNeverLoopsBackToStart()
    {
        string s = Script();
        Assert.Contains("PID eq 4321", s);
        Assert.Contains(":waitloop", s);
        Assert.Contains(":stilrunning", s);

        // Every goto must target a label, and no goto may jump back to the very beginning.
        var labels = s.Split("\r\n").Where(l => l.StartsWith(":")).Select(l => l[1..].Split(' ')[0]).ToHashSet();
        foreach (var line in s.Split("\r\n"))
        {
            int idx = line.IndexOf("goto ", StringComparison.OrdinalIgnoreCase);
            if (idx < 0) continue;
            string target = line[(idx + 5)..].Trim().Split(' ')[0];
            Assert.Contains(target, labels);
        }
        Assert.DoesNotContain("goto start", s, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void ScriptReplacesVerifiesRelaunchesOnceWithMarkerAndDeletesItself()
    {
        string s = Script();
        Assert.Contains("move /Y \"%STAGED%\" \"%TARGET%\"", s);
        Assert.Contains("certutil -hashfile", s);
        Assert.Contains(new string('a', 64), s);
        Assert.Contains("start \"\" \"%TARGET%\" --updated-to v1.3.1", s);
        Assert.Contains("del /F /Q \"%~f0\"", s);
        Assert.Contains(":restore", s);
        Assert.StartsWith("@echo off\r\n", s);
        Assert.EndsWith("\r\n", s);
    }

    [Fact]
    public void ScriptHasBalancedParenthesesBlocks()
    {
        string s = Script();
        int depth = 0;
        foreach (char c in s)
        {
            if (c == '(') depth++;
            if (c == ')') depth--;
            Assert.True(depth >= 0);
        }
        Assert.Equal(0, depth);
    }

    [Fact]
    public void ScriptWithoutHashSkipsHashCheck()
    {
        string s = UpdateScriptBuilder.Build(1, "a.exe", "b.exe", "1.3.1", "", "log.txt");
        Assert.DoesNotContain("certutil", s);
        Assert.Contains("--updated-to v1.3.1", s);
    }
}
