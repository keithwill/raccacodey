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
