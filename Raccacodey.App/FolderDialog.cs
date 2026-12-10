using Photino.NET;

namespace Raccacodey.App;

/// <summary>The system's dialog for choosing a folder. Components can't ask for the window itself,
/// because it isn't among the services.</summary>
/// <param name="getWindow">Only called when the dialog is shown, because the window is created after
/// the services.</param>
public sealed class FolderDialog(Func<PhotinoWindow> getWindow)
{
    /// <summary>Returns null if the user cancels.</summary>
    /// <param name="startFolder">Where the dialog opens. Null for the user's documents.</param>
    public async Task<string?> ShowAsync(string? startFolder)
    {
        var folders = await getWindow().ShowOpenFolderAsync("Choose folder", startFolder);
        return folders.FirstOrDefault();
    }
}
