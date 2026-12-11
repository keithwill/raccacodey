namespace Raccacodey.Agent.Files;

/// <summary>What the user has allowed until the turn ends, also after Continue and Try again. It isn't
/// saved, so it is gone after a restart. It counts for the subagents of the turn too. Only used by the run and the
/// subagent it waits for, one at a time.</summary>
internal sealed class TurnAllowance
{
    /// <summary>Whether files in the chat's folders can be changed without asking.</summary>
    public bool Edits { get; set; }

    /// <summary>Folders outside the chat's own where files can be changed without asking. They were real
    /// paths when the user allowed them. They mustn't be resolved again, because one that has become a link
    /// since would then allow the place it leads to.</summary>
    public List<string> Folders { get; } = [];
}
