using StarshipMissionTracker.Api.Dtos;
using StarshipMissionTracker.Api.Http;
using StarshipMissionTracker.Api.Services;
using StarshipMissionTracker.Core.Exceptions;

namespace StarshipMissionTracker.Api.Endpoints;

/// <summary>
/// The selected mission: GET <c>/api/missions/selected</c> and PUT with <c>{"mission":"&lt;code&gt;"}</c> (loopback + JSON
/// only). A switch stops any run and resets the new mission; it never starts one (<see cref="MissionSelectionService"/>).
/// </summary>
public static class MissionSelectionEndpoints
{
    public const string SelectedPath = MissionEndpoints.BasePath + "/selected";

    public static IEndpointRouteBuilder Map(IEndpointRouteBuilder app)
    {
        ArgumentNullException.ThrowIfNull(app);
        app.MapGet(SelectedPath, GetCurrentAsync);
        SimulationEndpoints.Mutating(app.MapPut(SelectedPath, SelectAsync));
        return app;
    }

    /// <summary>The mission of <see cref="CurrentMissionResolver"/>; 404 without missions.</summary>
    internal static async Task<IResult> GetCurrentAsync(CurrentMissionResolver resolver, CancellationToken ct) =>
        await resolver.ResolveAsync(ct).ConfigureAwait(false) is { } info
            ? ApiErrors.Ok(MissionDto.From(info))
            : ApiErrors.NotFound("No mission in the database.");

    private static async Task<IResult> SelectAsync(HttpContext context, MissionSelectionService selection, CancellationToken ct)
    {
        var logger = context.RequestServices.GetRequiredService<ILoggerFactory>().CreateLogger(typeof(MissionSelectionEndpoints));
        var (body, error) = await JsonBody.ReadObjectAsync(context.Request, ct).ConfigureAwait(false);
        if (error is not null)
        {
            logger.LogWarning("Mission selection rejected: invalid body");
            return error;
        }

        var (code, reason) = JsonBody.TryGetString(body, "mission", required: true);
        if (reason is null && !InputRules.IsValidMissionCode(code))
        {
            reason = InputRules.MissionCodeRule;
        }

        if (reason is not null)
        {
            logger.LogWarning("Mission selection rejected: {Reason}", reason);
            return ApiErrors.BadRequest(reason);
        }

        try
        {
            if (await selection.SelectAsync(code!, ct).ConfigureAwait(false) is { } info)
            {
                return ApiErrors.Ok(MissionDto.From(info));
            }

            logger.LogWarning("Mission selection rejected: unknown mission {MissionCode}", code);
            return ApiErrors.NotFound($"Unknown mission '{code}'.");
        }
        catch (SimulationStateException ex)
        {
            logger.LogWarning("Mission selection of {MissionCode} rejected: {Reason}", code, ex.Message);
            return ApiErrors.Conflict(ex.Message);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Already logged with the file name by the store.
            return ApiErrors.Result(StatusCodes.Status500InternalServerError, "storage", "The mission selection could not be saved; see the server log.");
        }
    }
}
