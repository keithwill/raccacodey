# Step 2: folders and writing

This plan covers step 2 of the build order in [design.md](../design.md). At the end, a chat can have several folders, the agent can write, edit and delete files in them, and each turn that changed files can be undone. It can't run commands yet.

It builds on [step 1](2026-12-10-window-and-chat.md) and its [notes](2026-12-10-window-and-chat-notes.md). Anything the steps here learn that later steps need goes in `2026-12-10-folders-and-writing-notes.md` beside this file.

## Decisions

Made by the user on 2026-12-10:

- **Writing outside the chat's folders asks which folder to add.** The question offers every folder from the file's own up to the drive, with the repository's root already selected, or the file's own folder when there is no repository.
- **The question can also allow that one write** without adding a folder. The design doesn't have this yet.
- **Any turn can be undone, not only the newest.** If a file was changed afterwards, by a later turn or by anything else, Undo names it and asks before replacing it.
- **A tool card shows a diff of its own change.** The end of the turn names the changed files, beside Undo. There is no diff of a whole turn.
- **The folder menu can remove folders added to a chat, and open a folder in the file manager.** The working folder itself still can't change after the first message.
- **"Ask before edits" comes in step 3**, with the settings page it needs. Only the question about a folder is built here.

Not in this step: commands, "ask before edits", the settings page, background processes, the subagent, redoing what was undone, and deleting folders. Nothing is built ahead for them.

## What is known

### Raccacodey

- At 8225a4b the build gives no warnings and all 336 tests pass.
- A chat has one `Folder`, in `SavedSession`, `LiveChat` and `ToolContext.WorkingFolder`. `SetFolder` throws once the chat has started.
- `ChatStore` refuses any file whose `schemaVersion` isn't 1, but ignores properties it doesn't know. New optional properties therefore need no new version, and existing chats open as they are.
- `AgentLoop` raises `ToolCallStartedEvent` before it runs a tool, and `LiveChat` has applied it by then. So while a tool runs, the last item of the turn is its card.
- Two user messages in a row are rejected by some model templates, so anything new the model has to be told goes inside the next message.
- `ChatTurnView` and `ToolCallCard` skip rendering unless something listed in their `ShouldRender` has changed.

### Windows paths and files

Tried on this PC on 2026-12-10 with a throwaway script:

- A junction whose target is gone still has its `LinkTarget`. `Directory.Exists` is true for it and `File.Exists` is false.
- Two junctions that point at each other make `ResolveLinkTarget` throw `IOException`.
- `Path.GetFullPath("NUL")` gives `\\.\NUL`. Paths that start with `\\?\` or `\\.\` come back unchanged.
- Writing to `a.txt:stream` succeeds, creates `a.txt` with 0 bytes, and hides the text in a stream.
- `File.Copy` copies the read-only attribute, and `Directory.Delete` then fails on the folder that holds the copy. Copies made that way would stop a chat from being deleted.
- `File.ReadAllText` followed by `File.WriteAllText` removes a byte order mark, and turns an `é` in a Latin-1 file into U+FFFD.
- Creating a symbolic link to a file needs rights this account doesn't have. Junctions don't, so tests use those, as `FolderLinkTests` does.

### Yamca

Paths are under `C:\Repos\yamca`. `WriteFileTool`, `EditFileTool`, `DeleteFileTool`, `Workspace`, `DiffModelBuilder`, `DiffView.razor` and `FileChangeArgs` are copied and trimmed, with the tests that still apply. Yamca has no file copies and no Undo. These are problems to fix in the copies:

| Problem in yamca | Where |
|---|---|
| A link that can't be resolved is used as it is, so the check passes without knowing where the link goes | `Workspace.ResolveSymlinks` |
| A link's target isn't checked for links of its own, so a target that looks inside the folder may not be | `Workspace.ResolveSymlinks` |
| With a drive such as `C:\` as the folder, nothing counts as inside it | `Workspace.IsWithinRoot` |
| Editing removes a byte order mark, and damages files that aren't UTF-8 | `EditFileTool` |
| In a file with mixed line endings, text from its LF parts isn't found | `EditFileTool` |
| Overwriting a file with CRLF line endings changes them all to LF | `WriteFileTool` |
| Deleting a link deletes the file it points to, and leaves the link | `DeleteFileTool` |
| A file that was overwritten is shown as if it were new | `FileChangeArgs` |
| An edit's diff numbers its lines from 1, wherever they are in the file | `DiffView` |

## Design

### Folders of a chat

`LiveChat` loses `SetFolder` and gains:

```csharp
string? Folder;                       // the working folder, as now. Null means the scratch folder
IReadOnlyList<string> AddedFolders;   // the others, in the order they were added
string ScratchFolder;

void AddFolder(string path);
void RemoveFolder(string path);
```

- Before the first message, the first folder added is the working folder, and it can be removed too. The next one then takes its place.
- After the first message `Folder` is fixed. A chat that started without one keeps working in its scratch folder, and any folder added later goes in `AddedFolders`.
- Adding a folder the chat already has does nothing. Removing the working folder of a started chat throws, as `SetFolder` does now.
- Folders can be added and removed while a turn runs. Every write checks the folders as they are at that moment.
- `session.json` keeps `folder` and gains the optional `addedFolders` and `notes`.

`SystemPrompt.Build` takes the other folders and the scratch folder too. After `Working folder:` come `You can also write in:`, when there are other folders, and `Put temporary files in:`, when the working folder isn't the scratch folder. Only the working folder's `AGENTS.md` is used. The scratch folder is created at the start of every turn.

### Telling the model what changed

The system prompt of a started chat never changes. Adding a folder, removing one and Undo each add a note, and the next message to the model starts with the notes:

```
[Note: The user added the folder C:/Repos/Assets. You can write there too.]
```

- Notes are kept in `session.json` until they are sent, so they survive a restart.
- The chat shows the message without them, and they aren't part of the title.
- "Continue" and "Try again" don't send notes, since they add no message. They wait for the next one.
- A folder added by answering the question needs no note, because the tool's result says it.

### Where writing is allowed

`RealPath.Resolve` follows every link in a path and gives the place it really leads to. Parts that don't exist yet stay as they are. After each link it starts again with the link's target, so links inside a target are followed too. It gives an error, and nothing is written, after 40 links or when a link can't be read.

`WriteRules.Check` is a plain function without IO. It takes the real path and the real paths of the folders, and the first rule that fits decides:

1. **In this chat's scratch folder**: allowed, and not copied.
2. **Anywhere else in Raccacodey's data folder**: refused without asking. Otherwise a chat with a folder such as the user's home could change the settings, or the copies that Undo needs.
3. **In one of the chat's folders**: allowed.
4. **Anywhere else**: ask.

Paths are compared without case on Windows and macOS. On Windows, paths that start with `\\?\` or `\\.\`, and names with a `:`, are refused. Files are always opened by their real path, the one that was checked.

### Asking

```csharp
public sealed class WriteQuestion
{
    string ToolName; string Path;
    IReadOnlyList<string> Folders;    // from the file's own folder up to the drive
    string SuggestedFolder;

    void AddFolder(string folder); void AllowOnce(); void Refuse();
}
```

- `LiveChat.Question` is the open question, or null. A chat has at most one, because its tools run one at a time.
- The suggested folder is the nearest one with a `.git` folder or file in it, or else the file's own folder.
- `Path` and `Folders` are real paths, so a link can't hide where a file goes.
- "Allow once" covers only that tool call. The change is copied, and can be undone, like any other.
- After a refusal the model gets an error that says the user didn't allow it, and not to try again unless they ask.
- Stop, deleting the chat and closing the app all end the question, as they end any tool call.
- Tools check what they can before asking, so nobody is asked about an edit of a file that doesn't exist.

### Changing files

```csharp
public sealed record ToolContext(string WorkingFolder, IFileChanger Files);

public interface IFileChanger
{
    // Checks the path, and asks if needed. Has either a target or an error for the model.
    Task<FileTargetResult> OpenAsync(string path, CancellationToken cancellationToken);
}
```

A `FileTarget` has the real path, `WriteAsync(bytes)` and `DeleteAsync()`. It holds one lock for the whole app until it is disposed, so two chats can't change a file at the same moment. The lock is taken after the question is answered, never while waiting for the user.

Each change goes in this order:

1. Copy the file to `backups/` in the session's folder. If that fails, nothing is changed and the model gets the error. The copy is made through streams, not `File.Copy`, so it is never read-only.
2. Put a `FileChange` on the tool's card and save the chat, so the copy can be found even if the app ends now.
3. Write or delete the file. From here on, Stop doesn't interrupt it.
4. Add the hash of what was written to the `FileChange`.

```csharp
public sealed record FileChange(string Path, string? Copy, string? After, bool IsFinished);
```

`Copy` is the name of the copy, or null if there was no file. `After` is the SHA-256 of the new content, or null if the file was deleted. `SavedToolCall` gains it as the optional `change`. If writing fails and the file is as it was, the `FileChange` is removed again.

Files are written in place, not moved over the old one, so their permissions and hard links stay. A crash partway can damage the file, but the copy is complete by then.

Every change makes its own copy, also when one turn changes a file several times. The cards need them for their diffs.

### Tools

All three get their path from `ToolArguments.TryResolvePath` and their target from `context.Files`. Results show paths with `ToolPaths.Display`.

- **`write_file`** (`path`, `content`) creates or replaces a file, and creates missing folders.
  - When it replaces a UTF-8 file, it keeps the byte order mark. If all the file's line endings were CRLF, it writes CRLF.
  - If the content is what the file already has, it says so and changes nothing.
  - A path that is a folder is an error.
- **`edit_file`** (`path`, `old_string`, `new_string`, `replace_all`) replaces exact text.
  - It looks for `old_string` as it was given, and then with CRLF line endings. `new_string` gets the line endings that most of the file has.
  - It keeps a byte order mark. A file that is binary or isn't valid UTF-8 is an error and stays untouched.
  - When the text isn't found, the error says to read the file again, and that line numbers aren't part of the text.
- **`delete_file`** (`path`) deletes one file. A folder or a link is an error.

### Undo

`ChatTurn` gains `ChangedFiles` and `IsUndone`, and `SavedTurn` the optional `isUndone`. Undo is offered for every turn that has ended, changed files and isn't undone, while the chat isn't running.

```csharp
Task<UndoResult> UndoAsync(ChatTurn turn, IReadOnlyCollection<string> replace);
```

For each file of the turn, the state before is the copy of its first change, and the state after is the hash of its last:

| The file now | What happens |
|---|---|
| Is as it was before the turn | Nothing |
| Is as the turn left it | It is put back, or deleted if the turn created it |
| Is anything else, or the last change didn't finish | It must be in `replace` |

- If a file would need to be in `replace` and isn't, nothing is touched, and the result lists those files. The app then asks, and calls again with them.
- If some files can't be put back, such as one another program has open, the rest are, and the result lists the failures. The turn isn't marked as undone, and trying again skips what is already right.
- Before a file is put back, its path is resolved again. If it now leads somewhere else, that counts as a failure.
- Undo doesn't check the chat's folders, so it also works for a folder that was removed, and for a write that was allowed once.
- It counts as the chat's run while it works, so sending, deleting the chat and closing the app wait for it.
- An undone turn can't be continued, and can't be undone again. The model gets a note that names the files and says to read them again.
- Folders that `write_file` created stay, even if they are now empty.

As the design says, files in the scratch folder aren't copied. A chat without a folder works there, so its turns have no Undo.

### Screen

- **Folder menu**: the header's folder button opens a menu, and stays enabled after the first message.
  - It shows "Choose folder", or the working folder's name with the number of others, such as "Game +2".
  - The menu lists the working folder, the added folders, the scratch folder and "Add folder". Each has a button that opens it in the file manager, and each that can be removed has a button for that.
  - Opening runs `explorer.exe` on Windows, `xdg-open` on Linux and `open` on macOS, with the folder as a separate argument. The scratch folder can only be opened once it exists.
- **Question**: shown above the composer, so it is visible wherever the messages are scrolled to. It has the tool, the full path, the list of folders, and the buttons "Add folder", "Allow once" and "Don't allow". It doesn't take the focus, so Enter typed for a message can't answer it.
- **Waiting**: the turn says "Waiting for you" in place of "Using tools", and the sidebar marks the chat differently from one that is only running, because the question may be in a chat that isn't on screen.
- **Tool cards**: titles "Write", "Edit" and "Delete", with the path. Opened, a Write or Edit card shows a diff and the result instead of the raw arguments. Invalid arguments are still shown as they came.
  - An edit's diff compares `old_string` with `new_string`, without line numbers.
  - A write's diff compares the copy with `content`, with line numbers. A new file, and one in the scratch folder, shows only added lines. If the old file wasn't text, it says so.
  - The diff has one column. Yamca's side-by-side view is left out, because the chat is too narrow for it. Folding unchanged lines and the size limits stay.
- **End of a turn**: "Changed 3 files" with their names, and Undo. After Undo it says "Undone".
- **Undo dialog**: lists the files that were changed since, and says those changes will be lost. Cancel has the focus, as in `DeleteDialog`.
- **Deleting a chat**: if its scratch folder has files, the question says that they are deleted too.

## Implementation

Each step is one commit. All tests pass at the end of every step, and the build gives no warnings.

- [x] **1. The write check** (bd0f8da)
  - Add `RealPath` and `WriteRules` in a new folder `Raccacodey.Agent/Files`.
  - Move the junction helper of `FolderLinkTests` to a class that other tests can use.
  - Copy the `Workspace.Resolve` tests that apply. Add tests for a link inside a link's target, a link whose target is gone, links in a circle, a folder that is itself a link, a drive as a folder, a sibling with the same start (`work` and `work2`), case, `NUL`, `\\?\`, a name with `:`, the data folder inside a chat's folder, and another chat's scratch folder.

- [x] **2. Several folders in the engine** (d2ecab2)
  - Replace `SetFolder` with `AddFolder`, `RemoveFolder`, `AddedFolders` and `ScratchFolder`. Add the notes, the new properties of `session.json` and the new lines of `SystemPrompt`. Change `ChatView` only as far as needed to build.
  - Test: which folder is the working folder before and after the first message, a chat that started without one, a session file from step 1, notes being sent once and surviving a restart, and the title and the shown message not having them.

- [x] **3. The folder menu** (749a51c)
  - Add the menu with adding, removing and opening, in a component of its own. Extend `FolderDialog.cs`, or add a service beside it, for opening a folder.
  - Done when, in the running app, folders can be added and removed before and after the first message, survive a restart, and open in File Explorer, including one with spaces and a comma in its name.

- [x] **4. Copies and changes** (6f58bab)
  - Add `AppPaths.BackupsFolder`, `IFileChanger`, `FileTarget` and `FileChange`, with the saved form. `LiveChat` provides the `IFileChanger` and puts the change on the card. Until step 6, a path that would need asking is an error.
  - Test: an exact copy of a binary file, a file that didn't exist, a copy that can't be made leaving the file alone, a write that fails, a read-only file, two changes of one file in a turn, no copy in the scratch folder, two chats changing one file at once, a chat loaded after the app ended between the copy and the write, and deleting a chat that has copies.

- [x] **5. Write tools** (2a5de70)
  - Add `write_file`, `edit_file` and `delete_file`, register them in `Program.cs`, and add their card titles. Copy yamca's tests, apart from the ones about its sandbox.
  - Test: a byte order mark, CRLF, mixed line endings, a Latin-1 file, writing the same content, `delete_file` on a junction, and Stop during a write.
  - Add words to `tools/fake-server.cs`: `write` (writes `notes.txt` with new content each time), `edit` (changes a line of it), `delete` (deletes it) and `outside` (writes to `raccacodey-fake` in the temporary folder). List them in its top comment.
  - Done when each word gives the expected file and card in a chosen folder, and `outside` gives a failed card.

- [x] **6. Asking about a folder** (485b0f7)
  - Add `WriteQuestion`, `LiveChat.Question`, the question above the composer, "Waiting for you" and the mark in the sidebar.
  - Test: each answer, the suggested folder with a `.git` folder, a `.git` file and neither, "Allow once" not covering the next call, a folder removed while a turn runs, and Stop, deleting the chat and `StopAllAsync` while a question is open.
  - Done when `outside` can be answered in all three ways in the running app, also after switching to another chat and back.

- [x] **7. Diffs in the cards** (d59eb0f)
  - Copy `DiffModelBuilder` to `Raccacodey.Agent/Chat` with its tests and the `DiffPlex` 1.9.0 package, and `DiffView.razor` to the app, without the side-by-side view. Check that `dotnet list package --vulnerable --include-transitive` still finds nothing.
  - Add a method to `LiveChat` that reads the copy of a change as text. Show the diff in `ToolCallCard`.
  - Done when `write` twice, `edit`, and a write in the scratch folder each show the right diff, also after a restart.

- [x] **8. Undo in the engine** (bd4cc18)
  - Add `ChangedFiles`, `IsUndone`, `UndoAsync` and the note.
  - Test: every row of the table under [Undo](#undo), a file created and then edited, a deleted file whose folder is gone too, undoing the newest turn and then the one before, undoing only the older of two turns on one file, a file that is open elsewhere and then trying again, a missing copy, a change that didn't finish, a path that now leads through a link, a running chat, a failed turn that can't be continued afterwards, and an undone turn after a restart.

- [x] **9. Undo on screen** (e36095d)
  - Add the end of a turn with the changed files and Undo, the dialog, and a message for files that couldn't be put back. Add the sentence about scratch files to `DeleteDialog`.
  - Done when, in the running app, `write` then Undo removes the file, `write` twice then undoing the first asks, a file changed in another editor asks, and Cancel changes nothing.

- [x] **10. Publish and document** (d13277c)
  - Publish for `win-x64`, `linux-x64` and `osx-arm64` as in step 1. Run the Windows publish and repeat the checks of steps 3, 5, 6, 7 and 9.
  - Update `README.md`: what the agent can write and where, the question, Undo and what it doesn't cover, and that deleting a chat deletes its scratch files.
  - Update `design.md`: the status, a link to this plan in the build order, "Allow once", removing folders, how Undo treats later changes, and "ask before edits" in step 3 of the build order.

## Checks for the user

After step 10, with the Windows publish and a real server:

- [x] Choose a project folder and ask for a small change. Read the diff in the card, and build the project.
- [x] Undo that change. `git status` in the project should show nothing from it.
- [x] After Undo, ask for another change of the same file. The model should read the file again, not assume its old change is there.
- [x] Ask it to write in a second project. Check that the suggested folder is the one you would choose, then remove it from the menu and ask again.
- [x] Start a chat without a folder, ask for a small HTML game, and open it from the scratch folder.
- [x] Judge whether your usual model uses `edit_file` well, or often gets "not found".

## Open risks

- **Linux and macOS.** Following links and comparing paths is tested on Windows only. Both differ there: `..` after a link can lead elsewhere, and either system can have a disk where case matters or doesn't.
- **A link changed between the check and the write** would be followed. The agent has no tool that can make links, so this needs another program. Step 3 adds commands, which aren't held to the folders anyway.
- **Space.** Every change keeps a whole copy until its chat is deleted. That is small for source files, but a chat that rewrites large data files can use a lot.
