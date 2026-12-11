# Notes: the subagent

What each step of the [plan](2026-12-11-subagent.md) learned that later steps need.

## Step 1: Make the limit a setting

- **For step 3**: `AgentLoop` takes a `Func<int>` as its last argument. Give it `() => _dependencies.GetSettings().GetMaxRoundTrips()`, as `LiveChat.RunAsync` does. `AppSettings.MaxRoundTrips` is the saved number, which can be null or out of range. Each `ContinueTurnAsync` counts from zero, so the reminder must not give a subagent as many round trips again by accident.
- **Decisions**: a number in the file that doesn't fit an `int` counts as the nearest one too, through a small converter, because it would otherwise make the whole file invalid and lose the server. In the field, text that isn't a whole number brings back the saved one. Arrow keys change the number and save it at once. Escape closes the page without saving what was just typed.
- **Files not in the plan**: `LimitForm.razor` is the section of the settings page. Its text already says that the limit counts for each subagent.
- **In tests**: set a small limit with `_chats.Settings = _chats.Settings with { MaxRoundTrips = 2 }`. In the running app, `loop` reaches 100 calls in about a second, too fast to change the limit by hand during the turn, so only the tests check that.
- **The tests** are now 1,488 passed and 106 skipped, in about 3.8 minutes.

## Step 2: Subagents in a turn

- **For step 3**: set `ToolCallItem.Subagent` to the subagent's `ChatTurn` when it starts, and end that turn with `Complete`, `Stop` or `Fail` before the chat's turn ends. Ending the chat's turn doesn't end the one inside it, and a chat that is loaded takes a subagent saved as running for an interrupted one.
- **For step 3, the note after a restart**: once loaded, such a subagent is `Failed` with `SavedTurn.InterruptedError`, also each time the chat is loaded again before its next save. `SavedTurn.Status` in `chat.json` is still `Running` then. `IsUndone` is only set on the chat's turn, not on the subagent's.
- **For step 4**: `ToolCallItem.Changes`, which the plan doesn't name, gives the call's own change and then those of its subagent. `ChatTurn.Changes` joins them in the order of the cards, so that is the place to sort by number.
- **In tests**: `ChatSubagentTests` is new and has the saving and loading. No tool makes a subagent yet, so it and `GiveToSubagent` in `ChatUndoTests` put one on a card by hand.
- **The tests** are now 1,501 passed and 106 skipped, in about 3.7 minutes.
