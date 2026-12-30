using System.Net;
using System.Text;
using System.Text.Json;
using Axiom.Core.Updates;
using Malx_AI;
using Xunit;

namespace Axiom.Core.Tests;

/// <summary>The banner that offers an update: the release's own notes stand in it, and a closed one stays closed.</summary>
[Collection("Update address")] // The address of the release page is one for the whole app.
public sealed class UpdateBannerTests
{
    [Fact(Timeout = 30_000)]
    public async Task TheBannerShowsTheReleaseNotesAndStaysClosedOnceClosed()
    {
        string release = JsonSerializer.Serialize(new
        {
            tag_name = "v1.19.0", draft = false, prerelease = false, html_url = "https://github.com/x",
            body = "## Changed\n- **Faster** replies\n- A `new` look",
            assets = new[] { new { name = "Axiom-v1.19.0-linux-x64.tar.gz", browser_download_url = "https://github.com/x/file", size = 100, digest = "sha256:" + new string('a', 64) } },
        });
        (HttpListener listener, string address) = FakeChatServer.Listen();
        using var stop = listener;
        _ = Task.Run(async () =>
        {
            while (listener.IsListening)
            {
                HttpListenerContext context = await listener.GetContextAsync();
                context.Response.OutputStream.Write(Encoding.UTF8.GetBytes(release));
                context.Response.Close();
            }
        }, TestContext.Current.CancellationToken);
        UpdateSource before = UpdateCheckService.Source;
        try
        {
            // A folder that is not an installed copy, so the banner sends the person to the release page.
            var banner = new UpdateController(PortInstall.Find(TestSetup.NewFolder(), "linux-x64", new Version(1, 18, 0)), address, () => Task.CompletedTask);

            Assert.True(await banner.CheckAsync(automatic: true));

            Assert.True(banner.IsBannerOpen);
            Assert.Equal("Yardcat v1.19.0 is available", banner.Title);
            Assert.StartsWith("Faster replies • A new look" + Environment.NewLine, banner.Detail);
            Assert.Equal("Open GitHub", banner.Action);
            Assert.Equal("https://github.com/x", banner.OpenPage);

            banner.Dismiss();
            await banner.CheckAsync(automatic: true);

            Assert.False(banner.IsBannerOpen);
        }
        finally { UpdateCheckService.Source = before; }
    }
}
