# Folders, writing and Undo

Part of the [design](design.md). The README's [Writing files](../README.md#writing-files) and [Undo](../README.md#undo) say what the user sees.

## Where the model can write

- **Writing** is allowed in the session's folders and its scratch directory.
- **Writing somewhere else** pauses and asks. The user picks one:
  - **Add folder** adds a folder to the session: the file's own or any above it. The repository's root is already selected, or the file's own folder when there is no repository.
  - **Allow once** allows the selected folder in the same way, but only until the turn ends, also after Continue or Try again. It counts for the main model and its [subagents](subagent.md), whoever asked. The changes are copied and can be undone like any other.
  - **Don't allow** gives the model an error that says not to try again unless the user asks.
- **Raccacodey's own data folder** can't be written to, even if it is inside one of the session's folders, and nothing is asked. The session's scratch directory is the only exception.
- **Links are resolved** before a write is checked, also those inside a link's target. A link that can't be resolved is an error. After every answer the path is checked again from the start, so a link that changed meanwhile is asked about again. The folders of "Allow once" are compared as they were when the user allowed them, and aren't resolved again, so one that becomes a link later is asked about.
- **Paths that can't be checked are refused**: `\\?\`, `\\.\`, `\??\`, names with a `:`, and paths that can't be looked up, such as one with a `*`.
- **Short names are written out**, so names such as `RACCAC~1` can't hide the data folder. Drives made with `subst` and network paths to this PC aren't seen through, so adding one that holds the data folder would get around its protection.
- **A removed folder** gets a note that writing there now needs the user's permission, not that it is forbidden, so that the model still tries and the user is asked.
- **Folders are kept as they were typed**, and resolved each time they are checked.

The folder limit applies to the file tools, not to [commands](commands.md), and reading isn't limited at all.

## Ask before edits

With the setting on, the first change in the session's folders shows its diff and asks. "Allow once" covers every later one until the turn ends, and "Don't allow" gives the model an error. Files in the scratch directory aren't asked about. For a file outside the folders, the question about the folder shows the diff too, so nobody is asked twice.

- The diff is of the file as it was when the question was asked. If the file changes meanwhile, "Allow once" still goes ahead with the file as it is then: a write replaces it, and an edit fails if its text is gone.
- An edit shows only the text it replaces, as its card does. A write compares whole files, so over the diff's limits the question only says that the change is too large to show.
- After a [subagent](subagent.md#interrupting) has been paused, the tool checks again whether it has to ask, so nothing is asked that the user allowed meanwhile.

## The write tools

- The tools check everything else before asking, such as whether `old_string` is there and whether `write_file` would change anything, so a question can wait for the user as long as it likes. An unchanged `write_file` is a success with no change recorded.
- `edit_file` looks for both kinds of line endings at once. Looking for CRLF only when the given text isn't found would change text that is in a mixed file both ways in one place without a word. A match that starts or ends inside a CRLF doesn't count, or `"\nfoo"` would leave a stray CR behind.
- `write_file` turns a file that isn't UTF-8 into UTF-8, with the line endings as given.
- Files are opened with `OpenOrCreate` and then cut to length, because `FileMode.Create` fails on hidden files.
- `delete_file` can't delete folders or links.
- On Windows 11, `CON` in a folder is an ordinary file name, and `NUL` still isn't.

## Diffs

The cards of the write tools show a diff. Removed lines come before added ones in each changed block. Line endings are ignored, because a copy keeps CRLF and the model's content usually has LF. A line of more than 20,000 characters makes a diff too large to show. A write that failed, changed nothing or still waits for the user shows its content as plain text.

## File copies

Each session has its own directory in the app data folder:

- `scratch/` is the agent's workspace for temporary files, and holds long command output. It can always write there.
- `backups/` holds file copies. It is separate so the file tools can't overwrite it.

Before a file tool changes or deletes a file, the file is copied to `backups/`. A new file is recorded as "did not exist". This happens in every folder, in a git repository or not, because git can't restore work that was never committed. The scratch directory is the only exception.

- **Whole copies, not diffs.** A copy restores the exact bytes whatever the encoding or file type, and doesn't depend on any other copy being intact. Source files are small, so the space isn't a concern.
- If the copy can't be made, the write doesn't happen. So a file that another program has open for writing can't be changed.
- The chat is saved up to three times for each change: before it, after it, and with the tool's result. If the write fails and the file may not be as it was, the change stays unfinished and the model is told to read the file.
- Changes by a subagent belong to the turn that started it. Both can change files in one turn, so the changes are numbered, and Undo goes by their real order.
- Changes made by commands aren't copied.

## Undo

Each turn that changed files has an **Undo** action, which puts them back as they were before the turn. Any turn can be undone, not only the newest.

- **Undo asks before it loses other changes.** If a later turn or anything else has changed a file since, Undo names it, and nothing is touched until the user agrees. This includes a file that something else edited between two changes of the same turn, such as the user before Try again, or a command. The copies show that.
- If some files can't be put back, the others are, and Undo can be tried again. The model gets a note about the files that were put back, and the turn can still be continued.
- A missing copy, a link, a folder in the file's place and a drive that isn't there are failures. A turn with a missing copy can never be marked as undone.
- The next message to the model says which files were undone and to read them again. An undo can't be undone.
- While the chat runs, Undo is turned off and not hidden, so that the text doesn't move.
- Files in the scratch directory, new folders and what commands changed aren't covered.

## Deleting a session

Deleting a session deletes its scratch files and copies. [Background processes](background-processes.md) that run in its scratch directory are stopped first, and the dialog names them.

- **Links are removed first, without following them**, and read-only attributes are cleared, before the rest is deleted. `Directory.Delete(path, recursive: true)` fails with "Access denied" on a folder that holds a junction, and commands such as `pnpm install` make them. If a link can't be removed, nothing else is deleted. Anything else with the `ReparsePoint` attribute, such as a mounted drive, isn't entered.
- **Hard links share their attributes**, so clearing the read-only attribute also clears it on the other names of the file outside the chat, for example after `git clone` of a local repository. Their content isn't touched.
- **A delete that fails still removes what it can.** With a file open in the scratch folder, `chat.json` and `session.json` can be gone although the chat is back in the list, so it only lasts until the app closes unless it is saved again. A process that a command left behind makes this more likely.

## Opening a folder

The folder menu can open a folder in the file manager. Explorer takes a comma outside quotes for the end of the path and opens the documents folder, so on Windows the path is always put in quotes. A folder that is gone gives an error, because Explorer would open the documents folder for that too.

The menu is the browser's own popover, not a `MudMenu`. See [MudBlazor](mudblazor.md).
