# Step 1: window, server connection and read-only chat

This plan covers step 1 of the build order in [design.md](../design.md). At the end, Raccacodey opens as a Windows desktop app, connects to an OpenAI-compatible server, and holds saved chats in which the agent can read and search files. It can't write files or run commands yet.

Anything the steps learn that later steps need goes in `2026-12-10-window-and-chat-notes.md` beside this file.

## Decisions

Made by the user on 2026-12-10:

- **Chats are saved in this step**, with a sidebar list, reopening, renaming and deleting.
- **A chat can have one working folder**, chosen with the native dialog. Several folders, and writing to them, come in step 2 of the design.
- **Windows is the only platform that gets run.** Linux and macOS are published but not run, and the docs call them untested.

Not in this step: writing, commands, permissions, background processes, the subagent, summarizing long chats, a settings page, editing the system prompt, image attachments, the theme and the icon. Nothing is built ahead for them, apart from the engine's image support, which comes along with the copied client.

## What is known

### PhotinoX and MudBlazor

A throwaway project was built and run on this PC on 2026-12-10, with `PhotinoX.Blazor` 5.5.0, MudBlazor 9.4.0 and SDK 10.0.116. It was inspected through WebView2's debug port.

- **MudBlazor works**: styles, scripts, a dialog, a dropdown and a bound text field. So do the app's own scripts and scoped CSS. There were no console errors.
- MudBlazor's files are served from `_content/MudBlazor/`, both from a build and from a publish.
- `PhotinoX.Blazor` 5.5.0 and 5.6.0 both bring in `Microsoft.Extensions.Validation` 10.0.15, which has a known high severity vulnerability (NU1903). Referencing `Microsoft.AspNetCore.Components.WebView` 10.0.16 directly fixes it.
- A request for a missing asset returns status 200 with `text/plain`, so a wrong URL won't look like a 404.
- `PhotinoApplication.SetWebView2RuntimeAutoInstallEnabled` and `IsWebView2RuntimeAvailable` are static, and can be called before the app is built. Automatic install is off by default.
- `MainWindow.ShowOpenFolderAsync(title, defaultPath, multiSelect)` gives an array of paths. The async version is the one to use with Blazor.
- Self-contained publishes for `win-x64`, `linux-x64` and `osx-arm64` succeed from this PC, at 92 to 98 MB.
- From the package's README: each window has a child service scope, `ConfigureBeforeDispose` runs after the window closes while services still exist, and `UrlLoading` decides what a navigation may load.
- From hh's notes: `SetIconFile` throws when the file is missing, so it isn't called until there is an icon.

**Checking the UI without hands.** Start the app with this environment variable, then inspect and drive the page over the Chrome DevTools protocol on port 9333:

```
WEBVIEW2_ADDITIONAL_BROWSER_ARGUMENTS=--remote-debugging-port=9333
```

### Yamca

Paths are under `C:\Repos\yamca`. Code is copied and trimmed, not referenced.

- `Yamca.Agent/Chat` holds the client, the loop and the session. The loop depends on permissions, approvals, deferred tools and metrics, none of which are wanted here.
- `grep` and `find_files` have no tests in yamca.
- These are problems to fix in the copies:

| Problem in yamca | Where |
|---|---|
| Stopping during a tool call leaves a call with no result in the history, which some servers reject on the next message | `AgentLoop.RunLoopAsync` |
| Stopping during a reply drops the text the user already saw from the history | `AgentLoop.RunLoopAsync` |
| A call with invalid JSON shows no card in the chat | `AgentLoop.HandleToolCallAsync` |
| Searches follow directory links, so a link to a parent folder repeats until the path is too long | `FileSearch.Enumerate` |
| `read_file` can return up to 4 million characters | `ReadFileTool` |
| `grep` refuses a path to a single file | `GrepTool` |
| `find_files` says its paths are relative to the workspace, but they are relative to the folder searched | `FindFilesTool` |
| Links in replies to local files would navigate the window away from the app | `MarkdownRenderer.ToHtml` |
| Remote images in replies load by themselves, so text in a file could trick the model into sending data out through an image URL | `MarkdownRenderer.ToHtml` |

## Design

### Projects

| Project | SDK | Notes |
|---|---|---|
| `Raccacodey.Agent` | `Microsoft.NET.Sdk` | References `Ignore` 0.2.1, `Microsoft.Extensions.FileSystemGlobbing` and `Microsoft.Extensions.Http`. Internals visible to the tests |
| `Raccacodey.App` | `Microsoft.NET.Sdk.Razor` | `OutputType` `WinExe`, `AssemblyName` `Raccacodey`. References `PhotinoX.Blazor` 5.5.0, `Microsoft.AspNetCore.Components.WebView` 10.0.16, `MudBlazor` 9.4.0, `Markdig` 0.42.0 |
| `Raccacodey.Agent.Tests` | `Microsoft.NET.Sdk` | NUnit, with the package versions of `Yamca.Agent.Tests` |

All target `net10.0` with nullable and implicit usings on. Logic goes in `Raccacodey.Agent` so it can be tested. `Raccacodey.App` holds components, the window and wiring.

Folders in `Raccacodey.Agent`:

- `Llm`: the HTTP client, its events, server settings and probing
- `Chat`: the message history, the loop and the system prompt
- `Tools`: the four tools and what they share
- `Sessions`: live chats, saving and the list
- `Storage`: paths, the lock and settings

Services are singletons. There is one window, and chats must keep running whatever is on screen.

### Data folder

- `AppPaths` is the only class that knows where files are. The root is `RACCACODEY_DATA_DIR` if set, otherwise `Raccacodey` under `LocalApplicationData`. Use the variable for development and UI checks, so real chats aren't touched.
- `DataFolderLock` opens `raccacodey.lock` in the root with `FileShare.None` and holds it while the app runs. If that fails, another copy is running. The lock belongs to the data folder, so a development copy and an installed copy can run together.
- Files are written to a temporary file and then moved into place.

```
settings.json
raccacodey.lock
sessions/<id>/session.json    schema version, id, title, custom title, folder, created, updated
sessions/<id>/chat.json       schema version, messages, turns
sessions/<id>/scratch/
webview/
```

`settings.json` holds `server: { url, apiKey, model }`. If it can't be parsed, it is renamed to `settings.invalid.json` and the app starts as on first run.

`chat.json` holds both the messages sent to the model and the turns shown to the user, as in yamca. Neither can be rebuilt from the other.

### Server connection

`ServerProbe.ConnectAsync(url, apiKey)` returns the working URL and the model names, or a message a person can act on. It has a 10 second timeout.

- With no scheme, `http://` is added. A trailing `/chat/completions` is removed.
- If the URL has no path, `<url>/v1` is tried first, then `<url>`. If it has one, `<url>` is tried first, then `<url>/v1`. The first that answers `models` with a JSON `data` array wins, and that URL is saved.
- If the server can't be reached, or answers 401 or 403, the second URL isn't tried.
- Messages: can't reach the server, the server wants a different API key, or it answered but doesn't look like an OpenAI-compatible server. Each includes the detail.

`ServerProbe.GetContextSizeAsync` is yamca's `DetectCapabilitiesAsync`: `/props`, then `max_model_len` from `models`, otherwise unknown.

Settings can be saved even when the test fails, since the server may just be off. The model field accepts typed text as well as a choice from the list, and a blank model is sent as `local-model`, as in yamca.

A chat uses the current server settings each time a message is sent. Nothing about the server is saved in the chat.

### Tools

```csharp
public interface ITool
{
    string Name { get; }
    string Description { get; }
    string ParametersSchema { get; }
    Task<ToolResult> ExecuteAsync(JsonElement arguments, ToolContext context, CancellationToken cancellationToken);
}

public sealed record ToolContext(string WorkingFolder);
```

`read_file`, `list_directory`, `find_files` and `grep` are copied from yamca, without its permission and workspace members. Changes:

- **Paths.** `ToolPaths.Resolve` accepts an absolute path, a path relative to the working folder, or one starting with `~`. Nothing is blocked. `ToolPaths.Display` gives a path relative to the working folder when it is inside it, and an absolute path otherwise. Search results use it, so the model can pass them straight to `read_file`.
- **Descriptions** say "relative to the working folder, or absolute", and mention no tool that doesn't exist.
- **Numbers and booleans** are also accepted as text (`"200"`, `"true"`), since small models often quote them. A value of the wrong type is an error the model can read, not an exception.
- **Output limit.** `read_file` and `grep` stop at 40,000 characters and say how to continue or narrow. Their existing line and match limits stay.
- **`read_file` on a folder** suggests `list_directory`.
- **`grep` accepts a file** as its path.
- **Links.** Searches skip directories whose `LinkTarget` isn't null. They must not skip on the `ReparsePoint` attribute, because OneDrive folders have it too and would be left out.
- **Time limit.** A search stops after 30 seconds and returns what it found, saying it is incomplete.

### Chat engine

- `ChatSession` is copied without compaction, which comes with summarizing. It gains `CloseOpenToolCalls()`, which adds the result "Stopped by the user before this finished." to every tool call that has none.
- `AgentLoop` takes a session, a client, the tools and a tool context. Permissions, approvals, deferred tools, metrics and the diagnostic log are removed. Its limit is 30 round trips per turn, as a constant.
  - `CloseOpenToolCalls` runs at the start of every turn and continuation.
  - If a turn is stopped partway through a reply, the partial text is added to the history. If the server fails partway, it isn't, so the request can be repeated.
  - Every tool call raises a started event before it is checked, so unknown tools and invalid JSON show as failed cards. `ToolDeniedEvent` isn't needed yet.
- `SystemPrompt.Build(workingFolder)` joins these with blank lines:
  1. "You are a coding assistant."
  2. yamca's Markdown hint
  3. `Working folder: <path>`
  4. the folder's `AGENTS.md`, if it has one, cut at 32 KB with a note that it was cut

### Sessions

`LiveChat` is one open chat:

```csharp
Guid Id; string Title; string? Folder; bool HasStarted; bool IsRunning;
IReadOnlyList<ChatTurn> Turns; int ContextTokens; int? MaxContextTokens;
event Action? Changed;

Task SendAsync(string text);
Task ContinueAsync();
void Stop();
void SetFolder(string? path);
void Rename(string? title);
```

- The working folder is `Folder`, or the session's `scratch` directory when there is none. It can be changed until the first message, because it is part of the system prompt.
- The loop runs on the thread pool through `Task.Run`, since a search may never yield and would freeze the window. `Changed` can fire on any thread.
- `Turns` returns a snapshot, as `ChatTurn.Items` does.
- `ContinueAsync` resumes the last turn without a new message. It serves both "Continue" after the round trip limit and "Try again" after an error.
- The title is the custom title, or the first line of the first message cut to 60 characters, or "New chat".
- A chat is saved when a message is sent, after each tool result, and when the turn ends. A failed save is shown in the chat and doesn't stop it.
- Nothing is written to disk before the first message.

`ChatStore` reads and writes session folders. A session that can't be read is left out of the list and left on disk. A turn that was running when the app ended is loaded with the error "Interrupted: the app closed before this finished."

`ChatManager` owns the list and the open chats. Opening a chat loads it once. A running chat carries on when another is shown. Deleting stops the chat, waits for it to finish, prevents further saves, and then removes its folder. `StopAllAsync` stops every chat and waits up to 5 seconds for their last saves.

### Window

`Program.cs`:

1. Turns on automatic WebView2 installation, before anything else from PhotinoX.
2. Takes the data folder lock. If that fails, the root component is `AlreadyRunning`, a page saying Raccacodey is already open.
3. Registers services and configures the window: title `Raccacodey`, 1200 by 800, smallest size 720 by 480, user data folder `webview/`. Developer tools and browser shortcut keys are on in Debug and off in Release, so F5 can't reload the app.
4. Shows unhandled exceptions in a message box, as `HH.Shell/Program.cs` does.
5. Handles `UrlLoading`: the app's own start page loads, `http`, `https` and `mailto` open outside the app, and everything else is cancelled.
6. Calls `ChatManager.StopAllAsync` in `ConfigureBeforeDispose`.

There is no Blazor router. The app is one screen with dialogs.

### Screen

Dark only, as in yamca.

- **Sidebar**: New chat, then the chats, newest first, with a mark on those that are running. Each has a menu with Rename and Delete. Delete asks first.
- **Header**: the chat's title, the folder button, and a button for server settings. The folder button shows "Choose folder" or the folder's name. After the first message it is disabled, and its tooltip says to start a new chat to use another folder.
- **Messages**: yamca's turn view, reasoning card and tool card. Reasoning is open while it streams and closes when it ends.
- **Composer**, at the bottom: Enter sends and Shift+Enter adds a line. A script handles the key so no stray line break is left behind, and ignores Enter while an input method is composing. Stop replaces Send while running.
- **Context badge**: tokens used, and the maximum when the server reports one.
- **First run**: with no server saved, the server form fills the window. Afterwards the same form opens as a dialog.

`MarkdownRenderer` turns images into links, and turns links that aren't `http`, `https` or `mailto` into plain text. Raw HTML stays off.

## Implementation

Each step is one commit. All tests pass at the end of every step, and the build gives no warnings.

- [x] **1. Repository and solution** (0153449)
  - Run `git init` with the branch `main`. Add `.gitignore` (from yamca), the MIT `LICENSE`, `Raccacodey.slnx`, the three projects, and one test that proves tests are found.
  - Add a short `README.md`, and a `CLAUDE.md` with the build, test and run commands, the project table, `RACCACODEY_DATA_DIR`, and how to check the UI through the debug port.
  - Include `doc/design.md` and this plan in the commit.
  - Done when `dotnet build` and `dotnet test` succeed.

- [x] **2. The window** (10939f4)
  - Add `Program.cs` with the window settings, WebView2 installation, the exception message box and `UrlLoading`. Add `wwwroot/index.html`, `app.css`, `_Imports.razor` and a placeholder `AppRoot.razor` with the MudBlazor providers.
  - `index.html` links `_content/MudBlazor/MudBlazor.min.css`, `app.css` and `Raccacodey.styles.css`, and loads `MudBlazor.min.js` and `_framework/blazor.webview.js`.
  - Done when the window opens, a MudBlazor button opens a dialog, closing the window ends the process, and an `https` link opens the browser.

- [x] **3. Data folder and settings** (922bed0)
  - Add `AppPaths`, `DataFolderLock`, the atomic file write, `AppSettings` and `SettingsStore`. Wire the lock and `AlreadyRunning` into `Program.cs`, and move the WebView2 folder to `webview/`.
  - Test: the override variable, a second lock failing and then succeeding after release, settings surviving a save and load, and an invalid settings file being set aside.
  - Done when a second launch shows the already running page.

- [x] **4. LLM client** (301e0c4)
  - Copy `ChatTypes`, `LlmStreamEvent`, `IChatCompletionClient`, `OpenAIChatCompletionClient` and `ReasoningTagStripper`, with their tests and `FakeHttpMessageHandler`. Leave out `IChatRequestPreview` and the timing fields used only for metrics.
  - Add `ServerSettings`, and `ServerClientFactory` from `EndpointClientFactory`.

- [x] **5. Server probing** (ff12bf8)
  - Add `ServerProbe` from `EndpointHealthService`, with the URL rules and messages above.
  - Test each URL rule, a refused connection, a timeout, 401, 404, a page that isn't JSON, an empty model list, and each context size source.

- [x] **6. Read-only tools** (9261e9d)
  - Add `ITool`, `ToolContext`, `ToolResult`, `ToolSet` (a lookup by name that refuses duplicates), `ToolArguments`, `ToolPaths`, `FileProbe`, `FileSearch` and the four tools, with the changes listed under [Tools](#tools).
  - Copy the `read_file` and `list_directory` tests. Write new ones for `find_files`, `grep`, paths, output limits and quoted numbers.
  - Test that a search ends when a folder links to its own parent. Use a junction on Windows, since creating a symbolic link there needs extra rights.

- [x] **7. Agent loop** (3b3f596)
  - Add `ChatSession`, `ChatStreamEvent`, `AgentLoop` and `SystemPrompt`, with `FakeChatCompletionClient` and the yamca tests that still apply.
  - Add tests for stopping during a reply, stopping during a tool call and then sending again, a server failure partway through, cards for unknown tools and invalid JSON, and `AGENTS.md` being present, missing and too long.

- [x] **8. Sessions** (f9b5920)
  - Copy `ChatTurn` and `ChatTurnApplier`. Add the saved forms, `ChatStore`, `LiveChat` and `ChatManager`.
  - Test: a chat surviving a save and load with reasoning and failed tool calls, resuming a loaded chat, the interrupted turn, an unreadable session, titles, two chats running at once, deleting a running chat without its folder coming back, and `StopAllAsync` saving partial replies.

- [x] **9. Server form** (19f8e2a)
  - Add the form with its Connect button, model field and messages, as the first-run screen and as a dialog.
  - Add `tools/fake-server.cs`, a single-file ASP.NET app that answers `/v1/models`, `/props` and `/v1/chat/completions`. It streams scripted replies, chosen by words in the message: plain text, long Markdown, reasoning, a tool call, an error partway, and a slow reply. Later UI checks use it, so they don't depend on a real model.
  - Done when, against the fake server, a URL without `/v1` connects and lists models, a wrong port gives the "can't reach" message, and a restart goes past the first-run screen.

- [x] **10. Chat screen** (f9e9fd1)
  - Add the message list, turn view, reasoning and tool cards, copy button, composer, Stop, Continue, Try again, context badge and `MarkdownRenderer`. Copy the scrolling parts of `chat-scroll.js`.
  - `Yamca.Web.Tests` has no `MarkdownRenderer` tests. Put the renderer in `Raccacodey.Agent`, with the `Markdig` reference, so image and link handling can be tested.
  - Done when every scripted reply of the fake server shows correctly, the window stays responsive during a long one, and scrolling up during a reply isn't undone.

- [x] **11. Sidebar and folder** (162cc9a)
  - Add the chat list, New chat, Rename, Delete and the folder button.
  - Done when a chat reopened after a restart shows the same content and can be continued, a chat left running finishes while another is on screen, and a chosen folder is where `list_directory` with `.` looks.

- [x] **12. Publish and document** (7fcaf61)
  - Publish for `win-x64`, `linux-x64` and `osx-arm64` with `dotnet publish Raccacodey.App -c Release -r <rid> --self-contained -o <folder outside the repository>`.
  - Run the Windows publish from its folder and repeat the checks of steps 9 to 11.
  - Write `README.md`: what it does, requirements, how to publish, and that Linux and macOS are untested.

## Checks for the user

After step 12, with the Windows publish and a real server:

- [ ] Connect with the URL alone, and with an API key if the server uses one.
- [ ] Choose a project folder and ask how something in it works. The answer should come from files it read.
- [ ] Stop a reply partway, then send another message. The model should know what it had said.
- [ ] Turn the server off, send a message, turn it on, and use Try again.
- [ ] Ask it to search a very large folder, such as your user folder. It should finish within about 30 seconds.
- [ ] Use it at your usual display scaling, and judge whether the text is comfortable to read.

## Open risks

- **Installing WebView2 automatically is untested**, because this PC already has it. It needs a Windows machine without it.
- **Linux and macOS have never been run.** PhotinoX uses a different webview on each, so problems there would be found late.
- **Rendering cost.** Yamca renders the streaming message again for every token. If long replies are slow in step 10, limit updates to about 20 a second.
