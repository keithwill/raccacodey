# Raccacodey

A desktop AI agent for local models. Open it like any other app, give it the URL
of an OpenAI-compatible server, and chat. It is mainly for coding and small games.

It is at an early stage. For now it can read, search and change your files and run
commands, but it can't start background processes. [doc/design.md](doc/design.md)
describes what is planned.

## What it does

- **Connects to any OpenAI-compatible server.** The first start asks for the URL,
  and an API key if the server needs one, and lists the server's models.
- **Reads and searches files.** The model can read a file, list a folder, find files
  by name and search their text.
- **Writes, edits and deletes files** in the folders you add to a chat, and shows a diff
  of each change. [Writing files](#writing-files) says where it can write.
- **Runs commands**, such as a build or its tests, and asks first unless you have allowed
  them. See [Running commands](#running-commands).
- **Undoes the changes of a turn**, also of an older one. See [Undo](#undo).
- **Works in a folder you choose** for each chat, before its first message. If that
  folder has an `AGENTS.md`, it is given to the model. Other folders can be added and
  removed at any time.
- **Saves chats** and lists them in a sidebar, where they can be reopened, continued,
  renamed and deleted. A chat goes on working while you look at another.
- **Shows what the model does**: its reasoning, each use of a tool with the result,
  and how much of the context is used if the server reports it.

The folders of a chat limit where the model can write with its file tools, not what its
commands can change or what it can read. It can read any file your account can read,
without asking, and what it reads is sent to the server.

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
- **Allow once** does the same, but only until the turn ends.
- **Don't allow** tells the model not to try again unless you ask for it.

With **Ask before edits** turned on in the [settings](#settings), the app also asks before a
change in the chat's folders, and shows it to you. **Allow once** then covers every later
change there until the turn ends. Files in the scratch folder aren't asked about.

A turn is your message and everything the model does about it, also after Continue or Try
again. It ends with your next message.

Links are followed first, so the question shows where the file really is. The model can't
change Raccacodey's own data folder, apart from the chat's scratch folder. It can't delete
folders or links.

## Running commands

**The folders of a chat don't limit commands.** A command can change whatever your account
can change, and [Undo](#undo) doesn't cover it.

A command runs without asking if the prefixes you have saved cover it. The prefix
`dotnet build` covers every command that starts with those words, such as
`dotnet build -c Release`, but not `dotnet buildx`. If a command has several parts, joined
with `|`, `&&`, `||` or `;`, each of them has to be covered. Common filters that only read
and print, such as `Select-String` or `grep`, always are.

Before any other command, the app shows you all of it, with the parts that aren't covered
marked:

- **Always allow** saves the prefixes that the model suggests, for all chats. You can edit
  them first. It is only offered if they cover all the marked parts.
- **Run once** saves nothing.
- **Don't run** tells the model not to try again unless you ask for it. You can add a note.

A prefix allows all that the program can do. `dotnet build` runs whatever the project file
says, and `python` can do nearly anything, so the app warns about prefixes like that one.

Some commands can only be run once, whatever you have saved. These write to a file with `>`,
insert the result of other code with `$(...)`, have parentheses, braces or several lines, or
have something else that the app can't be sure about.

You see the output as it arrives. Of more than 12,000 characters, the model gets only the
start and the end. All of it, up to 20 MB, is saved in the chat's scratch folder, where the
model can search it. A command is stopped after 60 seconds, unless the model asks for more,
up to 10 minutes.

Stop and the time limit end a command and what it started, but not always in Git Bash.
Programs such as `sleep` can go on there until they end by themselves.

**The shell** is PowerShell 7 if it is installed, and otherwise the Windows PowerShell 5.1
that every Windows has. You can choose one of them or Git Bash in the settings. The Command
Prompt and the Bash of WSL aren't offered.

## Undo

A turn that changed files ends with their names and an Undo button. Undo puts the files back
as they were before that turn, and deletes those that the turn created. If a file may have
other changes, made during the turn or after it, Undo names it and asks first, because those
changes would be lost.

Undo doesn't cover:

- anything that a command changed
- files in the scratch folder, which is where a chat without a chosen folder works
- new folders, which stay even if they are empty
- Undo itself, which can't be undone

It works from copies, made before each change and kept until the chat is deleted. A chat that
changes large files many times can take up a lot of space.

## Settings

The gear opens the settings in place of the chat:

- **Server**: the URL, the API key and the model.
- **Permissions**: whether to ask before edits, whether to ask about commands or allow them
  all, the shell, and the list of saved prefixes, which you can add to, edit and remove.
  These are saved at once and count for every chat, also while it works.
- **System prompt**: the text at the start of the instructions for the model. The app always
  adds the folders, the shell and `AGENTS.md` after it. Only new chats use a changed text.

The server and the system prompt have a Save button. Closing the page without it drops what
you typed there.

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
