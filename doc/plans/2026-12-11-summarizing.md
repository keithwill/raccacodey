# Step 6, part 1: summarizing and the context size

This plan covers the first part of step 6 of the build order in [design.md](../design.md). At the end, a chat that gets too long for the model's context is summarized by itself and goes on, also in the middle of a turn and in a subagent. If the server doesn't report its context size, you can enter it.

The rest of step 6, which is the theme, the icon, first-run polish and a zip per platform, gets a plan of its own.

It builds on [step 5](2026-12-11-subagent.md) and its [notes](2026-12-11-subagent-notes.md). Anything the steps here learn that later steps need goes in `2026-12-11-summarizing-notes.md` beside this file.

## Decisions

Made by the user on 2026-12-11:

- **The size that the server reports wins.** The field only counts if the server reports none, as the design says.
- **A switch in the settings turns summarizing off.** It is on by default. When it is off, a full chat ends with the server's error, as now.
- **A button in the composer summarizes now**, while the chat isn't running. It works with the switch off too.
- **The model can't look up the replaced messages.** It has the summary and the newest messages. The user still sees the whole chat.

Chosen while planning, and easy to change:

- **It happens before a request, not only between turns.** One turn can make 100 requests, so waiting for its end, as yamca does, is too late.
- **Subagents are summarized in the same way.** The switch counts for them too. They have no button.
- **It starts at 75% of the context**, as in yamca. The rest is for the reply with its reasoning, and for an estimate that is too low. There is no setting for it.
- **The summary is asked for in the chat itself**, with the same system prompt, tools and messages. A local server then has nearly all of that in its prompt cache. Yamca sends a transcript with another prompt, which the server has to read from the start.
- **The summary goes into a user message, not the system prompt.** The system prompt of a started chat doesn't change, and stays in the server's cache.
- **The message that the model is working on is kept word for word**, so that the task can't get lost in a summary.
- **The app adds facts that it knows itself**, such as the folders and the changed files, so these don't depend on the model.
- **An error of the server about a full context also starts a summary.** This covers servers that don't report a size, and estimates that are too low.

Changed by the user on 2026-12-11, after the checks for the user with a real model on a server like llama.cpp:

- **The whole chat is summarized, and nothing is kept word for word but the message of the turn**, as in Claude Code and Codex. An automatic summary took only 2,503 of its 73,007 prompt tokens from the server's cache, which is 3-4%, and needed 58 s against 1-3 s for a normal step. The button's took 99%. The server only reuses its cache for a request that extends one it has seen just before, and the request left out the kept rounds and joined the text to a copy of a message in the middle. Now the request is the whole history, with the text at the end. The 20% of kept rounds, and the button's newest round, are gone.
- **The text says not to answer anything from the messages above.** When the button's request joined it to a question of the user, the model answered the question at the start of the summary.

Not in this plan: a setting for the 75%, a separate model for summaries, editing a summary, undoing one, and keeping the replaced messages in a file.

## What is known

### Raccacodey

- At e8d0842 the 854 unit tests pass.
- `AgentLoop` sends the whole history with every request. Its loop is the only place that knows when the next request is due. `LiveChat` and `SubagentRun` each have one loop and one `ChatSession`.
- `ChatSession.EstimatedInputTokens` counts four characters as a token, and leaves out the tool definitions. `LiveChat.ContextTokens` is the higher of that and the last `prompt_tokens` of the server. It doesn't count what was added since the server's number, so a large tool result can go unnoticed. `SubagentRun` ignores the server's numbers.
- One result of `read_file` or `grep` can have 40,000 characters, which is about 10,000 tokens. One reply can call several tools.
- `FindContextSizeAsync` runs beside the turn and doesn't hold it up. Once it has a size, it doesn't ask that server again while the chat is open, so a server that was restarted with another size isn't noticed.
- `LiveChat._contextSizeServer` and `ServerForm` compare whole `ServerSettings` records, so a new property there is compared too.
- `OpenAIChatCompletionClient` throws the same `HttpRequestException` for every failed status and for an error inside the stream. `LlmAssistantTurnComplete.FinishReason` isn't used by anything.
- A user message can't follow another one with some models, and is thought not to work straight after a tool result with some either (see the [plan of step 5](2026-12-11-subagent.md)).
- What is on screen is in `ChatTurn`, and what the model gets is in `ChatSession`. Replacing messages changes nothing on screen.
- `SubagentRun.RunLoopAsync` takes one off `_requests` after any exception, because it assumes that a request had started. `LiveChat` doesn't handle `ReplyDroppedEvent` in its count, because only a subagent could get one so far.
- `ChatTurn.End` marks all streamed text as complete, also after Stop. `DropUnfinishedText` only removes an `AssistantTextItem`.
- `ChatTurnView.ShouldRender` skips a turn that isn't running unless one of a few values has changed.
- `TestChats` chooses the scripted replies by `messages[1].Content`, which changes with a summary.
- `tools/fake-server.cs` counts the tool results since the last user message, and looks for its words in the last user message. Both change with a summary.

### Servers

| Server | A prompt that is too long |
|---|---|
| llama.cpp | An error with the type `exceed_context_size_error`, and "exceeds the available context size" in its message |
| vLLM | An error with "maximum context length" or "longer than the maximum" in its message |
| OpenAI and some others | An error with the code `context_length_exceeded` |

The first two were read in their source on 2026-12-11. The third is from memory. Some servers give no error and leave out the start of the prompt, which the app can't notice. Ollama is known for this. That is what the field is for.

If a reply fills up the context, llama.cpp ends it with the finish reason `length`. The turn now ends as if the model had finished.

### Yamca

The code is `C:\Repos\yamca\Yamca.Web\Services\ContextCompactor.cs`, `ChatSession.Compact` in `Yamca.Agent\Chat`, and `MaybeCompactAsync` in `ChatViewModel.cs`. Only the idea and the divider in the chat are worth keeping.

| Problem in yamca | Where |
|---|---|
| Only checked after a turn has ended | `MaybeCompactAsync` |
| Keeps the last four turns whatever their size, and does nothing in a chat with fewer | `FindKeepFromIndexForRecentTurns` |
| The transcript can be too long for the model itself | `BuildTranscript` |
| Changes the system prompt | `ChatSession.Compact` |

## Design

### The context size

`ServerSettings.ContextSize` is what the user has entered, or null. It is part of the server's settings, because it is only right for that server and model. A number in the file that is below 1,000 counts as 1,000, and one above 10,000,000 as that.

- **Which one counts**: the size that the server reports. Until it has answered, and if it reports none, the one from the settings. If there is neither, the size is unknown.
- **The server is asked again in every run**, and the last answer counts until the new one is there. The run doesn't wait for it.

**The field** is only in the server form when it is needed:

| After Connect | The form shows |
|---|---|
| The server reports a size | "Connected to …. Its context has 32,768 tokens." No field, and saving clears an old number |
| It reports none | The field "Context size (tokens)", with "The server doesn't say how large its context is. With the right number here, long chats are summarized in time. Can be blank." |
| Not connected yet | The field only if a number is saved |

vLLM can have a size for each model, so the form asks again when another model is chosen. An answer for an earlier choice is ignored.

### Counting

`ChatSession` counts the tokens of the next request, in place of `LiveChat._reportedTokens`:

- After a request, it is the server's `prompt_tokens` plus an estimate of everything added since.
- Without a number of the server, it is an estimate of all messages and the tool definitions.
- It is never less than the estimate of all messages, because some servers may only count what wasn't in their cache.
- Replacing messages drops the server's number.

`LiveChat.ContextTokens` shows this count. It rises a little earlier than now, because it includes the last reply.

### When

`AgentLoop` checks before every request. Here, **the size** is the context size.

1. If the count is above 75% of the size, and the messages after the system prompt make up at least 15% of the size, the chat is summarized. Without the second condition, a long system prompt in a small context would start a summary before every request.
2. If the count is then still above 90%, the results of tools in the newest round are shortened, the longest first, until it is below 75%. None gets shorter than 2,000 characters. Each gets the note `[Shortened by the app, because the context was full. Read a smaller part if you need more.]`. The card on screen keeps the whole result.

**When the context turns out to be full**, both happen without those conditions, and the request is sent once more. That is when:

- the server refuses the request, with one of the errors above
- a reply ends with `length`, and the server's `prompt_tokens` and `completion_tokens` together reach 95% of a known size. The reply is dropped, as in a pause

If the size isn't known, the size of the last request that worked is used instead, and for the first request the count itself.

If the request sent once more ends in the same way, the turn fails with the error of the server, or keeps the reply that was cut off. A summary or a repeated request doesn't count for the limit of requests, so the loop can't count it twice.

With the switch off, none of this happens. The switch is asked for before every request, as the limit is. The error for a full context then says: "The chat is too long for the model's context. Summarize it with the button below the message box, or start a new one." with the error of the server after it. For a subagent, it only says the first sentence.

### Which messages

- **Replaced**: every message after the system prompt. There is nothing to replace if that is fewer than two messages.
- **With the button**, it is the same.

Calls without a result are closed first, as at the start of every run.

### What the model has afterwards

The system prompt, then one user message. Nothing else is kept. In the middle of a turn, the newest results of tools are gone too, and the model reads again what it needs. The user message has these parts:

```
[Summary of this chat so far. The messages themselves are no longer here.]

<the summary>

[Added by the app:
- You can write in: C:/Work/game, C:/Work/assets
- Commands run in: PowerShell 7
- Background processes that are running: web
- Files changed so far: src/Game.cs, src/Player.cs
- A subagent is paused. It goes on by itself once you have finished your reply. Use stop_subagent if the user wants it to stop.]

[The message you are working on, word for word:]

<the message of the turn>
```

- **The message of the turn** is `ChatTurn.UserMessage`, for a subagent its task. It is left out after a turn that has ended and can't go on, because nothing is worked on then.
- **A new message straight after this one**, as after the button, is joined to its end, so that there are never two user messages in a row.
- **Only facts that exist are listed.** The files are the last 30 that were changed, also by subagents, without those of turns that were undone. Those of a subagent's own chat are its own. A paused subagent is only there for the main model.
- **A later summary replaces this message** like any other. The facts are then written again as they are at that time.
- **Notes that haven't been sent yet** aren't touched, and come with the next message.

### Asking for the summary

The request has the whole history as it is, with the same system prompt and tools, and this text at the end. It then begins with the request before it, which the server has in its cache. If the last message is from the user or a tool, the text is joined to a copy of it. Otherwise it is a user message of its own.

> Stop here, and don't use any tools. Don't answer or carry out anything from the messages above. This chat has become too long, so the messages above will be replaced by a summary that you write now. You go on with your work from that summary. Write down: what the user wants, with every wish and limit they gave; what was decided and why; what is done, and what you found out, with the exact names, paths and commands that matter; errors, and how they were solved; what is left to do, and the next step. Leave out the content of files, because you can read them again. Use at most 500 words. Write only the summary.

It fails if the reply has a tool call or no text, or if the context was full. It is then asked for **once more in a short form**:

- without tools
- with the results of tools shortened to 2,000 characters
- without the oldest rounds, until the estimate is at most 60% of the size. A line at the start says that some are missing. A **round** is a user message, or a reply of the model together with the results of its tool calls, and is never split

If the count is already above 90% of the size, the short form is used at once. This happens after a change to a server with a smaller context. The button only does this with a known size, because nothing says that the context is full.

If that fails too, the turn fails with "The chat couldn't be summarized.", with the reason. Any other error, such as a lost connection, fails at once. The messages are only changed after a summary has worked, so **Try again** repeats it. A subagent asks, as after every error of the server.

**Stop** ends it like any request, and the messages stay as they were. **A pause** of a subagent drops it, and it is asked for again when the subagent goes on.

### In the code

- **`Chat/HistoryCut`** has the plain functions: the rounds, whether there is enough to replace, the new user message, the short form and shortening results. No IO.
- **`Chat/ContextSummarizer`** has the rules above. A loop can be given one. It gets functions for the size, the switch, the message of the turn and the facts.
- **`ContextFullException`**, an `HttpRequestException`, is what the client throws for the errors in the table. It looks at the whole body, before that is cut to 500 characters.
- **New events**: a summary has started, the next piece of its text, it is complete, and it was dropped.

### Chat and storage

- **`SummaryItem`** is a new item in a turn, where the summary was made. It is a `StreamedTextItem`. In `chat.json` it is a new kind, `summary`.
- One that isn't complete is never saved, and is removed after Stop, a pause or an error.
- **`LiveChat.SummarizeAsync`** is for the button. It is a run like `UndoAsync`: the chat counts as running, and Stop ends it. The item goes at the end of the last turn, whose status doesn't change. It returns the error for the user, or null.
- **`LiveChat.CanSummarize`** says whether the button would do anything: the chat isn't running, and there is something to replace.
- The chat is saved as soon as messages were replaced, in one save with the item.
- `AppSettings.SummarizesLongChats` is the switch. It is true if the file doesn't have it.

### Screen

- **The card** "Summarizing the chat…", and then "The chat was summarized", looks like the one for reasoning, but stays closed. Open, it has the text and the line "The model now has this in place of the messages above."
- **While it runs**, the line at the end of the turn says "Summarizing". For a subagent this is on its card.
- **The button** is beside the context display, with the tooltip "Summarize now, to make room in the model's context". It is disabled unless `CanSummarize`. An error is shown as a snackbar.
- **The tooltip of the context display** says how to enter the size, if it isn't known.
- **The switch** is in a new section of the settings, "Long chats", before "Limit": "Summarize long chats", with "When a chat has filled about three quarters of the model's context, the model summarizes the messages and goes on from there. You still see all of them. This also counts for subagents."

## Implementation

Each step is one commit. All tests pass at the end of every step, and the build gives no warnings. The integration tests to run are those of the table in `CLAUDE.md`, named here by their number.

- [x] **1. The context size field** (9f75c18)
  - Add `ServerSettings.ContextSize` and its range, the order of the two sizes in `LiveChat`, asking in every run, and the field in `ServerForm`.
  - `ContextSize_IsAskedForWithoutWaiting` expects one question for two messages. Change that on purpose.
  - Add `--context <tokens>` and `--no-context-size` to `tools/fake-server.cs`. The first sets what `/props` reports, and the second makes it report nothing.
  - Test: settings from before, numbers out of range, the server's size against the entered one, before and after the answer, no answer, a size that changes between two messages, and a change of server.
  - Run 3 and 4.
  - Done when, in the running app, the three cases of the form are right, a saved number shows in the context display, and the first run still works.

- [x] **2. Count and cut the history** (d919b8d)
  - Add the count to `ChatSession`, use it in `LiveChat`, and add `HistoryCut`. Nothing is summarized yet.
  - Unit tests for the count: with and without the server's number, a large result after it, tool definitions, and after replacing messages.
  - Unit tests for the cut: each kind of round first and last, several calls in one reply, a newest round larger than 20%, too little to replace, the message of the turn in a kept round and in a replaced one, a user message as the first kept round, and a second summary after a first.
  - For every cut in those tests, check that each result follows its call, that no two user messages are next to each other, and that the system prompt is the same.
  - Unit tests for the short form and for shortening results, also with an emoji where the text is cut.
  - Run 3.

- [x] **3. Summarize in the loop** (d552b39)
  - Add `ContextFullException`, `ContextSummarizer`, the events, and the check in `AgentLoop`. No chat has a summarizer yet.
  - Unit tests for when: below and above 75%, too little to gain, the switch changed during a turn, an unknown size, a refused request, a reply cut off by the context, one cut off by a limit of the server, and the same again after a summary.
  - Unit tests for the request: the same messages and tools as before up to the cut, the text joined to a tool result, and the short form after a tool call, after no text and at once.
  - Unit tests for the ends: failure of both forms, a lost connection, Stop and a pause during the summary. The history must then be as it was.
  - Unit tests for the client: each error in the table, as a status and inside the stream, and other errors, which stay as they are.

- [x] **4. Chats and subagents** (63cdcf8)
  - Add `SummaryItem` and its saved form, the facts, the switch in `AppSettings`, and `LiveChat.SummarizeAsync`. Give the loops of `LiveChat` and `SubagentRun` a summarizer.
  - Handle `ReplyDroppedEvent` in the count of `LiveChat`. In `SubagentRun`, only take a request off after an error if one had started.
  - Let `TestChats` find the replies of a chat also after a summary.
  - Test a chat: a summary at the start of a turn and in the middle of one, Continue and Try again after it, saving and loading with one, a chat from before, and that the messages in `chat.json` and the item always belong together.
  - Test the facts: folders added and removed, another shell, processes that run and that have ended, changed files, an undone turn, and waiting notes, which are still sent once.
  - Test subagents: a summary keeps the task, the reminder still works after one, an interruption during one, and one of the main model while a subagent is paused, which then goes on and passes on its result.
  - Test the limit: a summary doesn't count, in a chat and in a subagent, also after a failed one.
  - Test `SummarizeAsync`: after a finished, a stopped, a failed and a paused turn, the next message after each, Stop, an error, the switch off, closing the app meanwhile, and `CanSummarize` in each state.
  - Run 3 and 4.

- [x] **5. On screen** (ddef1f9)
  - Add the card, the button, the line "Summarizing", the section in the settings, and the tooltip.
  - `ChatTurnView` has to render a turn that has ended while the button's summary is written to it.
  - Change `tools/fake-server.cs`, and list it in its top comment:
    - With `--context`, it refuses a longer prompt as llama.cpp does.
    - It answers the request for a summary with a few lines, slowly enough to watch. They include the number of tool calls so far, which `loop` goes on counting from.
    - Its words are only looked for in the message after `[The message you are working on, word for word:]`, if there is one.
    - `summary tool` makes it answer the request for a summary with a tool call, and `summary error` with an error.
  - Done when, in the running app with a fake server of 16,000 tokens:
    - `output` a few times starts a summary by itself. The card can be watched, the context display falls, and the turn goes on to its answer.
    - `loop` is summarized in the middle of a turn, and still ends after Continue.
    - `delegate loop` is summarized on the card of the subagent.
    - With `--no-context-size` and no number in the field, the refused request starts a summary. With a number, it starts before that.
    - The button works after a finished turn, Stop ends it, and the next message is answered.
    - `summary tool` uses the short form, and `summary error` shows the error with Try again.
    - With the switch off, the error says what to do, and the button then helps.
    - After a restart, the card is still there, and the chat goes on.

- [x] **6. Publish and document** (482ba6f)
  - Publish for `win-x64`, `linux-x64` and `osx-arm64` as before. Run the Windows publish and repeat the checks of step 5. Run all integration tests without a filter.
  - Update `README.md`: long chats are summarized in place of "Long chats aren't shortened", what the model still has afterwards, the button, the switch, and the context size field.
  - Update `design.md`: the status, a link to this plan in step 6 of the build order, when and how a chat is summarized, that subagents are too, the switch and the button, and `settings.json` and `chat.json` in [Storage](../design.md#storage).

## Checks for the user

After step 6, with the Windows publish and your usual model:

- [x] Work in one chat until it is summarized by itself. Read the summary on the card. Does it have everything that matters?
- [x] See whether the model goes on with the task, or starts again and reads the same files.
- [x] Ask about something from before the summary, such as a decision or a wish you had.
- [x] Compare the time of a summary with that of a normal reply. Nearly all of its prompt should come from the server's cache.
- [x] Use the button after a finished task, and start another one in the same chat.

## Open risks

- **A small model writes a poor summary.** It can leave out a wish of the user from an earlier turn, because only the newest message is kept word for word. If that happens, the app can keep earlier messages of the user as well.
- **A model ignores "don't use any tools".** The short form helps, but the server has to read that from the start, and it has less in it.
- **The first request after a summary is slow.** Only the system prompt and the tools are still in the server's cache.
- **Text at the end of a tool result** can be overlooked or taken for part of the result. The same is already done for a message that interrupts a subagent.
- **Very small contexts.** The system prompt, the tools and an `AGENTS.md` of up to 32 KB can take up most of 8,000 tokens. A summary can't help there, and the chat ends with the server's error.
- **Servers that shorten the prompt without an error.** Without the right number in the field, the app can't notice it, and the model forgets the start of the chat, with the system prompt.
- **Errors of other servers.** One that isn't in the table looks like any other error, and Try again repeats the same request. The button still helps. More can be added to the table as they turn up.
- **500 words, 15%, 75% and 90% are guesses.** They are constants in one place, and can be changed once there is experience with real work.
