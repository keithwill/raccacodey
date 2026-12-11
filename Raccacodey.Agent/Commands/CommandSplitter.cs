using System.Globalization;

namespace Raccacodey.Agent.Commands;

/// <summary>Whose rules a command is read with.</summary>
internal enum ShellSyntax
{
    /// <summary>Both versions.</summary>
    PowerShell,

    /// <summary>Also for sh. What the two read differently isn't accepted.</summary>
    Bash,
}

/// <summary>One call of a program in a command, with its redirections.</summary>
/// <param name="Start">Where it is in the command.</param>
/// <param name="Words">As they are written, with any quotes and escapes, and without the redirections.
/// There is always one.</param>
internal sealed record CommandPart(int Start, int Length, IReadOnlyList<string> Words);

/// <param name="Parts">Null means that the command can only be run once.</param>
/// <param name="Reason">A short sentence for the user on why that is, or null if there are parts.</param>
internal sealed record SplitCommand(IReadOnlyList<CommandPart>? Parts, string? Reason);

/// <summary>Splits a command into the programs it calls. What runs without asking depends on it, so it
/// accepts only what it knows, and <c>CommandSplitterShellTests</c> compares it with the real
/// shells.</summary>
internal static class CommandSplitter
{
    internal const string SeveralLines = "It has several lines.";
    internal const string InvisibleCharacter = "It has invisible characters.";
    internal const string OpenQuote = "A quote isn't closed.";
    internal const string CurlyQuote = "It has curly quotes.";
    internal const string OpenEscape = "It ends with an escape character.";
    internal const string Substitution = "It inserts the result of other code.";
    internal const string Redirection = "It redirects to or from a file.";
    internal const string Background = "It runs something in the background or with \"&\".";
    internal const string Block = "It has parentheses or braces.";
    internal const string Comment = "It has a comment.";
    internal const string EmptyPart = "A part of it is empty.";
    internal const string Keyword = "It uses a keyword of the shell.";
    internal const string UnknownProgram = "A part of it doesn't start with the name of a program.";
    internal const string UnknownWord = "It has a word that the shell can read in another way.";

    public static SplitCommand Split(string command, ShellSyntax syntax)
    {
        var reader = new Reader(command, syntax);
        return reader.Read() ? new SplitCommand(reader.Parts, null) : new SplitCommand(null, reader.Reason);
    }

    // Case matters in Bash. "function" and "select" aren't keywords in sh, but are in Bash.
    private static readonly HashSet<string> BashKeywords =
    [
        "[[", "case", "coproc", "do", "done", "elif", "else", "esac", "fi", "for", "function", "if", "in",
        "select", "then", "time", "until", "while",
    ];

    // Not "type", which is also the alias of a filter and only a keyword inside a class.
    private static readonly HashSet<string> PowerShellKeywords = new(StringComparer.OrdinalIgnoreCase)
    {
        "begin", "break", "catch", "class", "clean", "configuration", "continue", "data", "define", "do",
        "dynamicparam", "else", "elseif", "end", "enum", "exit", "filter", "finally", "for", "foreach", "from",
        "function", "if", "in", "inlinescript", "parallel", "param", "process", "return", "sequence", "switch",
        "throw", "trap", "try", "until", "using", "var", "while", "workflow",
    };

    /// <summary>Goes through the command once, from left to right. The methods return false, with the
    /// <see cref="Reason"/> set, at the first thing that isn't accepted.</summary>
    private sealed class Reader(string command, ShellSyntax syntax)
    {
        private readonly bool _isPowerShell = syntax == ShellSyntax.PowerShell;
        private int _position;

        // The part that is being read. It has started once there is a word or a redirection.
        private List<string> _words = [];
        private int? _partStart;
        private int _partEnd;

        public List<CommandPart> Parts { get; } = [];

        public string? Reason { get; private set; }

        public bool Read()
        {
            if (!CheckCharacters()) return false;

            while (true)
            {
                while (Peek() is ' ' or '\t') _position++;

                if (Peek() is null)
                {
                    // A semicolon can end the command. The others need something after them.
                    if (_partStart is null && Parts.Count > 0 && command.TrimEnd(' ', '\t')[^1] == ';') return true;
                    return EndPart();
                }

                if (SeparatorLength() is var length and > 0)
                {
                    if (!EndPart()) return false;
                    _position += length;
                }
                else
                {
                    _partStart ??= _position;
                    if (!ReadWordOrRedirection()) return false;
                    _partEnd = _position;
                }
            }
        }

        private char? Peek(int offset = 0) =>
            _position + offset < command.Length ? command[_position + offset] : null;

        private bool Fail(string reason)
        {
            Reason = reason;
            return false;
        }

        /// <summary>Looks for what isn't accepted anywhere, not even in quotes.</summary>
        private bool CheckCharacters()
        {
            if (command.AsSpan().ContainsAny('\r', '\n')) return Fail(SeveralLines);

            for (var i = 0; i < command.Length; i++)
            {
                var c = command[i];
                if (c is ' ' or '\t') continue;

                // Some format characters need two chars, so this looks at the text and not at the char.
                var category = CharUnicodeInfo.GetUnicodeCategory(command, i);
                if (char.IsWhiteSpace(c)
                    || category is UnicodeCategory.Control or UnicodeCategory.Format or UnicodeCategory.Surrogate)
                {
                    return Fail(InvisibleCharacter);
                }
                if (char.IsHighSurrogate(c)) i++;

                // For PowerShell these are quotes like the straight ones.
                if (_isPowerShell && c is >= '\u2018' and <= '\u201E') return Fail(CurlyQuote);
            }
            return true;
        }

        private int SeparatorLength() => (Peek(), Peek(1)) switch
        {
            ('|', '|') or ('&', '&') => 2,
            ('|', _) or (';', _) => 1,
            _ => 0,
        };

        private bool IsAtEndOfWord() => Peek() is null or ' ' or '\t' || SeparatorLength() > 0;

        private bool EndPart()
        {
            if (_partStart is not { } start || _words.Count == 0) return Fail(EmptyPart);

            Parts.Add(new CommandPart(start, _partEnd - start, _words));
            _words = [];
            _partStart = null;
            return true;
        }

        private bool ReadWordOrRedirection()
        {
            var start = _position;
            if (!(_isPowerShell ? ReadPowerShellWord() : ReadBashWord())) return false;

            var word = command[start.._position];
            if (Peek() != '>') return AddWord(word);

            // What is before it can be the number of a stream, or in Bash the word before the redirection.
            // In PowerShell a ">" inside a word is a part of that word.
            var isStream = word.Length == 0
                || (_isPowerShell ? word is "*" or [>= '1' and <= '6'] : word is [>= '0' and <= '9']);
            if (isStream) return ReadRedirection(word);
            if (_isPowerShell || word.All(char.IsAsciiDigit)) return Fail(Redirection);
            return AddWord(word) && ReadRedirection("");
        }

        /// <summary>Reads what follows the number of a stream, from the "&gt;" on.</summary>
        private bool ReadRedirection(string stream)
        {
            // Before the name of the program, PowerShell takes ">" for that name.
            if (_isPowerShell && _words.Count == 0) return Fail(Redirection);
            _position++;

            if (Peek() == '&')
            {
                var isAccepted = (stream, Peek(1)) is ("2", '1') or ("1" or "", '2')
                    || (_isPowerShell && (stream, Peek(1)) is ("*", '1'));
                if (!isAccepted) return Fail(Redirection);
                _position += 2;
            }
            else
            {
                while (Peek() is ' ' or '\t') _position++;
                var nothing = _isPowerShell ? "$null" : "/dev/null";
                var comparison = _isPowerShell ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
                if (!command.AsSpan(_position).StartsWith(nothing, comparison)) return Fail(Redirection);
                _position += nothing.Length;
            }
            return IsAtEndOfWord() || Fail(Redirection);
        }

        private bool AddWord(string word)
        {
            if (_words.Count == 0 && !(_isPowerShell ? CheckPowerShellProgram(word) : CheckBashProgram(word)))
                return false;
            _words.Add(word);
            return true;
        }

        private bool CheckPowerShellProgram(string word)
        {
            if (PowerShellKeywords.Contains(word)) return Fail(Keyword);

            // The others start an expression. A dot runs a script in the shell itself, also if the name
            // follows without a space.
            var isProgram = word[0] switch
            {
                '"' or '\'' or '$' or '[' or ']' or '!' or '+' or ',' or ':' => false,
                '.' => word.Length > 1 && (word[1] is '.' or '/' or '\\' || char.IsLetter(word[1])),
                var c => !IsDash(c) && !char.IsDigit(c),
            };
            return isProgram || Fail(UnknownProgram);
        }

        private bool CheckBashProgram(string word)
        {
            if (BashKeywords.Contains(word)) return Fail(Keyword);
            // Such as "A=1" or "A+=1". The ones with an index aren't accepted as words.
            var isAssignment = word.IndexOf('=') is var equals and > 0
                && IsBashName(word.AsSpan(0, equals).TrimEnd('+'));
            // Bash takes a command that starts with "-" for an option of its own.
            return (word[0] is not ('!' or '-') && !isAssignment) || Fail(UnknownProgram);
        }

        /// <summary>Stops at the end of the word or at a "&gt;".</summary>
        private bool ReadBashWord()
        {
            var start = _position;
            while (!IsAtEndOfWord() && Peek() != '>')
            {
                switch (Peek())
                {
                    case '\'':
                        if (!ReadSingleQuotes()) return false;
                        break;
                    case '"':
                        if (!ReadDoubleQuotes()) return false;
                        break;
                    case '\\':
                        if (!ReadEscape()) return false;
                        break;
                    case '$' when Peek(1) is '\'' or '"':
                        return Fail(UnknownWord);
                    case '[' when IsBashName(command.AsSpan(start, _position - start)):
                        // It can be the index of an array, where spaces and separators don't count.
                        return Fail(UnknownWord);
                    default:
                        if (!ReadPlain(isStart: _position == start)) return false;
                        break;
                }
            }
            return true;
        }

        /// <summary>Stops at the end of the word or at a "&gt;". What PowerShell takes for one word can
        /// have several pieces: after a comma, and after the colon of a parameter, the next one is read as
        /// if a word started there.</summary>
        private bool ReadPowerShellWord()
        {
            var start = _position;
            var isStart = true;
            var isParameter = false;
            var isLabel = false;
            while (!IsAtEndOfWord() && Peek() != '>')
            {
                var c = Peek();
                if (isStart)
                {
                    isParameter = c is { } first && IsDash(first);
                    isLabel = c == ':';
                    if (c is '@' or ']' || IsVerbatim()) return Fail(UnknownWord);
                    if (c is '"' or '\'' or '$')
                    {
                        // Right after these, something new can start, such as a comment.
                        if (!(c == '$' ? ReadVariable() : ReadQuotes())) return false;
                        if (!IsAtEndOfWord() && Peek() != ',') return Fail(UnknownWord);
                        isStart = false;
                        continue;
                    }
                }

                switch (c)
                {
                    case '\'' or '"':
                        if (!ReadQuotes()) return false;
                        break;
                    case '`':
                        // It escapes nothing in the name of a parameter or in a label such as ":a", and
                        // white space not always.
                        if (isParameter || isLabel || Peek(1) is ' ' or '\t') return Fail(UnknownWord);
                        if (!ReadEscape()) return false;
                        break;
                    case '.' when Peek(1) is '"' or '\'' or '$':
                        // The dot can be on its own, and something new then starts after the quotes.
                        return Fail(UnknownWord);
                    default:
                        if (!ReadPlain(isStart)) return false;
                        break;
                }
                isStart = c == ',' || (c == ':' && isParameter);
            }
            return true;
        }

        /// <summary>Whether <c>--%</c> is here, after which quotes and semicolons don't count. It still
        /// works with backticks in it.</summary>
        private bool IsVerbatim() =>
            command.AsSpan(_position).TrimStart('`') is ['-', ..]
            && command[_position..].Replace("`", "").StartsWith("--%", StringComparison.Ordinal);

        /// <summary>Reads a variable that starts a word, with a path or a property after it.</summary>
        private bool ReadVariable()
        {
            if (Peek(1) is '(' or '{') return Fail(Substitution);
            _position++;
            while (Peek() is { } c && (char.IsLetterOrDigit(c) || c is '_' or ':' or '.' or '\\' or '/' or '-' or '?' or '$'))
                _position++;
            return true;
        }

        /// <summary>Reads one character outside quotes that has no meaning of its own in a word.</summary>
        private bool ReadPlain(bool isStart)
        {
            switch (Peek())
            {
                case '#' when isStart:
                    return Fail(Comment);
                case '$' when Peek(1) is '(' or '{':
                    return Fail(Substitution);
                case '$' when !_isPowerShell && Peek(1) == '[':
                    return Fail(Substitution);
                case '`' when !_isPowerShell:
                    return Fail(Substitution);
                case '(' or ')' or '{' or '}':
                    return Fail(Block);
                case '<':
                    return Fail(Redirection);
                case '&':
                    return Fail(Background);
                default:
                    _position++;
                    return true;
            }
        }

        private bool ReadEscape()
        {
            if (Peek(1) is null) return Fail(OpenEscape);
            if (IsEscapedBackslash()) return Fail(UnknownWord);
            _position += 2;
            return true;
        }

        /// <summary>Git Bash takes one of two backslashes away when it reads its arguments, before it looks
        /// at the command. The next character may then not be escaped any more.</summary>
        private bool IsEscapedBackslash() => !_isPowerShell && Peek(1) == '\\';

        private bool ReadQuotes() => Peek() == '"' ? ReadDoubleQuotes() : ReadSingleQuotes();

        private bool ReadSingleQuotes()
        {
            while (true)
            {
                var end = command.IndexOf('\'', _position + 1);
                if (end < 0) return Fail(OpenQuote);
                _position = end + 1;
                // In PowerShell two of them are one in the text.
                if (!_isPowerShell || Peek() != '\'') return true;
            }
        }

        private bool ReadDoubleQuotes()
        {
            _position++;
            while (true)
            {
                switch (Peek())
                {
                    case null:
                        return Fail(OpenQuote);
                    case '"' when _isPowerShell && Peek(1) == '"':
                        _position += 2;
                        break;
                    case '"':
                        _position++;
                        return true;
                    case '$' when Peek(1) is '(' or '{' || (!_isPowerShell && Peek(1) == '['):
                        return Fail(Substitution);
                    case '`' when !_isPowerShell:
                        return Fail(Substitution);
                    case '`' or '\\' when Peek() == (_isPowerShell ? '`' : '\\'):
                        if (Peek(1) is null) return Fail(OpenQuote);
                        if (IsEscapedBackslash()) return Fail(UnknownWord);
                        // "Not accepted" also holds for an escaped one.
                        _position += Peek(1) == '$' ? 1 : 2;
                        break;
                    default:
                        _position++;
                        break;
                }
            }
        }

        private static bool IsDash(char c) => c is '-' or '\u2013' or '\u2014' or '\u2015';

        private static bool IsBashName(ReadOnlySpan<char> text) =>
            text.Length > 0 && !char.IsAsciiDigit(text[0])
            && !text.ContainsAnyExcept("ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz0123456789_");
    }
}
