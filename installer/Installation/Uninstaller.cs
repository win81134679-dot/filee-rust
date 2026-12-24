// Removes Filee Rust:
//  1. "filee-rust.exe --quit" (and filee-lite.exe's, if one is left), as the signed-in user: the shell saves and exits;
//  2. ends what still runs from the install folder (the hosted app\Filee.exe, filee-cli, an engine); a program that
//     can't be ended stops the uninstall here, before anything is deleted;
//  3. removes the shortcut, the "start at sign-in" Run value, the Explorer verb the shell wrote
//     (HKCU\Software\Classes\*\shell\FileeLite), the bundled 7-Zip folder (the weekly update may have changed it),
//     engine-update.disabled, the files of uninstall.json, the install folder and the uninstall entry;
//  4. leaves the user's data alone: %APPDATA%\Filee (settings, presets) and %LOCALAPPDATA%\FileeLite (the shell's state)
//     and the engines Filee downloaded stay, as with the Inno Setup uninstaller.
// A file Windows keeps in use (the running uninstall.exe) is moved out of the folder into the trash folder and
// deleted at the next restart, so the folder itself goes now. A file that can't even be renamed keeps the uninstall
// entry, uninstall.json and uninstall.exe, and the uninstall fails: Filee Rust stays listed in Apps and can be
// uninstalled again, rather than left behind without a way to remove it. Before that, about two seconds in all go to
// waiting for a security scan, which holds a file for a moment.

using Filee.Setup.Platform;

namespace Filee.Setup.Installation;

public sealed class Uninstaller(SetupContext context)
{
    private ISetupRegistry Registry => context.Registry;
    private ISetupSystem System => context.System;
    private SetupLog Log => context.Log;

    /// <summary>How long a program may still be listed after it was ended.</summary>
    private static readonly TimeSpan EndTimeout = TimeSpan.FromSeconds(3);

    private static readonly TimeSpan LockWait = TimeSpan.FromMilliseconds(250);

    /// <summary>
    /// Tries left for locked files, for the whole uninstall and not per file: however many are locked, the wait stays
    /// <see cref="LockWait"/> times this many.
    /// </summary>
    private int _lockAttempts = 8;

    /// <param name="trash">A folder outside the install folder (same volume if possible) for files still in use.</param>
    /// <param name="releaseUninstaller">
    /// Called when only uninstall.exe and the folder are left: the uninstaller that started this one from the install
    /// folder is told it worked and ends, so its uninstall.exe can be deleted (a single-file program loads parts of
    /// itself from its file while it runs: that file must not move away under it).
    /// </param>
    /// <returns>Files and folders that are deleted at the next restart.</returns>
    /// <exception cref="SetupException">A program keeps running or files can't be removed; the uninstall entry stays.</exception>
    public IReadOnlyList<string> Run(string folder, InstallRecord record, string trash,
        IProgress<SetupProgress>? progress = null, Action? releaseUninstaller = null)
    {
        folder = Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder));
        Log.Info($"Uninstalling Filee Rust {record.Version} from {folder} ({record.Scope})");
        var later = new List<string>();
        var stuck = new List<string>();
        progress?.Report(new SetupProgress(SetupStep.Closing, 0));

        foreach (var name in new[] { SetupNames.AppExe, SetupNames.LegacyExe })
        {
            var exe = Path.Combine(folder, name);
            if (File.Exists(exe))
                Log.Info($"{name} --quit: exit code {System.RunAsSignedInUser(exe, "--quit", Installer.QuitTimeout)}");
        }
        foreach (var program in ProgramsLeftIn(folder))
        {
            Log.Info($"Ending {program.Path} ({program.Id})");
            System.Kill(program.Id);
        }
        // From here on Filee Rust would run on from the trash folder with nothing left to remove it.
        if (StaysRunning(folder))
            throw new SetupException("installer.uninstall.still_running", $"A program could not be ended and still runs from {folder}");
        progress?.Report(new SetupProgress(SetupStep.Removing, 0.3));

        var hive = PreviousInstall.HiveOf(record.Scope);
        DeleteFile(Path.Combine(context.Paths.StartMenu(record.Scope), SetupNames.ShortcutName), trash, later, stuck);
        DeleteFile(Path.Combine(context.Paths.StartMenu(record.Scope), SetupNames.LegacyShortcut), trash, later, stuck);
        Registry.DeleteValue(Hive.CurrentUser, SetupNames.RunKey, SetupNames.RunValue);
        Registry.DeleteValue(Hive.CurrentUser, SetupNames.RunKey, SetupNames.LegacyRunValue);
        Registry.DeleteKey(Hive.CurrentUser, SetupNames.ExplorerVerbKey);
        Log.Info("Removed the Run value and the Explorer verb");

        progress?.Report(new SetupProgress(SetupStep.Removing, 0.5));
        FileSwap.DeleteTree(Path.Combine(folder, SetupNames.SevenZipFolder), System, Log);
        var files = record.Files.Concat([SetupNames.EngineUpdateOffFile, SetupNames.LegacyExe])
            .Concat(SetupNames.InnoUninstallerFiles)
            .Where(f => !f.Equals(SetupNames.UninstallerExe, StringComparison.OrdinalIgnoreCase)
                        && !f.Equals(SetupNames.InstallRecordFile, StringComparison.OrdinalIgnoreCase))
            .Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        for (var i = 0; i < files.Count; i++)
        {
            DeleteFile(Path.Combine(folder, files[i]), trash, later, stuck);
            progress?.Report(new SetupProgress(SetupStep.Removing, 0.5 + 0.4 * (i + 1) / files.Count));
        }
        GiveUpOnLockedFiles(stuck, trash, later);
        // Left by an interrupted Setup.
        if (Directory.Exists(folder))
        {
            foreach (var work in Directory.EnumerateDirectories(folder, FileSwap.WorkFolderPrefix + "*"))
                FileSwap.DeleteTree(work, System, Log);
        }

        // Uninstalling again needs the list and the entry, so these go only when nothing stayed behind.
        if (stuck.Count == 0 && !DeleteRecord(folder))
        {
            stuck.Add(InstallRecord.PathIn(folder));
            WaitForLockedFiles(stuck, _ => DeleteRecord(folder));
        }
        if (stuck.Count > 0)
        {
            Log.Error($"Could not remove: {string.Join(", ", stuck)}");
            throw new SetupException("installer.uninstall.files_left", $"Could not remove {stuck.Count} files of Filee Rust", folder);
        }
        Registry.DeleteKey(hive, SetupNames.UninstallKey);
        progress?.Report(new SetupProgress(SetupStep.Removing, 0.95));
        releaseUninstaller?.Invoke();
        DeleteFile(Path.Combine(folder, SetupNames.UninstallerExe), trash, later, stuck);
        GiveUpOnLockedFiles(stuck, trash, later);
        later.AddRange(stuck);
        FileSwap.RemoveEmptyFolders(folder);
        try
        {
            if (Directory.Exists(folder))
                Directory.Delete(folder);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Something that isn't Filee's is still in it (a folder the user chose), or a file is in use.
            Log.Warn($"{folder} stays: {ex.Message}");
            if (Directory.Exists(folder) && !Directory.EnumerateFileSystemEntries(folder).Any())
            {
                System.DeleteAtRestart(folder);
                later.Add(folder);
            }
        }
        progress?.Report(new SetupProgress(SetupStep.Removing, 1));
        Log.Info("Uninstalled");
        return later;
    }

    /// <summary>
    /// The programs that run from the install folder. Not the uninstaller that started this one: it waits for this one
    /// and ends by itself.
    /// </summary>
    private List<RunningProgram> ProgramsLeftIn(string folder) =>
        System.ProgramsIn(folder)
            .Where(p => p.Id != Environment.ProcessId
                        && !Path.GetFileName(p.Path).Equals(SetupNames.UninstallerExe, StringComparison.OrdinalIgnoreCase))
            .ToList();

    /// <summary>Whether something still runs from the install folder after it was ended (it can't be ended).</summary>
    private bool StaysRunning(string folder)
    {
        var deadline = DateTime.UtcNow + EndTimeout;
        while (true)
        {
            var left = ProgramsLeftIn(folder);
            if (left.Count == 0)
                return false;
            if (DateTime.UtcNow >= deadline)
            {
                Log.Error($"Still running: {string.Join(", ", left.Select(p => p.Path))}");
                return true;
            }
            Thread.Sleep(250);
        }
    }

    /// <summary>
    /// Deletes uninstall.json, or leaves it as it is: never at the next restart or under another name, because
    /// uninstalling again after that restart can't do without it.
    /// </summary>
    private bool DeleteRecord(string folder)
    {
        var path = InstallRecord.PathIn(folder);
        try
        {
            if (File.Exists(path))
            {
                File.SetAttributes(path, FileAttributes.Normal);
                File.Delete(path);
            }
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Log.Info($"Locked: {path} ({ex.Message})");
            return false;
        }
    }

    /// <summary>Tries the files in <paramref name="stuck"/> again while tries are left; those that went leave the list.</summary>
    private void WaitForLockedFiles(List<string> stuck, Func<string, bool> remove)
    {
        while (stuck.Count > 0 && _lockAttempts > 0)
        {
            _lockAttempts--;
            Thread.Sleep(LockWait);
            stuck.RemoveAll(path => remove(path));
        }
    }

    /// <summary>
    /// After waiting for them, what is left in <paramref name="stuck"/> counts as left. Windows may still delete those
    /// at the next restart; uninstalling again then finds them gone.
    /// </summary>
    private void GiveUpOnLockedFiles(List<string> stuck, string trash, List<string> later)
    {
        WaitForLockedFiles(stuck, path => RemoveFile(path, trash, later));
        foreach (var path in stuck)
        {
            Log.Warn($"Still locked: {path}");
            System.DeleteAtRestart(path);
        }
    }

    /// <summary>Removes a file (see <see cref="RemoveFile"/>); one that can't even be renamed goes on the <paramref name="stuck"/> list.</summary>
    private void DeleteFile(string path, string trash, List<string> later, List<string> stuck)
    {
        if (!RemoveFile(path, trash, later))
        {
            Log.Info($"Locked: {path}");
            stuck.Add(path);
        }
    }

    /// <summary>
    /// Deletes a file; one in use is moved into <paramref name="trash"/> (or renamed in place) and deleted at the next
    /// restart. False when it can't even be renamed: it is still there under its own name.
    /// </summary>
    private bool RemoveFile(string path, string trash, List<string> later)
    {
        if (!File.Exists(path))
            return true;
        try
        {
            File.SetAttributes(path, FileAttributes.Normal);
            File.Delete(path);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Log.Info($"In use: {path} ({ex.Message})");
        }
        var aside = Path.Combine(trash, $"{Guid.NewGuid():N}-{Path.GetFileName(path)}");
        if (!MoveToTrash(path, aside, trash))
        {
            // Another volume: renaming works only on the same one. Stay in the folder under another name.
            aside = path + "." + Guid.NewGuid().ToString("N")[..8] + ".old";
            try
            {
                File.Move(path, aside);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                return false;
            }
        }
        System.DeleteAtRestart(aside);
        later.Add(aside);
        return true;
    }

    private static bool MoveToTrash(string path, string aside, string trash)
    {
        // Across volumes File.Move copies, and when it can't then delete the original it still succeeds, with the file
        // where it was.
        if (!string.Equals(Path.GetPathRoot(path), Path.GetPathRoot(trash), StringComparison.OrdinalIgnoreCase))
            return false;
        try
        {
            Directory.CreateDirectory(trash);
            File.Move(path, aside);
            return !File.Exists(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }
}
