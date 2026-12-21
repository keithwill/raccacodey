# Subagent

Part of the [design](design.md). The README's [Subagents](../README.md#subagents) says what the user sees.

**The purpose is to keep the main chat small, not to save time.** The main model can hand out whole units of work, one after the other, and only the results take up its context. This matters most for small local models.

There is one kind. `run_subagent` takes only a `prompt`.

- It uses the same server, model, [reasoning effort](reasoning-effort.md), shell, folders and permissions as its session, and has every tool except `run_subagent` and `stop_subagent`.
- **Its system prompt** is that of a new session, so the user's text or the built-in one, the folders, the shell and `AGENTS.md`. In place of the paragraph about handing out work comes another: it is a subagent, nobody can answer questions, and only what it gives to `subagent_result` is passed on.
- **Its permission questions appear in the parent session**, marked as coming from the subagent. This differs from yamca, where subagents are allowed everything and never ask.
- It finishes by calling `subagent_result`, a tool only it has. If it ends its reply without that, it gets one reminder. If it forgets again, its last message with text is passed on as an error.
- Subagents run one at a time, which suits a local server.
- **Its transcript opens inside the card** of the tool call, also while it works. The card has a Stop button, which ends only the subagent. The number of tool calls on the card includes the one of `subagent_result`.
- **The chat is saved when a subagent starts**, so that its card survives a crash before the first result.
- **It can't go on after a restart**, because only what the card shows is saved, not its messages. A subagent saved as running is loaded as failed, and the next message tells the model.
- **Its chat is [summarized](long-chats.md) like the main one**, with its task kept word for word. The switch counts for it too, and the card shows the summary.

## The limit

A turn pauses after 100 requests to the model, and so does a subagent. The number is a setting, from 1 to 10,000, and a change counts at once. It is only there to catch a model that goes in circles, not to end real work.

- Each subagent has a count of its own. Its requests don't count for the main model.
- At the limit, the turn offers Continue, and a subagent asks whether to go on. Either can then make as many requests again. The reminder about `subagent_result` doesn't reset the count, and a failed request doesn't count.
- A subagent also asks after an error of the server, so that a restart of the server doesn't lose its work.
- The limit of the main model counts all its requests in a turn, also after a subagent has gone on.

## Interrupting

The main model waits for its subagent, but the user can send a message meanwhile. That pauses the subagent, and the main model answers with all its tools. When it has ended its reply, the subagent goes on by itself.

- **The message belongs to the turn that is running.** Undo and "Allow once" cover everything up to the end of that turn.
- **`run_subagent` returns with the message in its result**, and its card stays open. The result of the subagent follows later as a user message. The templates of some models are known to reject a user message straight after a tool result, which is why the first message isn't sent as one. Another message, after the main model has replied, is.
- **Pausing is immediate.** A reply that the subagent is writing is dropped and asked for again later. A question is taken away, and asked again if it is still needed. A tool that is running goes on to its end. The card's last line says "Paused".
- **`stop_subagent`** ends the paused subagent, for when the user asks for that. It has no arguments.
- If the subagent ends during the pause, its card has the result at once, and the main model gets it after its reply, from `stop_subagent`, or in a note if the turn is stopped first.
- A subagent never outlives the run of its turn. If that is stopped, fails or reaches the limit during a pause, the subagent is stopped.
- Without a subagent that is working, a message can't be sent during a turn.
- **Known gap**: if the app is killed after the subagent has ended in a pause, but before the main model got the result, only the card has it.

## What the main model is told

- The result, or that the subagent forgot it, or that the user stopped it. After a Stop by the user, also not to start it again unless the user asks.
- **Which files the subagent changed, and which background processes it left running.** The app adds this, so it doesn't depend on the subagent.
- If the turn ends or the app is closed while there is a subagent, there is no result to say this in. The next message then starts with a note. Continue and Try again don't send it, only the next message does, as for all notes.
- A folder that the user added in a question of the subagent, with a note too.

## In the code

The subagent of a chat is a `ChatSubagent`, in `Raccacodey.Agent/Subagents`, from its start until the main model has been told how it ended. It owns the subagent that is running and the texts the main model gets about it, and reaches its chat through `ISubagentHost`. The tools `run_subagent` and `stop_subagent` call it while the run waits for them.

It has no lock of its own, but takes the chat's, because a message that [interrupts](#interrupting) it also takes the open question away in the same step. [The design](design.md#in-the-code) says why.
