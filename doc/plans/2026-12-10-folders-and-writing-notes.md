# Notes: folders and writing

What each step of the [plan](2026-12-10-folders-and-writing.md) learned that later steps need.

## Step 1: The write check

- **`RealPath.Resolve(path)` returns a `RealPathResult`** with either `Path` or `Error`, which is worded for the model. It also refuses `\\?\`, `\\.\`, `\??\` and names with a `:`, so `WriteRules` never sees those. The path must be absolute, or it throws. A path that can't be looked up, such as one with a `*`, is an error too.
- **`WriteRules.Check(path, scratchFolder, dataFolder, folders)` gives a `WriteAccess`**: `Scratch` (don't copy), `Refused`, `Folder` or `Ask`. All four arguments must be real paths, so resolve the chat's folders, the scratch folder and the data folder as well. A folder counts as inside itself, so the tools must still refuse a path that is a folder.
- **Short names are covered**: `Path.GetFullPath` writes out names such as `RACCAC~1`, so they can't hide the data folder. Drives made with `subst` and network paths to this PC aren't seen through. Adding one that holds the data folder would get around its protection.
- **`Directory.Delete(path, recursive: true)` fails with "Access denied" on a folder that holds a junction**, whether or not its target exists. It removes the junction and keeps the target's files, but leaves the folder. In tests, use `new FolderLink(path, target)` from `Raccacodey.Agent.Tests/Storage`, and dispose it before the `TemporaryFolder`.
