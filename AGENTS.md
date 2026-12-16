# Raccacodey

Desktop AI agent for local models: Blazor components in a PhotinoX window, with
no web server. The design is in [doc/design.md](doc/design.md), which links the
documents for its larger parts, such as commands, subagents, PhotinoX and MudBlazor.
The [README](README.md) says what users see.

## Documents

- **The README is for users, and `doc/` for how and why.** Describe a feature's behavior
  in the README and its mechanism and reasons in `doc/`, linking each to the other
  rather than repeating it.
- **Keep `doc/` in the present.** When a change makes something in it untrue, fix it in
  the same commit. A part that grows large gets a document of its own, linked from
  `design.md`.
- **A plan in `doc/plans/` is only for work in progress.** When a plan is finished, fold
  what still matters into `doc/`, or into code comments if it is about one place in the
  code, then delete the plan and its notes, and fix the links to them. Git keeps them.
  Don't link a plan from anywhere that outlives it.

## Build, test and run

```sh
dotnet build                           # builds Raccacodey.slnx
dotnet test                            # only the unit tests, in seconds
dotnet run --project Raccacodey.App
```

The build should give no warnings.

## Projects

All target `net10.0` with nullable and implicit usings on.

| Project | Holds |
|---|---|
| `Raccacodey.Agent` | The engine. No UI. Logic goes here so it can be tested. |
| `Raccacodey.App` | Blazor components (MudBlazor), the window and wiring. Builds `Raccacodey.exe`. |
| `Raccacodey.Agent.Tests` | NUnit unit tests for the engine. Run them with every change. |
| `Raccacodey.Agent.IntegrationTests` | NUnit tests with real files, shells and processes. Only run them before a tagged release. |

The engine makes its internals visible to both test projects.

## Tests

A unit test uses no files or folders, processes, console, network or windows, and doesn't
wait for time to pass. Anything that does is an integration test. A fake that waits until
it is cancelled is fine. Working with paths as text is fine too.

There are two levels:

| When | Run | Takes about |
|---|---|---|
| Working on a change | the unit tests only: `dotnet test` | seconds |
| Preparing a tagged release, before the tag is pushed | the integration tests too, without a filter | 5 min |

`dotnet build` builds the integration tests, but `dotnet test` doesn't run them unless
their project is named, so don't name it while working on a change. Before a release:

```sh
dotnet test Raccacodey.Agent.IntegrationTests
```

Some of them open windows on the desktop, so expect them to flash up while it runs.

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
content type and not only the status. [doc/checking-the-ui.md](doc/checking-the-ui.md)
has more on driving the page, native dialogs and the fake server.

`tools/fake-server.cs` stands in for a real server at `http://localhost:8099`, with
scripted replies chosen by words in the message. The comment at its top lists them. It
isn't part of the solution, so `dotnet build` doesn't check it.

```sh
dotnet run tools/fake-server.cs
```

## Releasing

Pushing a tag such as `v0.2.0` runs `.github/workflows/release.yml`, which publishes a
GitHub release, so only push one when asked. The workflow builds, runs the unit tests and
then `tools/release.ps1`, which publishes, packs with Velopack and uploads. Run the script
without `-Upload` to pack locally into `Releases`, which is ignored. Like the fake server,
it isn't part of the build. [doc/releases.md](doc/releases.md) has the details.

```powershell
./tools/release.ps1 -Version 0.1.0
```
