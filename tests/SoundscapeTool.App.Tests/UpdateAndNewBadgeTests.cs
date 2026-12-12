using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless.XUnit;
using SoundscapeTool.App.Controls;
using SoundscapeTool.App.Services;

namespace SoundscapeTool.App.Tests;

public sealed class UpdateAndNewBadgeTests
{
    private const string Digest = "sha256:0123456789abcdef0123456789abcdef0123456789abcdef0123456789ABCDEF";

    private static string Release(string tag, string asset, string host = "github.com", string? digest = Digest) =>
        $$"""{ "tag_name": "{{tag}}", "assets": [ { "name": "{{asset}}", "browser_download_url": "https://{{host}}/o/r/releases/download/{{tag}}/{{asset}}", "digest": {{(digest is null ? "null" : "\"" + digest + "\"")}} } ] }""";

    [Theory]
    [InlineData("example.test", Digest)]          // not GitHub
    [InlineData("github.com.evil.test", Digest)]  // look-alike host
    [InlineData("github.com", null)]              // no digest to check the download against
    [InlineData("github.com", "sha256:abc")]      // malformed digest
    [InlineData("github.com", "md5:0123456789abcdef0123456789abcdef")]
    public void Release_without_a_trusted_link_and_digest_is_not_offered(string host, string? digest) =>
        Assert.Null(UpdateService.ParseRelease(Release("v1.0.6", "SoundscapeTool-1.0.6-win-x64-portable.zip", host, digest), new Version(1, 0, 5, 0)));

    [Fact]
    public void Newer_release_with_a_portable_zip_is_offered()
    {
        var update = UpdateService.ParseRelease(Release("v1.0.6", "SoundscapeTool-1.0.6-win-x64-portable.zip"), new Version(1, 0, 5, 0));
        Assert.NotNull(update);
        Assert.Equal(new Version(1, 0, 6), update!.Version);
        Assert.EndsWith("SoundscapeTool-1.0.6-win-x64-portable.zip", update.DownloadUrl);
        Assert.Equal("0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef", update.Sha256);
    }

    [Theory]
    [InlineData("v1.0.5", "SoundscapeTool-1.0.5-win-x64-portable.zip")] // same version (assembly 1.0.5.0)
    [InlineData("v1.0.2", "SoundscapeTool-1.0.2-win-x64-portable.zip")] // older
    [InlineData("beta", "SoundscapeTool-0.1.0-win-x64-portable.zip")] // not a version
    [InlineData("v2.0.0", "SoundscapeTool-2.0.0-setup.exe")] // no portable zip
    public void Other_releases_are_not_offered(string tag, string asset) =>
        Assert.Null(UpdateService.ParseRelease(Release(tag, asset), new Version(1, 0, 5, 0)));

    [Fact]
    public void Update_script_quotes_paths_and_keeps_portable_marker()
    {
        string script = UpdateService.BuildScript(42, @"C:\Temp\it's\files", @"C:\Users\João\SoundscapeTool");
        Assert.Contains("Wait-Process -Id 42", script);
        Assert.Contains(@"$src = 'C:\Temp\it''s\files'", script);
        Assert.Contains(@"$dst = 'C:\Users\João\SoundscapeTool'", script);
        Assert.Contains("-ne 'portable.txt'", script);
        Assert.Contains("if (-not $ok", script); // a failed copy puts the old files back
    }

    [AvaloniaFact]
    public void New_tag_shows_until_seen_and_stays_hidden()
    {
        var settings = new AppSettings();
        settings.SeenFeatures.Add("old");
        NewBadge.Settings = settings;
        try
        {
            var fresh = new Button { Content = "Fresh" };
            var old = new Button { Content = "Old" };
            NewBadge.SetFeature(fresh, "test/fresh");
            NewBadge.SetFeature(old, "old");
            var window = new Window { Content = new StackPanel { Children = { fresh, old } } };
            window.Show();

            Assert.True(NewBadge.IsShown(fresh));
            Assert.False(NewBadge.IsShown(old));
            Assert.NotNull(AdornerLayer.GetAdornerLayer(fresh));
            // The tag hangs over the control's corner; clipping it to the control left only a red sliver.
            Assert.False(AdornerLayer.GetIsClipEnabled(AdornerLayer.GetAdorner(fresh)!));

            // A hidden panel must not leave its tag floating on screen.
            var panel = (StackPanel)window.Content!;
            panel.IsVisible = false;
            window.UpdateLayout();
            Assert.False(AdornerLayer.GetAdorner(fresh)!.IsVisible);
            panel.IsVisible = true;
            window.UpdateLayout();
            Assert.True(AdornerLayer.GetAdorner(fresh)!.IsVisible);

            NewBadge.MarkSeen(fresh); // what hovering or clicking does
            Assert.False(NewBadge.IsShown(fresh));
            Assert.Contains("test/fresh", settings.SeenFeatures);
            Assert.Contains("test/fresh", AppSettings.Load().SeenFeatures); // saved (to the test home, see TestAppBuilder)
            window.Close();
        }
        finally
        {
            NewBadge.Settings = null;
        }
    }
}
