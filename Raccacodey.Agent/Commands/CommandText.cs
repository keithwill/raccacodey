using System.Globalization;
using System.Text;

namespace Raccacodey.Agent.Commands;

/// <summary>A piece of a command, to be shown as it is.</summary>
/// <param name="IsMarked">Whether it is in one of the marked ranges.</param>
/// <param name="IsCode">Whether the text is a code such as <c>U+202E</c>, which stands for a character
/// that couldn't be seen.</param>
public sealed record CommandSegment(string Text, bool IsMarked, bool IsCode);

/// <summary>Prepares a command for the screen, so that invisible characters can't make it look like
/// another one.</summary>
public static class CommandText
{
    /// <param name="marked">Parts of the command in their order, such as
    /// <see cref="CommandQuestion.Uncovered"/>.</param>
    public static IReadOnlyList<CommandSegment> Split(string command, IReadOnlyList<Range> marked)
    {
        ArgumentNullException.ThrowIfNull(command);
        ArgumentNullException.ThrowIfNull(marked);

        var segments = new List<CommandSegment>();
        var plain = new StringBuilder();
        var isPlainMarked = false;

        for (int i = 0, length; i < command.Length; i += length)
        {
            var position = i;
            var isMarked = marked.Any(range => range.Start.Value <= position && position < range.End.Value);

            // One half of an emoji on its own isn't a character, and only has its number.
            length = Rune.TryGetRuneAt(command, i, out var rune) ? rune.Utf16SequenceLength : 1;
            var value = rune == default ? command[i] : rune.Value;
            var isLineBreak = value == '\n' || (value == '\r' && i + 1 < command.Length && command[i + 1] == '\n');

            if (isLineBreak || value is ' ' or '\t' || (rune != default && IsVisible(rune)))
            {
                if (isMarked != isPlainMarked) EndPlain();
                isPlainMarked = isMarked;
                plain.Append(command, i, length);
            }
            else
            {
                EndPlain();
                segments.Add(new CommandSegment($"U+{value:X4}", isMarked, IsCode: true));
            }
        }
        EndPlain();
        return segments;

        void EndPlain()
        {
            if (plain.Length == 0) return;
            segments.Add(new CommandSegment(plain.ToString(), isPlainMarked, IsCode: false));
            plain.Clear();
        }
    }

    /// <summary>The whole text with those codes in it, for where they can't look different.</summary>
    public static string Show(string text) => string.Concat(Split(text, []).Select(segment => segment.Text));

    private static bool IsVisible(Rune rune) =>
        Rune.GetUnicodeCategory(rune) is not (UnicodeCategory.Control or UnicodeCategory.Format
            or UnicodeCategory.SpaceSeparator or UnicodeCategory.LineSeparator or UnicodeCategory.ParagraphSeparator
            or UnicodeCategory.OtherNotAssigned)
        // Letters, marks and a symbol that are blank all the same.
        && rune.Value is not (0x034F or 0x115F or 0x1160 or 0x17B4 or 0x17B5 or (>= 0x180B and <= 0x180F)
            or 0x2800 or 0x3164 or (>= 0xFE00 and <= 0xFE0F) or 0xFFA0 or (>= 0xE0100 and <= 0xE01EF));
}
