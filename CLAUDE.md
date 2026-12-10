# Raccacodey

Desktop AI agent for local models: Blazor components in a PhotinoX window, with
no web server. The design is in [doc/design.md](doc/design.md), and the plans for
building it are in `doc/plans/`.

## Build, test and run

```sh
dotnet build                           # builds Raccacodey.slnx
dotnet test                            # NUnit
dotnet run --project Raccacodey.App
```

The build should give no warnings.

## Projects

All target `net10.0` with nullable and implicit usings on.

| Project | Holds |
|---|---|
| `Raccacodey.Agent` | The engine. No UI. Logic goes here so it can be tested. |
| `Raccacodey.App` | Blazor components (MudBlazor), the window and wiring. Builds `Raccacodey.exe`. |
| `Raccacodey.Agent.Tests` | NUnit tests for the engine, which makes its internals visible to them. |

## Data folder

Settings and chats are kept in `%LOCALAPPDATA%\Raccacodey`. Set
`RACCACODEY_DATA_DIR` to use another folder. Always set it for development and UI
checks, so real chats aren't touched.

## Checking the UI

Start the app with WebView2's debug port open, then inspect and drive the page over
the Chrome DevTools protocol at `http://127.0.0.1:9333` (`/json` lists the pages).
In PowerShell:

```powershell
$env:RACCACODEY_DATA_DIR = "$env:TEMP\raccacodey-dev"
$env:WEBVIEW2_ADDITIONAL_BROWSER_ARGUMENTS = '--remote-debugging-port=9333'
dotnet run --project Raccacodey.App
```

A request for a missing asset returns status 200 with `text/plain`, so check the
content type and not only the status.

`tools/fake-server.cs` stands in for a real server at `http://localhost:8099`, with
scripted replies chosen by words in the message. The comment at its top lists them. It
isn't part of the solution, so `dotnet build` doesn't check it.

```sh
dotnet run tools/fake-server.cs
```
