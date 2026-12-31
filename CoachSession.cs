using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Nodes;

sealed class CoachSession(string settingsPath, string recoveryPath, Func<bool> coachRunning)
{
    record Backup(bool HadPath, JsonNode? Original, string Generated, Guid Id = default, bool Isolated = false);
    Process? launched;

    string Profile => Path.Combine(Path.GetDirectoryName(recoveryPath)!, "coach-session");
    string SessionFile => Path.Combine(Profile, Path.GetFileName(Path.GetDirectoryName(settingsPath))!, "settings.json");
    public bool Pending => File.Exists(recoveryPath) || File.Exists(SessionFile) || launched != null;
    public bool HasProcess => launched != null;
    public int? ExitCode => launched is { HasExited: true } ? launched.ExitCode : null;

    // A launch or recovery must finish before another window can act on its backup.
    FileStream LockSession() => new(recoveryPath + ".lock", FileMode.OpenOrCreate,
        FileAccess.ReadWrite, FileShare.None);


    public static string FindExecutable(string home)
    {
        if (OperatingSystem.IsLinux())
        {
            var games = Path.Combine(home, "Games");
            if (Directory.Exists(games))
                return Directory.GetFiles(games, "MTGACoachOpen*.AppImage")
                    .OrderByDescending(File.GetLastWriteTimeUtc).FirstOrDefault() ?? "";
        }
        if (OperatingSystem.IsMacOS())
            return "/Applications/MTGACoachOpen.app/Contents/MacOS/MTGACoachOpen";
        return "";
    }

    public bool IsRunning()
    {
        if (launched is { HasExited: false }) return true;
        return coachRunning();
    }

    public static bool DesktopRunning()
    {
        // An AppImage may spawn a separate desktop process.
        foreach (var process in Process.GetProcesses())
        {
            using (process)
            {
                try
                {
                    if (process.ProcessName.StartsWith("MTGACoach", StringComparison.OrdinalIgnoreCase))
                        return true;
                }
                catch (InvalidOperationException) { } // Process exited during enumeration.
            }
        }
        return false;
    }

    public void Launch(string executable, string log, bool watch = true)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(recoveryPath)!);
        using var guard = LockSession();
        if (Pending) throw new IOException("Restore the previous Coach path first.");
        if (!File.Exists(executable)) throw new FileNotFoundException("Choose the MTGA Coach executable.");
        if (IsRunning()) throw new IOException("Close MTGA Coach before launching it for Forge.");
        var settings = ReadSettings();
        // The real Arena profile is read-only throughout the Forge session.
        var backup = new Backup(false, null, log, Guid.NewGuid(), true);
        WriteJson(recoveryPath, backup, false);
        try
        {
            ForgeCards.Prepare(Profile);
            if (watch) StartWatcher(backup.Id);
            if (OperatingSystem.IsWindows()) Directory.CreateDirectory(Path.GetDirectoryName(SessionFile)!);
            else Directory.CreateDirectory(Path.GetDirectoryName(SessionFile)!,
                UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            settings["log_path"] = log;
            settings["mtga_install_dir"] = ForgeCards.DatabaseRoot(Profile);
            settings["overlay_only_when_mtga_active"] = false;
            WriteJson(SessionFile, settings, false);
            var info = new ProcessStartInfo(executable) { UseShellExecute = false };
            // Coach uses Python Path.home() for its configuration directory.
            info.Environment["HOME"] = Profile;
            info.Environment["USERPROFILE"] = Profile;
            launched = Process.Start(info)
                ?? throw new IOException("Could not start MTGA Coach.");
        }
        catch (Exception launchError)
        {
            try { RestoreLocked(backup); }
            catch (Exception restoreError)
            {
                throw new IOException($"Launch failed. {launchError.Message} Restore failed. {restoreError.Message}");
            }
            throw;
        }
    }

    void StartWatcher(Guid id)
    {
        var info = new ProcessStartInfo(Environment.ProcessPath!) { UseShellExecute = false };
        if (Path.GetFileNameWithoutExtension(info.FileName).Equals("dotnet", StringComparison.OrdinalIgnoreCase))
            info.ArgumentList.Add(typeof(CoachSession).Assembly.Location);
        info.ArgumentList.Add("--watch-coach");
        info.ArgumentList.Add(Environment.ProcessId.ToString());
        info.ArgumentList.Add(id.ToString());
        using var watcher = Process.Start(info) ?? throw new IOException("Unable to start Coach recovery monitor.");
    }

    public static CoachSession Create(string root) => new(
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".mtgacoach-open", "settings.json"),
        Path.Combine(root, "coach-path-backup.json"), DesktopRunning);

    public void Watch(int parentId, Guid id)
    {
        try { WatchSession(parentId,id); }
        catch (FileNotFoundException) when (!Pending) { }
    }

    void WatchSession(int parentId, Guid id)
    {
        try
        {
            using var parent = Process.GetProcessById(parentId);
            while (!parent.WaitForExit(2000))
                if (!Pending || ReadBackup().Id != id) return;
        }
        catch (ArgumentException) { } // Parent already exited.
        while (Pending && ReadBackup().Id == id && IsRunning()) Thread.Sleep(2000);
        Restore(id);
    }

    Backup ReadBackup()
    {
        var backup = JsonSerializer.Deserialize<Backup>(File.ReadAllText(recoveryPath));
        if (backup == null || string.IsNullOrEmpty(backup.Generated))
            throw new InvalidDataException("Invalid backup in " + recoveryPath);
        return backup;
    }

    public void Restore(Guid? expected = null)
    {
        if (!Pending) return;
        using var guard = LockSession();
        if (!Pending) return;
        if (!File.Exists(recoveryPath) && File.Exists(SessionFile))
        {
            if (IsRunning()) throw new IOException("Wait for Coach to close before cleaning up its profile.");
            File.Delete(SessionFile);
            return;
        }
        var backup = ReadBackup();
        if (expected.HasValue && backup.Id != expected) return;
        if (IsRunning()) throw new IOException("Wait for MTGA Coach to exit before restoring.");
        RestoreLocked(backup);
    }

    void RestoreLocked(Backup backup)
    {
        if (backup.Isolated)
        {
            ForgeCards.End();
            File.Delete(SessionFile);
        }
        else RestoreLegacy(backup);
        File.Delete(recoveryPath);
        launched?.Dispose();
        launched = null;
    }

    void RestoreLegacy(Backup backup)
    {
        var settings = ReadSettings();
        if (JsonNode.DeepEquals(settings["log_path"], JsonValue.Create(backup.Generated)))
        {
            if (backup.HadPath) settings["log_path"] = backup.Original;
            else settings.Remove("log_path");
            WriteJson(settingsPath, settings, true);
        }

    }

    JsonObject ReadSettings()
    {
        if (!File.Exists(settingsPath) && Directory.Exists(Path.GetDirectoryName(settingsPath)))
            throw new FileNotFoundException("Run MTGA Coach once to create " + settingsPath);
        return JsonNode.Parse(File.ReadAllText(settingsPath)) as JsonObject
            ?? throw new InvalidDataException("Expected a JSON object in " + settingsPath);
    }

    public static void WriteJson<T>(string path, T data, bool overwrite)
    {
        string temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            var options = new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.Write };
            if (!OperatingSystem.IsWindows())
                options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
            using (var stream = new FileStream(temp, options))
            {
                JsonSerializer.Serialize(stream, data, new JsonSerializerOptions { WriteIndented = true });
                stream.Flush(true);
            }
            if (File.Exists(path) && new FileInfo(path).LinkTarget != null)
                throw new IOException($"Cannot replace a linked settings file. {path}");
            if (overwrite && File.Exists(path) && new FileInfo(path).IsReadOnly)
                throw new UnauthorizedAccessException($"Read-only settings file. {path}");
            File.Move(temp, path, overwrite);
        }
        finally { if (File.Exists(temp)) File.Delete(temp); }
    }
}
