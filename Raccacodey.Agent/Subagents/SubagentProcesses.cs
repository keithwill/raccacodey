using Raccacodey.Agent.Processes;
using Raccacodey.Agent.Sessions;

namespace Raccacodey.Agent.Subagents;

/// <summary>Keeps the chat's list of processes right while a subagent starts and stops some, because the main model
/// doesn't see that. Not thread safe, like the list.</summary>
/// <param name="ofChat">The processes that the main model believes to be running, one for each name.</param>
internal sealed class SubagentProcesses(List<SavedProcess> ofChat)
{
    private readonly List<BackgroundProcess> _started = [];
    // What the main model still means by a name that the subagent has used again.
    private readonly Dictionary<string, SavedProcess> _replaced = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>The names of those that the subagent started and that haven't ended, also if only something they
    /// started is left.</summary>
    public IReadOnlyList<string> GetRunning() =>
        [.. _started.Where(process => process.Status.State != ProcessState.Ended).Select(process => process.Name)];

    /// <summary>Has the main model told when a process isn't running any more, if the subagent has started
    /// it.</summary>
    public void Follow(BackgroundProcess process, bool isNew)
    {
        if (!isNew) return;

        var index = ofChat.FindIndex(known => known.Name.Equals(process.Name, StringComparison.OrdinalIgnoreCase));
        if (index >= 0)
        {
            if (!_started.Exists(started => started.Id == ofChat[index].Id)) _replaced[process.Name] = ofChat[index];
            ofChat.RemoveAt(index);
        }
        ofChat.Add(new SavedProcess(process.Id, process.Name));
        _started.Add(process);
    }

    /// <summary>The main model has been told about a process with this name while the subagent was paused, so it
    /// doesn't believe in an earlier one any more.</summary>
    public void ForgetReplaced(string name) => _replaced.Remove(name);

    /// <summary>The subagent knows that a process isn't running. The main model only needs no note if it never knew
    /// of the process.</summary>
    public void Unfollow(BackgroundProcess process)
    {
        if (!_started.Contains(process)) return;

        ofChat.RemoveAll(known => known.Id == process.Id);
        // It still believes in this one, which ended before the other could have its name. But not if the
        // other has left something running, because it is told about that by the same name.
        if (process.Status.State == ProcessState.Ended && _replaced.Remove(process.Name, out var replaced))
            ofChat.Add(replaced);
    }
}
