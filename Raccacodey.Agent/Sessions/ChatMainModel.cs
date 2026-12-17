using Raccacodey.Agent.Chat;
using Raccacodey.Agent.Llm;
using Raccacodey.Agent.Subagents;
using Raccacodey.Agent.Tools;

namespace Raccacodey.Agent.Sessions;

/// <summary>
/// The main model of a chat: its messages, and the loop that a run of a turn or a summary drives them with. It puts
/// what happens on the turn, counts and saves the messages as they change, and raises the chat's event for each event
/// of the loop.
/// </summary>
/// <remarks>
/// It has no lock. Only the run uses it, of which there is one at a time, apart from <see cref="CanSummarize"/>,
/// which the chat reads under its lock while nothing runs. The chat begins and ends the run, and keeps what the rest
/// of the chat sees of it, such as the turn's status.
/// </remarks>
/// <param name="saver">The chat's saver, which takes snapshots of the messages.</param>
/// <param name="meter">Counts the messages as they change.</param>
/// <param name="subagent">The chat's subagent, which the main model waits for.</param>
/// <param name="summarizer">One for the chat, because it remembers the size of the last request that worked.</param>
/// <param name="messages">The saved messages, or null for a chat without any. Throws if they can't be used.</param>
/// <param name="raiseChanged">Raises the chat's <see cref="LiveChat.Changed"/>. Called without the chat's
/// lock.</param>
internal sealed class ChatMainModel(
    ChatDependencies dependencies, ChatSaver saver, ChatContextMeter meter, ChatSubagent subagent,
    ContextSummarizer summarizer, IReadOnlyList<ChatMessage>? messages, Action raiseChanged)
{
    // Null before the first message.
    private ChatSession? _session = messages is null ? null : ChatSession.Restore(messages);

    /// <summary>Whether there are messages, and the newest round has something before it to replace. The calls
    /// without a result aren't closed yet, but that doesn't change the rounds. Needs the chat's lock, and only while
    /// nothing runs.</summary>
    public bool CanSummarize => _session is not null && HistoryCut.CanReplace(_session.Messages);

    /// <summary>Gets the messages ready for a run of a turn: adds the user's message, if there is one, and takes out
    /// images that were taken off the turn. Then counts the messages, saves them and raises the chat's event, so that
    /// the message is in the history, and can be continued, also when the run can't get as far as the loop.</summary>
    /// <param name="message">The message, with the notes before it, or null to continue the turn.</param>
    /// <param name="getSystemPrompt">The system prompt, for the first message.</param>
    public void BeginTurn(
        string? message, IReadOnlyList<ChatImage>? images, IReadOnlyList<ChatImage>? removedImages,
        Func<string> getSystemPrompt)
    {
        _session ??= new ChatSession(getSystemPrompt());
        if (message is not null) _session.AppendUser(message, images);
        // A summary may have taken the message's images out already.
        if (removedImages is not null) _session.RemoveImages(removedImages);
        CountTokens();
        SaveMessages();
        raiseChanged();
    }

    /// <summary>Runs the main model until it has ended its reply and there is no subagent left, or until the limit of
    /// round trips. The turn doesn't end with this. Only after <see cref="BeginTurn"/>.</summary>
    public async Task<TurnCompletionReason> RunTurnAsync(
        TurnRun run, ToolContext context, CancellationToken cancellationToken)
    {
        var session = _session!;
        var turn = run.Turn;
        // The loop counts from zero each time it is started, so it is told how many requests were made before that.
        int requests = 0, earlierRequests = 0;
        var loop = new AgentLoop(
            session, run.Client, dependencies.Tools, context,
            () => dependencies.GetSettings().GetMaxRoundTrips() - earlierRequests, summarizer: summarizer);
        while (true)
        {
            earlierRequests = requests;
            var completion = TurnCompletionReason.AssistantReply;
            await foreach (var ev in loop.ContinueTurnAsync(cancellationToken).ConfigureAwait(false))
            {
                switch (ev)
                {
                    case TurnCompleteEvent complete:
                        completion = complete.Reason;
                        continue;
                    case ModelRequestStartedEvent:
                        requests++;
                        break;
                    // It is sent again, and counts once.
                    case ReplyDroppedEvent:
                        requests--;
                        break;
                }

                // The card of an interrupted subagent stays open, although its tool has returned.
                if (ev is not ToolCallResultEvent result || !subagent.IsOnCard(turn, result)) Apply(turn, ev);
                CountTokens();
                if (ev is AssistantMessageEvent) saver.TakeSnapshot(_session);
                if (ev is ToolCallResultEvent) SaveMessages();
                raiseChanged();
            }

            if (completion == TurnCompletionReason.RoundTripLimitReached || subagent.GetRun() is null)
                return completion;

            session.AppendUser(await subagent.GoOnAsync(turn, cancellationToken).ConfigureAwait(false));
            CountTokens();
            SaveMessages();
            raiseChanged();
        }
    }

    /// <summary>Lets the model summarize the messages now, as the user asked, and puts the summary on the turn. Only
    /// when <see cref="CanSummarize"/>. Throws if it fails, and leaves the messages as they were.</summary>
    public async Task SummarizeAsync(ChatTurn turn, IChatCompletionClient client, CancellationToken cancellationToken)
    {
        await foreach (var ev in summarizer
                           .SummarizeNowAsync(_session!, client, dependencies.Tools.Definitions, cancellationToken)
                           .ConfigureAwait(false))
        {
            Apply(turn, ev);
            CountTokens();
            raiseChanged();
        }
    }

    /// <summary>Counts the next request of the messages as they are now. Only for the run, or before the chat is
    /// used.</summary>
    public void CountTokens() => meter.Count(_session);

    /// <summary>Saves the chat with the messages as they are now. Only for the run.</summary>
    public void SaveMessages() => saver.SaveMessages(_session);

    /// <summary>Puts an event of the loop on a turn. Once a summary is complete, the chat is saved with it, because the
    /// messages have changed.</summary>
    private void Apply(ChatTurn turn, ChatStreamEvent ev)
    {
        if (ev is not SummaryCompleteEvent)
        {
            ChatTurnApplier.Apply(turn, ev);
            return;
        }

        // Together, so that no other save can come between them, and chat.json never has the one without the other.
        saver.BetweenSaves(() =>
        {
            saver.TakeSnapshot(_session);
            ChatTurnApplier.Apply(turn, ev);
        });
        saver.Save(includingChat: true);
    }
}
