# PhotinoX

Part of the [design](design.md). How the window is made, and what PhotinoX and WebView2 do that surprised us. Most of it was found on Windows, and Linux and macOS are untested.

The app uses `PhotinoX.Blazor`, the package `HH.Shell` uses. The components render in the app's own process, inside the platform's webview, with no web server.

## Starting and failing

- **Velopack's `VelopackApp.Build().Run()` is the first line of `Program.Main`**, before anything else. See [Releases](releases.md).
- **The fatal error handler is registered next**, before the window exists. PhotinoX's `ShowMessage` throws unless the window is open, so before that (a failed `Build`, or no WebView2) the Windows `MessageBoxW` is used. A data folder that can't be created shows that box too, not the "already open" page.
- An exception in a component doesn't reach that handler: the `blazor-error-ui` bar in `index.html` shows instead, and its Reload link works.
- **`SetUserDataFolder` is called in `ConfigureMainWindow`**, so WebView2 keeps its data in the app's data folder (`webview/`). Without it WebView2 uses `%LOCALAPPDATA%\Photino`.
- **Some scoped CSS must remain**, or `Raccacodey.styles.css` isn't made and the page asks for a file that doesn't exist.
- A build has no `wwwroot` beside the executable, and works without it.

## The window

- **PhotinoX centers the window even when it is taller than the work area**, so 1200 by 800 on a 1920 by 1200 screen at 150% opened with its title bar above the screen. `Program.cs` shrinks it to the work area in `Created`, since the monitor isn't known earlier. On Windows the window's size is in 96 DPI units and the work area in pixels. How the two relate on Linux and macOS is untested.
- **The icon** is set from `raccacodey.ico` or `raccacodey.png` beside the executable, and skipped if the file is missing. See [Theme and icon](theme.md).
- **Folders are chosen with `ShowOpenFolderAsync`**, through the `FolderDialog` service, because PhotinoX doesn't register the window for injection.

## Links

- **Links to a new window skip `UrlLoading`.** `target="_blank"` and `window.open` go straight to the system whatever the scheme, so `MarkdownRenderer` filters schemes itself and never adds `target`.
- In `UrlLoading`, `http`, `https` and `mailto` open outside the app. Only the start page itself loads in the webview, and every other address is cancelled.

## Threads

- **PhotinoX's `InvokeAsync` can make the calling thread wait for the window's thread.** A handler of an engine event, which can come from a chat's thread, calls `InvokeAsync(StateHasChanged)` through `Task.Run`, as `Sidebar`, `PermissionsForm` and `YoloToggle` do. Otherwise a chat could wait for the UI.
- Handlers of engine events must not throw, which would fail the turn, or wait for the UI thread, which is blocked for up to 5 seconds while the app closes. Components unsubscribe in `Dispose`, because chats outlive them.

## Release builds

- **The browser's keys do nothing in Release**: F5, Ctrl+R, F12, Ctrl+F, Ctrl+P and the like. Test that with real key presses: an F5 posted to the webview's window reloads the page even in Release, but a real one doesn't.
- **The page's own right-click menu is turned off in Release**, by `menu.js`, because it offered Refresh, which went back to a new chat and lost unsent text. Text fields, links and selected text keep their menus, which have no Refresh. `SetContextMenuEnabled(false)` would have removed those too, with Copy and Paste.

## WebView2

- **Two copies on one data folder need the same `WEBVIEW2_ADDITIONAL_BROWSER_ARGUMENTS`.** Otherwise the second window, which only says that Raccacodey is already open, stays blank, ignores being closed, and has to be killed. Copies with different data folders that both have the debug port need different ports.
- **The browser's own popover** (`popover="auto"`) is drawn above everything else in the page, also above MudBlazor's messages and dialogs. Only WebView2 has been tried.
- **WebView2 missing**: PhotinoX can install it, and the app turns that on. It hasn't been tried.
- Browsers only allow copying to the clipboard in a page that has the focus. See [Checking the UI](checking-the-ui.md).
