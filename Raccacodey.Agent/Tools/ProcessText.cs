using System.Globalization;
using Raccacodey.Agent.Processes;

namespace Raccacodey.Agent.Tools;

/// <summary>What the tools for background processes tell the model.</summary>
internal static class ProcessText
{
    private const int MaxOutputLength = 12_000;

    /// <summary>The end of the output, after a line about what is missing.</summary>
    public static string DescribeOutput(BackgroundProcess process)
    {
        var output = process.ReadOutput(MaxOutputLength);
        var text = output.Text.Length > 0 ? output.Text : "(no output)";

        if (output.FileError is { } error) text = $"[The output isn't being saved any more: {error}]\n{text}";
        if (output.LeftOut == 0) return text;

        var leftOut = output.LeftOut.ToString("N0", CultureInfo.InvariantCulture);
        // Not all of it, because only the last two files are kept.
        var files = output.Files.Count > 0
            ? $" More of the output is in {string.Join(" and ", output.Files.Select(ToolPaths.ToForwardSlashes))}"
            : "";
        return $"[{leftOut} characters left out.{files}]\n{text}";
    }

    public static string DescribeUnknown(string name, ProcessManager manager)
    {
        var names = manager.Processes.Select(process => $"\"{process.Name}\"").ToList();
        return $"There is no background process named \"{name}\". "
            + (names.Count > 0 ? $"These are there: {string.Join(", ", names)}" : "There are no background processes.");
    }
}
