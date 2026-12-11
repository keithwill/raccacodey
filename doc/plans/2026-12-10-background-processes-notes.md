# Notes: background processes

What each step of the [plan](2026-12-10-background-processes.md) learned that later steps need.

## Step 1: End everything a command started

- **For steps 2 and 3**: `ProcessGroup.Attach(process, endsWithApp)` never fails. Call it right after the start. The group doesn't own the process, so dispose that after the group. `HasRunning` is null without a job, also on Windows if the process had already ended when it was attached. `Kill` can be called again, also with nothing left, but doesn't wait: poll `HasRunning` until it is false. Disposing a group with `endsWithApp` ends everything in it, so keep it as long as anything may run.
- **Decision**: `Kill` ends the process tree first and then the job, on Windows too. The plan only has the job there, but this also reaches what the shell started before it was in the job.
- **The comments on long commands in Git Bash** gave the missed programs as the reason for not sending every command through the input. That is gone. The reasons left are `$REPLY` and `eval:` in syntax errors.
- **In tests**: `SlowPrograms`, which the plan doesn't have, gives commands that run for a minute, also without a parent, and finds them by a number in their command line. It ends what is left when disposed. Looking for them starts PowerShell and takes about half a second. Trying to delete the folder a program runs in doesn't show whether it runs: with `sleep` from Git Bash the folder could be deleted.
- **The tests** are now 1,336 passed and 78 skipped, in about 4.8 minutes. Timeouts of several commands are tested at once, to save time.

## Step 2: The output of a process

- **For step 3, starting**: `ShellProcess`, which the plan doesn't name, has what `CommandRunner` did. Call `Start(shell, command, directory)`, which throws `Win32Exception`, then `ProcessGroup.Attach`, then `SendInput(…, staysOpen: true)`, and `ReadAsync(stream, output.AddStream())` for each of the two streams. With the input open, all three Windows shells end by themselves as usual.
- **For step 3, the output**: make a `new ProcessOutput(paths.ProcessesFolder, name)` for each start, also for a restart, because nothing can be added after `Complete()`. It then takes the next free number, and the files of the one before stay until the folder is emptied, which isn't done yet. Call `Complete()` once nothing is left: it finishes the last lines and closes the file, and `Read` still works. `Changed` comes for every piece of output, on any thread and outside the lock, so the page has to limit itself.
- **For step 4**: `Read(12_000)` gives the end of the output, cut at a line start, with `LeftOut` for the number of characters before it, `Files` with full paths, and `FileError` if it isn't being saved. Both streams' unfinished lines are at the end of the text, but only get into the file once they are finished.
- **Decisions**: the first file is only made when there is output. A line that never ends is cut once a file has twice its size, or the file would grow without limit. After an error in writing, saving isn't tried again. The rule for cutting the end is shared with `CommandOutput`.
- **The tests** are now 1,366 passed and 84 skipped, in about 4.9 minutes. `File.ReadAllText` can't open a file that is still being written, so tests open it with `FileShare.ReadWrite`.
