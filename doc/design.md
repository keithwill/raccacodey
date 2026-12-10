# Raccacodey design sketch

Status: draft, 2026-12-10. Steps 1 and 2 of the [build order](#build-order) are built, following the plans linked there. The rest isn't built yet.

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
| `Raccacodey.Agent.Tests` | NUnit tests for the engine. |

.NET 10, with `PhotinoX.Blazor` (the package `HH.Shell` uses) and MudBlazor. A throwaway app showed the two work together on Windows.

**There is no web server.** PhotinoX renders the components in the app's own process, inside the platform's webview: WebView2 on Windows, WebKitGTK 4.1 on Linux, WKWebView on macOS. What that changes from yamca:

- There are no circuits or reconnects. State that yamca scopes per browser tab becomes app-wide or per session.
- Startup and shutdown work can't rely on ASP.NET's `IHostedService`. `Program.cs` starts and stops things itself, including stopping background processes when the window closes.
- Folders are chosen with the native dialog (`ShowOpenFolderAsync`).
- Only one copy runs at a time, because two would share the same data files. A second launch opens a window that only says Raccacodey is already open.

## Sessions and folders

A session is one chat plus its folders. Sessions are saved as they go and listed in a sidebar, whatever folders they use. They can be reopened, continued, renamed and deleted. A session keeps working while another is on screen.

- **Reading** is allowed anywhere the user's account can read. There is no blocklist.
- **Writing** is allowed in the session's folders and its scratch directory.
- **The working folder** is the first folder added before the first message. Relative paths, searches and commands start there. With no folders, it is the scratch directory, so a general request needs no setup. It is part of the system prompt, so it doesn't change once the chat has started.
- **Writing somewhere else** pauses and asks. The user picks one:
  - **Add folder** adds a folder to the session: the file's own or any above it. The repository's root is already selected, or the file's own folder when there is no repository.
  - **Allow once** allows only that change, which is copied and can be undone like any other.
  - **Don't allow** gives the model an error that says not to try again unless the user asks.
- **Raccacodey's own data folder** can't be written to, even if it is inside one of the session's folders, and nothing is asked. The session's scratch directory is the only exception.
- Symlinks and junctions are resolved before a write is checked, also those inside a link's target. A link that can't be resolved is an error.
- **Folders can be added and removed at any time**, also while a turn runs. Only the working folder is fixed once the chat has started. The next message to the model starts with a note about each change (a folder added from the question is in the tool's result instead), so the system prompt and the server's prompt cache stay as they were.

## Tools

Twelve tools, all always visible to the model.

| Tool | Asks first? |
|---|---|
| `read_file`, `list_directory`, `find_files`, `grep` | No |
| `write_file`, `edit_file`, `delete_file` | Only outside the session's folders, or if "ask before edits" is on |
| `run_command`, `start_process` | Unless [allowed prefixes](#allowed-command-prefixes) cover the command |
| `get_process_output` (with no name, lists all processes) | No |
| `stop_process` | No. It only stops processes Raccacodey started |
| `run_subagent` | No. What the subagent does is checked as usual |

`run_command` and `start_process` take a `working_directory`, so the model rarely needs `cd x && ...`.

## Permissions

There is one set of permissions per user, and it applies to every session. The settings are:

1. **Ask before edits**: off by default.
2. **Commands**: "ask unless allowed" (default) or "allow everything".
3. **Allowed commands**: the saved prefixes, which can be added, edited and removed.

### Allowed command prefixes

The model suggests prefixes as part of the call:

```json
{ "command": "dotnet build src/Game.csproj 2>&1 | Select-String error", "prefixes": ["dotnet build"] }
```

A command is split into parts at `|`, `&&`, `||` and `;`. It runs without asking when **every part** is covered by a saved prefix or is a built-in filter. The example needs only `dotnet build`, because `Select-String` is a built-in filter.

Otherwise the user sees the whole command, with the parts that aren't covered marked, and picks one:

- **Run once**
- **Always allow `dotnet build`**, with each prefix editable. They are saved and apply at once to all sessions, current and future.
- **Don't run**, with an optional note that goes back to the model.

Rules:

- **Prefixes match whole words.** `dotnet build` matches `dotnet build -c Release`, but not `dotnet buildx`. On Windows the program name ignores case.
- **Every part counts.** Allowing `dotnet build` doesn't allow `dotnet build; del *`, because nothing covers the second part.
- **Suggestions must fit.** "Always allow" is offered only when the suggested prefixes cover every part that isn't already covered.
- **Built-in filters never need allowing.** These only read, filter or print, or change the current directory:
  - PowerShell: `Select-String`, `Select-Object`, `Sort-Object`, `Measure-Object`, `Get-Content`, `Out-String`, `Format-Table`, `Format-List`, `Set-Location`, and their usual aliases
  - Bash: `grep`, `head`, `tail`, `wc`, `cut`, `tr`, `cat`, `cd`
  - Both: `echo`
- **Programs that can write files or run other programs aren't built in**, even when they are mostly used as filters: `sed`, `awk`, `sort`, `tee`, `xargs`, `find`, `ForEach-Object`. The user can allow them like any other prefix.
- **Combining or discarding output is fine** (`2>&1`, `2>/dev/null`, `2>$null`). Redirecting to a file isn't.
- **Anything else can only be run once.** That covers redirecting to a file, substitution (`$(...)`, backticks in Bash), script blocks and parentheses, a background `&`, several lines, and anything the splitter doesn't understand. It must know the quoting rules of the shell in use, so a `|` inside quotes isn't a split. When unsure, it asks.
- **Very broad prefixes get a warning**, such as a bare `python`, `node`, `powershell` or `cmd`, because they allow nearly anything.
- The same prefixes cover `start_process`.

The splitter and matcher decide what runs without asking, so they are plain functions with no UI or IO, and get the most thorough tests in the project.

The folder limit applies to the file tools, not to commands. An allowed command can write wherever the user can, and allowing `dotnet build` also runs whatever the project file says to run. This is intended.

### Long command output

Models mostly chain commands to shorten output, so `run_command` makes that less necessary:

- Short output is returned whole.
- For long output, the result holds the start and the end, and the full text is saved to a file in the session's scratch directory. The result gives the path, so the model can `grep` or `read_file` it without running the command again.
- The tool description says this, so the model knows it needn't filter.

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
- Writes by a subagent belong to the session that started it.
- Changes made by commands aren't copied, so Undo doesn't cover them.
- Deleting a session deletes its scratch files and copies.

## Subagent

There is one kind. `run_subagent` takes only a `prompt`.

- It uses the same server, model, folders and permissions as its session, and has every tool except `run_subagent`.
- **Its permission questions appear in the parent session**, marked as coming from the subagent. This differs from yamca, where subagents are allowed everything and never ask.
- It finishes by calling `subagent_result`, a tool only it has. Yamca's single reminder for a subagent that forgets is kept.
- Subagents run one at a time, which suits a local server.
- Its transcript can be opened from the tool call in the chat.

## Background processes

Carried over from yamca. `start_process` starts something long-lived, such as `dotnet watch`, a dev server or a game window, under a name.

- Processes belong to the app, not to a session. Every session can see, read and stop them, and starting a name that is already running returns the existing one.
- A Processes panel shows each one with its output and stop and restart buttons.
- All of them are stopped when the app closes. If the app crashes, they may be left running.

`run_command` is for things that finish. It times out after 60 seconds by default, so its description sends anything with a window or a watcher to `start_process`.

## Connecting to a server

First run asks for a URL and optional API key, tests them, and lists the server's models to choose from. Changing server or model later is the same form. Nothing in the app names a particular server.

Context size is read from the server when it reports one, as yamca does for llama.cpp and vLLM. If it doesn't, an optional field sets it. Long chats are summarized automatically as they approach the limit. This is on by default, unlike yamca.

## Prompt and theme

- The built-in system prompt is as short as yamca's ("You are a coding assistant."), plus the working folder and shell. It can be edited.
- If the working folder has an `AGENTS.md`, it is included when the session starts.
- The raccoon theme is in the UI only: icon, colors, empty states. Nothing in the prompts or replies.
- Images in replies are shown as links. Loading them would let text in a file trick the model into sending data out through an image address.

## Storage

Everything is plain JSON and ordinary files, in the user's local app data folder (`%LOCALAPPDATA%\Raccacodey` on Windows):

```
settings.json                server, permissions, allowed prefixes, preferences
raccacodey.lock              held while the app runs, so only one copy does
sessions/<id>/session.json   title, folders, dates
sessions/<id>/chat.json      messages and what the chat showed
sessions/<id>/scratch/
sessions/<id>/backups/
webview/                     WebView2's own data (Windows)
```

`session.json` is separate so the sidebar can be filled without reading whole chats.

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
| `ContextCompactor`, `MarkdownRenderer`, diff and tool call views | `Program.cs` and layout |

## Build order

Each step ends with something that runs.

1. **Window and chat** ([plan](plans/2026-12-10-window-and-chat.md)). Connect to a server, saved chats with a sidebar, one working folder, the four read-only tools. Publish for all three platforms, and run on Windows.
2. **Folders and writing** ([plan](plans/2026-12-10-folders-and-writing.md)). Several folders per session, write tools, file copies, Undo.
3. **Commands.** `run_command`, long output, prefixes, the approval prompt, "ask before edits", the settings page with the editable system prompt.
4. **Background processes.**
5. **Subagent.**
6. **Finish.** Summarizing and the context size field, theme, icon, first-run polish, a zip per platform.

Installing is a self-contained zip at first. winget, Chocolatey or the Microsoft Store can come later.

## Risks

- **Linux and macOS.** Only Windows can be tested for now. The other two are published and documented as untested, and neither is called supported until it has been run on a real machine. Problems there will be found late.
- **WebView2 missing.** Some Windows machines may not have it. PhotinoX can install it automatically, and the app turns that on. It hasn't been tried, because it needs a machine without WebView2.
