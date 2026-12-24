// The window's look, through the Avalonia setup Setup really uses (Program.BuildAvaloniaApp): the linked upstream
// styles load, Han takes the UI language's font, the logo draws. No window is opened.

using Avalonia;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Media.TextFormatting;
using Filee.Setup;
using Filee.Setup.Controls;
using Xunit;

namespace FileeRust.Setup.Tests;

public class LookTests
{
    // One test: Avalonia is set up once per process, and everything here belongs to the thread that did it.
    [Fact]
    public void StylesFontsAndLogoWork()
    {
        if (!OperatingSystem.IsWindows())
            return;
        SetupMotion.Enabled = false;
        Program.BuildAvaloniaApp().SetupWithoutStarting();
        var app = Application.Current!;

        // Han in the UI language's font, not the system's fallback for Han (which follows the PC's own language).
        foreach (var (language, family) in new[] { ("zh-TW", "Microsoft JhengHei"), ("zh-CN", "Microsoft YaHei"), ("ja", "Yu Gothic") })
        {
            App.ApplyLook(app, new SetupTexts(language));
            var font = Assert.IsType<FontFamily>(app.Resources["AppFontFamily"]);
            foreach (var weight in new[] { FontWeight.Normal, FontWeight.Bold })
            {
                using var layout = new TextLayout("直", new Typeface(font, FontStyle.Normal, weight), 14, Brushes.Black);
                var run = Assert.Single(layout.TextLines.SelectMany(l => l.TextRuns).OfType<ShapedTextRun>());
                Assert.StartsWith(family, run.GlyphRun.GlyphTypeface.FamilyName);
            }
        }

        var logo = new DonutLogo { Width = 256, Height = 256 };
        logo.Measure(new Size(256, 256));
        logo.Arrange(new Rect(0, 0, 256, 256));
        using var bitmap = new RenderTargetBitmap(new PixelSize(256, 256));
        bitmap.Render(logo);
        using var png = new MemoryStream();
        bitmap.Save(png, new PngBitmapEncoderOptions());
        Assert.True(png.Length > 2000, $"the logo drew nothing ({png.Length} bytes)");
        if (Environment.GetEnvironmentVariable("FILEE_TEST_LOGO_PNG") is { Length: > 0 } file)
            File.WriteAllBytes(file, png.ToArray());
    }
}
