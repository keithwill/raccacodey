using Raccacodey.Agent.Chat;
using Raccacodey.Agent.Tools;

namespace Raccacodey.Agent.Files;

/// <summary>What a tool is about to do to the text of a file, for the question about it.</summary>
/// <param name="OldText">The whole file as it was when the question was asked, or only the text that is
/// replaced if not <paramref name="IsWholeFile"/>. Empty if there is no file, and null if it isn't UTF-8
/// text.</param>
/// <param name="NewText">What takes its place.</param>
/// <param name="IsEveryMatch">Whether <paramref name="OldText"/> is replaced everywhere in the
/// file.</param>
public sealed record ProposedChange(string? OldText, string NewText, bool IsWholeFile, bool IsEveryMatch)
{
    /// <summary>What a call is about to change in a file, or null if it deletes it. Reads the file for a write.
    /// Throws if the file can't be read, which the tool reports to the model.</summary>
    internal static async Task<ProposedChange?> ReadAsync(
        string toolName, string argumentsJson, string path, CancellationToken cancellationToken)
    {
        if (FileChangeArgs.Parse(toolName, argumentsJson) is not { } args) return null;
        if (args.OldText is not null)
            return new ProposedChange(args.OldText, args.NewText, IsWholeFile: false, args.IsEveryMatch);

        var oldText = File.Exists(path)
            ? TextContent.TryDecode(await File.ReadAllBytesAsync(path, cancellationToken).ConfigureAwait(false))?.Text
            : "";
        return new ProposedChange(oldText, args.NewText, IsWholeFile: true, IsEveryMatch: false);
    }
}
