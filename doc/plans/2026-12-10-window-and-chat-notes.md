# Notes: window, server connection and read-only chat

What each step of the [plan](2026-12-10-window-and-chat.md) learned that later steps need.

## Step 1: Repository and solution

- `Raccacodey.App/Program.cs` is an empty `Main`, because a `WinExe` doesn't build without one. Step 2 replaces it. Until then `dotnet run` exits at once.
- `CLAUDE.md` already describes `RACCACODEY_DATA_DIR` and the debug port. The variable does nothing until step 3, and the port needs the window from step 2.
- The `Microsoft.Extensions.*` packages in `Raccacodey.Agent` are 10.0.0, as in yamca. `dotnet list package --vulnerable --include-transitive` finds nothing in any project.
- `.gitignore` is yamca's without its `.yamca/` entries.
- `SmokeTests.cs` only shows that tests are found. It can go once there are real tests.
