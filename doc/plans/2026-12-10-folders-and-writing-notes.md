# Notes: folders and writing

What each step of the [plan](2026-12-10-folders-and-writing.md) learned that later steps need.

## Step 1: The write check

- **`RealPath.Resolve(path)` returns a `RealPathResult`** with either `Path` or `Error`, which is worded for the model. It also refuses `\\?\`, `\\.\`, `\??\` and names with a `:`, so `WriteRules` never sees those. The path must be absolute, or it throws. A path that can't be looked up, such as one with a `*`, is an error too.
- **`WriteRules.Check(path, scratchFolder, dataFolder, folders)` gives a `WriteAccess`**: `Scratch` (don't copy), `Refused`, `Folder` or `Ask`. All four arguments must be real paths, so resolve the chat's folders, the scratch folder and the data folder as well. A folder counts as inside itself, so the tools must still refuse a path that is a folder.
- **Short names are covered**: `Path.GetFullPath` writes out names such as `RACCAC~1`, so they can't hide the data folder. Drives made with `subst` and network paths to this PC aren't seen through. Adding one that holds the data folder would get around its protection.
- **`Directory.Delete(path, recursive: true)` fails with "Access denied" on a folder that holds a junction**, whether or not its target exists. It removes the junction and keeps the target's files, but leaves the folder. In tests, use `new FolderLink(path, target)` from `Raccacodey.Agent.Tests/Storage`, and dispose it before the `TemporaryFolder`.

## Step 2: Several folders in the engine

- **`AddFolder` and `RemoveFolder` save and raise `Changed` themselves**, and wait for a save that is being written, as `Rename` does. `RemoveFolder` only throws for the working folder of a started chat, so the menu shouldn't offer that. Until step 3, `ChatView` replaces the working folder by removing it and adding the new one, which would put the new one last if there were others.
- **Folders are kept as they were typed, not as real paths**, so resolve them for `WriteRules`. They are compared with `WriteRules.PathComparison`, which is now internal. Adding the chat's own scratch folder does nothing. A folder inside another of the chat's folders is added like any other.
- **Notes**: call the private `AddNote(text)` while holding `_gate`, then save. It does nothing before the first message, and `TakeNotes` adds the `[Note: ...]`. Several notes get a line each, with a blank line before the message. `AddFolder` always adds a note, so step 6 needs a way to add a folder without one. The note for a removed folder says that writing there now needs the user's permission, and not that it is forbidden, so that the model still tries and the user is asked.
- **When notes are taken**: when the message is sent, together with the folders for the system prompt. A folder added after that, also during the first turn, goes in the next message. Sent notes leave `session.json` only once `chat.json` has been written, so a crash between the two files can send them twice but never loses them.
- The scratch folder is now created for every chat, after the first save of a turn. Tests are in `ChatFoldersTests.cs`.

## Step 3: The folder menu

- **Files**: `FolderMenu.razor` is the button and its menu, and `FileManager.Open(folder)` opens a folder and returns an error or null. `FolderMenu` is rendered with `ChatView`, so it doesn't subscribe to the chat.
- **The menu is an HTML popover, not a `MudMenu`**, where Tab closes the menu and so can't reach the buttons in a row. A popover is drawn above everything else in the page, also above MudBlazor's messages and dialogs, so errors are shown inside the menu. Only WebView2 has been tried.
- **Explorer takes a comma outside quotes for the end of the path** and opens the documents folder. `ArgumentList` only adds quotes when there is a space, so on Windows the path is always put in quotes. A folder that is gone gives an error, because Explorer would open the documents folder for that too.
- **Decision**: a chat that started without a folder says "Choose folder", and "Scratch folder +1" once one has been added. The menu marks the scratch folder as its working folder.
- **Repeating the checks**: the buttons in the menu have an `aria-label` such as "Open Assets in the file manager" or "Remove Assets from this chat". The way to drive the folder dialog from step 11 of the previous plan still works. `Shell.Application` lists the open Explorer windows with their paths, and `Quit()` closes one.

## Step 4: Copies and changes

- **For a tool**: `var opened = await context.Files.OpenAsync(path, token)` with an absolute path. If it isn't `Success`, return `Error`. Otherwise `using var target = opened.Target`, read the old content from `target.Path`, and call `WriteAsync(bytes)` or `DeleteAsync()`, which return an error for the model or null. Missing folders are created. One call can make one change, and another one throws. Links are followed, so `delete_file` must look for a link in the path itself before opening it. A folder is already an error, and so is deleting a file that isn't there.
- **`FileChanger` is in `Files` and knows nothing of `LiveChat`**, which makes one for each run and puts the changes on the card in `RecordChange`. `FileChangerTests` shows how to make one for the tests of the tools. The other tool tests pass a `NoFileChanger`, which throws. The lock is `ChatDependencies.FileGate`. Step 6 asks in `FileChanger.OpenAsync`, at `WriteAccess.Ask`, before it waits for the lock.
- **`ToolCallItem.Change`** has the real path with the system's own separators, and `After` in lowercase hex. The copy is `AppPaths.BackupsFolder(id)` plus `Copy`, which `LiveChat` gets from `ChatStore.GetBackupsFolder`. `chat.json` writes nulls inside a `change`, unlike everywhere else, because `ChatStore` refuses a file that lacks a parameter without a default. `ToolCallCard` doesn't show the change yet, so step 7 must add it to `ShouldRender`.
- **Decisions**: Stop still ends the copying, but nothing after the change is recorded. If the write fails and the file isn't as it was, or that can't be told, the change stays unfinished and the model is told to read the file. If the chat can't be saved before the write, the write goes ahead and `SaveError` says so, as with any other save. A file that another program has open for writing can't be copied, and so can't be changed.
- The chat is saved up to three times for each change: before it, after it, and with the tool's result. `FileMode.Create` fails on hidden files, so files are opened with `OpenOrCreate` and then cut to length.

## Step 5: Write tools

- **For step 6**: the tools check everything else before `OpenAsync`, also whether `old_string` is there and whether `write_file` would change anything, and read the file again afterwards. So `OpenAsync` can wait for the user as long as it likes. An unchanged `write_file` is a success without a `FileChange`.
- **For step 7**: `TextContent.TryDecode(bytes)` in `Tools` gives the text of a copy without its byte order mark, or null if it isn't UTF-8 text. It keeps CRLF, and `content` usually has LF, so a diff has to ignore line endings. A call that failed or changed nothing has no `Change` either, like one in the scratch folder, so that alone doesn't mean a new file.
- **Decisions**: `edit_file` looks for both kinds of line endings at once, not for CRLF only when the given text isn't found. Otherwise text that is in a mixed file both ways would be changed in one place without a word. A match that starts or ends inside a CRLF doesn't count, or `"\nfoo"` would leave a stray CR behind. `write_file` turns a file that isn't UTF-8 into UTF-8 with the line endings as given.
- **Fake server**: `edit` only works after `write`, and fails with "File not found" or "not found" otherwise. `outside` is checked before `error`. Words in the `[Note: ...]` lines don't count, because the note for an added folder has "write" in it.
- Tests of tools that change files derive from `WriteToolTests`, which has a real `FileChanger`. On Windows 11 `CON` in a folder is an ordinary file name, and `NUL` still isn't.

## Step 6: Asking about a folder

- **How it works**: `FileChanger.OpenAsync` asks through a delegate. `LiveChat.AskAsync` sets `Question` and `TurnActivity.WaitingForUser`, and adds the folder. After every answer the path is checked from the start, so a link that changed meanwhile is asked about again. `ChatListItem` has `IsWaiting`, and `IsRunning` stays true.
- **Telling the model about the folder**: `IFileChanger.TakeNote()`, which the plan doesn't have. `AgentLoop` puts the note after the tool's result, whatever that is, so the result on the card ends with "The user added the folder ...". If the turn is stopped before there is a result, the note goes in the next message.
- **Decisions**: the folders are radio buttons, in `WriteQuestionView.razor`. A folder selected there but not yet added is forgotten when switching chats. Adding the folder from the folder menu instead doesn't close the question, and any of its answers still works.
- **In tests**: the delegate of `WriteToolTests` always refuses and fills `Asked`. In a chat's tests, answer `_chat.Question`, or the chat waits until it is stopped. `ChatQuestionTests` shows both.
- **Repeating the checks**: the question is the element with the `aria-label` "Question about a folder". The fake server looks for `write` before `outside`, so "write outside" writes in the working folder.

## Step 7: Diffs in the cards

- **Files**: `DiffModelBuilder` and `FileChangeArgs` are in `Raccacodey.Agent/Chat`, and `DiffView.razor` takes two texts. `LiveChat.ReadOldTextAsync(change)` gives the text of a copy: empty if there was no file, null if it wasn't text, and it throws if the copy can't be read. `LiveChat.IsInScratchFolder(path)` takes a path as the model wrote it. `ChatTurnView` and `ToolCallCard` now get the `LiveChat` as a parameter, which step 9 can use for Undo.
- **Decisions**: a write without a `Change` shows its content as plain text under "Content", because it failed, changed nothing or still waits for the user. Only one that succeeded in the scratch folder shows added lines, even if it replaced a file there. An edit that failed still shows the diff it would have made. Delete cards still show their arguments.
- **Changed in the copy, not listed in the plan**: removed lines come before added ones in each changed block, where yamca alternates them. The limits are checked before comparing, and a line of more than 20,000 characters is too large as well. The line break at the end of a file doesn't count as one more line when both texts have it.
- **Repeating the checks**: the fake server's files are too short for folded lines. Those were checked by copying a chat's folder in the test data folder under a new id, and changing its `chat.json` and copies while the app was closed. The app only has a dark theme.

## Step 8: Undo in the engine

- **For step 9**: offer Undo when `turn.CanUndo` and the chat isn't running, and call `UndoAsync(turn, [])`. If `UndoResult.ChangedSince` has files, nothing was touched: ask, then call again with that list. `Failures` has a path and an error for the user, and the other files were put back. When everything is empty and `IsUndone` is false, it wasn't tried. `ChangedFiles` and the result have absolute real paths. `ChatTurnView` must add `IsUndone`, and whether Undo is offered, to its `ShouldRender`. The chat is `IsRunning` meanwhile, so the composer shows Stop, which only works until files are touched.
- **Decision, stricter than the plan's table**: a file that is as the turn left it is still in `ChangedSince` if something else changed it between two changes of that turn, such as the user before "Try again". The copies show that. So the dialog's "changed since" should also fit a change during the turn.
- **Other decisions**: after a partial undo the model gets a note about the files that were put back, and the turn can still be continued. Once the rest works, a second note names all files. A missing copy, a link, a folder in the file's place and a drive that isn't there are failures even for files in `replace`. A turn with a missing copy can therefore never be marked as undone.
- **Files**: `FileRestorer` and `UndoResult` in `Files`, and `ChatUndoTests`. The check made just before a file is touched has no test, because nothing can be run between the two checks. It was tried once with a temporary test that changed a file while a 400 MB one was being put back.

## Step 9: Undo on screen

- **Files**: `ChangedFilesView.razor` is the end of a turn, with Undo and the list of files that couldn't be put back, and `UndoDialog.razor` is the question. Not in the plan: `LiveChat.GetShownPath(path)` gives paths as the tools show them, and `ChatManager.HasScratchFiles(id)` is for `DeleteDialog`. It doesn't count empty folders or what links lead to.
- **Decisions**: while the chat runs, Undo is turned off and not hidden, so that the text doesn't move. An undone turn still names its files. The dialog says that files "may have other changes, made during this turn or after it", because the engine also asks about edits during the turn and about changes that didn't finish. The list of failures is only kept by the view, so it is gone after switching chats or trying again. The turn then still offers Undo.
- **Repeating the checks**: the fake server changes one file in each turn. A turn with three files, and one with an edit between two changes, were checked with a crafted `chat.json`, as in step 7. For a file that can't be put back, hold it open in PowerShell with `[IO.File]::Open(path, 'Open', 'Read', 'Read')`.
- **When driving the folder dialog**, give it a path with backslashes only. Otherwise a "not valid" message stays open behind the page, and the app ignores being closed until it is answered.

## Step 10: Publish and document

- **The published app passes the checks of steps 3, 5, 6, 7 and 9**, driven over the debug port, with a file changed and held open by PowerShell in place of another editor. `win-x64` is 96 MB, `linux-x64` 98 MB and `osx-arm64` 103 MB.
- **For step 3 of the build order, asking**: `LiveChat.AskAsync`, `LiveChat.Question`, `TurnActivity.WaitingForUser` and the sidebar's mark exist, but `WriteQuestion` is only about a folder. Commands and "ask before edits" need other questions. `FileChanger.OpenAsync` is where every write is checked, and it asks before it takes the lock. It doesn't know the new text, only the path.
- **For step 3, commands**: they aren't held to the chat's folders, and their changes aren't copied. A file that a command changes between two edits of one turn makes Undo ask, because the copies show it. The README should then say that Undo doesn't cover commands. Long output can go in `LiveChat.ScratchFolder`, which exists during every turn and is deleted with the chat.
- **For step 3, the fake server**: it needs new words for commands. Look at the order in which it checks them, because a message with two words gets the reply of the first one checked.
- **For step 3, deleting a chat**: commands can create junctions in the scratch folder, for example with `pnpm install`, and `Directory.Delete` then fails (see step 1). Remove links without following them before deleting the rest, and test it with a chat whose scratch folder holds a junction.
