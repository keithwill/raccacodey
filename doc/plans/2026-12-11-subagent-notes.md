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

## Step 3: A subagent that the main model waits for

- **For step 4**: `LiveChat.RunSubagentAsync` starts a `SubagentRun`, waits for it and words the result or the notes, with `SubagentEnd`. All of that now happens inside the tool call, so going on after an interruption has to move it out. `SubagentRun` only leaves out `run_subagent` by name, so add `stop_subagent` there. It counts requests itself, because each `ContinueTurnAsync` counts from zero. The reminder doesn't reset the count, "Go on" after the limit does, and a failed request doesn't count.
- **For step 5**: the Stop button calls `LiveChat.StopSubagent(call.Subagent)`, which already works and does nothing for one that has ended. `SubagentQuestion` has `Error` (null at the limit), `GoOn()` and `Stop()`, and needs a view, or the chat waits without showing anything. `UserQuestion.IsFromSubagent` is set for it too. While a subagent asks, its own turn has `WaitingForUser`, but the chat's turn stays at `RunningTools`.
- **Processes**: `ProcessAccess.Follow` now also says whether the tool has just started the process, because a subagent can be given one that was already running. `SubagentProcesses`, which the plan doesn't name, keeps the chat's list right. One that is only left running is also listed as "still running" in the result.
- **Decisions**: the chat is also saved when a subagent starts, so that its card survives a crash before the first result. A subagent that forgot its result twice ends as `Completed`, and only the call has failed. If its last reply is blank, the last message with text is passed on. In notes, the lines about files and processes are notes of their own.
- **The tests** are now 1,564 passed and 106 skipped, in about 3.9 minutes. `SubagentTests` is the base class for the tests in `Subagents`: `Main` and `Sub` have the replies of the two models.

## Step 4: Interrupt and stop

- **For step 5**: register `StopSubagentTool` too. `LiveChat.CanInterrupt` says when the composer has both buttons, and `Interrupt(text)` returns false if the text has to stay there, also while the main model is answering. `ChatTurn.IsPaused` is for "Paused" on the card. `UserMessageItem` needs a view, and is inside the chat's turn. `Changed` can now come from two threads at once.
- **Decisions on the ends**: if the subagent ends during the pause, its card has the result at once, and the main model gets it after its reply, from `stop_subagent`, or in a note if the turn is stopped first. The limit counts all requests of the main model in a turn, also after the subagent has gone on. Continue and "Try again" don't send the note that the subagent was stopped, only the next message does, as for all notes.
- **Decisions on questions**: after a pause, the tool checks again whether it has to ask, so nothing is asked that the user allowed meanwhile. `AskAsync` returns without an answer then, which is why `FileChanger` and `CommandApprover` changed.
- **Known gap**: if the app is killed after the subagent has ended in a pause, but before the main model got the result, only the card has it.
- **The tests** are now 1,614 passed and 106 skipped, in about 4.1 minutes. `ScriptedReply.Gate` holds a reply back until a test lets it go on, and `HoldMain` in `SubagentInterruptTests` uses it.

## Step 5: The subagent on screen

- **Files not in the plan**: `TurnSteps` is the shared list of steps with the line about waiting, `ToolCallHeader` is the header that `ToolCallCard` and `SubagentCard` share, `UserMessageView` is a message of the user, and `SubagentQuestionView` has the question at the limit or after an error.
- **Decisions**: the number of tool calls on the card includes the one of `subagent_result`, because that has a card too. While the subagent is paused, the last line in its card says "Paused", also if a command goes on, which shows that on its own card. A card without a subagent, such as after `run_subagent` during a pause, is an ordinary tool card.
- **For the README**: if the app is killed while the subagent is writing, its card has the steps so far but not the unfinished text, as for the main model. After closing the window, that text is there too. The app only has a dark mode.
- **Repeating the checks**: the app was driven over the debug port with a script that isn't in the repository. `delegate write` only counts as a change if the chat has a working folder: send a message, close the app, set `folder` in `session.json`, and start it again. After a restart, wait for the list of chats before clicking in it. The main model answers an interruption in about a second, so look at the paused state within half a second. For Stop, count the shells that have the app as their parent in `Win32_Process`.
- **The tests** are still 1,614 passed and 106 skipped, in about 4.1 minutes. The app has no tests of its own, so only the checks in the running app cover this step.

## Step 6: Publish and document

- **The published app passes the checks of step 5**, driven over the debug port with a new data folder. `win-x64` is 93 MB, `linux-x64` 95 MB and `osx-arm64` 99 MB, as `du` counts them.
- **For step 6 of the build order, summarizing**: there are two kinds of history. That of the chat is in `LiveChat._session`, which only the run may change, and `TakeSnapshot` makes a change of it the one that is saved. That of a subagent is in `SubagentRun._session`, and isn't saved. A subagent has no display of its context, and its token counts don't reach the chat.
- **Where it can happen**: a full context is an error of the server now, and "Try again" repeats the same request. A summary must keep each tool call together with its result, and during an interruption the main model must still know that a subagent is paused. The steps on screen are in `ChatTurn` and not in the messages, so they can stay whole.
- **Left alone**: the hint below the system prompt in the settings says "Only new chats use this". A new subagent in an old chat uses the changed text too, as the README and the design doc now say.
