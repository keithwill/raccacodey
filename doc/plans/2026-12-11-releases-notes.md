# Notes: releases

What each step of the [plan](2026-12-11-releases.md) learned that later steps need.

## Step 1: Version and Velopack's startup

- **Where**: `VelopackApp.Build().Run()` is the first line of `Program.Main`, before the handler for unhandled exceptions, with no hooks. `<Version>0.0.0-dev</Version>` and the `Velopack` 1.2.161 package are in `Raccacodey.App.csproj`, and `.config/dotnet-tools.json` pins `vpk` 1.2.161 with `rollForward: false`. Nothing else was touched.
- **The tool**: `dotnet tool restore` then `dotnet vpk --help` reports "Velopack CLI 1.2.161", with the commands `pack`, `download`, `upload`, `delta`, `login`, `logout`, `publish` and `flow`. It checks for its own updates unless given `--skip-updates`, which the script may want in the workflow.
- **Checks**: the build gives no warnings, the unit tests are 933, and `dotnet run` with a new data folder showed the first-run page over the debug port, with no error, and closed cleanly with `CloseMainWindow()`. Velopack's `Run()` did nothing visible when not installed.

## Step 2: The release script, tried locally

- **Files**: packing 0.1.0 then 0.1.1 into `Releases` made `Raccacodey.App-win-Setup.exe` (51,376,322 bytes), `Raccacodey.App-win-Portable.zip` (43,788,142), `Raccacodey.App.AppImage` (44,926,263), `Raccacodey.App-0.1.1-full.nupkg` (43,825,346), `Raccacodey.App-0.1.1-delta.nupkg` (120,267), `Raccacodey.App-0.1.1-linux-full.nupkg` (44,267,611), `Raccacodey.App-0.1.1-linux-delta.nupkg` (235,574), the two 0.1.0 full packages, `RELEASES`, `RELEASES-linux`, and `releases.{win,linux}.json` and `assets.{win,linux}.json`. The Windows packages have no `-win` in their names, the Linux ones have `-linux`. Each publish and pack takes about 30 s.
- **Surprises**: the `[linux]` directive must be the first argument (`vpk [linux] --skip-updates pack`); after `--skip-updates` it is ignored and vpk packs for Windows and rejects the `.png` icon. `Setup.exe`, the zip and the AppImage are overwritten by each pack, so `Releases` only has 0.1.1's. 0.1.0's own are in `artifacts/releases-0.1.0-only`, packed by the same script on its own, for step 3 to install.
- **Install**: Setup shows only a splash, installs to `%LOCALAPPDATA%\Raccacodey.App` (`current\`, `packages\`, `Update.exe`, a `Raccacodey.exe` stub), and starts the app at once, which inherits Setup's environment, so set `RACCACODEY_DATA_DIR` before running it. It makes a Start menu entry *and a desktop shortcut* named Raccacodey (vpk's default `--shortcuts Desktop,StartMenuRoot`), with the exe's raccoon icon. The uninstall key is `HKCU\...\Uninstall\Raccacodey.App`, with `"...\Update.exe" --uninstall`, which ran from a shell without any prompt and removed the folder, both shortcuts and the key, leaving `%LOCALAPPDATA%\Raccacodey` untouched.
- **Not run**: `-Upload` (download and upload), and the AppImage. `vpk` packed the AppImage on Windows without extra tools.

## Step 3: Checking for updates in the settings

- **An empty folder**: Velopack 1.2.161 treats an empty or missing update folder as having no releases, so it shows "This is the newest version." and no error. The user accepted this. Errors were checked with an unreachable source (`http://127.0.0.1:9/`) and a broken `releases.win.json` instead.
- **The restart's environment**: Velopack's restart passes the old process's environment on to the new version, so `RACCACODEY_DATA_DIR` and `RACCACODEY_UPDATE_SOURCE` carry over.
- **GitHub with no releases**: `GithubSource` may likewise say "newest" rather than give an error before the first release exists. This wasn't tried.
- **The script's output**: piping `release.ps1`'s output through `Select-Object` from Bash raises a harmless `out-lineoutput` error, so redirect it to a file instead.

## Step 4: The workflow and the docs

- **Checked locally only**: `.github/workflows/release.yml` parses as YAML (YamlDotNet), its tag check passed `v0.1.0` and `v0.2.0-beta.1` and failed `v1.2`, `v1.2.3.4`, `vfoo` and `v01.0.0`, and `dotnet build -c Release -warnaserror` then `dotnet test -c Release --no-build` passed with 933 tests. `actionlint` isn't installed, and `gh workflow view` needs a push, so neither ran.
- **Never run on GitHub**: `actions/checkout@v5` and `actions/setup-dotnet@v5` with `10.0.x`, and the version passed through `GITHUB_ENV`. The tag and the token reach the scripts through `env`, not `${{ }}` inside `run`.
- **Risks for the first run**: `vpk download github` before any release exists may fail rather than find nothing, which would stop the script before packing. The second channel's `upload --merge` into the same release is still untried, and so is packing the AppImage on the runner.
- **The docs** say the portable zip hasn't been tried, and that Installed apps uninstalls; step 2 uninstalled with the same `Update.exe --uninstall` from a shell.

## Step 5: The first release

- **Tagged**: `v0.1.0` on b1a3997, after all integration tests passed locally (804 passed, 106 skipped for shells not offered here, 0 failed, 5 m 35 s), `dotnet build` gave no warnings and the 933 unit tests passed.
- **The workflow**: run 48910225791 passed at the first try in 2 m 45 s (the job 2 m 40 s): setting up .NET 28 s, the build 46 s, the tests 9 s, and publishing, packing and uploading 64 s. Nothing had to change.
- **The release** "Raccacodey 0.1.0", published and not a prerelease, has both channels: `Raccacodey.App-win-Setup.exe` (51,380,663 bytes), `Raccacodey.App-win-Portable.zip` (43,792,483), `Raccacodey.App-0.1.0-full.nupkg` (43,829,687), `Raccacodey.App.AppImage` (44,910,233), `Raccacodey.App-0.1.0-linux-full.nupkg` (44,253,018), `releases.win.json` (262), `releases.linux.json` (268) and `RELEASES` (84). `assets.*.json` and `RELEASES-linux` aren't uploaded.
- **Two channels**: `--merge` worked as the script has it. The win upload creates a draft, uploads and publishes it; the linux upload finds the release ("Merge flag is enabled"), adds its files and skips publishing, since it is already published.
- **No release yet**: `vpk download github` with no releases warns "No releases found" and exits 0, so the first run packs without deltas. This was tried locally before the tag was pushed too.
- **Install**: the release's `Setup.exe`, run with `RACCACODEY_DATA_DIR` set to a temp folder and without `RACCACODEY_UPDATE_SOURCE`, installed and started the app. After connecting to the fake server, the settings showed "Version 0.1.0", and "Check for updates" against GitHub said "This is the newest version." `Update.exe --uninstall` then removed the install folder (a few seconds later), the uninstall key and the desktop shortcut.
- **Left alone**: `vpk pack` for Windows warns "No architecture specified with --runtime, defaulting to x86". Packing with `--runtime win-x64` might be worth adding, but the x64 app installed and ran.
