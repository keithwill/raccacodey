# Checking the UI

Part of the [design](design.md). How to drive the running app without hands. [AGENTS.md](../AGENTS.md#checking-the-ui) says how to start it with the debug port open, and with a data folder of its own.

## Driving the page

- **Node needs no packages.** Get `webSocketDebuggerUrl` from `http://127.0.0.1:9333/json`, open it with the built-in `WebSocket`, and send `Runtime.evaluate` with `awaitPromise`, `returnByValue` and `userGesture`. `Page.captureScreenshot` gives pictures.
- **The page answers before Blazor has rendered**, so wait for an element first. After a restart, wait for the list of chats before clicking in it.
- **Wait about 250 ms between typing and clicking**, and before Enter. Otherwise the click reaches a button that Blazor hasn't enabled yet, or a form whose button is still off isn't submitted, and nothing happens.
- **Test browser keys with real key presses.** An F5 posted to the webview's window reloads the page even in Release, but a real one doesn't. A real mouse click over the protocol, followed by `Input.insertText`, shows where the focus is.
- **Copying** only works in a page that has the focus, so use `Emulation.setFocusEmulationEnabled`.
- **A question under an open page is inert**, so its buttons have to be pressed with `click()` from a script.
- **Elements to find**: the questions have the `aria-label` "Question about a folder" and "Question about a command". The folder menu's buttons have ones such as "Open Assets in the file manager" and "Remove Assets from this chat". The `aria-label` of the button for the reasoning effort starts with "Reasoning effort", and its choices are `[role=menuitemradio]`.
- **The next click closes an open menu**, so begin each script with the menus closed.
- **The window can't be made smaller** than about 706 by 443 CSS pixels.
- **A request for a missing asset returns status 200 with `text/plain`**, so check the content type and not only the status.
- A second copy started while one runs shows the "already open" page on the same debug port, as a second page in `/json`, which comes first.

## The app's process

- **Start it with `Start-Process -PassThru`**, or start `Raccacodey.exe` from `bin`, to have its process id.
- **Close it with `CloseMainWindow()`** on its process, so that the exit code can be checked. End it as the Task Manager would with `Stop-Process -Id`. `CloseMainWindow()` returned false once while a background process ran; after stopping that, it closed normally.
- **Look for what it started** in `Win32_Process`: by command line, or the shells that have the app as their parent.

## Native dialogs and Explorer

- **The folder dialog**: find the window of class `#32770` with the app's process id through UI Automation, send `WM_SETTEXT` with the path to the control with id 1152, then post `BM_CLICK` to the one with id 1 (2 cancels). UI Automation's own patterns aren't supported on these controls. Give it a path with backslashes only, or a "not valid" message stays open behind the page, and the app ignores being closed until it is answered.
- Clicks from the debug port still reach the page behind the dialog, unlike real ones.
- **Explorer windows**: `Shell.Application` lists the open ones with their paths, and `Quit()` closes one.
- **Without the folder dialog**, set `folder` in the `session.json` of a saved chat while the app is closed.

## Making things fail

- **Saving the settings**: hold `settings.json` open in PowerShell with `[IO.File]::Open(path, 'Open', 'Read', 'None')`, or make a folder named `settings.json.tmp` in the data folder.
- **A file that Undo can't put back**: hold it open with `[IO.File]::Open(path, 'Open', 'Read', 'Read')`.
- **A shell that is gone**: set `shell` to `pwsh` in `settings.json`, and start the app with a PATH without PowerShell 7.
- **Crafted chats**: copy a chat's folder in the test data folder under a new id, and change its `chat.json` and copies while the app is closed. This shows diffs with folded lines and turns with several files.

## The fake server

`tools/fake-server.cs` lists its words and options in the comment at its top. Things to know when using it:

- The server URL in `settings.json` needs `/v1`.
- **Run several at once** on their own ports, such as one with `--context 16000` and one with `--no-context-size` too. Start the others with `dotnet run --no-build tools/fake-server.cs` after the first has built, because two builds of the same file at once fail.
- **Stop it before editing its file**, because the running copy locks the build. Stopping `dotnet run` by force can leave `fake-server.exe` running.
- **The first word it checks wins**, so look at the order in which it checks them when a message has two. Words in the `[Note: ...]` lines don't count.
- **Its token counts** are the request's JSON divided by 4, base64 included. That is about three times the app's estimate for small tool rounds, and millions of tokens after an image.
- `error` fails every time. To see Try again succeed, stop the server, send, start it again and then try.
- **To see a refused reasoning effort**, choose High, stop the server, start it on the same port with `--efforts low,medium`, and send a message. The chat keeps High, because the model is the same, and the menu shows it as not listed. Choose Low and press Try again. Off is never refused.
- **Some answers about the reasoning effort can't be shown**: a model with no levels to choose, and one that is only on or off. `/props` has no answer for those, so only the unit tests cover them.
- `--save-requests <folder>` writes the messages of each request, to check that a summary request begins with the messages of the request before it.
- For anything it has no word for, such as much output from a background process or a browser, write a small server that turns a message into the tool call you need.
