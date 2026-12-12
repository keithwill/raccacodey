using System.Reflection;
using Photino.NET;
using Velopack;
using Velopack.Sources;

namespace Raccacodey.App;

/// <summary>Finds and applies a newer release with Velopack, only when the user asks. Only an installed copy can
/// update itself.</summary>
/// <param name="getWindow">Only called when updating, because the window is created after the services.</param>
public sealed class AppUpdater(Func<PhotinoWindow> getWindow)
{
    private const string RepositoryUrl = "https://github.com/keithwill/raccacodey";

    /// <summary>Set to a folder or URL with releases packed by tools/release.ps1, for development.</summary>
    private const string SourceVariable = "RACCACODEY_UPDATE_SOURCE";

    private readonly UpdateManager _manager = CreateManager();

    /// <summary>False when run from a build or a plain publish, which can't update itself.</summary>
    public bool IsInstalled => _manager.IsInstalled;

    /// <summary>The installed version, or the one the build was given.</summary>
    public string Version => _manager.CurrentVersion?.ToString() ?? BuildVersion();

    /// <summary>Returns null when this is the newest version. Throws when the releases can't be read.</summary>
    public Task<UpdateInfo?> CheckAsync() => _manager.CheckForUpdatesAsync();

    /// <param name="progress">Called with the percent, on any thread.</param>
    public Task DownloadAsync(UpdateInfo update, Action<int> progress) => _manager.DownloadUpdatesAsync(update, progress);

    /// <summary>Starts Velopack's updater, which waits for the app to exit, applies the downloaded update and starts
    /// the new version. Then closes the window, so the app shuts down as it always does.</summary>
    public void RestartInto(UpdateInfo update)
    {
        _manager.WaitExitThenApplyUpdates(update.TargetFullRelease, silent: false, restart: true);
        var window = getWindow();
        window.Invoke(window.Close);
    }

    private static UpdateManager CreateManager() =>
        Environment.GetEnvironmentVariable(SourceVariable) is { Length: > 0 } source
            ? new UpdateManager(source)
            : new UpdateManager(new GithubSource(RepositoryUrl, accessToken: null, prerelease: false));

    // The SDK adds the commit after a +.
    private static string BuildVersion()
    {
        var version = typeof(AppUpdater).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? "";
        return version.Split('+')[0];
    }
}
