using System.Text;
using Raccacodey.Agent.Commands;

namespace Raccacodey.Agent.Processes;

/// <param name="Text">The end of the output, without a line break at its end. Starts with a whole line, unless
/// that would lose more than half because a line is very long.</param>
/// <param name="LeftOut">How many characters there were before the text.</param>
/// <param name="Files">The files with the output, the oldest first. They can also lack the start of it. Empty
/// until something has been written.</param>
/// <param name="FileError">Why the output isn't being saved any more, or null if it is.</param>
internal sealed record OutputSnapshot(string Text, long LeftOut, IReadOnlyList<string> Files, string? FileError);

/// <summary>
/// Collects the output of one background process, which can go on without end. It keeps the last of it in
/// memory, and more in files, which the model can search. Can be used from any thread.
/// </summary>
/// <param name="folder">Where the files go. It is created if needed.</param>
/// <param name="name">The name of the process, which the names of the files start with.</param>
/// <param name="maxFileLength">In bytes. A file that has reached it is full, and the next one is started. Only
/// the last two are kept.</param>
internal sealed class ProcessOutput(
    string folder, string name, long maxFileLength = ProcessOutput.DefaultMaxFileLength)
{
    /// <summary>How many characters are kept in memory.</summary>
    public const int MaxLength = 100_000;

    private const long DefaultMaxFileLength = 10 * 1024 * 1024;

    // Characters that can't be in a file name. The number that follows the name also makes one such as "con"
    // or ".." possible.
    private readonly string _fileName = string.Join('-', name.Split(Path.GetInvalidFileNameChars()));

    // Guards everything below it.
    private readonly Lock _gate = new();
    private readonly List<TerminalText> _streams = [];
    private bool _isComplete;

    // Holds up to twice what is needed, so that it isn't cut for every line.
    private readonly StringBuilder _text = new();
    private long _length;

    // A line break is only added once something follows it, so there is none at the end.
    private bool _breakPending;

    // Null between a full file and the next line.
    private FileStream? _file;
    private int _fileNumber;
    private readonly List<string> _files = [];
    private string? _fileError;

    /// <summary>Raised when there is more output, also in the middle of a line. This can be many times a second,
    /// and on any thread.</summary>
    public event Action? Changed;

    /// <summary>Adds a stream with lines of its own. What it writes goes to the returned action, in pieces of any
    /// length. After <see cref="Complete"/> that does nothing.</summary>
    public Action<ReadOnlySpan<char>> AddStream()
    {
        var stream = new TerminalText(Append);
        lock (_gate) _streams.Add(stream);

        return characters =>
        {
            if (characters.IsEmpty) return;
            lock (_gate)
            {
                if (_isComplete) return;
                stream.Append(characters);
            }
            Changed?.Invoke();
        };
    }

    /// <summary>The output so far, with the lines that aren't finished at its end. A program can wait in the middle
    /// of one, after a question.</summary>
    /// <param name="maxLength">In characters, and at most <see cref="MaxLength"/>.</param>
    public OutputSnapshot Read(int maxLength = MaxLength)
    {
        ArgumentOutOfRangeException.ThrowIfGreaterThan(maxLength, MaxLength);
        lock (_gate)
        {
            var text = new StringBuilder().Append(_text);
            // First one whose start may be the last thing in the text, so that the rest comes right after it.
            foreach (var stream in _streams.OrderByDescending(stream => stream.HasPassedOnStart))
            {
                var line = stream.Unfinished;
                if (line.Length == 0) continue;
                if (_breakPending || (text.Length > 0 && !stream.HasPassedOnStart)) text.Append('\n');
                text.Append(line);
            }

            var length = _length + text.Length - _text.Length;
            var end = length > maxLength ? CommandOutput.CutTail(text.ToString(), maxLength) : text.ToString();
            return new OutputSnapshot(end, length - end.Length, [.. _files], _fileError);
        }
    }

    /// <summary>Finishes the last lines and closes the file. Nothing is added afterwards, but the output can still
    /// be read.</summary>
    public void Complete()
    {
        lock (_gate)
        {
            if (_isComplete) return;
            _isComplete = true;
            foreach (var stream in _streams) stream.Complete();
            CloseFile();
        }
    }

    private void Append(ReadOnlySpan<char> line, bool endsLine)
    {
        if (_breakPending) Keep("\n");
        Keep(line);
        _breakPending = endsLine;

        Save(endsLine ? $"{line}\n" : line, endsLine);
    }

    private void Keep(ReadOnlySpan<char> text)
    {
        _length += text.Length;
        _text.Append(text);

        // One more than is returned, to see whether the rest starts with a whole line.
        if (_text.Length > 2 * MaxLength) _text.Remove(0, _text.Length - (MaxLength + 1));
    }

    private void Save(ReadOnlySpan<char> text, bool endsLine)
    {
        if (_fileError is not null) return;

        var bytes = new byte[Encoding.UTF8.GetByteCount(text)];
        Encoding.UTF8.GetBytes(text, bytes);
        try
        {
            _file ??= StartFile();
            _file.Write(bytes);

            // A file ends with a whole line, unless that takes far too long. A line may never end.
            if (_file.Position >= (endsLine ? maxFileLength : 2 * maxFileLength)) CloseFile();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _fileError = ex.Message;
            CloseFile();
        }
    }

    // Can't fail, because the file has no buffer that would still have to be written.
    private void CloseFile()
    {
        _file?.Dispose();
        _file = null;
    }

    private FileStream StartFile()
    {
        Directory.CreateDirectory(folder);
        while (true)
        {
            var path = Path.Combine(folder, $"{_fileName}-{++_fileNumber}.txt");
            FileStream file;
            try
            {
                // Without a buffer, so that a search finds the newest lines.
                file = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.Read, bufferSize: 0);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException && Path.Exists(path))
            {
                // The number is in use, for example by the same process before it was started again.
                continue;
            }

            _files.Add(path);
            DeleteOldFiles();
            return file;
        }
    }

    /// <summary>Deletes all but the last two. On Windows, one that is being read can't be deleted. It stays in
    /// the list, so that it is tried again with the next file.</summary>
    private void DeleteOldFiles()
    {
        for (var i = _files.Count - 3; i >= 0; i--)
        {
            try
            {
                File.Delete(_files[i]);
                _files.RemoveAt(i);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
            }
        }
    }
}
