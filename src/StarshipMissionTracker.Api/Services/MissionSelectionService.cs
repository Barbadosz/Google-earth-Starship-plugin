using StarshipMissionTracker.Core.Enums;
using StarshipMissionTracker.Core.Exceptions;
using StarshipMissionTracker.Core.Interfaces;
using StarshipMissionTracker.Core.Models;

namespace StarshipMissionTracker.Api.Services;

/// <summary>
/// Switches the selected mission: stops any run, resets the new mission to its idle state and stores the selection.
/// Never starts anything. Singleton; switches run one after another.
/// </summary>
public sealed class MissionSelectionService(
    IMissionRepository missions,
    ISimulationControl simulation,
    CurrentMissionResolver resolver,
    SelectedMissionStore store,
    PlannedDocumentCache plannedCache,
    ILogger<MissionSelectionService> logger)
{
    private readonly SemaphoreSlim _switchLock = new(1, 1);

    /// <summary>
    /// Selects <paramref name="missionCode"/> and returns its header, or null when it is unknown. Selecting the mission
    /// that is already current leaves the run and the mission alone; it only makes sure the choice is stored.
    /// </summary>
    /// <exception cref="SimulationStateException">Another caller started a run during the switch; the selection is unchanged.</exception>
    /// <exception cref="IOException">The selection file cannot be written.</exception>
    /// <exception cref="UnauthorizedAccessException">No permission to write the selection file.</exception>
    public async Task<MissionInfo?> SelectAsync(string missionCode, CancellationToken cancellationToken = default)
    {
        await _switchLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var target = await missions.GetInfoAsync(missionCode, cancellationToken).ConfigureAwait(false);
            if (target is null)
            {
                return null;
            }

            var code = target.MissionCode;
            var current = await resolver.ResolveAsync(cancellationToken).ConfigureAwait(false);
            if (current?.MissionCode == code)
            {
                if (store.Get() != code)
                {
                    // Current only through a run or the default rule: remember the explicit choice for later.
                    store.Set(code);
                    logger.LogInformation("Mission {MissionCode} is already current; stored as the selection", code);
                }
                else
                {
                    logger.LogDebug("Mission {MissionCode} is already selected; nothing to switch", code);
                }

                return target;
            }

            var stopped = await StopRunAsync(cancellationToken).ConfigureAwait(false);

            // From here on the caller's token is ignored: a dropped connection must not leave a half-done switch.
            var found = await simulation
                .RunWhileInactiveAsync(code, token => ResetAndStoreAsync(code, token), CancellationToken.None)
                .ConfigureAwait(false);
            if (!found)
            {
                return null;
            }

            plannedCache.Invalidate(code);
            logger.LogInformation(
                "Mission selection changed {OldMission} -> {NewMission}; run stopped: {RunStopped}",
                current?.MissionCode ?? "(none)", code, stopped);
            return await missions.GetInfoAsync(code, CancellationToken.None).ConfigureAwait(false);
        }
        finally
        {
            _switchLock.Release();
        }
    }

    /// <summary>Stops the run of any mission (also clears a Completed one). True when there was something to stop.</summary>
    private async Task<bool> StopRunAsync(CancellationToken cancellationToken)
    {
        if (simulation.GetStatus().State == SimulationState.Idle)
        {
            return false;
        }

        try
        {
            await simulation.StopAsync(cancellationToken).ConfigureAwait(false);
            return true;
        }
        catch (SimulationStateException ex)
        {
            // Someone else stopped it between the check and the call: idle is what we want.
            logger.LogDebug("Nothing to stop for the mission switch: {Reason}", ex.Message);
            return false;
        }
    }

    /// <summary>Runs under the simulation's operation lock, so no Start can slip in between the check, the reset and the store.</summary>
    private async Task<bool> ResetAndStoreAsync(string code, CancellationToken cancellationToken)
    {
        // The lock only guards against a run of the new mission; a run of a third one would win the resolution as well.
        var status = simulation.GetStatus();
        if (status.State != SimulationState.Idle)
        {
            throw new SimulationStateException($"A simulation of '{status.MissionCode}' was started during the mission change; try again");
        }

        var info = await missions.GetInfoAsync(code, cancellationToken).ConfigureAwait(false);
        if (info is null)
        {
            return false;
        }

        // Only a simulated mission has a replay to reset; the reset would erase the actual launch time of a real one.
        if (info.IsSimulated)
        {
            if (!await missions.SetPlannedLaunchTimeAsync(code, info.PlannedLaunchTimeUtc, cancellationToken).ConfigureAwait(false))
            {
                return false;
            }

            logger.LogInformation("Mission {MissionCode} reset to idle (planned T0 {PlannedLaunchTimeUtc:O} kept)", code, info.PlannedLaunchTimeUtc);
        }

        store.Set(code);
        return true;
    }
}
