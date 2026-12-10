using System.Text;

namespace Raccacodey.Agent.Commands;

/// <summary>
/// Turns what a program writes for a terminal into plain lines. Color codes and other escape sequences
/// are removed, and of a line that is redrawn with <c>\r</c> only the last version is kept. Each stream
/// needs its own, and several can add to the same output.
/// </summary>
internal sealed class TerminalText(CommandOutput output)
{
    /// <summary>A longer line is passed on in pieces, which a later <c>\r</c> can't take back.</summary>
    private const int MaxHeldLength = 8_000;

    private enum Escape
    {
        None,

        /// <summary>After the escape character.</summary>
        Started,

        /// <summary>After <c>ESC [</c>, up to a letter. Colors are among these.</summary>
        Control,

        /// <summary>After <c>ESC ]</c> and the like, up to BEL or <c>ESC \</c>. Window titles and links
        /// are among these.</summary>
        Text,
    }

    private readonly StringBuilder _line = new();
    private Escape _escape;
    private bool _returned;
    private bool _passedOnStart;

    public void Append(ReadOnlySpan<char> text)
    {
        foreach (var character in text)
        {
            if (IsInEscape(character)) continue;

            if (character == '\n')
            {
                EndLine();
            }
            else if (character == '\r')
            {
                // The line is only replaced once something follows, so that \r\n just ends it.
                _returned = true;
            }
            else
            {
                if (_returned) StartOver();
                if (_line.Length >= MaxHeldLength && !char.IsLowSurrogate(character)) PassOnStart();
                _line.Append(character);
            }
        }
    }

    /// <summary>Passes on a last line that has no line break.</summary>
    public void Complete()
    {
        if (_line.Length > 0 || _passedOnStart) EndLine();
    }

    private bool IsInEscape(char character)
    {
        if (character == '\e')
        {
            _escape = Escape.Started;
            return true;
        }
        if (_escape == Escape.None) return false;

        // A sequence that is cut off mustn't swallow the lines after it.
        if (character is '\r' or '\n')
        {
            _escape = Escape.None;
            return false;
        }

        _escape = _escape switch
        {
            Escape.Started => character switch
            {
                '[' => Escape.Control,
                ']' or 'P' or 'X' or '^' or '_' => Escape.Text,
                // Another character follows, as in ESC ( B.
                >= ' ' and <= '/' => Escape.Started,
                _ => Escape.None,
            },
            Escape.Control when character is >= '@' and <= '~' => Escape.None,
            Escape.Text when character == '\a' => Escape.None,
            _ => _escape,
        };
        return true;
    }

    private void EndLine()
    {
        output.Append(_line.ToString(), endsLine: true);
        _line.Clear();
        _returned = false;
        _passedOnStart = false;
    }

    private void StartOver()
    {
        _returned = false;
        if (_passedOnStart) EndLine();
        _line.Clear();
    }

    private void PassOnStart()
    {
        output.Append(_line.ToString(), endsLine: false);
        _line.Clear();
        _passedOnStart = true;
    }
}
