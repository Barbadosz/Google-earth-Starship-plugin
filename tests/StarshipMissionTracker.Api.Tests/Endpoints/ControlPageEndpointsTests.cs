using System.Net;
using StarshipMissionTracker.Api.Tests.Support;

namespace StarshipMissionTracker.Api.Tests.Endpoints;

public class ControlPageEndpointsTests
{
    [Theory]
    [InlineData("/")]
    [InlineData("/control")]
    [InlineData("/control/")]
    public async Task Get_RedirectsToControlPage(string path)
    {
        await using var app = await TestApp.StartAsync();

        using var response = await app.SendAsync(HttpMethod.Get, path);

        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        Assert.Equal("/control/index.html", response.Headers.Location!.OriginalString);
    }

    [Fact]
    public void Page_OffersTheMissionAsALabelledDropDownThatStartsDisabled()
    {
        var html = ReadPageFile("index.html");

        Assert.Contains("<label for=\"in-mission\">Mission</label>", html, StringComparison.Ordinal);
        Assert.Contains("<select id=\"in-mission\" disabled>", html, StringComparison.Ordinal);
        Assert.DoesNotContain("type=\"text\"", html, StringComparison.Ordinal);
    }

    [Fact]
    public void Script_SwitchesTheSelectedMissionThroughTheApi()
    {
        var script = ReadPageFile("control.js");

        Assert.Contains("'/api/missions'", script, StringComparison.Ordinal);
        Assert.Contains("request('PUT', MISSIONS_API + '/selected', { mission: code })", script, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("index.html")]
    [InlineData("control.js")]
    [InlineData("control.css")]
    public void PageFiles_UseNoMarkupInjectionAndNoExternalUrls(string file)
    {
        var text = ReadPageFile(file);

        // Mission names are data: only textContent may put them on the page.
        Assert.DoesNotContain("innerHTML", text, StringComparison.Ordinal);
        Assert.DoesNotContain("http://", text, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("https://", text, StringComparison.OrdinalIgnoreCase);
    }

    private static string ReadPageFile(string name)
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "StarshipMissionTracker.sln")))
        {
            directory = directory.Parent;
        }

        Assert.NotNull(directory);
        return File.ReadAllText(Path.Combine(
            directory.FullName, "src", "StarshipMissionTracker.Api", "wwwroot", "control", name));
    }
}
