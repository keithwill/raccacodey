using System.Text.Json;
using System.Text.Json.Serialization;

namespace Raccacodey.Agent.Storage;

/// <summary>
/// The settings, read once when this is created and kept in memory. Only create it while holding
/// the <see cref="DataFolderLock"/>, because reading can move the settings file.
/// </summary>
public sealed class SettingsStore
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        // Otherwise a server without a URL would be read as one whose URL is null.
        RespectNullableAnnotations = true,
        RespectRequiredConstructorParameters = true,
    };

    private readonly AppPaths _paths;
    private readonly Lock _gate = new();
    private volatile AppSettings _current;

    public SettingsStore(AppPaths paths)
    {
        ArgumentNullException.ThrowIfNull(paths);
        _paths = paths;
        _current = Load(paths);
    }

    public AppSettings Current => _current;

    /// <summary>
    /// Writes the settings and makes them current. If writing fails it throws, and
    /// <see cref="Current"/> stays as it was.
    /// </summary>
    public void Save(AppSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        lock (_gate)
        {
            AtomicFile.WriteAllText(_paths.SettingsFile, JsonSerializer.Serialize(settings, JsonOptions));
            _current = settings;
        }
    }

    private static AppSettings Load(AppPaths paths)
    {
        if (!File.Exists(paths.SettingsFile)) return new AppSettings();

        try
        {
            var settings = JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(paths.SettingsFile), JsonOptions);
            if (settings is not null) return settings;
        }
        catch (JsonException)
        {
            // Set aside below.
        }

        File.Move(paths.SettingsFile, paths.InvalidSettingsFile, overwrite: true);
        return new AppSettings();
    }
}
