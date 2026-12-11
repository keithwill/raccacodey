using System.Globalization;
using System.Text;
using Raccacodey.Agent.Tools;

namespace Raccacodey.Agent.Commands;

/// <summary>
/// Collects the output of one command. Short output is returned whole. Of longer output it keeps only
/// the start and the end in memory, and saves all of it to a file in the chat's scratch folder, which
/// the model can read. Not safe for several threads at once.
/// </summary>
/// <param name="report">Gets everything that is added, as it comes.</param>
internal sealed class CommandOutput(string scratchFolder, Action<string>? report = null)
{
    /// <summary>The folder for the files, in the scratch folder.</summary>
    public const string FolderName = "output";

    private const int HeadLength = 3_000;
    private const int TailLength = 9_000;

    /// <summary>Output up to this length is returned whole.</summary>
    internal const int MaxWholeLength = HeadLength + TailLength;

    internal const int MaxFileMegabytes = 20;
    private const long MaxFileBytes = MaxFileMegabytes * 1024 * 1024;

    private readonly StringBuilder _head = new();
    // Holds up to twice what is needed, so that it isn't cut for every line.
    private readonly StringBuilder _tail = new();
    private long _length;

    // A line break is only added once something follows it, so there is none at the end.
    private bool _breakPending;

    // Keeps the first half of a character whose second half comes with the next text.
    private readonly Encoder _encoder = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false).GetEncoder();
    private FileStream? _file;
    private string? _filePath;
    private string? _fileError;
    private bool _fileIsFull;

    public void Append(ReadOnlySpan<char> text, bool endsLine)
    {
        if (_breakPending) Add("\n");
        Add(text);
        report?.Invoke(_breakPending ? $"\n{text}" : text.ToString());
        _breakPending = endsLine;
    }

    /// <summary>Closes the file and returns the output for the model. Nothing can be added
    /// afterwards.</summary>
    public string Complete()
    {
        try
        {
            _file?.Dispose();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _fileError = ex.Message;
        }

        if (_length <= MaxWholeLength) return $"{_head}{_tail}";

        var head = CutHead(_head.ToString());
        var tail = CutTail(_tail.ToString(), TailLength);
        var leftOut = (_length - head.Length - tail.Length).ToString("N0", CultureInfo.InvariantCulture);
        return $"{head.TrimEnd('\n')}\n[{leftOut} characters left out. {DescribeFile()}]\n{tail}";
    }

    private void Add(ReadOnlySpan<char> text)
    {
        if (_length <= MaxWholeLength && _length + text.Length > MaxWholeLength) StartFile();
        _length += text.Length;
        Save(text);

        var forHead = Math.Min(text.Length, HeadLength - _head.Length);
        _head.Append(text[..forHead]);
        _tail.Append(text[forHead..]);

        // One more than is returned, to see whether the rest starts with a whole line.
        if (_tail.Length > 2 * TailLength) _tail.Remove(0, _tail.Length - (TailLength + 1));
    }

    private void StartFile()
    {
        try
        {
            var folder = Path.Combine(scratchFolder, FolderName);
            Directory.CreateDirectory(folder);

            var number = 1;
            do _filePath = Path.Combine(folder, $"command-{number++}.txt");
            while (Path.Exists(_filePath));

            _file = new FileStream(_filePath, FileMode.CreateNew, FileAccess.Write, FileShare.Read);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _fileError = ex.Message;
            return;
        }

        // Nothing has been cut from either yet.
        Save(_head.ToString());
        Save(_tail.ToString());
    }

    private void Save(ReadOnlySpan<char> text)
    {
        if (_file is null || _fileError is not null || _fileIsFull) return;

        var bytes = new byte[_encoder.GetByteCount(text, flush: false)];
        _encoder.GetBytes(text, bytes, flush: false);

        var room = MaxFileBytes - _file.Position;
        var count = bytes.Length;
        if (count > room)
        {
            _fileIsFull = true;
            count = (int)room;
            // Not in the middle of a character, whose other bytes all start with the bits 10.
            while (count > 0 && (bytes[count] & 0xC0) == 0x80) count--;
        }

        try
        {
            _file.Write(bytes, 0, count);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _fileError = ex.Message;
        }
    }

    private string DescribeFile()
    {
        if (_fileError is not null) return $"The full output couldn't be saved: {_fileError}";

        var path = ToolPaths.ToForwardSlashes(_filePath!);
        return _fileIsFull
            ? $"The output was too long to save all of it. Its first {MaxFileMegabytes} MB are in {path}"
            : $"The full output is in {path}";
    }

    // Both cut at the end of a line, unless that would lose more than half because a line is very long.
    // Then they only take care not to cut a character that is made of two.

    private static string CutHead(string head)
    {
        var end = head.LastIndexOf('\n') + 1;
        if (end < HeadLength / 2) end = char.IsHighSurrogate(head[^1]) ? head.Length - 1 : head.Length;
        return head[..end];
    }

    /// <summary>The end of a text that is longer than <paramref name="length"/>, and at most that
    /// much.</summary>
    internal static string CutTail(string tail, int length)
    {
        // The first character is the one before those that can be returned.
        var window = tail[^(length + 1)..];
        var start = window.IndexOf('\n') + 1;
        if (start == 0 || start > length / 2) start = char.IsLowSurrogate(window[1]) ? 2 : 1;
        return window[start..];
    }
}
