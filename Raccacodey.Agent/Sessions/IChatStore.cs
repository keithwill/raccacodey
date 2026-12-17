namespace Raccacodey.Agent.Sessions;

/// <summary>What chats need of the place where they are saved. <see cref="ChatStore"/> keeps them on the
/// disk. Writes for the same chat must not overlap.</summary>
internal interface IChatStore
{
    /// <summary>The folder of the app's data, which the tools mustn't write in.</summary>
    string DataFolder { get; }

    string GetScratchFolder(Guid id);

    string GetBackupsFolder(Guid id);

    /// <summary>Makes the chat's scratch folder, if it isn't there yet.</summary>
    void CreateScratchFolder(Guid id);

    /// <summary>Every saved chat that can be read, in no particular order.</summary>
    IReadOnlyList<SavedSession> ReadSessions();

    SavedSession ReadSession(Guid id);

    SavedChat ReadChat(Guid id);

    void WriteSession(SavedSession session);

    void WriteChat(Guid id, SavedChat chat);

    /// <summary>Whether there are files anywhere in a chat's scratch folder.</summary>
    bool HasScratchFiles(Guid id);

    /// <summary>Removes everything of the chat. Does nothing when there is none.</summary>
    void Delete(Guid id);
}
