// A program that can't be ended, or a file that can't be deleted or renamed, keeps Filee Rust listed in Apps with
// what it takes to uninstall it again.

using Filee.Setup;
using Filee.Setup.Installation;
using Filee.Setup.Platform;
using Xunit;

namespace FileeRust.Setup.Tests;

public class UninstallerTests
{
    private static (Machine Machine, InstallRecord Record) Installed()
    {
        var m = new Machine();
        Assert.True(m.Install().Succeeded);
        return (m, InstallRecord.Read(m.Folder)!);
    }

    private static void Uninstall(Machine m, InstallRecord record, Action? release = null) =>
        new Uninstaller(m.Context).Run(m.Folder, record, Path.Combine(m.Root, "trash"), releaseUninstaller: release);

    private static string[] Files(Machine m) => Directory.GetFiles(m.Folder, "*", SearchOption.AllDirectories);

    [Fact]
    public void AProgramThatCantBeEndedStopsTheUninstallBeforeAnythingIsDeleted()
    {
        var (m, record) = Installed();
        using var _ = m;
        var files = Files(m);
        m.System.Running.Add(new RunningProgram(1234, Path.Combine(m.Folder, "app", "Filee.exe")));
        m.System.CantBeEnded = true;

        var error = Assert.Throws<SetupException>(() => Uninstall(m, record));

        Assert.Equal("installer.uninstall.still_running", error.TextKey);
        Assert.Equal([1234], m.System.Killed);
        Assert.Equal(files, Files(m));
        Assert.True(m.Registry.KeyExists(Hive.CurrentUser, SetupNames.UninstallKey));
        Assert.NotNull(m.Registry.Get(Hive.CurrentUser, SetupNames.RunKey, SetupNames.RunValue));
    }

    [Fact]
    public void EndedProgramsAndTheWaitingUninstallerDontStopIt()
    {
        var (m, record) = Installed();
        using var _ = m;
        m.System.Running.Add(new RunningProgram(1234, Path.Combine(m.Folder, "app", "Filee.exe")));
        m.System.Running.Add(new RunningProgram(5678, Path.Combine(m.Folder, "uninstall.exe")));

        Uninstall(m, record);

        Assert.Equal([1234], m.System.Killed);
        Assert.False(Directory.Exists(m.Folder));
    }

    [Theory]
    [InlineData("README.txt")]
    [InlineData("uninstall.json")]
    public void AFileThatStaysKeepsTheEntryAndASecondTryRemovesIt(string file)
    {
        var (m, record) = Installed();
        using var _ = m;
        var path = Path.Combine(m.Folder, file);
        var released = false;
        // Locked with no sharing at all: it can't be deleted or moved, as when security software refuses.
        using (new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            var error = Assert.Throws<SetupException>(() => Uninstall(m, record, () => released = true));
            Assert.Equal("installer.uninstall.files_left", error.TextKey);
            Assert.Equal([m.Folder], error.Arguments);
        }

        Assert.False(released);
        Assert.True(m.Registry.KeyExists(Hive.CurrentUser, SetupNames.UninstallKey));
        Assert.True(File.Exists(Path.Combine(m.Folder, "uninstall.exe")));
        Assert.NotNull(InstallRecord.Read(m.Folder));
        // The list is what a later try reads: it is never scheduled for deletion.
        Assert.DoesNotContain(InstallRecord.PathIn(m.Folder), m.System.AtRestart);

        Uninstall(m, InstallRecord.Read(m.Folder)!);

        Assert.False(m.Registry.KeyExists(Hive.CurrentUser, SetupNames.UninstallKey));
        Assert.False(Directory.Exists(m.Folder));
    }

    [Theory]
    [InlineData("README.txt")]
    [InlineData("uninstall.json")]
    public void AFileAScanHoldsForAMomentDoesNotFailTheUninstall(string file)
    {
        var (m, record) = Installed();
        using var _ = m;
        var path = Path.Combine(m.Folder, file);
        var held = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.None);
        // Lets go once the uninstall has found it locked; its own thread, and it follows the log rather than a clock.
        var scan = new Thread(() =>
        {
            var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(30);
            while (DateTime.UtcNow < deadline && !m.Log.Lines.Any(l => l.Contains($"Locked: {path}", StringComparison.Ordinal)))
                Thread.Sleep(5);
            held.Dispose();
        })
        { IsBackground = true };
        scan.Start();

        Uninstall(m, record);
        scan.Join();

        Assert.False(m.Registry.KeyExists(Hive.CurrentUser, SetupNames.UninstallKey));
        Assert.False(Directory.Exists(m.Folder));
    }

    [Fact]
    public void TheNewMessagesNameFileeRustInBothLanguages()
    {
        foreach (var language in new[] { "en", "zh-TW", "ja" })
        {
            var texts = new SetupTexts(language);
            foreach (var key in new[] { "installer.uninstall.still_running", "installer.uninstall.files_left" })
                Assert.Contains("Filee Rust", texts[key]);
        }
    }
}
