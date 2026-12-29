using StarshipMissionTracker.Api.Startup;

namespace StarshipMissionTracker.Api.Tests.Support;

/// <summary>
/// A temporary data folder with the demo mission and a second one (the demo's files under another code, name and T0), and
/// a database path beside it that outlives a single host, so a test can restart the server. Nothing is written to <c>data/</c>.
/// </summary>
public sealed class TwoMissionData : IDisposable
{
    public const string First = "demo-ift";
    public const string Second = "second-test";
    public const string SecondName = "Second test mission";
    public const string SecondPlannedT0 = "2025-10-13T23:23:45Z";

    private readonly string _root = Path.Combine(Path.GetTempPath(), "starship-two-missions-" + Guid.NewGuid().ToString("N"));

    public TwoMissionData()
    {
        var source = StarshipPaths.Resolve(new PathOptions(), AppContext.BaseDirectory);
        var missions = Directory.CreateDirectory(Path.Combine(_root, "data", "missions")).FullName;
        var trajectories = Directory.CreateDirectory(Path.Combine(_root, "data", "trajectories")).FullName;

        var demo = File.ReadAllText(Path.Combine(source.MissionsDirectory, First + ".json"));
        File.WriteAllText(Path.Combine(missions, First + ".json"), demo);
        File.WriteAllText(Path.Combine(missions, Second + ".json"), demo
            .Replace("\"missionCode\": \"demo-ift\"", $"\"missionCode\": \"{Second}\"", StringComparison.Ordinal)
            .Replace("Demo IFT-like suborbital flight (illustrative)", SecondName, StringComparison.Ordinal)
            .Replace("2099-01-01T00:00:00Z", SecondPlannedT0, StringComparison.Ordinal));
        foreach (var file in Directory.GetFiles(source.TrajectoriesDirectory, First + "-*.json"))
        {
            var name = Path.GetFileName(file);
            File.Copy(file, Path.Combine(trajectories, name));
            File.Copy(file, Path.Combine(trajectories, Second + name[First.Length..]));
        }
    }

    public string DatabaseFile => Path.Combine(_root, "db", "starship.db");

    public string SelectionFile => DatabaseFile + ".selected-mission.txt";

    public IReadOnlyDictionary<string, string?> Settings => new Dictionary<string, string?>
    {
        ["Paths:Data"] = Path.Combine(_root, "data"),
        ["Paths:Database"] = DatabaseFile,
    };

    public void Dispose()
    {
        try
        {
            Directory.Delete(_root, recursive: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // A file still held by the OS is left in the temp folder; not a test failure.
        }
    }
}
