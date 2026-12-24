// The download sizes on the Options sheet are what upstream's engines.json downloads (written as Installer.FormatSize
// writes them). A new upstream version that changes them fails here.

using System.Text.Json;
using Filee.Setup;
using Filee.Setup.Installation;
using Xunit;

namespace FileeRust.Setup.Tests;

public class EngineSizeTests
{
    [Fact]
    public void TheSizesShownAreTheSizesDownloaded()
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root is not null && !Directory.Exists(Path.Combine(root.FullName, "upstream", "src")))
            root = root.Parent;
        Assert.NotNull(root);
        using var json = JsonDocument.Parse(File.ReadAllBytes(
            Path.Combine(root.FullName, "upstream", "src", "Filee.Engines", "Infrastructure", "engines.json")));
        var components = json.RootElement.GetProperty("components");
        var en = SetupTexts.LoadOwn("en");
        var zh = SetupTexts.LoadOwn("zh-TW");
        foreach (var id in SetupTasks.EngineIds)
        {
            // EngineDownloads.PackagesFor on Windows.
            string[] parts = id switch { "libreoffice" => ["libreoffice", "h2orestart", "jre"], "ghostscript" => ["ghostscript", "vcruntime"], _ => [id] };
            var size = Installer.FormatSize(parts.Sum(p => components.GetProperty(p).GetProperty("size").GetInt64()));
            Assert.Contains($"~{size})", en["installer.engine." + id]);
            Assert.Contains($"約 {size}）", zh["installer.engine." + id]);
        }
    }
}
