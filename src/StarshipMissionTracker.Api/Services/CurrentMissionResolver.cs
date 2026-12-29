using StarshipMissionTracker.Core.Enums;
using StarshipMissionTracker.Core.Interfaces;
using StarshipMissionTracker.Core.Models;

namespace StarshipMissionTracker.Api.Services;

/// <summary>
/// The one place that decides which mission is "current": the mission of the simulation run (Countdown, Running or
/// Completed), else the stored selection when that mission still exists, else
/// <see cref="IMissionRepository.GetCurrentInfoAsync"/>. Singleton.
/// </summary>
public sealed class CurrentMissionResolver(
    IMissionRepository missions,
    ISimulationControl simulation,
    SelectedMissionStore store,
    ILogger<CurrentMissionResolver> logger)
{
    /// <summary>The unknown stored code already warned about (the KML polls would repeat the warning twice a second).</summary>
    private string? _reportedUnknown;

    /// <summary>The last logged mission and source (same reason: log changes only).</summary>
    private string? _reportedCurrent;

    /// <summary>The current mission, or null when the database has no mission.</summary>
    public async Task<MissionInfo?> ResolveAsync(CancellationToken cancellationToken = default)
    {
        var status = simulation.GetStatus();
        if (status.State != SimulationState.Idle
            && status.MissionCode is { } running
            && await missions.GetInfoAsync(running, cancellationToken).ConfigureAwait(false) is { } runInfo)
        {
            return Resolved(runInfo, "simulation");
        }

        if (store.Get() is { } selected)
        {
            if (await missions.GetInfoAsync(selected, cancellationToken).ConfigureAwait(false) is { } selectedInfo)
            {
                return Resolved(selectedInfo, "stored selection");
            }

            if (Interlocked.Exchange(ref _reportedUnknown, selected) != selected)
            {
                logger.LogWarning("The stored mission selection {MissionCode} is not in the database; using the default mission", selected);
            }
        }

        return await missions.GetCurrentInfoAsync(cancellationToken).ConfigureAwait(false) is { } fallback
            ? Resolved(fallback, "default")
            : null;
    }

    private MissionInfo Resolved(MissionInfo info, string source)
    {
        var current = $"{info.MissionCode}|{source}";
        if (Interlocked.Exchange(ref _reportedCurrent, current) != current)
        {
            logger.LogDebug("Current mission {MissionCode} (source: {Source})", info.MissionCode, source);
        }

        return info;
    }
}
