# Raccacodey

A desktop AI agent for local models. Open it like any other app, give it the URL
of an OpenAI-compatible server, and chat. It is mainly for coding and small games.

It is at an early stage. For now it can read, search and change your files, run commands,
start background processes, hand out work to subagents and summarize long chats. This README says
what it does for you. [doc/design.md](doc/design.md) says how it works, and why.

## What it does

- **Connects to any OpenAI-compatible server.** The first start asks for the URL,
  and an API key if the server needs one, and lists the server's models.
- **Reads and searches files.** The model can read a file, list a folder, find files
  by name and search their text.
- **Writes, edits and deletes files** in the folders you add to a chat, and shows a diff
  of each change. [Writing files](#writing-files) says where it can write.
- **Runs commands**, such as a build or its tests, and asks first unless you have allowed
  them. See [Running commands](#running-commands).
- **Keeps programs running**, such as a dev server, a watcher or a game, and reads their
  output. See [Background processes](#background-processes).
- **Hands out work to subagents**, so that a chat takes longer to fill the model's context.
  See [Subagents](#subagents).
- **Summarizes long chats**, so that a chat that fills the model's context can go on. See
  [Long chats](#long-chats).
- **Takes images with a message.** Paste a screenshot into the message box, or drop image
  files on it, for a model that can see them. If the server says that the model can't, the
  box warns you.
- **Lets you choose how much the model reasons**, for the model and for a single chat. See
  [Reasoning effort](#reasoning-effort).
- **Undoes the changes of a turn**, also of an older one. See [Undo](#undo).
- **Works in a folder you choose** for each chat, before its first message. If that
  folder has an `AGENTS.md` or a `CLAUDE.md`, it is given to the model. If it has both,
  only `AGENTS.md` is. Other folders can be added and
  removed at any time. The folder menu lists the folders you chose recently, so you
  don't need the dialog every time.
- **Saves chats** and lists them in a sidebar, grouped by their folder, where they can be
  reopened, continued, renamed and deleted. The **+** beside a folder's name starts a new chat
  in it. A chat goes on working while you look at another.
- **Shows what the model does**: its reasoning, each use of a tool with the result,
  and how much of the model's context the chat takes up.

The folders of a chat limit where the model can write with its file tools, not what its
commands can change or what it can read. It can read any file your account can read,
without asking, and what it reads is sent to the server.

## Install

**On Windows**, download `Raccacodey.App-win-Setup.exe` from the
[latest release](https://github.com/keithwill/raccacodey/releases/latest) and run it. It
doesn't ask anything. It installs to `%LOCALAPPDATA%\Raccacodey.App`, adds Raccacodey to the
Start menu and the desktop, and starts the app.

The installer isn't signed, so Windows SmartScreen may say that it protected your PC. Click
**More info**, then **Run anyway**.

The release also has `Raccacodey.App-win-Portable.zip`, to unzip and run without installing.
It hasn't been tried.

**On Linux**, which is untested, download `Raccacodey.App.AppImage`, make it executable and
run it:

```sh
chmod +x Raccacodey.App.AppImage
./Raccacodey.App.AppImage
```

**To update**, open the [settings](#settings) and use **Check for updates** under Updates. If
there is a newer version, **Update and restart** downloads it, closes the app and starts the
new version. If a chat or a background process is running, it asks first, because they are
stopped. Nothing is checked or updated without you. Prereleases, whose version has a suffix
such as `0.2.0-beta.1`, aren't offered. Download them from the
[releases](https://github.com/keithwill/raccacodey/releases) instead.

**To uninstall** on Windows, use Installed apps in Windows' settings. It removes
`%LOCALAPPDATA%\Raccacodey.App` and the shortcuts. Your chats and settings are in
`%LOCALAPPDATA%\Raccacodey`, which stays, so a later install finds them. Delete that folder
too to remove them. On Linux, delete the AppImage. The chats are in `~/.local/share/Raccacodey`.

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
again. It ends with your next message, unless that message interrupts a
[subagent](#subagents). Then it belongs to the same turn.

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

On Windows, Stop and the time limit end a command and everything it started. What a command
leaves running when it ends by itself goes on.

**The shell** is PowerShell 7 if it is installed, and otherwise the Windows PowerShell 5.1
that every Windows has. You can choose one of them or Git Bash in the settings. The Command
Prompt and the Bash of WSL aren't offered.

## Background processes

A dev server, a watcher or a game doesn't end by itself, so the model starts it in the
background, under a name, and goes on working. The app asks first as it does for a command,
and the same saved prefixes count.

**All chats share the processes.** The model can read the output of any of them and stop it,
whichever chat started it. A name can only be used for one running command at a time.

**Processes**, at the bottom of the sidebar once the model has started one, shows how many are
running, and opens a page in place of the chat. It lists them with their state, command and folder, and shows the output of
the one you choose. You can stop and restart them there, and a restart doesn't ask again.

A process can show "Command ended, something it started is still running". This can be a game
that was started from PowerShell, or only something that a build left behind. Stop ends that
too.

A process runs until it ends by itself, or until one of these:

- **Stop**, by you or the model.
- **Deleting a chat** stops the processes that run in its scratch folder. The app names them
  before you confirm. Others that the chat started go on.
- **Closing the app** stops all of them, without asking. On Windows, so does a crash.

If a process has ended and the chat that started it doesn't know that yet, your next message
there tells the model.

Stopping ends a process and everything it started at once, so a program can't save anything
first. What another program starts for it, such as a container, goes on.

**Stopping can close your browser.** If a process opens the browser while it isn't running,
as some dev servers do, the browser counts as started by the process, and is closed with all
its tabs. This was seen with Chrome. To avoid it, open the browser yourself before the process
does.

The page shows the last 100,000 characters of the output, and the model gets the last 12,000.
More of it, up to the last 20 MB, is in files that the model can search. The page shows
their folder. They are deleted the next time the app starts.

## Subagents

The model can give a part of its work to a subagent. That is the same model in a context of
its own, which has the task but nothing else from the chat. When it has finished, only its
result comes back, so the chat itself stays small. This isn't meant to be faster: the model
waits for the subagent, and there is only one at a time.

**To watch it**, open its card in the chat. It shows the task, everything the subagent does,
and the result. The card stays in the chat, also after a restart of the app.

**To stop it**, use Stop on the card. The model is told, and goes on without it. Stop in the
message box ends the whole turn, with the subagent.

**A message pauses it.** You can send one while a subagent works. The model answers you first,
and then the subagent goes on by itself. If you ask for it, the model can stop the subagent
instead. While the model is answering, you can't send another message. A command that the
subagent is running goes on during the pause, but a reply that it was writing is dropped and
written again.

A subagent has the same folders, tools and permissions as the chat, except that it can't start
another subagent:

- **It asks you** whatever the model would have to ask, and the question says that it comes
  from the subagent. **Allow once** counts for both until the turn ends.
- **Its changes to files** belong to the turn, so [Undo](#undo) covers them too.
- **If it reaches the [limit](#settings)** or the server fails, it asks whether to go on.

A subagent can't go on after the app has been closed. Its card keeps what it had done, and your
next message tells the model that it was stopped and which files it had changed.

## Long chats

When a chat has filled about three quarters of the model's context, the model writes a summary
of it and goes on from there. This can happen in the middle of a turn, and in a
[subagent](#subagents) too. A card "The chat was summarized" shows where it happened. It stays
closed, and has the summary when you open it.

**The model only has the summary in place of the messages.** It keeps its instructions, and the
message it is working on, word for word. In the middle of a task, it reads again what it needs.
The app adds the folders, the shell, the background processes that are running and the files
changed so far, so these don't depend on the summary. You still see the whole chat, but the
model can't look up what was replaced. If something from before matters, say it again.

If a summary fails, the model is asked once more for a shorter one. If that fails too, the turn
ends with an error, and Try again tries it again. The chat stays as it was until a summary has
worked.

**The button** beside the context display, below the message box, summarizes the chat now, while
it isn't running, in the same way. It is meant for after a task, before you start another one.
Stop ends it, and the chat stays as it was. An error is shown at the bottom of the window.

**Summarizing can be turned off** in the [settings](#settings). A chat that fills the context
then ends with the server's error, which says to use the button or start a new chat. The button
works with summarizing turned off too.

**The app needs to know the size of the context.** Many servers report it, such as llama.cpp
and vLLM, and the size that the server reports always counts. If yours doesn't, connect to it in
the settings, and enter the size in the field that then appears below the model. Without it, a
chat is only summarized once the server refuses a request as too long. Some servers, Ollama
among them, instead leave out the start of a long prompt without saying so, and the model then
forgets the start of the chat, with its instructions.

## Reasoning effort

Many models can reason more or less before they answer. More can give better answers, and takes
longer.

**The light bulb** below the message box, next to the lightning button, sets the level for
this chat. It is amber when the chat has a level of its own. While the model is working, a
change counts from your next message, except one that interrupts a [subagent](#subagents).
Subagents and summaries use the level of the chat.

**The default** is in the [settings](#settings), below the model, and is for every chat that is at
Default. If it is at Default there too, the server decides. When you select another model, the
setting goes back to Default. A level that you chose for a chat only counts for the model you
chose it for, and is there again when you go back to that model.

**Which levels there are** depends on the model. The menu has those that the server reports, as
newer versions of llama.cpp, Ollama, LM Studio and OpenRouter do. If the server doesn't say, it
has the common ones, from Off to Max, and the server may not take all of them:

- **It may refuse one.** The turn then ends with the server's error. Choose another level and
  press Try again.
- **It may ignore one** without saying so, as older versions of llama.cpp seem to. The app can't
  tell. If the model reasons as much as before, this may be why.

**Off has no effect on some models**, because they can't turn reasoning off, and llama.cpp
doesn't say so. Muse Glimmer 1.5 even reasons as much as it can with Off. Choose Low for these.

Changing the level in a long chat can make the next answer slow to start, because a local server
may have to read the whole chat again.

[doc/reasoning-effort.md](doc/reasoning-effort.md) says what each server reports.

## Undo

A turn that changed files ends with their names and an Undo button. Undo puts the files back
as they were before that turn, and deletes those that the turn created. This includes what its
[subagents](#subagents) did. If a file may have other changes, made during the turn or after
it, Undo names it and asks first, because those changes would be lost.

Undo doesn't cover:

- anything that a command or a background process changed
- files in the scratch folder, which is where a chat without a chosen folder works
- new folders, which stay even if they are empty
- Undo itself, which can't be undone

It works from copies, made before each change and kept until the chat is deleted. A chat that
changes large files many times can take up a lot of space.

## Settings

The gear opens the settings in place of the chat:

- **Server**: the URL, the API key and the model, how much the model reasons, and the size of
  its context if the server doesn't report it. See [Reasoning effort](#reasoning-effort) and
  [Long chats](#long-chats).
- **Permissions**: whether to ask before edits, whether to ask about commands or allow them
  all, the shell, and the list of saved prefixes, which you can add to, edit and remove.
  These are saved at once and count for every chat, also while it works.
- **YOLO mode**: allows every command and every file change without asking, also outside the
  chat's folders, and answers any question about them that is waiting. The lightning button next
  to Send turns it on and off too, and is orange while it is on. Files are still
  copied, so Undo covers them, but not what commands did. The app's own data folder stays out
  of bounds.
- **System prompt**: the text at the start of the instructions for the model. The app always
  adds a paragraph about subagents, the folders, the shell and `AGENTS.md` or `CLAUDE.md` after
  it. Only new chats and new subagents use a changed text.
- **Long chats**: whether to summarize long chats, which is on unless you turn it off. See
  [Long chats](#long-chats). A change is saved at once, and counts from the next request.
- **Limit**: how many requests the model can make before it pauses, which is 100 unless you
  change it. This is for a model that goes in circles. After the pause, you can let it go on.
  The model needs another request each time it has used tools, and each subagent has a count
  of its own. A change is saved when you leave the field or press Enter, and counts at once.
- **Updates**: the version, and in an installed copy a button that checks for a newer one.
  See [Install](#install).

The server and the system prompt have a Save button. Closing the page without it drops what
you typed there.

## Requirements

- Windows on x64. It has been run on Windows 11.
- Microsoft Edge WebView2, which most Windows machines already have. If it is missing,
  the app is set up to install it, but that hasn't been tested.
- An OpenAI-compatible server, such as llama.cpp's, with a model that can use tools.

**Linux and macOS are untested.** Releases have an AppImage for Linux, and the app can be
published for macOS, but it has never been run on either. Linux needs WebKitGTK 4.1. On both, stopping a command or a background process
can miss some of what it started, and a crash of the app leaves background processes running.

## Build and publish

Needs the [.NET 10 SDK](https://dotnet.microsoft.com/download).

```sh
dotnet build
dotnet test
dotnet run --project Raccacodey.App
```

`dotnet test` only runs the fast unit tests. Before releasing a version, also run the
integration tests. They use real files, shells and processes, take about five minutes and
open a few windows:

```sh
dotnet test Raccacodey.Agent.IntegrationTests
```

To make a copy that runs without .NET installed, publish it to a folder outside the
repository:

```sh
dotnet publish Raccacodey.App -c Release -r win-x64 --self-contained -o ../Raccacodey-publish/win-x64
```

Then start `Raccacodey.exe` in that folder. It needs the other files there, about
100 MB in all. For the untested platforms, use `linux-x64` or `osx-arm64` in place of
`win-x64`. A build that isn't a release has the version `0.0.0-dev`, and can't update itself.

## Releasing

Pushing a version tag such as `v0.2.0` makes a GitHub release. [doc/releases.md](doc/releases.md)
says how, and how to try one locally.

The icon, and the script that makes its `.ico` and `.png`, are in [doc/theme.md](doc/theme.md).

## Your data

Settings and chats are plain files in `%LOCALAPPDATA%\Raccacodey`. The API key is
stored there as plain text. Set the environment variable `RACCACODEY_DATA_DIR` to use
another folder.

The output of background processes is there as plain text, in `processes`, until the next
start of the app. Any chat can read it.

Each chat's scratch folder and the copies for Undo are there too. **Deleting a chat deletes
them**, so move anything you want to keep out of the scratch folder first. Files in the
chat's other folders stay as they are.

Only one copy can use a data folder at a time. A second one says that Raccacodey is
already open.

## License

MIT. See [LICENSE](LICENSE).
