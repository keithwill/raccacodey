# Releases

Part of the [design](design.md). The README's [Install](../README.md#install) says what the user sees.

Installing is done with the files of a GitHub release, packed with [Velopack](https://velopack.io): an installer and a portable zip for Windows, and an AppImage for Linux. An installed copy checks for a newer release when asked in its settings, and updates itself. Uninstalling leaves the data folder. macOS, code signing, winget, Chocolatey and the Microsoft Store are future work.

## Versions

A version is a tag of `v` and a [SemVer 2](https://semver.org) version, such as `v0.1.0`. A suffix, as in `v0.2.0-beta.1`, makes a prerelease, which installed copies don't see. Any other tag that starts with `v` makes the release fail before anything is built.

A build that isn't a release has the version `0.0.0-dev`, from `Raccacodey.App.csproj`, and can't update itself.

## Making a release

1. Run all the integration tests: `dotnet test Raccacodey.Agent.IntegrationTests`.
2. Push the tag:

   ```sh
   git tag v0.2.0
   git push origin v0.2.0
   ```

The workflow in `.github/workflows/release.yml` then builds, runs the unit tests and runs `tools/release.ps1 -Upload`. That publishes for Windows and Linux, packs both, and uploads them to the GitHub release `Raccacodey 0.2.0`. It also makes a delta from the previous release, so updates are small. The tag and the token reach the scripts through `env`, not `${{ }}` inside `run`.

## Trying a release locally

Run the script in PowerShell 7 from the repository's root:

```powershell
./tools/release.ps1 -Version 0.1.0
```

It gets Velopack's `vpk` with `dotnet tool restore`, and leaves the installer, the zip, the AppImage and the packages in `Releases`, which git ignores. Each run replaces the installer, the zip and the AppImage. Each publish and pack takes about 30 seconds.

- **The installer starts the app with its own environment**, so set `RACCACODEY_DATA_DIR` before running it, to leave your chats alone.
- **To try an update**, pack a newer version too, and set `RACCACODEY_UPDATE_SOURCE` to the `Releases` folder before starting the installed app. It then looks for updates there instead of on GitHub. Velopack's restart passes the old process's environment on to the new version, so both variables carry over.
- Piping the script's output through `Select-Object` from Bash raises a harmless `out-lineoutput` error, so redirect it to a file instead.

## Velopack

- **`VelopackApp.Build().Run()` is the first line of `Program.Main`**, with no hooks. It does nothing visible when the app isn't installed.
- **`vpk` is pinned** in `.config/dotnet-tools.json`, with `rollForward: false`, to the same version as the `Velopack` package. Keep the two the same.
- **The `[linux]` directive must be the first argument**, as in `vpk [linux] --skip-updates pack`. After `--skip-updates` it is ignored, and vpk packs for Windows and rejects the `.png` icon.
- **Two channels go into one release.** The Windows upload creates a draft, uploads and publishes it. The Linux upload uses `--merge`, finds the release, adds its files and skips publishing.
- **Before the first release**, `vpk download github` warns "No releases found" and exits 0, so the first run packs without deltas.
- **An empty or missing update folder** counts as having no releases, so the settings say "This is the newest version." and give no error.
- `vpk pack` for Windows warns "No architecture specified with --runtime, defaulting to x86". The x64 app installs and runs anyway.
- `vpk` packs the AppImage on Windows without extra tools.

## Installing and uninstalling

- **Setup** shows only a splash, installs to `%LOCALAPPDATA%\Raccacodey.App` (`current\`, `packages\`, `Update.exe` and a `Raccacodey.exe` stub), and starts the app at once. It makes a Start menu entry and a desktop shortcut, with the exe's icon.
- **Uninstalling** runs `Update.exe --uninstall`, from the key `HKCU\...\Uninstall\Raccacodey.App`. It removes the install folder, both shortcuts and the key, and leaves `%LOCALAPPDATA%\Raccacodey`.
- The portable zip and the AppImage haven't been tried.
