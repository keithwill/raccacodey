using Raccacodey.Agent.Processes;

namespace Raccacodey.Agent.Sessions;

/// <summary>
/// The background processes that the model of a chat was given and believes to be running, one for each name, so
/// that it can be told when one isn't running any more. Saved in <c>session.json</c>. Not thread-safe: the chat's
/// lock guards it.
/// </summary>
/// <param name="getStatus">The status of a process by its id, or null if the manager never had it, which means the
/// app was closed since.</param>
/// <param name="saved">The processes from <c>session.json</c>.</param>
internal sealed class ChatProcesses(Func<Guid, ProcessStatus?> getStatus, IEnumerable<SavedProcess>? saved = null)
{
    private readonly List<SavedProcess> _processes = [.. saved ?? []];

    /// <summary>Makes this the process that the model means by its name, and returns the one it meant before, if
    /// any.</summary>
    public SavedProcess? Replace(SavedProcess process)
    {
        var index = _processes.FindIndex(known => IsNamed(known, process.Name));
        SavedProcess? replaced = null;
        if (index >= 0)
        {
            replaced = _processes[index];
            _processes.RemoveAt(index);
        }
        _processes.Add(process);
        return replaced;
    }

    /// <summary>Puts back a process that the model still believes in, without replacing any.</summary>
    public void Add(SavedProcess process) => _processes.Add(process);

    /// <summary>Forgets the process with this name, which the model knows isn't running.</summary>
    public void Remove(string name) => _processes.RemoveAll(process => IsNamed(process, name));

    /// <summary>Forgets the process with this id.</summary>
    public void Remove(Guid id) => _processes.RemoveAll(process => process.Id == id);

    /// <summary>The names of those that are running.</summary>
    public IReadOnlyList<string> GetRunningNames() =>
        [.. _processes.Where(process => getStatus(process.Id) is { State: ProcessState.Running }).Select(process => process.Name)];

    /// <summary>Forgets those that aren't running any more, and returns a note about each of them for the
    /// model.</summary>
    public IReadOnlyList<string> TakeStoppedNotes()
    {
        List<string> notes = [];
        foreach (var process in _processes.ToList())
        {
            var status = getStatus(process.Id);
            if (status is { State: ProcessState.Running }) continue;

            _processes.Remove(process);
            notes.Add(status?.Describe(process.Name)
                ?? $"The background process \"{process.Name}\" was stopped, because Raccacodey was closed.");
        }
        return notes;
    }

    /// <summary>What <c>session.json</c> keeps of them. Null when there are none.</summary>
    public IReadOnlyList<SavedProcess>? ToSaved() => _processes.Count > 0 ? [.. _processes] : null;

    private static bool IsNamed(SavedProcess process, string name) =>
        process.Name.Equals(name, StringComparison.OrdinalIgnoreCase);
}
