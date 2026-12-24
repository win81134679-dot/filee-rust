// The uninstaller's steps: administrator rights first, then the copy; where the copy goes and what it is told; and
// which folders an elevated uninstaller may work on. Nothing is started, and the registry is in memory.
// Partly adapted from upstream Filee's tests/Filee.Setup.Tests/UninstallCopyTests.cs (MIT, Filee contributors).

using Filee.Setup;
using Filee.Setup.Installation;
using Filee.Setup.Platform;
using Xunit;

namespace FileeRust.Setup.Tests;

public sealed class UninstallCopyTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "FileeRustUninstallCopy-" + Guid.NewGuid().ToString("N")[..8]);

    public UninstallCopyTests() => Directory.CreateDirectory(_root);

    public void Dispose()
    {
        try
        {
            Directory.Delete(_root, recursive: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
    }

    private string Uninstaller()
    {
        var exe = Path.Combine(_root, "Filee Rust", "uninstall.exe");
        Directory.CreateDirectory(Path.GetDirectoryName(exe)!);
        File.WriteAllText(exe, "uninstaller");
        return exe;
    }

    [Fact]
    public void WithoutAdministratorRightsTheCopyGoesToANewFolderInTheUsersTemp()
    {
        var paths = SetupPaths.Sandbox(Path.Combine(_root, "pc"));
        var exe = Uninstaller();

        var copy = Program.CopyUninstaller(exe, paths, elevated: false);

        var folder = Path.GetDirectoryName(copy)!;
        Assert.Equal(paths.Temp, Path.GetDirectoryName(folder));
        // Phase 2 knows it runs from a copy by this name.
        Assert.StartsWith(Program.CopyFolderPrefix, Path.GetFileName(folder));
        Assert.Equal("uninstall.exe", Path.GetFileName(copy));
        Assert.Equal("uninstaller", File.ReadAllText(copy));
        Assert.NotEqual(folder, Path.GetDirectoryName(Program.CopyUninstaller(exe, paths, elevated: false)));
    }

    private const string Folder = @"D:\Apps\Filee Rust";
    private static readonly string[] Parents = [@"C:\Windows\Temp", @"C:\ProgramData"];

    [Theory]
    // For this user: copy, then run from the copy. No administrator rights are ever asked for.
    [InlineData(@"D:\Apps\Filee Rust\uninstall.exe", 0, false, UninstallStep.Copy)]
    [InlineData(@"C:\Users\a\AppData\Local\Temp\Filee-Uninstall-1\uninstall.exe", 1, false, UninstallStep.Run)]
    // For all users: administrator rights first, for the file in the install folder; the elevated one makes the copy.
    [InlineData(@"D:\Apps\Filee Rust\uninstall.exe", 0, true, UninstallStep.Elevate)]
    [InlineData(@"D:\Apps\Filee Rust\uninstall.exe", 1, false, UninstallStep.Copy)]
    [InlineData(@"C:\Windows\Temp\Filee-Uninstall-1\uninstall.exe", 2, false, UninstallStep.Run)]
    // An install folder the user can change: the elevated one runs from a copy of its own (ElevatedCopy) and still
    // has the first phase to do.
    [InlineData(@"C:\Windows\Temp\Filee-Setup-1\uninstall.exe", 1, false, UninstallStep.Copy)]
    // "Setup.exe /UNINSTALL /DIR=…" from somewhere else, with no uninstaller waiting.
    [InlineData(@"C:\Users\a\Downloads\Setup.exe", 0, true, UninstallStep.Elevate)]
    [InlineData(@"C:\Windows\Temp\Filee-Setup-1\Setup.exe", 0, false, UninstallStep.Run)]
    public void TheStepFollowsFromWhereItRunsAndWhoWaits(string exe, int waiting, bool needsAdmin, UninstallStep step) =>
        Assert.Equal(step, Program.UninstallStepFor(exe, Folder, Parents, waiting, needsAdmin));

    [Fact]
    public void TheElevatedUninstallerIsToldTheFolderAndWhoWaits()
    {
        string[] args = ["/SILENT", "/DIR=old", "/FIRSTPHASE=9", "/LANG=ko"];

        var options = SetupOptions.Parse(Program.ElevatedUninstallArgs(args, Folder, 12));

        Assert.Equal(Folder, options.Directory);
        Assert.Equal([12], options.FirstPhase);
        Assert.Equal("ko", options.Language);
        Assert.Equal(SetupUi.Silent, options.Ui);
    }

    [Fact]
    public void TheCopyWaitsForEveryUninstallerInTheInstallFolder()
    {
        string[] args = ["/SILENT", "/DIR=old", "/LOG=old.log", "/FIRSTPHASE=9", "/UNINSTALL", "/LANG=ko"];

        var child = Program.SecondPhaseArgs(args, @"C:\Program Files\Filee Rust", @"C:\Users\a b\Temp\u.log", [12, 34]).ToArray();

        Assert.Equal(["/SILENT", "/LANG=ko", "/UNINSTALL", @"/DIR=C:\Program Files\Filee Rust", @"/LOG=C:\Users\a b\Temp\u.log", "/FIRSTPHASE=12,34"], child);
        Assert.Equal([12, 34], SetupOptions.Parse(child).FirstPhase);
    }

    [Theory]
    [InlineData("/FIRSTPHASE=")]
    [InlineData("/FIRSTPHASE=12,x")]
    [InlineData("/FIRSTPHASE=12,,3")]
    public void AListThatIsNotAllProcessNumbersIsNotTaken(string argument) =>
        Assert.Empty(SetupOptions.Parse([argument]).FirstPhase);

    private static MemoryRegistry Registered(Hive hive, string location)
    {
        var registry = new MemoryRegistry();
        registry.SetString(hive, SetupNames.UninstallKey, "InstallLocation", location);
        return registry;
    }

    [Fact]
    public void WithoutAdministratorRightsAnyFolderWithARecordIsUninstalledAsBefore() =>
        Assert.Equal(UninstallCheck.Ok, Program.CheckUninstallFolder(new MemoryRegistry(), Folder, elevated: false, byPrompt: false));

    [Theory]
    [InlineData(@"D:\Apps\Filee Rust\")]
    [InlineData("\"D:\\apps\\filee rust\"")]
    public void AnElevatedUninstallerTakesTheFolderRegisteredForAllUsers(string location) =>
        Assert.Equal(UninstallCheck.Ok, Program.CheckUninstallFolder(Registered(Hive.LocalMachine, location), Folder, elevated: true, byPrompt: true));

    [Theory]
    [InlineData(@"C:\Windows\System32")]
    [InlineData(@"D:\Apps\Filee Rust\app")]
    [InlineData(@"D:\Apps")]
    public void AnElevatedUninstallerTakesNoOtherFolder(string asked)
    {
        var registry = Registered(Hive.LocalMachine, Folder);
        Assert.Equal(UninstallCheck.NotInstalled, Program.CheckUninstallFolder(registry, asked, elevated: true, byPrompt: true));
        Assert.Equal(UninstallCheck.NotInstalled, Program.CheckUninstallFolder(registry, asked, elevated: true, byPrompt: false));
        Assert.Equal(UninstallCheck.NotInstalled, Program.CheckUninstallFolder(new MemoryRegistry(), asked, elevated: true, byPrompt: true));
    }

    [Fact]
    public void WhatOnlyThisUsersRegistryNamesIsNotEnoughAfterAPrompt()
    {
        // Any program of the user's can write HKCU, then ask for administrator rights with /DIR of its choosing.
        var registry = Registered(Hive.CurrentUser, @"C:\ProgramData");
        Assert.Equal(UninstallCheck.WithoutAdministrator, Program.CheckUninstallFolder(registry, @"C:\ProgramData", elevated: true, byPrompt: true));
        // With UAC off everything the user runs has these rights already: an install for one user still uninstalls.
        Assert.Equal(UninstallCheck.Ok, Program.CheckUninstallFolder(registry, @"C:\ProgramData", elevated: true, byPrompt: false));
    }
}
