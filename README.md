# Raccacodey

A desktop AI agent for local models. Open it like any other app, give it the URL
of an OpenAI-compatible server, and chat. It is mainly for coding and small games.

It is at an early stage. For now it can read, search and change your files, but it
can't run commands. [doc/design.md](doc/design.md) describes what is planned.

## What it does

- **Connects to any OpenAI-compatible server.** The first start asks for the URL,
  and an API key if the server needs one, and lists the server's models.
- **Reads and searches files.** The model can read a file, list a folder, find files
  by name and search their text.
- **Writes, edits and deletes files** in the folders you add to a chat, and shows a diff
  of each change. [Writing files](#writing-files) says where it can write.
- **Undoes the changes of a turn**, also of an older one. See [Undo](#undo).
- **Works in a folder you choose** for each chat, before its first message. If that
  folder has an `AGENTS.md`, it is given to the model. Other folders can be added and
  removed at any time.
- **Saves chats** and lists them in a sidebar, where they can be reopened, continued,
  renamed and deleted. A chat goes on working while you look at another.
- **Shows what the model does**: its reasoning, each use of a tool with the result,
  and how much of the context is used if the server reports it.

The folders of a chat limit where the model can write, not what it can read. It can read
any file your account can read, without asking, and what it reads is sent to the server.

Long chats aren't shortened, so one that fills the model's context has to be
continued in a new chat.

## Writing files

The model can change files without asking in the folders of the chat, and in the chat's
own scratch folder, which is for temporary files. The folder button at the top right lists
them all, and can add, remove and open them. The first folder is the working folder, which
can't change after the first message. A chat without one works in its scratch folder.

Before it changes a file anywhere else, the app asks you:

- **Add folder** lets the chat write in that folder from then on. You can pick any folder
  from the file's own up to the drive. The root of the file's repository is already
  selected, or the file's own folder if there is no repository.
- **Allow once** allows only that change.
- **Don't allow** tells the model not to try again unless you ask for it.

Links are followed first, so the question shows where the file really is. The model can't
change Raccacodey's own data folder, apart from the chat's scratch folder. It can't delete
folders or links.

## Undo

A turn that changed files ends with their names and an Undo button. Undo puts the files back
as they were before that turn, and deletes those that the turn created. If a file may have
other changes, made during the turn or after it, Undo names it and asks first, because those
changes would be lost.

Undo doesn't cover:

- files in the scratch folder, which is where a chat without a chosen folder works
- new folders, which stay even if they are empty
- Undo itself, which can't be undone

It works from copies, made before each change and kept until the chat is deleted. A chat that
changes large files many times can take up a lot of space.

## Requirements

- Windows on x64. It has been run on Windows 11.
- Microsoft Edge WebView2, which most Windows machines already have. If it is missing,
  the app is set up to install it, but that hasn't been tested.
- An OpenAI-compatible server, such as llama.cpp's, with a model that can use tools.

**Linux and macOS are untested.** The app can be published for both, but has never been
run on either. Linux needs WebKitGTK 4.1.

## Build and publish

Needs the [.NET 10 SDK](https://dotnet.microsoft.com/download).

```sh
dotnet build
dotnet test
dotnet run --project Raccacodey.App
```

To make a copy that runs without .NET installed, publish it to a folder outside the
repository:

```sh
dotnet publish Raccacodey.App -c Release -r win-x64 --self-contained -o ../Raccacodey-publish/win-x64
```

Then start `Raccacodey.exe` in that folder. It needs the other files there, about
100 MB in all. For the untested platforms, use `linux-x64` or `osx-arm64` in place of
`win-x64`.

## Your data

Settings and chats are plain files in `%LOCALAPPDATA%\Raccacodey`. The API key is
stored there as plain text. Set the environment variable `RACCACODEY_DATA_DIR` to use
another folder.

Each chat's scratch folder and the copies for Undo are there too. **Deleting a chat deletes
them**, so move anything you want to keep out of the scratch folder first. Files in the
chat's other folders stay as they are.

Only one copy can use a data folder at a time. A second one says that Raccacodey is
already open.

## License

MIT. See [LICENSE](LICENSE).
