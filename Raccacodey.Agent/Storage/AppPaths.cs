namespace Raccacodey.Agent.Storage;

/// <summary>
/// Where Raccacodey's own files are. No other class works out these paths. Creating one doesn't
/// touch the disk.
/// </summary>
public sealed class AppPaths
{
    /// <summary>The environment variable that overrides the data folder.</summary>
    public const string DataFolderVariable = "RACCACODEY_DATA_DIR";

    public AppPaths(string root)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(root);
        Root = Path.GetFullPath(root);
    }

    /// <summary>The data folder, which holds everything else.</summary>
    public string Root { get; }

    public string SettingsFile => Path.Combine(Root, "settings.json");

    /// <summary>Where a settings file that can't be parsed is moved.</summary>
    public string InvalidSettingsFile => Path.Combine(Root, "settings.invalid.json");

    public string LockFile => Path.Combine(Root, "raccacodey.lock");

    /// <summary>WebView2's own data. Only used on Windows.</summary>
    public string WebViewFolder => Path.Combine(Root, "webview");

    /// <summary>Holds the output of background processes. It is emptied when the app starts.</summary>
    public string ProcessesFolder => Path.Combine(Root, "processes");

    /// <summary>Holds a folder for each saved chat, named by its id.</summary>
    public string SessionsFolder => Path.Combine(Root, "sessions");

    public string SessionFolder(Guid id) => Path.Combine(SessionsFolder, id.ToString());

    /// <summary>What the list of chats needs, so that it can be filled without reading whole chats.</summary>
    public string SessionFile(Guid id) => Path.Combine(SessionFolder(id), "session.json");

    public string ChatFile(Guid id) => Path.Combine(SessionFolder(id), "chat.json");

    /// <summary>The working folder of a chat for which the user hasn't chosen one.</summary>
    public string ScratchFolder(Guid id) => Path.Combine(SessionFolder(id), "scratch");

    /// <summary>Copies of the files a chat has changed, as they were before. Apart from the scratch
    /// folder, because the chat's tools can write there.</summary>
    public string BackupsFolder(Guid id) => Path.Combine(SessionFolder(id), "backups");

    /// <summary>The images the user sent in a chat, which <c>chat.json</c> names.</summary>
    public string ImagesFolder(Guid id) => Path.Combine(SessionFolder(id), "images");

    /// <summary>
    /// Uses the folder named by <see cref="DataFolderVariable"/>, or the user's local app data
    /// folder when it is missing or blank.
    /// </summary>
    public static AppPaths FromEnvironment()
    {
        var root = Environment.GetEnvironmentVariable(DataFolderVariable);
        if (!string.IsNullOrWhiteSpace(root)) return new AppPaths(root);

        // Without DoNotVerify this is an empty string on Linux when ~/.local/share doesn't exist yet.
        var localAppData = Environment.GetFolderPath(
            Environment.SpecialFolder.LocalApplicationData, Environment.SpecialFolderOption.DoNotVerify);
        return new AppPaths(Path.Combine(localAppData, "Raccacodey"));
    }
}
