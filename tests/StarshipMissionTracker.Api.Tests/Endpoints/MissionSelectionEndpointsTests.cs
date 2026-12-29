using System.Net;
using System.Text.Json;
using StarshipMissionTracker.Api.Tests.Support;
using StarshipMissionTracker.Core.Enums;
using StarshipMissionTracker.Core.Exceptions;
using StarshipMissionTracker.Core.Models;

namespace StarshipMissionTracker.Api.Tests.Endpoints;

/// <summary>GET/PUT <c>/api/missions/selected</c> with fakes: input rules, no-op, races and storage errors.</summary>
public class MissionSelectionEndpointsTests
{
    private const string SelectedPath = "/api/missions/selected";
    private const string Other = "other-1";

    /// <summary>Current (default) mission demo-ift, plus <see cref="Other"/>.</summary>
    private static async Task<TestApp> StartAsync(bool otherIsSimulated = true)
    {
        var app = await TestApp.StartAsync();
        app.Missions.Put(TestData.Info());
        app.Missions.Put(TestData.Info(Other, isSimulated: otherIsSimulated));
        return app;
    }

    private static Task<HttpResponseMessage> PutAsync(TestApp app, string code, string? remoteIp = null, string? host = null) =>
        app.SendAsync(HttpMethod.Put, SelectedPath, TestApp.Json($"{{\"mission\":\"{code}\"}}"), remoteIp, host);

    private static async Task<string?> CurrentAsync(TestApp app, string path = SelectedPath)
    {
        using var document = JsonDocument.Parse(await app.GetStringAsync(path));
        return document.RootElement.GetProperty("missionCode").GetString();
    }

    private static SimulationStatus RunOf(string code) => new(SimulationState.Running, code, 10, false, TestData.PlannedT0, 5, null);

    private static async Task AssertNothingChangedAsync(TestApp app)
    {
        Assert.Empty(app.Simulation.Calls);
        Assert.Empty(app.Missions.PlannedEdits);
        Assert.False(File.Exists(app.SelectionFile));
        Assert.Equal(TestData.Code, await CurrentAsync(app));
    }

    [Fact]
    public async Task Get_WithoutMissions_Is404()
    {
        await using var app = await TestApp.StartAsync();

        using var response = await app.SendAsync(HttpMethod.Get, SelectedPath);

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Fact]
    public async Task Put_WhenIdle_ResetsAndStores_WithoutStopOrStart()
    {
        await using var app = await StartAsync();

        using var response = await PutAsync(app, Other);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(["inactive", "inactive-done"], app.Simulation.Calls);
        Assert.Equal((Other, TestData.PlannedT0), Assert.Single(app.Missions.PlannedEdits));
        Assert.Equal(Other, await CurrentAsync(app));
        Assert.Equal(Other, await CurrentAsync(app, "/api/missions/current"));
    }

    [Fact]
    public async Task Put_CurrentMission_IsANoOp_ButTheChoiceIsRemembered()
    {
        await using var app = await StartAsync();
        app.Simulation.Status = RunOf(TestData.Code);

        using var response = await PutAsync(app, TestData.Code);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Empty(app.Simulation.Calls);
        Assert.Empty(app.Missions.PlannedEdits);
        app.Simulation.Status = new SimulationStatus(SimulationState.Idle, null, 10, false, null, null, null);
        app.Missions.CurrentCode = Other;
        Assert.Equal(TestData.Code, await CurrentAsync(app));
    }

    [Fact]
    public async Task Put_NonSimulatedMission_IsSelected_ButItsLaunchDataIsNotReset()
    {
        await using var app = await StartAsync(otherIsSimulated: false);

        using var response = await PutAsync(app, Other);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Empty(app.Missions.PlannedEdits);
        Assert.Equal(Other, await CurrentAsync(app));
    }

    [Fact]
    public async Task Put_UnknownMission_Is404_AndTheRunGoesOn()
    {
        await using var app = await StartAsync();
        app.Simulation.Status = RunOf(TestData.Code);

        using var response = await PutAsync(app, "nope");

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        await AssertNothingChangedAsync(app);
    }

    [Theory]
    [InlineData("{}")]
    [InlineData("{\"mission\":null}")]
    [InlineData("{\"mission\":5}")]
    [InlineData("{\"mission\":\"\"}")]
    [InlineData("{\"mission\":\"../x y\"}")]
    [InlineData("{\"mission\":\"other-1\\n\"}")]
    [InlineData("[]")]
    [InlineData("not json")]
    public async Task Put_InvalidBody_Is400(string body)
    {
        await using var app = await StartAsync();

        using var response = await app.SendAsync(HttpMethod.Put, SelectedPath, TestApp.Json(body));

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        await AssertNothingChangedAsync(app);
    }

    [Fact]
    public async Task Put_NonLoopbackForeignHostOrNonJson_IsRejected()
    {
        await using var app = await StartAsync();

        using var remote = await PutAsync(app, Other, remoteIp: "192.168.1.20");
        using var foreignHost = await PutAsync(app, Other, host: "evil.example:8080");
        using var text = await app.SendRawAsync(HttpMethod.Put, SelectedPath, "{\"mission\":\"other-1\"}", "text/plain");

        Assert.Equal(HttpStatusCode.Forbidden, remote.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, foreignHost.StatusCode);
        Assert.Equal(HttpStatusCode.UnsupportedMediaType, text.StatusCode);
        await AssertNothingChangedAsync(app);
    }

    [Fact]
    public async Task Put_RunStoppedByAnotherCallerMeanwhile_StillSwitches()
    {
        await using var app = await StartAsync();
        app.Simulation.Status = RunOf(TestData.Code);
        app.Simulation.BeforeStop = () =>
        {
            app.Simulation.Status = new SimulationStatus(SimulationState.Idle, null, 10, false, null, null, null);
            app.Simulation.NextError = new SimulationStateException("Stop rejected: no simulation to stop");
        };

        using var response = await PutAsync(app, Other);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(Other, await CurrentAsync(app));
    }

    [Theory]
    [InlineData(Other)]
    [InlineData("third-1")]
    public async Task Put_ConcurrentStartWins_Is409_AndNothingIsStored(string started)
    {
        await using var app = await StartAsync();
        app.Simulation.Status = RunOf(TestData.Code);
        app.Simulation.BeforeStop = () =>
        {
            app.Simulation.Status = RunOf(started);
            app.Simulation.NextError = new SimulationStateException("Stop rejected: no simulation to stop");
        };

        using var response = await PutAsync(app, Other);

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Empty(app.Missions.PlannedEdits);
        Assert.False(File.Exists(app.SelectionFile));
    }

    [Fact]
    public async Task Put_SelectionFileNotWritable_Is500WithReason_AndTheOldSelectionStays()
    {
        await using var app = await StartAsync();
        // A directory at the temp file's place makes the write fail.
        var blocker = app.SelectionFile + ".tmp";
        Directory.CreateDirectory(blocker);
        try
        {
            using var response = await PutAsync(app, Other);

            Assert.Equal(HttpStatusCode.InternalServerError, response.StatusCode);
            Assert.Contains("could not be saved", await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken), StringComparison.Ordinal);
            Assert.Equal(TestData.Code, await CurrentAsync(app));
        }
        finally
        {
            Directory.Delete(blocker);
        }
    }
}
