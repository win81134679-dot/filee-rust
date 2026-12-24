// What an elevated Setup starts at the end goes to the signed-in user, or is not started. Nothing is started here.

using Filee.Setup;
using Filee.Setup.Installation;
using Filee.Setup.Platform;
using Xunit;

namespace FileeRust.Setup.Tests;

public class StartAllTests
{
    private static readonly LaunchRequest Shell = new(@"C:\x\filee-rust.exe", "--background");

    private static (int Direct, int AsUser, IReadOnlyList<string> Lines) Start(bool elevated, bool userStarts, bool lastResort)
    {
        int direct = 0, asUser = 0;
        var log = new SetupLog(null);
        Program.StartAll([Shell], null, log, elevated,
            _ =>
            {
                asUser++;
                return userStarts ? null : "no Explorer desktop";
            },
            _ => direct++, lastResort);
        return (direct, asUser, log.Lines);
    }

    [Fact]
    public void WithoutAdministratorRightsProgramsStartDirectly()
    {
        var (direct, asUser, _) = Start(elevated: false, userStarts: false, lastResort: false);
        Assert.Equal((1, 0), (direct, asUser));
    }

    [Fact]
    public void AnElevatedSetupStartsThemAsTheSignedInUser()
    {
        var (direct, asUser, _) = Start(elevated: true, userStarts: true, lastResort: false);
        Assert.Equal((0, 1), (direct, asUser));
    }

    [Fact]
    public void AnElevatedSetupNeverStartsThemWithItsOwnRights()
    {
        var (direct, asUser, lines) = Start(elevated: true, userStarts: false, lastResort: false);
        Assert.Equal((0, 1), (direct, asUser));
        Assert.Contains(lines, l => l.Contains("no Explorer desktop", StringComparison.Ordinal));
    }

    [Fact]
    public void AfterASelfUpdateWithNobodyWaitingTheShellStillComesBack() =>
        Assert.Equal(1, Start(elevated: true, userStarts: false, lastResort: true).Direct);

    [Theory]
    // The shell itself ran with administrator rights: nobody unelevated waits for this Setup.
    [InlineData("/VERYSILENT /SELFUPDATE=1", true)]
    // Asked for by an unelevated Setup, which starts the shell itself when this one is done.
    [InlineData(@"/VERYSILENT /SELFUPDATE=1 /LAUNCHFILE=C:\x.launch", false)]
    [InlineData("/VERYSILENT", false)]
    public void OnlyThatCaseMayFallBack(string commandLine, bool mayFallBack) =>
        Assert.Equal(mayFallBack, Program.MayRestartWithOwnRights(SetupOptions.Parse(commandLine.Split(' '))));
}
