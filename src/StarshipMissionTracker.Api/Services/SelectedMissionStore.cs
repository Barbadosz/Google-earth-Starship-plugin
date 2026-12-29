using StarshipMissionTracker.Api.Http;

namespace StarshipMissionTracker.Api.Services;

/// <summary>
/// The user's selected mission code, kept in a one-line text file next to the database so it survives a restart. The file
/// is read on first use and then served from memory: Google Earth polls twice a second. A missing file means "nothing
/// selected"; an invalid one is logged and treated the same. A failed read is not cached: the next call tries again.
/// Singleton, thread-safe.
/// </summary>
public sealed class SelectedMissionStore(string filePath, ILogger<SelectedMissionStore> logger)
{
    /// <summary>A valid file is one mission code (at most 64 characters) and a line end; anything longer is corrupt.</summary>
    private const int MaxFileBytes = 256;

    private readonly Lock _gate = new();
    private bool _loaded;
    private bool _readFailed;
    private string? _code;

    public string FilePath { get; } = filePath;

    /// <summary>The stored mission code (syntactically valid, but the mission may no longer exist), or null.</summary>
    public string? Get()
    {
        lock (_gate)
        {
            if (!_loaded)
            {
                _loaded = TryLoad(out _code);
            }

            return _code;
        }
    }

    /// <summary>Stores the code: file first (temp file + rename), then memory, so a failed write changes nothing.</summary>
    /// <exception cref="IOException">The file cannot be written.</exception>
    /// <exception cref="UnauthorizedAccessException">No permission to write the file.</exception>
    public void Set(string missionCode)
    {
        if (!InputRules.IsValidMissionCode(missionCode))
        {
            throw new ArgumentException(InputRules.MissionCodeRule, nameof(missionCode));
        }

        lock (_gate)
        {
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(FilePath))!);
                var temp = FilePath + ".tmp";
                File.WriteAllText(temp, missionCode + "\n");
                File.Move(temp, FilePath, overwrite: true);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                logger.LogError(ex, "Selected mission {MissionCode} could not be written to {SelectionFile}", missionCode, FilePath);
                throw;
            }

            _code = missionCode;
            _loaded = true;
        }
    }

    /// <summary>False when the file could not be read (for example locked): the caller must not cache that.</summary>
    private bool TryLoad(out string? code)
    {
        code = null;
        try
        {
            var file = new FileInfo(FilePath);
            if (!file.Exists)
            {
                logger.LogDebug("No stored mission selection ({SelectionFile})", FilePath);
                return true;
            }

            var text = file.Length <= MaxFileBytes ? File.ReadAllText(FilePath).Trim() : null;
            if (!InputRules.IsValidMissionCode(text))
            {
                logger.LogWarning("Stored mission selection in {SelectionFile} is not a mission code; ignored", FilePath);
                return true;
            }

            code = text;
            logger.LogInformation("Stored mission selection: {MissionCode} ({SelectionFile})", code, FilePath);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Retried on every call (twice a second while polled), so only the first failure is an error.
            logger.Log(
                _readFailed ? LogLevel.Debug : LogLevel.Error,
                ex, "Stored mission selection {SelectionFile} could not be read; will retry", FilePath);
            _readFailed = true;
            return false;
        }
    }
}
