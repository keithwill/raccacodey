using Raccacodey.Agent.Sessions;

namespace Raccacodey.Agent.Tests.Sessions;

public class ChatNotesTests
{
    [Test]
    public void WithNoNotesTakeIsEmpty()
    {
        Assert.That(new ChatNotes().Take(), Is.Empty);
    }

    [Test]
    public void TakenNotesStartTheMessageWithABlankLineAfterThem()
    {
        var notes = new ChatNotes();
        notes.Add("one");
        notes.Add("two");

        Assert.That(notes.Take(), Is.EqualTo("[Note: one]\n[Note: two]\n\n"));
    }

    [Test]
    public void ANoteIsOnlyTakenOnce()
    {
        var notes = new ChatNotes();
        notes.Add("one");
        notes.Take();
        notes.Add("two");

        Assert.That(notes.Take(), Is.EqualTo("[Note: two]\n\n"));
    }

    [Test]
    public void TheLastNoteComesAfterTheOthersAndIsNotKept()
    {
        var notes = new ChatNotes();
        notes.Add("kept");

        Assert.Multiple(() =>
        {
            Assert.That(notes.Take("last"), Is.EqualTo("[Note: kept]\n[Note: last]\n\n"));
            Assert.That(notes.Contains("last"), Is.False);
            Assert.That(notes.GetToSave(withChat: false).Notes, Is.EqualTo(new[] { "kept" }));
        });
    }

    [Test]
    public void SavedNotesAreThereToTake()
    {
        var notes = new ChatNotes(["saved"]);

        Assert.Multiple(() =>
        {
            Assert.That(notes.Contains("saved"), Is.True);
            Assert.That(notes.Take(), Is.EqualTo("[Note: saved]\n\n"));
        });
    }

    [Test]
    public void WithoutTheChatEveryNoteIsSaved()
    {
        var notes = new ChatNotes();
        notes.Add("one");
        notes.Take();
        notes.MarkSnapshot();
        notes.Add("two");

        var (leftOut, saved) = notes.GetToSave(withChat: false);

        Assert.Multiple(() =>
        {
            Assert.That(leftOut, Is.Zero);
            Assert.That(saved, Is.EqualTo(new[] { "one", "two" }));
        });
    }

    [Test]
    public void WithTheChatNotesInTheSnapshotAreLeftOut()
    {
        var notes = new ChatNotes();
        notes.Add("one");
        notes.Take();
        notes.MarkSnapshot();
        notes.Add("two");

        var (leftOut, saved) = notes.GetToSave(withChat: true);

        Assert.Multiple(() =>
        {
            Assert.That(leftOut, Is.EqualTo(1));
            Assert.That(saved, Is.EqualTo(new[] { "two" }));
        });
    }

    [Test]
    public void ATakenNoteIsOnlyLeftOutOnceItIsInASnapshot()
    {
        var notes = new ChatNotes();
        notes.Add("one");
        notes.Take();

        Assert.That(notes.GetToSave(withChat: true).Notes, Is.EqualTo(new[] { "one" }));
    }

    [Test]
    public void ForgettingKeepsTheNotesThatAreNotTakenYet()
    {
        var notes = new ChatNotes();
        notes.Add("one");
        notes.Take();
        notes.MarkSnapshot();
        notes.Add("two");

        notes.Forget(notes.GetToSave(withChat: true).LeftOut);
        var (leftOut, saved) = notes.GetToSave(withChat: true);

        Assert.Multiple(() =>
        {
            Assert.That(notes.Contains("one"), Is.False);
            Assert.That(leftOut, Is.Zero);
            Assert.That(saved, Is.EqualTo(new[] { "two" }));
            Assert.That(notes.Take(), Is.EqualTo("[Note: two]\n\n"));
        });
    }

    [Test]
    public void ForgettingKeepsATakenNoteThatCameAfterTheSnapshot()
    {
        // As when a message is taken while chat.json is being written.
        var notes = new ChatNotes();
        notes.Add("one");
        notes.Take();
        notes.MarkSnapshot();
        var leftOut = notes.GetToSave(withChat: true).LeftOut;
        notes.Add("two");
        notes.Take();

        notes.Forget(leftOut);

        Assert.Multiple(() =>
        {
            Assert.That(notes.Take(), Is.Empty);
            Assert.That(notes.GetToSave(withChat: true).Notes, Is.EqualTo(new[] { "two" }));
        });
        notes.MarkSnapshot();
        Assert.That(notes.GetToSave(withChat: true).Notes, Is.Empty);
    }
}
