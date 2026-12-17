using Raccacodey.Agent.Processes;
using Raccacodey.Agent.Sessions;

namespace Raccacodey.Agent.Tests.Sessions;

public class ChatProcessesTests
{
    private readonly Dictionary<Guid, ProcessStatus> _statuses = [];

    [Test]
    public void WithNoProcessesNothingIsSaved()
    {
        Assert.That(Create().ToSaved(), Is.Null);
    }

    [Test]
    public void SavedProcessesAreKept()
    {
        var saved = Running("server");

        Assert.That(Create([saved]).ToSaved(), Is.EqualTo(new[] { saved }));
    }

    [Test]
    public void ReplacingTakesTheOldOneOfTheNameAwayWhateverItsCase()
    {
        var old = Running("server");
        var processes = Create([old]);
        var other = Running("SERVER");

        var replaced = processes.Replace(other);

        Assert.Multiple(() =>
        {
            Assert.That(replaced, Is.EqualTo(old));
            Assert.That(processes.ToSaved(), Is.EqualTo(new[] { other }));
        });
    }

    [Test]
    public void ReplacingANewNameReplacesNothing()
    {
        var one = Running("one");
        var processes = Create([one]);
        var two = Running("two");

        Assert.Multiple(() =>
        {
            Assert.That(processes.Replace(two), Is.Null);
            Assert.That(processes.ToSaved(), Is.EqualTo(new[] { one, two }));
        });
    }

    [Test]
    public void RemovingByNameIgnoresCase()
    {
        var processes = Create([Running("server")]);

        processes.Remove("Server");

        Assert.That(processes.ToSaved(), Is.Null);
    }

    [Test]
    public void RemovingByIdLeavesTheOthers()
    {
        var one = Running("one");
        var two = Running("two");
        var processes = Create([one, two]);

        processes.Remove(one.Id);

        Assert.That(processes.ToSaved(), Is.EqualTo(new[] { two }));
    }

    [Test]
    public void OnlyRunningOnesHaveTheirNamesGiven()
    {
        var processes = Create([Running("up"), WithStatus("down", new ProcessStatus(ProcessState.Ended, 0))]);

        Assert.That(processes.GetRunningNames(), Is.EqualTo(new[] { "up" }));
    }

    [Test]
    public void StoppedOnesAreTakenWithANoteEach()
    {
        var up = Running("up");
        var processes = Create([up, WithStatus("down", new ProcessStatus(ProcessState.Ended, 1))]);

        var notes = processes.TakeStoppedNotes();

        Assert.Multiple(() =>
        {
            Assert.That(notes, Is.EqualTo(new[] { "The background process \"down\" has ended with exit code 1." }));
            Assert.That(processes.ToSaved(), Is.EqualTo(new[] { up }));
            Assert.That(processes.TakeStoppedNotes(), Is.Empty);
        });
    }

    [Test]
    public void OneTheManagerNeverHadWasStoppedByClosingTheApp()
    {
        var processes = Create([new SavedProcess(Guid.NewGuid(), "old")]);

        Assert.That(
            processes.TakeStoppedNotes(),
            Is.EqualTo(new[] { "The background process \"old\" was stopped, because Raccacodey was closed." }));
    }

    private ChatProcesses Create(IEnumerable<SavedProcess>? saved = null) =>
        new(id => _statuses.GetValueOrDefault(id), saved);

    private SavedProcess Running(string name) => WithStatus(name, new ProcessStatus(ProcessState.Running));

    private SavedProcess WithStatus(string name, ProcessStatus status)
    {
        var process = new SavedProcess(Guid.NewGuid(), name);
        _statuses[process.Id] = status;
        return process;
    }
}
