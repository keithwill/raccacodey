# Commands

Part of the [design](design.md). The README's [Running commands](../README.md#running-commands) says what the user sees.

`run_command` is for things that finish. It times out after 60 seconds by default, and 10 minutes at most, so its description sends anything with a window or a watcher to `start_process` (see [Background processes](background-processes.md)). It takes a `working_directory`, so the model rarely needs `cd x && ...`.

## Shell

| System | Offered, if installed | Automatic choice |
|---|---|---|
| Windows | PowerShell 7, Windows PowerShell 5.1, Git Bash | The first in that order |
| Linux, macOS | Bash, sh, PowerShell 7 | The first in that order |

- A setting can pick another installed shell. If that one is gone later, the automatic choice is used, and the setting is kept until the user picks another.
- The shells are looked for once, when the app starts.
- The Windows Command Prompt (cmd) isn't offered, and neither is the `bash` on the Windows PATH, which is usually WSL's.
- The system prompt names the shell. The shell is compared when a message is sent, not when the setting changes, so switching there and back gives no note. If it has changed, the next message to the model starts with a note.

### How a command reaches the shell

- **Every shell gets the exact text of the command.** Git Bash changes its arguments when a Windows program starts it: it made `\` of `\\`, dropped single quotes if the command had no space or double quote, and cut off commands from about 8,180 bytes without an error. So the argument is quoted the way Git Bash reads it, up to 8,000 bytes. A longer command goes through standard input to a short script that runs it with `eval`. Such a command can see its own text in `$REPLY`, and its syntax errors say `eval:` in place of `-c:`.
- **In PowerShell, the command is followed by `;` and a check of the exit code** after a blank line. A command ending in `&&` or `|` is then an error that points at the model's own line, and nothing runs.
- A command can't hold a NUL character. Every shell only gets what comes before it, so such a command is refused, as an empty one is. One that is too long for PowerShell, near 32,767 characters, fails as a shell that can't be started does.
- Escape sequences are removed from the output, and `\r` is handled.

### Shell quirks that aren't handled

- **Windows PowerShell 5.1**: a program that writes anything to its error stream gives exit code 1 with `2>&1`, even if it succeeded, and text that isn't ASCII becomes `?` when it is piped into a program.
- **Git Bash**: its own programs, such as `sleep`, lose their parent unless they come last in the command, so a timeout or Stop leaves `sleep 60; echo x` and `sleep 60 | cat` running. Windows programs, such as `ping`, are killed.
- **PowerShell**: `cat` takes no input from a pipe, so `x | cat` fails although `cat` counts as a filter.

## Allowed command prefixes

The model suggests prefixes as part of the call:

```json
{ "command": "dotnet build src/Game.csproj 2>&1 | Select-String error", "prefixes": ["dotnet build"] }
```

`prefixes` is required in the schema, so that small models leave it out less often, but a call without it still works.

A command is split into parts at `|`, `&&`, `||` and `;`. It runs without asking when **every part** is covered by a saved prefix or is a built-in filter. The example needs only `dotnet build`, because `Select-String` is a built-in filter.

Otherwise the user sees the whole command, with the parts that aren't covered marked and invisible characters shown as codes, and picks one:

- **Run once**
- **Always allow `dotnet build`**, with each prefix editable. They are saved and apply at once to all sessions, current and future. An empty field counts as a prefix the user doesn't want.
- **Don't run**, with an optional note that goes back to the model.

Rules:

- **Prefixes match whole words.** `dotnet build` matches `dotnet build -c Release`, but not `dotnet buildx`. On Windows the program name ignores case, and folders, `.exe` and version numbers in it are ignored.
- **Every part counts.** Allowing `dotnet build` doesn't allow `dotnet build; del *`, because nothing covers the second part.
- **A prefix is plain words** of letters, digits and `_ - . / \ : = + @ % ~ ^`, without quotes, variables, wildcards or separators. A comma isn't valid. A prefix with a backslash, such as `.\build.ps1`, is valid but never covers anything in Bash, where that is an escape. `$` must never be valid, because in Bash the program can be a variable, as in `$a b`, which runs `b`.
- **Suggestions must fit.** "Always allow" is offered only when the suggested prefixes cover every part that isn't already covered, also after they were edited. It is left out when the command can only be run once.
- **Built-in filters never need allowing.** These only read, filter or print, or change the current directory:
  - PowerShell: `Select-String`, `Select-Object`, `Sort-Object`, `Measure-Object`, `Get-Content`, `Out-String`, `Format-Table`, `Format-List`, `Set-Location`, and their usual aliases
  - Bash: `grep`, `head`, `tail`, `wc`, `cut`, `tr`, `cat`, `cd`
  - Both: `echo`, also in PowerShell on Linux and macOS
- **Programs that can write files or run other programs aren't built in**, even when they are mostly used as filters: `sed`, `awk`, `sort`, `tee`, `xargs`, `find`, `ForEach-Object`. The user can allow them like any other prefix.
- **Combining or discarding output is fine** (`2>&1`, `2>/dev/null`, `2>$null`). Redirecting to a file isn't.
- **Anything else can only be run once.** That covers redirecting to a file, substitution (`$(...)`, backticks in Bash), script blocks and parentheses, a background `&`, several lines, and anything the splitter doesn't understand. In PowerShell, it also covers curly quotes anywhere, because they work as quotes there, and a part that starts with a digit, a quote or a variable. It must know the quoting rules of the shell in use, so a `|` inside quotes isn't a split. When unsure, it asks.
- **Very broad prefixes get a warning**, because they allow nearly anything. These are programs that run other programs or code, when the prefix names neither: `python`, `node`, `powershell`, `cmd`, `find`, `awk` or `sudo`. A prefix with only options after the program is broad too, as in `python -c`, `npx --yes` or `pwsh -NoProfile`, unless it only asks for the version or help. So is a launcher before another broad program, as in `sudo bash`.
- The same prefixes cover `start_process`.

The folder limit applies to the file tools, not to commands. An allowed command can write wherever the user can, and allowing `dotnet build` also runs whatever the project file says to run. This is intended.

### The splitter

The splitter and matcher decide what runs without asking, so they are plain functions with no UI or IO, and get the most thorough tests in the project. Their checks compare what the splitter reads with what the real shells read, also Windows PowerShell 5.1 and Git Bash.

It is stricter than the shells need, where a word could be read two ways:

- **PowerShell**: a word that starts with a quote must end with it, also after a comma or `-p:`, because a comment or `--%` can start right after it. A word that starts with a variable can't have quotes, brackets or `#` in it. Not accepted either: a backtick in a word that starts with `-` or `:` (``-p`;b`` is two commands) or before white space, `--%` with backticks in it, `]` at the start of a word, a `.` right before a quote or `$`, a part that starts with `!`, `+`, `,`, `:` or another dash, and a redirection without a space before it or before the program. `a>$null` is the name of a program there.
- **Bash**: `$[`, a word such as `a[`, a part that starts with `-`, a backslash at the end, and `\\` outside single quotes. The last was needed while Git Bash changed `\\`, and its comments still give that reason.
- `eval`, `exec`, `command` and `source` in Bash also run other programs.

When adding a rule, take it out once to see a check fail. Random commands rarely have quotes that fit both readings, so a rule may need an example of its own.

## Long command output

Models mostly chain commands to shorten output, so `run_command` makes that less necessary:

- Output of up to 12,000 characters is returned whole.
- For longer output, the result holds the first 3,000 and the last 9,000, and the full text, up to 20 MB, is saved to a file in the session's scratch directory. The result gives the path, absolute and with forward slashes, so the model can `grep` or `read_file` it without running the command again. Where cutting at a line end would lose more than half of the start or the end, the cut is inside the line.
- The tool description says this, so the model knows it needn't filter.

The user sees the output on the command's card as it arrives. That is the last 200 lines, and at most 40,000 characters, while the command runs. A line is passed on at its end, or after 8,000 characters. The card starts closed, also while the command runs.

Yamca keeps only the first 16,000 characters of each stream, which loses the end, where build and test errors usually are. There are no filter parameters on the tool. They would be one more thing for a small model to learn, and it would still use pipes.

A process that a command leaves behind is still read from, without keeping anything, because it could fail or hang if nobody did.
