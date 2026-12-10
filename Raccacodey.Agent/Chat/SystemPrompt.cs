using Raccacodey.Agent.Tools;

namespace Raccacodey.Agent.Chat;

/// <summary>Writes the system message of a new chat.</summary>
public static class SystemPrompt
{
    /// <summary>How much of <c>AGENTS.md</c> is used, in bytes.</summary>
    internal const int MaxInstructionsLength = 32 * 1024;

    private const string InstructionsFile = "AGENTS.md";

    private const string Introduction = "You are a coding assistant.";

    private const string MarkdownHint =
        "Your responses are rendered as GitHub-flavored Markdown — use fenced code blocks for code, and standard Markdown for emphasis, lists, and tables.";

    /// <summary>Includes the folder's <c>AGENTS.md</c>, unless it is missing, blank or can't be
    /// read.</summary>
    public static string Build(string workingFolder)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(workingFolder);

        // Forward slashes, like every path the tools show.
        List<string> sections =
            [Introduction, MarkdownHint, $"Working folder: {ToolPaths.ToForwardSlashes(workingFolder)}"];

        var instructions = ReadInstructions(Path.Combine(workingFolder, InstructionsFile));
        if (instructions.Length > 0) sections.Add(instructions);

        return string.Join("\n\n", sections);
    }

    private static string ReadInstructions(string path)
    {
        if (!File.Exists(path)) return "";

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
                + $"\n\n[{InstructionsFile} was cut here, because it is longer than 32 KB. Use read_file to see the rest.]";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return "";
        }
    }
}
