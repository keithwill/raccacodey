# Notes: commands

What each step of the [plan](2026-12-10-commands.md) learned that later steps need.

## Step 1: Delete chats that hold links or read-only files

- **How it works**: `ChatStore.Delete` first goes through the folder, removing links and clearing the read-only attribute, and then calls the recursive delete as before. If a link can't be removed, it throws before any other file is gone. Anything else that has the `ReparsePoint` attribute, such as a mounted drive, isn't entered.
- **A delete that fails still removes what it can**, as before this step. With a file open in the scratch folder, `chat.json` and `session.json` are gone although the chat is back in the list, so it only lasts until the app closes unless it is saved again. A process that a command left behind makes this more likely, because it can hold a file or its working directory open.
- **Hard links share their attributes.** Clearing the read-only attribute also clears it on the other names of the file outside the chat, for example after `git clone` of a local repository. Their content isn't touched.
- **In tests**: `TemporaryFolder` still can't remove junctions or read-only files, so dispose a `FolderLink` first and clear the attribute. `RunGit` in `ChatManagerTests` skips the test if Git isn't installed.
