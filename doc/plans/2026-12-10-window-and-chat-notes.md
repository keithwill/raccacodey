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
