# Notes: releases

What each step of the [plan](2026-12-11-releases.md) learned that later steps need.

## Step 1: Version and Velopack's startup

- **Where**: `VelopackApp.Build().Run()` is the first line of `Program.Main`, before the handler for unhandled exceptions, with no hooks. `<Version>0.0.0-dev</Version>` and the `Velopack` 1.2.161 package are in `Raccacodey.App.csproj`, and `.config/dotnet-tools.json` pins `vpk` 1.2.161 with `rollForward: false`. Nothing else was touched.
- **The tool**: `dotnet tool restore` then `dotnet vpk --help` reports "Velopack CLI 1.2.161", with the commands `pack`, `download`, `upload`, `delta`, `login`, `logout`, `publish` and `flow`. It checks for its own updates unless given `--skip-updates`, which the script may want in the workflow.
- **Checks**: the build gives no warnings, the unit tests are 933, and `dotnet run` with a new data folder showed the first-run page over the debug port, with no error, and closed cleanly with `CloseMainWindow()`. Velopack's `Run()` did nothing visible when not installed.
