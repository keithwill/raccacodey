using DiffPlex;
using DiffPlex.DiffBuilder;
using DiffPlex.DiffBuilder.Model;

namespace Raccacodey.Agent.Chat;

public enum DiffLineKind
{
    Unchanged,
    Added,
    Removed,
}

/// <summary>Part of a line. <paramref name="IsChanged"/> marks the words that differ, in a line that
/// was changed and not added or removed as a whole.</summary>
public sealed record DiffSegment(string Text, bool IsChanged);

/// <summary>A line of a diff. A changed line is there twice, as removed and as added.</summary>
/// <param name="OldNumber">Its number in the old text, from 1. Null for an added line.</param>
/// <param name="NewNumber">Its number in the new text. Null for a removed line.</param>
public sealed record DiffLine(DiffLineKind Kind, int? OldNumber, int? NewNumber, IReadOnlyList<DiffSegment> Segments);

/// <summary>Lines that are all unchanged, and can be folded, or that are all changed. In a changed block
/// the removed lines come first.</summary>
public sealed record DiffBlock(bool IsUnchanged, IReadOnlyList<DiffLine> Lines);

/// <summary>A diff that is ready to be shown.</summary>
/// <param name="IsTooLarge">The texts are so large that comparing or showing them could freeze the
/// window. There are no blocks then.</param>
public sealed record DiffDocument(IReadOnlyList<DiffBlock> Blocks, int Added, int Removed, bool IsTooLarge)
{
    internal static readonly DiffDocument TooLarge = new([], 0, 0, IsTooLarge: true);

    /// <summary>Whether no line differs. The line endings still can.</summary>
    public bool IsEmpty => Added == 0 && Removed == 0 && !IsTooLarge;
}

/// <summary>Compares two texts by line, and changed lines by word. The kind of line ending doesn't
/// count.</summary>
public static class DiffModelBuilder
{
    private const int MaxChars = 400_000;
    private const int MaxLines = 4000;

    // Comparing the words of one very long line, as in a minified file, can take many seconds.
    private const int MaxLineLength = 20_000;

    private static readonly SideBySideDiffBuilder Builder = new(new Differ());

    public static DiffDocument Build(string oldText, string newText)
    {
        // Otherwise the end of the last line would show as one more line, which is empty.
        if (IsEmptyOrEndsWithNewLine(oldText) && IsEmptyOrEndsWithNewLine(newText))
        {
            oldText = WithoutLastNewLine(oldText);
            newText = WithoutLastNewLine(newText);
        }

        // Before comparing, because that is what takes the time.
        if (oldText.Length + newText.Length > MaxChars || HasTooMuchInLines(oldText) || HasTooMuchInLines(newText))
            return DiffDocument.TooLarge;

        var model = Builder.BuildDiffModel(oldText, newText, ignoreWhitespace: false);
        var blocks = new List<DiffBlock>();
        int added = 0, removed = 0;

        // Both sides have the same number of lines, with imaginary ones where the other has more.
        var (old, updated) = (model.OldText.Lines, model.NewText.Lines);
        for (var start = 0; start < old.Count;)
        {
            var isUnchanged = old[start].Type == ChangeType.Unchanged;
            var end = start;
            while (end < old.Count && old[end].Type == ChangeType.Unchanged == isUnchanged) end++;

            var lines = new List<DiffLine>();
            if (isUnchanged)
            {
                for (var i = start; i < end; i++)
                    lines.Add(new DiffLine(DiffLineKind.Unchanged, old[i].Position, updated[i].Position, GetSegments(updated[i])));
            }
            else
            {
                foreach (var line in old[start..end].Where(line => line.Type != ChangeType.Imaginary))
                    lines.Add(new DiffLine(DiffLineKind.Removed, line.Position, null, GetSegments(line)));
                removed += lines.Count;

                foreach (var line in updated[start..end].Where(line => line.Type != ChangeType.Imaginary))
                    lines.Add(new DiffLine(DiffLineKind.Added, null, line.Position, GetSegments(line)));
                added += lines.Count(line => line.Kind == DiffLineKind.Added);
            }
            blocks.Add(new DiffBlock(isUnchanged, lines));
            start = end;
        }

        return new DiffDocument(blocks, added, removed, IsTooLarge: false);
    }

    private static List<DiffSegment> GetSegments(DiffPiece line)
    {
        // The color of the line already says that all of it was added or removed.
        if (line.Type != ChangeType.Modified || line.SubPieces.Count == 0) return [new DiffSegment(line.Text ?? "", false)];

        return [.. line.SubPieces
            .Where(piece => piece.Type != ChangeType.Imaginary)
            .Select(piece => new DiffSegment(piece.Text ?? "", piece.Type != ChangeType.Unchanged))];
    }

    private static bool HasTooMuchInLines(string text)
    {
        var count = 0;
        foreach (var line in text.AsSpan().EnumerateLines())
        {
            if (++count > MaxLines || line.Length > MaxLineLength) return true;
        }
        return false;
    }

    private static bool IsEmptyOrEndsWithNewLine(string text) => text.Length == 0 || text[^1] == '\n';

    private static string WithoutLastNewLine(string text) =>
        text.EndsWith("\r\n", StringComparison.Ordinal) ? text[..^2] : text.Length > 0 ? text[..^1] : text;
}
