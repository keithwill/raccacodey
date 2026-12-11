using System.Diagnostics.CodeAnalysis;

namespace Raccacodey.Agent.Files;

/// <summary>How tools change files. It decides whether the chat can write somewhere, and copies each file
/// before it is changed.</summary>
public interface IFileChanger
{
    /// <summary>Gets a file ready to be changed, whether or not it exists. Asks the user if it is outside
    /// the chat's folders, or if they want to be asked before edits, so check first what can be checked.
    /// Then waits while any other chat is changing one, so dispose the target soon, and before opening
    /// another.</summary>
    /// <param name="path">An absolute path.</param>
    /// <param name="cancellationToken">Also stops making the copy, but not the change itself.</param>
    Task<FileTargetResult> OpenAsync(string path, CancellationToken cancellationToken);

    /// <summary>What the model has to be told with the result of the tool call, whatever that is: that the
    /// user has added a folder. Null if there is nothing, and once it has been taken.</summary>
    string? TakeNote();
}

/// <summary>What <see cref="IFileChanger.OpenAsync"/> found.</summary>
/// <param name="Target">The file, to be disposed by the caller. Null after an error.</param>
/// <param name="Error">Why the file can't be changed, worded for the model. Null after a success.</param>
public sealed record FileTargetResult(FileTarget? Target, string? Error)
{
    [MemberNotNullWhen(true, nameof(Target))]
    [MemberNotNullWhen(false, nameof(Error))]
    public bool Success => Error is null;
}
