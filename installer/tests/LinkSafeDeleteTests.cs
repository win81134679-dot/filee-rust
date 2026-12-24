// Setup may run elevated and delete inside folders the user can change. A junction there (which any user can make)
// must never take a delete outside the folder. The junctions here are real ones, made with mklink /J.
// Adapted from upstream Filee's tests/Filee.Setup.Tests/LinkSafeDeleteTests.cs (MIT, Filee contributors).

using System.Diagnostics;
using Filee.Setup;
using Filee.Setup.Installation;
using Filee.Setup.Platform;
using Xunit;

namespace FileeRust.Setup.Tests;

public sealed class LinkSafeDeleteTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "FileeRustLinks-" + Guid.NewGuid().ToString("N")[..8]);

    private string Sub(string relative) => Path.Combine(_root, relative);

    private string Write(string relative, string content = "x")
    {
        var path = Sub(relative);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, content);
        return path;
    }

    private readonly List<string> _junctions = [];

    private void Junction(string link, string target)
    {
        _junctions.Add(link);
        Directory.CreateDirectory(Path.GetDirectoryName(link)!);
        var start = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "cmd.exe"), $"/c mklink /J \"{link}\" \"{target}\"")
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        using var process = Process.Start(start)!;
        process.WaitForExit();
        Assert.True(Directory.Exists(link), $"mklink /J failed: {process.StandardError.ReadToEnd()}");
    }

    public void Dispose()
    {
        // The links themselves first: a recursive delete stumbles over a junction.
        foreach (var link in _junctions.Where(Directory.Exists))
            Directory.Delete(link);
        try
        {
            Directory.Delete(_root, recursive: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
    }

    private static void Delete(string folder, ISetupSystem system, bool elevated) =>
        FileSwap.DeleteTree(folder, system, new SetupLog(null), userFolder: false, elevated);

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void AJunctionInsideTheTreeGoesButWhatItPointsToStays(bool elevated)
    {
        var outside = Write(@"outside\canary.txt", "keep");
        Write(@"tree\a.txt");
        Write(@"tree\sub\b.txt");
        Junction(Sub(@"tree\sub\link"), Sub("outside"));
        var system = new FakeSystem();

        Delete(Sub("tree"), system, elevated);

        Assert.False(Directory.Exists(Sub("tree")));
        Assert.Equal("keep", File.ReadAllText(outside));
        Assert.Empty(system.AtRestart);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void AFolderThatIsAJunctionLosesOnlyTheJunction(bool elevated)
    {
        var outside = Write(@"outside\canary.txt", "keep");
        Junction(Sub("tree"), Sub("outside"));

        Delete(Sub("tree"), new FakeSystem(), elevated);

        Assert.False(Path.Exists(Sub("tree")));
        Assert.Equal("keep", File.ReadAllText(outside));
    }

    [Fact]
    public void AnElevatedSetupDeletesNothingInAFolderReachedThroughAJunction()
    {
        var outside = Write(@"outside\current\canary.txt", "keep");
        Junction(Sub("root"), Sub("outside"));

        Delete(Sub(@"root\current"), new FakeSystem(), elevated: true);

        Assert.Equal("keep", File.ReadAllText(outside));
    }

    [Fact]
    public void WithoutAdministratorRightsAFolderReachedThroughAJunctionIsDeletedAsBefore()
    {
        Write(@"elsewhere\current\file.txt");
        Junction(Sub("root"), Sub("elsewhere"));

        Delete(Sub(@"root\current"), new FakeSystem(), elevated: false);

        Assert.False(Directory.Exists(Sub(@"elsewhere\current")));
        Assert.True(Directory.Exists(Sub("root")));
    }

    [Fact]
    public void AFileWhoseFolderWasSwappedForAJunctionIsNotDeleted()
    {
        var root = LinkSafeDelete.RealFolder(Directory.CreateDirectory(Sub("tree")).FullName)!;
        var outside = Write(@"outside\canary.txt", "keep");
        // As if a folder inside the tree was swapped for a junction after the tree was checked.
        Junction(Sub(@"tree\sub"), Sub("outside"));

        Assert.Equal(LinkSafeDelete.Outcome.Outside, LinkSafeDelete.Entry(Sub(@"tree\sub\canary.txt"), root));
        Assert.Equal("keep", File.ReadAllText(outside));
        Assert.Equal(LinkSafeDelete.Outcome.Deleted, LinkSafeDelete.Entry(Sub(@"tree\sub"), root));
        Assert.True(File.Exists(outside));
    }

    [Fact]
    public void ReadOnlyFilesGoAndAFileInUseWaitsForTheRestart()
    {
        File.SetAttributes(Write(@"tree\read-only.txt"), FileAttributes.ReadOnly);
        var busy = Write(@"tree\busy.txt");
        var system = new FakeSystem();
        using (new FileStream(busy, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            Delete(Sub("tree"), system, elevated: false);
            Assert.False(File.Exists(Sub(@"tree\read-only.txt")));
            Assert.Contains(system.AtRestart, p => p.EndsWith(@"tree\busy.txt", StringComparison.OrdinalIgnoreCase));
        }
    }

    [Fact]
    public void AnUpdateOfAnInstallBehindAJunctionLeavesNoWorkFolders()
    {
        if (NativeMethods.IsElevated())
            return; // an elevated Setup leaves a folder behind a junction alone
        using var m = new Machine();
        Directory.CreateDirectory(Path.Combine(m.Root, "moved"));
        Junction(m.Paths.UserPrograms, Path.Combine(m.Root, "moved"));

        Assert.True(m.Install().Succeeded);
        var previous = PreviousInstall.Find(m.Registry, InstallScope.User)!;
        Assert.True(m.Install(new SetupTasks(true, false, true, []), previous).Succeeded);

        Assert.Empty(Directory.GetDirectories(m.Folder, FileSwap.WorkFolderPrefix + "*"));
        Assert.False(Directory.Exists(Path.Combine(m.Folder, "app", "engines", "7zip")));
        Directory.Delete(m.Paths.UserPrograms); // the junction, before the scratch folder goes
    }
}
