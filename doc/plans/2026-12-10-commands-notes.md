# Notes: commands

What each step of the [plan](2026-12-10-commands.md) learned that later steps need.

## Step 1: Delete chats that hold links or read-only files

- **How it works**: `ChatStore.Delete` first goes through the folder, removing links and clearing the read-only attribute, and then calls the recursive delete as before. If a link can't be removed, it throws before any other file is gone. Anything else that has the `ReparsePoint` attribute, such as a mounted drive, isn't entered.
- **A delete that fails still removes what it can**, as before this step. With a file open in the scratch folder, `chat.json` and `session.json` are gone although the chat is back in the list, so it only lasts until the app closes unless it is saved again. A process that a command left behind makes this more likely, because it can hold a file or its working directory open.
- **Hard links share their attributes.** Clearing the read-only attribute also clears it on the other names of the file outside the chat, for example after `git clone` of a local repository. Their content isn't touched.
- **In tests**: `TemporaryFolder` still can't remove junctions or read-only files, so dispose a `FolderLink` first and clear the attribute. `RunGit` in `ChatManagerTests` skips the test if Git isn't installed.

## Step 2: Shells and running commands

- **For steps 5 and 6**: `ShellResolver.Installed` is what the settings page can offer, with the automatic choice first, and `Resolve(kind)` falls back to that one. Compare the `Kind` to see whether it did. It looks for the shells once, when it is created. `CommandRunner.RunAsync` gives a `CommandResult` with flags and no wording, so the tool has to say "Exit code", the timeout, `IsStillWriting` and the hint about a missing quote, which is for `ShellKind.Pwsh`. It throws `Win32Exception` if the shell can't be started. Live output isn't there yet: `CommandOutput.Append` is where every finished line arrives, under a lock and from any thread. A line is only passed on at its end, or after 8,000 characters.
- **The `;` is better, and is used.** With `;if (...)` after the blank line, a command ending in `&&` or `|` is an error that points at the model's own line, and nothing runs. Without it, the command ran first and the error was about `if`. Exit codes, comments, backticks and empty commands work as before. `TerminalText`, which the plan doesn't have, removes the escape sequences and handles `\r`.
- **Decisions**: the path of the saved output is always absolute with forward slashes, because the command may run in another folder than the chat's. Where cutting at a line end would lose more than half of the start or the end, the cut is inside the line. A process left behind is still read from, without keeping anything, because it could fail or hang if nobody did. A line break at the very end of the output is dropped.
- **Windows PowerShell 5.1 has two more quirks, which aren't handled**: a program that writes anything to its error stream gives exit code 1 with `2>&1`, even if it succeeded, and text that isn't ASCII becomes `?` when it is piped into a program.
- **In tests**: a test case with an escape character in its arguments is never run, and nothing says so, so compare the numbers of found and run tests. `CommandRunnerTests` runs in every shell. On Windows the 44 tests for Bash and sh are skipped.
