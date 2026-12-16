# Raccacodey design sketch

Status: draft, 2026-12-10. Steps 1 to 6 of the [build order](#build-order) are built, following the plans linked there, and releases are made as [their plan](plans/2026-12-11-releases.md) describes. Images can be pasted into a message, as the [pasted images plan](plans/2026-12-11-pasted-images.md) describes.

Raccacodey is a desktop AI agent for local models. You open it like any other app, give it the URL of an OpenAI-compatible server, and chat. It can read anything you can read, write in the folders you add, and run the commands you allow. It is mainly for coding and small games, but handles general requests too.

It is based on [yamca](https://github.com/keithwill/yamca), with far fewer features and settings.

## Goals

- Start by double-clicking an app. No terminal, port or browser tab.
- Need only a server URL to get going. The API key is optional.
- Work well with smaller local models: few tools, short prompts, and a subagent to keep context small.
- Never put Raccacodey's own files in the user's folders.
- Run on Windows first, with Linux and macOS builds from the same code.

## Not included

Board, orchestrator, todo lists, batch and loop, worktrees, MCP, script and command registries, code intelligence tools, deferred tools, metrics, per-project settings, configurable subagents, a dedicated git tool, and any activity tracking or oversight features.

The agent uses git through `run_command`, like any other program.

## App structure

| Project | Holds |
|---|---|
| `Raccacodey.Agent` | The engine: agent loop, LLM client, tools, permissions, sessions, storage. No UI. |
| `Raccacodey.App` | Blazor components and the PhotinoX window. Produces the executable. |
| `Raccacodey.Agent.Tests` | NUnit unit tests for the engine, without files, processes or waiting. |
| `Raccacodey.Agent.IntegrationTests` | NUnit tests with real files, shells and processes. `dotnet test` only runs them when the project is named. |

.NET 10, with `PhotinoX.Blazor` (the package `HH.Shell` uses) and MudBlazor. A throwaway app showed the two work together on Windows.

**There is no web server.** PhotinoX renders the components in the app's own process, inside the platform's webview: WebView2 on Windows, WebKitGTK 4.1 on Linux, WKWebView on macOS. What that changes from yamca:

- There are no circuits or reconnects. State that yamca scopes per browser tab becomes app-wide or per session.
- Startup and shutdown work can't rely on ASP.NET's `IHostedService`. `Program.cs` starts and stops things itself, including stopping background processes when the window closes.
- Folders are chosen with the native dialog (`ShowOpenFolderAsync`).
- Only one copy runs at a time, because two would share the same data files. A second launch opens a window that only says Raccacodey is already open.

## Sessions and folders

A session is one chat plus its folders. Sessions are saved as they go and listed in a sidebar, grouped by working folder, with the chats that use their scratch folder in a group of their own. Groups are ordered by their newest chat. They can be reopened, continued, renamed and deleted. A session keeps working while another is on screen.

- **Reading** is allowed anywhere the user's account can read. There is no blocklist.
- **Writing** is allowed in the session's folders and its scratch directory.
- **The working folder** is the first folder added before the first message. Relative paths, searches and commands start there. With no folders, it is the scratch directory, so a general request needs no setup. It is part of the system prompt, so it doesn't change once the chat has started.
- **Writing somewhere else** pauses and asks. The user picks one:
  - **Add folder** adds a folder to the session: the file's own or any above it. The repository's root is already selected, or the file's own folder when there is no repository.
  - **Allow once** allows the selected folder in the same way, but only until the turn ends, also after Continue or Try again. It counts for the main model and its [subagents](#subagent), whoever asked. The changes are copied and can be undone like any other.
  - **Don't allow** gives the model an error that says not to try again unless the user asks.
- **Raccacodey's own data folder** can't be written to, even if it is inside one of the session's folders, and nothing is asked. The session's scratch directory is the only exception.
- Symlinks and junctions are resolved before a write is checked, also those inside a link's target. A link that can't be resolved is an error.
- **Folders can be added and removed at any time**, also while a turn runs. Only the working folder is fixed once the chat has started. The next message to the model starts with a note about each change (a folder added from a question of the main model is in the tool's result instead), so the system prompt and the server's prompt cache stay as they were.

## Tools

Thirteen tools, all always visible to the main model. A [subagent](#subagent) has the first eleven, and `subagent_result`.

| Tool | Asks first? |
|---|---|
| `read_file`, `list_directory`, `find_files`, `grep` | No |
| `write_file`, `edit_file`, `delete_file` | Only outside the session's folders, or if "ask before edits" is on |
| `run_command`, `start_process` | Unless [allowed prefixes](#allowed-command-prefixes) cover the command |
| `get_process_output` (with no name, lists all processes) | No |
| `stop_process` | No. It only stops processes Raccacodey started |
| `run_subagent` | No. What the subagent does is checked as usual |
| `stop_subagent` | No. It only stops the subagent of its own session |

`run_command` and `start_process` take a `working_directory`, so the model rarely needs `cd x && ...`.

## Permissions

There is one set of permissions per user, and it applies to every session. The settings are:

1. **Ask before edits**: off by default. The first change in the session's folders then shows its diff and asks. "Allow once" covers every later one until the turn ends, and "Don't allow" gives the model an error. Files in the scratch directory aren't asked about. For a file outside the folders, the question about the folder shows the diff too, so nobody is asked twice.
2. **Commands**: "ask unless allowed" (default) or "allow everything".
3. **Allowed commands**: the saved prefixes, which can be added, edited and removed.
4. **YOLO mode**: off by default. While it is on, every permission question is answered yes without being shown: any command runs, and any file can change, also outside the session's folders, which aren't added to. The other three settings don't count then. Raccacodey's own data folder stays out of bounds, files are still copied for Undo, and a subagent's question about going on is still asked. Turning it on also answers the permission questions that are open, in every session.

They are on the settings page with the [shell](#shell), and a change counts at once, also in a turn that is running. YOLO mode is also a button in the composer, which is orange while it is on.

### Shell

| System | Offered, if installed | Automatic choice |
|---|---|---|
| Windows | PowerShell 7, Windows PowerShell 5.1, Git Bash | The first in that order |
| Linux, macOS | Bash, sh, PowerShell 7 | The first in that order |

- A setting can pick another installed shell. If that one is gone later, the automatic choice is used.
- The Windows Command Prompt (cmd) isn't offered, and neither is the `bash` on the Windows PATH, which is usually WSL's.
- The system prompt names the shell. If it has changed since, the next message to the model starts with a note.

### Allowed command prefixes

The model suggests prefixes as part of the call:

```json
{ "command": "dotnet build src/Game.csproj 2>&1 | Select-String error", "prefixes": ["dotnet build"] }
```

A command is split into parts at `|`, `&&`, `||` and `;`. It runs without asking when **every part** is covered by a saved prefix or is a built-in filter. The example needs only `dotnet build`, because `Select-String` is a built-in filter.

Otherwise the user sees the whole command, with the parts that aren't covered marked and invisible characters shown as codes, and picks one:

- **Run once**
- **Always allow `dotnet build`**, with each prefix editable. They are saved and apply at once to all sessions, current and future.
- **Don't run**, with an optional note that goes back to the model.

Rules:

- **Prefixes match whole words.** `dotnet build` matches `dotnet build -c Release`, but not `dotnet buildx`. On Windows the program name ignores case.
- **Every part counts.** Allowing `dotnet build` doesn't allow `dotnet build; del *`, because nothing covers the second part.
- **A prefix is plain words**, without quotes, variables, wildcards or separators.
- **Suggestions must fit.** "Always allow" is offered only when the suggested prefixes cover every part that isn't already covered.
- **Built-in filters never need allowing.** These only read, filter or print, or change the current directory:
  - PowerShell: `Select-String`, `Select-Object`, `Sort-Object`, `Measure-Object`, `Get-Content`, `Out-String`, `Format-Table`, `Format-List`, `Set-Location`, and their usual aliases
  - Bash: `grep`, `head`, `tail`, `wc`, `cut`, `tr`, `cat`, `cd`
  - Both: `echo`
- **Programs that can write files or run other programs aren't built in**, even when they are mostly used as filters: `sed`, `awk`, `sort`, `tee`, `xargs`, `find`, `ForEach-Object`. The user can allow them like any other prefix.
- **Combining or discarding output is fine** (`2>&1`, `2>/dev/null`, `2>$null`). Redirecting to a file isn't.
- **Anything else can only be run once.** That covers redirecting to a file, substitution (`$(...)`, backticks in Bash), script blocks and parentheses, a background `&`, several lines, and anything the splitter doesn't understand. In PowerShell, it also covers curly quotes anywhere, because they work as quotes there, and a part that starts with a digit, a quote or a variable. It must know the quoting rules of the shell in use, so a `|` inside quotes isn't a split. When unsure, it asks.
- **Very broad prefixes get a warning**, because they allow nearly anything. These are programs that run other programs or code, when the prefix names neither: `python`, `node`, `powershell`, `cmd`, `find` or `sudo`, also with only options after them, as in `python -c`, and `sudo bash`.
- The same prefixes cover `start_process`.

The splitter and matcher decide what runs without asking, so they are plain functions with no UI or IO, and get the most thorough tests in the project.

The folder limit applies to the file tools, not to commands. An allowed command can write wherever the user can, and allowing `dotnet build` also runs whatever the project file says to run. This is intended.

### Long command output

Models mostly chain commands to shorten output, so `run_command` makes that less necessary:

- Output of up to 12,000 characters is returned whole.
- For longer output, the result holds the first 3,000 and the last 9,000, and the full text, up to 20 MB, is saved to a file in the session's scratch directory. The result gives the path, so the model can `grep` or `read_file` it without running the command again.
- The tool description says this, so the model knows it needn't filter.

The user sees the output on the command's card as it arrives. That is the last 200 lines while the command runs.

Yamca keeps only the first 16,000 characters of each stream here, which loses the end, where build and test errors usually are. There are no filter parameters on the tool. They would be one more thing for a small model to learn, and it would still use pipes.

## Scratch directory and file copies

Each session has its own directory in the app data folder:

- `scratch/` is the agent's workspace for temporary files, and holds long command output. It can always write there.
- `backups/` holds file copies. It is separate so the file tools can't overwrite it.

Before a file tool changes or deletes a file, the file is copied to `backups/`. A new file is recorded as "did not exist". This happens in every folder, in a git repository or not, because git can't restore work that was never committed. The scratch directory is the only exception.

- **Whole copies, not diffs.** A copy restores the exact bytes whatever the encoding or file type, and doesn't depend on any other copy being intact. Source files are small, so the space isn't a concern.
- If the copy can't be made, the write doesn't happen.
- Each turn that changed files has an **Undo** action, which puts them back as they were before the turn. Any turn can be undone, not only the newest.
- **Undo asks before it loses other changes.** If a later turn or anything else has changed a file since, Undo names it, and nothing is touched until the user agrees. This includes a file that something else edited between two changes of the same turn.
- If some files can't be put back, the others are, and Undo can be tried again.
- The next message to the model says which files were undone and to read them again. An undo can't be undone.
- Files in the scratch directory aren't copied, so Undo doesn't cover them.
- Changes by a subagent belong to the turn that started it, so Undo covers them. Both can change files in one turn, so the changes are numbered, and Undo goes by their real order.
- Changes made by commands aren't copied, so Undo doesn't cover them.
- Deleting a session deletes its scratch files and copies. [Background processes](#background-processes) that run in its scratch directory are stopped first, and the dialog names them.

## Subagent

**The purpose is to keep the main chat small, not to save time.** The main model can hand out whole units of work, one after the other, and only the results take up its context. This matters most for small local models.

There is one kind. `run_subagent` takes only a `prompt`.

- It uses the same server, model, shell, folders and permissions as its session, and has every tool except `run_subagent` and `stop_subagent`.
- **Its system prompt** is that of a new session, so the user's text or the built-in one, the folders, the shell and `AGENTS.md`. In place of the paragraph about handing out work comes another: it is a subagent, nobody can answer questions, and only what it gives to `subagent_result` is passed on.
- **Its permission questions appear in the parent session**, marked as coming from the subagent. This differs from yamca, where subagents are allowed everything and never ask.
- It finishes by calling `subagent_result`, a tool only it has. If it ends its reply without that, it gets one reminder. If it forgets again, its last message is passed on as an error.
- Subagents run one at a time, which suits a local server.
- **Its transcript opens inside the card** of the tool call, also while it works. The card has a Stop button, which ends only the subagent.
- **It can't go on after a restart**, because only what the card shows is saved, not its messages.
- **Its chat is [summarized](#long-chats) like the main one**, with its task kept word for word. The switch counts for it too, and the card shows the summary.

### The limit

A turn pauses after 100 requests to the model, and so does a subagent. The number is a setting, from 1 to 10,000, and a change counts at once. It is only there to catch a model that goes in circles, not to end real work.

- Each subagent has a count of its own. Its requests don't count for the main model.
- At the limit, the turn offers Continue, and a subagent asks whether to go on. Either can then make as many requests again.
- A subagent also asks after an error of the server, so that a restart of the server doesn't lose its work.

### Interrupting

The main model waits for its subagent, but the user can send a message meanwhile. That pauses the subagent, and the main model answers with all its tools. When it has ended its reply, the subagent goes on by itself.

- **The message belongs to the turn that is running.** Undo and "Allow once" cover everything up to the end of that turn.
- **`run_subagent` returns with the message in its result**, and its card stays open. The result of the subagent follows later as a user message. The templates of some models are known to reject a user message straight after a tool result, which is why the first message isn't sent as one. Another message, after the main model has replied, is.
- **Pausing is immediate.** A reply that the subagent is writing is dropped and asked for again later. A question is taken away, and asked again if it is still needed. A tool that is running goes on to its end.
- **`stop_subagent`** ends the paused subagent, for when the user asks for that. It has no arguments.
- A subagent never outlives the run of its turn. If that is stopped, fails or reaches the limit during a pause, the subagent is stopped.
- Without a subagent that is working, a message can't be sent during a turn.

### What the main model is told

- The result, or that the subagent forgot it, or that the user stopped it. After a Stop by the user, also not to start it again unless the user asks.
- **Which files the subagent changed, and which background processes it left running.** The app adds this, so it doesn't depend on the subagent.
- If the turn ends or the app is closed while there is a subagent, there is no result to say this in. The next message then starts with a note.
- A folder that the user added in a question of the subagent, with a note too.

## Background processes

Carried over from yamca. `start_process` starts something long-lived, such as `dotnet watch`, a dev server or a game window, under a name.

- Processes belong to the app, not to a session. Every session can see, read and stop them.
- **A name belongs to one running command.** Starting the same command in the same directory under it returns the existing process. Another command or directory is an error, because the name can be another project's server. The name is free again once the command has ended, and whatever it left running is stopped when a new one takes it.
- **The first output comes with the start.** `start_process` waits up to 3 seconds, so that a wrong command or a port in use shows up at once.
- **The Processes page** takes the place of the chat, like the settings. A button at the bottom of the sidebar opens it and shows how many are running. It has each process with its state, command and directory, the output of the chosen one, and buttons to stop and restart them. A restart doesn't ask about the command again.
- **The end of the command isn't always the end of the process.** PowerShell doesn't wait for a program with a window, so a game goes on after its command has ended. Such a process is shown as left running, and can still be stopped. A compiler server that a build left behind looks the same.
- **The model is told when a process isn't running any more**, with a note at the start of the next message, unless a tool's result has already said so. Only the sessions whose model started the process, or was given it by `start_process`, get the note, also after a restart of the app. One that a [subagent](#subagent) started counts as started by the main model. A process that the user restarted gets none.
- **Stopping is always a kill**, of the process and everything it started. On Windows, a job object holds all of it.
- All of them are stopped when the app closes, without asking. On Windows this also holds if the app crashes. On Linux and macOS, a crash leaves them running.
- Deleting a session stops those that run in its scratch directory. Others that it started go on.
- The last 100,000 characters of the output are kept in memory for the page, of which the model gets the last 12,000. The output also goes to files, which the model can search (see [Storage](#storage)).

`run_command` is for things that finish. It times out after 60 seconds by default, and 10 minutes at most, so its description sends anything with a window or a watcher to `start_process`.

## Connecting to a server

First run asks for a URL and optional API key, tests them, and lists the server's models to choose from. Changing server or model later is the same form. Nothing in the app names a particular server.

**The context size** is read from the server when it reports one, as yamca does for llama.cpp and vLLM. The server is asked again in every run, without waiting for the answer, and the last answer counts until then. If it reports none, the form shows an optional field "Context size (tokens)" below the model, which is saved with the server, from 1,000 to 10,000,000. The size that the server reports always wins, and saving the form then clears the field. vLLM can have a size for each model, so the form asks again when another model is chosen.

Long chats are [summarized](#long-chats) as they approach the size. This is on by default, unlike yamca.

## Long chats

A chat that is about to fill the model's context is summarized, and the model goes on from the summary. The details are in the [plan](plans/2026-12-11-summarizing.md).

- **Before every request**, not only between turns as in yamca, because one turn can make 100 requests. If the next request would be above 75% of the context, and the messages after the system prompt make up at least 15% of it, the chat is summarized. If it is then still above 90%, the longest tool results of the newest round are shortened, to no less than 2,000 characters, with a note to the model. The card on screen keeps the whole result.
- **When the context turns out to be full**, it is summarized without those conditions, and the request is sent once more. That is when the server refuses a request as too long (with the errors of llama.cpp and vLLM, or the code `context_length_exceeded`), or when a reply is cut off at 95% of a known size. If the request sent again ends in the same way, the turn fails. Without a known size, this is the only way a chat is summarized by itself.
- **What is kept**: only the system prompt, which never changes, so it stays in the server's cache. Every other message is replaced by one user message, as in Claude Code and Codex. In the middle of a turn, the newest tool results are gone too, and the model reads again what it needs.
- **The summary is asked for at the end of the chat**, with the whole history, the same system prompt and tools, and a text after the last message. A local server reuses its cache only for a request that extends one it has seen, so it has nearly all of this in its cache. It asks for at most 500 words, without tools, and not to answer anything from the messages. Yamca sends a transcript with another prompt, which the server has to read from the start.
- **The user message** has the summary, then facts that the app knows itself, so they don't depend on the model: the folders, the shell, the background processes that are running, the last 30 changed files, and for the main model a paused subagent. Then comes the message of the turn, word for word, so that the task can't get lost, unless the turn has ended and can't go on. A later summary replaces this message like any other, and a new message after it is joined to it, so that there are never two user messages in a row.
- **If it fails**, because the reply has a tool call, no text, or the context was full, it is asked for once more in a short form: without tools, with tool results cut to 2,000 characters, and without the oldest rounds until it fits in 60% of the context. A round is a user message, or a reply with the results of its tool calls, and is never split. If the request is already above 90% of the context, the short form is used at once. If that fails too, the turn fails with "The chat couldn't be summarized.", and Try again repeats it. The messages only change once a summary has worked.
- **The model can't look up the replaced messages.** The user still sees all of them, because what is on screen is kept apart from what the model gets. A card where the summary was made has its text, and stays closed.
- **Neither a summary nor a request sent again counts** for the [limit](#the-limit).
- **Subagents** are summarized in the same way, with their task as the message of the turn.

**The switch** "Summarize long chats" is in the settings, in "Long chats". It is asked for before every request. With it off, a full context ends the turn with the server's error, after a sentence that says to use the button or start a new chat.

**The button** beside the context display summarizes now, while the chat isn't running, also with the switch off. It summarizes in the same way as in a turn. The chat counts as running meanwhile, so Stop ends it, and the messages stay as they were. Subagents have no button.

## Images the user sends

An image can be pasted into the message box, or an image file dropped on it, and goes to the model with the message. The details are in the [plan](plans/2026-12-11-pasted-images.md).

- **Paste and drop only**, with no attach button. PNG, JPEG, GIF and WebP are taken, at most 8 per message and 40 MB each. Anything else is refused with a line under the box, also other files on the clipboard. A message can be only images.
- **Sent full size**, as `data:` URIs in the message's content, with no scaling. The estimate of the context counts 1000 characters per image, which is less than most models take, so the server's count after a reply is the true one.
- **Stored beside `chat.json`**, in the chat's `images` folder, written once before the `chat.json` that names them. The file name is the SHA-256 of the bytes, so the same image twice is one file. `chat.json` has only the type and the file name, never base64, because it is written whole after each tool result. A missing file doesn't stop the chat from loading, and its place says "Image missing".
- **Shown in the user's message** as thumbnails, 96 px high, and full size in a dialog when clicked. This differs from [images in replies](#prompt-and-theme), which stay links: these come from the user's own clipboard and can't send anything anywhere. The copy button copies only the text.
- **Not with a message that pauses a [subagent](#interrupting)**, because that reaches the main model as text. The box keeps its images, and says that they go with the next message after the subagent.
- **Models without vision get a warning** when the first image is added: "This model can't take images, as far as the server says." It comes from `modalities.vision` in llama.cpp's `/props`, asked once per server and model. Sending still works, because the server may be wrong, and a server that says nothing gets no warning. A failed turn with images offers "Try again without images", which takes them out of that message and goes on. Their files stay until the chat is deleted.

## Prompt and theme

- The built-in system prompt is as short as yamca's ("You are a coding assistant."), plus the folders and the shell.
- The text at its start can be edited on the settings page. The folders, the shell and `AGENTS.md` are always added after it. Only new sessions and new subagents use a changed text, because the prompt of a started one stays the same.
- After that text comes a fixed paragraph, which tells the model to give the parts of a larger task to subagents and to do small tasks itself. Without it, the model we tried did everything itself. It isn't part of the built-in text, because subagents get that too and can't start others, and because the user's own text replaces it.
- If the working folder has an `AGENTS.md`, it is included when the session starts. Otherwise `AGENT.md` and then `CLAUDE.md` are tried. Only the first that has any text is used, and upper and lower case don't matter.
- The raccoon theme is in the UI only: icon, colors, empty states. Nothing in the prompts or replies.
- **The theme is dark only**, with no light one and no setting. The surfaces are warm charcoal grays, the sidebar darkest, like the mask, and the accent is amber. Warning is orange, to keep the questions apart from the amber. Every text has a contrast of at least 4.5:1 on its background. One class holds the palette, for the main window and the "already open" one.
- **The icon** is a raccoon face with a dark mask and amber eyes, drawn as an SVG. A script makes the `.ico` and `.png` from it, which are checked in.
- **The empty states**: a chat without turns shows the raccoon, faded, with what to do first: choose a folder before the first message, or work in the scratch folder, and what the agent does without asking. While there are no chats, the sidebar says that they appear once they have a message. The message box has the focus when a chat appears, also after the first run's Save.
- Images in replies are shown as links. Loading them would let text in a file trick the model into sending data out through an image address.

## Storage

Everything is plain JSON and ordinary files, in the user's local app data folder (`%LOCALAPPDATA%\Raccacodey` on Windows):

```
settings.json                server with its context size, permissions, allowed prefixes, shell, system prompt, whether to summarize, limit of requests
raccacodey.lock              held while the app runs, so only one copy does
sessions/<id>/session.json   title, folders, shell, dates, background processes the model believes to be running
sessions/<id>/chat.json      messages of the main model, and what the chat showed, with the steps of its subagents and the summaries
sessions/<id>/images/        images the user sent, named by their SHA-256
sessions/<id>/scratch/
sessions/<id>/backups/
processes/<name>-<n>.txt     output of the background processes
webview/                     WebView2's own data (Windows)
```

`session.json` is separate so the sidebar can be filled without reading whole chats.

`chat.json` is written whole after each tool result, also one of a subagent. After a summary, its messages are what the model has: the system prompt and the summary. What the chat showed stays whole, with a `summary` item where it was made, saved in the same write. One that isn't complete is never saved.

Each start of a background process writes to files of its own in `processes/`. A file is full at 10 MB, and only the last two of each start are kept. The folder is emptied when the app starts.

One class decides the root path, because a Microsoft Store package may redirect app data elsewhere. The `RACCACODEY_DATA_DIR` environment variable overrides it for development. The API key is stored as plain text.

## Reusing yamca

Code is copied, not shared, so fixes don't flow between the two.

| Copy and trim | Write new |
|---|---|
| `AgentLoop`, without deferred tools and metrics | Settings and settings pages |
| `OpenAIChatCompletionClient`, `ReasoningTagStripper`, `EndpointHealthService` | Command splitting, prefix matching and approval prompt |
| File and search tools | Writable folder check |
| `ShellResolver`, `BackgroundProcessManager`, and `ProcessRunner` with new output handling | File copies and Undo |
| `SubagentRunner`, without definitions | Session list, storage and chat view model |
| `MarkdownRenderer`, diff and tool call views | `Program.cs` and layout, and summarizing, of which only the idea of `ContextCompactor` was kept |

## Build order

Each step ends with something that runs.

1. **Window and chat** ([plan](plans/2026-12-10-window-and-chat.md)). Connect to a server, saved chats with a sidebar, one working folder, the four read-only tools. Publish for all three platforms, and run on Windows.
2. **Folders and writing** ([plan](plans/2026-12-10-folders-and-writing.md)). Several folders per session, write tools, file copies, Undo.
3. **Commands** ([plan](plans/2026-12-10-commands.md)). `run_command`, long output, prefixes, the approval prompt, "ask before edits", the settings page with the editable system prompt.
4. **Background processes** ([plan](plans/2026-12-10-background-processes.md)). `start_process`, `get_process_output` and `stop_process`, the Processes page, notes to the model, and stopping everything a command started.
5. **Subagent** ([plan](plans/2026-12-11-subagent.md)). `run_subagent` and `stop_subagent`, its work on a card in the chat, messages that interrupt it, and the limit of requests as a setting.
6. **Finish.** Summarizing and the context size field ([plan](plans/2026-12-11-summarizing.md)), and the theme, icon and first-run polish ([plan](plans/2026-12-11-finish.md)).

Installing is done with the files of a GitHub release ([plan](plans/2026-12-11-releases.md)). Pushing a version tag runs a workflow that packs them with Velopack: an installer and a portable zip for Windows, and an AppImage for Linux. An installed copy checks for a newer release when asked in its settings, and updates itself. Uninstalling leaves the data folder. macOS, code signing, winget, Chocolatey and the Microsoft Store are future work.

## Risks

- **Processes that outlive their command, on Linux and macOS.** There is no job object there, so only the process tree is killed, and a process that has lost its parent isn't in it. It goes on after a timeout or Stop, and after the app has closed.
- **Stopping a process can close the browser.** If a background process opens the default browser while it isn't running, the browser is in the job object, and Stop closes it with all its tabs. So does closing the app. This was seen with Chrome. One that was already open isn't affected. The README says so, and nothing is built against it. Servers could be told not to open one.
- **Linux and macOS.** Only Windows can be tested for now. The other two are published and documented as untested, and neither is called supported until it has been run on a real machine. Problems there will be found late.
- **WebView2 missing.** Some Windows machines may not have it. PhotinoX can install it automatically, and the app turns that on. It hasn't been tried, because it needs a machine without WebView2.
