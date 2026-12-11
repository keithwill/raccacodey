using Raccacodey.Agent.Tools;

namespace Raccacodey.Agent.Files;

/// <summary>Asks the user whether a tool can change a file in one of the chat's folders. Only asked if the
/// user wants to be asked before edits.</summary>
public sealed class EditQuestion : UserQuestion<bool>
{
    /// <param name="toolName">The tool that is waiting.</param>
    /// <param name="path">The real path of the file, or a link could hide where it goes.</param>
    /// <param name="change">Null if the file would be deleted.</param>
    internal EditQuestion(string toolName, string path, ProposedChange? change) : base(toolName)
    {
        Path = path;
        Change = change;
    }

    /// <summary>Where the file really is, with no links in it.</summary>
    public string Path { get; }

    /// <summary>What would change. Null if the file would be deleted.</summary>
    public ProposedChange? Change { get; }

    /// <summary>Allows this change, and all others in the chat's folders until the turn ends.</summary>
    public void AllowOnce() => Answer(true);

    public void Refuse() => Answer(false);
}
