using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using Raccacodey.Agent.Commands;
using Raccacodey.Agent.Files;
using Raccacodey.Agent.Llm;
using Raccacodey.Agent.Storage;

namespace Raccacodey.Agent.Sessions;

/// <summary>Reads and writes the folders of saved chats. Writes for the same chat must not overlap.
/// Anything that fails throws, except that <see cref="ReadSessions"/> passes over a chat it can't
/// read.</summary>
public class ChatStore : IChatStore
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

    // Images are written as the names of their files, which must be there already.
    private static readonly JsonSerializerOptions ChatWriteOptions = new(JsonOptions)
    {
        Converters = { new ImageNameConverter() },
    };

    // The file name of each image, so that it is hashed only once. Kept as long as the image is.
    private static readonly ConditionalWeakTable<ChatImage, string> FileNames = new();

    private readonly AppPaths _paths;

    // The images whose files are known to be in a chat's images folder, with that folder.
    private readonly ConditionalWeakTable<ChatImage, string> _imagesWritten = new();

    public ChatStore(AppPaths paths)
    {
        ArgumentNullException.ThrowIfNull(paths);
        _paths = paths;
    }

    internal string DataFolder => _paths.Root;

    internal string GetScratchFolder(Guid id) => _paths.ScratchFolder(id);

    internal string GetBackupsFolder(Guid id) => _paths.BackupsFolder(id);

    internal void CreateScratchFolder(Guid id) => Directory.CreateDirectory(_paths.ScratchFolder(id));

    /// <summary>Every saved chat that can be read, in no particular order. The others stay on
    /// disk.</summary>
    internal virtual IReadOnlyList<SavedSession> ReadSessions()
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
        var session = DeserializeSession(File.ReadAllText(_paths.SessionFile(id)));
        if (session.SchemaVersion != SchemaVersion) throw UnknownVersion(session.SchemaVersion);
        if (session.Id != id) throw new InvalidDataException("The session has another chat's id.");
        return session;
    }

    /// <summary>An image whose file is missing or can't be read is left out. Its turn counts it in
    /// <see cref="SavedTurn.MissingImages"/>.</summary>
    internal SavedChat ReadChat(Guid id)
    {
        var folder = _paths.ImagesFolder(id);
        var chat = DeserializeChat(File.ReadAllText(_paths.ChatFile(id)), name => ReadImageFile(folder, name));
        if (chat.SchemaVersion != SchemaVersion) throw UnknownVersion(chat.SchemaVersion);

        foreach (var image in ImagesOf(chat)) _imagesWritten.AddOrUpdate(image, folder);
        return chat;
    }

    internal void WriteSession(SavedSession session) =>
        AtomicFile.WriteAllText(_paths.SessionFile(session.Id), SerializeSession(session));

    /// <summary>What <c>session.json</c> holds.</summary>
    internal static string SerializeSession(SavedSession session) => JsonSerializer.Serialize(session, JsonOptions);

    /// <summary>Reads what <see cref="SerializeSession"/> wrote, without checking its version or id.</summary>
    internal static SavedSession DeserializeSession(string json) =>
        JsonSerializer.Deserialize<SavedSession>(json, JsonOptions)
            ?? throw new InvalidDataException("session.json holds only null.");

    /// <summary>Writes the files of new images first, so that <c>chat.json</c> never names one that isn't
    /// there.</summary>
    internal void WriteChat(Guid id, SavedChat chat)
    {
        var folder = _paths.ImagesFolder(id);
        foreach (var image in ImagesOf(chat))
        {
            if (_imagesWritten.TryGetValue(image, out var writtenTo) && writtenTo == folder) continue;

            // The name is the hash of the bytes, so a file that is there has them already.
            var path = Path.Combine(folder, GetFileName(image));
            if (!File.Exists(path)) AtomicFile.WriteAllBytes(path, Convert.FromBase64String(image.Base64Data));
            _imagesWritten.AddOrUpdate(image, folder);
        }
        AtomicFile.WriteAllText(_paths.ChatFile(id), SerializeChat(chat));
    }

    /// <summary>What <c>chat.json</c> holds, with each image as the name of its file.</summary>
    internal static string SerializeChat(SavedChat chat) => JsonSerializer.Serialize(chat, ChatWriteOptions);

    /// <summary>Reads what <see cref="SerializeChat"/> wrote. <paramref name="readImage"/> gets the bytes of an
    /// image by the name of its file, or null if it can't. Such images are left out, and their turns count
    /// them.</summary>
    internal static SavedChat DeserializeChat(string json, Func<string, byte[]?> readImage)
    {
        var reader = new ImageFileConverter(readImage);
        var options = new JsonSerializerOptions(JsonOptions) { Converters = { reader } };
        var chat = JsonSerializer.Deserialize<SavedChat>(json, options)
            ?? throw new InvalidDataException("chat.json holds only null.");
        return reader.HasMissing ? WithoutMissing(chat, reader.Missing) : chat;
    }

    /// <summary>The SHA-256 of the image's bytes, with the extension of its type.</summary>
    internal static string GetFileName(ChatImage image) => FileNames.GetValue(image, image =>
        Convert.ToHexStringLower(SHA256.HashData(Convert.FromBase64String(image.Base64Data)))
        + image.MimeType.ToLowerInvariant() switch
        {
            "image/png" => ".png",
            "image/jpeg" => ".jpg",
            "image/gif" => ".gif",
            "image/webp" => ".webp",
            _ => ".bin",
        });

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

    // Explicit, because the members above are internal and an interface's can only be implemented by public ones.
    string IChatStore.DataFolder => DataFolder;

    string IChatStore.GetScratchFolder(Guid id) => GetScratchFolder(id);

    string IChatStore.GetBackupsFolder(Guid id) => GetBackupsFolder(id);

    void IChatStore.CreateScratchFolder(Guid id) => CreateScratchFolder(id);

    IReadOnlyList<SavedSession> IChatStore.ReadSessions() => ReadSessions();

    SavedSession IChatStore.ReadSession(Guid id) => ReadSession(id);

    SavedChat IChatStore.ReadChat(Guid id) => ReadChat(id);

    void IChatStore.WriteSession(SavedSession session) => WriteSession(session);

    void IChatStore.WriteChat(Guid id, SavedChat chat) => WriteChat(id, chat);

    bool IChatStore.HasScratchFiles(Guid id) => HasScratchFiles(id);

    void IChatStore.Delete(Guid id) => Delete(id);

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

    // Those of the turns of subagents aren't looked at, because their message is a prompt, which has none.
    internal static IEnumerable<ChatImage> ImagesOf(SavedChat chat) =>
        chat.Messages.SelectMany(message => message.Images ?? [])
            .Concat(chat.Turns.SelectMany(turn => turn.Images ?? []));

    private static byte[]? ReadImageFile(string folder, string name)
    {
        try
        {
            return File.ReadAllBytes(Path.Combine(folder, name));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private static SavedChat WithoutMissing(SavedChat chat, ChatImage missing)
    {
        IReadOnlyList<ChatImage>? Keep(IReadOnlyList<ChatImage> images)
        {
            ChatImage[] kept = [.. images.Where(image => !ReferenceEquals(image, missing))];
            return kept.Length > 0 ? kept : null;
        }

        int CountMissing(IReadOnlyList<ChatImage>? images) =>
            images?.Count(image => ReferenceEquals(image, missing)) ?? 0;

        return chat with
        {
            Messages =
            [
                .. chat.Messages.Select(message =>
                    CountMissing(message.Images) > 0 ? message with { Images = Keep(message.Images!) } : message),
            ],
            Turns =
            [
                .. chat.Turns.Select(turn => CountMissing(turn.Images) is var count and > 0
                    ? turn with { Images = Keep(turn.Images!), MissingImages = turn.MissingImages + count }
                    : turn),
            ],
        };
    }

    private static InvalidDataException UnknownVersion(int version) =>
        new($"This version of Raccacodey can't read schema version {version}.");

    /// <summary>Writes an image as a <see cref="SavedImage"/>. The file must have its name from
    /// <see cref="GetFileName"/>.</summary>
    private sealed class ImageNameConverter : JsonConverter<ChatImage>
    {
        public override ChatImage Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) =>
            throw new NotSupportedException("Images are read with an ImageFileConverter.");

        public override void Write(Utf8JsonWriter writer, ChatImage value, JsonSerializerOptions options) =>
            JsonSerializer.Serialize(writer, new SavedImage(value.MimeType, GetFileName(value)), options);
    }

    /// <summary>Reads a <see cref="SavedImage"/> as the image in its file. One that can't be read is
    /// <see cref="Missing"/>. Each file is read once, so that a turn and its message share the image.</summary>
    private sealed class ImageFileConverter(Func<string, byte[]?> readImage) : JsonConverter<ChatImage>
    {
        private readonly Dictionary<SavedImage, ChatImage> _read = [];

        /// <summary>Stands for every image that couldn't be read. Only the same object is this.</summary>
        public ChatImage Missing { get; } = new("", "");

        public bool HasMissing { get; private set; }

        public override ChatImage Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
        {
            var saved = JsonSerializer.Deserialize<SavedImage>(ref reader, options)
                ?? throw new JsonException("An image is null.");
            if (_read.TryGetValue(saved, out var image)) return image;

            // Only a file in the images folder, whatever chat.json says.
            var bytes = IsPlainFileName(saved.File) ? readImage(saved.File) : null;
            if (bytes is null)
            {
                image = Missing;
                HasMissing = true;
            }
            else
            {
                image = new ChatImage(saved.MimeType, Convert.ToBase64String(bytes));
                FileNames.AddOrUpdate(image, saved.File);
            }
            _read[saved] = image;
            return image;
        }

        public override void Write(Utf8JsonWriter writer, ChatImage value, JsonSerializerOptions options) =>
            throw new NotSupportedException("Images are written with an ImageNameConverter.");

        private static bool IsPlainFileName(string name) =>
            name.Length > 0 && name is not ("." or "..") && Path.GetFileName(name) == name
            && name.IndexOfAny(['/', '\\']) < 0 && name.IndexOfAny(Path.GetInvalidFileNameChars()) < 0;
    }
}
