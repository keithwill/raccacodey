# Background processes

Part of the [design](design.md). The README's [Background processes](../README.md#background-processes) says what the user sees.

`start_process` starts something long-lived, such as `dotnet watch`, a dev server or a game window, under a name. `get_process_output` reads its output, and with no name lists all processes. `stop_process` stops one. Asking works as for [commands](commands.md), with the same prefixes.

- **Processes belong to the app, not to a session.** Every session can see, read and stop them.
- **A name belongs to one running command.** Starting the same command in the same directory under it returns the existing process. Another command or directory is an error, because the name can be another project's server. The name is free again once the command has ended, and whatever it left running is stopped when a new one takes it.
- **The first output comes with the start.** `start_process` waits up to 3 seconds, so that a wrong command or a port in use shows up at once.
- **The end of the command isn't always the end of the process.** PowerShell doesn't wait for a program with a window, so a game goes on after its command has ended. What the shell started gets half a second to end with it, before the process counts as left running. Such a process can still be stopped and restarted. A compiler server that a build left behind looks the same.
- To the model, commands are on one line and cut after 300 characters.

## The Processes page

It takes the place of the chat, like the settings. A button at the bottom of the sidebar opens it and shows how many are running. The button is only there once there is a process in the list, because only the model starts them, and while the page is open.

The page has each process with its state, command and directory, the output of the chosen one, and buttons to stop and restart them. A restart doesn't ask about the command again. During a restart the process counts as running, for the page and the tools too. The page and the button render at most every 250 ms.

## Notes to the model

**The model is told when a process isn't running any more**, with a note at the start of the next message, unless a tool's result has already said so.

- Only the sessions whose model started the process, or was given it by `start_process`, get the note, also after a restart of the app. One that a [subagent](subagent.md) started counts as started by the main model. A process that the user restarted gets none.
- The chat keeps one process for each name, so when its own model starts a new one under the name, the old one gets no note.
- The manager remembers how a replaced process ended, by its id, while the app runs. Only an id that it never had gives "because Raccacodey was closed". One that was left running when it was replaced gets "was stopped", because the new start stopped what was left.
- A process that has ended but left something running gets "has ended with exit code 0, but something it started is still running". Once the model knows that, it gets no note when the rest ends.

## Stopping

- **Stopping is always a kill**, of the process tree first and then of everything else it started. On Windows, a job object holds all of it, which also reaches what the shell started before it was in the job.
- All of them are stopped when the app closes, without asking. On Windows this also holds if the app crashes. On Linux and macOS, a crash leaves them running, and a process that has lost its parent isn't in the tree.
- Deleting a session stops those that run in its scratch directory. Others that it started go on.
- **Stopping can close the browser.** If a background process opens the default browser while it isn't running, as some dev servers do, the browser is in the job object, and Stop closes it with all its tabs. So does closing the app. This was seen with Chrome, started with `Start-Process` and with `start`. A browser that was already open isn't affected, so the README says to open it first. Nothing is built against it. Servers could be told not to open one.

## Output

- The last 100,000 characters of the output are kept in memory for the page, of which the model gets the last 12,000, cut at a line start.
- The output also goes to files in `processes/`, which the model can search. A file is full at 10 MB, and only the last two of each start are kept. The first file is only made when there is output. A line that never ends is cut once a file has twice its size. After an error in writing, saving isn't tried again.
- The folder is emptied when the app starts, so the manager is made only after the app holds the lock of the data folder.
