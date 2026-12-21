# Long chats

Part of the [design](design.md). The README's [Long chats](../README.md#long-chats) says what the user sees.

A chat that is about to fill the model's context is summarized, and the model goes on from the summary. This is on by default, unlike yamca.

## The context size

- **It is read from the server when it reports one**, as llama.cpp and vLLM do. The server is asked again in every run, without waiting for the answer, and the last answer counts until then. Answers are numbered, and an older one never replaces a newer one. A null answer counts as "reports none", so a server restarted without a size, or a probe that timed out, falls back to the entered number until the next run.
- **If it reports none**, the form shows an optional field "Context size (tokens)" below the model, which is saved with the server, from 1,000 to 10,000,000. The size that the server reports always wins, and saving the form then clears the field. vLLM can have a size for each model, so the form asks again when another model is chosen.
- Without a known size, the count of the last request that worked stands in for it.
- After a restart, a reopened chat shows its tokens without the size until its first run asks the server again.

## When a chat is summarized

- **Before every request**, not only between turns as in yamca, because one turn can make 100 requests. If the next request would be above 75% of the context, and the messages after the system prompt make up at least 15% of it, the chat is summarized. If it is then still above 90%, the longest tool results of the newest round are shortened, to no less than 2,000 characters, with a note to the model. The card on screen keeps the whole result.
- **When the context turns out to be full**, it is summarized without those conditions, and the request is sent once more. That is when the server refuses a request as too long (with the errors of llama.cpp and vLLM, or the code `context_length_exceeded`), or when a reply is cut off at 95% of a known size. If the request sent again ends in the same way, the turn fails. Without a known size, this is the only way a chat is summarized by itself. Some servers, Ollama among them, instead leave out the start of a long prompt without saying so.
- **Neither a summary nor a request sent again counts** for the [limit](subagent.md#the-limit).

## What is kept

- **Only the system prompt**, which never changes, so it stays in the server's cache. Every other message is replaced by one user message, as in Claude Code and Codex. In the middle of a turn, the newest tool results are gone too, and the model reads again what it needs.
- **The user message** has the summary, then facts that the app knows itself, so they don't depend on the model: the working folder (the scratch folder if there is none) and the added ones, the shell of the run, the background processes the model knows of that are running, the last 30 changed files, and for the main model a paused subagent. Then comes the message of the turn, word for word, so that the task can't get lost, unless the turn has ended and can't go on. A later summary replaces this message like any other, and a new message after it is joined to it, so that there are never two user messages in a row.
- **The model can't look up the replaced messages.** The user still sees all of them, because what is on screen is kept apart from what the model gets. A card where the summary was made has its text, and stays closed.

## How the summary is asked for

- **At the end of the chat**, with the whole history, the same system prompt and tools, and a text after the last message. A local server reuses its cache only for a request that extends one it has seen, so it has nearly all of this in its cache. The [reasoning effort](reasoning-effort.md#the-reasons) is also that of the run, because some templates write it near the start of the prompt. It asks for at most 500 words, without tools, and not to answer anything from the messages. Yamca sends a transcript with another prompt, which the server has to read from the start.
- **If it fails**, because the reply has a tool call, no text, or the context was full, it is asked for once more in a short form: without tools, with tool results cut to 2,000 characters, and without the oldest rounds until it fits in 60% of the context. A round is a user message, or a reply with the results of its tool calls, and is never split. If the request is already above 90% of the context, the short form is used at once.
- If that fails too, the turn fails with "The chat couldn't be summarized.", and Try again repeats it. The messages only change once a summary has worked.

## The switch and the button

**The switch** "Summarize long chats" is in the settings, in "Long chats". It is asked for before every request. With it off, a full context ends the turn with the server's error, after a sentence that says to use the button or start a new chat.

**The button** beside the context display summarizes now, while the chat isn't running, also with the switch off. It summarizes in the same way as in a turn, and also asks the server for its size, like a run. It uses the short form at once above 90% only with a known size. The chat counts as running meanwhile, so Stop ends it, and the messages stay as they were, with no card. An error is a snackbar. Subagents have no button.

## Subagents

Subagents are summarized in the same way, with their task as the message of the turn. While one summarizes, its card's note says "Summarizing", and the chat's line still says that the subagent is working.
