# Notes: window, server connection and read-only chat

What each step of the [plan](2026-12-10-window-and-chat.md) learned that later steps need.

## Step 1: Repository and solution

- `Raccacodey.App/Program.cs` is an empty `Main`, because a `WinExe` doesn't build without one. Step 2 replaces it. Until then `dotnet run` exits at once.
- `CLAUDE.md` already describes `RACCACODEY_DATA_DIR` and the debug port. The variable does nothing until step 3, and the port needs the window from step 2.
- The `Microsoft.Extensions.*` packages in `Raccacodey.Agent` are 10.0.0, as in yamca. `dotnet list package --vulnerable --include-transitive` finds nothing in any project.
- `.gitignore` is yamca's without its `.yamca/` entries.
- `SmokeTests.cs` only shows that tests are found. It can go once there are real tests.

## Step 2: The window

- **The fatal error handler is registered before anything else in `Main`**, unlike hh's. PhotinoX's `ShowMessage` throws unless the window is open, so before that (a failed `Build`, or no WebView2) the Windows `MessageBoxW` is used. An exception in a component doesn't reach it: the `blazor-error-ui` bar in `index.html` shows instead, and its Reload link works.
- **Links to a new window skip `UrlLoading`.** From PhotinoX's decompiled code, `target="_blank"` and `window.open` go straight to the system whatever the scheme, so step 10's `MarkdownRenderer` must filter schemes itself and shouldn't add `target`. In `UrlLoading`, only `app://localhost/` itself loads, so other `app://` addresses are cancelled.
- For step 3: `SetUserDataFolder` goes in `ConfigureMainWindow`. Until then WebView2 uses `%LOCALAPPDATA%\Photino`. `AppRoot.razor` and its `.razor.css` are placeholders, but some scoped CSS must remain or `Raccacodey.styles.css` won't exist. A build has no `wwwroot` beside the executable and works without it.
- **Driving the UI**: Node 24 needs no packages. Get `webSocketDebuggerUrl` from `http://127.0.0.1:9333/json`, open it with the built-in `WebSocket`, and send `Runtime.evaluate` with `awaitPromise`, `returnByValue` and `userGesture` (`Page.captureScreenshot` gives pictures). The page answers before Blazor has rendered, so wait for an element first. Close the app with `CloseMainWindow()` on its process, so the exit code can be checked.
- Test browser shortcut keys with real key presses. An F5 posted to the webview's window reloads the page even in Release, but a real one doesn't.

## Step 3: Data folder and settings

- **`ServerSettings` already exists** in `Raccacodey.Agent/Llm`, because `settings.json` needs it: `Url`, and optional `ApiKey` and `Model`, which are null when not set. Step 4 only adds `ServerClientFactory`.
- `SettingsStore` is a singleton that reads once. Use `Current` each time a message is sent, and `Save` to replace it. `Save` throws if writing fails, so step 9's form must show that. It and `AppPaths` are registered only in the copy that holds the lock, and nothing in the app uses the store yet. Register `ChatStore` and `ChatManager` in the same place.
- `AppPaths` has no session paths yet, so step 8 adds them. `AtomicFile.WriteAllText` always uses `<path>.tmp`, so calls for the same file must not overlap.
- **Two copies on one data folder need the same `WEBVIEW2_ADDITIONAL_BROWSER_ARGUMENTS`.** Otherwise the second window stays blank, ignores being closed, and has to be killed. With the same port, both pages are listed at `/json`, and the newer one came first. Copies with different data folders need different ports.
- A data folder that can't be created shows the fatal error box, not the already running page.

## Step 4: LLM client

- Everything is in `Raccacodey.Agent/Llm`, including `ChatMessage` and the other types in `ChatTypes.cs`, so `Llm` doesn't depend on `Chat`. `FakeHttpMessageHandler` is in `Raccacodey.Agent.Tests/Llm`. `LlmUsageUpdate` keeps `CachedTokens`, which isn't a timing field.
- **Fixed in the copy, not listed in the plan**: an `error` sent inside the stream was ignored and now throws `HttpRequestException`, as a failed status does, so step 7 sees both the same way. A `<` shortly before `</think>` hid the tag. `LlmReasoningClose` wasn't sent when a tool call or the end of the reply came straight after `reasoning_content`. A null `cached_tokens` or tool call `index` threw. With inline tags that are never closed, there is still no `LlmReasoningClose`, so step 8 should close reasoning when the turn ends.
- **Left as in yamca**: a tool call without an id is dropped without a message, calls without an `index` are merged into one, and a stream that ends without `[DONE]` or a finish reason counts as complete.
- `ServerClientFactory` isn't registered in `Program.cs`, since nothing uses it yet. The step that first needs it adds `AddHttpClient()` and the factory, beside `SettingsStore`. Its `HttpClient` has no timeout, so step 5 must set its own, and it throws `UriFormatException` if the saved URL isn't valid.
- Left out of yamca's tests: `SerializeRequest_ProducesWireFaithfulJson` (the preview is gone, and the request body tests cover the format), `UsageChunk_LlamaCppTimings_ProvidesThroughput`, and the speed checks in `UsageChunk_EmitsLlmUsageUpdate`. `CreateCompletionClient_ReturnsConfiguredClient` became a test of the model and URL that are sent.

## Step 5: Server probing

- **For step 9's form**: trim the API key, then call `ConnectAsync(url, apiKey, cancellationToken)` with the URL as typed. It returns a `ConnectResult` and only throws when cancelled. If `Success`, save `Url` and offer `Models`, which can be empty. Otherwise show `Error`, which is the whole message including the detail.
- **Save `Url` after a failure too, not the typed text**, which may lack the `http://` that `ServerClientFactory` needs. It is then the first URL tried, so `localhost:8080` gives `http://localhost:8080/v1`. Keep the typed text in the field, because testing the saved URL again wouldn't try the one without `/v1`. `Url` is null only when the address is unusable (blank, or not `http` or `https`), and then there is nothing to save.
- `GetContextSizeAsync(ServerSettings)` returns null when unknown and never fails. Each of its two requests can take 10 seconds, so don't make a chat wait for it. The 10 seconds of `ConnectAsync` cover both URLs.
- `ServerProbe` isn't registered in `Program.cs`. It needs `ServerClientFactory`, which isn't either (see step 4). Two messages aren't in the plan: an unusable address, and an API key with characters that can't be sent. With no key entered, the message says "wants an API key".
- **Not handled**: a server that redirects `http` to `https`. `HttpClient` drops the API key when it follows a redirect, so typing such an address without `https://` can give the API key message. The detail shows the `https` address. Without a key, connecting works but sending a message may not.

## Step 6: Read-only tools

- **For step 7's loop**: send `ToolSet.Definitions` to the model, and call `Get(name)`, which is null for an unknown tool, then `ExecuteAsync(arguments, context, token)`. Parse the JSON first, and use `{}` when the arguments are blank. Bad arguments, missing files and the like come back as a result with `IsError`, whose `Content` goes to the model as it is. Any other exception is a bug, so catch it and make it an error result, as yamca's `ExecuteToolSafelyAsync` does.
- **Stopping throws `OperationCanceledException` from every tool.** Yamca's searches returned "Search cancelled." instead. Let it through, so `CloseOpenToolCalls` adds the result. `list_directory` and `find_files` do all their work before returning a task, so they can throw straight from the call and never yield. `ToolContext.WorkingFolder` must be an absolute path.
- **Decisions**: shown paths have forward slashes, also on Windows, because models forget to escape backslashes. An optional argument that is null counts as missing, and a number out of range is moved into it. `grep` ignores `glob` and `.gitignore` for a file that was named. The 30 seconds are checked between files and lines, so a search can run a second or two over.
- **Fixed in the copies, not listed in the plan**: a file that can't be opened was called binary, files named like a skipped folder (`out`, `dist`) were left out, an invalid glob or one invalid `.gitignore` rule made the search throw, a folder that can't be read gave "(no matches)", and `grep` gave up on a file without saying so when the pattern was too slow.
- **Left as in yamca**: only the `.gitignore` of the folder searched is used, so searching `src` ignores the one above it. UTF-16 files count as binary. `find_files` has no character limit (2,000 results were 177,000 characters). `grep` in a OneDrive folder downloads files that are only online.

## Step 7: Agent loop

- **A turn in `LiveChat`**: keep one `ChatSession` per chat, made with `new ChatSession(SystemPrompt.Build(folder))` at the first message or with `ChatSession.Restore`, and a new `AgentLoop` for each send, so that current server settings are used. Create the scratch folder first. `RunTurnAsync` adds the message to the history before any event is read, and a tool's result is there when its `ToolCallResultEvent` arrives, so save at those points. `Messages` is the live list, so only read it on the thread that reads the events.
- **Stop and failure both throw.** If the token is cancelled it was a stop, whatever the exception; otherwise it failed, with `HttpRequestException`, `IOException` (connection lost partway) or others. The history is then already right, including the partial text after a stop, so just save. In the turn, mark open text and reasoning complete and pending cards failed, for a stop with `ChatSession.StoppedToolResult`. Calls that hadn't started have no card. After a failure, also remove the unfinished reply's text: the model doesn't have it, and Try again writes it anew.
- **Continuation**: `ContinueTurnAsync` is for the round trip limit (`TurnCompletionReason.RoundTripLimitReached`, yamca's `MaxIterationsReached`), a failure and an interrupted turn, each with 30 new round trips. Don't offer it after a stop, because the history can then end with a partial reply. In `ChatTurnApplier`, drop `ToolDeniedEvent`, and match a result to the last pending card with its id, not the first with that id as in yamca, because some servers use ids again.
- **Decisions**: the prompt shows the folder with forward slashes, adds no heading above `AGENTS.md`, and leaves out one that is blank or can't be read. Fixed in the copy, not listed in the plan: arguments that aren't a JSON object stay in the history as `{}`, because a server that parses them would reject every later request. The card still shows the original. **Left as in yamca**: stopping before any text, or sending a new message after a failure, leaves two user messages in a row, which some model templates reject, and a reply cut off by the server's length limit looks finished.
- `FakeChatCompletionClient` (can hang or fail partway) and `StubTool` are in `Raccacodey.Agent.Tests/Chat`. Left out of yamca's tests: permissions, approvals, YOLO, `call_tool`, diagnostics, metrics, compaction, and the workspace and instruction constructors, which `SystemPromptTests` replaces.
