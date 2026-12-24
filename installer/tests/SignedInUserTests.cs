// An elevated Setup never runs a program from a folder the user can change with its own rights: "--quit" goes to the
// signed-in user, and nothing is run when that isn't possible. Nothing is started here.

using Filee.Setup;
using Filee.Setup.Installation;
using Filee.Setup.Platform;
using Xunit;

namespace FileeRust.Setup.Tests;

public class SignedInUserTests
{
    /// <summary>The real system with its two ways of starting a program recorded instead.</summary>
    private sealed class Recording(bool elevated, bool shellStarts) : WindowsSetupSystem(new SetupLog(null))
    {
        public int Direct { get; private set; }
        public int AsShellUser { get; private set; }

        protected override bool Elevated => elevated;

        public override int RunAndWait(string executable, string arguments, TimeSpan timeout)
        {
            Direct++;
            return 7;
        }

        protected override bool TryRunAsShellUser(string executable, string arguments, TimeSpan timeout, out int exitCode, out string? error)
        {
            AsShellUser++;
            exitCode = shellStarts ? 3 : -1;
            error = shellStarts ? null : "no Explorer desktop";
            return shellStarts;
        }
    }

    [Theory]
    [InlineData(false, true, 7, 1, 0)] // no administrator rights: run as before
    [InlineData(true, true, 3, 0, 1)] // elevated: with Explorer's token only
    [InlineData(true, false, -1, 0, 1)] // and no fallback to Setup's rights
    public void TheProgramNeverGetsSetupsRights(bool elevated, bool shellStarts, int exitCode, int direct, int asShellUser)
    {
        var program = Path.Combine(Path.GetTempPath(), "FileeRustProgram-" + Guid.NewGuid().ToString("N")[..8] + ".exe");
        File.WriteAllText(program, "MZ");
        try
        {
            var system = new Recording(elevated, shellStarts);
            Assert.Equal(exitCode, system.RunAsSignedInUser(program, "--quit", TimeSpan.FromSeconds(1)));
            Assert.Equal(direct, system.Direct);
            Assert.Equal(asShellUser, system.AsShellUser);
        }
        finally
        {
            File.Delete(program);
        }
    }

    [Fact]
    public void EveryQuitOfAnInstallAndAnUninstallGoesToTheSignedInUser()
    {
        using var m = new Machine();
        // The original Filee named by this user's registry only, which any program of theirs can write.
        var original = Path.Combine(m.Root, "OriginalFilee");
        Directory.CreateDirectory(original);
        File.WriteAllText(Path.Combine(original, "Filee.exe"), "orig");
        m.Registry.SetString(Hive.CurrentUser, SetupNames.OriginalFileeKey, "InstallLocation", original);

        Assert.True(m.Install().Succeeded);
        Assert.True(m.Install(previous: PreviousInstall.Find(m.Registry, InstallScope.User)).Succeeded);
        new Uninstaller(m.Context).Run(m.Folder, InstallRecord.Read(m.Folder)!, Path.Combine(m.Root, "trash"));

        Assert.Contains(m.System.RanAsUser, r => r.Exe == Path.Combine(original, "Filee.exe"));
        Assert.Contains(m.System.RanAsUser, r => r.Exe == Path.Combine(m.Folder, "filee-rust.exe"));
        Assert.Equal(m.System.Ran, m.System.RanAsUser);
    }
}
