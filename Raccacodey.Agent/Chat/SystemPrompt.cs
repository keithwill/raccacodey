using Raccacodey.Agent.Tools;

namespace Raccacodey.Agent.Chat;

/// <summary>Writes the system message of a new chat.</summary>
public static class SystemPrompt
{
    /// <summary>How much of the instructions file is used, in bytes.</summary>
    internal const int MaxInstructionsLength = 32 * 1024;

    /// <summary>The names of the instructions file, in the order they are tried. Upper and lower case
    /// don't matter, also where the file system tells them apart.</summary>
    private static readonly string[] InstructionsFiles = ["AGENTS.md", "AGENT.md", "CLAUDE.md"];

    /// <summary>The start of the prompt, unless the user has written another.</summary>
    public const string BuiltInText =
        "You are a coding assistant.\n\n"
        + "Your responses are rendered as GitHub-flavored Markdown — use fenced code blocks for code, and standard Markdown for emphasis, lists, and tables.";

    /// <summary>Not part of <see cref="BuiltInText"/>, because a subagent can't start others, and the
    /// user's own text replaces that one.</summary>
    private const string DelegationText =
        "When a task has several parts, or needs a lot of reading, give each part to a subagent with run_subagent, one after the other. Let the subagent read the files it needs, instead of reading them here first. Keep this chat for planning and for putting the results together. Do small tasks yourself.";

    private const string SubagentText =
        "You are working as a subagent on the task in the first message. Nobody can answer questions, so make reasonable assumptions. When you have finished, call subagent_result with what the task asks for, what you changed, and anything that is left to do. Keep it short and leave out the steps. Nothing else you write is passed on.";

    /// <summary>Includes the first of the working folder's <see cref="InstructionsFiles"/> that isn't
    /// missing, blank or impossible to read.</summary>
    /// <param name="text">What the user wants in place of <see cref="BuiltInText"/>, which is used if
    /// this is null or blank.</param>
    /// <param name="workingFolder">The same as <paramref name="scratchFolder"/> when the user hasn't
    /// chosen one.</param>
    /// <param name="otherFolders">The other folders the chat can write in.</param>
    /// <param name="scratchFolder">The chat's own folder for temporary files.</param>
    /// <param name="shell">The name of the shell that commands run in.</param>
    /// <param name="isSubagent">Whether this is for a subagent, which is then told what that means.</param>
    public static string Build(
        string? text, string workingFolder, IReadOnlyList<string> otherFolders, string scratchFolder, string shell,
        bool isSubagent = false) =>
        Build(text, workingFolder, otherFolders, scratchFolder, shell, ReadInstructions, isSubagent);

    /// <summary>Like the other, but with the instructions from <paramref name="readInstructions"/>, which gets
    /// the working folder and returns the text to include, or an empty one.</summary>
    internal static string Build(
        string? text, string workingFolder, IReadOnlyList<string> otherFolders, string scratchFolder, string shell,
        Func<string, string> readInstructions, bool isSubagent = false)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(workingFolder);
        ArgumentNullException.ThrowIfNull(readInstructions);
        ArgumentNullException.ThrowIfNull(otherFolders);
        ArgumentException.ThrowIfNullOrWhiteSpace(scratchFolder);
        ArgumentException.ThrowIfNullOrWhiteSpace(shell);

        List<string> sections = [string.IsNullOrWhiteSpace(text) ? BuiltInText : text.Trim()];
        sections.Add(isSubagent ? SubagentText : DelegationText);
        // Forward slashes, like every path the tools show.
        sections.Add($"Working folder: {ToolPaths.ToForwardSlashes(workingFolder)}");

        // One on each line, because a name can have a comma in it.
        if (otherFolders.Count > 0)
        {
            sections.Add("You can also write in:\n"
                + string.Join('\n', otherFolders.Select(folder => $"- {ToolPaths.ToForwardSlashes(folder)}")));
        }
        if (scratchFolder != workingFolder)
            sections.Add($"Put temporary files in: {ToolPaths.ToForwardSlashes(scratchFolder)}");
        sections.Add($"Commands run in: {shell}");

        var instructions = readInstructions(workingFolder);
        if (instructions.Length > 0) sections.Add(instructions);

        return string.Join("\n\n", sections);
    }

    /// <summary>The first of the folder's <see cref="InstructionsFiles"/> that isn't missing, blank or impossible
    /// to read, or an empty text.</summary>
    internal static string ReadInstructions(string folder) =>
        InstructionsFiles.SelectMany(name => FindFiles(folder, name)).Select(ReadInstructionsFile)
            .FirstOrDefault(text => text.Length > 0) ?? "";

    /// <summary>More than one only where the file system tells upper and lower case apart.</summary>
    private static string[] FindFiles(string folder, string name)
    {
        var options = new EnumerationOptions { MatchCasing = MatchCasing.CaseInsensitive, AttributesToSkip = 0 };
        try
        {
            // The order of the file system isn't always the same.
            return Directory.Exists(folder)
                ? [.. Directory.GetFiles(folder, name, options).Order(StringComparer.Ordinal)]
                : [];
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return [];
        }
    }

    private static string ReadInstructionsFile(string path)
    {
        try
        {
            using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            var bytes = new byte[MaxInstructionsLength];
            var length = file.ReadAtLeast(bytes, bytes.Length, throwOnEndOfStream: false);
            var wasCut = file.ReadByte() >= 0;

            using var reader = new StreamReader(new MemoryStream(bytes, 0, length));
            var text = reader.ReadToEnd();
            if (!wasCut) return text.Trim();

            // The cut can be in the middle of a character, which then reads as U+FFFD.
            return text.TrimEnd('�').Trim()
                + $"\n\n[{Path.GetFileName(path)} was cut here, because it is longer than 32 KB. Use read_file to see the rest.]";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return "";
        }
    }
}
