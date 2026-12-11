# Notes: summarizing

What each step of the [plan](2026-12-11-summarizing.md) learned that later steps need.

## Step 1: The context size field

- **For step 3**: `LiveChat.MaxContextTokens` is already the size for the summarizer. It is read live from `GetContextSize()`: the server of the run (`_runServer`, null between runs) or else the current one, its reported size if the same server answered, or else its entered number, also one entered during the run. `ServerSettings.IsSameServer` compares without `ContextSize`, so a changed number doesn't drop a reported size. A subagent has no size of its own yet.
- **Decisions**: a null answer counts as "reports none", so a server restarted without a size, or a probe that timed out, falls back to the entered number until the next run. Answers are numbered, and an older one never replaces a newer one. In `ServerForm`, an answer only counts while the connected URL, key and model are the ones it was asked for, and the form can be saved before it has come.
- **The field** clamps to 1,000 to 10,000,000 when it is left, and text that isn't a whole number brings back the last number, as in `LimitForm`. It is below the model.
- **Checking the UI**: start one fake server per case on its own port, such as `-- 8100 --no-context-size`. Run them with `dotnet run --no-build tools/fake-server.cs` after the first has built, because two builds of the same file at once fail. Start `Raccacodey.exe` from `bin` to have its process id.
- **The tests** are now 863 unit tests, and 309 and 239 in the integration filters 3 and 4.

## Step 2: Count and cut the history

- **The count** is `ChatSession.CountInputTokens(tools)`, with the definitions that the request sends. `AgentLoop` calls `ReportInputTokens(prompt_tokens)` when the usage comes, before the reply is in the history, so a subagent's session counts with the server's numbers too, and `LiveChat` only reads it. `ReplaceMessages(messages)` takes the new list, which must begin with the same system message, and drops the server's number. `ChatSession.EstimateTokens(messages)` estimates any messages, as for the 15%.
- **`HistoryCut`** (internal, no IO, returns new lists): `FindRounds`, `FindFirstKept(messages, size, onlyNewestRound)` (null if fewer than two to replace), `Replace(messages, firstKept, summary, facts, turnMessage)` (facts are lines without the "- "), `ShortForm(system and the part to replace, size)` and `ShortenNewestResults(messages, tokensToFree)`. They expect closed calls, so call `CloseOpenToolCalls` first. The texts and the 20%, 60% and 2,000 are constants on it. The 75%, 90%, 15% and 95% are left for `ContextSummarizer`.
- **Decisions**: the message of the turn counts as kept if a kept user message ends with it, because notes come before it. The short form always keeps its newest round, and puts the line in a user message of its own when a reply comes first. A result is only shortened if that makes it shorter, so one just over 2,000 characters stays.
- **Changed on purpose**: `ContextSize_IsAskedForWithoutWaiting` now expects 5,001, because the count includes the reply. The tests are now 892 unit tests, and 309 in the integration filter 3.
