using System.Text.Json;
using System.Text.Json.Serialization;
using Raccacodey.Agent.Commands;
using Raccacodey.Agent.Files;
using Raccacodey.Agent.Storage;

namespace Raccacodey.Agent.Sessions;

/// <summary>Reads and writes the folders of saved chats. Writes for the same chat must not overlap.
/// Anything that fails throws, except that <see cref="ReadSessions"/> passes over a chat it can't
/// read.</summary>
public sealed class ChatStore
{
    /// <summary>Goes up when a change means that older files can't be read as they are.</summary>
    internal const int SchemaVersion = 1;

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) },
        // Otherwise a file with something missing would be read as one with nulls.
        RespectNullableAnnotations = true,
        RespectRequiredConstructorParameters = true,
    };

    private readonly AppPaths _paths;

    public ChatStore(AppPaths paths)
    {
        ArgumentNullException.ThrowIfNull(paths);
        _paths = paths;
    }

    internal string DataFolder => _paths.Root;

    internal string GetScratchFolder(Guid id) => _paths.ScratchFolder(id);

    internal string GetBackupsFolder(Guid id) => _paths.BackupsFolder(id);

    /// <summary>Every saved chat that can be read, in no particular order. The others stay on
    /// disk.</summary>
    internal IReadOnlyList<SavedSession> ReadSessions()
    {
        if (!Directory.Exists(_paths.SessionsFolder)) return [];

        var sessions = new List<SavedSession>();
        foreach (var folder in Directory.EnumerateDirectories(_paths.SessionsFolder))
        {
            if (!Guid.TryParse(Path.GetFileName(folder), out var id) || !File.Exists(_paths.ChatFile(id))) continue;
            try
            {
                sessions.Add(ReadSession(id));
            }
            catch (Exception)
            {
                // Whatever is wrong with one chat, the rest must still be listed.
            }
        }
        return sessions;
    }

    internal SavedSession ReadSession(Guid id)
    {
        var session = Read<SavedSession>(_paths.SessionFile(id));
        if (session.SchemaVersion != SchemaVersion) throw UnknownVersion(session.SchemaVersion);
        if (session.Id != id) throw new InvalidDataException("The session has another chat's id.");
        return session;
    }

    internal SavedChat ReadChat(Guid id)
    {
        var chat = Read<SavedChat>(_paths.ChatFile(id));
        if (chat.SchemaVersion != SchemaVersion) throw UnknownVersion(chat.SchemaVersion);
        return chat;
    }

    internal void WriteSession(SavedSession session) =>
        AtomicFile.WriteAllText(_paths.SessionFile(session.Id), JsonSerializer.Serialize(session, JsonOptions));

    internal void WriteChat(Guid id, SavedChat chat) =>
        AtomicFile.WriteAllText(_paths.ChatFile(id), JsonSerializer.Serialize(chat, JsonOptions));

    /// <summary>Whether there are files anywhere in a chat's scratch folder. Empty folders don't
    /// count, and neither does the saved output of commands.</summary>
    internal bool HasScratchFiles(Guid id)
    {
        var options = new EnumerationOptions
        {
            RecurseSubdirectories = true,
            IgnoreInaccessible = true,
            // Not what links lead to, which deleting the chat leaves alone.
            AttributesToSkip = FileAttributes.ReparsePoint,
        };
        var folder = _paths.ScratchFolder(id);
        var output = Path.Combine(folder, CommandOutput.FolderName) + Path.DirectorySeparatorChar;
        return Directory.Exists(folder) && Directory.EnumerateFiles(folder, "*", options)
            .Any(file => !file.StartsWith(output, WriteRules.PathComparison));
    }

    /// <summary>Removes a chat's folder with everything in it, but not what links in it lead to. Does
    /// nothing when there is none.</summary>
    internal void Delete(Guid id)
    {
        var folder = new DirectoryInfo(_paths.SessionFolder(id));
        if (!folder.Exists) return;

        RemoveObstacles(folder);
        folder.Delete(recursive: true);
    }

    /// <summary>Removes links and clears the read-only attribute, at any depth. On Windows, deleting a
    /// folder fails on junctions and on read-only files, such as those of a Git repository.</summary>
    private static void RemoveObstacles(DirectoryInfo folder)
    {
        foreach (var entry in folder.GetFileSystemInfos())
        {
            var isReparsePoint = entry.Attributes.HasFlag(FileAttributes.ReparsePoint);

            // On other systems, this would change what a link leads to.
            if (entry.Attributes.HasFlag(FileAttributes.ReadOnly) && (!isReparsePoint || OperatingSystem.IsWindows()))
                entry.Attributes &= ~FileAttributes.ReadOnly;

            if (isReparsePoint)
            {
                // Anything else, such as a mounted drive, must not be entered either.
                if (entry.LinkTarget is not null) entry.Delete();
            }
            else if (entry is DirectoryInfo subfolder)
            {
                RemoveObstacles(subfolder);
            }
        }
    }

    private static T Read<T>(string path) where T : class =>
        JsonSerializer.Deserialize<T>(File.ReadAllText(path), JsonOptions)
            ?? throw new InvalidDataException($"{Path.GetFileName(path)} holds only null.");

    private static InvalidDataException UnknownVersion(int version) =>
        new($"This version of Raccacodey can't read schema version {version}.");
}
