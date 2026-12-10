# Raccacodey

A desktop AI agent for local models. Open it like any other app, give it the URL
of an OpenAI-compatible server, and chat. It is mainly for coding and small games.

It is at an early stage. For now it can read and search your files to answer
questions, but it can't write files or run commands.
[doc/design.md](doc/design.md) describes what is planned.

## What it does

- **Connects to any OpenAI-compatible server.** The first start asks for the URL,
  and an API key if the server needs one, and lists the server's models.
- **Reads and searches files.** The model can read a file, list a folder, find files
  by name and search their text.
- **Works in a folder you choose** for each chat, before its first message. If that
  folder has an `AGENTS.md`, it is given to the model.
- **Saves chats** and lists them in a sidebar, where they can be reopened, continued,
  renamed and deleted. A chat goes on working while you look at another.
- **Shows what the model does**: its reasoning, each use of a tool with the result,
  and how much of the context is used if the server reports it.

The chosen folder is where the model starts, not a limit. It can read any file your
account can read, without asking, and what it reads is sent to the server.

Long chats aren't shortened, so one that fills the model's context has to be
continued in a new chat.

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

Only one copy can use a data folder at a time. A second one says that Raccacodey is
already open.

## License

MIT. See [LICENSE](LICENSE).
