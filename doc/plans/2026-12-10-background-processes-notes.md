# Notes: background processes

What each step of the [plan](2026-12-10-background-processes.md) learned that later steps need.

## Step 1: End everything a command started

- **For steps 2 and 3**: `ProcessGroup.Attach(process, endsWithApp)` never fails. Call it right after the start. The group doesn't own the process, so dispose that after the group. `HasRunning` is null without a job, also on Windows if the process had already ended when it was attached. `Kill` can be called again, also with nothing left, but doesn't wait: poll `HasRunning` until it is false. Disposing a group with `endsWithApp` ends everything in it, so keep it as long as anything may run.
- **Decision**: `Kill` ends the process tree first and then the job, on Windows too. The plan only has the job there, but this also reaches what the shell started before it was in the job.
- **The comments on long commands in Git Bash** gave the missed programs as the reason for not sending every command through the input. That is gone. The reasons left are `$REPLY` and `eval:` in syntax errors.
- **In tests**: `SlowPrograms`, which the plan doesn't have, gives commands that run for a minute, also without a parent, and finds them by a number in their command line. It ends what is left when disposed. Looking for them starts PowerShell and takes about half a second. Trying to delete the folder a program runs in doesn't show whether it runs: with `sleep` from Git Bash the folder could be deleted.
- **The tests** are now 1,336 passed and 78 skipped, in about 4.8 minutes. Timeouts of several commands are tested at once, to save time.

## Step 2: The output of a process

- **For step 3, starting**: `ShellProcess`, which the plan doesn't name, has what `CommandRunner` did. Call `Start(shell, command, directory)`, which throws `Win32Exception`, then `ProcessGroup.Attach`, then `SendInput(…, staysOpen: true)`, and `ReadAsync(stream, output.AddStream())` for each of the two streams. With the input open, all three Windows shells end by themselves as usual.
- **For step 3, the output**: make a `new ProcessOutput(paths.ProcessesFolder, name)` for each start, also for a restart, because nothing can be added after `Complete()`. It then takes the next free number, and the files of the one before stay until the folder is emptied, which isn't done yet. Call `Complete()` once nothing is left: it finishes the last lines and closes the file, and `Read` still works. `Changed` comes for every piece of output, on any thread and outside the lock, so the page has to limit itself.
- **For step 4**: `Read(12_000)` gives the end of the output, cut at a line start, with `LeftOut` for the number of characters before it, `Files` with full paths, and `FileError` if it isn't being saved. Both streams' unfinished lines are at the end of the text, but only get into the file once they are finished.
- **Decisions**: the first file is only made when there is output. A line that never ends is cut once a file has twice its size, or the file would grow without limit. After an error in writing, saving isn't tried again. The rule for cutting the end is shared with `CommandOutput`.
- **The tests** are now 1,366 passed and 84 skipped, in about 4.9 minutes. `File.ReadAllText` can't open a file that is still being written, so tests open it with `FileShare.ReadWrite`.

## Step 3: The manager

- **For step 4, the API**: `ProcessManager.Check(name, command, directory)` says without starting anything what `StartAsync` would return: an error, the process that is already running, or null if it would start one, which is when to ask the user. `StartAsync` checks again. It never throws for a command that can't be started, only if it is cancelled before the start. `Find(name)` also finds ended ones. `Status` has the state, the exit code of the shell (null if stopped) and `WasStopped`. `StopAsync` returns false if the process had already ended. Nothing waits for the end of a process yet, as `start_process` has to for its 3 seconds.
- **Open for step 4, the notes**: a new start under the name of an ended process has a new id, and the old one leaves the list. If another chat does that, the id in `session.json` isn't known any more although the app wasn't closed, so the note "because Raccacodey was closed" would be wrong. The manager doesn't remember the ids it replaced.
- **For step 5**: create `ProcessManager` at the start, after taking the lock of the data folder, because its constructor empties `processes/`. `RestartAsync` returns why it failed, or null, and the page has to keep that text. `Processes` is already in the order of the page. `Changed` is one event for the list, states and every piece of output. `StopAllAsync` can be waited for on the UI's thread, if no handler of `Changed` waits for that thread.
- **Decisions**: `ProcessRun`, which the plan doesn't have, is one start of a process, and a restart gives the same `BackgroundProcess` a new one. What the shell started gets half a second to end with it, before it counts as left running. If a new start fails, the ended process that had the name stays in the list. `OutputSnapshot` is now public, for the page.
- **The tests** are now 1,420 passed and 106 skipped, in about 5.3 minutes. They show the window of `winver` for a moment. `SlowPrograms` has it as `Window`, and `EndAll` ends its programs before the end of a test.

## Step 4: The tools and the notes

- **For step 5**: register `StartProcessTool`, `GetProcessOutputTool` and `StopProcessTool`. `ProcessManager` is already registered in `Program.cs`, because `ChatManager` needs it, but nothing calls its `StopAllAsync` yet. Until the tools are registered, the description of `run_command` names a tool that the app doesn't have. `ChatManager.GetScratchProcesses(id)` gives the names for the dialog, and `DeleteAsync` already stops them. The question has the `ToolName` `start_process`.
- **How the notes work**: tools reach the manager through `ToolContext.Processes`, a `ProcessAccess`. They call `Follow` for a process that the model is given, and `Unfollow` when a result says that it isn't running. The chat keeps one process for each name, so when its own model starts a new one under the name, the old one gets no note.
- **Decided by the coordinator, not by the user**: the manager remembers how a replaced process ended, by its id, while the app runs (`GetStatus(id)`). It gets the ordinary note, and only an id that the manager never had gives "because Raccacodey was closed". One that was left running when it was replaced gets "was stopped", because the new start did stop what was left.
- **Decisions on left running**: the tools and the note say "has ended with exit code 0, but something it started is still running", which the plan doesn't word. Once the model knows that, it gets no note when the rest ends, so it isn't told when a game from PowerShell is closed. To the model, commands are on one line and cut after 300 characters, in the list and in the error about a name in use.
- **The tests** are now 1,467 passed and 106 skipped, in about 5.6 minutes. `StartProcessTool.WaitTime` can be set in tests. `TestChats.Processes` is the manager of its chats, and `Reload` makes a new one. `TestApprover` came out of `RunCommandToolTests`.

## Step 5: Processes on screen

- **Files not in the plan**: `PageFrame.razor` is the shared frame, and `settings.js` is now `page.js`. `ProcessesButton.razor` is the button in the sidebar. It and `ProcessesPage.razor` render through `RenderLimiter`, 250 ms after a change. `ChatView` still has its own code for that.
- **Decided by the coordinator, not by the user**: a message between the stop and the start of a restart gets no false note. `BackgroundProcess.Status` says Running during the whole restart, for the page and the tools too. If the new start fails, the next message has the note.
- **Decisions**: a process that is left running has Restart as well as Stop, so that a game from PowerShell can be started again with one click. The page keeps showing the chosen name when another process takes it. The reason for a failed restart stays until the next try or until the page is closed.
- **For step 6, a browser is in the job**: Chrome wasn't running, and was started by a background process with a throwaway profile, once with `Start-Process` and once with `start`. Stop closed all of it both times. So the open risk is real for a browser that wasn't running yet, and nothing was built against it. The README should say so.
- **Repeating the checks**: start the app with `Start-Process -PassThru` to have its PID, close it with `CloseMainWindow()`, and end it as the Task Manager would with `Stop-Process -Id`. Then look for the command lines in `Win32_Process`. For two chats with one folder, set `folder` in both `session.json` files while the app is closed. The fake server has no word for much output, orphans such as `sleep 311; echo x` in Git Bash, or the browser, so those came from a small server that turns a message into a call of `start_process`.

## Step 6: Publish and document

- **The published app passes the checks of step 5**, driven over the debug port, also with Git Bash. `win-x64` is 93 MB, `linux-x64` 95 MB and `osx-arm64` 99 MB, as `du` counts them.
- **A browser that is already open isn't affected**: with Chrome open in a throwaway profile, a background process opened a page in it, and Stop left it open. So the README says to open the browser first.
- **For step 5 of the build order, the subagent**: the chat keeps the list of processes that its model believes to be running, through `ToolContext.Processes`. If a subagent starts one, decide whether its parent is told when it ends, because the subagent is gone by then.
- **Repeating the checks**: the words `server` and `window` ask every time, because nothing covers them. After `say`, wait for the question itself, not for the Stop button to be gone, which is also true before the turn has started.
