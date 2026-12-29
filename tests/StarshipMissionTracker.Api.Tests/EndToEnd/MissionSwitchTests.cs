using System.Net;
using System.Text.Json;
using System.Xml.Linq;
using StarshipMissionTracker.Api.Tests.Support;
using static StarshipMissionTracker.Api.Tests.Support.TwoMissionData;

namespace StarshipMissionTracker.Api.Tests.EndToEnd;

/// <summary>#29 on the real host: switching the selected mission stops and resets, and unpinned KML follows.</summary>
public class MissionSwitchTests
{
    private const string SelectedPath = "/api/missions/selected";

    private static Task<JsonElement> SelectAsync(EndToEndHost host, string code) =>
        host.SendJsonAsync(HttpMethod.Put, SelectedPath, $"{{\"mission\":\"{code}\"}}");

    private static async Task<string?> SelectedAsync(EndToEndHost host) =>
        (await host.SendJsonAsync(HttpMethod.Get, SelectedPath, null)).GetProperty("missionCode").GetString();

    private static async Task<string?> StateAsync(EndToEndHost host) => (await host.StatusAsync()).GetProperty("state").GetString();

    private static async Task<int> SampleCountAsync(EndToEndHost host, string code) =>
        (await host.SendJsonAsync(HttpMethod.Get, $"/api/missions/{code}/telemetry", null)).GetArrayLength();

    private static async Task<string> KmlNameAsync(EndToEndHost host, string pathAndQuery)
    {
        var document = XDocument.Parse(await host.Client.GetStringAsync(pathAndQuery, EndToEndHost.Ct));
        return document.Root!.Element(EndToEndHost.K("Document"))!.Element(EndToEndHost.K("name"))!.Value;
    }

    /// <summary>Brings a run of the demo mission into the given state.</summary>
    private static async Task RunDemoUntilAsync(EndToEndHost host, string phase)
    {
        await host.StartSimulationAsync(speed: phase == "Completed" ? 100 : 10, countdown: 10);
        if (phase == "Countdown")
        {
            Assert.Equal("Countdown", await StateAsync(host));
            return;
        }

        await host.AdvanceAsync(10);
        await host.AdvanceAsync(phase == "Completed" ? 100_000 : 5);
        if (phase == "Paused")
        {
            await host.SendJsonAsync(HttpMethod.Post, "/api/simulation/pause", "{}");
        }

        Assert.Equal(phase == "Paused" ? "Running" : phase, await StateAsync(host));
    }

    [Theory]
    [InlineData("Countdown")]
    [InlineData("Running")]
    [InlineData("Paused")]
    [InlineData("Completed")]
    public async Task Switch_DuringARun_StopsIt_AndStartsNothing(string phase)
    {
        using var data = new TwoMissionData();
        await using var host = EndToEndHost.Start(settings: data.Settings);
        await RunDemoUntilAsync(host, phase);

        var selected = await SelectAsync(host, Second);

        Assert.Equal(Second, selected.GetProperty("missionCode").GetString());
        Assert.Equal("Idle", await StateAsync(host));
        Assert.Equal(Second, await SelectedAsync(host));
        await host.AdvanceAsync(60);
        Assert.Equal("Idle", await StateAsync(host));
        Assert.Equal(0, await SampleCountAsync(host, Second));
    }

    [Fact]
    public async Task Switch_BackToAFlownMission_ResetsItsRun_AndKeepsThePlannedT0()
    {
        using var data = new TwoMissionData();
        await using var host = EndToEndHost.Start(settings: data.Settings);
        await RunDemoUntilAsync(host, "Running");
        await SelectAsync(host, Second);
        Assert.True(await SampleCountAsync(host, First) > 0);

        var back = await SelectAsync(host, First);

        Assert.Equal(0, await SampleCountAsync(host, First));
        Assert.Equal("Scheduled", back.GetProperty("status").GetString());
        Assert.Equal("2099-01-01T00:00:00Z", back.GetProperty("plannedLaunchTimeUtc").GetString());
        Assert.Equal("2099-01-01T00:00:00Z", back.GetProperty("launchTimeUtc").GetString());
        Assert.Equal(JsonValueKind.Null, back.GetProperty("simulationLaunchTimeUtc").ValueKind);
        Assert.Equal(JsonValueKind.Null, back.GetProperty("actualLaunchTimeUtc").ValueKind);
    }

    [Fact]
    public async Task SelectingTheRunningMission_LeavesTheRunAlone()
    {
        using var data = new TwoMissionData();
        await using var host = EndToEndHost.Start(settings: data.Settings);
        await RunDemoUntilAsync(host, "Running");
        var samples = await SampleCountAsync(host, First);

        await SelectAsync(host, First);

        Assert.Equal("Running", await StateAsync(host));
        Assert.Equal(samples, await SampleCountAsync(host, First));
    }

    [Fact]
    public async Task UnpinnedKml_FollowsTheSwitch_PinnedDoesNot()
    {
        using var data = new TwoMissionData();
        await using var host = EndToEndHost.Start(settings: data.Settings);
        string[] kinds = ["planned", "history", "live"];
        foreach (var kind in kinds)
        {
            Assert.DoesNotContain(SecondName, await KmlNameAsync(host, $"/kml/{kind}"), StringComparison.Ordinal);
        }

        await SelectAsync(host, Second);

        foreach (var kind in kinds)
        {
            Assert.EndsWith(SecondName, await KmlNameAsync(host, $"/kml/{kind}?r=5"), StringComparison.Ordinal);
            Assert.DoesNotContain(SecondName, await KmlNameAsync(host, $"/kml/{kind}?mission={First}"), StringComparison.Ordinal);
        }

        Assert.Equal("Starship Mission Tracker", await KmlNameAsync(host, "/kml/master"));
        var pinned = await host.Client.GetStringAsync($"/kml/master?mission={First}", EndToEndHost.Ct);
        Assert.Contains($"/kml/live?mission={First}", pinned, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ARunOfAnotherMission_IsFollowed_WhateverIsSelected()
    {
        using var data = new TwoMissionData();
        await using var host = EndToEndHost.Start(settings: data.Settings);
        await SelectAsync(host, Second);

        await RunDemoUntilAsync(host, "Running");

        Assert.Equal(First, await SelectedAsync(host));
        Assert.DoesNotContain(SecondName, await KmlNameAsync(host, "/kml/live"), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Selection_SurvivesARestart()
    {
        using var data = new TwoMissionData();
        await using (var host = EndToEndHost.Start(settings: data.Settings))
        {
            Assert.Equal(First, await SelectedAsync(host));
            await SelectAsync(host, Second);
        }

        Assert.Equal(Second, (await File.ReadAllTextAsync(data.SelectionFile, EndToEndHost.Ct)).Trim());
        await using var restarted = EndToEndHost.Start(settings: data.Settings);
        Assert.Equal(Second, await SelectedAsync(restarted));
        Assert.Equal("Idle", await StateAsync(restarted));
    }

    [Theory]
    [InlineData("")]
    [InlineData("not a code!")]
    [InlineData("deleted-mission")]
    public async Task StoredSelection_CorruptOrGone_FallsBackToTheDefaultMission(string content)
    {
        using var data = new TwoMissionData();
        Directory.CreateDirectory(Path.GetDirectoryName(data.SelectionFile)!);
        await File.WriteAllTextAsync(data.SelectionFile, content, EndToEndHost.Ct);
        await using var host = EndToEndHost.Start(settings: data.Settings);

        Assert.Equal(First, await SelectedAsync(host));
        using var kml = await host.Client.GetAsync("/kml/live", EndToEndHost.Ct);
        Assert.Equal(HttpStatusCode.OK, kml.StatusCode);
        await SelectAsync(host, Second);
        Assert.Equal(Second, await SelectedAsync(host));
    }
}
