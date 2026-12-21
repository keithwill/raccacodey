# Raccacodey design

Raccacodey is a desktop AI agent for local models. You open it like any other app, give it the URL of an OpenAI-compatible server, and chat. It can read anything you can read, write in the folders you add, and run the commands you allow. It is mainly for coding and small games, but handles general requests too.

This document says how it works and why. The [README](../README.md) says what a user sees, and the documents below hold the larger parts:

| Document | Holds |
|---|---|
| [Folders, writing and Undo](files-and-undo.md) | Where the model can write, the questions about it, file copies and Undo |
| [Commands](commands.md) | `run_command`, the shells, allowed prefixes and the command splitter, long output |
| [Background processes](background-processes.md) | `start_process` and the others, the Processes page, stopping everything a command started |
| [Subagent](subagent.md) | `run_subagent`, its card, the limit of requests, messages that interrupt it |
| [Long chats](long-chats.md) | The context size, and summarizing a chat that fills it |
| [Reasoning effort](reasoning-effort.md) | The level for a model and for a chat, and what servers report about levels |
| [Theme and icon](theme.md) | The palette, its contrast, the icon and the empty states |
| [PhotinoX](photinox.md) | The window, and what PhotinoX and WebView2 do that surprised us |
| [MudBlazor](mudblazor.md) | What MudBlazor's components do that surprised us |
| [Checking the UI](checking-the-ui.md) | Driving the running app and the fake server |
| [Releases](releases.md) | Versions, the release workflow, Velopack and updating |

## Goals

- Start by double-clicking an app. No terminal, port or browser tab.
- Need only a server URL to get going. The API key is optional.
- Work well with smaller local models: few tools, short prompts, and a subagent to keep context small.
- Never put Raccacodey's own files in the user's folders.
- Run on Windows first, with Linux and macOS builds from the same code.

## Not included

Board, orchestrator, todo lists, batch and loop, worktrees, MCP, script and command registries, code intelligence tools, deferred tools, metrics, per-project settings, configurable subagents, a dedicated git tool, and any activity tracking or oversight features.

The agent uses git through `run_command`, like any other program.

Raccacodey began as a trimmed copy of parts of [yamca](https://github.com/keithwill/yamca). Code was copied, not shared, so fixes don't flow between the two. Where it differs on purpose, the documents say so.

## App structure

| Project | Holds |
|---|---|
| `Raccacodey.Agent` | The engine: agent loop, LLM client, tools, permissions, sessions, storage. No UI. |
| `Raccacodey.App` | Blazor components and the PhotinoX window. Produces the executable. |
| `Raccacodey.Agent.Tests` | NUnit unit tests for the engine, without files, processes or waits of a fixed time. |
| `Raccacodey.Agent.IntegrationTests` | NUnit tests with real files, shells and processes. `dotnet test` only runs them when the project is named. |

.NET 10, with `PhotinoX.Blazor` and MudBlazor.

**There is no web server.** PhotinoX renders the components in the app's own process, inside the platform's webview: WebView2 on Windows, WebKitGTK 4.1 on Linux, WKWebView on macOS. So:

- There are no circuits or reconnects. State is app-wide or per session.
- Startup and shutdown can't rely on ASP.NET's `IHostedService`. `Program.cs` starts and stops things itself, including stopping background processes when the window closes.
- Folders are chosen with the native dialog.
- Only one copy runs at a time, because two would share the same data files. A second launch opens a window that only says Raccacodey is already open.

[PhotinoX](photinox.md) has the details of the window, and [MudBlazor](mudblazor.md) those of the components.

## Sessions and folders

A session is one chat plus its folders. Sessions are saved as they go and listed in a sidebar, grouped by working folder, with the chats that use their scratch folder in a group of their own. Groups are ordered by their newest chat, and a group with a folder has a button for a new chat in that folder. Chats can be reopened, continued, renamed and deleted. A session keeps working while another is on screen.

- **Reading** is allowed anywhere the user's account can read. There is no blocklist.
- **Writing** is allowed in the session's folders and its scratch directory. Anywhere else, the user is asked. [Folders, writing and Undo](files-and-undo.md) has the rules.
- **The working folder** is the first folder added before the first message. Relative paths, searches and commands start there. With no folders, it is the scratch directory, so a general request needs no setup. It is part of the system prompt, so it doesn't change once the chat has started.
- **Folders can be added and removed at any time**, also while a turn runs. Only the working folder is fixed once the chat has started. The next message to the model starts with a note about each change, so the system prompt and the server's prompt cache stay as they were.
- **Recent folders**: the folder menu lists the last 8 folders chosen in the app, newest first, so a chat's folder can be added without the dialog. They are kept in `settings.json`, and the folder dialog opens at the newest one that still exists.

### In the code

`ChatManager` keeps the open sessions, each a `LiveChat` in `Raccacodey.Agent/Sessions`. `LiveChat` is what the UI sees of a chat: it keeps the turns, folders and title, begins and ends each run, and keeps the turn's status. Its parts with state of their own are classes that own it:

- `ChatSubagent` for the subagent (see [Subagent](subagent.md#in-the-code)).
- `ChatQuestions` for the question a tool waits for.
- `ChatProcesses` for the [background processes](background-processes.md) that the model believes to be running.
- `ChatRunSlot` for the one turn, summary or undo that runs at a time, and whether the chat is closed.
- `ChatContextMeter` for how much of the [context](long-chats.md#the-context-size) the chat takes up, and how large it is.
- `ChatMainModel` for the main model's messages. It runs the loop of a turn or a summary on them, as `SubagentRun` does for a subagent.
- `ChatSaver`, which writes the chat through an `IChatStore`.

`ChatTools` has no state: it builds the `ToolContext` for the main model or a subagent, with the callbacks that ask the user, record changes and show output. `TurnRun` is what a run of the chat and the subagents in it share.

- **One lock for the chat and its parts.** `LiveChat.Interrupt` pauses the subagent and takes the open question away in one go, and a question checks the subagent's pause before it is shown, so that a pause and a new question can't cross. `ChatSubagent` and `ChatQuestions` therefore take the chat's lock rather than one of their own, which would need an order between them. So does `ChatRunSlot`, because the chat checks that a run can start and sets it up in one hold of the lock, and the lock guards `ChatProcesses` and `ChatContextMeter` too. `ChatMainModel` needs no lock, because only the run uses it, and the chat reads whether it can summarize only while nothing runs.
- **Saving has the only other lock**, because writes of the same file must not overlap. It is taken before the chat's. `ChatSaver` takes what it saves in one go under the chat's lock, and writes without holding it.
- **The store is an interface** so that chats can run without the disk in the unit tests. `ChatStore` keeps them on the disk, and also makes the scratch folder before each run.

## Tools

Thirteen tools, all always visible to the main model. A [subagent](subagent.md) has the first eleven, and `subagent_result`.

| Tool | Asks first? |
|---|---|
| `read_file`, `list_directory`, `find_files`, `grep` | No |
| `write_file`, `edit_file`, `delete_file` | Only outside the session's folders, or if "ask before edits" is on |
| `run_command`, `start_process` | Unless [allowed prefixes](commands.md#allowed-command-prefixes) cover the command |
| `get_process_output` (with no name, lists all processes) | No |
| `stop_process` | No. It only stops processes Raccacodey started |
| `run_subagent` | No. What the subagent does is checked as usual |
| `stop_subagent` | No. It only stops the subagent of its own session |

Shown paths have forward slashes, also on Windows, because models forget to escape backslashes. Bad arguments, missing files and the like come back to the model as an error result. Any other exception from a tool is a bug, and is also turned into an error result.

Searches use only the `.gitignore` of the folder searched, so searching `src` ignores the one above it. UTF-16 files count as binary. `grep` in a OneDrive folder downloads files that are only online.

## Permissions

There is one set of permissions per user, and it applies to every session. The settings are:

1. **Ask before edits**: off by default. See [Folders, writing and Undo](files-and-undo.md#ask-before-edits).
2. **Commands**: "ask unless allowed" (default) or "allow everything".
3. **Allowed commands**: the saved prefixes, which can be added, edited and removed. See [Commands](commands.md#allowed-command-prefixes).
4. **YOLO mode**: off by default. While it is on, every permission question is answered yes without being shown: any command runs, and any file can change, also outside the session's folders, which aren't added to. The other three settings don't count then. Raccacodey's own data folder stays out of bounds, files are still copied for Undo, and a subagent's question about going on is still asked. Turning it on also answers the permission questions that are open, in every session.

They are on the settings page with the [shell](commands.md#shell), and a change counts at once, also in a turn that is running. YOLO mode is also a button in the composer, which is orange while it is on.

## Connecting to a server

First run asks for a URL and optional API key, tests them, and lists the server's models to choose from. Changing server or model later is the same form. Nothing in the app names a particular server.

- The URL is tried as typed and with `/v1` added. What is saved is the URL that worked, with `http://` added if it was left out, but the field keeps the typed text.
- A server that redirects `http` to `https` isn't handled. `HttpClient` drops the API key when it follows a redirect, so such an address typed without `https://` can fail with the message about the key.
- The context size is read from the server when it reports one, or entered in the form. See [Long chats](long-chats.md#the-context-size).
- The form also has the model's default [reasoning effort](reasoning-effort.md#the-server-form). A chat can have another, from a button in the composer.

## Images the user sends

An image can be pasted into the message box, or an image file dropped on it, and goes to the model with the message.

- **Paste and drop only**, with no attach button. PNG, JPEG, GIF and WebP are taken, at most 8 per message and 40 MB each. Anything else is refused with a line under the box, also other files on the clipboard. A message can be only images.
- **Sent full size**, as `data:` URIs in the message's content, with no scaling. The estimate of the context counts 1000 characters per image, which is less than most models take, so the server's count after a reply is the true one.
- **Stored beside `chat.json`**, in the chat's `images` folder, written once before the `chat.json` that names them. The file name is the SHA-256 of the bytes, so the same image twice is one file. `chat.json` has only the type and the file name, never base64, because it is written whole after each tool result. A missing file doesn't stop the chat from loading, and its place says "Image missing".
- **Thumbnails in the box** use `blob:` URLs. A `data:` URI went back to the page on every render, and made a 15 MB image take three times as long to add. Saved images in a message have `data:` URIs, made once per image and not on every render.
- **Shown in the user's message** as thumbnails, 96 px high, and full size in a dialog when clicked. This differs from images in replies, which stay links: these come from the user's own clipboard and can't send anything anywhere. The copy button copies only the text.
- **Not with a message that pauses a [subagent](subagent.md#interrupting)**, because that reaches the main model as text. The box keeps its images, and says that they go with the next message after the subagent.
- **Models without vision get a warning** when the first image is added. It comes from `modalities.vision` at the top level of llama.cpp's `/props`, asked once per server and model, and anything else counts as "doesn't say", with no warning. Only true and false answers are kept, until the app restarts. Sending still works, because the server may be wrong. A failed turn with images offers "Try again without images", which takes them out of that message and goes on. Their files stay until the chat is deleted.

## Prompt

- The built-in system prompt is short ("You are a coding assistant."), plus the folders and the shell.
- The text at its start can be edited on the settings page. Blank text and the built-in text are saved as no prompt, so that a later version can improve it. The folders, the shell and `AGENTS.md` are always added after it. Only new sessions and new subagents use a changed text, because the prompt of a started one stays the same.
- After that text comes a fixed paragraph, which tells the model to give the parts of a larger task to subagents and to do small tasks itself. Without it, the model we tried did everything itself. It isn't part of the built-in text, because subagents get that too and can't start others, and because the user's own text replaces it.
- If the working folder has an `AGENTS.md`, it is included when the session starts. Otherwise `AGENT.md` and then `CLAUDE.md` are tried. Only the first that has any text is used, and upper and lower case don't matter.
- Images in replies are shown as links. Loading them would let text in a file trick the model into sending data out through an image address. For the same reason, Markdown in replies is rendered without Markdig's advanced extensions, which let a reply set attributes such as `onclick` and embed videos.
- The raccoon theme is in the UI only, never in the prompts or replies. See [Theme and icon](theme.md).

## Storage

Everything is plain JSON and ordinary files, in the user's local app data folder (`%LOCALAPPDATA%\Raccacodey` on Windows):

```
settings.json                server with its context size and reasoning effort, permissions, allowed prefixes, shell,
                             system prompt, whether to summarize, limit of requests, recent folders
raccacodey.lock              held while the app runs, so only one copy does
sessions/<id>/session.json   title, folders, shell, dates, background processes the model believes to be running,
                             reasoning effort with the server and model it is for
sessions/<id>/chat.json      messages of the main model, and what the chat showed, with the steps of its subagents and the summaries
sessions/<id>/images/        images the user sent, named by their SHA-256
sessions/<id>/scratch/
sessions/<id>/backups/
processes/<name>-<n>.txt     output of the background processes
webview/                     WebView2's own data (Windows)
```

- `session.json` is separate so the sidebar can be filled without reading whole chats.
- `chat.json` is written whole after each tool result, also one of a subagent. After a summary, its messages are what the model has: the system prompt and the summary. What the chat showed stays whole, with a `summary` item where it was made, saved in the same write. One that isn't complete is never saved.
- Files are written to `<path>.tmp` and then moved into place, so writes of the same file must not overlap.
- A mistake in `settings.json`, such as a shell name that isn't known, makes the whole file invalid. It is then set aside, and the server is lost with it. A number that doesn't fit an `int` counts as the nearest one, so that it doesn't do this.
- Each start of a background process writes to files of its own in `processes/`. A file is full at 10 MB, and only the last two of each start are kept. The folder is emptied when the app starts.
- One class decides the root path, because a Microsoft Store package may redirect app data elsewhere. The `RACCACODEY_DATA_DIR` environment variable overrides it for development. The API key is stored as plain text.

## Risks

- **Processes that outlive their command, on Linux and macOS.** There is no job object there, so only the process tree is killed, and a process that has lost its parent isn't in it. It goes on after a timeout or Stop, and after the app has closed.
- **Stopping a process can close the browser.** See [Background processes](background-processes.md#stopping).
- **Linux and macOS.** Only Windows can be tested for now. The other two are published and documented as untested, and neither is called supported until it has been run on a real machine. Problems there will be found late.
- **WebView2 missing.** Some Windows machines may not have it. PhotinoX can install it automatically, and the app turns that on. It hasn't been tried, because it needs a machine without WebView2.
