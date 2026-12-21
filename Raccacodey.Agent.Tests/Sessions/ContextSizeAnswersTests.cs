using Raccacodey.Agent.Llm;
using Raccacodey.Agent.Sessions;

namespace Raccacodey.Agent.Tests.Sessions;

public class ContextSizeAnswersTests
{
    private static readonly ServerSettings First = new("http://first/v1");
    private static readonly ServerSettings Second = new("http://second/v1");

    [Test]
    public void WithNoServerThereIsNoSize()
    {
        Assert.That(new ContextSizeAnswers().Get(runServer: null, current: null), Is.Null);
    }

    [Test]
    public void BeforeAnAnswerTheEnteredSizeCounts()
    {
        var answers = new ContextSizeAnswers();
        answers.Ask(First);

        Assert.That(answers.Get(null, First with { ContextSize = 8000 }), Is.EqualTo(8000));
    }

    [Test]
    public void TheServersAnswerCountsBeforeTheEnteredSize()
    {
        var answers = new ContextSizeAnswers();
        var question = answers.Ask(First);

        Assert.Multiple(() =>
        {
            Assert.That(answers.Answer(First, question, 32768), Is.True);
            Assert.That(answers.Get(null, First with { ContextSize = 8000 }), Is.EqualTo(32768));
        });
    }

    [Test]
    public void AServerThatDoesNotSayLeavesTheEnteredSize()
    {
        var answers = new ContextSizeAnswers();
        answers.Answer(First, answers.Ask(First), null);

        Assert.That(answers.Get(null, First with { ContextSize = 8000 }), Is.EqualTo(8000));
    }

    [Test]
    public void ALateAnswerDoesNotReplaceANewerOne()
    {
        var answers = new ContextSizeAnswers();
        var older = answers.Ask(First);
        var newer = answers.Ask(First);
        answers.Answer(First, newer, 16000);

        Assert.Multiple(() =>
        {
            Assert.That(answers.Answer(First, older, 4000), Is.False);
            Assert.That(answers.Get(null, First), Is.EqualTo(16000));
        });
    }

    [Test]
    public void TheLastAnswerCountsWhileTheSameServerIsAskedAgain()
    {
        var answers = new ContextSizeAnswers();
        answers.Answer(First, answers.Ask(First), 16000);
        answers.Ask(First);

        Assert.That(answers.Get(null, First), Is.EqualTo(16000));
    }

    [Test]
    public void AskingAnotherServerForgetsTheAnswer()
    {
        var answers = new ContextSizeAnswers();
        answers.Answer(First, answers.Ask(First), 16000);
        answers.Ask(Second);

        Assert.That(answers.Get(null, First), Is.Null);
    }

    [Test]
    public void TheAnswerOfAServerThatIsNoLongerAskedDoesNotCount()
    {
        var answers = new ContextSizeAnswers();
        var question = answers.Ask(First);
        answers.Ask(Second);

        Assert.Multiple(() =>
        {
            Assert.That(answers.Answer(First, question, 16000), Is.False);
            Assert.That(answers.Get(null, Second), Is.Null);
        });
    }

    [Test]
    public void TheEnteredSizeDoesNotMakeItAnotherServer()
    {
        var answers = new ContextSizeAnswers();
        answers.Answer(First, answers.Ask(First), 16000);
        answers.Ask(First with { ContextSize = 8000 });

        Assert.That(answers.Get(null, First), Is.EqualTo(16000));
    }

    [Test]
    public void AnotherReasoningEffortDoesNotMakeItAnotherServer()
    {
        var answers = new ContextSizeAnswers();
        answers.Answer(First, answers.Ask(First), 16000);
        answers.Ask(First with { ReasoningEffort = "high" });

        Assert.That(answers.Get(null, First with { ReasoningEffort = "low" }), Is.EqualTo(16000));
    }

    [Test]
    public void TheRunsServerCountsWhenTheUserChoosesAnother()
    {
        var answers = new ContextSizeAnswers();
        answers.Answer(First, answers.Ask(First), 16000);

        Assert.That(answers.Get(First, Second with { ContextSize = 4000 }), Is.EqualTo(16000));
    }

    [Test]
    public void ASizeEnteredDuringTheRunCountsAtOnce()
    {
        var answers = new ContextSizeAnswers();
        var run = First with { ContextSize = 8000 };

        Assert.That(answers.Get(run, First with { ContextSize = 12000 }), Is.EqualTo(12000));
    }

    [Test]
    public void TheRunsOwnSizeCountsAfterTheUserChoseAnotherServer()
    {
        var answers = new ContextSizeAnswers();

        Assert.That(answers.Get(First with { ContextSize = 8000 }, Second with { ContextSize = 4000 }), Is.EqualTo(8000));
    }
}
