// The copy Setup starts with administrator rights from when Setup.exe is in a folder the signed-in user can change.
// Most of it is about what this user can't do, so it only says something without administrator rights (as a developer
// runs it); with them everything would be allowed. Nothing is started.
// Adapted from upstream Filee's tests/Filee.Setup.Tests/ElevatedCopyTests.cs (MIT, Filee contributors).

using System.Security.AccessControl;
using System.Security.Principal;
using Filee.Setup;
using Filee.Setup.Platform;
using Xunit;

namespace FileeRust.Setup.Tests;

public sealed class ElevatedCopyTests : IDisposable
{
    private static readonly SecurityIdentifier OwnerRights = new("S-1-3-4");

    private readonly string _root = Path.Combine(Path.GetTempPath(), "FileeRustCopy-" + Guid.NewGuid().ToString("N")[..8]);

    public ElevatedCopyTests() => Directory.CreateDirectory(_root);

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

    private string Sub(string relative) => Path.Combine(_root, relative);

    private string Write(string relative, string content = "x")
    {
        var path = Sub(relative);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, content);
        return path;
    }

    private static bool Administrator => NativeMethods.IsElevated();

    [Fact]
    public void OnlyAFolderTheUserCanChangeOrSwapNeedsACopy()
    {
        if (Administrator)
            return;
        // Downloads and %TEMP%: the user may add files there.
        Assert.True(ElevatedCopy.InChangeableFolder(Write(@"Downloads\FileeRust-Setup.exe")));
        // System32 and Program Files (an install for all users): nobody but administrators can.
        Assert.False(ElevatedCopy.InChangeableFolder(Path.Combine(Environment.SystemDirectory, "cmd.exe")));
        Assert.False(ElevatedCopy.CanBeRenamed(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles)));
        // %SystemRoot%\Temp and ProgramData: the user may add folders, but not rename them or what is in them.
        foreach (var parent in ElevatedCopy.Parents(SetupPaths.Real()))
            Assert.False(ElevatedCopy.CanBeRenamed(parent), parent);
        // A folder the user can't add to, inside one where they may delete it and put another in its place.
        var locked = Sub("locked");
        NativeMethods.CreateNewFolder(locked, Program.AdminOnlyFolder);
        try
        {
            Assert.False(NativeMethods.CanOpen(locked, NativeMethods.FILE_ADD_FILE));
            Assert.True(ElevatedCopy.CanAddOrSwap(locked));
        }
        finally
        {
            Directory.Delete(locked);
        }
    }

    [Fact]
    public void TheCopyIsAloneInAFolderTheUserCanChangeNothingIn()
    {
        if (Administrator)
            return;
        var exe = Write(@"Downloads\FileeRust-1.9-Setup.exe", "setup and payload");
        // What another program put next to it doesn't come along.
        Write(@"Downloads\kernel32.dll", "planted");
        var log = new SetupLog(null);
        // Like %SystemRoot%\Temp: this user may add folders, but not rename or delete what is in it.
        var parent = Sub("SystemTemp");
        var me = WindowsIdentity.GetCurrent().User!;
        NativeMethods.CreateNewFolder(parent, $"D:P(A;OICI;FA;;;SY)(A;OICI;FA;;;BA)(A;;0x1200ad;;;{me.Value})");
        try
        {
            string folder;
            using (var copy = ElevatedCopy.In(parent, exe, log))
            {
                folder = Path.GetDirectoryName(copy.Exe)!;
                Assert.Equal(parent, Path.GetDirectoryName(folder));
                Assert.StartsWith(ElevatedCopy.FolderPrefix, Path.GetFileName(folder));
                Assert.Equal("FileeRust-1.9-Setup.exe", Path.GetFileName(copy.Exe));
                Assert.Equal("setup and payload", File.ReadAllText(copy.Exe));
                Assert.Equal([copy.Exe], Directory.EnumerateFileSystemEntries(folder));

                // Nothing can be planted, changed or swapped.
                Assert.Throws<UnauthorizedAccessException>(() => File.WriteAllText(Path.Combine(folder, "kernel32.dll"), "planted"));
                Assert.Throws<UnauthorizedAccessException>(() => Directory.CreateDirectory(Path.Combine(folder, "sub")));
                Assert.Throws<UnauthorizedAccessException>(() => File.WriteAllText(copy.Exe, "swapped"));
                Assert.ThrowsAny<Exception>(() => Directory.Move(folder, folder + "-moved"));
                var security = new DirectoryInfo(folder).GetAccessControl();
                security.AddAccessRule(new FileSystemAccessRule(me, FileSystemRights.FullControl, AccessControlType.Allow));
                Assert.Throws<UnauthorizedAccessException>(() => new DirectoryInfo(folder).SetAccessControl(security));
                AssertAdminOnly(new DirectoryInfo(folder).GetAccessControl());
                Assert.True(ElevatedCopy.IsCopy(copy.Exe, [parent]));
                Assert.False(ElevatedCopy.IsCopy(copy.Exe, [Sub("Downloads")]));
                Assert.Contains(log.Lines, line => line.Contains(copy.Exe, StringComparison.Ordinal));
            }

            // Once the elevated Setup is done (or the prompt was declined), the copy goes; only the empty folder is
            // left, which the elevated Setup removes.
            Assert.Empty(Directory.EnumerateFileSystemEntries(folder));
        }
        finally
        {
            // The test may delete what is in its parent again.
            var open = new DirectoryInfo(parent).GetAccessControl();
            open.SetAccessRuleProtection(true, false);
            open.AddAccessRule(new FileSystemAccessRule(me, FileSystemRights.FullControl,
                InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit, PropagationFlags.None, AccessControlType.Allow));
            new DirectoryInfo(parent).SetAccessControl(open);
        }
    }

    [Fact]
    public void WithoutAFolderOnlyAdministratorsCanChangeNothingIsStarted()
    {
        if (Administrator)
            return;
        var exe = Write(@"Downloads\FileeRust-Setup.exe");
        var log = new SetupLog(null);
        // %TEMP% lets the user rename what is in it, so a copy there could be swapped before it starts.
        var error = Assert.Throws<InvalidOperationException>(() => ElevatedCopy.Make(exe, [_root, Sub("missing")], log));
        Assert.Contains("Filee Rust", error.Message);
        Assert.Empty(Directory.EnumerateDirectories(_root, ElevatedCopy.FolderPrefix + "*"));
        Assert.Contains(log.Lines, line => line.Contains("may rename", StringComparison.Ordinal));
    }

    [Fact]
    public void OnlyAFolderMadeForACopyCountsAsOne()
    {
        string[] parents = [@"C:\Windows\Temp", @"C:\ProgramData"];
        Assert.True(ElevatedCopy.IsCopy(@"C:\Windows\Temp\Filee-Setup-0123\Setup.exe", parents));
        Assert.True(ElevatedCopy.IsCopy(@"C:\ProgramData\filee-setup-0123\Setup.exe", parents));
        Assert.False(ElevatedCopy.IsCopy(@"C:\Windows\Temp\Other\Setup.exe", parents));
        Assert.False(ElevatedCopy.IsCopy(@"C:\Windows\Temp\Filee-Setup-0123\deeper\Setup.exe", parents));
        Assert.False(ElevatedCopy.IsCopy(@"C:\Users\a\Downloads\Filee-Setup-0123\Setup.exe", parents));
        Assert.False(ElevatedCopy.IsCopy(@"C:\Program Files\Filee Rust\uninstall.exe", parents));
    }

    /// <summary>SYSTEM and administrators may do anything, the owner only read, nobody else anything.</summary>
    private static void AssertAdminOnly(FileSystemSecurity security)
    {
        Assert.True(security.AreAccessRulesProtected);
        foreach (var rule in security.GetAccessRules(includeExplicit: true, includeInherited: true, typeof(SecurityIdentifier)).Cast<FileSystemAccessRule>())
        {
            Assert.Equal(AccessControlType.Allow, rule.AccessControlType);
            var who = (SecurityIdentifier)rule.IdentityReference;
            if (who.IsWellKnown(WellKnownSidType.LocalSystemSid) || who.IsWellKnown(WellKnownSidType.BuiltinAdministratorsSid))
                Assert.Equal(FileSystemRights.FullControl, rule.FileSystemRights & FileSystemRights.FullControl);
            else if (who == OwnerRights)
                Assert.Equal(FileSystemRights.ReadAndExecute | FileSystemRights.Synchronize, rule.FileSystemRights);
            else
                Assert.Fail($"Unexpected entry for {who}: {rule.FileSystemRights}");
        }
    }
}
