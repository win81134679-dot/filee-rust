// What earlier runs left of Setup's own copies of Skia and HarfBuzz, what of it a later run deletes, and the rights
// of the folder an elevated Setup writes them into.
// Adapted from upstream Filee's tests/Filee.Setup.Tests/NativeLibrariesTests.cs (MIT, Filee contributors).

using Filee.Setup;
using Filee.Setup.Platform;
using Xunit;

namespace FileeRust.Setup.Tests;

public sealed class NativeLibrariesTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "FileeRustNative-" + Guid.NewGuid().ToString("N")[..8]);

    public NativeLibrariesTests() => Directory.CreateDirectory(_root);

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

    private string Folder(string name, TimeSpan age, string? extra = null)
    {
        var folder = Path.Combine(_root, NativeLibraries.FolderPrefix + name);
        Directory.CreateDirectory(folder);
        foreach (var library in NativeLibraries.Carried)
            File.WriteAllText(Path.Combine(folder, library + ".dll"), "x");
        if (extra is not null)
            File.WriteAllText(Path.Combine(folder, extra), "x");
        Directory.SetCreationTimeUtc(folder, DateTime.UtcNow - age);
        return folder;
    }

    [Fact]
    public void ABuildCarriesNoLibrariesOfItsOwn()
    {
        // Only the publish embeds them (FileeRust.Setup.csproj); a build finds them next to it, like the tests do.
        Assert.False(NativeLibraries.AreCarried);
    }

    [Fact]
    public void OldFoldersGoAndNewOnesStay()
    {
        var old = Folder("old", TimeSpan.FromHours(2));
        var recent = Folder("recent", TimeSpan.Zero);

        NativeLibraries.RemoveOld(_root, elevated: false, new SetupLog(null));

        Assert.False(Directory.Exists(old));
        // Possibly another Setup's, still writing its libraries.
        Assert.True(File.Exists(Path.Combine(recent, "libSkiaSharp.dll")));
    }

    [Fact]
    public void OnlyTheFilesSetupWritesAreDeleted()
    {
        var old = Folder("old", TimeSpan.FromHours(2), extra: "notes.txt");

        NativeLibraries.RemoveOld(_root, elevated: false, new SetupLog(null));

        Assert.False(File.Exists(Path.Combine(old, "libSkiaSharp.dll")));
        Assert.True(File.Exists(Path.Combine(old, "notes.txt")));
    }

    [Fact]
    public void WithAdministratorRightsAFolderAUserMadeStays()
    {
        if (NativeMethods.IsElevated())
            return; // needs a folder owned by a standard user
        var old = Folder("old", TimeSpan.FromHours(2));

        NativeLibraries.RemoveOld(_root, elevated: true, new SetupLog(null));

        Assert.True(File.Exists(Path.Combine(old, "libSkiaSharp.dll")));
    }

    [Fact]
    public void WithoutAdministratorRightsNothingCanBePutIntoTheElevatedFolder()
    {
        if (NativeMethods.IsElevated())
            return; // the rights let administrators do anything
        var folder = Path.Combine(_root, "admin-only");
        NativeMethods.CreateNewFolder(folder, Program.AdminOnlyFolder);
        try
        {
            Assert.Throws<UnauthorizedAccessException>(() => File.WriteAllText(Path.Combine(folder, "libSkiaSharp.dll"), "planted"));
            // Never one that was there already.
            Assert.Throws<System.ComponentModel.Win32Exception>(() => NativeMethods.CreateNewFolder(folder, null));
        }
        finally
        {
            Directory.Delete(folder);
        }
    }
}
