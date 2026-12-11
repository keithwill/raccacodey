# Notes: summarizing

What each step of the [plan](2026-12-11-summarizing.md) learned that later steps need.

## Step 1: The context size field

- **For step 3**: `LiveChat.MaxContextTokens` is already the size for the summarizer. It is read live from `GetContextSize()`: the server of the run (`_runServer`, null between runs) or else the current one, its reported size if the same server answered, or else its entered number, also one entered during the run. `ServerSettings.IsSameServer` compares without `ContextSize`, so a changed number doesn't drop a reported size. A subagent has no size of its own yet.
- **Decisions**: a null answer counts as "reports none", so a server restarted without a size, or a probe that timed out, falls back to the entered number until the next run. Answers are numbered, and an older one never replaces a newer one. In `ServerForm`, an answer only counts while the connected URL, key and model are the ones it was asked for, and the form can be saved before it has come.
- **The field** clamps to 1,000 to 10,000,000 when it is left, and text that isn't a whole number brings back the last number, as in `LimitForm`. It is below the model.
- **Checking the UI**: start one fake server per case on its own port, such as `-- 8100 --no-context-size`. Run them with `dotnet run --no-build tools/fake-server.cs` after the first has built, because two builds of the same file at once fail. Start `Raccacodey.exe` from `bin` to have its process id.
- **The tests** are now 863 unit tests, and 309 and 239 in the integration filters 3 and 4.
