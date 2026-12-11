# Step 4: background processes

This plan covers step 4 of the build order in [design.md](../design.md). At the end, the agent can start something that keeps running, such as a dev server, a watcher or a game window, read its output and stop it. A Processes page shows all of them.

It builds on [step 3](2026-12-10-commands.md) and its [notes](2026-12-10-commands-notes.md). Anything the steps here learn that later steps need goes in `2026-12-10-background-processes-notes.md` beside this file.

## Decisions

Made by the user on 2026-12-10:

- **The Processes panel is a page in place of the chat**, like the settings. A button at the bottom of the sidebar opens it and shows how many are running.
- **The model is told when a process has ended**, with a note at the start of the next message. Only chats whose model started the process get it. This also covers a restart of the app.
- **The output also goes to a file** in the data folder, which the model can search.
- **Deleting a chat stops the processes that run in its scratch folder**, and the dialog names them. Others that the chat started go on.

Chosen while planning, and easy to change:

- **On Windows, a job object holds each process and everything it starts.** Stopping then reaches all of it, and Windows stops it too if the app crashes.
- **`run_command` gets a job object as well**, but only for a timeout and Stop. What a command leaves behind when it ends normally goes on, as now.
- **Stopping is always a kill.** Yamca's `stop_command` and `ports` are left out, because they are two more arguments for a small model to learn.
- **`start_process` waits up to 3 seconds** and returns the first output, so that a wrong command or a port in use shows up at once.
- **A name that is in use for another command is an error**, not the process that has it. Processes are shared by all chats, so "web" can be another project's server.
- **Closing the app stops the processes without asking**, as it does for running chats.
- **Restart doesn't ask about the command again**, because the user presses it.

Not in this step: the subagent, starting processes with the app, sending input to a process, and waiting for a certain output. Nothing is built ahead for them.

## What is known

### Raccacodey

- At b85cc96 the build gives no warnings. 1,312 tests pass and 72 are skipped, in about 3.5 minutes.
- `ICommandApprover.ApproveAsync` takes the tool's name, the command, the directory and the prefixes, so `start_process` can use it as it is. `CommandQuestionView` says "wants to run a command" for every tool.
- `CommandRunner` has what starting a process needs, but private: `CreateStartInfo`, with the quoting for Git Bash and the lines for PowerShell, and the reading of both streams.
- `TerminalText` writes to a `CommandOutput`, and only passes on a line at its end.
- `read_file` and `grep` can read a file that is still being written, because they open it with `FileShare.ReadWrite`.
- The file tools can't write in the data folder outside the chat's scratch folder, and reading is allowed everywhere.
- The chat compares the shell with what the model was last told whenever a message is sent (`LiveChat.Start`). The note about processes can work in the same way.
- `SettingsPage.razor` has the frame of a page: header, close button, Escape, focus. `AppRoot` shows it over the inert chat, with `_showsSettings`.
- `Program.cs` stops the chats in `ConfigureBeforeDispose`, after the window has closed.

### Processes on Windows

Tried on this PC on 2026-12-10, with a windowless program that started each command as `CommandRunner` does and put it in a job object:

- **Killing the process tree isn't enough.** After `sleep 311; echo x` in Git Bash, `Kill(entireProcessTree: true)` left `sleep` running. `TerminateJobObject` ended everything, at once, also with `sleep 312 & sleep 313 | cat`.
- **A crash is covered.** With `JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE`, killing the app also ended `sleep` in Git Bash and `ping` in PowerShell.
- **The shell can be put in the job after it has started.** Something it starts before that would escape, but in 60 starts of Git Bash, whose `bash.exe` starts another one at once, nothing did.
- **PowerShell doesn't wait for a program with a window.** With `winver`, the shell ended with code 0 after half a second, while the window stayed open. Git Bash waits. So the end of the shell isn't the end of the process.
- **`dotnet run` leaves a compiler server behind.** `VBCSCompiler` was still in the job 15 seconds after the program had ended. So a job that isn't empty doesn't mean that the process is still running either.
- **Closed input stops some watchers.** `esbuild --watch` ended at once, and said that it was because its input was closed. With the input left open it went on. `dotnet watch` and Vite worked with both.
- **A program can wait in the middle of a line.** `Use another port? (y/n) ` only arrived when the program ended, because it has no line break.
- **A folder can't be deleted while a process runs in it.** It could right after the job was ended.
- **A file can't be renamed while `read_file` or `grep` has it open**, so the output file can't be rotated by renaming.

### Yamca

`BackgroundProcessManager`, `BackgroundProcess` and the tools are in `C:\Repos\yamca\Yamca.Agent\Tools\ProcessManagement`, and the page is `Yamca.Web\Components\Pages\Processes.razor`. Keep the general shape: one manager for the app, a process per name, `Changed`, and a restart from the first request. These are problems to fix in the copy:

| Problem in yamca | Where |
|---|---|
| Stopping and closing miss programs that have lost their parent, and a crash leaves everything running | `BackgroundProcessManager.StopProcess` |
| A game started from PowerShell counts as exited, and then can't be stopped | `OnExited`, `StopProcess` |
| Two starts of the same name at once both start, because the lock is released between the check and the start | `Start` |
| Returns the running process even if the command is another one | `Start` |
| A process that was stopped shows as failed | `BackgroundProcess.MarkExited` |
| Returns before the command can fail | `StartProcessTool` |
| Up to 2,000 lines of 16,000 characters go to the model in one result | `GetProcessOutputTool` |
| Raises `Changed` for every line, and the page renders each time | `Start`, `Processes.razor` |

## Design

New code goes in `Raccacodey.Agent/Processes`, apart from the tools and `ProcessGroup`, which is in `Commands` because `CommandRunner` needs it too.

### Ending everything that was started

```csharp
internal sealed class ProcessGroup : IDisposable
{
    static ProcessGroup Attach(Process process, bool endsWithApp);
    bool? HasRunning { get; }   // null if it can't be known
    void Kill();
}
```

- On Windows it is a job object. `endsWithApp` sets `JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE`: true for background processes and false for `run_command`. The handle isn't inherited.
- On Linux and macOS, or if the job can't be made, `Kill` kills the process tree as now, and `HasRunning` is null.

### A background process

`ProcessManager` is one for the app, and can be used from any thread. A `BackgroundProcess` has an id, a name, the command, the directory, the shell, the start time and a state:

| State | When | Shown as |
|---|---|---|
| Running | The shell is running | Running |
| Left running | The shell has ended, but something it started hasn't | Command ended, something it started is still running |
| Ended | Nothing is left | Ended with exit code 1, or Stopped |

- **Left running** comes from `HasRunning`, or where that is null, from the output still being open. It is checked once a second, only while a process is in this state. Both a game and a left-over compiler server look like this, and can't be told apart, so it can be stopped but doesn't keep its name taken.
- **Starting** holds a lock from the check of the name until the process runs. Names ignore case and can have up to 60 characters, without control characters.
  - Running, with the same command and directory: nothing is started, and the existing one is returned.
  - Running, with another command or directory: an error that says what has the name, and to choose another or stop it first.
  - Left running or ended: what is left is stopped, and the new one takes its place.
- **The input stays open**, and nothing is written to it. The exception is a command over 8,000 bytes in Git Bash, which comes through the input and has to close it.
- **Stopping** kills the group and waits up to 5 seconds until it is empty. The state is then Stopped, whatever the exit code is.
- **Restart** stops it and starts the same command in the same directory and shell. It keeps the id. If it can't be started, the entry stays and the page shows why.
- **`StopAllAsync`** stops everything, and no process can be started after it. `Program.cs` calls it after the chats have stopped.
- Ended processes stay in the list until the app closes. Nothing about them is saved.

### Output

`ProcessOutput` takes the lines of both streams, as `CommandOutput` does. `TerminalText` gets a delegate in place of `CommandOutput`, so that both can use it, and can give the unfinished line it holds.

- **In memory** it keeps the last 100,000 characters, for the page and the tools. Reading it adds the unfinished lines, so that a question such as `(y/n)` can be seen.
- **In files** it keeps all of it up to a limit, in `processes/` in the data folder: `web-1.txt`, then `web-2.txt` and so on. Characters that can't be in a file name become `-`, and the number is one that isn't in use.
  - A file is full at 10 MB, at the end of a line. The next one is then started, and the one before the last is deleted, so the last 10 to 20 MB are always there. If it can't be deleted because it is being read, that is tried again with the next file.
  - It is opened with `FileShare.Read` and written without a buffer, so that `grep` finds the newest lines.
  - If writing fails, the process goes on, and the tools say that the output isn't being saved.
- The folder is emptied when the app starts, while it holds the lock of the data folder. A file that can't be deleted is left.
- `Changed` is raised for states and for output. The page renders at most 4 times a second.

### Tools

Descriptions are short, as the design wants.

| Tool | Arguments | Result |
|---|---|---|
| `start_process` | `name`, `command`, `prefixes`, and optional `working_directory` | The state after up to 3 seconds, and the output so far |
| `get_process_output` | optional `name` | The state and the last 12,000 characters. Without a name, a line for each process with its state, command and directory |
| `stop_process` | `name` | That it was stopped, or had already ended |

- `start_process` checks its arguments as `run_command` does, and both use the same code for that. Then it checks the name, and only asks the user if something would be started. The name is checked again at the start, because the answer can take a while.
- It returns early if the command ends. An exit code other than 0 makes the result an error.
- If there is more output than the 12,000 characters, the first line of the output says how much was left out and names the files.
- An unknown name is an error that lists the names there are.
- Stop during the 3 seconds leaves the process running.
- `run_command` sends anything that doesn't end by itself to `start_process`, in its description and in the error after a timeout.

The tools reach the manager through `ToolContext.Processes`, which `LiveChat` provides for each run, as it does `Files` and `Commands`. That is also how the chat knows what its model was told.

### Telling the model

`session.json` gains the optional `processes`: the id and name of each process that this chat's model started, or was given by `start_process`, and believes to be running.

- It is added before the 3 seconds, and removed when a tool result says that the process has ended or was stopped.
- When a message is sent, each one that isn't Running any more gets a note and is removed:
  - `[Note: The background process "web" has ended with exit code 1.]`
  - `[Note: The background process "web" was stopped.]`, also if another chat stopped it
  - `[Note: The background process "web" was stopped, because Raccacodey was closed.]`, if the id isn't known
- A process that the user restarted keeps its id, so there is no note.
- As with the shell, Continue sends no message and so no note.

### Deleting a chat

`ChatManager` can name the processes whose directory is the chat's scratch folder or in it, and that haven't ended. `DeleteDialog` lists them as "These background processes run in it and will be stopped". `DeleteAsync` stops them after the chat has closed and before its folder is deleted, also those started while the dialog was open.

### Screen

- **Sidebar**: a "Processes" button below the list of chats, always there, with the number that are running or left running.
- **Processes page**: opened with that button, and closed with its own button, Escape or by choosing a chat. The frame of `SettingsPage` becomes a component that both use. `AppRoot` shows one page at a time, and the focus goes back to the button that opened it.
  - The list has the name, the state, the command, the directory, and since when. Running ones come first, then the newest.
  - Each has Stop, or Restart if it has ended. A running one has both.
  - The chosen one shows its output below the list, kept at the end unless the user scrolls up, and the folder of its files. The first one is chosen at the start.
  - Without processes, it says that the model starts them.
- **Question**: for `start_process` it says "The model wants to start a background process:". The rest stays the same.
- **Cards**: "Start" with the name and the command, shown like the command of `run_command`. "Process output" and "Stop process" with the name.

## Implementation

Each step is one commit. All tests pass at the end of every step, and the build gives no warnings.

- [x] **1. End everything a command started** (8f5b318)
  - Add `ProcessGroup`, and use it in `CommandRunner` for a timeout and Stop. Update the comments there that say what isn't reached.
  - Test on Windows, in each installed shell: a timeout and Stop with `sleep 60; echo x` and `sleep 60 | cat` in Git Bash, also in a command over 8,000 bytes, leave nothing running. What a command leaves behind when it ends normally goes on. `HasRunning` is right before and after.
  - Test `endsWithApp` by closing the group while something is running.

- [x] **2. The output of a process** (47290ac)
  - Give `TerminalText` a delegate and its unfinished line. Share starting the shell and reading the streams between `CommandRunner` and what comes in step 3. Add `ProcessOutput`, and the `processes` folder in `AppPaths`.
  - Test: the last 100,000 characters, an emoji at the cut, unfinished lines in both streams, a third file that removes the first, a file that is being read at that moment, a name with `/`, `:` or only dots, `con`, a folder that can't be written, and `grep` finding a line that was just written. The tests of `CommandOutput` and `TerminalText` pass as before. The limit of 10 MB can be set in tests.

- [x] **3. The manager** (e7ccda3)
  - Add `BackgroundProcess` and `ProcessManager`.
  - Test in each installed shell: output, exit codes, Stop, Restart with the same id, a shell that can't be started, and input that stays open.
  - Test the names: the same command, another command, another directory, other case, two starts at once, and a name that is free again after its process has ended.
  - Test a program that outlives its shell: it is left running, can be stopped, and makes way for a new start. On Windows use a program with a window, such as `winver`, from PowerShell, and end it in every case.
  - Test `StopAllAsync` with several processes, a start after it, and the folder being emptied at the start, also with a file in use.

- [x] **4. The tools and the notes** (b7d1d81)
  - Add the three tools, `ToolContext.Processes`, `processes` in `session.json` and the notes, and stopping when a chat is deleted. Change the description and the timeout error of `run_command`. Don't register the tools in `Program.cs` yet, because there is no page to stop a process.
  - Test the tools: each answer to the question, a covered command, no question if it is already running or the name is taken, a name that was taken while the question was open, a command that fails within 3 seconds, one that goes on, long output, no processes, an unknown name, and Stop while waiting.
  - Test the notes: each of the three, a process that another chat stopped, a restarted one, no note after a tool has said it, a note only once, a chat from step 3, and that the notes aren't in the title or the shown message.
  - Test deleting a chat with a process in its scratch folder, in a folder below it, and one elsewhere that goes on.

- [x] **5. Processes on screen** (63785d3)
  - Register the manager and the tools, and stop all processes in `ConfigureBeforeDispose`. Add the page with its shared frame, the sidebar button, the cards, the text of the question and the dialog.
  - Add words to `tools/fake-server.cs`, and list them in its top comment: `server` (a line every second without end, after an unfinished line on the error stream), `crash` (ends with exit code 3 after 10 seconds), `window` (`winver`, only on Windows), `processes` (`get_process_output` without a name), `log` (that of `server`) and `halt` (stops `server`). Words are found anywhere in a message, so check them against those that are there.
  - Done when, in the running app:
    - `server` asks, appears on the page with its output, and can be stopped and restarted there. A second `server` in another chat returns the same one.
    - `window` shows a window, and Stop closes it.
    - After `crash` has ended, the next message has the note. So does the first message after a restart of the app with `server` running.
    - Deleting a chat without a folder names `server`, stops it and removes the folder.
    - Closing the window, and ending `Raccacodey.exe` in the Task Manager, both leave nothing running, also with Git Bash.
    - The settings page works as before, also Escape and the focus. Typed text is still in the composer after closing either page.
    - The window stays quick with a process that writes thousands of lines a second.

- [x] **6. Publish and document** (589d052)
  - Publish for `win-x64`, `linux-x64` and `osx-arm64` as before. Run the Windows publish and repeat the checks of step 5.
  - Update `README.md`: what background processes are, that all chats share them, the page, when they are stopped, where their output is and that it is gone after the next start, and that a timeout and Stop now end everything on Windows. Remove that background processes can't be started.
  - Update `design.md`: the status, a link to this plan in the build order, and the Processes page, notes, names, the output files in [Storage](../design.md#storage), and deleting a chat. If the app crashes, processes are only left running on Linux and macOS. The risk "Processes that outlive their command" now only holds there.

## Checks for the user

After step 6, with the Windows publish and a real server:

- [ ] Ask for a small web page with a dev server. See whether the model uses `start_process` by itself, or tries `run_command` first.
- [ ] Ask for a small game with a window, then for a change to it. The old window should go and the new one appear.
- [ ] Let `dotnet watch` run while the model changes the project, and break the build once. See whether it looks at the output, and how often it asks for it.
- [ ] Stop a server on the page and ask for something that needs it.
- [ ] Work in two projects at once, each with a server, and judge whether the names get in the way.

## Open risks

- **A browser can be in the job.** `dotnet watch` and other servers can open the default browser. If it wasn't running yet, it counts as started by the process, and stopping closes it with all its tabs. Step 5 tried this with Chrome, and it happened both with `Start-Process` and with `start`. A Chrome that was already open stayed open in step 6. Nothing is built against it, and the README says so. The servers could be told not to open one.
- **Asking for the output again and again.** A model that waits for a build can use up its 30 round trips with `get_process_output`. If this happens, the tool could get a time to wait.
- **A kill gives no time to clean up.** A server can lose what it hasn't saved, or leave a lock file behind.
- **Programs that aren't started directly**, such as Store apps, scheduled tasks or containers, aren't in the job, and go on.
- **Secrets in the output.** The files in `processes/` are plain text, and any chat can read them. They stay until the next start of the app.
- **Linux and macOS.** Without a job object, a process that has lost its parent isn't stopped, and a crash leaves everything running. Nothing here is tested there.
