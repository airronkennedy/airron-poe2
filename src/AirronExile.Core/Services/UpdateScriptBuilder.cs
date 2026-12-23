namespace AirronExile.Core.Services;

/// <summary>
/// Builds the cmd.exe helper that finishes a self-update after AirronExile exits.
/// </summary>
public static class UpdateScriptBuilder
{
    public const string UpdatedToArg = "--updated-to";

    /// <summary>
    /// Builds the cmd.exe helper that waits for this process to exit, replaces the exe, verifies the
    /// replacement, relaunches once, and always deletes itself. It never loops.
    /// </summary>
    public static string Build(int pid, string staged, string currentExe, string latestTag, string expectedSha256, string logPath)
    {
        string tag = AppVersion.NormalizeTag(latestTag);
        string backup = currentExe + ".old";
        var lines = new List<string>
        {
            "@echo off",
            "setlocal EnableExtensions",
            $"set \"TARGET={currentExe}\"",
            $"set \"STAGED={staged}\"",
            $"set \"BACKUP={backup}\"",
            $"set \"LOG={logPath}\"",
            $"echo [%date% %time%] update to {tag} started >> \"%LOG%\"",
            "set /a COUNT=0",
            ":waitloop",
            $"tasklist /FI \"PID eq {pid}\" /NH 2>NUL | findstr /R /C:\"[ ]{pid}[ ]\" >NUL",
            "if errorlevel 1 goto exited",
            "set /a COUNT+=1",
            "if %COUNT% GEQ 90 goto stilrunning",
            "call :sleep 1",
            "goto waitloop",
            ":stilrunning",
            "echo [%date% %time%] AirronExile did not exit within 90 seconds; update cancelled >> \"%LOG%\"",
            "del /F /Q \"%STAGED%\" >NUL 2>&1",
            $"tasklist /FI \"PID eq {pid}\" /NH 2>NUL | findstr /R /C:\"[ ]{pid}[ ]\" >NUL",
            "if not errorlevel 1 goto cleanup",
            "rem It exited right after the timeout: put the previous version back on screen once.",
            $"start \"\" \"%TARGET%\" {UpdatedToArg} {tag}",
            "goto cleanup",
            ":exited",
            "rem Make sure the old exe is no longer locked (single-file host can linger briefly).",
            "set /a LOCKTRY=0",
            ":lockcheck",
            "if not exist \"%TARGET%\" goto doreplace",
            "2>NUL (>>\"%TARGET%\" call ) || goto locked",
            "goto doreplace",
            ":locked",
            "set /a LOCKTRY+=1",
            "if %LOCKTRY% GEQ 30 goto replacefailed_locked",
            "call :sleep 1",
            "goto lockcheck",
            ":doreplace",
            "if exist \"%BACKUP%\" del /F /Q \"%BACKUP%\" >NUL 2>&1",
            "set /a MOVETRY=0",
            ":moveold",
            "if not exist \"%TARGET%\" goto movenew",
            "move /Y \"%TARGET%\" \"%BACKUP%\" >NUL 2>&1",
            "if not errorlevel 1 goto movenew",
            "set /a MOVETRY+=1",
            "if %MOVETRY% GEQ 15 goto replacefailed",
            "call :sleep 1",
            "goto moveold",
            ":movenew",
            "set /a NEWTRY=0",
            ":newloop",
            "move /Y \"%STAGED%\" \"%TARGET%\" >NUL 2>&1",
            "if not errorlevel 1 goto verify",
            "set /a NEWTRY+=1",
            "if %NEWTRY% GEQ 15 goto restore",
            "call :sleep 1",
            "goto newloop",
            ":verify",
        };

        if (!string.IsNullOrWhiteSpace(expectedSha256))
        {
            lines.Add($"for /f \"skip=1 tokens=* delims=\" %%H in ('certutil -hashfile \"%TARGET%\" SHA256 2^>NUL') do if not defined NEWHASH set \"NEWHASH=%%H\"");
            lines.Add("set \"NEWHASH=%NEWHASH: =%\"");
            lines.Add($"if /I not \"%NEWHASH%\"==\"{expectedSha256}\" (");
            lines.Add($"  echo [%date% %time%] replaced exe failed hash check, restoring previous exe >> \"%LOG%\"");
            lines.Add("  del /F /Q \"%TARGET%\" >NUL 2>&1");
            lines.Add("  goto restore");
            lines.Add(")");
        }

        lines.AddRange(new[]
        {
            $"echo [%date% %time%] replaced exe with {tag} >> \"%LOG%\"",
            "if exist \"%BACKUP%\" del /F /Q \"%BACKUP%\" >NUL 2>&1",
            $"start \"\" \"%TARGET%\" {UpdatedToArg} {tag}",
            "goto cleanup",
            ":restore",
            "if exist \"%BACKUP%\" move /Y \"%BACKUP%\" \"%TARGET%\" >NUL 2>&1",
            ":replacefailed",
            $"echo [%date% %time%] could not replace exe; relaunching previous version once >> \"%LOG%\"",
            "del /F /Q \"%STAGED%\" >NUL 2>&1",
            $"start \"\" \"%TARGET%\" {UpdatedToArg} {tag}",
            "goto cleanup",
            ":replacefailed_locked",
            $"echo [%date% %time%] exe stayed locked; update cancelled, relaunching previous version once >> \"%LOG%\"",
            "del /F /Q \"%STAGED%\" >NUL 2>&1",
            $"start \"\" \"%TARGET%\" {UpdatedToArg} {tag}",
            "goto cleanup",
            ":cleanup",
            "del /F /Q \"%~f0\" >NUL 2>&1",
            "exit /b 0",
            ":sleep",
            "timeout /t %1 /nobreak >NUL 2>&1 || ping -n %1 127.0.0.1 >NUL 2>&1",
            "exit /b 0"
        });

        return string.Join("\r\n", lines) + "\r\n";
    }
}
