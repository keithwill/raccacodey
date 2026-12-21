using System.Text.Json;
using System.Text.Json.Serialization;

namespace Raccacodey.Agent.Storage;

/// <summary>
/// The settings, read once when this is created and kept in memory. Only create it while holding
/// the <see cref="DataFolderLock"/>, because reading can move the settings file.
/// </summary>
public sealed class SettingsStore
{
    /// <summary>How the file is written and read. Internal so that unit tests can read one without the disk.</summary>
    internal static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) },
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

    /// <summary>Raised after every <see cref="Update"/>, on the thread that called it. Handlers must
    /// return quickly and not throw.</summary>
    public event Action? Changed;

    /// <summary>
    /// Writes the changed settings and makes them current. If writing fails it throws, and
    /// <see cref="Current"/> stays as it was.
    /// </summary>
    /// <param name="change">Gets the current settings and returns the new ones. No other update can
    /// come in between, so it must be quick.</param>
    public void Update(Func<AppSettings, AppSettings> change)
    {
        ArgumentNullException.ThrowIfNull(change);
        lock (_gate)
        {
            var settings = change(_current);
            AtomicFile.WriteAllText(_paths.SettingsFile, JsonSerializer.Serialize(settings, JsonOptions));
            _current = settings;
        }
        Changed?.Invoke();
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
